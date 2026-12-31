// New versions from the project's GitHub page: finds them, downloads the exe, checks it and swaps it in.
using System.Security.Cryptography;
using System.Text.Json;

namespace LyricDrop;

/// Looks shortly after starting and every half hour. Nothing is downloaded until Update is clicked. The new exe has to match
/// the SHA-256 the release lists, and only the exe itself is replaced. All state changes happen on the UI thread.
sealed class Updates
{
    public enum Step { None, Out, Getting, Ready, Done, Failed }
    public sealed record News(string Version, string Url, string Sha);

    const string Releases = "https://github.com/Erkanomv/LyricDrop/releases/";
    const string From = Releases + "download/";
    static readonly string Exe = Environment.ProcessPath; // read at startup, before an update renames the running file
    public static readonly string Have = typeof(Updates).Assembly.GetName().Version.ToString(3);

    public Step State { get; private set; }
    public News New { get; private set; }
    /// Goes up with every change of state, so a window can tell there's something new to show.
    public int Stamp { get; private set; }
    public float Progress => State is Step.Ready or Step.Done ? 1 : progress;
    public event Action Changed;
    volatile float progress;
    bool looked, looking, fake;

    public bool Busy => State is Step.Getting or Step.Ready;
    /// The ring is showing instead of the button.
    public bool Ring => Busy || State == Step.Done;
    /// What the button says, or null when there's nothing to click.
    public string Button => State switch { Step.Out => "Update", Step.Failed => "Retry", _ => null };
    /// The notification's two lines.
    public (string Title, string Text) Notice => State switch
    {
        Step.Getting => ("Updating", "LyricDrop " + New.Version),
        Step.Ready => ("Restarting", "LyricDrop " + New.Version),
        Step.Done => ("Updated", "LyricDrop " + Have),
        Step.Failed => ("Update Failed", "Please try again"),
        _ => ("Update Available", "LyricDrop " + New?.Version),
    };
    /// The settings row: its label, and what it says when there's no button.
    public string Label => State is Step.None or Step.Done ? "Software Update" : "LyricDrop " + New.Version;
    public string Status => looking ? "Checking…" : looked ? "Up to date" : "Version " + Have;

    void Set(Step s) { State = s; Stamp++; Changed?.Invoke(); }

    public async void Watch()
    {
        await Task.Delay(3000); // let the start itself be over first
        Tidy(Exe);
        while (true)
        {
            bool ok = await Look();
            await Task.Delay(ok ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(5));
        }
    }

    /// Asks GitHub for the newest version. False when it couldn't be reached.
    public async Task<bool> Look()
    {
        if (looking || Busy || fake) return true;
        looking = true; Changed?.Invoke();
        try
        {
            var found = await Task.Run(Newest);
            looked = true;
            if (found != null && !Busy && found != New) { New = found; Set(Step.Out); }
            return true;
        }
        catch (Exception e) { Log.Write("looking for updates: " + e.Message); return false; }
        finally { looking = false; Changed?.Invoke(); }
    }

    /// The button: gets the new version and puts it in place. The app restarts itself once State is Ready.
    public async void Go()
    {
        if (State is Step.None or Step.Done) { await Look(); return; }
        if (Busy) return;
        progress = 0;
        Set(Step.Getting);
        try
        {
            if (fake) for (int i = 1; i <= 25; i++) { await Task.Delay(100); progress = i / 25f; }
            else
            {
                New = await Task.Run(Newest) ?? New; // the notification may have been up for a while
                var n = New;
                await Task.Run(async () => Put(Exe, await Download(n.Url), n.Sha));
            }
            Set(Step.Ready);
        }
        catch (Exception e) { Log.Write("updating: " + e.Message); Set(Step.Failed); }
    }

    /// --demo --update: this version, announced as if it were new, so the notification can be seen. Downloads nothing.
    public async void Demo() { fake = looked = true; await Task.Delay(3000); New = new(Have, "", ""); Set(Step.Out); }

    /// This copy was just started by an update: begin where the old one is, still saying "Restarting" ...
    public void Resume() { New = new(Have, "", ""); State = Step.Ready; Stamp++; }
    /// ... and say it's done once the old one is gone.
    public void Finish() => Set(Step.Done);

    static async Task<News> Newest()
    {
        // written by the release build in the form of GitHub's API, which itself only answers 60 times an hour per connection
        // for some minutes after a release GitHub can still answer with the old one, or "not found": the changing end asks it afresh
        using var r = await Lyrics.Http.GetAsync(Releases + "latest/download/latest.json?" + DateTime.UtcNow.Ticks);
        r.EnsureSuccessStatusCode();
        return Read(await r.Content.ReadAsStringAsync(), Have);
    }

    /// The release in this answer, if it's newer than `have`, complete, and from this project's own page.
    internal static News Read(string json, string have)
    {
        using var d = JsonDocument.Parse(json);
        if (!d.RootElement.TryGetProperty("tag_name", out var tag) || !d.RootElement.TryGetProperty("assets", out var assets)) return null;
        string v = tag.GetString()?.TrimStart('v');
        if (!Version.TryParse(v, out var got) || got <= Version.Parse(have)) return null;
        foreach (var a in assets.EnumerateArray())
        {
            if (a.GetProperty("name").GetString() != "LyricDrop.exe") continue;
            string url = a.GetProperty("browser_download_url").GetString(), sha = a.GetProperty("digest").GetString();
            if (url.StartsWith(From) && sha.StartsWith("sha256:") && sha.Length == 7 + 64) return new News(v, url, sha[7..].ToLowerInvariant());
        }
        return null;
    }

    async Task<byte[]> Download(string url)
    {
        using var stall = new CancellationTokenSource(30_000); // gives up after 30 s without any data
        using var r = await Lyrics.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
        r.EnsureSuccessStatusCode();
        long size = r.Content.Headers.ContentLength ?? 0;
        using var from = await r.Content.ReadAsStreamAsync(stall.Token);
        using var to = new MemoryStream((int)Math.Clamp(size, 0, 100_000_000));
        var part = new byte[1 << 16];
        for (int n; (n = await from.ReadAsync(part, stall.Token)) > 0;)
        {
            to.Write(part, 0, n);
            if (to.Length > 200_000_000) throw new IOException("the download is far too big");
            if (size > 0) progress = Math.Min(1, to.Length / (float)size);
            stall.CancelAfter(30_000);
        }
        return to.ToArray();
    }

    /// Windows lets a running program be renamed, but not overwritten.
    internal static void Put(string exe, byte[] b, string sha)
    {
        if (!Path.GetFileName(exe).Equals("LyricDrop.exe", StringComparison.OrdinalIgnoreCase)) throw new IOException("not running from LyricDrop.exe");
        if (Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant() != sha || b is not [(byte)'M', (byte)'Z', ..]) throw new IOException("the download isn't the released file");
        string fresh = exe + ".new", old = exe + ".old";
        File.WriteAllBytes(fresh, b);
        File.Delete(old);
        File.Move(exe, old);
        try { File.Move(fresh, exe); }
        catch { File.Move(old, exe); throw; } // back to how it was
    }

    /// Removes what the last update left behind.
    static void Tidy(string exe)
    {
        foreach (var f in new[] { exe + ".old", exe + ".new" })
            try { File.Delete(f); } catch (Exception e) { Log.Write("tidying up: " + e.Message); }
    }

    /// Starts the version that's now in place. It takes over from this one: see App.HandOver.
    public void Start() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Exe, fake ? "--demo --updated" : "--updated") { UseShellExecute = false });

    /// Self-check: only newer, complete releases from the right page count, and a wrong file never replaces the program.
    public static bool Test()
    {
        static string Rel(string tag, string url) => $$"""{"tag_name":"{{tag}}","assets":[{"name":"LyricDrop.exe","digest":"sha256:{{new string('A', 64)}}","browser_download_url":"{{url}}"}]}""";
        string ok = From + "v1.10.0/LyricDrop.exe";
        bool read = Read(Rel("v1.10.0", ok), "1.9.1")?.Version == "1.10.0" && Read(Rel("v1.9.1", ok), "1.9.1") == null && Read(Rel("v1.9.0", ok), "1.9.1") == null
            && Read(Rel("v1.10.0", "https://example.com/LyricDrop.exe"), "1.9.1") == null && Read("{}", "1.9.1") == null;

        var dir = Directory.CreateTempSubdirectory("lyricdrop-update-").FullName;
        try
        {
            string exe = Path.Combine(dir, "LyricDrop.exe");
            byte[] one = "MZ one"u8.ToArray(), two = "MZ two"u8.ToArray();
            string sha = Convert.ToHexString(SHA256.HashData(two)).ToLowerInvariant();
            File.WriteAllBytes(exe, one);
            bool refused = false;
            try { Put(exe, "MZ bad"u8.ToArray(), sha); } catch (IOException) { refused = File.ReadAllBytes(exe).SequenceEqual(one); }
            Put(exe, two, sha);
            return read && refused && File.ReadAllBytes(exe).SequenceEqual(two) && File.ReadAllBytes(exe + ".old").SequenceEqual(one);
        }
        finally { Directory.Delete(dir, true); }
    }
}
