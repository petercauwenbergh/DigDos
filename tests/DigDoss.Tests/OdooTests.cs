using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace DigDoss.Tests;

public sealed class OdooTests
{
    [Fact]
    public async Task LoadsProductVariantsWithStablePaginationAndScopesMisses()
    {
        using var handler = new Rpc(new object[]
        {
            8,
            Array.Empty<object>(), // No optional locales returned by this test server.
            Enumerable.Range(1, 500).Select(id => Row(id)).ToArray(),
            new[] { Row(501) },
            new[] { Row(502) }
        });
        using var http = new HttpClient(handler);
        var service = Create(http);
        var products = await service.Load(default);
        Assert.Equal(501, products.Count);
        Assert.Equal(1, products[0].CompanyId);
        Assert.Equal(502, Assert.Single(await service.Find("901501174", default)).Id);
        var query = handler.Calls[2].GetProperty("args");
        Assert.Equal("product.product", query[3].GetString());
        Assert.Equal("id asc", query[6].GetProperty("order").GetString());
        Assert.Equal(500, query[6].GetProperty("limit").GetInt32());
        Assert.True(query[6].GetProperty("context").GetProperty("active_test").GetBoolean());
        Assert.True(HasDomain(query, "company_id", "in", "[1,2]"));
        Assert.True(HasDomain(query, "company_id", "=", "false"));
        Assert.True(HasDomain(handler.Calls[3].GetProperty("args"), "id", ">", "500"));
        Assert.True(HasDomain(handler.Calls[4].GetProperty("args"), "barcode", "=", "\"901501174\""));
        Assert.True(HasDomain(handler.Calls[4].GetProperty("args"), "default_code", "in", "[\"901501174\",\"9015-01174\"]"));
    }

    [Fact]
    public async Task LoadsAndLooksUpProductNamesInAvailableOdooLanguages()
    {
        using var handler = new Rpc(
        [
            8,
            new[] { new { code = "fr_FR" } },
            new[] { Row(501) },
            new[] { new { id = 501, name = "Support" } },
            new[] { Row(502) },
            new[] { new { id = 502, name = "Équerre" } }
        ]);
        using var http = new HttpClient(handler);
        var service = Create(http);
        var product = Assert.Single(await service.Load(default));
        Assert.Equal("Support", product.NameFor("fr-BE"));
        Assert.Equal("Beugel", product.NameFor("en-GB"));
        Assert.Equal("Équerre", Assert.Single(await service.Find("9015-01174", default)).NameFor("fr-BE"));
        var query = handler.Calls[3].GetProperty("args");
        Assert.Equal("fr_FR", query[6].GetProperty("context").GetProperty("lang").GetString());
        Assert.True(HasDomain(query, "id", "in", "[501]"));
    }

    [Fact]
    public async Task ChecksMappedUserActiveGroupAndCompanyWithIdOnly()
    {
        using var handler = new Rpc(new object[] { 8, new[] { new { id = 11 } }, Array.Empty<object>() });
        using var http = new HttpClient(handler);
        var service = Create(http);
        var item = new Product(1, "9015-01174", "barcode", "Beugel", 2);
        Assert.Equal(PhotoRight.Denied, await service.Check("unmapped@example.invalid", item, default));
        Assert.Empty(handler.Calls);
        Assert.Equal(PhotoRight.Allowed, await service.Check("scanner@example.invalid", item, default));
        var query = handler.Calls[1].GetProperty("args");
        Assert.Equal("res.users", query[3].GetString());
        Assert.Equal("id", query[6].GetProperty("fields").EnumerateArray().Single().GetString());
        Assert.True(HasDomain(query, "id", "=", "11"));
        Assert.True(HasDomain(query, "active", "=", "true"));
        Assert.True(HasDomain(query, "groups_id", "in", "[44]"));
        Assert.True(HasDomain(query, "company_ids", "in", "[2]"));
        Assert.Equal(PhotoRight.Denied, await service.Check("scanner@example.invalid", item, default));
    }

    private static bool HasDomain(JsonElement args, string field, string op, string value) =>
        args[5][0].EnumerateArray().Any(part => part.ValueKind == JsonValueKind.Array &&
            part[0].GetString() == field && part[1].GetString() == op && part[2].GetRawText() == value);

    private static object Row(int id) => new
        { id, default_code = "9015-01174", barcode = "BAR", name = "Beugel", company_id = new object[] { 1, "Bedrijf" } };

    private static OdooClient Create(HttpClient http) => new(http, new Settings
    {
        Odoo = new()
        {
            Url = "https://odoo.example.invalid",
            Database = "acceptatie",
            User = "tech",
            CompanyIds = [1, 2],
            PhotoGroupId = 44,
            Users = new() { ["scanner@example.invalid"] = 11 }
        }
    }, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Secrets:OdooKey"] = "stub" }).Build());

    private sealed class Rpc(IEnumerable<object> responses) : HttpMessageHandler
    {
        private readonly Queue<object> data = new(responses);
        public List<JsonElement> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://odoo.example.invalid/jsonrpc", request.RequestUri!.AbsoluteUri);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Calls.Add(json.RootElement.GetProperty("params").Clone());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { result = data.Dequeue() }) };
        }
    }
}
