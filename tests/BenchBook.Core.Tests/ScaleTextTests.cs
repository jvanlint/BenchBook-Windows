using BenchBook.Core.Kits;
using BenchBook.Core.Paints;
using BenchBook.Core.Projects;

namespace BenchBook.Core.Tests;

/// <summary>Typing 72 for a scale of 1:72 (#117, ScaleTextTests.swift on the Mac).</summary>
public class ScaleTextTests
{
    [Theory]
    [InlineData("72", "1:72")]
    [InlineData(" 48 ", "1:48")]
    [InlineData("350", "1:350")]
    [InlineData("1", "1:1")]
    [InlineData("1/72", "1:72")]
    [InlineData("1 : 72", "1:72")]
    [InlineData("1 / 35", "1:35")]
    [InlineData("1:72", "1:72")]
    public void AScaleBecomesOneToN(string typed, string stored) => Assert.Equal(stored, ScaleText.Normalized(typed));

    [Theory]
    [InlineData("", "")]
    [InlineData("HO", "HO")]
    [InlineData(" 1:72 & 1:48 ", "1:72 & 1:48")]
    [InlineData("0", "0")]
    [InlineData("072", "072")]
    [InlineData("2:72", "2:72")]
    [InlineData("1:72:1", "1:72:1")]
    [InlineData("72mm", "72mm")]
    [InlineData("1/", "1/")]
    [InlineData("12345", "12345")]
    public void AnythingElseIsKeptAsTyped(string typed, string stored) => Assert.Equal(stored, ScaleText.Normalized(typed));

    [Theory]
    [InlineData("48, Tamiya F-16C", "1:48, Tamiya F-16C")]
    [InlineData("1/48, Tamiya F-16C", "1:48, Tamiya F-16C")]
    [InlineData("48", "1:48")]
    [InlineData("Tamiya F-16C", "Tamiya F-16C")]
    [InlineData("2 sets, spare", "2 sets, spare")]
    [InlineData("Hasegawa, 48", "Hasegawa, 48")]
    public void AScaleAtTheStartOfLongerTextIsTidied(string typed, string stored) => Assert.Equal(stored, ScaleText.NormalizedLeading(typed));

    [Fact]
    public void KitsMatchWhicheverWayTheScaleWasTyped()
    {
        Assert.True(KitIdentity.IsSameKit("Italeri", "1234", "72", null, "Italeri", "1234", "1/72", null));
        Assert.False(KitIdentity.IsSameKit("Italeri", "1234", "48", null, "Italeri", "1234", "1:72", null));
    }

    [Fact]
    public void TheEditorAndImportSaveOneToN()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var kit = KitService.Create(store, new KitDraft { Brand = "Italeri", Name = "Super Cobra", Scale = "72", Number = "1234" });
        Assert.Equal("1:72", store.Kit(kit.Id)!.Scale);

        // The same kit, typed another way, is already in the catalogue.
        var summary = KitCsvImporter.Import(store, "Brand,Title,Scale,Number,Type\r\nItaleri,AH-1W Super Cobra,1/72,1234,Static model kits\r\nTamiya,Spitfire,48,5678,Static model kits\r\n");
        Assert.Equal(1, summary.Added);
        Assert.Contains(store.Kits(), k => k.Brand == "Tamiya" && k.Scale == "1:48");
    }

    [Fact]
    public void AnAftermarketPartsScaleIsTidied()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        var item = AftermarketService.Create(store, new AftermarketDraft { ProductName = "Seatbelts", Scale = "48", Fits = "Tamiya F-16C" });
        Assert.Equal(("1:48", "Tamiya F-16C"), (item.Scale, item.Fits));
    }

    // From the Mac's ScaleTextTests (#119).
    [Theory]
    [InlineData("1:48, Tamiya F-16C", "1:48", "Tamiya F-16C")]
    [InlineData("48, Tamiya F-16C", "1:48", "Tamiya F-16C")]
    [InlineData("1/48 Tamiya F-16C", "1:48", "Tamiya F-16C")]
    [InlineData("1:48", "1:48", null)]
    [InlineData("48", "1:48", null)]
    [InlineData("Tamiya F-16C", null, "Tamiya F-16C")]
    [InlineData("2 sets", null, "2 sets")]
    [InlineData("1:48 - Tamiya", "1:48", "Tamiya")]
    [InlineData("", null, null)]
    public void AnOldScaleOrFitsSplitsAtItsFirstComma(string text, string? scale, string? rest) =>
        Assert.Equal((scale, rest), ScaleText.Split(text));
}
