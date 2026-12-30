// Reads what Spotify is playing from Windows' media controls, finds the artwork on iTunes, and plays the --demo song.
using System.Diagnostics;
using Windows.Media.Control;

namespace LyricDrop;

sealed record Playback(string Title, string Artist, string Album, long DurationMs, bool Playing, long AnchorMs, long AnchorTick)
{
    public string Key => Artist + "\n" + Title;

    public long PositionMs
    {
        get
        {
            long p = AnchorMs + (Playing ? (long)Stopwatch.GetElapsedTime(AnchorTick).TotalMilliseconds : 0);
            return Math.Max(0, DurationMs > 0 ? Math.Min(DurationMs, p) : p);
        }
    }
}

/// Reads Spotify from Windows media controls (the same info the volume flyout shows).
/// Windows only reports the position on play/pause/seek, so we anchor it and run our own clock in between.
sealed class MediaReader
{
    public volatile Playback Current;
    public volatile Bitmap Cover;
    volatile GlobalSystemMediaTransportControlsSession session;
    TaskCompletionSource kick = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool demoPaused;

    /// The island's buttons: 0 previous, 1 play/pause, 2 next. Sent through Windows' media controls, like media keys.
    public void Control(int i)
    {
        if (demoLoop) { if (i == 1) demoPaused = !demoPaused; Log.Write($"control {i}"); return; }
        var s = session;
        if (s == null) return;
        _ = (i switch { 0 => s.TrySkipPreviousAsync(), 1 => s.TryTogglePlayPauseAsync(), _ => s.TrySkipNextAsync() }).AsTask()
            .ContinueWith(_ => Task.Delay(150).ContinueWith(_ => kick.TrySetResult())); // read the new state now, not in a second
    }

    string lastKey;
    TimeSpan lastPos;
    DateTimeOffset lastUpd;

    readonly bool demoLoop;
    public MediaReader(bool demo) { demoLoop = demo; _ = Task.Run(demo ? DemoLoop : Loop); }

    async Task Loop()
    {
        GlobalSystemMediaTransportControlsSessionManager mgr = null;
        while (true)
        {
            try
            {
                mgr ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                await Poll(mgr);
            }
            catch (Exception e)
            {
                Log.Write("media: " + e.Message);
                mgr = null; Current = null; lastKey = null;
                await Task.Delay(2000);
            }
            await Task.WhenAny(Task.Delay(Current?.Playing == true ? 400 : 1000), kick.Task);
            if (kick.Task.IsCompleted) kick = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    static bool IsPlayer(string id) => id.Contains("Spotify", StringComparison.OrdinalIgnoreCase) || IsRustify(id);
    static bool IsRustify(string id) => id.Contains("Rustify", StringComparison.OrdinalIgnoreCase);
    static bool IsPlaying(GlobalSystemMediaTransportControlsSession s) => s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

    async Task Poll(GlobalSystemMediaTransportControlsSessionManager mgr)
    {
        var all = mgr.GetSessions().Where(x => IsPlayer(x.SourceAppUserModelId)).ToList();
        // Spotify and Rustify can both be open: follow the one that plays, else stay with the last one
        var s = all.FirstOrDefault(IsPlaying) ?? all.FirstOrDefault(x => x.SourceAppUserModelId == session?.SourceAppUserModelId) ?? all.FirstOrDefault();
        session = s;
        if (s == null) { Current = null; lastKey = null; return; }

        var props = await s.TryGetMediaPropertiesAsync();
        var tl = s.GetTimelineProperties();
        bool playing = IsPlaying(s);
        string title = props?.Title ?? "", artist = props?.Artist ?? "", album = props?.AlbumTitle ?? "";
        string key = artist + "\n" + title;
        long dur = (long)(tl.EndTime - tl.StartTime).TotalMilliseconds;
        var prev = Current;
        long anchor, tick = Stopwatch.GetTimestamp();

        if (key != lastKey || tl.Position != lastPos || tl.LastUpdatedTime != lastUpd || prev == null)
        {
            // fresh sample from Windows: position + time since Spotify reported it
            double age = playing ? (DateTimeOffset.Now - tl.LastUpdatedTime).TotalMilliseconds : 0;
            if (age < 0 || age > 300_000) age = 0;
            anchor = (long)(tl.Position.TotalMilliseconds + age);
        }
        else if (playing != prev.Playing) anchor = prev.PositionMs; // paused/resumed without a new sample
        else { anchor = prev.AnchorMs; tick = prev.AnchorTick; }

        if (key != lastKey) { Cover = null; _ = LoadCover(props, title, artist, key, IsRustify(s.SourceAppUserModelId)); }
        lastKey = key; lastPos = tl.Position; lastUpd = tl.LastUpdatedTime;
        Current = new Playback(title, artist, album, dur, playing, anchor, tick);
    }

    /// A sharp cover: Apple's 600 px artwork when the song clearly matches (like SpotOnFy),
    /// else Spotify's own thumbnail with the Spotify logo strip cut off.
    async Task LoadCover(GlobalSystemMediaTransportControlsSessionMediaProperties props, string title, string artist, string key, bool clean)
    {
        Bitmap found = null;
        try { found = await ITunesCover(title, artist); }
        catch (Exception e) { Log.Write("cover lookup: " + e.Message); }
        try
        {
            if (found == null && props?.Thumbnail != null)
            {
                using var ras = await props.Thumbnail.OpenReadAsync();
                using var st = ras.AsStreamForRead();
                using var img = Image.FromStream(st);
                // Spotify stamps its logo along the bottom: keep the square above it (Rustify's cover is clean)
                int side = clean ? Math.Min(img.Width, img.Height) : (int)(img.Height * 0.8);
                found = Square(img, new Rectangle((img.Width - side) / 2, 0, side, side));
            }
        }
        catch (Exception e) { Log.Write("cover: " + e.Message); }
        if (found != null && key == lastKey) Cover = found; // ignore a slow answer for a song that already changed
    }

    static async Task<Bitmap> ITunesCover(string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        string term = Uri.EscapeDataString(artist + " " + Simplify(title));
        using var cts = new CancellationTokenSource(4000);
        using var doc = System.Text.Json.JsonDocument.Parse(await Lyrics.Http.GetStringAsync("https://itunes.apple.com/search?media=music&entity=song&limit=8&term=" + term, cts.Token));
        foreach (var r in doc.RootElement.GetProperty("results").EnumerateArray())
        {
            if (!r.TryGetProperty("artworkUrl100", out var art) || !SameSong(title, artist, Str(r, "trackName"), Str(r, "artistName"))) continue;
            var uri = new Uri(art.GetString().Replace("100x100bb", "600x600bb"));
            if (uri.Scheme != "https" || !uri.Host.EndsWith(".mzstatic.com")) return null; // only Apple's image servers
            var bytes = await Lyrics.Http.GetByteArrayAsync(uri, cts.Token);
            if (bytes.Length == 0 || bytes.Length > 1_500_000) return null;
            using var ms = new MemoryStream(bytes);
            using var img = Image.FromStream(ms);
            if (img.Width > 3000 || img.Height > 3000) return null;
            return Square(img, new Rectangle(0, 0, img.Width, img.Height));
        }
        return null;
    }

    /// 256 px copy (the island and menu never draw it bigger), scaled once with good filtering.
    static Bitmap Square(Image img, Rectangle src)
    {
        var bmp = new Bitmap(256, 256, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        g.DrawImage(img, new Rectangle(0, 0, 256, 256), src, GraphicsUnit.Pixel);
        return bmp;
    }

    /// Same song: titles equal once versions/features are dropped, and the main artist appears in theirs.
    public static bool SameSong(string title, string artist, string theirTitle, string theirArtist)
    {
        string a = Simplify(title), b = Simplify(theirTitle);
        if (a.Length == 0 || a != b) return false;
        string main = Norm(System.Text.RegularExpressions.Regex.Split(artist ?? "", ",|&| feat\\.| ft\\.| x ")[0]);
        return main.Length > 0 && Norm(theirArtist).Contains(main);
    }

    static string Simplify(string title)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(title ?? "", @"\(.*?\)|\[.*?\]", " ");
        int dash = t.IndexOf(" - ", StringComparison.Ordinal);
        return Norm(dash > 0 ? t[..dash] : t);
    }

    static string Norm(string s) => System.Text.RegularExpressions.Regex.Replace((s ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+", "");
    static string Str(System.Text.Json.JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : "";

    // --demo: a made-up 24 s song with its own drawn cover, so the overlay can be checked (and shown) without Spotify.
    async Task DemoLoop()
    {
        long start = Stopwatch.GetTimestamp();
        Cover = DemoCover();
        while (true)
        {
            long ms = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds % 24_000;
            // --long: a very long made-up title, to check how the island fits and scrolls it
            string title = Environment.GetCommandLineArgs().Contains("--long") ? "City Lights After Midnight on the Long Road Home (Extended Night Drive Version)" : "City Lights";
            Current = new Playback(title, "Nova Lane", "", 24_000, !demoPaused, ms, Stopwatch.GetTimestamp());
            await Task.Delay(1000);
        }
    }

    /// A retro sunset: a striped orange sun over a night sky. Made up, so screenshots carry nobody's artwork.
    static Bitmap DemoCover()
    {
        const int n = 600;
        var bmp = new Bitmap(n, n);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var all = new Rectangle(0, 0, n, n);
        using (var sky = new System.Drawing.Drawing2D.LinearGradientBrush(all, Color.FromArgb(22, 28, 66), Color.FromArgb(70, 24, 60), 90f))
            g.FillRectangle(sky, all);
        var sun = new RectangleF(130, 120, 340, 340);
        using (var sb = new System.Drawing.Drawing2D.LinearGradientBrush(sun, Color.FromArgb(255, 196, 70), Color.FromArgb(255, 74, 92), 90f))
            g.FillEllipse(sb, sun);
        using (var band = new SolidBrush(Color.FromArgb(52, 26, 62))) // stripes cut through the lower half, thicker towards the bottom
            for (int k = 0; k < 6; k++) g.FillRectangle(band, 0, 300 + k * 28 + k * k * 2, n, 4 + k * 3);
        using (var ground = new SolidBrush(Color.FromArgb(14, 12, 30))) g.FillRectangle(ground, 0, 470, n, n - 470);
        using var line = new Pen(Color.FromArgb(150, 255, 90, 120), 2f);
        for (int k = 0; k < 5; k++) g.DrawLine(line, 0, 480 + k * k * 9, n, 480 + k * k * 9); // a grid floor going away
        for (int k = -6; k <= 6; k++) g.DrawLine(line, n / 2 + k * 24, 470, n / 2 + k * 140, n);
        return bmp;
    }
}
