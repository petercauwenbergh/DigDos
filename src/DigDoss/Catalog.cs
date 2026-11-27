using System.Net.Http.Json;
using System.Text.Json;

namespace DigDoss;

public interface ICatalogSource
{
    Task<IReadOnlyList<Product>> Load(CancellationToken ct);
    Task<IReadOnlyList<Product>> Find(string code, CancellationToken ct);
    Task Probe(CancellationToken ct);
}

public interface IPhotoRights
{
    Task<PhotoRight> Check(string user, Product product, CancellationToken ct);
}

public sealed class UpstreamException : Exception;

public sealed class Catalog(ICatalogSource source, ILogger<Catalog> log)
{
    private sealed class Snapshot(IEnumerable<Product> values)
    {
        public readonly Dictionary<int, Product> ById = values.ToDictionary(p => p.Id);
        public readonly ILookup<string, Product> ByBarcode = values.Where(p => p.Barcode.Length > 0)
            .ToLookup(p => p.Barcode, StringComparer.Ordinal);
        public readonly ILookup<string, Product> ByReference = values.Where(p => p.Reference.Length > 0)
            .ToLookup(p => Article.Normalize(p.Reference) ?? p.Reference, StringComparer.Ordinal);
    }

    private readonly object gate = new();
    private readonly Dictionary<string, Task<IReadOnlyList<Product>>> pending = new(StringComparer.Ordinal);
    private volatile Snapshot current = new([]);
    private Dictionary<int, Product>? duringRefresh;
    private readonly SemaphoreSlim refreshGate = new(1);
    private DateTimeOffset? lastSuccess;
    private bool failed;

    public (int Count, DateTimeOffset? LastSuccess, bool Failed) State
    {
        get { lock (gate) return (current.ById.Count, lastSuccess, failed); }
    }

    public Product? Get(int id) => current.ById.GetValueOrDefault(id);

    public Task<IReadOnlyList<Product>> Find(string code, CancellationToken ct)
    {
        var normalized = Article.Normalize(code) ?? code;
        lock (gate)
        {
            var hit = Matches(code, normalized);
            if (hit.Length > 0) return Task.FromResult<IReadOnlyList<Product>>(hit);
            if (!pending.TryGetValue(code, out var task))
            {
                task = LoadMiss(code, normalized);
                pending.Add(code, task);
            }
            return task.WaitAsync(ct);
        }
    }

    private Product[] Matches(string code, string normalized)
    {
        var snapshot = current;
        return snapshot.ByBarcode[code].Concat(snapshot.ByReference[normalized])
            .DistinctBy(p => p.Id).OrderBy(p => p.Id).ToArray();
    }

    private async Task<IReadOnlyList<Product>> LoadMiss(string code, string normalized)
    {
        try
        {
            await Task.Yield();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var rows = await source.Find(code, timeout.Token);
            lock (gate)
            {
                if (rows.Count > 0)
                {
                    var merged = new Dictionary<int, Product>(current.ById);
                    foreach (var row in rows)
                    {
                        merged[row.Id] = row;
                        if (duringRefresh is not null) duringRefresh[row.Id] = row;
                    }
                    current = new(merged.Values);
                }
                return Matches(code, normalized);
            }
        }
        finally { lock (gate) pending.Remove(code); }
    }

    public async Task Refresh(CancellationToken ct)
    {
        await refreshGate.WaitAsync(ct);
        try
        {
            lock (gate) duringRefresh = new();
            var rows = await source.Load(ct);
            lock (gate)
            {
                var merged = rows.ToDictionary(p => p.Id);
                foreach (var row in duringRefresh!) merged[row.Key] = row.Value;
                current = new(merged.Values);
                lastSuccess = DateTimeOffset.UtcNow;
                failed = false;
            }
        }
        catch (UpstreamException)
        {
            lock (gate) failed = true;
            log.LogWarning("De volledige Odoo-catalogus kon niet worden vernieuwd.");
        }
        finally
        {
            lock (gate) duringRefresh = null;
            refreshGate.Release();
        }
    }
}

public sealed class OdooClient(HttpClient http, Settings settings, IConfiguration configuration) : ICatalogSource, IPhotoRights
{
    private OdooSettings Options => settings.Odoo;
    private static readonly string[] Fields = ["id", "default_code", "barcode", "name", "company_id"];
    private int uid;
    private volatile IReadOnlyDictionary<string, string>? productLanguages;

    private async Task<JsonElement> Call(string service, string method, object[] args, CancellationToken ct)
    {
        try
        {
            using var response = await http.PostAsJsonAsync(Options.Url.TrimEnd('/') + "/jsonrpc",
                new { jsonrpc = "2.0", method = "call", @params = new { service, method, args }, id = Guid.NewGuid() }, ct);
            response.EnsureSuccessStatusCode();
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (json.RootElement.TryGetProperty("error", out _) || !json.RootElement.TryGetProperty("result", out var result))
                throw new UpstreamException();
            return result.Clone();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new UpstreamException();
        }
    }

    private string Key() => configuration[Options.KeyReference] is { Length: > 0 } key ? key : throw new UpstreamException();

    private async Task<int> Authenticate(CancellationToken ct)
    {
        var result = await Call("common", "authenticate", [Options.Database, Options.User, Key(), new { }], ct);
        if (result.ValueKind != JsonValueKind.Number || !result.TryGetInt32(out var id) || id <= 0)
            throw new UpstreamException();
        Volatile.Write(ref uid, id);
        return id;
    }

    private async Task<JsonElement> Read(string model, object[] domain, string[] fields, int? limit, CancellationToken ct,
        string? language = null)
    {
        var id = Volatile.Read(ref uid);
        if (id == 0) id = await Authenticate(ct);
        try
        {
            var context = new Dictionary<string, object>
            {
                ["allowed_company_ids"] = Options.CompanyIds,
                ["active_test"] = model != "product.product" || !Options.IncludeArchived
            };
            if (language is not null) context["lang"] = language;
            var options = new Dictionary<string, object> { ["fields"] = fields, ["order"] = "id asc", ["context"] = context };
            if (limit is int size) options["limit"] = size;
            return await Call("object", "execute_kw", [Options.Database, id, Key(), model, "search_read", new object[] { domain }, options], ct);
        }
        catch (UpstreamException)
        {
            Volatile.Write(ref uid, 0);
            throw;
        }
    }

    private object[] Scope()
    {
        object company = new object[] { "company_id", "in", Options.CompanyIds };
        return Options.IncludeShared ? ["|", company, new object[] { "company_id", "=", false }] : [company];
    }

    private async Task<IReadOnlyDictionary<string, string>> ReadLanguages(CancellationToken ct)
    {
        var supported = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var rows = await Read("res.lang", [new object[] { "active", "=", true }], ["code"], null, ct);
            var codes = rows.EnumerateArray().Select(row => Field(row, "code")).Order(StringComparer.Ordinal).ToArray();
            foreach (var language in AppLanguages.Labels.Keys)
            {
                var exact = language.Replace('-', '_');
                var prefix = language[..2] + "_";
                var code = codes.FirstOrDefault(value => value == exact) ??
                    codes.FirstOrDefault(value => value.StartsWith(prefix, StringComparison.Ordinal));
                if (code is not null) supported.Add(language, code);
            }
        }
        catch (Exception ex) when (ex is UpstreamException or InvalidOperationException or KeyNotFoundException) { }
        return supported;
    }

    private async Task<Product[]> Translate(Product[] products, IReadOnlyDictionary<string, string> languages, CancellationToken ct)
    {
        if (products.Length == 0 || languages.Count == 0) return products;
        var names = products.ToDictionary(product => product.Id,
            _ => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        object[] domain = [.. Scope(), new object[] { "id", "in", products.Select(product => product.Id).ToArray() }];
        foreach (var (culture, locale) in languages)
        {
            try
            {
                var rows = await Read("product.product", domain, ["id", "name"], null, ct, locale);
                foreach (var row in rows.EnumerateArray())
                    if (names.TryGetValue(row.GetProperty("id").GetInt32(), out var translations))
                        translations[culture] = Field(row, "name");
            }
            catch (Exception ex) when (ex is UpstreamException or InvalidOperationException or KeyNotFoundException or FormatException) { }
        }
        return products.Select(product => product with { Names = names[product.Id] }).ToArray();
    }

    private async Task<Product[]> ReadProducts(object[] domain, int? limit, CancellationToken ct)
    {
        var rows = await Read("product.product", domain, Fields, limit, ct);
        try
        {
            return rows.EnumerateArray().Select(p =>
            {
                var company = p.GetProperty("company_id");
                return new Product(p.GetProperty("id").GetInt32(), Field(p, "default_code"), Field(p, "barcode"),
                    Field(p, "name"), company.ValueKind == JsonValueKind.Array ? company[0].GetInt32() : null);
            }).ToArray();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or KeyNotFoundException or IndexOutOfRangeException)
        {
            throw new UpstreamException();
        }
    }

    private static string Field(JsonElement row, string key) =>
        row.GetProperty(key) is { ValueKind: JsonValueKind.String } field ? field.GetString()! : "";

    public async Task<IReadOnlyList<Product>> Load(CancellationToken ct)
    {
        const int pageSize = 500;
        var languages = await ReadLanguages(ct);
        productLanguages = languages;
        var products = new List<Product>();
        var last = 0;
        while (true)
        {
            var page = await ReadProducts([.. Scope(), new object[] { "id", ">", last }], pageSize, ct);
            products.AddRange(await Translate(page, languages, ct));
            if (page.Length < pageSize) return products;
            last = page[^1].Id;
        }
    }

    public async Task<IReadOnlyList<Product>> Find(string code, CancellationToken ct)
    {
        var normalized = Article.Normalize(code);
        string[] references = normalized is null ? [code] : [normalized, normalized.Insert(4, "-")];
        var products = await ReadProducts([.. Scope(), "|", new object[] { "barcode", "=", code },
            new object[] { "default_code", "in", references }], null, ct);
        if (products.Length == 0) return products;
        var languages = productLanguages ?? await ReadLanguages(ct);
        productLanguages ??= languages;
        return await Translate(products, languages, ct);
    }

    public async Task Probe(CancellationToken ct)
    {
        await Read("product.product", Scope(), ["id"], 1, ct);
    }

    public async Task<PhotoRight> Check(string user, Product product, CancellationToken ct)
    {
        if (!Options.Users.TryGetValue(user, out var userId)) return PhotoRight.Denied;
        object[] domain =
        [
            new object[] { "id", "=", userId },
            new object[] { "active", "=", true },
            new object[] { "groups_id", "in", new[] { Options.PhotoGroupId } }
        ];
        if (product.CompanyId is int company)
            domain = [.. domain, new object[] { "company_ids", "in", new[] { company } }];
        try
        {
            var rows = await Read("res.users", domain, ["id"], 1, ct);
            if (rows.GetArrayLength() == 0) return PhotoRight.Denied;
            return rows.GetArrayLength() == 1 && rows[0].GetProperty("id").GetInt32() == userId
                ? PhotoRight.Allowed : PhotoRight.Unavailable;
        }
        catch (Exception ex) when (ex is UpstreamException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return PhotoRight.Unavailable;
        }
    }
}

public sealed class DemoSource(IHostEnvironment environment, DossierStore dossiers) : ICatalogSource, IPhotoRights
{
    private static readonly Product[] Products =
    [
        new(1, "9015-01174", "5412345678908", "Montagebeugel gegalvaniseerd", 1, Names("Support de montage galvanisé", "Galvanised mounting bracket")),
        new(2, "0012-00003", "5412345678915", "Afdekkap antraciet", 1, Names("Cache anthracite", "Anthracite cover")),
        new(3, "1234-12345", "5412345678922", "Koppelstuk RVS", 1, Names("Raccord en acier inoxydable", "Stainless steel coupling")),
        new(4, "1234-12346", "DUBBEL", "Bout M8", 1, Names("Boulon M8", "M8 bolt")),
        new(5, "1234-12347", "DUBBEL", "Bout M10", 1, Names("Boulon M10", "M10 bolt"))
    ];

    private static IReadOnlyDictionary<string, string> Names(string french, string english) =>
        new Dictionary<string, string> { ["fr-BE"] = french, ["en-GB"] = english };

    private bool HasFlag(string name) => File.Exists(Path.Combine(environment.ContentRootPath, ".local", name));
    private void Online() { if (HasFlag("odoo.offline")) throw new UpstreamException(); }
    public Task Probe(CancellationToken ct) { Online(); return Task.CompletedTask; }
    public Task<IReadOnlyList<Product>> Load(CancellationToken ct)
    {
        Online();
        if (HasFlag("refresh.fail")) throw new UpstreamException();
        return Task.FromResult<IReadOnlyList<Product>>(Products.Where(p => p.Id != 3).ToArray());
    }
    public Task<IReadOnlyList<Product>> Find(string code, CancellationToken ct)
    {
        Online();
        var article = Article.Normalize(code);
        var matches = Products.Where(p => p.Barcode == code ||
            (article is not null && Article.Normalize(p.Reference) == article)).ToArray();
        if (matches.Length > 0 || article is null) return Task.FromResult<IReadOnlyList<Product>>(matches);

        try
        {
            if (dossiers.DirectoryFor(article) is not null)
            {
                return Task.FromResult<IReadOnlyList<Product>>([LocalProduct(article)]);
            }
        }
        catch (ShareException) { }
        return Task.FromResult<IReadOnlyList<Product>>([]);
    }
    public static Product LocalProduct(string normalized)
    {
        // Keep IDs for local folders separate from the seeded demo catalog.
        var id = -1 - int.Parse(normalized, System.Globalization.CultureInfo.InvariantCulture);
        return new(id, Article.WithHyphen(normalized), "", "", null);
    }

    public static Product? LocalProductForUpload(int id) => id is >= -1_000_000_000 and <= -1
        ? LocalProduct((-1 - id).ToString("D9", System.Globalization.CultureInfo.InvariantCulture))
        : null;

    public Task<PhotoRight> Check(string user, Product product, CancellationToken ct) => Task.FromResult(
        HasFlag("odoo.offline") ? PhotoRight.Unavailable :
        user == "foto" && !HasFlag("foto.revoke") ? PhotoRight.Allowed : PhotoRight.Denied);
}
