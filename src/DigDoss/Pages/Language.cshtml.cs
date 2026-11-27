using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DigDoss.Pages;

public sealed class LanguageModel(UserLanguages languages) : PageModel
{
    public string Selected { get; private set; } = AppLanguages.Default;
    public bool Saved { get; private set; }

    public void OnGet(bool saved = false)
    {
        Selected = AppLanguages.Current;
        Saved = saved;
    }

    public IActionResult OnPost(string? language)
    {
        var user = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (user is null) return Challenge();
        if (language is null || !languages.Save(user, language))
        {
            Selected = AppLanguages.Current;
            ModelState.AddModelError("", UiText.T("Kies een geldige taal."));
            return Page();
        }
        return RedirectToPage(new { saved = true });
    }
}

