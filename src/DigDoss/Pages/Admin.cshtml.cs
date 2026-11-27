using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;

namespace DigDoss.Pages;

[RequestFormLimits(ValueLengthLimit = 32768, ValueCountLimit = 100)]
[RequestSizeLimit(128 * 1024)]
public sealed class AdminModel(ConfigurationEditor editor, LocalAccounts accounts, ServerFolders folders,
    RestartCoordinator coordinator, RestartState restart, IHostEnvironment environment, IConfiguration configuration,
    IHttpClientFactory clients, ILogger<AdminModel> log) : PageModel
{
    public string FileName => editor.FileName;
    public string Revision { get; private set; } = "";
    public IReadOnlyList<ConfigurationField> Fields { get; private set; } = [];
    public IReadOnlyList<LocalAccount> Accounts { get; private set; } = [];
    public string[] AdAdministrators => configuration.GetSection("Administration:Users").Get<string[]>() ?? [];
    public bool Applying { get; private set; }
    public bool Applied { get; private set; }
    public bool Development => environment.IsDevelopment();
    public string? StartupError => restart.Error;
    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public void OnGet(bool applied)
    {
        Applied = applied && StartupError is null;
        Load();
    }

    public IActionResult OnPostApply(string revision)
    {
        var changes = ConfigurationInput();
        try
        {
            if (!Actor.StartsWith(LocalAccounts.Prefix, StringComparison.Ordinal) &&
                changes.TryGetValue("Administration:Users", out var admins) &&
                !admins.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Contains(Actor, StringComparer.OrdinalIgnoreCase) &&
                !accounts.List().Any(account => account.Enabled && account.Role == AccountRole.Administrator))
                throw new ConfigurationEditException("Laat minstens één actief beheeraccount achter.");

            coordinator.Apply(() => editor.Save(changes, revision), Response);
            Applying = true;
            log.LogInformation("Configuratie toegepast door {User}.", Actor);
        }
        catch (ConfigurationEditException ex) { ModelState.AddModelError("", UiText.T(ex.Message)); }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            ModelState.AddModelError("", UiText.T("Controleer de waarden in de configuratievelden."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Configuratiebestand kon niet worden opgeslagen.");
            ModelState.AddModelError("", UiText.T("Opslaan is mislukt. Controleer of de app schrijfrecht heeft op de configuratiemap."));
        }
        if (Request.Headers["X-DigDoss-Apply"] == "1")
        {
            var error = ModelState.Values.SelectMany(value => value.Errors).FirstOrDefault()?.ErrorMessage;
            return new JsonResult(new { pending = Applying, error }) { StatusCode = Applying ? 202 : 400 };
        }
        Load(Applying ? null : changes, Applying ? null : revision);
        return Page();
    }

    public IActionResult OnGetApplyStatus() =>
        new JsonResult(new { pending = coordinator.Requested, error = restart.Error });

    public async Task<IActionResult> OnPostTestOdooAsync(string revision, CancellationToken ct)
    {
        string message;
        bool success = false;
        try
        {
            var (options, key) = editor.ReadOdooTest(ConfigurationInput(), revision);
            using var credentials = new ConfigurationManager();
            credentials[options.KeyReference] = key;
            using var http = clients.CreateClient("Odoo");
            http.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
            await new OdooClient(http, new Settings { Odoo = options }, credentials).Probe(ct);
            message = "Odoo-verbinding geslaagd. Producten zijn leesbaar.";
            success = true;
        }
        catch (ConfigurationEditException ex) { message = ex.Message; }
        catch (UpstreamException) { message = "Odoo-test mislukt. Controleer de verbinding, aanmeldgegevens en productrechten."; }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or
            FormatException or IOException or UnauthorizedAccessException)
        {
            message = "De Odoo-instellingen kunnen niet worden getest.";
        }
        return new JsonResult(new { success, message = UiText.T(message), checkedAt = DateTimeOffset.UtcNow });
    }

    private Dictionary<string, string> ConfigurationInput() => Request.Form
        .Where(pair => pair.Key.StartsWith("config.", StringComparison.OrdinalIgnoreCase))
        .ToDictionary(pair => pair.Key["config.".Length..], pair => pair.Value.ToString(), StringComparer.OrdinalIgnoreCase);

    public IActionResult OnGetFolders(string? folder, bool files)
    {
        try { return new JsonResult(folders.Browse(folder, files)); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or ConfigurationEditException)
        {
            return new JsonResult(new { message = UiText.T("Deze map is niet bereikbaar voor de app.") }) { StatusCode = 400 };
        }
    }

    public IActionResult OnPostCreateAccount(string name, string password, AccountRole role) =>
        ChangeAccount(() => accounts.Create(name, password, role), "Gebruiker toegevoegd.");

    public IActionResult OnPostUpdateAccount(string name, string? password, AccountRole role, bool enabled) =>
        ChangeAccount(() => accounts.Update(name, password, role, enabled, Actor), "Gebruiker bijgewerkt.");

    private IActionResult ChangeAccount(Action apply, string message)
    {
        if (ModelState.IsValid)
        {
            try
            {
                apply();
                log.LogInformation("Lokale gebruikersinstelling gewijzigd door {User}.", Actor);
                TempData["AccountMessage"] = message;
                return RedirectToPage(null, null, null, "gebruikers");
            }
            catch (AccountException ex) { ModelState.AddModelError("", UiText.T(ex.Message)); }
            catch (SqliteException) { ModelState.AddModelError("", UiText.T("De gebruikerslijst kan niet worden opgeslagen.")); }
        }
        Load();
        return Page();
    }

    public static string RoleLabel(AccountRole role) => role switch
    {
        AccountRole.Reader => UiText.T("Lezer"),
        AccountRole.Photo => UiText.T("Fotogebruiker"),
        AccountRole.Administrator => UiText.T("Beheerder"),
        _ => role.ToString()
    };

    private void Load(Dictionary<string, string>? input = null, string? revision = null)
    {
        try
        {
            var draft = editor.Read();
            Revision = revision ?? draft.Revision;
            Fields = draft.Fields.Select(field =>
                field.Type != "password" && input is not null && input.TryGetValue(field.Key, out var value)
                    ? field with { Value = value } : field).ToArray();
        }
        catch (Exception ex) when (ex is ConfigurationEditException or JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            ModelState.AddModelError("", UiText.T("Het configuratiebestand kan niet worden gelezen. Controleer de inhoud en bestandsrechten op de server."));
        }

        try { Accounts = accounts.List(); }
        catch (SqliteException) { ModelState.AddModelError("", UiText.T("De gebruikerslijst is tijdelijk niet bereikbaar.")); }
    }
}
