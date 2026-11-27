using System.Security.Cryptography;
using DigDoss;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DigDoss.Tests;

public sealed class DossierTests : IDisposable
{
    private const string Key = "901501174";
    private const string Name = Key + ".png";
    private const string Archive = Key + "_1.png";
    private static readonly Product Product = new(1, "9015-01174", "BAR-01", "Beugel", 1);
    private readonly string folder = Path.Combine(Path.GetTempPath(), "digdoss-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DossierStore store;
    private readonly Audit audit;
    private readonly Settings settings;
    private readonly Rights rights = new();

    public DossierTests()
    {
        settings = new Settings { Root = Path.Combine(folder, "dossiers"), Data = Path.Combine(folder, "data") };
        Directory.CreateDirectory(settings.Root);
        Directory.CreateDirectory(settings.Data);
        store = new(settings);
        audit = new(settings);
    }

    [Theory]
    [InlineData("9015-01174", "901501174")]
    [InlineData("0012-00003", "001200003")]
    [InlineData("901501174", "901501174")]
    [InlineData("../12.png", null)]
    [InlineData("１２３４-１２３４５", null)]
    public void NormalizesOnlySupportedReferences(string input, string? expected) => Assert.Equal(expected, Article.Normalize(input));

    [Fact]
    public void MissingAndEmptyAreDistinctAndUseExactGroupPath()
    {
        Assert.False(store.List(Key).Exists);
        var path = store.DirectoryFor(Key, create: true)!;
        Assert.Equal(Path.Combine(settings.Root, "90G", Product.Reference), path);
        Assert.True(store.List(Key).Exists);
        Assert.Empty(store.List(Key).Files);
        Assert.Null(store.Open(Key, "../voorbeeld.pdf"));
        Assert.Null(store.Open(Key, "abc.txt:stream"));
        Directory.Move(settings.Root, settings.Root + "-away");
        Assert.Throws<ShareException>(() => store.List(Key));
    }

    [Fact]
    public async Task DemoFindsExistingDashedFolderWithoutSeededProduct()
    {
        const string reference = "3500-00010";
        const string article = "350000010";
        const string file = "35000010.jpg";
        var existing = Path.Combine(settings.Root, "35G", reference);
        Directory.CreateDirectory(existing);
        File.WriteAllBytes(Path.Combine(existing, file), [11, 22]);

        var host = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = Environments.Development,
            ContentRootPath = folder,
            DisableDefaults = true
        });
        using var app = host.Build();
        var source = new DemoSource(host.Environment, store);
        var found = Assert.Single(await source.Find(reference, default));
        Assert.Equal(reference, found.Reference);
        Assert.Equal(found, Assert.Single(await source.Find(article, default)));
        Assert.Empty(await source.Find("3500-00011", default));
        Assert.Equal(file, Assert.Single(store.List(article).Files).Name);
        var opened = store.Open(article, file);
        Assert.NotNull(opened);
        using var image = opened.Value.Stream;
        Assert.Equal(11, image.ReadByte());
        Assert.Equal(existing, store.DirectoryFor(article, create: true));
        Assert.False(Directory.Exists(Path.Combine(settings.Root, "35G", article)));
    }

    [Fact]
    public void NormalizedFolderKeepsPriorityWhenBothSpellingsExist()
    {
        var group = Path.Combine(settings.Root, "90G");
        var normalized = Directory.CreateDirectory(Path.Combine(group, Key)).FullName;
        var formatted = Path.Combine(group, Product.Reference);
        Assert.Equal(normalized, store.DirectoryFor(Key, create: true));
        Assert.False(Directory.Exists(formatted));
        Directory.CreateDirectory(formatted);
        Assert.Equal(normalized, store.DirectoryFor(Key));
    }

    [Fact]
    public async Task FirstReplacementDuplicatesAndBusyArchiveNames()
    {
        var uploads = Uploads();
        var first = Guid.NewGuid();
        Assert.Equal(200, (await Post(uploads, first, 11)).Status);
        var path = store.DirectoryFor(Key)!;
        Assert.Equal(11, File.ReadAllBytes(Path.Combine(path, Name))[0]);
        Assert.Equal(200, (await Post(uploads, first, 12)).Status);
        Assert.Single(store.List(Key).Files);
        Assert.Equal(200, (await Post(uploads, Guid.NewGuid(), 21)).Status);
        Assert.Equal(11, File.ReadAllBytes(Path.Combine(path, Archive))[0]);
        Assert.Equal(200, (await Post(uploads, Guid.NewGuid(), 31)).Status);
        Assert.Equal(21, File.ReadAllBytes(Path.Combine(path, Key + "_2.png"))[0]);
        Assert.Equal(31, File.ReadAllBytes(Path.Combine(path, Name))[0]);
        Assert.Equal(3, audit.Week(BelgianTime.Week(DateTimeOffset.UtcNow)).Count(r => r.Result == "Geslaagd"));
    }

    [Fact]
    public async Task JpegUploadCreatesFolderAndArchivesOnlyPreviousJpeg()
    {
        var service = Uploads();
        settings.PhotoFormat = PhotoFileFormat.Jpeg;
        var first = Guid.NewGuid();
        Assert.False(store.List(Key).Exists);
        Assert.Equal(Key + ".jpg", (await Post(service, first, 11)).File);
        var path = store.DirectoryFor(Key)!;
        Assert.Equal(Path.Combine(settings.Root, "90G", Product.Reference), path);

        settings.PhotoFormat = PhotoFileFormat.Png;
        Assert.Equal(Key + ".png", (await Post(service, Guid.NewGuid(), 21)).File);
        Assert.Equal(Key + ".jpg", (await Post(service, first, 99)).File);

        settings.PhotoFormat = PhotoFileFormat.Jpeg;
        Assert.Equal(Key + ".jpg", (await Post(service, Guid.NewGuid(), 31)).File);
        Assert.Equal(11, File.ReadAllBytes(Path.Combine(path, Key + "_1.jpg"))[0]);
        Assert.Equal(21, File.ReadAllBytes(Path.Combine(path, Key + ".png"))[0]);
        Assert.Equal(31, File.ReadAllBytes(Path.Combine(path, Key + ".jpg"))[0]);
        Assert.Equal(Key + ".jpg", store.List(Key).Files[0].Name);
    }

    [Fact]
    public async Task RecoveryUsesTheFormatRecordedAtUploadTime()
    {
        var path = store.DirectoryFor(Key, create: true)!;
        byte[] image = [5, 6, 7];
        var id = Guid.NewGuid();
        Assert.True(audit.Start(new(id, "foto", Key, Hash(image), null, null, "pending", PhotoFileFormat.Jpeg)));
        File.WriteAllBytes(DossierStore.Temp(path, id), image);

        await Uploads(new Audit(settings)).Recover(default);

        Assert.Equal("saved", audit.Get(id)?.State);
        Assert.Equal(image, File.ReadAllBytes(Path.Combine(path, Key + ".jpg")));
        Assert.False(File.Exists(Path.Combine(path, Key + ".png")));
    }

    [Fact]
    public void ExistingUploadJournalDefaultsToPngAfterMigration()
    {
        var id = Guid.NewGuid();
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(settings.Data, "audit.db")}"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                CREATE TABLE uploads (
                    id TEXT PRIMARY KEY, user TEXT NOT NULL, article TEXT NOT NULL, new_hash TEXT NOT NULL,
                    old_hash TEXT, archive TEXT, state TEXT NOT NULL);
                INSERT INTO uploads VALUES ($id,'foto',$article,'hash',NULL,NULL,'saved');
                """;
            command.Parameters.AddWithValue("$id", id.ToString("N"));
            command.Parameters.AddWithValue("$article", Key);
            command.ExecuteNonQuery();
        }

        Assert.Equal(Key + ".png", audit.Get(id)?.Name);
    }

    [Fact]
    public async Task UploadIdCannotCreateADossierForADifferentArticle()
    {
        var uploads = Uploads();
        var id = Guid.NewGuid();
        Assert.Equal(200, (await Post(uploads, id, 11)).Status);
        var other = Product with { Id = 2, Reference = "0012-00003" };
        var input = new FormFile(new MemoryStream([42]), 0, 1, "photo", "test.png");
        Assert.Equal(409, (await uploads.Upload(id, "foto", other, input, default)).Status);
        Assert.False(store.List("001200003").Exists);
    }

    [Fact]
    public async Task DeniedAndUnavailableNeverCreateTheArticleDirectory()
    {
        var uploads = Uploads();
        rights.Value = PhotoRight.Denied;
        Assert.Equal(403, (await Post(uploads, Guid.NewGuid(), 11)).Status);
        rights.Value = PhotoRight.Unavailable;
        Assert.Equal(503, (await Post(uploads, Guid.NewGuid(), 11)).Status);
        Assert.False(store.List(Key).Exists);
        Assert.All(audit.Week(BelgianTime.Week(DateTimeOffset.UtcNow)), r => Assert.Equal("Geweigerd", r.Result));
    }

    [Fact]
    public async Task RevokedDuringProcessingDeniesBeforeWriting()
    {
        rights.Checks = new([PhotoRight.Allowed, PhotoRight.Denied]);
        Assert.Equal(403, (await Post(Uploads(), Guid.NewGuid(), 11)).Status);
        Assert.False(store.List(Key).Exists);
    }

    [Fact]
    public async Task ConcurrentRequestsKeepEveryPhotoAndPublishRepeatedIdOnce()
    {
        var uploads = Uploads();
        var ids = Enumerable.Range(1, 8).Select(i => ((byte)i, Guid.NewGuid())).ToArray();
        var parallel = ids.SelectMany(p => Enumerable.Range(0, 2).Select(_ => Task.Run(() => Post(uploads, p.Item2, p.Item1))));
        Assert.All(await Task.WhenAll(parallel), response => Assert.Equal(200, response.Status));
        var path = store.DirectoryFor(Key)!;
        var values = Directory.GetFiles(path).Select(f => File.ReadAllBytes(f)[0]).Order().ToArray();
        Assert.Equal(ids.Select(i => i.Item1), values);
    }

    [Theory]
    [InlineData("archived")]
    [InlineData("published")]
    [InlineData("incomplete")]
    [InlineData("conflict")]
    public async Task RestartReconcilesInterruptedOperations(string stage)
    {
        var path = store.DirectoryFor(Key, create: true)!;
        byte[] old = [11];
        byte[] photo = [12];
        var id = Guid.NewGuid();
        var plan = new UploadPlan(id, "foto", Key, Hash(photo), Hash(old), Archive, "pending");
        Assert.True(audit.Start(plan));
        File.WriteAllBytes(Path.Combine(path, Archive), old);
        if (stage is "archived" or "conflict") File.WriteAllBytes(DossierStore.Temp(path, id), photo);
        if (stage == "published") File.WriteAllBytes(Path.Combine(path, Name), photo);
        if (stage == "conflict") File.WriteAllBytes(Path.Combine(path, Name), [99]);

        await Uploads(new Audit(settings)).Recover(default);

        var state = stage switch { "incomplete" => "rolledback", "conflict" => "conflict", _ => "saved" };
        Assert.Equal(state, audit.Get(id)?.State);
        Assert.Equal(stage switch { "incomplete" => 11, "conflict" => 99, _ => 12 }, File.ReadAllBytes(Path.Combine(path, Name))[0]);
        Assert.Equal(stage != "incomplete", File.Exists(Path.Combine(path, Archive)));
        Assert.Equal(stage == "conflict", File.Exists(DossierStore.Temp(path, id)));
        Assert.DoesNotContain(store.List(Key).Files, f => f.Name.EndsWith(".tmp"));
    }

    [Fact]
    public void IsoWeekUsesBelgianMidnightAndMailStartsDisabled()
    {
        Assert.Equal("2021-W01", BelgianTime.Week(DateTimeOffset.Parse("2021-01-03T23:30:00Z")));
        Assert.Equal("2020-W53", BelgianTime.PreviousWeek(DateTimeOffset.Parse("2021-01-03T23:30:00Z")));
        var spring = BelgianTime.Next(DateTimeOffset.Parse("2026-03-28T23:00:00Z"), new(2, 0));
        Assert.Equal(3, spring.Hour);
        Assert.Equal("2026-W13", BelgianTime.PreviousWeek(DateTimeOffset.Parse("2026-03-29T22:30:00Z")));
        var autumn = BelgianTime.Next(DateTimeOffset.Parse("2026-10-25T01:10:00Z"), new(2, 20));
        Assert.Equal(26, autumn.Day);
        Assert.False(new Settings().Mail.Enabled);
        var csv = Audit.Csv([new("now","=1+1","001200003","a;b","a\"b","Mislukt","reden","id")]);
        Assert.Contains("\"'=1+1\"", csv);
        Assert.Contains("\"a;b\"", csv);
        Assert.Contains("\"a\"\"b\"", csv);
    }

    private static string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value));
    private PhotoUploads Uploads(Audit? journal = null) => new(store, new SmallPhoto(), rights, journal ?? audit, NullLogger<PhotoUploads>.Instance, settings);

    private static Task<UploadResult> Post(PhotoUploads uploads, Guid id, byte value) =>
        uploads.Upload(id, "foto", Product, new FormFile(new MemoryStream([value]), 0, 1, "photo", "test.png"), default);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(folder, recursive: true);
    }

    private sealed class Rights : IPhotoRights
    {
        public PhotoRight Value { get; set; } = PhotoRight.Allowed;
        public Queue<PhotoRight>? Checks { get; set; }
        public Task<PhotoRight> Check(string user, Product product, CancellationToken ct) =>
            Task.FromResult(Checks is null ? Value : Checks.Dequeue());
    }

    private sealed class SmallPhoto : IPhotoProcessor
    {
        public async Task<MemoryStream> Encode(IFormFile file, CancellationToken ct)
        {
            using var input = file.OpenReadStream();
            var output = new MemoryStream();
            await input.CopyToAsync(output, ct);
            output.Position = 0;
            return output;
        }
    }
}
