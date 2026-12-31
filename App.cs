// Starts LyricDrop: the tray icon, the Insert hotkey, and the timer that runs each frame of the island and settings.
using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace LyricDrop;

static class Program
{
    public static Mutex Single; // held while running, so there's only ever one copy

    [STAThread]
    static int Main(string[] args)
    {
        Log.Start();
        if (args.Contains("--selftest")) return Lyrics.SelfTest();
        // --lookup "Artist" "Title" seconds [--more]: one lyrics lookup, logged as counts only (for testing sources)
        if (args.Length >= 4 && args[0] == "--lookup")
        {
            var t = new Playback(args[2], args[1], "", long.Parse(args[3]) * 1000, true, 0, 0);
            var set = Lyrics.FetchAsync(t, args.Contains("--more")).GetAwaiter().GetResult();
            Log.Write(set == null ? "lookup: none" : $"lookup: {set.Source}, {(set.WordSync ? "word" : "line")} sync, {set.Lines.Length} lines, {set.Lines.Sum(l => l.Words.Length)} words, ends {set.Lines.Count(l => l.End > l.Start)}/{set.Lines.Length}");
            return 0;
        }

        Single = new Mutex(true, "LyricDrop.SingleInstance", out bool first);
        if (!first) return 0;

        // never pop an error dialog over the game: log it and keep going
        int errors = 0;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => { if (++errors <= 20) Log.Write("ERROR " + e.Exception); };
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Fonts.Load(Path.Combine(AppContext.BaseDirectory, "fonts"));
        Application.Run(new App(args.Contains("--demo"), args.Contains("--updated")));
        Single.Dispose();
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
    public readonly Updates Updates = new();
    bool handingOver, quitting;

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
    volatile bool fineTimer; // true while something moves: frames are then paced by the screen's refresh (Pacer)
    volatile bool framePending; // a frame message is queued and not yet drawn: don't queue another
    volatile float minFrameMs = 7.5f; // shapes and fades: up to ~125 fps; the lyric fill alone: ~66 fps, to keep CPU low

    public App(bool demo, bool updated)
    {
        this.demo = demo;
        Media = new MediaReader(demo);
        island = new IslandWindow(ToggleMenu, Tick);
        island.Control = i => Media.Control(i);
        island.Updates = Updates;
        menu = new MenuWindow(this, island);
        menu.Dismissed += restore => CloseMenu(restore);
        _ = island.Handle; // create the window now so the hotkey has somewhere to land
        if (!Native.RegisterHotKey(island.Handle, 1, Native.MOD_NOREPEAT, Native.VK_INSERT))
            Log.Write("Insert hotkey is taken by another app; use the tray icon to open the menu.");

        tray = new NotifyIcon { Icon = TrayIcon(), Text = "LyricDrop: Insert opens settings", Visible = true };
        // like Apple's menu-bar icons: black on a light taskbar, white on a dark one, following theme changes
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => { var old = tray.Icon; tray.Icon = TrayIcon(); old?.Dispose(); };
        if (!demo) Autostart.Refresh();
        Updates.Changed += UpdateChanged;
        if (updated) TakeOver();
        if (!demo) Updates.Watch();
        else if (Environment.GetCommandLineArgs().Contains("--update")) Updates.Demo();
        tray.ContextMenuStrip = new ContextMenuStrip();
        tray.ContextMenuStrip.Items.Add("Settings…", null, (_, _) => ToggleMenu());
        var moreItem = new ToolStripMenuItem("More lyric sources (experimental)") { CheckOnClick = true, Checked = S.MoreSources }; // more sources (experimental)
        moreItem.CheckedChanged += (_, _) => { S.MoreSources = moreItem.Checked; S.Changed(); cache.Clear(); trackKey = null; }; // more sources (experimental): look the song up again
        tray.ContextMenuStrip.Items.Add(moreItem); // more sources (experimental)
        tray.ContextMenuStrip.Items.Add("Quit LyricDrop", null, (_, _) => Quit());
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleMenu(); };

        timer.Interval = 50;
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Log.Write(demo ? "demo mode" : "watching Spotify");
    }

    void UpdateChanged()
    {
        menu.MarkDirty();
        if (!handingOver && Updates.State == Updates.Step.Ready) HandOver();
    }

    const string HandOverName = "LyricDrop.HandOver";

    /// An update restarts without a gap: this copy keeps "Restarting" on screen until the new one has drawn the very same
    /// picture on top of it, and only then goes. The new one carries on from there.
    async void HandOver()
    {
        handingOver = true;
        CloseMenu(true); // settings fold straight into the notification
        using var there = new EventWaitHandle(false, EventResetMode.ManualReset, HandOverName);
        var t = Stopwatch.StartNew();
        while (S.Island && !island.NoticeStill && t.ElapsedMilliseconds < 3000) await Task.Delay(15);
        Native.UnregisterHotKey(island.Handle, 1); // both belong to the new copy from here on
        Program.Single.Dispose();
        try { Updates.Start(); }
        catch (Exception e) { Log.Write("restarting: " + e.Message); Quit(); return; }
        t.Restart();
        while (!there.WaitOne(0) && t.ElapsedMilliseconds < 20_000) await Task.Delay(15); // its first start unpacks files, which takes a moment
        Quit();
    }

    /// The new copy's side.
    async void TakeOver()
    {
        Updates.Resume();
        island.Resume();
        Tick(); // on screen now, exactly over the old copy's picture
        await Task.Delay(50); // a few screen refreshes, so there's no moment with neither
        if (EventWaitHandle.TryOpenExisting(HandOverName, out var there)) using (there) there.Set();
        await Task.Delay(350);
        Updates.Finish();
    }

    public string LyricStatus =>
        searching ? "Looking for lyrics…"
        : lyrics == null ? "No synced lyrics for this song"
        : lyrics.WordSync ? $"Word-synced lyrics from {lyrics.Source}"
        : $"Line-synced lyrics from {lyrics.Source}";

    void Tick()
    {
        framePending = false;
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
        minFrameMs = menu.Visible || island.Busy ? 7.5f : 14f;
        if (animating && !fineTimer) StartPacer();
        else if (!animating && fineTimer) { fineTimer = false; timer.Start(); } // back to the cheap 20 Hz idle check
    }

    async void TrackChanged(Playback pb)
    {
        trackKey = pb?.Key;
        lyrics = null;
        searching = false;
        if (pb == null || string.IsNullOrWhiteSpace(pb.Title)) return;
        if (demo)
        {
            var a = Environment.GetCommandLineArgs();
            lyrics = a.Contains("--long") ? null : a.Contains("--fast") ? FastSet : DemoSet; // --long: no lyrics, so the title shows
            return;
        }
        if (cache.TryGetValue(trackKey, out var hit)) { lyrics = hit; return; }

        string key = trackKey;
        searching = true;
        await Task.Delay(300); // Spotify sometimes reports the new title before the new length
        var cur = Media.Current ?? pb;
        if (cur.Key != key) return; // skipped on already: that song's own lookup takes over (and caches under its own name)
        var found = await Task.Run(() => Lyrics.FetchAsync(cur, S.MoreSources));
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
        Wake();
    }

    /// The idle timer only ticks every 50 ms, so an animation starting from a key press would sit still and then
    /// jump to catch up: switch to 60 fps now and draw its first frame straight away.
    void Wake()
    {
        if (!fineTimer) StartPacer();
        Tick();
    }

    /// While animating, a background thread waits for each screen refresh and runs one frame on the UI thread.
    /// A Windows timer fires every 10-20 ms unevenly, which stutters badly on fast screens; this gives even frames:
    /// every refresh up to 125 Hz, every 2nd above that (a 199 Hz screen gets 100 fps). A playing lyric on its own
    /// gets about 66 fps, so listening costs as little as before.
    void StartPacer()
    {
        fineTimer = true;
        timer.Stop();
        var hwnd = island.Handle;
        var t = new Thread(() =>
        {
            // sleep until shortly before the frame is due, then wait for that one screen refresh: one wake-up per frame
            var sleeper = Native.CreateWaitableTimerExW(IntPtr.Zero, null, 2 /*HIGH_RESOLUTION*/, 0x1F0003 /*ALL_ACCESS*/);
            long last = Stopwatch.GetTimestamp();
            try
            {
                while (fineTimer)
                {
                    double rest = minFrameMs - 4 - Stopwatch.GetElapsedTime(last).TotalMilliseconds;
                    if (rest > 0)
                    {
                        long due = -(long)(rest * 10_000); // relative, in 100 ns units
                        if (sleeper != IntPtr.Zero && Native.SetWaitableTimer(sleeper, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) Native.WaitForSingleObject(sleeper, 100);
                        else Thread.Sleep((int)rest);
                    }
                    Native.DwmFlush(); // returns right after the next screen refresh
                    if (Stopwatch.GetElapsedTime(last).TotalMilliseconds < minFrameMs - 1) continue; // woke a refresh early
                    last = Stopwatch.GetTimestamp();
                    // a posted message, not Invoke: Invoke costs about 3 % of a core at these rates
                    if (!framePending) { framePending = true; if (!Native.PostMessage(hwnd, Native.WM_FRAME, IntPtr.Zero, IntPtr.Zero)) return; }
                }
            }
            finally { if (sleeper != IntPtr.Zero) Native.CloseHandle(sleeper); }
        }) { IsBackground = true, Name = "frame pacer" };
        t.Start();
    }

    void CloseMenu(bool restoreFocus)
    {
        if (!menu.Open || quitting) return;
        menu.Fold();
        Wake();
        if (restoreFocus && prevForeground != IntPtr.Zero && Native.IsWindow(prevForeground)) Native.SetForegroundWindow(prevForeground);
    }

    public void Quit()
    {
        quitting = true;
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
