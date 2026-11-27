using Microsoft.Extensions.Configuration;
using System.Text.Json.Nodes;
using Xunit;

namespace DigDoss.Tests;

public sealed class ConfigurationEditorTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "digdoss-admin-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void SavePreservesOtherFieldsAndCanRollBack()
    {
        const string original = """
            { "AllowedHosts": "localhost", "Dossier": { "ProbeSeconds": 3, "MaxWidth": 4000 }, "Secrets": { "OdooKey": "test-token" } }
            """;
        var path = Prepare(original);
        var editor = new ConfigurationEditor(path, true, new ConfigurationBuilder().Build(), new());
        var draft = editor.Read();
        Assert.Equal("", draft.Fields.Single(f => f.Key == "Secrets:OdooKey").Value);
        var restore = editor.Save(new Dictionary<string, string> { ["Dossier:ProbeSeconds"] = "5" }, draft.Revision);
        var actual = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(5, actual["Dossier"]!["ProbeSeconds"]!.GetValue<int>());
        Assert.Equal(4000, actual["Dossier"]!["MaxWidth"]!.GetValue<int>());
        Assert.Equal("localhost", actual["AllowedHosts"]!.GetValue<string>());
        Assert.Equal("test-token", actual["Secrets"]!["OdooKey"]!.GetValue<string>());
        Assert.Throws<ConfigurationEditException>(() =>
            editor.Save(new Dictionary<string, string> { ["Dossier:ProbeSeconds"] = "6" }, draft.Revision));
        restore();
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("Dossier:Configured", "true")]
    [InlineData("Dossier:ProbeSeconds", "0")]
    [InlineData("Dossier:ProbeSeconds", "ten")]
    [InlineData("Dossier:RefreshAt", "30:90")]
    [InlineData("Dossier:Directory:Host", "dc.example.invalid")]
    [InlineData("Dossier:Odoo:UseInDevelopment", "true")]
    public void RefusesProtectedKeysAndInvalidValues(string field, string value)
    {
        const string original = """{ "Dossier": { "ProbeSeconds": 3 } }""";
        var path = Prepare(original);
        var editor = new ConfigurationEditor(path, true, new ConfigurationBuilder().Build(), new());
        Assert.Throws<ConfigurationEditException>(() =>
            editor.Save(new Dictionary<string, string> { [field] = value }, editor.Read().Revision));
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void DevelopmentSavesOdooSettingsAndKeepsTheKeyMasked()
    {
        var path = Prepare("""{ "Dossier": { "ProbeSeconds": 3 } }""");
        var editor = new ConfigurationEditor(path, true, new ConfigurationBuilder().Build(), new());
        var draft = editor.Read();
        Assert.Contains(draft.Fields, field => field.Key == "Dossier:Odoo:Url" && field.Editable);
        Assert.Contains(draft.Fields, field => field.Key == "Secrets:OdooKey" && field.Editable);
        editor.Save(new Dictionary<string, string>
        {
            ["Dossier:Odoo:Url"] = "https://odoo.example.invalid",
            ["Dossier:Odoo:Database"] = "demo",
            ["Dossier:Odoo:User"] = "api",
            ["Dossier:Odoo:CompanyIds"] = "1",
            ["Dossier:Odoo:UseInDevelopment"] = "true",
            ["Secrets:OdooKey"] = "test-key"
        }, draft.Revision);

        var stored = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("demo", stored["Dossier"]!["Odoo"]!["Database"]!.GetValue<string>());
        Assert.True(stored["Dossier"]!["Odoo"]!["UseInDevelopment"]!.GetValue<bool>());
        Assert.Equal("test-key", stored["Secrets"]!["OdooKey"]!.GetValue<string>());
        Assert.Equal("", editor.Read().Fields.Single(f => f.Key == "Secrets:OdooKey").Value);
    }

    [Fact]
    public void OdooTestUsesDraftValuesWithoutSavingOrSendingTheStoredKeyToAnotherAddress()
    {
        const string original = """
            { "Dossier": { "Odoo": { "Url": "https://odoo.example.invalid", "Database": "demo",
                "User": "api", "CompanyIds": [1, 2] } }, "Secrets": { "OdooKey": "stored-key" } }
            """;
        var path = Prepare(original);
        var configuration = new ConfigurationBuilder().AddJsonFile(path).Build();
        var settings = configuration.GetSection("Dossier").Get<Settings>()!;
        var editor = new ConfigurationEditor(path, true, configuration, settings);
        var revision = editor.Read().Revision;
        var fields = new Dictionary<string, string>
        {
            ["Dossier:Odoo:Database"] = "draft",
            ["Dossier:Odoo:CompanyIds"] = "3",
            ["Secrets:OdooKey"] = ""
        };
        var (options, key) = editor.ReadOdooTest(fields, revision);
        Assert.Equal("draft", options.Database);
        Assert.Equal(new[] { 3 }, options.CompanyIds);
        Assert.Equal("stored-key", key);

        fields["Dossier:Odoo:Url"] = "https://another.example.invalid";
        Assert.Throws<ConfigurationEditException>(() => editor.ReadOdooTest(fields, revision));
        fields["Secrets:OdooKey"] = "new-key";
        Assert.Equal("new-key", editor.ReadOdooTest(fields, revision).Key);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void ProductionExposesHostFieldsAndNeverReturnsSecretValues()
    {
        var path = Prepare("""
            { "Dossier": { "Odoo": { "Url": "https://trusted.example.invalid" } },
              "Secrets": { "OdooKey": "test-key" } }
            """);
        var editor = new ConfigurationEditor(path, false, new ConfigurationBuilder().Build(), new());
        var fields = editor.Read().Fields;
        Assert.Contains(fields, f => f.Key == "Dossier:Odoo:Url" && f.Editable && f.Value == "https://trusted.example.invalid");
        Assert.Contains(fields, f => f.Key == "Secrets:OdooKey" && f.Editable && f.Value == "");
        Assert.DoesNotContain(fields, f => f.Value == "test-key");
    }

    [Fact]
    public void StoresNewSecretUnderItsConfiguredReference()
    {
        var path = Prepare("""
            {
                "Dossier": {
                    "Odoo": { "Url": "https://odoo.example.invalid", "Database": "test", "User": "api",
                        "PhotoGroupId": 3, "CompanyIds": [1], "KeyReference": "Secrets:Old" },
                    "Directory": { "Host": "ad.example.invalid", "UpnSuffix": "example.invalid" }
                },
                "Secrets": { "Old": "old-key" }
            }
            """);
        var editor = new ConfigurationEditor(path, false, new ConfigurationBuilder().Build(), new());
        editor.Save(new Dictionary<string, string>
        {
            ["Dossier:Odoo:KeyReference"] = "Secrets:New",
            ["Secrets:OdooKey"] = "new-key"
        }, editor.Read().Revision);
        var secrets = JsonNode.Parse(File.ReadAllText(path))!["Secrets"]!;
        Assert.Equal("old-key", secrets["Old"]!.GetValue<string>());
        Assert.Equal("new-key", secrets["New"]!.GetValue<string>());
    }

    private string Prepare(string json)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "appsettings.local.json");
        File.WriteAllText(path, json);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
