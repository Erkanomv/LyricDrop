// EXPERIMENTAL: makes word-timed lyrics for songs that have none on LRCLIB. While such a song plays, it records what's
// playing (Windows loopback, 16 kHz mono, in memory only). When the song ends, Whisper listens to the recording on this
// PC and the lyrics are saved in %APPDATA%\LyricDrop\made; the next time the song plays they're used like any lyrics.
// To remove the feature: delete this file, the Whisper.net and NAudio lines in LyricDrop.csproj, and the lines marked
// "made lyrics (experimental)" in App.cs and Settings.cs.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using NAudio.Wave;
using Whisper.net;

namespace LyricDrop;

sealed class LyricMaker : IDisposable
{
    const string ModelName = "ggml-large-v3-turbo-q5_0.bin"; // Whisper large-v3-turbo, quantised: its most accurate fast model, ~550 MB
    const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + ModelName;
    const int Rate = 16000;       // Whisper listens at 16 kHz mono
    const int MinBlockMs = 15000; // shorter stretches (a skip, a seek) aren't worth a listen

    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LyricDrop");
    public static string Folder => Path.Combine(Root, "made");
    static string ModelPath => Path.Combine(Root, "models", ModelName);

    /// What the panel shows while this is busy; null when idle.
    public volatile string Status;

    readonly Func<Playback> playing;
    readonly CancellationTokenSource stop = new();
    readonly BlockingCollection<Take> jobs = new();
    readonly Thread worker;
    readonly object gate = new();
    WasapiLoopbackCapture capture;

    sealed class Block { public long StartMs; public readonly List<float> Audio = new(); }
    sealed record Take(Playback Song, List<Block> Blocks);

    // the recording (capture thread and Listen, under gate)
    Playback recSong;
    List<Block> blocks = new();
    Block cur;
    double phase, acc; int accN;

    public LyricMaker(Func<Playback> playing)
    {
        this.playing = playing;
        worker = new Thread(Work) { IsBackground = true, Name = "lyric maker", Priority = ThreadPriority.BelowNormal };
        worker.Start();
    }

    /// The song to record (one with no lyrics yet), or null for none. Called whenever the song or its lyrics change.
    public void Listen(Playback song)
    {
        lock (gate)
        {
            if (song?.Key == recSong?.Key) return;
            Hand();
            recSong = song;
        }
        try
        {
            if (song != null && capture == null)
            {
                capture = new WasapiLoopbackCapture();
                if (capture.WaveFormat.BitsPerSample is not (32 or 16)) throw new NotSupportedException($"{capture.WaveFormat.BitsPerSample}-bit audio");
                capture.DataAvailable += (_, e) => { try { OnAudio(e.Buffer, e.BytesRecorded); } catch (Exception ex) { Log.Write("made lyrics audio: " + ex.Message); } };
                capture.StartRecording();
            }
            else if (song == null && capture != null) { capture.StopRecording(); capture.Dispose(); capture = null; }
        }
        catch (Exception e) { Log.Write("made lyrics capture: " + e.Message); capture = null; }
    }

    /// Queues what was recorded of the current song for a listen. Called under gate.
    void Hand()
    {
        EndBlock();
        if (recSong != null && blocks.Count > 0) jobs.Add(new Take(recSong, blocks));
        blocks = new();
    }

    void EndBlock()
    {
        if (cur != null && cur.Audio.Count * 1000L / Rate >= MinBlockMs) blocks.Add(cur);
        cur = null;
    }

    void OnAudio(byte[] data, int bytes)
    {
        var pb = playing();
        lock (gate)
        {
            if (recSong == null || pb?.Key != recSong.Key || !pb.Playing) { EndBlock(); return; } // paused or moved on
            var f = capture.WaveFormat;
            int ch = f.Channels, bps = f.BitsPerSample / 8, frames = bytes / (ch * bps);
            long startMs = pb.PositionMs - frames * 1000L / f.SampleRate; // the song's position at this buffer's first sample
            if (cur != null && Math.Abs(cur.StartMs + cur.Audio.Count * 1000L / Rate - startMs) > 1500) EndBlock(); // a seek
            if (cur == null) { cur = new Block { StartMs = Math.Max(0, startMs) }; phase = acc = 0; accN = 0; }

            // mix to mono, and down to 16 kHz by averaging each group of samples (which also filters what 16 kHz can't hold)
            double step = f.SampleRate / (double)Rate;
            for (int i = 0; i < frames; i++)
            {
                float s = 0;
                for (int c = 0; c < ch; c++)
                {
                    int o = (i * ch + c) * bps;
                    s += bps == 4 ? BitConverter.ToSingle(data, o) : BitConverter.ToInt16(data, o) / 32768f;
                }
                acc += s / ch; accN++;
                if ((phase += 1) >= step) { cur.Audio.Add((float)(acc / accN)); acc = 0; accN = 0; phase -= step; }
            }
        }
    }

    // ---------------- listening, after the song ----------------

    void Work()
    {
        Git("pull", "-q", "--rebase"); // lyrics made on your other PCs
        try
        {
            foreach (var take in jobs.GetConsumingEnumerable(stop.Token))
            {
                // Whisper's own threads can't be given a lower priority, so the whole app steps back while it listens:
                // a game or anything else in front gets the CPU first
                var me = Process.GetCurrentProcess();
                try { me.PriorityClass = ProcessPriorityClass.BelowNormal; Transcribe(take); }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { Log.Write("made lyrics: " + e); }
                finally { Status = null; try { me.PriorityClass = ProcessPriorityClass.Normal; } catch { } }
            }
        }
        catch (OperationCanceledException) { }
    }

    void Transcribe(Take take)
    {
        EnsureModel();
        Status = $"Making lyrics for “{take.Song.Title}”…";
        var sw = Stopwatch.StartNew();
        long heardMs = take.Blocks.Sum(b => b.Audio.Count * 1000L / Rate);
        // the model is loaded only for this, then freed: nothing stays in memory between songs
        using var factory = WhisperFactory.FromPath(ModelPath);
        using var processor = factory.CreateBuilder()
            .WithLanguage("auto")      // any language the song is in
            .WithTokenTimestamps()     // a time for every word
            .WithThreads(4)            // half the cores at most
            .WithNoContext()           // no runaway repeats of an earlier line
            .WithTemperatureInc(0)     // one pass, no retries
            .WithGreedySamplingStrategy(g => g.WithBestOf(1))
            .Build();

        var words = new List<Word>();
        foreach (var block in take.Blocks)
            foreach (var seg in processor.ProcessAsync(block.Audio.ToArray(), stop.Token).ToBlockingEnumerable())
            {
                var ws = new List<Word>(); var sb = new StringBuilder(); long w0 = -1, w1 = 0;
                void Flush()
                {
                    var t = sb.ToString().Trim();
                    if (t.Length > 0) ws.Add(new Word(t, w0, Math.Max(w0 + 20, w1)));
                    sb.Clear(); w0 = -1;
                }
                foreach (var tok in seg.Tokens ?? Array.Empty<WhisperToken>())
                {
                    var t = tok.Text ?? "";
                    if (t.StartsWith("[_") || t.StartsWith("<|")) continue; // timing and control tokens
                    if (t.StartsWith(' ') && sb.Length > 0) Flush();      // a leading space starts a new word
                    if (w0 < 0) w0 = block.StartMs + tok.Start * 10;      // token times are in hundredths of a second
                    w1 = block.StartMs + tok.End * 10;
                    sb.Append(t);
                }
                Flush();
                // a token can hold half a letter of Cyrillic and other scripts; the segment's own text has them whole
                var whole = (seg.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (whole.Length == ws.Count) for (int i = 0; i < ws.Count; i++) ws[i] = ws[i] with { Text = whole[i] };
                words.AddRange(ws.Where(w => !IsNoise(w.Text)));
            }
        Log.Write($"made lyrics: listened to {heardMs / 1000} s in {sw.ElapsedMilliseconds / 1000} s, {words.Count} words");
        Save(take, words);
    }

    /// Whisper's habits over music: bracketed sound labels and note symbols.
    static bool IsNoise(string t) => t.StartsWith('[') || t.StartsWith('(') || t.StartsWith('*') || !t.Any(char.IsLetterOrDigit);

    void EnsureModel()
    {
        if (File.Exists(ModelPath)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath));
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        using var r = http.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, stop.Token).GetAwaiter().GetResult();
        r.EnsureSuccessStatusCode();
        long total = r.Content.Headers.ContentLength ?? 0, got = 0;
        var tmp = ModelPath + ".part";
        using (var src = r.Content.ReadAsStream(stop.Token))
        using (var dst = File.Create(tmp))
        {
            var b = new byte[1 << 16];
            for (int n; (n = src.Read(b)) > 0;)
            {
                stop.Token.ThrowIfCancellationRequested();
                dst.Write(b, 0, n); got += n;
                if (total > 0) Status = $"Downloading the speech model, {got * 100 / total}%";
            }
        }
        if (total > 0 && got != total) throw new IOException("speech model download was cut short");
        File.Move(tmp, ModelPath, true);
    }

    // ---------------- saving: JSON with word times (plus an .lrc), merged with earlier listens ----------------

    sealed record SavedWord(string Text, long Start, long End);
    sealed record SavedLine(string Text, long Start, long End, SavedWord[] Words);
    sealed record Span(long Start, long End);
    sealed record SavedSong(string Title, string Artist, long DurationMs, string Model, DateTime Made, Span[] Heard, SavedLine[] Lines);

    static string FileFor(Playback t)
    {
        var name = $"{t.Artist} - {t.Title}";
        foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
        return Path.Combine(Folder, name.Length > 150 ? name[..150] : name);
    }

    static SavedSong Read(Playback t)
    {
        try { return JsonSerializer.Deserialize<SavedSong>(File.ReadAllText(FileFor(t) + ".json")); } catch { return null; }
    }

    static void Save(Take take, List<Word> words)
    {
        var heard = take.Blocks.Select(b => new Span(b.StartMs, b.StartMs + b.Audio.Count * 1000L / Rate)).ToList();
        // keep what an earlier listen got from parts of the song this one didn't hear
        var old = Read(take.Song);
        if (old != null)
        {
            bool Covered(long ms) => heard.Any(h => ms >= h.Start && ms < h.End);
            words.AddRange(old.Lines.SelectMany(l => l.Words).Where(w => !Covered(w.Start)).Select(w => new Word(w.Text, w.Start, w.End)));
            heard.AddRange(old.Heard ?? Array.Empty<Span>());
        }
        if (words.Count < 5) return; // a few stray words isn't a song
        words.Sort((a, b) => a.Start.CompareTo(b.Start));

        // lines break at a pause, or after 8 words
        var lines = new List<SavedLine>(); var line = new List<Word>();
        void Close() { if (line.Count > 0) lines.Add(new SavedLine(string.Join(" ", line.Select(w => w.Text)), line[0].Start, line[^1].End, line.Select(w => new SavedWord(w.Text, w.Start, w.End)).ToArray())); line.Clear(); }
        foreach (var w in words) { if (line.Count > 0 && (w.Start - line[^1].End > 900 || line.Count >= 8)) Close(); line.Add(w); }
        Close();

        Directory.CreateDirectory(Folder);
        var path = FileFor(take.Song);
        var song = new SavedSong(take.Song.Title, take.Song.Artist, take.Song.DurationMs, ModelName, DateTime.Now, Merge(heard), lines.ToArray());
        File.WriteAllText(path + ".json", JsonSerializer.Serialize(song, new JsonSerializerOptions { WriteIndented = true }));
        var lrc = new StringBuilder($"[ti:{song.Title}]\n[ar:{song.Artist}]\n[re:LyricDrop made lyrics]\n");
        foreach (var l in lines) lrc.Append($"[{T(l.Start)}]").Append(string.Join(" ", l.Words.Select(w => $"<{T(w.Start)}>{w.Text}"))).Append($" <{T(l.End)}>\n");
        File.WriteAllText(path + ".lrc", lrc.ToString());
        Log.Write($"made lyrics: saved {words.Count} words in {lines.Count} lines");
        if (Git("add", "-A") && Git("commit", "-q", "-m", $"{song.Artist} - {song.Title}")) { Git("pull", "-q", "--rebase"); Git("push", "-q"); }
        static string T(long ms) => $"{ms / 60000:00}:{ms / 1000 % 60:00}.{ms / 10 % 100:00}";
    }

    /// Keeps the folder in step with a private GitHub repo, but only where the folder has been made a clone of one by
    /// hand (so only on that PC, with its own git sign-in). Anywhere else it does nothing.
    static bool Git(params string[] args)
    {
        if (!Directory.Exists(Path.Combine(Folder, ".git"))) return false;
        try
        {
            var psi = new ProcessStartInfo("git") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            psi.ArgumentList.Add("-C"); psi.ArgumentList.Add(Folder);
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            string err = p.StandardError.ReadToEnd(); p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(120_000)) { p.Kill(); Log.Write($"made lyrics git {args[0]}: timed out"); return false; }
            if (p.ExitCode != 0) Log.Write($"made lyrics git {args[0]}: {err.Trim()}");
            return p.ExitCode == 0;
        }
        catch (Exception e) { Log.Write("made lyrics git: " + e.Message); return false; }
    }

    static Span[] Merge(List<Span> spans)
    {
        var o = new List<Span>();
        foreach (var s in spans.OrderBy(s => s.Start))
            if (o.Count > 0 && s.Start <= o[^1].End) o[^1] = o[^1] with { End = Math.Max(o[^1].End, s.End) }; else o.Add(s);
        return o.ToArray();
    }

    /// Lyrics made on an earlier play of this song, as word-synced lyrics.
    public static LyricSet Load(Playback t)
    {
        var s = t == null ? null : Read(t);
        if (s?.Lines is not { Length: > 0 }) return null;
        var lines = s.Lines.Select(l => new Line(l.Text, l.Start, l.End, l.Words.Select(w => new Word(w.Text, w.Start, w.End)).ToArray())).ToArray();
        return new LyricSet(lines, true, "this PC");
    }

    /// True once nearly all of the song has been listened to, so it needn't be recorded again.
    public static bool Complete(Playback t)
    {
        var s = t == null ? null : Read(t);
        return s?.Heard != null && t.DurationMs > 0 && s.Heard.Sum(h => h.End - h.Start) >= t.DurationMs * 0.9;
    }

    public void Dispose()
    {
        Listen(null);           // what was recorded of the current song is queued
        jobs.CompleteAdding();
        if (!worker.Join(1000)) { stop.Cancel(); worker.Join(2000); } // don't hold up quitting for a long listen
    }
}
