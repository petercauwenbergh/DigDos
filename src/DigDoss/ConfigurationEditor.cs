using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DigDoss;

public sealed record ConfigurationField(string Key, string Label, string Group, string Type, bool Editable, string Value);
public sealed record ConfigurationDraft(IReadOnlyList<ConfigurationField> Fields, string Revision);
public sealed class ConfigurationEditException(string message) : Exception(message);

public sealed class ConfigurationEditor(string path, bool development, IConfiguration current, Settings settings)
{
    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonDocumentOptions DocumentOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions Formatting = new() { WriteIndented = true };
    private readonly object gate = new();
    private readonly byte[] revisionKey = RandomNumberGenerator.GetBytes(32);
    private static readonly JsonObject Defaults = JsonSerializer.SerializeToNode(new { Dossier = new Settings() })!.AsObject();
    private static readonly (string Group, string Key, string Label, string Type)[] Fields =
    [
        ("Dossier", "Dossier:Root", "Dossiermap", "folder"),
        ("Dossier", "Dossier:Data", "Map voor appgegevens", "readonly"),
        ("Dossier", "Dossier:Configured", "Eerste serverconfiguratie voltooid", "readonly"),
        ("Dossier", "Dossier:PhotoFormat", "Bestandstype van opgeslagen foto's", "photoformat"),
        ("Dossier", "Dossier:MaxBytes", "Maximale upload in bytes", "number"),
        ("Dossier", "Dossier:MaxWidth", "Maximale breedte in pixels", "number"),
        ("Dossier", "Dossier:MaxHeight", "Maximale hoogte in pixels", "number"),
        ("Dossier", "Dossier:MaxPixels", "Maximaal aantal pixels", "number"),
        ("Dossier", "Dossier:RefreshAt", "Tijdstip catalogus vernieuwen", "time"),
        ("Dossier", "Dossier:ProbeSeconds", "Controle-interval in seconden", "number"),
        ("Odoo", "Dossier:Odoo:UseInDevelopment", "Odoo-catalogus gebruiken in Development", "bool"),
        ("Odoo", "Dossier:Odoo:Url", "Odoo-adres", "url"),
        ("Odoo", "Dossier:Odoo:Database", "Databasenaam", "text"),
        ("Odoo", "Dossier:Odoo:User", "Technische gebruiker", "text"),
        ("Odoo", "Dossier:Odoo:KeyReference", "Verwijzing naar API-sleutel", "text"),
        ("Odoo", "Secrets:OdooKey", "Nieuwe API-sleutel", "password"),
        ("Odoo", "Dossier:Odoo:TimeoutSeconds", "Time-out in seconden", "number"),
        ("Odoo", "Dossier:Odoo:CompanyIds", "Bedrijfs-ID's, één per regel", "numbers"),
        ("Odoo", "Dossier:Odoo:IncludeShared", "Gedeelde artikelen meenemen", "bool"),
        ("Odoo", "Dossier:Odoo:IncludeArchived", "Gearchiveerde artikelen meenemen", "bool"),
        ("Odoo", "Dossier:Odoo:PhotoGroupId", "ID van de fotogroep", "number"),
        ("Odoo", "Dossier:Odoo:Users", "Odoo-gebruikers, UPN = ID per regel", "mapping"),
        ("Active Directory", "Dossier:Directory:Host", "LDAPS-host", "text"),
        ("Active Directory", "Dossier:Directory:Port", "LDAPS-poort", "number"),
        ("Active Directory", "Dossier:Directory:UpnSuffix", "UPN-domein", "text"),
        ("Active Directory", "Dossier:Directory:ReadUsers", "Leesgebruikers, één UPN per regel", "list"),
        ("Active Directory", "Administration:Users", "AD-beheerders, één UPN per regel", "list"),
        ("Weekmail", "Dossier:Mail:Enabled", "Weekmail inschakelen", "bool"),
        ("Weekmail", "Dossier:Mail:Host", "SMTP-host", "text"),
        ("Weekmail", "Dossier:Mail:Port", "SMTP-poort", "number"),
        ("Weekmail", "Dossier:Mail:StartTls", "STARTTLS inschakelen", "bool"),
        ("Weekmail", "Dossier:Mail:From", "Afzender", "email"),
        ("Weekmail", "Dossier:Mail:To", "Ontvanger", "email"),
        ("Weekmail", "Dossier:Mail:User", "SMTP-gebruiker", "text"),
        ("Weekmail", "Dossier:Mail:PasswordReference", "Verwijzing naar SMTP-wachtwoord", "text"),
        ("Weekmail", "Secrets:MailPassword", "Nieuw SMTP-wachtwoord", "password"),
        ("Weekmail", "Dossier:Mail:SendAt", "Verzendtijd op maandag", "time"),
        ("Webserver", "AllowedHosts", "Toegestane hostnamen", "text"),
        ("Webserver", "Kestrel:Endpoints:Https:Url", "HTTPS-luisteradres", "text"),
        ("Webserver", "Kestrel:Endpoints:Https:Certificate:Subject", "Certificaatnaam in Windows", "text"),
        ("Webserver", "Kestrel:Endpoints:Https:Certificate:Store", "Certificaatstore", "text"),
        ("Webserver", "Kestrel:Endpoints:Https:Certificate:Location", "Locatie van de certificaatstore", "text"),
        ("Webserver", "Kestrel:Endpoints:Https:Certificate:AllowInvalid", "Ongeldig certificaat toestaan", "bool"),
        ("Webserver", "Kestrel:Endpoints:Https:Certificate:Path", "Certificaatbestand", "file"),
        ("Webserver", "Kestrel:Endpoints:Https:Certificate:Password", "Nieuw certificaatwachtwoord", "password"),
        ("Webserver", "Administration:EditableFile", "Pad van dit configuratiebestand", "readonly"),
        ("Logging", "Logging:LogLevel:Default", "Algemeen logniveau", "text"),
        ("Logging", "Logging:LogLevel:Microsoft.AspNetCore", "ASP.NET Core-logniveau", "text"),
    ];

    public string FileName => Path.GetFileName(path);

    public ConfigurationDraft Read()
    {
        lock (gate)
        {
            var bytes = ReadBytes();
            return new(Describe(Parse(bytes)), Fingerprint(bytes));
        }
    }

    public Action Save(IReadOnlyDictionary<string, string> submitted, string revision)
    {
        lock (gate)
        {
            var original = ReadBytes();
            RequireRevision(revision, Fingerprint(original));
            var document = Parse(original);
            var changes = ApplyFields(document, Describe(document), submitted);

            if (changes.Count == 0) throw new ConfigurationEditException("Pas minstens één instelling aan.");
            Validate(document, changes);
            var bytes = Encoding.UTF8.GetBytes(document.ToJsonString(Formatting) + Environment.NewLine);
            Persist(bytes, revision);
            var updated = Fingerprint(bytes);
            return () =>
            {
                lock (gate)
                {
                    RequireRevision(updated, Fingerprint(ReadBytes()));
                    if (original is null) File.Delete(path);
                    else Persist(original, updated);
                }
            };
        }
    }

    public (OdooSettings Options, string Key) ReadOdooTest(IReadOnlyDictionary<string, string> submitted, string revision)
    {
        lock (gate)
        {
            var original = ReadBytes();
            RequireRevision(revision, Fingerprint(original));
            var document = Parse(original);
            var fields = Describe(document).Where(field => field.Group == "Odoo" && field.Key is not
                ("Dossier:Odoo:Users" or "Dossier:Odoo:PhotoGroupId" or "Dossier:Odoo:UseInDevelopment"));
            var changes = ApplyFields(document, fields, submitted);
            using var candidate = Merge(document, changes);
            var options = candidate.GetSection("Dossier:Odoo").Get<OdooSettings>() ?? new();
            var newKey = submitted.GetValueOrDefault("Secrets:OdooKey");
            if (!options.HasCatalogConnection(candidate) || options.TimeoutSeconds is < 1 or > 60)
                throw new ConfigurationEditException("Controleer het HTTPS-adres, de database, de technische gebruiker, de API-sleutel, de bedrijfs-ID's en de time-out.");
            if (string.IsNullOrEmpty(newKey) &&
                (!string.Equals(options.Url.TrimEnd('/'), settings.Odoo.Url.TrimEnd('/'), StringComparison.Ordinal) ||
                 !string.Equals(options.KeyReference, settings.Odoo.KeyReference, StringComparison.OrdinalIgnoreCase)))
                throw new ConfigurationEditException("Vul een API-sleutel in om een gewijzigd Odoo-adres of een gewijzigde sleutelverwijzing te testen.");

            return (options, candidate[options.KeyReference]!);
        }
    }

    private Dictionary<string, JsonNode?> ApplyFields(JsonObject document, IEnumerable<ConfigurationField> fields,
        IReadOnlyDictionary<string, string> submitted)
    {
        var changes = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields)
        {
            if (!field.Editable || !submitted.TryGetValue(field.Key, out var value) ||
                (field.Type == "password" ? value.Length == 0 : value.Trim() == field.Value)) continue;
            var parsed = ParseField(field, field.Type == "password" ? value : value.Trim());
            var key = field.Key switch
            {
                "Secrets:OdooKey" => ResolveSecret(document, "Dossier:Odoo:KeyReference", field.Key),
                "Secrets:MailPassword" => ResolveSecret(document, "Dossier:Mail:PasswordReference", field.Key),
                _ => field.Key
            };
            if (!changes.TryAdd(key, parsed))
                throw new ConfigurationEditException("Gebruik afzonderlijke verwijzingen voor de Odoo-sleutel en het SMTP-wachtwoord.");
            WriteProperty(document, key, parsed);
        }
        return changes;
    }

    private IReadOnlyList<ConfigurationField> Describe(JsonObject document)
    {
        return Fields.Where(field => development || field.Key != "Dossier:Odoo:UseInDevelopment").Select(field =>
        {
            var value = field.Key switch
            {
                "Dossier:Root" => ReadProperty(document, field.Key) is { } root ? Format(root, field.Type) : settings.Root,
                "Dossier:Data" => settings.Data,
                "Administration:EditableFile" => path,
                _ when field.Type == "password" => "",
                _ => ReadProperty(document, field.Key) is { } stored
                    ? Format(stored, field.Type) : ReadEffective(field.Key, field.Type)
            };
            var editable = field.Type != "readonly" && (!development || field.Group is "Dossier" or "Logging" or "Odoo");
            return new ConfigurationField(field.Key, field.Label, field.Group, field.Type, editable, value);
        }).ToArray();
    }

    private string ReadEffective(string key, string type) => type switch
    {
        "numbers" or "list" => string.Join('\n', current.GetSection(key).GetChildren().Select(item => item.Value)),
        "mapping" => string.Join('\n', current.GetSection(key).GetChildren().Select(item => item.Key + " = " + item.Value)),
        _ => NormalizeDisplay(current[key] ?? ReadProperty(Defaults, key)?.ToString() ?? "", type)
    };

    private static string Format(JsonNode value, string type) => value switch
    {
        JsonArray array => string.Join('\n', array.Select(item => item?.ToString())),
        JsonObject mapping => string.Join('\n', mapping.Select(item => item.Key + " = " + item.Value)),
        _ => NormalizeDisplay(value.ToString(), type)
    };

    private static string NormalizeDisplay(string value, string type) => type switch
    {
        "bool" => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ? "true" : "false",
        "photoformat" when Enum.TryParse<PhotoFileFormat>(value, true, out var format) && Enum.IsDefined(format) => format.ToString(),
        "time" when TimeOnly.TryParse(value, CultureInfo.InvariantCulture, out var time) => time.ToString("HH:mm", CultureInfo.InvariantCulture),
        _ => value
    };

    private static JsonNode ParseField(ConfigurationField field, string text)
    {
        var lines = text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        switch (field.Type)
        {
            case "photoformat" when text is nameof(PhotoFileFormat.Png) or nameof(PhotoFileFormat.Jpeg): return JsonValue.Create(text)!;
            case "bool" when bool.TryParse(text, out var flag): return JsonValue.Create(flag)!;
            case "number" when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number): return JsonValue.Create(number)!;
            case "time" when TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _): return JsonValue.Create(text)!;
            case "numbers" when lines.Length > 0:
                var ids = new JsonArray();
                foreach (var line in lines)
                    if (int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0) ids.Add(id);
                    else throw new ConfigurationEditException("Vul positieve gehele bedrijfs-ID's in.");
                return ids;
            case "list" when lines.All(ValidUpn):
                return new JsonArray(lines.Distinct(StringComparer.OrdinalIgnoreCase).Select(line => (JsonNode?)JsonValue.Create(line)).ToArray());
            case "mapping":
                var mapping = new JsonObject(NodeOptions);
                foreach (var line in lines)
                {
                    var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (pair.Length != 2 || !ValidUpn(pair[0]) || mapping.ContainsKey(pair[0]) ||
                        !int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out var userId) || userId <= 0)
                        throw new ConfigurationEditException("Vul voor elke Odoo-gebruiker een unieke UPN en een positief gebruikers-ID in.");
                    mapping.Add(pair[0], userId);
                }
                return mapping;
            case "text" or "password" or "folder" or "file" or "email" or "url":
                if (text.Length <= 4096 && !text.Any(char.IsControl)) return JsonValue.Create(text)!;
                break;
        }
        throw new ConfigurationEditException(string.Format(UiText.T("Controleer het veld {0}."), UiText.T(field.Label)));
    }

    private string ResolveSecret(JsonObject document, string reference, string fallback)
    {
        var key = ReadProperty(document, reference)?.ToString() ?? current[reference] ?? fallback;
        if (!key.StartsWith("Secrets:", StringComparison.OrdinalIgnoreCase) ||
            key.Split(':').Any(part => part.Length == 0 || part.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.'))))
            throw new ConfigurationEditException("Gebruik bij opslaan via de app een sleutelverwijzing onder Secrets.");
        return key;
    }

    private static bool ValidUpn(string value) =>
        value.Length is > 2 and <= 254 && value.Count(ch => ch == '@') == 1 &&
        !value.StartsWith('@') && !value.EndsWith('@') &&
        !value.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || ch == ':');

    private ConfigurationManager Merge(JsonObject document, Dictionary<string, JsonNode?> changes)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document.ToJsonString()));
        var merged = new ConfigurationManager();
        var fallback = current.AsEnumerable().Where(entry => !changes.Keys.Any(key =>
            entry.Key.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase)));
        merged.AddInMemoryCollection(fallback);
        merged.AddJsonStream(stream);
        return merged;
    }

    private void Validate(JsonObject document, Dictionary<string, JsonNode?> changes)
    {
        using var merged = Merge(document, changes);
        var candidate = merged.GetSection("Dossier").Get<Settings>() ?? new();
        if (!candidate.HasValidLimits())
            throw new ConfigurationEditException("Controleer het fotoformaat, de uploadlimieten, poorten en controle-intervallen.");

        if (changes.ContainsKey("Dossier:Root"))
        {
            var sandbox = Directory.GetParent(settings.Data)?.FullName;
            if (!Path.IsPathFullyQualified(candidate.Root) || development &&
                (sandbox is null || !ServerFolders.Within(candidate.Root, sandbox)))
                throw new ConfigurationEditException("Kies een geldig dossierpad. In Development moet het onder .local liggen.");
            try { new DossierStore(candidate).Probe(); }
            catch (ShareException) { throw new ConfigurationEditException("De app kan de gekozen dossiermap niet bereiken."); }
        }

        if (development)
        {
            if (candidate.Odoo.UseInDevelopment && !candidate.Odoo.HasCatalogConnection(merged))
                throw new ConfigurationEditException("Vul een HTTPS-adres, database, technische gebruiker, API-sleutel en bedrijfs-ID in voor Odoo.");
            return;
        }
        if (!candidate.Odoo.HasCatalogConnection(merged) || candidate.Odoo.PhotoGroupId <= 0 ||
            Uri.CheckHostName(candidate.Directory.Host) == UriHostNameType.Unknown ||
            Uri.CheckHostName(candidate.Directory.UpnSuffix) == UriHostNameType.Unknown)
            throw new ConfigurationEditException("Controleer het dossierpad en de instellingen van Odoo en LDAPS.");

        if (candidate.Mail.Port is < 1 or > 65535 || candidate.Mail.Enabled &&
            (Uri.CheckHostName(candidate.Mail.Host) == UriHostNameType.Unknown ||
             !System.Net.Mail.MailAddress.TryCreate(candidate.Mail.From, out _) ||
             !System.Net.Mail.MailAddress.TryCreate(candidate.Mail.To, out _) ||
             candidate.Mail.User.Length > 0 && (!candidate.Mail.StartTls ||
                 string.IsNullOrWhiteSpace(merged[candidate.Mail.PasswordReference]))))
            throw new ConfigurationEditException("Controleer de SMTP-instellingen en de verwijzing naar het mailwachtwoord.");
    }

    private static JsonNode? ReadProperty(JsonObject root, string key)
    {
        JsonNode? node = root;
        foreach (var part in key.Split(':'))
        {
            node = node is JsonObject obj
                ? obj.FirstOrDefault(pair => pair.Key.Equals(part, StringComparison.OrdinalIgnoreCase)).Value : null;
        }
        return node;
    }

    private static void WriteProperty(JsonObject root, string key, JsonNode value)
    {
        var parts = key.Split(':');
        var node = root;
        foreach (var part in parts[..^1])
        {
            if (node[part] is not JsonObject) node[part] = new JsonObject(NodeOptions);
            node = node[part]!.AsObject();
        }
        node[parts[^1]] = value;
    }

    private static JsonObject Parse(byte[]? bytes)
    {
        if (bytes is null) return new(NodeOptions);
        using var reader = new StreamReader(new MemoryStream(bytes));
        return JsonNode.Parse(reader.ReadToEnd(), NodeOptions, DocumentOptions) as JsonObject ??
            throw new ConfigurationEditException("Het configuratiebestand bevat geen JSON-object.");
    }

    private byte[]? ReadBytes()
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private string Fingerprint(byte[]? bytes) =>
        bytes is null ? "missing" : Convert.ToHexString(HMACSHA256.HashData(revisionKey, bytes));

    private static void RequireRevision(string expected, string latest)
    {
        if (expected != latest)
            throw new ConfigurationEditException("Het bestand is ondertussen gewijzigd. Open de pagina opnieuw en vergelijk je wijzigingen.");
    }

    private void Persist(byte[] bytes, string revision)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".digdoss-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            var beforeReplace = ReadBytes();
            RequireRevision(revision, Fingerprint(beforeReplace));
            if (beforeReplace is null) File.Move(temporary, path);
            else File.Replace(temporary, path, destinationBackupFileName: null);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
