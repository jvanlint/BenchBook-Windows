using BenchBook.Core.Kits;
using BenchBook.Core.Paints;
using BenchBook.Core.Projects;
using BenchBook.Core.Settings;

namespace BenchBook.Core.Tests;

/// <summary>The welcome, starting points and tips (behaviour.md, "Getting started"; #4).</summary>
public class OnboardingTests
{
    [Fact]
    public void TheWelcomeIsDecidedOnceForAnEmptyLibrary()
    {
        var settings = new AppSettings();
        Assert.True(Onboarding.TakeWelcome(settings, libraryIsEmpty: true));
        Assert.True(settings.WelcomeOffered);
        // Never again by itself, even with the library still empty.
        Assert.False(Onboarding.TakeWelcome(settings, libraryIsEmpty: true));
    }

    [Fact]
    public void ALibraryWithAnythingInItIsNeverWelcomedEvenIfEmptiedLater()
    {
        var settings = new AppSettings();
        Assert.False(Onboarding.TakeWelcome(settings, libraryIsEmpty: false));
        Assert.False(Onboarding.TakeWelcome(settings, libraryIsEmpty: true));
    }

    [Fact]
    public void SettingsFromBeforeTheWelcomeReadAsNotYetOffered()
    {
        using var library = new TestLibrary();
        Directory.CreateDirectory(library.Location.AppFolder);
        File.WriteAllText(library.Location.SettingsPath, """{ "fetchLinkDetails": false, "launches": 2 }""");
        var settings = AppSettings.Load(library.Location.SettingsPath);
        Assert.False(settings.WelcomeOffered);
        Assert.Empty(settings.TipsSeen);

        settings.WelcomeOffered = true;
        settings.TipsSeen.Add(Onboarding.Tips.DrawBox);
        settings.Save(library.Location.SettingsPath);
        var read = AppSettings.Load(library.Location.SettingsPath);
        Assert.True(read.WelcomeOffered);
        Assert.Equal([Onboarding.Tips.DrawBox], read.TipsSeen);
    }

    [Fact]
    public void ProjectsKitsAndPaintsMakeALibraryNotEmptyButTagsDont()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        Assert.True(store.Holdings().IsEmpty);
        store.CreateTag("cockpit");
        Assert.True(store.Holdings().IsEmpty);

        var kit = KitService.Create(store, new KitDraft { Brand = "Italeri", Name = "Super Cobra" });
        Assert.False(store.Holdings().IsEmpty);
        KitService.Delete(store, library.Location, [kit]);
        Assert.True(store.Holdings().IsEmpty);

        ProjectService.Create(store, new ProjectDraft { Name = "Cobra" });
        Assert.Equal(new LibraryHoldings(1, 0, 0, 0, 0), store.Holdings());
    }

    [Fact]
    public void ReadyCountsPaintsWithoutMixesAndKits()
    {
        using var library = new TestLibrary();
        using var store = library.OpenStore();
        Assert.Empty(Onboarding.ReadyLines(store.Holdings()));

        var white = PaintService.Create(store, new PaintDraft { Brand = "Tamiya", Range = "Acrylic XF", Code = "XF-2", Name = "Flat White", IsOwned = true });
        var black = PaintService.Create(store, new PaintDraft { Brand = "Tamiya", Range = "Acrylic XF", Code = "XF-1", Name = "Flat Black" });
        PaintService.Create(store, new PaintDraft
        {
            Brand = "Custom", Name = "Grey", IsMix = true,
            Recipe = [new MixPartDraft(white.Id, 1), new MixPartDraft(black.Id, 1)],
        });
        Assert.Equal(["2 paints, 1 owned"], Onboarding.ReadyLines(store.Holdings()));

        KitService.Create(store, new KitDraft { Brand = "Italeri", Name = "Super Cobra" });
        Assert.Equal(["2 paints, 1 owned", "1 kit"], Onboarding.ReadyLines(store.Holdings()));
        Assert.Equal(["1,021 paints", "37 kits"], Onboarding.ReadyLines(new LibraryHoldings(0, 37, 1021, 0, 0)));
    }

    [Fact]
    public void TheReferencesTipsComeOneAtATime()
    {
        List<string> seen = [];
        Assert.Null(Onboarding.ReferencesTip(seen, 0));
        Assert.Equal(Onboarding.Tips.AddResearch, Onboarding.ReferencesTip(seen, 1));
        // Tag Your References waits for the first to be closed, even with three references.
        Assert.Equal(Onboarding.Tips.AddResearch, Onboarding.ReferencesTip(seen, 3));
        seen.Add(Onboarding.Tips.AddResearch);
        Assert.Null(Onboarding.ReferencesTip(seen, 2));
        Assert.Equal(Onboarding.Tips.TagReferences, Onboarding.ReferencesTip(seen, 3));
        seen.Add(Onboarding.Tips.TagReferences);
        Assert.Null(Onboarding.ReferencesTip(seen, 30));
    }

    [Fact]
    public void TheWelcomeSaysWhatAScalematesPaintImportDid()
    {
        Assert.Equal("17 Paints Marked Owned, 3 Added", new ScalematesPaintSummary { MarkedOwned = 14, Added = 3 }.Title);
        Assert.Equal("1 Paint Marked Owned", new ScalematesPaintSummary { MarkedOwned = 1 }.Title);
    }
}
