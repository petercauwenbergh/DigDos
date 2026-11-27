using System.Security.Claims;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DigDoss.Pages;

public sealed class IndexModel(Catalog catalog, DossierStore store, IPhotoRights rights, IHostEnvironment environment,
    Settings settings) : PageModel
{
    public string Code { get; private set; } = "";
    public Product? Product { get; private set; }
    public IReadOnlyList<Product> Choices { get; private set; } = [];
    public DossierListing? Dossier { get; private set; }
    public string? Message { get; private set; }
    public string? StorageMessage { get; private set; }
    public PhotoRight Right { get; private set; } = PhotoRight.Denied;
    public bool HasPhotos => Dossier?.Files.Any(file => file.Kind == "image") == true;
    public bool Loading => catalog.State.LastSuccess is null && !catalog.State.Failed;
    public int Count => catalog.State.Count;

    public async Task OnGetAsync(string? code, int? choice, CancellationToken ct)
    {
        if (code is null) return;
        Code = code.Trim();
        if (!Article.IsCode(Code))
        {
            Code = Code[..Math.Min(Code.Length, 128)];
            Message = "Voer een barcode of artikelnummer van maximaal 128 tekens in.";
            return;
        }

        IReadOnlyList<Product> matches;
        try { matches = await catalog.Find(Code, ct); }
        catch (UpstreamException)
        {
            Message = "Odoo tijdelijk onbereikbaar.";
            matches = [];
        }

        if (matches.Count == 0 && environment.IsDevelopment() && settings.Odoo.UseInDevelopment &&
            Article.Normalize(Code) is { } localReference)
        {
            try
            {
                if (store.DirectoryFor(localReference) is not null)
                {
                    matches = [DemoSource.LocalProduct(localReference)];
                    Message = null;
                }
            }
            catch (ShareException) { }
        }
        if (Message is not null) return;

        var user = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        if (matches.Count == 0)
        {
            Message = "Artikel niet gevonden.";
            if (!environment.IsDevelopment() || Article.Normalize(Code) is not { } reference) return;
            var draft = DemoSource.LocalProduct(reference);
            Right = await rights.Check(user, draft, ct);
            if (Right != PhotoRight.Allowed) return;
            Product = draft;
            Message = null;
        }
        else
        {
            Product = matches.Count == 1 ? matches[0] : matches.SingleOrDefault(p => p.Id == choice);
            if (Product is null) { Choices = matches; return; }
            Right = await rights.Check(user, Product, ct);
        }
        if (Article.Normalize(Product.Reference) is not { } article)
        {
            StorageMessage = "Dit interne artikelnummer heeft geen ondersteund dossierformaat.";
            return;
        }

        try { Dossier = store.List(article); }
        catch (ShareException) { StorageMessage = "Dossieropslag tijdelijk onbereikbaar."; }
    }
}
