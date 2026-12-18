// Saved settings (%APPDATA%\LyricDrop\settings.json), the Open at login switch, and the log file.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LyricDrop;

sealed class Settings
{
    public bool Island { get; set; } = true;
    public string IslandFont { get; set; } = "System";
    public bool IslandLeft { get; set; }
    public bool IslandNotch { get; set; }   // hangs from the top edge like a MacBook notch (always centred)
    public int IslandSize { get; set; } = 100;
    public int OffsetMs { get; set; }
    public bool MoreSources { get; set; } // more sources (experimental)

    [JsonIgnore] public int Version { get; private set; }

    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LyricDrop");
    public static string FilePath => Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        Settings s;
        try { s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new(); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { s = new(); }
        catch (Exception e)
        {
            Log.Write("settings unreadable, using defaults: " + e.Message);
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch { }
            s = new();
        }
        s.Clamp();
        return s;
    }

    void Clamp()
    {
        OffsetMs = Math.Clamp(OffsetMs / 50 * 50, -5000, 5000);
        IslandFont ??= "System";
        IslandSize = Math.Clamp(IslandSize / 10 * 10, 60, 180);
        if (IslandNotch) IslandLeft = false;
    }

    public static int Wrap(int v, int n) => ((v % n) + n) % n;

    public void Changed()
    {
        Clamp();
        Version++;
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception e) { Log.Write("settings save failed: " + e.Message); }
    }
}

/// "Open at login": the standard per-user Run entry, the same switch Task Manager's Startup tab shows.
/// LyricDrop then waits quietly in the tray and the island appears whenever Spotify plays.
static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "LyricDrop";
    // Task Manager's Startup tab and Settings > Apps > Startup switch a Run entry off here, without removing it
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// On only if the Run entry exists and Windows hasn't been told to skip it (first byte odd = disabled).
    public static bool Enabled
    {
        get
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
                if (k?.GetValue(Name) == null) return false;
                using var a = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ApprovedKey);
                return a?.GetValue(Name) is not byte[] { Length: > 0 } b || (b[0] & 1) == 0;
            }
            catch { return false; }
        }
        set
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
                if (value) k.SetValue(Name, $"\"{Environment.ProcessPath}\"");
                else k.DeleteValue(Name, false);
                // clear any "disabled" mark from Task Manager, so turning it on here really turns it on
                using var a = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ApprovedKey, true);
                a?.DeleteValue(Name, false);
            }
            catch (Exception e) { Log.Write("open at login: " + e.Message); }
        }
    }

    /// If it's on, point it at this copy of the app, in case the folder was moved.
    public static void Refresh() { if (Enabled) Enabled = true; }
}

static class Log
{
    static readonly object Gate = new();
    static string file;

    public static void Start()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LyricDrop");
        Directory.CreateDirectory(dir);
        file = Path.Combine(dir, "log.txt");
        try { File.WriteAllText(file, $"LyricDrop started {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n"); } catch { }
    }

    public static void Write(string msg)
    {
        if (file == null) return;
        lock (Gate) try { File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss} {msg}\n"); } catch { }
    }
}
