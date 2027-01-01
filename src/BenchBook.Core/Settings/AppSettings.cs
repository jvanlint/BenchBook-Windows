using System.Text.Json;
using System.Text.Json.Serialization;
using BenchBook.Core.Model;

namespace BenchBook.Core.Settings;

/// <summary>
/// The user's settings (behaviour.md, "Settings"), kept in Settings.json beside
/// the store. They aren't part of the library, so a restore keeps them.
/// </summary>
public sealed class AppSettings
{
    public bool FetchLinkDetails { get; set; } = true;
    public bool OpenImagesAtActualSize { get; set; }
    public bool ShowNoteBoxes { get; set; } = true;
    /// <summary>What Draw makes in the image viewer and Compare: "box" or "oval" (#108). Remembered for every image window.</summary>
    public string NoteShape { get; set; } = "box";
    /// <summary>Whether the project page's Checklist panel is showing, one setting for every project (#120).</summary>
    public bool ShowsChecklist { get; set; }
    /// <summary>Hide Ticked in the Checklist panel, for every project (#120).</summary>
    public bool ChecklistHidesTicked { get; set; }
    /// <summary>How the Notes editor and the Note editor show notes: "edit", "split" or "preview" (#43).</summary>
    public string NotesEditorMode { get; set; } = "split";
    public string NewProjectStatus { get; set; } = ProjectStatus.Researching;
    /// <summary>The sidebar's status filter; null shows every project.</summary>
    public string? ProjectStatusFilter { get; set; }
    /// <summary>How the sidebar sorts projects: name, dateCreated, lastUpdated or status.</summary>
    public string ProjectSort { get; set; } = Projects.ProjectSort.Name;
    /// <summary>Columns hidden on the Kits screen, by key.</summary>
    public List<string> HiddenKitColumns { get; set; } = [];

    /// <summary>Columns hidden on the Paints screen, by key (#42).</summary>
    public List<string> HiddenPaintColumns { get; set; } = [];

    /// <summary>Columns hidden in the Aftermarket catalogue, by key (#119).</summary>
    public List<string> HiddenPartColumns { get; set; } = [];
    /// <summary>Column widths the user dragged, in pixels, by table and then column. Windows only.</summary>
    public Dictionary<string, Dictionary<string, double>> ColumnWidths { get; set; } = [];
    /// <summary>The thumbnail size chosen in a gallery's status bar, by gallery ("references", "buildPhotos"). Kept on this PC, not in the library (#33).</summary>
    public Dictionary<string, double> TileSizes { get; set; } = [];
    public DateTimeOffset? LastBackup { get; set; }
    /// <summary>Whether BenchBook checks for updates once a day; null until the user's been asked, on the second launch.</summary>
    public bool? CheckForUpdatesAutomatically { get; set; }
    /// <summary>How many times BenchBook has opened, counted until the second launch asks about updates.</summary>
    public int Launches { get; set; }
    public DateTimeOffset? LastUpdateCheck { get; set; }
    /// <summary>The version the user chose Skip This Version for. Automatic checks don't offer it again.</summary>
    public string? SkippedVersion { get; set; }
    /// <summary>Each viewer's last size and position: x, y, width, height.</summary>
    public Dictionary<string, int[]> WindowFrames { get; set; } = [];
    /// <summary>The last colour chosen for each kind of PDF markup.</summary>
    public Dictionary<string, string> MarkupColors { get; set; } = [];
    /// <summary>Set once the welcome has been offered, shown or not (<see cref="Onboarding.TakeWelcome"/>).</summary>
    public bool WelcomeOffered { get; set; }
    /// <summary>The tips the user has closed, by id (<see cref="Onboarding.Tips"/>). Each shows once.</summary>
    public List<string> TipsSeen { get; set; } = [];

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    /// <summary>The saved settings, or the defaults if there are none or they can't be read.</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllBytes(path), Options) ?? new AppSettings();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new AppSettings();
    }

    /// <summary>Writes to a partial file, then renames it into place.</summary>
    public void Save(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var partial = Path.Combine(folder, $"{LibraryPaths.PartialPrefix}{Ids.New()}");
        File.WriteAllBytes(partial, JsonSerializer.SerializeToUtf8Bytes(this, Options));
        File.Move(partial, path, overwrite: true);
    }
}
