using DigDoss;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DigDoss.Tests;

public sealed class CatalogTests
{
    private static readonly Product First = new(1, "9015-01174", "BAR-01", "Montagebeugel", 1);
    private static readonly Product Added = new(2, "0012-00003", "BAR-02", "Kap", null);

    [Fact]
    public async Task HitsAndAmbiguityStayInMemory()
    {
        var source = new Source { All = _ => Task.FromResult<IReadOnlyList<Product>>([First, Added with { Barcode = First.Barcode }]) };
        var catalog = Create(source);
        await catalog.Refresh(default);
        Assert.Equal(First, Assert.Single(await catalog.Find("901501174", default)));
        Assert.Equal(2, (await catalog.Find(First.Barcode, default)).Count);
        Assert.Equal(0, source.Calls);
    }

    [Fact]
    public async Task EquivalentReferencesDoNotNormalizeBarcodes()
    {
        var source = new Source
        {
            All = _ => Task.FromResult<IReadOnlyList<Product>>([First, Added with { Barcode = "901501174" }])
        };
        var catalog = Create(source);
        await catalog.Refresh(default);
        Assert.Equal(First, Assert.Single(await catalog.Find("9015-01174", default)));
        Assert.Equal(2, (await catalog.Find("901501174", default)).Count);
        Assert.Equal(0, source.Calls);
    }

    [Fact]
    public async Task CoalescesMissAndRetainsResultDuringRefresh()
    {
        var response = new TaskCompletionSource<IReadOnlyList<Product>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextCatalog = new TaskCompletionSource<IReadOnlyList<Product>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Source { All = _ => nextCatalog.Task, Match = (_, _) => response.Task };
        var catalog = Create(source);
        var refresh = catalog.Refresh(default);
        var searches = Enumerable.Range(0, 30).Select(_ => catalog.Find(Added.Barcode, default)).ToArray();
        response.SetResult([Added]);
        await Task.WhenAll(searches);
        nextCatalog.SetResult([First]);
        await refresh;
        Assert.Equal(1, source.Calls);
        Assert.Equal(2, catalog.State.Count);
        Assert.Equal(Added, Assert.Single(await catalog.Find(Added.Reference, default)));
    }

    [Fact]
    public async Task FailedRefreshPreservesLastSuccessfulSnapshot()
    {
        var source = new Source { All = _ => Task.FromResult<IReadOnlyList<Product>>([First]) };
        var catalog = Create(source);
        await catalog.Refresh(default);
        var success = catalog.State.LastSuccess;
        source.All = _ => throw new UpstreamException();
        source.Match = (_, _) => throw new UpstreamException();
        await catalog.Refresh(default);
        Assert.True(catalog.State.Failed);
        Assert.Equal(success, catalog.State.LastSuccess);
        Assert.Equal(First, Assert.Single(await catalog.Find(First.Barcode, default)));
        await Assert.ThrowsAsync<UpstreamException>(() => catalog.Find("nieuw", default));
    }

    [Fact]
    public async Task DistinguishesUnknownFromUnavailableAndRetries()
    {
        var source = new Source();
        var catalog = Create(source);
        Assert.Empty(await catalog.Find("onbekend", default));
        source.Match = (_, _) => throw new UpstreamException();
        await Assert.ThrowsAsync<UpstreamException>(() => catalog.Find("onbekend", default));
        source.Match = (_, _) => Task.FromResult<IReadOnlyList<Product>>([First with { Barcode = "onbekend" }]);
        Assert.Single(await catalog.Find("onbekend", default));
        Assert.Equal(3, source.Calls);
    }

    private static Catalog Create(Source source) => new(source, NullLogger<Catalog>.Instance);

    private sealed class Source : ICatalogSource
    {
        public int Calls;
        public Func<CancellationToken, Task<IReadOnlyList<Product>>> All { get; set; } = _ => Task.FromResult<IReadOnlyList<Product>>([]);
        public Func<string, CancellationToken, Task<IReadOnlyList<Product>>> Match { get; set; } = (_, _) => Task.FromResult<IReadOnlyList<Product>>([]);
        public Task<IReadOnlyList<Product>> Find(string code, CancellationToken ct) { Interlocked.Increment(ref Calls); return Match(code, ct); }
        public Task<IReadOnlyList<Product>> Load(CancellationToken ct) => All(ct);
        public Task Probe(CancellationToken ct) => Task.CompletedTask;
    }
}
