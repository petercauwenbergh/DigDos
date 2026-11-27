using System.Globalization;
using System.Resources;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Localization;
using Microsoft.Data.Sqlite;

namespace DigDoss;

public static class AppLanguages
{
    public const string Default = "nl-BE";
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [Default] = "Nederlands",
        ["fr-BE"] = "Français",
        ["en-GB"] = "English"
    };
    public static string Current => Labels.ContainsKey(CultureInfo.CurrentUICulture.Name) ? CultureInfo.CurrentUICulture.Name : Default;

    public static RequestLocalizationOptions RequestOptions()
    {
        var cultures = Labels.Keys.Select(CultureInfo.GetCultureInfo).ToList();
        return new()
        {
            DefaultRequestCulture = new(Default),
            SupportedCultures = cultures,
            SupportedUICultures = cultures,
            RequestCultureProviders =
            [
                new CustomRequestCultureProvider(context =>
                {
                    var user = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
                    var language = user is null ? Default :
                        context.RequestServices.GetRequiredService<UserLanguages>().Read(user);
                    return Task.FromResult<ProviderCultureResult?>(new(language));
                })
            ]
        };
    }
}

public sealed class UserLanguages(Settings settings)
{
    private readonly object gate = new();
    private bool initialized;

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(settings.Data, "preferences.db")
        }.ToString());
        try
        {
            db.Open();
            lock (gate)
            {
                if (initialized) return db;
                using var schema = db.CreateCommand();
                schema.CommandText = "CREATE TABLE IF NOT EXISTS preferences (user TEXT PRIMARY KEY, language TEXT NOT NULL)";
                schema.ExecuteNonQuery();
                initialized = true;
            }
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    public string Read(string user)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT language FROM preferences WHERE user=$user";
        command.Parameters.AddWithValue("$user", user);
        return command.ExecuteScalar() is string language && AppLanguages.Labels.ContainsKey(language)
            ? language : AppLanguages.Default;
    }

    public bool Save(string user, string language)
    {
        if (!AppLanguages.Labels.TryGetValue(language, out _)) return false;
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "INSERT INTO preferences VALUES ($user,$language) ON CONFLICT(user) DO UPDATE SET language=excluded.language";
        command.Parameters.AddWithValue("$user", user);
        command.Parameters.AddWithValue("$language", CultureInfo.GetCultureInfo(language).Name);
        command.ExecuteNonQuery();
        return true;
    }
}

public static class UiText
{
    private static readonly ResourceManager Resources = new("DigDoss.Resources.AppText", typeof(UiText).Assembly);

    public static string T(string text) => Resources.GetString(text, CultureInfo.CurrentUICulture) ?? text;

    public static string BrowserMessages() => JsonSerializer.Serialize(BrowserKeys.ToDictionary(key => key, T));

    private static readonly string[] BrowserKeys =
    [
        "Voer een geldige barcode of artikelnummer in.", "Het voorbeeld kon niet worden geladen.", "PDF openen",
        "Bestand downloaden", "PDF laden…", "Vorige PDF-pagina", "Volgende PDF-pagina", "Pagina {0} van {1}",
        "PDF-voorbeeld niet beschikbaar.", "Open de camera-app om een foto te nemen.",
        "Chrome heeft geen cameratoegang. Open de camera-app of geef de site toegang.",
        "De camera kon niet worden geopend. Probeer de camera-app.", "De opname lukte niet. Probeer de camera-app.",
        "Opslaan…", "Opgeslagen", "Bevestigen", "Je sessie is verlopen. Meld je aan in een nieuw tabblad en probeer opnieuw.",
        "Opslaan is tijdelijk niet gelukt. Probeer opnieuw.", "De verbinding is onderbroken. Probeer dezelfde opname opnieuw te versturen.",
        "Online", "Offline modus", "Beperkt beschikbaar", "Systeemstatus", "Bereikbaar", "Onbereikbaar", "Onbekend",
        "Afgesloten sessie", "Meld je opnieuw aan om de systeemstatus op te vragen.", "De achterliggende systemen hebben een onbekende status.",
        "Artikelen uit de cache en hun bestanden zijn beschikbaar. Nieuwe artikelen en fotorechten vereisen Odoo.",
        "Dossierbestanden zijn tijdelijk onbeschikbaar. Artikelinformatie kan beschikbaar blijven.",
        "Odoo is onbereikbaar en er zijn geen beschikbare artikelen in de cache.", "Artikelen zoeken en dossierbestanden bekijken.",
        "Bij dit artikel kun je een foto toevoegen.", "Het fotorecht voor dit artikel kon niet worden gecontroleerd.",
        "De server controleert de verbindingen.", "Webserver", "Dossieropslag", "Laatste controle", "Laatste catalogusvernieuwing",
        "Artikelen in cache", "Catalogus", "Laatste vernieuwing mislukt", "Eerste lading bezig", "Leeg", "Beschikbaar", "Tijdelijk onbeschikbaar",
        "Bovenliggende map", "De map is niet bereikbaar. Typ een ander serverpad.",
        "Controleer of de app terug bereikbaar is. Gebruik het nieuwe adres als je het HTTPS-adres wijzigde.",
        "Toepassen is niet gelukt.", "Instellingen opgeslagen. De app start opnieuw…",
        "Odoo-verbinding wordt getest…", "De Odoo-test kon geen resultaat ophalen."
    ];
}

