using Microsoft.Extensions.FileProviders;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace DigDoss.Tests;

public sealed class LocalAccountsTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "digdoss-users-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void LocalCredentialsAreHashedAndResetInvalidatesStamp()
    {
        Directory.CreateDirectory(folder);
        var store = new LocalAccounts(new Settings { Data = folder }, new TestEnvironment());
        Assert.Empty(store.List());
        store.Create("scanner", "KiesSterk25#Een", AccountRole.Reader);
        var original = Assert.IsType<LocalAccount>(store.Verify("scanner", "KiesSterk25#Een"));
        using (var db = new SqliteConnection($"Data Source={Path.Combine(folder, "users.db")}"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT password FROM accounts";
            Assert.NotEqual("KiesSterk25#Een", (string)cmd.ExecuteScalar()!);
        }
        store.Update("scanner", "NieuwSterk25#Twee", AccountRole.Photo, true, "ad@example.invalid");
        Assert.Null(store.Verify("scanner", "KiesSterk25#Een"));
        var changed = Assert.IsType<LocalAccount>(store.Verify("scanner", "NieuwSterk25#Twee"));
        Assert.NotEqual(original.Stamp, changed.Stamp);
        Assert.Equal(AccountRole.Photo, changed.Role);
        store.Update("scanner", null, AccountRole.Photo, false, "ad@example.invalid");
        Assert.Null(store.Verify("scanner", "NieuwSterk25#Twee"));
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "DigDoss.Tests";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }
}
