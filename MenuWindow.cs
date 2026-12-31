// The settings panel: opens out of the island, uses Apple-style controls, and hands the shape back when it closes.
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace LyricDrop;

/// Settings, the Dynamic Island way: Insert makes the island itself open up (same black shape, same spring) into a panel.
/// Built to Apple's rules: content first (what's playing and a live preview of the lyric), then a plain list with
/// Apple's own controls: a switch, a segmented control, a stepper and a pop-up menu. Hierarchy comes from type and
/// spacing, not boxes; one accent colour, taken from the artwork; controls animate their state, nothing else moves.
/// Closing hands the shape back to the island, which carries on folding it: one continuous motion.
/// Keys: ↑↓ pick a setting, ←→ change it, Space/Enter toggle or open, Esc close.
sealed class MenuWindow : LayeredForm
{
    // iPhone Settings: rows in two inset cards with hairlines inside, and Quit as a red card of its own
    const float W = 380, M = 20, R = 36, ART = 64, ROW = 44, GAP = 14, PAD = 14, ITEM = 32;
    const int N = 7, GROUP_END = 3; // a gap after row 3: the island's look, then behaviour
    const float PREVIEW_Y = M + ART + 36; // centre of the live lyric line
    static float RowTop(int i) => PREVIEW_Y + 32 + i * ROW + (i > GROUP_END ? GAP : 0);
    static float RowsEnd => RowTop(N - 1) + ROW + GAP + ROW; // the last card, then Quit's
    static float PanelH => RowsEnd + 14 + 16 + M;

    enum Kind { Switch, Segment, Stepper, Popup, Button }
    sealed record Row(string Label, Kind Kind, Func<string> Value, Action<int> Change, string[] Options = null);

    readonly App app;
    readonly IslandWindow island;
    readonly Row[] rows;
    readonly Spring sw = new(), sh = new();
    readonly Spring[] knob;               // switch knobs and the segmented control's thumb, 0..1
    readonly ImageAttributes fade = new();
    readonly List<(RectangleF Rect, int Row, int Dir)> hits = new();
    readonly List<RectangleF> items = new();
    readonly float[] wave = new float[5];
    Bitmap layer;                         // everything that only changes on input, drawn once per change
    IslandWindow.Run preview;
    string previewKey;
    RectangleF from, quit;
    float s, scroll = float.NaN;
    int selected, listPick = -1, hoverItem = -1, inset, padX;
    bool keyboard, closing, handed, dirty, quitHover, listOpen, leftAtOpen, notchAtOpen;
    int sizeAtOpen;
    float got;                            // how much of an update's ring is drawn
    float content, foldFrom; // how visible the contents are, and how visible they were when closing began
    long openedAt, morphAt;
    double lastMs;
    int ww, wh, wx, wy;

    public event Action<bool> Dismissed;  // user asked to close; true = put focus back where it was
    public event Action Folded;           // the panel has folded back into the island

    public MenuWindow(App app, IslandWindow island) : base(false)
    {
        this.app = app; this.island = island;
        KeyPreview = true;
        var S = app.S;
        rows = new Row[]
        {
            new("Show island", Kind.Switch, () => S.Island ? "on" : "off", _ => S.Island = !S.Island),
            new("Position", Kind.Segment, () => S.IslandNotch ? "Notch" : S.IslandLeft ? "Left" : "Centre", k => { S.IslandLeft = k == 1; S.IslandNotch = k == 2; }, new[] { "Centre", "Left", "Notch" }),
            new("Size", Kind.Stepper, () => $"{S.IslandSize}%", d => S.IslandSize += d * 10),
            new("Font", Kind.Popup, () => Fonts.Get(S.IslandFont).Name, d => S.IslandFont = Fonts.Next(S.IslandFont, d)),
            new("Lyrics timing", Kind.Stepper, () => (S.OffsetMs / 1000.0).ToString("+0.00;−0.00;0.00") + " s", d => S.OffsetMs += d * 50),
            new("Open at login", Kind.Switch, () => Autostart.Enabled ? "on" : "off", _ => Autostart.Enabled = !Autostart.Enabled),
            new(null, Kind.Button, () => app.Updates.Button, _ => app.Updates.Go()), // its label is the new version's name once there is one
        };
        knob = rows.Select(_ => new Spring()).ToArray();
    }

    public bool Open => Visible && !closing;

    /// Something outside changed (song, artwork, lyrics): redraw the static part on the next frame.
    public void MarkDirty() => dirty = true;

    float Target(int i) => rows[i].Kind == Kind.Switch ? (rows[i].Value() == "on" ? 1 : 0)
                         : rows[i].Kind == Kind.Segment ? Array.IndexOf(rows[i].Options, rows[i].Value()) : 0; // a segment's Change takes the option's index

    public void Show(Rectangle mon)
    {
        s = mon.Height / 1080f;
        inset = (int)(4 * s);
        from = island.Pill;
        padX = (int)(10 * s); // room for a notch's ears
        ww = (int)(W * s) + (inset + padX) * 2; wh = (int)(PanelH * s) + inset * 2;
        float cx = from.X + from.Width / 2;
        leftAtOpen = app.S.IslandLeft; notchAtOpen = app.S.IslandNotch; sizeAtOpen = app.S.IslandSize; content = 0;
        wx = leftAtOpen ? (int)from.X - inset - padX : (int)(cx - ww / 2f);
        wx = Math.Clamp(wx, mon.Left, mon.Right - ww);
        wy = (int)from.Y - inset;
        Bounds = new Rectangle(wx, wy, ww, wh);
        sw.Reset(from.Width / s); sh.Reset(from.Height / s);
        for (int i = 0; i < rows.Length; i++) knob[i].Reset(Target(i));
        closing = handed = listOpen = keyboard = quitHover = false; selected = 0; hoverItem = -1; dirty = true;
        BuildLayer(); dirty = false; // drawn now, so the first frames of the opening aren't held up by it
        openedAt = Environment.TickCount64; morphAt = Stopwatch.GetTimestamp(); lastMs = 0;
        base.Show();
        island.Suspended = true;
        Activate();
        Native.SetForegroundWindow(Handle); // so a game lets go of the mouse cursor
    }

    /// Starts folding back; the island takes the shape over once the content has faded.
    public void Fold()
    {
        if (closing) return;
        closing = true; listOpen = false; foldFrom = content; morphAt = Stopwatch.GetTimestamp();
    }

    void Finish()
    {
        Hide();
        FreeSurface();
        layer?.Dispose(); layer = null;
        preview?.Dispose(); preview = null; previewKey = null;
        closing = handed = false;
        island.Suspended = false;
        Folded?.Invoke();
    }

    void Change(int row, int d)
    {
        rows[row].Change(d);
        if (rows[row].Kind == Kind.Button) dirty = true; else Saved();
    }

    void Saved()
    {
        app.S.Changed();
        dirty = true;
        preview?.Dispose(); preview = null; previewKey = null; // font or size may have changed
    }

    void OpenList()
    {
        listOpen = true;
        listPick = Math.Max(0, Fonts.All.FindIndex(f => f.Name == Fonts.Get(app.S.IslandFont).Name));
        hoverItem = -1; dirty = true;
    }

    void Pick(int i)
    {
        listOpen = false;
        if (i >= 0 && i < Fonts.All.Count) { app.S.IslandFont = Fonts.All[i].Name; Saved(); }
        dirty = true;
    }

    // ---------------- input ----------------

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (Open && Environment.TickCount64 - openedAt > 300) Dismissed?.Invoke(false); // clicked elsewhere: leave focus there
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (closing) return true;
        keyboard = true; dirty = true;
        if (listOpen)
        {
            switch (key)
            {
                case Keys.Escape: listOpen = false; break;
                case Keys.Up or Keys.W: listPick = Math.Max(0, listPick - 1); break;
                case Keys.Down or Keys.S: listPick = Math.Min(Fonts.All.Count - 1, listPick + 1); break;
                case Keys.Enter or Keys.Space: Pick(listPick); break;
            }
            return true;
        }
        var row = rows[selected];
        int d = key switch { Keys.Left or Keys.A => -1, Keys.Right or Keys.D => 1, _ => 0 };
        switch (key)
        {
            case Keys.Escape: Dismissed?.Invoke(true); return true;
            case Keys.Up or Keys.W or (Keys.Shift | Keys.Tab): selected = Math.Max(0, selected - 1); return true;
            case Keys.Down or Keys.S or Keys.Tab: selected = Math.Min(rows.Length - 1, selected + 1); return true;
            case Keys.Space or Keys.Enter:
                if (row.Kind == Kind.Popup) OpenList();
                else if (row.Kind is Kind.Switch or Kind.Button) Change(selected, 1);
                else if (row.Kind == Kind.Segment) Change(selected, ((int)Target(selected) + 1) % row.Options.Length);
                return true;
        }
        if (d == 0) { keyboard = false; return base.ProcessCmdKey(ref msg, key); }
        // a switch or segment only changes when the arrow points the other way
        if (row.Kind == Kind.Segment) { int k = Math.Clamp((int)Target(selected) + d, 0, row.Options.Length - 1); if (k != (int)Target(selected)) Change(selected, k); }
        else if (row.Kind == Kind.Switch) { if (Target(selected) > 0.5f != d > 0) Change(selected, d); }
        else if (row.Kind != Kind.Button) Change(selected, d);
        return true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool q = !listOpen && quit.Contains(e.Location);
        int hi = listOpen ? items.FindIndex(r => r.Contains(e.Location)) : -1;
        if (q != quitHover || hi != hoverItem) { quitHover = q; hoverItem = hi; if (hi >= 0) keyboard = false; dirty = true; }
    }

    protected override void OnMouseLeave(EventArgs e) { if (quitHover || hoverItem >= 0) { quitHover = false; hoverItem = -1; dirty = true; } }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (closing) return;
        keyboard = false; dirty = true;
        if (listOpen) { Pick(items.FindIndex(r => r.Contains(e.Location))); return; } // outside the list just closes it
        if (quit.Contains(e.Location)) { app.Quit(); return; }
        foreach (var (rect, i, dir) in hits)
        {
            if (!rect.Contains(e.Location)) continue;
            selected = i;
            var row = rows[i];
            if (row.Kind == Kind.Popup) OpenList();
            else if (row.Kind == Kind.Segment) { if ((int)Target(i) != dir) Change(i, dir); }
            else Change(i, e.Button == MouseButtons.Right ? -dir : dir);
            return;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (listOpen || closing) return;
        for (int i = 0; i < rows.Length; i++)
            if (rows[i].Kind is Kind.Stepper or Kind.Popup && RowRect(i).Contains(e.Location)) { selected = i; Change(i, e.Delta > 0 ? 1 : -1); return; }
    }

    // ---------------- layout ----------------

    float PanelX => inset + padX;
    float EdgeR => PanelX + (W - M) * s;
    RectangleF RowRect(int i) => new(PanelX + (M + PAD) * s, inset + RowTop(i) * s, (W - (M + PAD) * 2) * s, ROW * s); // inset in its card
    RectangleF Card(float top, float h) => new(PanelX + M * s, inset + top * s, (W - M * 2) * s, h * s);

    /// Apple's control sizes: switch 46×28, segmented 140×28, stepper 94×30, pop-up 160×30.
    RectangleF ControlRect(int i)
    {
        float cy = RowRect(i).Y + ROW * s / 2;
        (float w, float h) = rows[i].Kind switch { Kind.Switch => (46f, 28f), Kind.Segment => (66f * rows[i].Options.Length, 28f), Kind.Stepper => (94f, 30f), Kind.Button => (76f, 28f), _ => (160f, 30f) };
        return new RectangleF(RowRect(i).Right - w * s, cy - h * s / 2, w * s, h * s);
    }

    // ---------------- frame ----------------

    /// One frame. Returns true while anything moves.
    public bool Step(Playback pb, LyricSet set)
    {
        if (!Visible) return false;
        if (handed) { Finish(); return false; } // the island drew the fold this tick: step aside
        double nowMs = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
        float dt = lastMs == 0 ? 0.016f : (float)Math.Min(0.05, (nowMs - lastMs) / 1000.0);
        lastMs = nowMs;
        float since = (float)Stopwatch.GetElapsedTime(morphAt).TotalSeconds;

        // the island's spring: open with a little bounce; on close, head back towards the island
        // opening grows a lot further than any island change, so it gets a slightly calmer spring
        float tw = closing ? from.Width / s : W, th = closing ? from.Height / s : PanelH, bounce = closing ? 0.1f : 0.15f, dur = closing ? 0.5f : 0.55f;
        sw.Step(tw, dt, dur, bounce); sh.Step(th, dt, dur, bounce);
        // contents arrive once the island's lyric has faded off the top (0.1 s), so the two never overlap
        content = closing ? foldFrom * Math.Max(0, 1 - since / 0.12f) : Ease((since - 0.12f) / 0.3f);
        // the island moved while the panel was open: there's no shape to hand back to, so fade out and let it regrow there
        bool moved = app.S.IslandLeft != leftAtOpen || app.S.IslandNotch != notchAtOpen || app.S.IslandLeft && app.S.IslandSize != sizeAtOpen;
        float fadeOut = closing && moved ? Math.Max(0, 1 - (since - 0.08f) / 0.2f) : 1;
        if (fadeOut <= 0) { island.Regrow(); Finish(); return false; }
        for (int i = 0; i < rows.Length; i++) knob[i].Step(Target(i), dt, 0.3f, 0.12f);

        if (dirty || layer == null) { BuildLayer(); dirty = false; }

        var g = BeginFrame(ww, wh);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        float w = sw.X * s, h = sh.X * s, r = Math.Min(h / 2, R * s), ear = 0;
        if (notchAtOpen) (r, ear) = Shapes.NotchCorners(h, R * s, s); // the notch's own outline, growing with it
        float x0 = leftAtOpen ? from.X - wx : (ww - w) / 2; // anchored where it opened, even if Position changes
        var shape = new RectangleF(x0, inset, w, h);
        if (ear > 0) shape = new RectangleF(shape.X, shape.Y - 3, shape.Width, shape.Height + 3); // flat top past the screen edge, as the island's
        IslandWindow.Capsule(g, shape, r, ear, island.Tint); // the island's own shape and key line
        using (var path = Shapes.Island(shape, r, ear)) g.SetClip(path);
        if (content > 0.01f)
        {
            // laid out at full size; the opening shape uncovers it
            DrawCards(g, content);
            for (int i = 0; i < rows.Length; i++)
                if (rows[i].Kind == Kind.Switch) DrawSwitch(g, ControlRect(i), knob[i].X, content);
                else if (rows[i].Kind == Kind.Segment) DrawSegment(g, ControlRect(i), knob[i].X, rows[i].Options.Length, content);
                else if (rows[i].Kind == Kind.Button && app.Updates.Busy)
                {
                    got = app.Updates.Progress < got ? 0 : got + (app.Updates.Progress - got) * (1 - (float)Math.Exp(-8 * dt));
                    var br = ControlRect(i);
                    IslandWindow.Ring(g, br.Right - br.Height / 2, br.Y + br.Height / 2, 10 * s, 2.5f * s, got, content);
                }
            Copy(g, layer, 0, 0, content);
            Preview(g, pb, set, content, dt);
            Wave(g, pb is { Playing: true }, content, dt);
        }
        EndFrame(wx, wy, (byte)(255 * Math.Min(1, fadeOut)));
        if (closing && !moved && since >= 0.12f)
        {
            // content is gone: the island takes over the shape with its size and speed, and this window steps aside
            handed = true;
            island.TakeOver(w, h, sw.V * s, sh.V * s, r);
        }
        return true; // open: the preview and waveform move with the music
    }

    static float Ease(float x) { x = Math.Clamp(x, 0, 1); return 1 - (1 - x) * (1 - x) * (1 - x); }

    /// One accent, from the artwork; Apple's green when there's no colourful artwork.
    Color Accent { get { var t = island.Tint; return t.R > 245 && t.G > 245 && t.B > 245 ? Theme.Green : t; } }

    static readonly Color CardFill = Color.FromArgb(28, 28, 30); // secondarySystemGroupedBackground on black
    static readonly Color Fill = Color.FromArgb(52, 52, 56);    // tertiarySystemFill on a card
    static readonly Color Off = Color.FromArgb(72, 72, 76);     // a switch's track when off
    static readonly Color Thumb = Color.FromArgb(118, 118, 122); // the segmented control's selection
    static readonly Color Red = Color.FromArgb(255, 69, 58);    // systemRed (dark): a destructive action
    // Small text on a see-through window can't use ClearType, so thin grey text washes out: semibold and brighter than
    // Apple's secondary/tertiary labels keeps the same hierarchy readable.
    static readonly Color Soft = Color.FromArgb(200, 235, 235, 245), Faint = Color.FromArgb(150, 235, 235, 245);

    void Copy(Graphics g, Bitmap img, float x, float y, float a, Rectangle? src = null)
    {
        var sr = src ?? new Rectangle(0, 0, img.Width, img.Height);
        var dst = new Rectangle((int)Math.Round(x), (int)Math.Round(y), sr.Width, sr.Height);
        if (a >= 0.995f) { g.DrawImage(img, dst, sr.X, sr.Y, sr.Width, sr.Height, GraphicsUnit.Pixel); return; }
        fade.SetColorMatrix(new ColorMatrix { Matrix33 = a });
        g.DrawImage(img, dst, sr.X, sr.Y, sr.Width, sr.Height, GraphicsUnit.Pixel, fade);
    }

    void DrawSwitch(Graphics g, RectangleF rc, float t, float a)
    {
        var c = Theme.Mix(Off, Accent, Math.Clamp(t, 0, 1));
        using (var tp = Shapes.Round(rc, rc.Height / 2)) using (var tb = new SolidBrush(Theme.A(c, a))) g.FillPath(tb, tp);
        float k = rc.Height - 4 * s, kx = rc.X + 2 * s + (rc.Width - k - 4 * s) * t;
        using (var sb = new SolidBrush(Color.FromArgb((int)(40 * a), 0, 0, 0))) g.FillEllipse(sb, kx, rc.Y + 2.8f * s, k, k); // a soft shadow under the knob
        using var kb = new SolidBrush(Color.FromArgb((int)(255 * a), 255, 255, 255));
        g.FillEllipse(kb, kx, rc.Y + 2 * s, k, k);
    }

    void DrawSegment(Graphics g, RectangleF rc, float t, int n, float a)
    {
        using (var tp = Shapes.Round(rc, rc.Height / 2)) using (var tb = new SolidBrush(Theme.A(Fill, a))) g.FillPath(tb, tp);
        float one = rc.Width / n;
        var th = new RectangleF(rc.X + 2 * s + one * t, rc.Y + 2 * s, one - 4 * s, rc.Height - 4 * s);
        using var p = Shapes.Round(th, th.Height / 2);
        using var b = new SolidBrush(Theme.A(Thumb, a));
        g.FillPath(b, p);
    }

    /// The line being sung, at the island's real size, in the chosen font: what you change is what you see.
    void Preview(Graphics g, Playback pb, LyricSet set, float a, float dt)
    {
        long pos = (pb?.PositionMs ?? 0) + app.S.OffsetMs;
        var line = IslandWindow.Held(set, pos);
        string key = line != null ? line.Start + line.Text : pb?.Title ?? "";
        if (key != previewKey)
        {
            preview?.Dispose();
            var f = Fonts.Get(app.S.IslandFont);
            float px = 15.5f * s * app.S.IslandSize / 100f;
            preview = line != null && line.Words.Length > 0
                ? IslandWindow.Bake(line.Text, line, f.Family, f.Style, px, Color.White, true, false)
                : IslandWindow.Bake(pb?.Title ?? "Nothing playing", null, f.Family, f.Style, px, Theme.Secondary, false, false);
            previewKey = key; scroll = float.NaN;
        }
        float x = PanelX + M * s, viewW = (W - M * 2) * s, cy = inset + PREVIEW_Y * s, y = cy - preview.CapMid;
        var clip = g.Save();
        g.IntersectClip(new RectangleF(x, cy - 22 * s, viewW, 44 * s));
        if (preview.Line == null) { Copy(g, preview.Lit, x - preview.Pad, y - preview.Pad, a); g.Restore(clip); return; }
        float lit = IslandWindow.LitX(preview, pos, set?.WordSync == true);
        float target = preview.Width <= viewW ? 0 : Math.Clamp(lit - viewW * 0.45f, 0, preview.Width - viewW);
        scroll = float.IsNaN(scroll) ? target : scroll + (target - scroll) * (1 - (float)Math.Exp(-6 * dt));
        float ox = x - (float)Math.Round(scroll) - preview.Pad, oy = y - preview.Pad;
        int split = (int)Math.Clamp(Math.Round(lit + preview.Pad), 0, preview.Lit.Width);
        if (split > 0) Copy(g, preview.Lit, ox, oy, a, new Rectangle(0, 0, split, preview.Lit.Height));
        if (split < preview.Dim.Width) Copy(g, preview.Dim, ox + split, oy, a, new Rectangle(split, 0, preview.Dim.Width - split, preview.Dim.Height));
        g.Restore(clip);
    }

    void Wave(Graphics g, bool playing, float a, float dt)
    {
        long now = Environment.TickCount64;
        float bw = 3 * s, gap = 1.5f * s, max = 16 * s, x = EdgeR - (bw * 5 + gap * 4), cy = inset + (M + 14) * s;
        using var b = new SolidBrush(Color.FromArgb((int)(255 * a), island.Tint)); // the same colour as the island's
        for (int i = 0; i < wave.Length; i++)
        {
            float level = playing ? 0.3f + 0.7f * (float)Math.Abs(Math.Sin(now / (210.0 + i * 37) + i * 1.3) * Math.Sin(now / 530.0 + i)) : 0;
            wave[i] += (level - wave[i]) * (1 - (float)Math.Exp(-14 * dt));
            float bh = Math.Max(bw, max * wave[i]);
            using var bar = Shapes.Round(new RectangleF(x + i * (bw + gap), cy - bh / 2, bw, bh), bw / 2);
            g.FillPath(b, bar);
        }
    }

    // ---------------- the static layer ----------------

    void BuildLayer()
    {
        layer ??= new Bitmap(ww, wh, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(layer);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // smooth outlines, not snapped to the pixel grid: a see-through window can't have ClearType, and grid-fitted
        // greyscale text looks jagged at these sizes. Closer to how Apple draws text, too.
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        hits.Clear();
        float x = PanelX + M * s, top = inset, right = EdgeR;

        // what's playing: artwork, title, artist, where the lyrics come from
        var pb = app.Media.Current;
        var art = new RectangleF(x, top + M * s, ART * s, ART * s);
        using (var ap = Shapes.Round(art, (R - M) * s)) // concentric with the panel's corner
        {
            var cover = app.Media.Cover;
            if (pb != null && cover != null)
            {
                using var tb = new TextureBrush(cover, WrapMode.Clamp);
                tb.TranslateTransform(art.X, art.Y);
                tb.ScaleTransform(art.Width / cover.Width, art.Height / cover.Height);
                g.FillPath(tb, ap);
            }
            else using (var b = new SolidBrush(Fill)) g.FillPath(b, ap);
        }
        float tx = art.Right + 14 * s, tw = right - 40 * s - tx;
        var clip = g.Save();
        g.IntersectClip(new RectangleF(tx, top, tw, 110 * s));
        // three lines centred on the artwork: title, artist, where the lyrics come from
        float ty = art.Y + (art.Height - (17 + 15 + 12.5f) * 1.3f * s) / 2;
        Say(g, pb?.Title ?? "Nothing playing", Fonts.UiBold, 17, tx, ty, Color.White);
        ty += 17 * 1.3f * s;
        string artist = pb == null ? "Play a song in Spotify" : string.IsNullOrWhiteSpace(pb.Artist) ? "Unknown artist" : pb.Artist;
        Say(g, artist, Fonts.UiRegular, 15, tx, ty, Soft);
        ty += 15 * 1.3f * s;
        if (pb != null) Say(g, app.LyricStatus, Fonts.UiRegular, 12.5f, tx, ty, Faint);
        g.Restore(clip);

        // the list: label left, control right, in cards (drawn each frame, under the controls)
        using var sep = new Pen(Theme.Separator, 1f);
        for (int i = 0; i < rows.Length; i++)
        {
            var r = RowRect(i);
            float cy = r.Y + r.Height / 2;
            Say(g, rows[i].Label ?? app.Updates.Label, Fonts.UiRegular, 15, r.X, cy - 10.5f * s, Color.White);
            DrawControl(g, i, cy);
            // hairlines inside a group start at the label and run to the card's edge, as iOS draws them
            if (i != GROUP_END && i != rows.Length - 1) g.DrawLine(sep, r.X, (int)r.Bottom + 0.5f, Card(0, 0).Right, (int)r.Bottom + 0.5f);
        }

        // keyboard focus: Apple's focus ring, in the accent colour, around the control
        if (keyboard && !listOpen)
        {
            var fr = RectangleF.Inflate(ControlRect(selected), 3 * s, 3 * s);
            using var ring = Shapes.Round(fr, fr.Height / 2);
            using var rp = new Pen(Color.FromArgb(150, Accent), 2.5f * s);
            g.DrawPath(rp, ring);
        }

        const string q = "Quit LyricDrop";
        // a red row of its own, as iOS sets a destructive action apart
        quit = QuitCard;
        Say(g, q, Fonts.UiRegular, 15, quit.X + PAD * s, quit.Y + quit.Height / 2 - 10.5f * s, Red);
        Say(g, "Insert or Esc to close", Fonts.UiRegular, 12.5f, x, inset + (RowsEnd + 14) * s, Faint);

        if (listOpen) DrawList(g);
    }

    RectangleF QuitCard => Card(RowTop(N - 1) + ROW + GAP, ROW);

    /// The cards sit under the switches and sliding selections, which are drawn every frame, so they're drawn every frame too.
    void DrawCards(Graphics g, float a)
    {
        float r = 16 * s; // concentric with the panel: its corner minus the margin
        void One(RectangleF rc, Color c) { using var p = Shapes.Round(rc, r); using var b = new SolidBrush(Theme.A(c, a)); g.FillPath(b, p); }
        One(Card(RowTop(0), RowTop(GROUP_END) + ROW - RowTop(0)), CardFill);
        One(Card(RowTop(GROUP_END + 1), RowTop(N - 1) + ROW - RowTop(GROUP_END + 1)), CardFill);
        One(QuitCard, quitHover ? Color.FromArgb(40, 40, 43) : CardFill);
    }

    void DrawControl(Graphics g, int i, float cy)
    {
        var row = rows[i];
        var rc = ControlRect(i);
        switch (row.Kind)
        {
            case Kind.Switch: // drawn every frame so the knob can slide; the whole row toggles it
                hits.Add((RowRect(i), i, 1));
                return;
            case Kind.Segment: // the track and sliding selection are drawn every frame, the words here on top
                for (int k = 0; k < row.Options.Length; k++)
                {
                    var seg = new RectangleF(rc.X + k * rc.Width / row.Options.Length, rc.Y, rc.Width / row.Options.Length, rc.Height);
                    bool sel = row.Value() == row.Options[k];
                    var fam = sel ? Fonts.UiBold : Fonts.UiRegular;
                    float w = g.MeasureString(row.Options[k], F(fam, 13), PointF.Empty, StringFormat.GenericTypographic).Width;
                    Say(g, row.Options[k], fam, 13, seg.X + (seg.Width - w) / 2, cy - 9 * s, Color.White);
                    hits.Add((seg, i, k));
                }
                return;
            case Kind.Stepper: // one capsule, − and + halves split by a hairline; the value sits to its left
            {
                using (var p = Shapes.Round(rc, rc.Height / 2)) using (var b = new SolidBrush(Fill)) g.FillPath(b, p);
                using (var dp = new Pen(Color.FromArgb(60, 255, 255, 255), 1f)) g.DrawLine(dp, rc.X + rc.Width / 2, cy - 9 * s, rc.X + rc.Width / 2, cy + 9 * s);
                Glyph(g, rc.X + rc.Width / 4, cy, false);
                Glyph(g, rc.X + rc.Width * 3 / 4, cy, true);
                string v = row.Value();
                float vw = g.MeasureString(v, F(Fonts.UiRegular, 15), PointF.Empty, StringFormat.GenericTypographic).Width;
                Say(g, v, Fonts.UiRegular, 15, rc.X - 12 * s - vw, cy - 10.5f * s, Soft);
                hits.Add((new RectangleF(rc.X, rc.Y, rc.Width / 2, rc.Height), i, -1));
                hits.Add((new RectangleF(rc.X + rc.Width / 2, rc.Y, rc.Width / 2, rc.Height), i, 1));
                return;
            }
            case Kind.Button: // the App Store's button; while it downloads, a ring takes its place (drawn every frame)
            {
                if (app.Updates.Busy) return;
                string v = row.Value();
                bool text = v == null; // nothing to update: plain text, and a click looks again
                var fam = text ? Fonts.UiRegular : Fonts.UiBold;
                v ??= app.Updates.Status;
                float vw = g.MeasureString(v, F(fam, text ? 15 : 14), PointF.Empty, StringFormat.GenericTypographic).Width;
                if (!text) using (var p = Shapes.Round(rc, rc.Height / 2)) using (var b = new SolidBrush(Fill)) g.FillPath(b, p);
                Say(g, v, fam, text ? 15 : 14, text ? rc.Right - vw : rc.X + (rc.Width - vw) / 2, cy - (text ? 10.5f : 9.8f) * s, text ? Soft : Theme.Blue);
                hits.Add((text ? RowRect(i) : rc, i, 1));
                return;
            }
            default: // pop-up button: the font's name in that font, and Apple's up-down chevron
            {
                using (var p = Shapes.Round(rc, rc.Height / 2)) using (var b = new SolidBrush(Fill)) g.FillPath(b, p);
                var fr = Fonts.Get(app.S.IslandFont);
                var vf = F(fr.Family, 15, fr.Style);
                var clip = g.Save();
                g.IntersectClip(new RectangleF(rc.X + 12 * s, rc.Y, rc.Width - 36 * s, rc.Height));
                using (var vb = new SolidBrush(Color.White)) g.DrawString(row.Value(), vf, vb, rc.X + 14 * s, cy - vf.GetHeight() / 2, StringFormat.GenericTypographic);
                g.Restore(clip);
                Chevrons(g, rc.Right - 16 * s, cy, Soft);
                hits.Add((RowRect(i), i, 1));
                return;
            }
        }
    }

    /// The font menu, as Apple's pop-up menus open: over the button, the current choice lined up with it, a check mark
    /// beside it, each name in its own font.
    void DrawList(Graphics g)
    {
        items.Clear();
        var anchor = ControlRect(Array.FindIndex(rows, r => r.Kind == Kind.Popup));
        int n = Fonts.All.Count, cur = Math.Max(0, Fonts.All.FindIndex(f => f.Name == Fonts.Get(app.S.IslandFont).Name));
        float pad = 6 * s, lh = n * ITEM * s + pad * 2, lw = 210 * s;
        float ly = anchor.Y + anchor.Height / 2 - pad - (cur + 0.5f) * ITEM * s;
        ly = Math.Clamp(ly, inset + M * s, inset + (PanelH - M) * s - lh);
        var box = new RectangleF(anchor.Right - lw, ly, lw, lh);
        for (int k = 3; k >= 1; k--) // a soft shadow lifts the menu off the panel
            using (var sp = Shapes.Round(RectangleF.Inflate(box, k * 2 * s, k * 2 * s), 14 * s + k * 2 * s))
            using (var sb = new SolidBrush(Color.FromArgb(40, 0, 0, 0))) g.FillPath(sb, sp);
        using (var bp = Shapes.Round(box, 14 * s))
        {
            using (var bb = new SolidBrush(Theme.Group)) g.FillPath(bb, bp);
            using var bpen = new Pen(Color.FromArgb(30, 255, 255, 255), 1f);
            g.DrawPath(bpen, bp);
        }
        int hot = keyboard ? listPick : hoverItem;
        for (int k = 0; k < n; k++)
        {
            var it = new RectangleF(box.X + pad, box.Y + pad + k * ITEM * s, box.Width - pad * 2, ITEM * s);
            items.Add(it);
            if (k == hot) using (var hp = Shapes.Round(it, 8 * s)) using (var hb = new SolidBrush(Accent)) g.FillPath(hb, hp);
            float cy = it.Y + it.Height / 2;
            if (k == cur) Check(g, it.X + 14 * s, cy);
            var f = Fonts.All[k];
            var vf = F(f.Family, 15, f.Style);
            using var vb = new SolidBrush(Color.White);
            g.DrawString(f.Name, vf, vb, it.X + 30 * s, cy - vf.GetHeight() / 2, StringFormat.GenericTypographic);
        }
    }

    // drawn glyphs, no icon font or emoji
    Pen GlyphPen(Color c) => new(c, 1.8f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

    void Glyph(Graphics g, float cx, float cy, bool plus)
    {
        using var pen = GlyphPen(Color.White);
        float a = 5.5f * s;
        g.DrawLine(pen, cx - a, cy, cx + a, cy);
        if (plus) g.DrawLine(pen, cx, cy - a, cx, cy + a);
    }

    void Chevrons(Graphics g, float cx, float cy, Color c)
    {
        using var pen = GlyphPen(c);
        float a = 3.5f * s;
        g.DrawLines(pen, new[] { new PointF(cx - a, cy - 2 * s), new PointF(cx, cy - 2 * s - a), new PointF(cx + a, cy - 2 * s) });
        g.DrawLines(pen, new[] { new PointF(cx - a, cy + 2 * s), new PointF(cx, cy + 2 * s + a), new PointF(cx + a, cy + 2 * s) });
    }

    void Check(Graphics g, float cx, float cy)
    {
        using var pen = GlyphPen(Color.White);
        g.DrawLines(pen, new[] { new PointF(cx - 5 * s, cy), new PointF(cx - 1.5f * s, cy + 3.5f * s), new PointF(cx + 5 * s, cy - 4 * s) });
    }

    readonly Dictionary<(FontFamily, float, FontStyle), Font> fonts = new();

    Font F(FontFamily fam, float pt, FontStyle style = FontStyle.Regular)
    {
        var key = (fam, pt * s, style);
        if (!fonts.TryGetValue(key, out var f)) fonts[key] = f = new Font(fam, pt * s, style, GraphicsUnit.Pixel);
        return f;
    }

    void Say(Graphics g, string t, FontFamily fam, float pt, float x, float y, Color c, FontStyle style = FontStyle.Regular)
    {
        using var b = new SolidBrush(c);
        g.DrawString(t, F(fam, pt, style), b, x, y, StringFormat.GenericTypographic);
    }

    protected override void Dispose(bool disposing)
    {
        foreach (var f in fonts.Values) f.Dispose();
        layer?.Dispose(); preview?.Dispose(); fade.Dispose();
        base.Dispose(disposing);
    }
}
