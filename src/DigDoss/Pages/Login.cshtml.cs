using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace DigDoss.Pages;

[EnableRateLimiting("Login")]
public sealed class LoginModel(LocalAccounts accounts, IServiceProvider services, IHostEnvironment environment) : PageModel
{
    [BindProperty, Required, StringLength(70)] public string Username { get; set; } = "";
    [BindProperty, Required, StringLength(256)] public string Password { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public bool Demo => environment.IsDevelopment();

    public IActionResult OnGet() => User.Identity?.IsAuthenticated == true ? AfterLogin() : Page();

    private IActionResult AfterLogin() =>
        Url.IsLocalUrl(ReturnUrl) ? LocalRedirect(ReturnUrl!) : RedirectToPage("/Index");

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!ModelState.IsValid) return Page();
        try
        {
            var name = Username.Trim();
            var claims = new List<Claim>();
            if (Demo || name.StartsWith(LocalAccounts.Prefix, StringComparison.OrdinalIgnoreCase))
            {
                var localName = name.StartsWith(LocalAccounts.Prefix, StringComparison.OrdinalIgnoreCase)
                    ? name[LocalAccounts.Prefix.Length..] : name;
                if (accounts.Verify(localName, Password) is { } account)
                {
                    claims.Add(new(ClaimTypes.NameIdentifier, LocalAccounts.Prefix + account.Name));
                    claims.Add(new(ClaimTypes.Name, account.Name));
                    claims.Add(new(ClaimTypes.Role, account.Role.ToString()));
                    claims.Add(new(LocalAccounts.StampClaim, account.Stamp));
                }
            }
            else if (await services.GetRequiredService<IIdentity>().Verify(name, Password, ct) is { } user)
            {
                claims.Add(new(ClaimTypes.NameIdentifier, user));
                claims.Add(new(ClaimTypes.Name, name));
            }

            if (claims.Count > 0)
            {
                await HttpContext.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
                return AfterLogin();
            }
            ModelState.AddModelError("", UiText.T("Gebruikersnaam of wachtwoord klopt niet."));
        }
        catch (UpstreamException)
        {
            Response.StatusCode = 503;
            ModelState.AddModelError("", UiText.T("Aanmelden is tijdelijk niet beschikbaar."));
        }
        finally { Password = ""; }
        return Page();
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await HttpContext.SignOutAsync();
        return RedirectToPage("/Login");
    }
}
