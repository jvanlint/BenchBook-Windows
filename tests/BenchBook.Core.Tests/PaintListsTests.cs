using System.Text;
using BenchBook.Core.Model;
using BenchBook.Core.Paints;

namespace BenchBook.Core.Tests;

/// <summary>The website's paint lists: reading the manifest and adding chosen ranges (behaviour.md, "Paint lists"; PaintListsTests.swift).</summary>
public class PaintListsTests
{
    private static readonly Uri ManifestUrl = new("https://example.com/assets/paints/paint-lists.json");

    private const string Manifest = """
        {
          "format": 1,
          "future": "ignored",
          "lists": [
            { "file": "Tamiya_paints.csv", "brand": "Tamiya", "paints": 3,
              "ranges": [
                { "name": "Acrylic XF", "paints": 2, "type": "Alcohol-compatible acrylic", "swatches": ["#333333", "bluish", "#734834"] },
                { "name": "Lacquer LP", "paints": 1, "type": "Lacquer" }
              ] },
            { "file": "AK_Real_Color_paints.csv", "brand": "AK Interactive",
              "ranges": [ { "name": "Real Color", "paints": 1 } ] },
            { "file": "AK_more.csv", "brand": "AK Interactive",
              "ranges": [ { "name": "AIR", "paints": 5 }, { "name": "real color", "paints": 9 } ] },
            { "file": "../secrets.csv", "brand": "Sneaky", "ranges": [ { "name": "A", "paints": 1 } ] },
            { "file": "https://elsewhere.example/x.csv", "brand": "Elsewhere", "ranges": [ { "name": "A", "paints": 1 } ] },
            { "file": "NoBrand.csv", "brand": " ", "ranges": [ { "name": "A", "paints": 1 } ] },
            { "brand": "No File" },
            { "file": "Empty.csv", "brand": "Empty", "ranges": [ { "name": "" } ] },
            "not a list",
            { "file": "Odd.csv", "brand": "Odd", "ranges": [ { "name": 7 }, { "name": "Good", "paints": "many" } ] }
          ]
        }
        """;

    private const string Tamiya = """
        Brand,Range,Code,Name,Type,Standard,Colour
        Tamiya,Acrylic XF,XF-1,Flat Black,Alcohol-compatible acrylic,,#333333
        Tamiya,Acrylic XF,XF-54,Dark Sea Grey,Alcohol-compatible acrylic,BS 381C 638,#52565F
        Tamiya,Lacquer LP,LP-1,Black,Lacquer,,#000000
        """;

    private static List<PaintListBrand> Brands() => PaintLists.Brands(Encoding.UTF8.GetBytes(Manifest), ManifestUrl);

    private static HashSet<string> Ranges(params string[] names) => names.ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void TheManifestListsBrandsAlphabeticallyWithTheirRanges()
    {
        var brands = Brands();
        Assert.Equal(["AK Interactive", "Odd", "Tamiya"], brands.Select(b => b.Name));
        // A brand's lists come together; a range in two lists is kept once.
        Assert.Equal(["AIR", "Real Color"], brands[0].Ranges.Select(r => r.Name));
        Assert.Equal(6, brands[0].Paints);
        // A range that can't be read is skipped; a count that isn't a number is none.
        Assert.Equal(["Good"], brands[1].Ranges.Select(r => r.Name));
        Assert.Equal(0, brands[1].Paints);
        var xf = brands[2].Ranges[0];
        Assert.Equal(PaintType.AlcoholAcrylic, xf.Type);
        Assert.Equal(["#333333", "#734834"], xf.Swatches);
        Assert.Equal(new Uri("https://example.com/assets/paints/Tamiya_paints.csv"), xf.File);
    }

    [Fact]
    public void ListsOutsideTheManifestsFolderAreSkipped()
    {
        Assert.Null(PaintLists.FileUrl("../secrets.csv", ManifestUrl));
        Assert.Null(PaintLists.FileUrl("https://elsewhere.example/x.csv", ManifestUrl));
        Assert.Null(PaintLists.FileUrl("sub/x.csv", ManifestUrl));
        Assert.Null(PaintLists.FileUrl("sub\\x.csv", ManifestUrl));
        Assert.Null(PaintLists.FileUrl(".hidden.csv", ManifestUrl));
        Assert.Equal(new Uri("https://example.com/assets/paints/AK%20Real%20Color.csv"), PaintLists.FileUrl("AK Real Color.csv", ManifestUrl));
    }

    [Fact]
    public void ANewerFormatAsksForANewerBenchBook()
    {
        Assert.Equal("These paint lists need a newer version of BenchBook.",
            Assert.Throws<PaintListException>(() => PaintLists.Brands("""{"format": 2, "lists": []}"""u8.ToArray(), ManifestUrl)).Message);
        Assert.Equal("The paint lists couldn't be read.",
            Assert.Throws<PaintListException>(() => PaintLists.Brands("<html>"u8.ToArray(), ManifestUrl)).Message);
        Assert.Equal("The paint lists couldn't be read.",
            Assert.Throws<PaintListException>(() => PaintLists.Brands("""{"lists": []}"""u8.ToArray(), ManifestUrl)).Message);
    }

    [Fact]
    public void OnlyTheChosenRangesAreAddedNotOwned()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var summary = PaintLists.Add(store, [(Tamiya, Ranges("acrylic xf"))]);
        Assert.Equal((2, 0), (summary.Added, summary.AlreadyThere));
        Assert.Equal("2 paints added.", summary.Message);
        var catalogue = PaintCatalogue.Load(store);
        var paints = catalogue.ById.Values.ToList();
        Assert.Equal(["XF-1", "XF-54"], paints.Select(p => p.Code).Order());
        Assert.All(paints, p => Assert.False(catalogue.IsOwned(p)));
        var grey = paints.Single(p => p.Code == "XF-54");
        Assert.Equal(PaintType.AlcoholAcrylic.Raw, grey.Type);
        Assert.NotEqual("", grey.StandardSystem);
    }

    /// <summary>A list never changes what the user has: adding it again, or over paints they've edited, leaves them as they are.</summary>
    [Fact]
    public void PaintsAlreadyInTheCatalogueAreLeftAlone()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        PaintLists.Add(store, [(Tamiya, Ranges("acrylic xf"))]);
        var black = store.Paints().Single(p => p.Code == "XF-1");
        PaintService.Update(store, black, false, PaintDraft.From(black, owned: true) with { Name = "My Black" });

        var summary = PaintLists.Add(store, [(Tamiya, Ranges("acrylic xf", "lacquer lp"))]);
        Assert.Equal((1, 2), (summary.Added, summary.AlreadyThere));
        Assert.Equal("1 paint added.\n2 paints already in your catalogue.", summary.Message);
        black = store.Paints().Single(p => p.Code == "XF-1");
        Assert.Equal("My Black", black.Name);
        Assert.Contains(black.Id, store.OwnedPaintIds());
    }

    [Fact]
    public async Task EachListIsDownloadedOnce()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var fetched = new List<Uri>();
        var summary = await PaintLists.Add(new DirectStore(store), Brands()[2].Ranges, (url, _) =>
        {
            fetched.Add(url);
            return Task.FromResult(Encoding.UTF8.GetBytes(Tamiya));
        });
        Assert.Equal(3, summary.Added);
        Assert.Equal(["Tamiya_paints.csv"], fetched.Select(u => u.Segments[^1]));
    }

    [Fact]
    public async Task NothingIsAddedWhenADownloadFails()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var ranges = Brands().SelectMany(b => b.Ranges).ToList();
        await Assert.ThrowsAsync<PaintListException>(() => PaintLists.Add(new DirectStore(store), ranges, (url, _) =>
            url.Segments[^1] == "AK_more.csv"
                ? throw new PaintListException("You're not connected to the internet.")
                : Task.FromResult(Encoding.UTF8.GetBytes(Tamiya))));
        Assert.Empty(store.Paints());
    }

    [Fact]
    public void NothingIsAddedWhenAListCantBeRead()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        Assert.Throws<PaintImportException>(() => PaintLists.Add(store, [(Tamiya, Ranges("acrylic xf")), ("Name\nNo brand or code", Ranges("x"))]));
        Assert.Empty(store.Paints());
    }
}
