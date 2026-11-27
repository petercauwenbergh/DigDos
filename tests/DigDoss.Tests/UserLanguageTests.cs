using System.Globalization;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DigDoss.Tests;

public sealed class UserLanguageTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "digdoss-language-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void PreferenceSurvivesAServiceRestartAndIsSpecificToEachUser()
    {
        Directory.CreateDirectory(folder);
        var settings = new Settings { Data = folder };
        var languages = new UserLanguages(settings);
        Assert.Equal(AppLanguages.Default, languages.Read("local:foto"));
        Assert.True(languages.Save("local:foto", "fr-BE"));
        Assert.True(languages.Save("someone@example.invalid", "en-GB"));
        Assert.False(languages.Save("local:foto", "xx-ZZ"));

        var restarted = new UserLanguages(settings);
        Assert.Equal("fr-BE", restarted.Read("local:foto"));
        Assert.Equal("en-GB", restarted.Read("someone@example.invalid"));
        Assert.Equal("nl-BE", restarted.Read("local:lezer"));
    }

    [Theory]
    [InlineData("nl-BE", "Zoeken")]
    [InlineData("fr-BE", "Rechercher")]
    [InlineData("en-GB", "Search")]
    public void UsesRequestedInterfaceLanguage(string language, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Assert.Equal(expected, UiText.T("Zoeken"));
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }
}

