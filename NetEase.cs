// EXPERIMENTAL extra lyric source: NetEase Cloud Music's word-timed lyrics ("yrc"), where every line and every word
// has a start and a length. Asked only when the tray switch is on and LRCLIB has no word timing for the song.
// To remove: delete this file and the lines marked "more sources (experimental)" in Lyrics.cs, App.cs and Settings.cs.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LyricDrop;

static class NetEase
{
    public static async Task<LyricSet> FetchAsync(Playback t)
    {
        try
        {
            using var doc = JsonDocument.Parse(await Get($"https://music.163.com/api/cloudsearch/pc?s={Uri.EscapeDataString(t.Artist + " " + t.Title)}&type=1&limit=5"));
            if (!doc.RootElement.TryGetProperty("result", out var r) || r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("songs", out var songs)) return null;
            foreach (var s in songs.EnumerateArray())
            {
                string name = s.GetProperty("name").GetString();
                string artists = string.Join(" ", s.GetProperty("ar").EnumerateArray().Select(a => a.GetProperty("name").GetString()));
                long dt = s.TryGetProperty("dt", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0;
                if (!Lyrics.Matches(t, name, artists, dt)) continue;
                using var ly = JsonDocument.Parse(await Get($"https://music.163.com/api/song/lyric/v1?id={s.GetProperty("id").GetInt64()}&lv=0&yv=1&tv=0&rv=0"));
                var lines = ly.RootElement.TryGetProperty("yrc", out var y) && y.TryGetProperty("lyric", out var yl) ? ParseYrc(yl.GetString()) : Array.Empty<Line>();
                if (lines.Length > 0) return new LyricSet(lines, true, "NetEase");
                // NetEase often lists a song several times and only some copies have word timing: try the next match
            }
        }
        catch (Exception e) { Log.Write("netease: " + e.Message); }
        return null;
    }

    static async Task<string> Get(string url)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Referrer = new Uri("https://music.163.com/");
        using var r = await Lyrics.Http.SendAsync(req);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadAsStringAsync();
    }

    static readonly Regex LineRx = new(@"^\[(\d+),(\d+)\](.*)$"), WordRx = new(@"\((\d+),(\d+),\d+\)");

    /// "[lineStart,lineLength](wordStart,wordLength,0)word(wordStart,wordLength,0)word…", all in milliseconds.
    public static Line[] ParseYrc(string yrc)
    {
        var lines = new List<Line>();
        foreach (var raw in (yrc ?? "").Split('\n'))
        {
            var m = LineRx.Match(raw.TrimEnd('\r'));
            if (!m.Success) continue; // credit blocks come as JSON lines
            long start = long.Parse(m.Groups[1].Value), end = start + long.Parse(m.Groups[2].Value);
            string rest = m.Groups[3].Value;
            var tags = WordRx.Matches(rest);
            var parts = new List<(string Text, long Start, long End)>();
            for (int i = 0; i < tags.Count; i++)
            {
                int from = tags[i].Index + tags[i].Length, to = i + 1 < tags.Count ? tags[i + 1].Index : rest.Length;
                long ws = long.Parse(tags[i].Groups[1].Value);
                parts.Add((rest[from..to], ws, ws + long.Parse(tags[i].Groups[2].Value)));
            }
            if (parts.Count > 0) lines.Add(Lyrics.MakeLine(string.Concat(parts.Select(p => p.Text)), start, end, parts));
        }
        return lines.ToArray();
    }
}
