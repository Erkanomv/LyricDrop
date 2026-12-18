// Starts LyricDrop: the tray icon, the Insert hotkey, and the timer that runs each frame of the island and settings.
using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace LyricDrop;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Log.Start();
        if (args.Contains("--selftest")) return Lyrics.SelfTest();

        using var single = new Mutex(true, "LyricDrop.SingleInstance", out bool first);
        if (!first) return 0;

        // never pop an error dialog over the game: log it and keep going
        int errors = 0;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => { if (++errors <= 20) Log.Write("ERROR " + e.Exception); };
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Fonts.Load(Path.Combine(AppContext.BaseDirectory, "fonts"));
        Application.Run(new App(args.Contains("--demo")));
        return 0;
    }
}

sealed class App : ApplicationContext
{
    public readonly Settings S = Settings.Load();
    public readonly MediaReader Media;
    readonly IslandWindow island;
    readonly MenuWindow menu;
    readonly System.Windows.Forms.Timer timer = new();
    readonly NotifyIcon tray;
    readonly bool demo;

    static readonly LyricSet DemoSet = Lyrics.Sample(
        "Lights come up across the city", "Every word lands right on time",
        "Hold the note and let it ring", "One more round we are not done yet",
        "Turn it up and sing along", "Last line fading into the night");
    static readonly LyricSet FastSet = Lyrics.Sample(700, // --demo --fast: rapid-fire lines, to test quick changes
        "Go go go", "Faster now", "Keep the beat", "Every word", "Right on time", "Never stop", "Spin it back", "One more time",
        "Lights out", "Hands up", "Feel the bass", "Run it up", "Can't slow down", "Here we go", "All night long", "Last call");
    static readonly LyricSet PreviewSet = Lyrics.Sample("This is how your lyrics look", "Change the style in the panel below");
    readonly long previewStart = Stopwatch.GetTimestamp();

    string trackKey;
    LyricSet lyrics;
    bool searching;
    readonly Dictionary<string, LyricSet> cache = new();
    IntPtr prevForeground;
    long nextMenuDraw;
    bool fineTimer;

    public App(bool demo)
    {
        this.demo = demo;
        Media = new MediaReader(demo);
        island = new IslandWindow(ToggleMenu);
        menu = new MenuWindow(this, island);
        menu.Dismissed += restore => CloseMenu(restore);
        _ = island.Handle; // create the window now so the hotkey has somewhere to land
        if (!Native.RegisterHotKey(island.Handle, 1, Native.MOD_NOREPEAT, Native.VK_INSERT))
            Log.Write("Insert hotkey is taken by another app; use the tray icon to open the menu.");

        tray = new NotifyIcon { Icon = TrayIcon(), Text = "LyricDrop: Insert opens settings", Visible = true };
        // like Apple's menu-bar icons: black on a light taskbar, white on a dark one, following theme changes
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => { var old = tray.Icon; tray.Icon = TrayIcon(); old?.Dispose(); };
        if (!demo) Autostart.Refresh();
        tray.ContextMenuStrip = new ContextMenuStrip();
        tray.ContextMenuStrip.Items.Add("Settings…", null, (_, _) => ToggleMenu());
        tray.ContextMenuStrip.Items.Add("Quit LyricDrop", null, (_, _) => Quit());
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleMenu(); };

        timer.Interval = 50;
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Log.Write(demo ? "demo mode" : "watching Spotify");
    }

    public string LyricStatus =>
        searching ? "Looking for lyrics…"
        : lyrics == null ? "No synced lyrics for this song"
        : lyrics.WordSync ? $"Word-synced lyrics from {lyrics.Source}"
        : $"Line-synced lyrics from {lyrics.Source}";

    void Tick()
    {
        if (fineTimer) Native.DwmFlush(); // while animating, draw right after each screen refresh: even frame pacing
        var pb = Media.Current;
        if (pb?.Key != trackKey) TrackChanged(pb);

        // the island lives at the top of the main display, over whatever is running there
        var monitor = Screen.PrimaryScreen.Bounds;
        bool menuOpen = menu.Visible;
        var set = lyrics;
        // with the panel open and nothing playing, show a short sample so style changes can be seen
        if (menuOpen && pb is not { Playing: true })
        {
            set = PreviewSet;
            long ms = (long)Stopwatch.GetElapsedTime(previewStart).TotalMilliseconds % 6600;
            pb = new Playback("Preview", "LyricDrop", "", 6600, true, ms, Stopwatch.GetTimestamp());
        }
        bool animating = island.Step(S.Island, pb, set, S, monitor, set == PreviewSet ? null : Media.Cover, menuOpen);
        animating |= menu.Step(pb, set);

        long now = Environment.TickCount64;
        if (menuOpen && now >= nextMenuDraw) { nextMenuDraw = now + 1000; menu.MarkDirty(); }
        // 60 fps only while something moves; otherwise just watch for the next word (20 Hz)
        if (animating != fineTimer) { fineTimer = animating; if (animating) Native.timeBeginPeriod(1); else Native.timeEndPeriod(1); }
        timer.Interval = animating ? 8 : 50;
    }

    async void TrackChanged(Playback pb)
    {
        trackKey = pb?.Key;
        lyrics = null;
        searching = false;
        if (pb == null || string.IsNullOrWhiteSpace(pb.Title)) return;
        if (demo) { lyrics = Environment.GetCommandLineArgs().Contains("--fast") ? FastSet : DemoSet; return; }
        if (cache.TryGetValue(trackKey, out var hit)) { lyrics = hit; return; }

        string key = trackKey;
        searching = true;
        await Task.Delay(300); // Spotify sometimes reports the new title before the new length
        var cur = Media.Current ?? pb;
        var found = await Task.Run(() => Lyrics.FetchAsync(cur));
        if (cache.Count > 30) cache.Clear();
        if (found != null) cache[key] = found; // misses are retried next time the song comes up
        if (key != trackKey) return;
        lyrics = found;
        searching = false;
        if (menu.Visible) menu.MarkDirty();
    }

    public void ToggleMenu()
    {
        if (menu.Open) { CloseMenu(true); return; }
        if (menu.Visible) return; // still folding away
        prevForeground = Native.GetForegroundWindow();
        menu.Show(Screen.PrimaryScreen.Bounds);
    }

    void CloseMenu(bool restoreFocus)
    {
        if (!menu.Open) return;
        menu.Fold();
        if (restoreFocus && prevForeground != IntPtr.Zero && Native.IsWindow(prevForeground)) Native.SetForegroundWindow(prevForeground);
    }

    public void Quit()
    {
        Native.UnregisterHotKey(island.Handle, 1);
        tray.Visible = false;
        timer.Stop();
        ExitThread();
    }

    /// The app's own icon (LyricDrop.ico, drawn by tools\make-icon.ps1), at the tray's size.
    static Icon TrayIcon()
    {
        bool lightTaskbar = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;
        var file = Path.Combine(AppContext.BaseDirectory, lightTaskbar ? "LyricDrop.ico" : "LyricDrop-white.ico");
        try { return new Icon(file, SystemInformation.SmallIconSize); }
        catch (Exception e) { Log.Write("tray icon: " + e.Message); return SystemIcons.Application; }
    }
}
