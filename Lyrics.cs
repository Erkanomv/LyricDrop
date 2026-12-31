// Finds synced lyrics on LRCLIB, reads the word- and line-timed formats, and holds the --selftest checks.
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LyricDrop;

sealed record Word(string Text, long Start, long End);
sealed record Line(string Text, long Start, long End, Word[] Words);
sealed record LyricSet(Line[] Lines, bool WordSync, string Source);

/// Synced lyrics from LRCLIB (https://lrclib.net). Word timing comes from its "lyricsfile" when the song has it,
/// otherwise line timing from LRC, with words spread across the line.
static class Lyrics
{
    public static readonly HttpClient Http = MakeHttp();

    static HttpClient MakeHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LyricDrop/1.0 (desktop lyrics overlay)");
        return h;
    }

    static string E(string s) => Uri.EscapeDataString(s ?? "");

    public static async Task<LyricSet> FetchAsync(Playback t, bool more = false)
    {
        var set = await LrcLibAsync(t);
        if (more && set?.WordSync != true) set = await NetEase.FetchAsync(t) ?? set; // more sources (experimental)
        return Clean(set, t);
    }

    // ---------- lines that aren't sung ----------

    // credits like "Lyrics by …", "Written by …", "作词 : …", "Producer: …"
    static readonly Regex CreditRx = new(@"^\s*[\[(（【]?\s*(?:(?:作词|作曲|编曲|制作人|制作|监制|混音|母带|和声|录音|出品|发行|词|曲)\s*[:：]|(?:lyrics?|music|words|written|composed|composer|lyricist|produced|producer|arranged|arranger|mixed|mastered|recorded|engineered|vocals|synced|sync|timed|timing|transcribed|transcription|lrc|subtitles?|edited|uploaded|created|provided|source)\b[^:：]{0,20}(?:[:：]|\b(?:by|from)\b))",
        RegexOptions.IgnoreCase);
    // watermarks: web addresses, copyright marks, lyric sites and apps, sign-offs
    static readonly Regex MarkRx = new(@"https?://|www\.|\.(?:com|net|org|ru|cn|io|me|tv|info|co)\b|©|℗|\(c\)\s*\d{4}|rentanadviser|megalobiz|lyricsify|musixmatch|lrclib|netease|网易云|qq音乐|kugou|酷狗|azlyrics|genius\.|^\s*(?:enjoy|thanks? for (?:listening|watching))\W*$",
        RegexOptions.IgnoreCase);

    /// Drops lines that aren't sung: credits, "Artist - Title" headers, and the watermarks some files carry
    /// (a site's address, "Synced by …"), wherever in the song they are.
    public static LyricSet Clean(LyricSet set, Playback t)
    {
        if (set == null) return null;
        var keep = set.Lines.Where(l => !NotSung(l.Text, t)).ToArray();
        if (keep.Length < set.Lines.Length) Log.Write($"lyrics: dropped {set.Lines.Length - keep.Length} credit or watermark lines");
        return keep.Length == set.Lines.Length ? set : keep.Length == 0 ? null : set with { Lines = keep };
    }

    static bool NotSung(string text, Playback t)
    {
        if (CreditRx.IsMatch(text) || MarkRx.IsMatch(text)) return true;
        // a header naming both the artist and the song ("Artist - Title", "Title by Artist")
        static string Plain(string x) => Regex.Replace((x ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
        string n = Plain(text), title = Norm(t?.Title), artist = Norm(t?.Artist);
        return title.Length > 0 && artist.Length > 0 && n.Contains(title) && n.Contains(artist) && n.Length <= title.Length + artist.Length + 6;
    }

    static async Task<LyricSet> LrcLibAsync(Playback t)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            string q = $"track_name={E(t.Title)}&artist_name={E(t.Artist)}&album_name={E(t.Album)}";
            if (t.DurationMs > 0) q += $"&duration={Math.Round(t.DurationMs / 1000.0)}";
            using (var r = await Http.GetAsync("https://lrclib.net/api/get?" + q))
                if (r.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                    var set = FromLrcLib(doc.RootElement, t);
                    if (set != null) return Done(set);
                }
                else if (r.StatusCode != HttpStatusCode.NotFound) Log.Write($"lrclib get HTTP {(int)r.StatusCode}");

            // exact lookup missed (album/duration differ): search and take the first result that really matches
            using var s = await Http.GetAsync($"https://lrclib.net/api/search?track_name={E(t.Title)}&artist_name={E(t.Artist)}");
            if (!s.IsSuccessStatusCode) { Log.Write($"lrclib search HTTP {(int)s.StatusCode}"); return null; }
            using var list = JsonDocument.Parse(await s.Content.ReadAsStringAsync());
            foreach (var item in list.RootElement.EnumerateArray())
                if (FromLrcLib(item, t) is { } set) return Done(set);
            Log.Write($"lyrics: none found ({sw.ElapsedMilliseconds} ms)");
            return null;
        }
        catch (Exception e) { Log.Write("lyrics: " + e.Message); return null; }

        LyricSet Done(LyricSet set)
        {
            Log.Write($"lyrics: {set.Source} {(set.WordSync ? "word" : "line")} sync, {set.Lines.Length} lines ({sw.ElapsedMilliseconds} ms)");
            return set;
        }
    }

    static LyricSet FromLrcLib(JsonElement o, Playback t)
    {
        long dur = (long)(Num(o, "duration") * 1000);
        if (!Matches(t, Str(o, "trackName"), Str(o, "artistName"), dur)) return null;
        if (o.TryGetProperty("hasWordSync", out var hw) && hw.ValueKind == JsonValueKind.True && Str(o, "lyricsfile") is { Length: > 0 } lf)
        {
            var lines = ParseLyricsFile(lf);
            if (lines.Length > 0) return new LyricSet(lines, true, "LRCLIB");
        }
        if (Str(o, "syncedLyrics") is { Length: > 0 } synced)
        {
            var (lines, word) = ParseLrc(synced, dur);
            if (lines.Length > 0) return new LyricSet(lines, word, "LRCLIB");
        }
        return null;
    }

    static string Str(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double Num(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    // ---------- matching: refuse lyrics of a different song or version ----------

    public static bool Matches(Playback t, string title, string artist, long durMs)
    {
        if (t.DurationMs > 0 && durMs > 0 && Math.Abs(t.DurationMs - durMs) > 8000) return false;
        return Similar(Norm(t.Title), Norm(title)) && Similar(Norm(t.Artist), Norm(artist));
    }

    static string Norm(string s)
    {
        s = (s ?? "").ToLowerInvariant();
        s = Regex.Replace(s, @"\(.*?\)|\[.*?\]|\s-\s.*$", " ");
        return Regex.Replace(s, @"[^\p{L}\p{N}]+", " ").Trim();
    }

    static bool Similar(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        if (a.Contains(b) || b.Contains(a)) return true;
        var aw = a.Split(' '); var bw = b.Split(' ');
        int common = aw.Count(w => w.Length > 1 && bw.Contains(w));
        return common * 2 >= Math.Min(aw.Length, bw.Length) && common > 0;
    }

    // ---------- LRCLIB "lyricsfile": a small YAML document with per-word times ----------
    // lines:
    // - text: "..."      start_ms: n   end_ms: n
    //   words:
    //   - text: "word "  start_ms: n   end_ms: n

    public static Line[] ParseLyricsFile(string yaml)
    {
        var lines = new List<Line>();
        string section = null, lText = null; long lStart = 0, lEnd = 0;
        var words = new List<(string Text, long Start, long End)>();
        (string Text, long Start, long End)? w = null;

        void FlushWord() { if (w is { } x) words.Add(x); w = null; }
        void FlushLine()
        {
            FlushWord();
            if (lText != null) lines.Add(MakeLine(lText, lStart, lEnd, words));
            lText = null; words.Clear();
        }

        foreach (var raw in yaml.Replace("\r", "").Split('\n'))
        {
            if (raw.Trim().Length == 0 || raw.TrimStart().StartsWith('#')) continue;
            int indent = raw.Length - raw.TrimStart().Length;
            var s = raw.TrimStart();
            bool item = s.StartsWith("- ");
            if (item) { s = s[2..]; indent += 2; }
            int colon = s.IndexOf(':');
            if (colon < 0) continue;
            string key = s[..colon].Trim(), val = s[(colon + 1)..];
            if (indent == 0) { section = key; continue; }
            if (section != "lines") continue;

            if (indent == 2)
            {
                if (item) { FlushLine(); lText = ""; }
                if (key == "text") lText = Scalar(val);
                else if (key == "start_ms") lStart = Long(val);
                else if (key == "end_ms") lEnd = Long(val);
            }
            else if (indent == 4)
            {
                if (item) { FlushWord(); w = ("", 0, 0); }
                if (w is not { } cur) continue;
                if (key == "text") w = (Scalar(val), cur.Start, cur.End);
                else if (key == "start_ms") w = (cur.Text, Long(val), cur.End);
                else if (key == "end_ms") w = (cur.Text, cur.Start, Long(val));
            }
        }
        FlushLine();
        return lines.Where(l => l.Words.Length > 0).OrderBy(l => l.Start).ToArray();
    }

    // Word items may be syllables: a piece with no trailing space joins the next piece into one shown word.
    // Many files give words only a start: such a word lasts until the next one starts, and the last until the line ends.
    internal static Line MakeLine(string text, long start, long end, List<(string Text, long Start, long End)> parts)
    {
        for (int i = 0; i < parts.Count; i++)
            if (parts[i].End <= parts[i].Start)
            {
                long e = i + 1 < parts.Count ? parts[i + 1].Start : end;
                parts[i] = parts[i] with { End = e > parts[i].Start ? e : parts[i].Start + 400 };
            }
        var words = new List<Word>();
        string buf = ""; long ws = -1, we = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (ws < 0) ws = p.Start;
            buf += p.Text; we = Math.Max(we, p.End);
            if (p.Text.EndsWith(' ') || i == parts.Count - 1)
            {
                var t = buf.Trim();
                if (t.Length > 0) words.Add(new Word(t, ws, Math.Max(ws + 20, we)));
                buf = ""; ws = -1; we = 0;
            }
        }
        text = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        if (text.Length == 0) text = string.Join(" ", words.Select(x => x.Text));
        if (words.Count > 0) { start = Math.Min(start, words[0].Start); end = Math.Max(end, words[^1].End); }
        return new Line(text, start, Math.Max(start + 250, end), words.ToArray());
    }

    static long Long(string v) => long.TryParse(v.Trim(), out var n) ? n : 0;

    static string Scalar(string v)
    {
        v = v.Trim();
        if (v.Length >= 2 && v[0] == '"' && v[^1] == '"')
        {
            try { return JsonSerializer.Deserialize<string>(v); } catch { return v[1..^1]; }
        }
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return v[1..^1].Replace("''", "'");
        return v;
    }

    // ---------- LRC (line times, optional <mm:ss.xx> word tags) ----------

    static readonly Regex LineTag = new(@"\[(\d{1,3}):(\d{1,2}(?:\.\d+)?)\]");
    static readonly Regex WordTag = new(@"<(\d{1,3}):(\d{1,2}(?:\.\d+)?)>");

    static long Ms(Match m) => (long)Math.Round((long.Parse(m.Groups[1].Value) * 60 + double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)) * 1000);

    public static (Line[] Lines, bool WordSync) ParseLrc(string raw, long durMs)
    {
        var pending = new List<(long Start, string Text, List<Word> Words)>();
        bool wordSync = false;
        foreach (var rawLine in raw.Replace("\r", "").Split('\n'))
        {
            var l = rawLine.Trim();
            int i = 0; var starts = new List<long>();
            for (Match m; (m = LineTag.Match(l, i)).Success && m.Index == i; i = m.Index + m.Length) starts.Add(Ms(m));
            if (starts.Count == 0) continue;
            string rest = l[i..];
            var tags = WordTag.Matches(rest);
            var words = new List<Word>();
            for (int k = 0; k < tags.Count; k++)
            {
                int from = tags[k].Index + tags[k].Length, to = k + 1 < tags.Count ? tags[k + 1].Index : rest.Length;
                string w = rest[from..to].Trim();
                if (w.Length == 0) continue;
                long s = Ms(tags[k]), e = k + 1 < tags.Count ? Ms(tags[k + 1]) : s + 400;
                words.Add(new Word(w, s, Math.Max(s + 20, e)));
            }
            string text = Regex.Replace(WordTag.Replace(rest, ""), @"\s+", " ").Trim();
            if (text.Length == 0) continue;
            if (words.Count > 0) wordSync = true;
            foreach (var s in starts)
                pending.Add((s, text, words.Select(w => w with { Start = w.Start + s - starts[0], End = w.End + s - starts[0] }).ToList()));
        }

        pending.Sort((a, b) => a.Start.CompareTo(b.Start));
        var lines = new Line[pending.Count];
        for (int k = 0; k < pending.Count; k++)
        {
            var p = pending[k];
            long next = k + 1 < pending.Count ? pending[k + 1].Start : (durMs > 0 ? durMs : p.Start + 5000);
            long end = p.Words.Count > 0 ? Math.Min(p.Words[^1].End, next) : Math.Min(next, p.Start + Hold(p.Text));
            end = Math.Max(p.Start + 250, end);
            lines[k] = new Line(p.Text, p.Start, end, p.Words.Count > 0 ? p.Words.ToArray() : Estimate(p.Text, p.Start, end));
        }
        return (lines, wordSync);
    }

    static long Hold(string text) => Math.Clamp(650 + text.Split(' ').Length * 360, 1200, 5500);

    /// Line-only lyrics: spread the words over 90 % of the line by letter count.
    public static Word[] Estimate(string text, long start, long end)
    {
        var toks = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        long span = (end - start) * 9 / 10, total = toks.Sum(t => Math.Max(1, t.Length)), acc = 0, cur = start;
        var ws = new Word[toks.Length];
        for (int i = 0; i < toks.Length; i++)
        {
            acc += Math.Max(1, toks[i].Length);
            long e = start + span * acc / total;
            ws[i] = new Word(toks[i], cur, Math.Max(cur + 1, e));
            cur = ws[i].End;
        }
        return ws;
    }

    // Our own placeholder text for --demo and the style preview (shown while the menu is open and nothing plays).
    public static LyricSet Sample(params string[] texts) => Sample(3000, texts);

    /// Made-up lyrics, one line every gapMs. Short gaps (--demo --fast) make rapid-fire lines with word timing.
    public static LyricSet Sample(int gapMs, params string[] texts)
    {
        var lines = new Line[texts.Length];
        for (int i = 0; i < texts.Length; i++)
        {
            long s = 600 + i * gapMs, e = s + gapMs * 9 / 10;
            lines[i] = new Line(texts[i], s, e, Estimate(texts[i], s, e));
        }
        return new LyricSet(lines, gapMs < 3000, "SAMPLE");
    }

    // ---------- self-check: LyricDrop.exe --selftest (exit code 0 = pass) ----------

    public static int SelfTest()
    {
        int fails = 0;
        void Check(bool ok, string what) { if (!ok) { fails++; Log.Write("SELFTEST FAIL: " + what); } }

        var (lrc, ws) = ParseLrc("[00:01.00]alpha beta\n[00:03.50][00:10.00]gamma\n[offset:0]\n[00:05.00]<00:05.00>one <00:05.40>two", 20_000);
        Check(lrc.Length == 4, "lrc line count");
        Check(lrc[0].Start == 1000 && lrc[0].Words.Length == 2 && lrc[0].End <= 3500, "lrc first line");
        Check(lrc[3].Text == "gamma" && lrc[3].Start == 10_000, "lrc repeated tag");
        Check(ws && lrc[2].Words[1].Start == 5400 && lrc[2].Text == "one two", "lrc word tags");

        var yaml = "version: \"1.0\"\nmetadata:\n  title: x\nlines:\n- text: \"ab cd\"\n  start_ms: 100\n  end_ms: 900\n  words:\n  - text: \"a\"\n    start_ms: 100\n    end_ms: 200\n  - text: \"b \"\n    start_ms: 200\n    end_ms: 300\n  - text: cd\n    start_ms: 400\n    end_ms: 900\n";
        var lf = ParseLyricsFile(yaml);
        Check(lf.Length == 1 && lf[0].Words.Length == 2, "lyricsfile words");
        Check(lf.Length == 1 && lf[0].Words[0].Text == "ab" && lf[0].Words[0].End == 300 && lf[0].Words[1].Start == 400, "lyricsfile syllable join");
        var noEnds = ParseLyricsFile("lines:\n- text: \"ab cd\"\n  start_ms: 100\n  end_ms: 900\n  words:\n  - text: \"ab \"\n    start_ms: 100\n  - text: cd\n    start_ms: 400\n");
        Check(noEnds.Length == 1 && noEnds[0].Words[0].End == 400 && noEnds[0].Words[1].End == 900 && noEnds[0].End == 900,
              "lyricsfile words without end times last until the next word, the last one until the line ends");

        var t = new Playback("Song Name (Remastered 2011)", "Some Artist, Other", "", 200_000, true, 0, 0);
        Check(Matches(t, "Song Name", "Some Artist", 201_000), "match remaster");
        Check(!Matches(t, "Song Name", "Some Artist", 230_000), "reject duration");
        Check(!Matches(t, "Different", "Some Artist", 200_000), "reject title");

        Check(MediaReader.SameSong("Song (feat. X) - Remastered", "Main Artist, Other", "Song", "Main Artist & Friend") && !MediaReader.SameSong("Song", "A", "Other Song", "A"), "cover match");

        if (Fonts.All.Count == 0) Fonts.Load(Path.Combine(AppContext.BaseDirectory, "fonts"));
        FontRef bungee = Fonts.Get("Bungee"), mont = Fonts.Get("Montserrat");
        Check(!Fonts.HasCyrillic(bungee.Family) && Fonts.HasCyrillic(mont.Family) && Fonts.HasCyrillic(Fonts.UiBold), "knows which fonts have Cyrillic");
        Check(Fonts.For("\u0416 a", bungee.Family, bungee.Style).Family == mont.Family && Fonts.For("a", bungee.Family, bungee.Style).Family == bungee.Family,
            "Cyrillic text leaves a font without Cyrillic, other text stays");
        Check(Updates.Test(), "updates: only newer releases from our page, and only the file they list");
        Check(Spring.Test(), "spring settles, bounce overshoots a little, no bounce never overshoots");
        var fill = new IslandWindow.Run { Line = new Line("ab cd", 0, 2000, new[] { new Word("ab", 0, 1000), new Word("cd", 1000, 2000) }), X = new[] { 0f, 100 }, W = new[] { 80f, 80 } };
        Check(IslandWindow.LitX(fill, 0, false) == 0 && Math.Abs(IslandWindow.LitX(fill, 500, false) - 50) < 0.01f
              && Math.Abs(IslandWindow.LitX(fill, 999, false) - IslandWindow.LitX(fill, 1001, false)) < 1
              && IslandWindow.LitX(fill, 2000, false) == 180 && IslandWindow.LitX(fill, 500, true) > 50,
              "the fill sweeps continuously from word start to word start, a little ahead with word timing");

        Log.Write(fails == 0 ? "SELFTEST PASS" : $"SELFTEST {fails} failed");
        var yrc = NetEase.ParseYrc("{\"t\":0,\"c\":[{\"tx\":\"credit\"}]}\n[1000,2000](1000,500,0)Hello (1500,500,0)bright (2000,1000,0)morning\n[4000,1000](4000,1000,0)again"); // more sources (experimental)
        Check(yrc.Length == 2 && yrc[0].Words.Length == 3 && yrc[0].Words[1].Start == 1500 && yrc[0].Words[1].End == 2000 && yrc[0].End == 3000, "yrc word and line times"); // more sources (experimental)

        var song = new Playback("City Lights", "Nova Lane", "", 200_000, true, 0, 0);
        string[] notSung = { "Lyrics by Someone", "作词 : 某人", "Nova Lane - City Lights", "Synced by lrcfan", "Visit www.example.com for more", "Producer: A. Person", "(c) 2024 Label", "Enjoy!" };
        string[] sung = { "We ride by the river", "Written in the sky", "City lights are calling", "Made by the morning", "Music in my head" };
        foreach (var x in notSung) Check(NotSung(x, song), "credit dropped: " + x);
        foreach (var x in sung) Check(!NotSung(x, song), "sung line kept: " + x);

        return fails;
    }
}
