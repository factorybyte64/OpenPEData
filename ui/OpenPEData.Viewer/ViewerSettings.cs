using System.IO;
using System.Text.Json;

namespace OpenPEData.Viewer;

/// <summary>General settings of the viewer, in %AppData%\OpenPEData\settings.json (next to the updater settings in
/// updates.json, outside the installation folder, so they survive updates and a reinstall).</summary>
public sealed class ViewerSettings
{
    /// <summary>Open the last project again when the viewer starts without a project argument.</summary>
    public bool ReopenLastProject { get; set; }

    /// <summary>Path of the last project that was read successfully.</summary>
    public string? LastProject { get; set; }

    /// <summary>The projects opened last, the newest first.</summary>
    public List<string> RecentProjects { get; set; } = [];

    /// <summary>Size of the main window when it is not maximized; 0: the default.</summary>
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    /// <summary>Width of the project tree; 0: the default.</summary>
    public double TreeWidth { get; set; }

    /// <summary>Height of the inspector window; 0: the default.</summary>
    public double InspectorHeight { get; set; }
    public bool InspectorClosed { get; set; }

    /// <summary>Show the times of a S7-1200 or S7-1500 CPU in UTC instead of the local time.</summary>
    public bool OnlineTimesUtc { get; set; }

    /// <summary>Language of the texts of a S7-1200 or S7-1500 CPU chosen last, as a culture name.</summary>
    public string? OnlineLanguage { get; set; }

    /// <summary>Columns of the program status beside STL and SCL lines: S7-1500, and S7-300/400.</summary>
    public StatusLayout StatusS71500 { get; set; } = new();
    public StatusLayout StatusS7300 { get; set; } = new();

    /// <summary>Start value of "Like runtime (respect Visible)".</summary>
    public bool RuntimeVisibility { get; set; }

    /// <summary>Draw a screen that is loaded into a screen window inside that window (preview and screen export).</summary>
    public bool ScreensInWindows { get; set; } = true;

    /// <summary>Field separator of CSV exports: ";" (Excel with a German or other comma-decimal locale), "," or "\t".</summary>
    public string CsvSeparator { get; set; } = ";";

    /// <summary>Write CSV files with a UTF-8 byte order mark, so that Excel recognizes umlauts and other characters.</summary>
    public bool CsvByteOrderMark { get; set; } = true;

    /// <summary>Time limit per request to a connected CPU, in seconds.</summary>
    public int OnlineTimeoutSeconds { get; set; } = 10;

    /// <summary>Address of the CPU that was connected last.</summary>
    public string? LastOnlineHost { get; set; }

    /// <summary>S7-300/400: allow modifying bit memory, data blocks and outputs.</summary>
    public bool S7AllowWrite { get; set; }

    /// <summary>S7-300/400: allow modifying inputs and peripheral addresses too.</summary>
    public bool S7AllowInputAndPeripheryWrite { get; set; }

    /// <summary>S7-300/400: allow STOP, restarts and setting the clock.</summary>
    public bool S7AllowStateChange { get; set; }

    /// <summary>S7-300/400: allow downloading and deleting blocks, compressing and copying RAM to ROM.</summary>
    public bool S7AllowDownload { get; set; }

    /// <summary>Record every write action in <see cref="AuditFile"/>.</summary>
    public bool S7Audit { get; set; } = true;

    /// <summary>Audit file of the write actions (one line of JSON per action); the same file the command line tool uses.</summary>
    public static string AuditFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPEData", "s7comm-audit.jsonl");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenPEData");

    public static string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>The settings of this session (loaded once, replaced by <see cref="Save"/>).</summary>
    public static ViewerSettings Current { get; private set; } = Load();

    public static ViewerSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<ViewerSettings>(File.ReadAllText(FilePath), Json) ?? new ViewerSettings();
        }
        catch
        {
            // damaged file: defaults
        }
        return new ViewerSettings();
    }

    public void Save()
    {
        Current = this;
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch
        {
            // not writable: the settings apply to this session only
        }
    }

    public ViewerSettings Clone() => (ViewerSettings)MemberwiseClone();
}
