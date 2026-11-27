using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Core.Infrastructure;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace DigDoss.Pages;

[EnableRateLimiting("Login")]
[RefreshLoginForm]
public sealed class LoginModel(LocalAccounts accounts, IServiceProvider services, IHostEnvironment environment) : PageModel
{
    private const string RememberedUsername = "DigDoss.RememberedUsername";
    [BindProperty, Required, StringLength(70)] public string Username { get; set; } = "";
    [BindProperty, Required, StringLength(256)] public string Password { get; set; } = "";
    [BindProperty] public bool Remember { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    private bool Demo => environment.IsDevelopment();
    public bool ShowDemoAccounts => Demo && HttpContext.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);

    public IActionResult OnGet(bool expired)
    {
        if (User.Identity?.IsAuthenticated == true) return AfterLogin();
        if (Request.Cookies[RememberedUsername] is { Length: > 0 and <= 70 } name)
        {
            Username = name;
            Remember = true;
        }
        if (expired)
            ModelState.AddModelError("", UiText.T("Het aanmeldformulier is vernieuwd. Meld je opnieuw aan."));
        return Page();
    }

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
                if ((!Demo || ShowDemoAccounts || Password != LocalAccounts.DemoPassword) &&
                    accounts.Verify(localName, Password) is { } account)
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
                if (Remember)
                    Response.Cookies.Append(RememberedUsername, name, new CookieOptions
                    {
                        HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromDays(30)
                    });
                else if (Request.Cookies.ContainsKey(RememberedUsername))
                    Response.Cookies.Delete(RememberedUsername);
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

[AttributeUsage(AttributeTargets.Class)]
internal sealed class RefreshLoginFormAttribute : Attribute, IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is IAntiforgeryValidationFailedResult)
            context.Result = new RedirectToPageResult("/Login", new
            {
                expired = true,
                returnUrl = context.HttpContext.Request.Query["ReturnUrl"].ToString()
            });
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}
