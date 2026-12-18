// The Dynamic Island: draws the capsule, the artwork and the sung line, and animates every change with springs.
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace LyricDrop;

/// A Dynamic Island for lyrics, built to Apple's Live Activity rules (HIG "Live Activities", WWDC23 "Design dynamic Live Activities"):
/// - an opaque black capsule; content snug inside it with even, concentric margins; nothing drawn to its edge;
/// - compact: artwork leading, the sung line in the middle, a waveform in the artwork's colour trailing; only as wide as it needs;
/// - expanded: shown like an alert when a song starts, an enlarged version of compact (same relative placement) plus progress;
/// - every size change is one spring (Apple's duration/bounce model); content fades/scales in after the shape moves, never jumps;
/// - motion only while something changes: a paused song stops the waveform, and the island ends after a minute paused.
/// Click-through, never takes focus. Text is drawn once per line into images; frames only copy them.
sealed class IslandWindow : LayeredForm
{
    // Sizes in points at 1080p; P converts to pixels. Compact height is Apple's 36.67 pt rounded up for desktop distance.
    const float H = 38, M = 7, ART = 24, ART_R = 7, WAVE_W = 21, MIN_W = 170, MAX_W = 460, SEED_W = 70;
    const float XW = 372, XH = 84, XR = 30, XM = 14, XART = 56;
    const float LINE_PX = 15.5f, TITLE_PX = 15, SUB_PX = 13, TIME_PX = 11;
    const int BANNER_MS = 3500, HOLD_MS = 4000, PAUSE_END_MS = 60000, SWAP_MS = 380;
    const float CTRL_H = 46;                          // the playback controls row the island grows down into on hover
    const int HOVER_MS = 250, LEAVE_MS = 350;         // rest on it this long to open; away this long to close

    readonly Action onHotkey, onFrame;
    readonly Spring sw = new(), sh = new();
    float alpha, P = float.NaN, scroll, prevFrom = 1, prevOff;
    bool wordSync;
    bool shown, expanded, wasExpanded, leaving;
    long morphAt, swapAt, trackAt, playingAt, lineKey = long.MinValue, seenMorphAt = -1;
    float lastInA, morphFromA; // content fades start from wherever the content is now, so quick changes never pop
    double lastMs;
    string trackKey = "", fontName;
    int builtVersion = -1;
    Run cur, prev, title, artist, prevTitle, prevArtist;
    readonly Dictionary<string, Run> times = new();
    readonly float[] wave = new float[5];
    Bitmap coverSrc, artSmall, artBig, oldSmall, oldBig, capsule;
    Color tint = Color.White, tintFrom = Color.White;
    long artAt;                            // when the artwork last changed: old and new cross-fade
    const int ART_FADE_MS = 450;
    bool smooth;                           // something is moving this frame: place images at sub-pixel positions
    bool geoMoving;                        // the island's shape itself is moving (the artwork only moves then)
    bool hMoving;                          // only its height is moving (text rows move then)
    float restDW;                          // how much wider the island will be once it stops (negative: narrower)
    float suspendFade = 1;
    (float W, float H, float VW, float VH, float R)? handBack;
    float foldW, foldH, foldR;             // the panel's size and corner while it folds back into the island
    readonly PointF[] pts = new PointF[3];
    readonly ImageAttributes fade = new();

    public IslandWindow(Action onHotkey, Action onFrame) : base(true) { this.onHotkey = onHotkey; this.onFrame = onFrame; }

    /// While the settings panel is open the panel *is* the island: this one steps aside and keeps its state.
    public bool Suspended;
    /// Where the capsule is on screen right now (or where it would grow from), so the panel can open out of it.
    public RectangleF Pill { get; private set; }
    /// The playback buttons were clicked: 0 previous, 1 play/pause, 2 next.
    public Action<int> Control;
    bool hovering, clickable;
    long overSince = -1, awaySince = -1;
    Point mouse;                                       // the cursor, in this window's own coordinates
    readonly RectangleF[] ctrl = new RectangleF[3];   // where the buttons were last drawn
    readonly float[] press = { 1, 1, 1 };             // each button's scale: shrinks a little while held
    int pressed = -1;
    float playMorph = -1;                             // 0 shows play, 1 shows pause; in between while one replaces the other
    bool shownPaused, optimisticPaused;
    long optimisticAt = long.MinValue / 2, clock;     // a click on play/pause shows its result before Spotify confirms it
    static readonly bool holdOpen = Environment.GetCommandLineArgs().Contains("--hover"); // --demo --hover: held open, for screenshots
    /// The artwork's colour, used as the panel's accent.
    public Color Tint => Mix(tintFrom, tint, ArtT);

    float ArtT => Math.Clamp((Environment.TickCount64 - artAt) / (float)ART_FADE_MS, 0, 1);

    /// The settings panel folds back: the island carries on from the panel's size and speed, so it's one motion.
    public void TakeOver(float w, float h, float vw, float vh, float radius)
    {
        lastInA = 0;
        handBack = (w, h, vw, vh, radius);
        Suspended = false;
        RaiseTopmost();
    }

    /// The panel closed after the island moved (position or size changed): grow afresh at the new spot.
    public void Regrow()
    {
        if (Visible) Hide();
        shown = false; lastInA = 0; Suspended = false;
    }

    static Color Mix(Color a, Color b, float t) => Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // WM_MOUSEACTIVATE: a click never takes focus from what's in front
        if (m.Msg == Native.WM_HOTKEY) onHotkey();
        else if (m.Msg == Native.WM_FRAME) onFrame();
        base.WndProc(ref m);
    }

    /// Something besides the lyric fill is moving (shape, fades, line swap, artwork), which deserves the full frame rate.
    public bool Busy { get; private set; }

    /// Where the island's top edge sits and how tall the compact island is.
    public static Rectangle Slot(Rectangle mon, Settings s)
    {
        float p = mon.Height / 1080f * s.IslandSize / 100f;
        int top = s.IslandNotch ? mon.Top : mon.Top + (int)(10 * mon.Height / 1080f);
        return new Rectangle(mon.Left, top, mon.Width, (int)(H * p));
    }

    // ---------------- text, drawn once ----------------

    /// One run of text baked into images: Lit (full colour), Dim (unsung words) and Blur (for content-replace transitions).
    /// X/W are each word's place from the text origin; the image has Pad pixels around the text.
    internal sealed class Run : IDisposable
    {
        public string Value; public Line Line; public float[] X, W; public float Width, CapMid; public Bitmap Lit, Dim, Blur; public int Pad;
        public void Dispose() { Lit?.Dispose(); Dim?.Dispose(); Blur?.Dispose(); }
    }

    /// Where each word starts and how wide it is, words separated by one space.
    static (float[] X, float[] W, float Width) WordLayout(string[] words, Font font, Graphics mg)
    {
        mg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var fmt = StringFormat.GenericTypographic;
        float space = mg.MeasureString("a a", font, PointF.Empty, fmt).Width - mg.MeasureString("aa", font, PointF.Empty, fmt).Width, x = 0;
        var xs = new float[words.Length]; var ws = new float[words.Length];
        for (int i = 0; i < words.Length; i++) { xs[i] = x; ws[i] = mg.MeasureString(words[i], font, PointF.Empty, fmt).Width; x += ws[i] + space; }
        return (xs, ws, x - space);
    }

    internal static Run Bake(string value, Line line, FontFamily fam, FontStyle style, float px, Color color, bool karaoke, bool blur)
    {
        var words = line != null ? line.Words.Select(w => w.Text).ToArray() : new[] { value };
        using var font = new Font(fam, px, style, GraphicsUnit.Pixel);
        var t = new Run { Value = value, Line = line, X = new float[words.Length], W = new float[words.Length], Pad = (int)Math.Ceiling(px * 0.5f) };
        var fmt = StringFormat.GenericTypographic;
        using (var mb = new Bitmap(1, 1)) using (var mg = Graphics.FromImage(mb)) (t.X, t.W, t.Width) = WordLayout(words, font, mg);
        // middle of the capitals, measured from the top of the line box, so text centres optically, not by its box
        using (var path = new GraphicsPath())
        {
            path.AddString("H", fam, (int)style, px, PointF.Empty, fmt);
            var b = path.GetBounds();
            t.CapMid = b.Top + b.Height / 2;
        }
        int w = (int)Math.Ceiling(t.Width) + t.Pad * 2, h = (int)Math.Ceiling(font.GetHeight()) + t.Pad * 2;
        Bitmap Draw(Color c)
        {
            var bmp = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bmp);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var br = new SolidBrush(c);
            for (int i = 0; i < words.Length; i++) g.DrawString(words[i], font, br, t.Pad + t.X[i], t.Pad, fmt);
            return bmp;
        }
        t.Lit = Draw(color);
        if (karaoke) t.Dim = Draw(Color.FromArgb(97, color)); // unsung words at 38 %, like Apple Music's sing-along lyrics
        if (blur) t.Blur = Blurred(t.Lit);
        return t;
    }

    /// A soft copy: shrink to a quarter and back up with smooth filtering. Drawn once per line.
    static Bitmap Blurred(Bitmap src)
    {
        int w = Math.Max(1, src.Width / 4), h = Math.Max(1, src.Height / 4);
        using var small = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(src, 0, 0, w, h); }
        var big = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(big)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.Half; g.DrawImage(small, 0, 0, src.Width, src.Height); }
        return big;
    }

    /// Copies part of a text image with its text origin at (x, y): fast 1:1 copy when opaque, faded otherwise.
    void Blit(Graphics g, Run t, Bitmap img, float x, float y, float a, float fromX = float.MinValue, float toX = float.MaxValue)
    {
        if (img == null || a <= 0.01f) return;
        int sx = (int)Math.Max(0, Math.Floor(fromX + t.Pad)), ex = (int)Math.Min(img.Width, Math.Ceiling(toX + t.Pad));
        if (ex <= sx) return;
        Place(g, img, new RectangleF(sx, 0, ex - sx, img.Height), x - t.Pad + sx, y - t.Pad, a);
    }

    /// Copies part of an image 1:1. Settled: snapped to whole pixels, crisp and fast. Moving: at its exact sub-pixel spot
    /// with smooth filtering, so slow motion glides instead of stepping a pixel at a time.
    void Place(Graphics g, Bitmap img, RectangleF src, float x, float y, float a)
    {
        if (!smooth) { x = MathF.Round(x); y = MathF.Round(y); }
        bool whole = x == MathF.Floor(x) && y == MathF.Floor(y) && g.Transform.IsIdentity;
        if (whole && a >= 0.995f) { g.DrawImage(img, new Rectangle((int)x, (int)y, (int)src.Width, (int)src.Height), src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel); return; }
        var im = g.InterpolationMode; var po = g.PixelOffsetMode;
        if (!whole) { g.InterpolationMode = InterpolationMode.Bilinear; g.PixelOffsetMode = PixelOffsetMode.Half; }
        pts[0] = new PointF(x, y); pts[1] = new PointF(x + src.Width, y); pts[2] = new PointF(x, y + src.Height);
        fade.SetColorMatrix(new ColorMatrix { Matrix33 = Math.Min(1, a) });
        g.DrawImage(img, pts, src, GraphicsUnit.Pixel, fade);
        g.InterpolationMode = im; g.PixelOffsetMode = po;
    }

    // ---------------- frame ----------------

    public bool Step(bool want, Playback pb, LyricSet set, Settings s, Rectangle mon, Bitmap cover, bool compactOnly)
    {
        double nowMs = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
        long now = (long)nowMs;
        clock = now;
        float dt = lastMs == 0 ? 0.016f : (float)Math.Min(0.05, (nowMs - lastMs) / 1000.0);
        lastMs = nowMs;

        if (pb is { Playing: true }) playingAt = now;
        if (Suspended)
        {
            Hover(false, now); // the panel is the island now: close the controls, clicks go through again
            // the panel opens out of the island underneath: fade this last picture away on top of it (no redraw)
            if (!shown) Pill = SeedPill(mon, s);
            if (!Visible) return false;
            RaiseTopmost(); // stay above the panel while it takes focus
            suspendFade = Math.Max(0, suspendFade - dt / 0.1f); // gone before the panel's contents arrive
            if (suspendFade <= 0) { Hide(); suspendFade = 1; return false; }
            MoveAlpha(ScreenPos.X, ScreenPos.Y, (byte)(255 * alpha * suspendFade));
            return true;
        }
        suspendFade = 1;

        float p = mon.Height / 1080f * s.IslandSize / 100f;
        var f = Fonts.Get(s.IslandFont);
        if (p != P || s.Version != builtVersion || f.Name != fontName)
        {
            P = p; builtVersion = s.Version; fontName = f.Name;
            Free(ref cur); Free(ref prev); Free(ref title); Free(ref artist); Free(ref prevTitle); Free(ref prevArtist);
            foreach (var t in times.Values) t.Dispose();
            times.Clear();
            capsule?.Dispose(); capsule = null;
            MakeArt(cover, false); lineKey = long.MinValue; // same artwork at the new size: no fade
        }
        if (handBack is { } hb)
        {
            handBack = null;
            sw.X = hb.W / p; sw.V = hb.VW / p; sh.X = hb.H / p; sh.V = hb.VH / p;
            foldW = hb.W; foldH = hb.H; foldR = hb.R;
            if (!shown) { shown = true; alpha = 1; }
            // back from settings: fold into the compact island, not a song banner that ran out while the panel was open
            expanded = wasExpanded = false; trackAt = Math.Min(trackAt, now - BANNER_MS);
            leaving = false; morphAt = now;
        }
        if (shown && !Visible) { Show(); RaiseTopmost(); }
        bool has = want && pb != null && !string.IsNullOrWhiteSpace(pb.Title) && now - playingAt < PAUSE_END_MS;
        if (!has && !shown) { Pill = SeedPill(mon, s); return false; }

        if (has && !shown)
        {
            // grows out of a small pill, like the island waking up
            Show(); RaiseTopmost(); shown = true; leaving = false;
            sw.Reset(SEED_W); sh.Reset(H); alpha = 0; morphAt = now; expanded = wasExpanded = false;
        }
        if (!has && !leaving) { leaving = true; morphAt = now; wasExpanded = expanded; }
        else if (has && leaving) { leaving = false; morphAt = now; wasExpanded = expanded; }

        var fam = f.Family; var style = f.Style;
        var subFam = f.Name == "System" ? Fonts.UiRegular : fam;
        if (pb != null)
        {
            if (!ReferenceEquals(cover, coverSrc)) MakeArt(cover, true);
            string song = pb.Title + "\n" + pb.Artist;
            if (song != trackKey)
            {
                trackKey = song; trackAt = now;
                Free(ref prevTitle); Free(ref prevArtist); prevTitle = title; prevArtist = artist; title = artist = null;
            }
        }
        bool paused = pb == null || now - playingAt > 400;
        long pos = (pb?.PositionMs ?? 0) + s.OffsetMs;
        wordSync = set?.WordSync == true;
        bool banner = !compactOnly && now - trackAt < BANNER_MS && !leaving;
        Hover(!compactOnly && shown && !leaving, now);
        var line = Held(set, pos);
        bool karaoke = !paused && line != null && line.Words.Length > 0;
        string text = karaoke ? line.Text : pb?.Title ?? "";
        long key = karaoke ? line.Start : paused ? -3 : -1;
        if (pb != null && (key != lineKey || cur == null || cur.Value != text))
        {
            if (cur != null && lineKey != long.MinValue)
            {
                // lines faster than the transition: the outgoing line leaves from wherever it was, never jumping back to full
                float was = Ease((now - swapAt) / (float)SWAP_MS);
                prevFrom = was; prevOff = 1 - was;
                Free(ref prev); prev = cur; swapAt = now;
            }
            else Free(ref cur);
            cur = Bake(text, karaoke ? line : null, fam, style, LINE_PX * P, karaoke ? Color.White : Theme.Secondary, karaoke, true);
            lineKey = key; scroll = float.NaN;
        }
        if (pb != null)
        {
            title ??= Bake(pb.Title, null, fam, style, TITLE_PX * P, Color.White, false, false);
            artist ??= Bake(string.IsNullOrWhiteSpace(pb.Artist) ? "Unknown artist" : pb.Artist, null, subFam, FontStyle.Regular, SUB_PX * P, Theme.Secondary, false, false);
        }

        bool open = banner || hovering;
        if (open != expanded) { wasExpanded = expanded; expanded = open; morphAt = now; }

        // ---- shape: one spring for width and height (Apple: duration 0.5 s, bounce 0.2 to expand; calmer for line widths) ----
        float textRoom = MAX_W - (M + ART + 10 + 12 + WAVE_W + M + 2);
        float compactW = Math.Clamp(M + ART + 10 + Math.Min(cur?.Width / P ?? 0, textRoom) + 12 + WAVE_W + M + 2, MIN_W, MAX_W);
        float tw = leaving ? SEED_W : expanded ? XW : compactW, th = leaving ? H : expanded ? (hovering ? XH + CTRL_H : XH) : H;
        // every width the island comes to rest at is a whole number of pixels, odd or even like the screen's width, so a
        // centred island's edge (and the artwork on it) rests exactly on a pixel: nothing has to snap once it stops
        float twPx = MathF.Round(tw * P);
        if ((((int)twPx - mon.Width) & 1) != 0) twPx += 1;
        tw = twPx / P;
        bool morphing = now - morphAt < 700;
        float dur = morphing ? 0.5f : 0.42f, bounce = morphing ? 0.2f : 0.1f;
        bool wMove = sw.Step(tw, dt, dur, bounce), hMove = sh.Step(th, dt, dur, bounce), moving = wMove || hMove;
        geoMoving = moving; hMoving = hMove;

        alpha = leaving ? (sw.X < SEED_W + 30 ? Math.Max(0, alpha - dt / 0.15f) : alpha) : Math.Min(1, alpha + dt / 0.12f);
        if (leaving && alpha <= 0)
        {
            Hide(); FreeSurface(); shown = false; leaving = false; lastInA = 0;
            Free(ref cur); Free(ref prev); lineKey = long.MinValue;
            return false;
        }

        // ---- draw ----
        if (!moving && foldH > 0) foldW = foldH = 0; // fold finished: back to the island's own window size
        int ww = (int)((Math.Max(Math.Max(XW, MAX_W), foldW / P) + 28) * P), wh = (int)((Math.Max(XH + CTRL_H, foldH / P) + 8) * P); // room for a notch's ears
        if (((mon.Width - ww) & 1) != 0) ww++; // centred exactly, so the window's own width never shifts the island by half a pixel
        var slot = Slot(mon, s);
        int left = s.IslandLeft ? mon.Left + (int)(16 * P) : mon.Left + (mon.Width - ww) / 2;
        var g = BeginFrame(ww, wh);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.NearestNeighbor; // text/art copies are 1:1 at whole pixels
        float w = sw.X * P, h = sh.X * P;
        restDW = tw * P - w;
        float since = (now - morphAt) / 1000f;
        float swapping = now - swapAt < SWAP_MS || now - trackAt < SWAP_MS ? 1 : 0;
        smooth = moving || swapping > 0 || since < 0.45f;
        float x0 = s.IslandLeft ? MathF.Round(3 * P) : (ww - w) / 2, y0 = s.IslandNotch ? 0 : 2;
        var pill = new RectangleF(x0, y0, w, h);
        float r = XR * P, ear = 0;
        if (s.IslandNotch) (r, ear) = Shapes.NotchCorners(h, foldH > 0 ? foldR : XR * P, P); // same rule as the panel's, so folds match
        else
        {
            if (foldH > XH * P && h > XH * P) r += (h - XH * P) / (foldH - XH * P) * (foldR - XR * P); // corner eases from the panel's
            r = Math.Min(h / 2, r);
        }
        // a notch's flat top starts above the window, so its edge row is solid black with no smoothed, see-through line
        DrawCapsule(g, ear > 0 ? new RectangleF(pill.X, pill.Y - 3, pill.Width, pill.Height + 3) : pill, r, ear, moving || ArtT < 1);

        // content: the outgoing layout fades out fast, the incoming one fades and scales in once the shape is under way
        // fades start from the content's current strength: a change that interrupts another one never flashes or dips
        if (morphAt != seenMorphAt) { seenMorphAt = morphAt; morphFromA = lastInA; }
        bool sameLayout = wasExpanded == expanded;
        float inA = leaving ? morphFromA * Math.Max(0, 1 - since / 0.12f)
                  : sameLayout ? morphFromA + (1 - morphFromA) * Ease(since / 0.28f)
                  : Ease((since - 0.12f) / 0.28f);
        float outA = !sameLayout && !leaving ? morphFromA * Math.Max(0, 1 - since / 0.12f) : 0;
        lastInA = inA;
        var clip = g.Save();
        g.SetClip(pill);
        Busy = moving || alpha < 1 || inA < 1 || outA > 0 || swapping > 0 || ArtT < 1 || hovering; // hovered: buttons follow the cursor
        bool animating = Busy || !paused;
        for (int i = 0; i < 3; i++) ctrl[i] = RectangleF.Empty;
        if (pb != null)
        {
            if (expanded) { DrawExpanded(g, pill, pb, inA, paused, now, dt); if (outA > 0) DrawCompact(g, pill, pos, karaoke, outA, paused, now, dt, ref animating); }
            else { DrawCompact(g, pill, pos, karaoke, inA, paused, now, dt, ref animating); if (outA > 0) DrawExpanded(g, pill, pb, outA, paused, now, dt); }
        }
        g.Restore(clip);
        EndFrame(left, slot.Top - (int)y0, (byte)(255 * alpha));
        Pill = new RectangleF(left + pill.X, slot.Top - (int)y0 + pill.Y, pill.Width, pill.Height);
        return animating;
    }

    /// The small pill the island grows from, for when nothing is showing.
    static RectangleF SeedPill(Rectangle mon, Settings s)
    {
        float p = mon.Height / 1080f * s.IslandSize / 100f, w = SEED_W * p, h = H * p;
        var slot = Slot(mon, s);
        float x = s.IslandLeft ? mon.Left + 16 * p + 3 * p : mon.Left + (mon.Width - w) / 2;
        return new RectangleF(x, slot.Top, w, h);
    }

    static float Ease(float x) { x = Math.Clamp(x, 0, 1); return 1 - (1 - x) * (1 - x) * (1 - x); } // ease-out cubic

    void DrawCapsule(Graphics g, RectangleF pill, float r, float ear, bool moving)
    {
        // settled: the capsule is identical every frame, so draw it once and copy it
        if (!moving)
        {
            int m = (int)Math.Ceiling(ear) + 1, cw = (int)Math.Ceiling(pill.Width) + 2 * m, ch = (int)Math.Ceiling(pill.Height) + 2;
            if (capsule == null || capsule.Width != cw || capsule.Height != ch)
            {
                capsule?.Dispose();
                capsule = new Bitmap(cw, ch, PixelFormat.Format32bppPArgb);
                using var cg = Graphics.FromImage(capsule);
                cg.SmoothingMode = SmoothingMode.AntiAlias;
                Capsule(cg, new RectangleF(m, 1, pill.Width, pill.Height), r, ear, Tint);
            }
            g.DrawImage(capsule, new Rectangle((int)pill.X - m, (int)pill.Y - 1, capsule.Width, capsule.Height), 0, 0, capsule.Width, capsule.Height, GraphicsUnit.Pixel);
        }
        else Capsule(g, pill, r, ear, Tint);
    }

    /// Opaque black, plus Apple's dark-mode key line: a hairline tinted to match the content, so it reads on dark backgrounds.
    /// A notch (ear > 0) has no line along the screen edge.
    internal static void Capsule(Graphics g, RectangleF r, float rad, float ear, Color tint)
    {
        using var path = Shapes.Island(r, rad, ear);
        using (var b = new SolidBrush(Color.Black)) g.FillPath(b, path);
        using var inner = Shapes.Island(RectangleF.Inflate(r, -0.5f, -0.5f), rad - 0.5f, ear);
        using var pen = new Pen(Color.FromArgb(46, tint), 1f);
        var st = g.Save();
        if (ear > 0) g.IntersectClip(new RectangleF(r.X - ear - 2, r.Y + 1.5f, r.Width + ear * 2 + 4, r.Height));
        g.DrawPath(pen, inner);
        g.Restore(st);
    }

    void DrawCompact(Graphics g, RectangleF pill, long pos, bool karaoke, float a, bool paused, long now, float dt, ref bool animating)
    {
        if (a <= 0.01f || cur == null) return;
        float cy = pill.Y + Math.Min(pill.Height, H * P) / 2, m = MathF.Round(M * P);
        // even margins: the artwork sits as far from the top as from the side; on whole pixels whenever the shape is still
        float artY = pill.Y + MathF.Round((H * P - ART * P) / 2) + (Math.Min(pill.Height, H * P) - H * P) / 2;
        DrawArt(g, artSmall, oldSmall, pill.X + m, artY, ART * P, ART_R * P, a);
        float wx = pill.Right - (M + 2 + WAVE_W) * P;
        DrawWave(g, wx, cy, a, paused, now, dt);

        float tx = pill.X + MathF.Round(m + ART * P + 10 * P), viewW = wx - 12 * P - tx;
        if (viewW < 4) return;
        // fit, centring and scrolling are decided against the width the island is heading to, which holds still while
        // it resizes; measured against the moving width, a long title jumped about as the island folded back from settings
        float viewRest = viewW + restDW;
        var st = g.Save();
        g.IntersectClip(new RectangleF(tx, pill.Y, viewW, pill.Height));
        float swap = Ease((now - swapAt) / (float)SWAP_MS), lift = 7 * P;
        if (swap < 1 && prev != null)
        {
            // content replace: the old line rises, softens and fades; the new one rises in from below and sharpens
            float py = Base(cy, prev) + (prevOff - swap) * lift, pxx = CenterX(prev, tx, viewW, viewRest);
            Blit(g, prev, prev.Lit, pxx, py, a * prevFrom * (1 - swap) * (1 - swap));
            Blit(g, prev, prev.Blur, pxx, py, a * prevFrom * 2 * swap * (1 - swap));
        }
        float ny = Base(cy, cur) + (1 - swap) * lift, sharp = swap * swap, soft = 2 * swap * (1 - swap);
        if (karaoke) Karaoke(g, cur, pos, tx, viewW, viewRest, ny, a, sharp, soft, dt);
        else
        {
            float x = CenterX(cur, tx, viewW, viewRest);
            if (cur.Width > viewRest) { x = tx - Marquee(now - swapAt, cur.Width - viewRest); animating = true; }
            Blit(g, cur, cur.Lit, x, ny, a * sharp);
            Blit(g, cur, cur.Blur, x, ny, a * soft);
        }
        g.Restore(st);
    }

    /// A short line centred between the artwork and the waveform. That middle is the island's own centre, which stays put
    /// while a centred island resizes, so the text doesn't drift and then settle: it's placed on a whole pixel and stays.
    static float CenterX(Run t, float tx, float viewW, float viewRest) => t.Width <= viewRest ? MathF.Round(tx + (viewW - t.Width) / 2) : tx;
    /// A line's resting top, on a whole pixel, so a line that slides in stops exactly where it is then drawn sharp.
    float Base(float cy, Run t) => hMoving ? cy - t.CapMid : MathF.Round(cy - t.CapMid);

    /// Where the sung part ends, in pixels from the start of the text. One continuous sweep pinned to the word times: the
    /// edge is at the start of each word exactly when that word starts, and moves steadily on to the next word's start,
    /// so it never stops between words. Word timing runs 80 ms ahead, so a word starts lighting as it's heard.
    internal static float LitX(Run t, long pos, bool wordSync)
    {
        var words = t.Line.Words;
        if (wordSync) pos += 80;
        int i = Array.FindLastIndex(words, w => w.Start <= pos);
        if (i < 0) return 0;
        bool lastWord = i == words.Length - 1;
        long from = words[i].Start, to = lastWord ? Math.Max(words[i].End, from + 1) : Math.Max(words[i + 1].Start, from + 1);
        float x0 = t.X[i], x1 = lastWord ? t.X[i] + t.W[i] : t.X[i + 1]; // across the space too, so there's no jump
        return x0 + (x1 - x0) * Math.Clamp((pos - from) / (float)(to - from), 0, 1);
    }

    /// Sung words light up left to right with a soft leading edge, like Apple Music's sing-along lyrics.
    /// Long lines glide sideways to keep the word being sung in view.
    void Karaoke(Graphics g, Run t, long pos, float tx, float viewW, float viewRest, float y, float a, float sharp, float soft, float dt)
    {
        float lit = LitX(t, pos, wordSync);
        float target = t.Width <= viewRest ? 0 : Math.Clamp(lit - viewRest * 0.45f, 0, t.Width - viewRest);
        scroll = float.IsNaN(scroll) ? target : scroll + (target - scroll) * (1 - (float)Math.Exp(-6 * dt));
        float x = t.Width <= viewRest ? CenterX(t, tx, viewW, viewRest) : tx - (float)Math.Round(scroll);
        float edge = 5 * P;
        Blit(g, t, t.Dim, x, y, a * sharp, lit + edge);
        Blit(g, t, t.Lit, x, y, a * sharp, float.MinValue, lit);
        Blit(g, t, t.Lit, x, y, a * sharp * 0.55f, lit, lit + edge); // soft leading edge
        Blit(g, t, t.Dim, x, y, a * sharp * 0.45f, lit, lit + edge);
        Blit(g, t, t.Blur, x, y, a * soft);
    }

    void DrawExpanded(Graphics g, RectangleF pill, Playback pb, float a, bool paused, long now, float dt)
    {
        if (a <= 0.01f || title == null) return;
        float m = MathF.Round(XM * P), art = XART * P;
        // scaled in from 96 %, around the island's centre, as the enlarged version of the compact layout
        var st = g.Save();
        if (a < 1)
        {
            float k = 0.96f + 0.04f * a, cx = pill.X + pill.Width / 2, cy = pill.Y + Math.Min(pill.Height, XH * P) / 2;
            g.TranslateTransform(cx, cy); g.ScaleTransform(k, k); g.TranslateTransform(-cx, -cy);
            g.InterpolationMode = InterpolationMode.Bilinear; // scaled copies only during the 0.3 s scale-in
        }
        float x = pill.X + (pill.Width - XW * P) / 2, y = pill.Y + Math.Min(0, (pill.Height - XH * P) / 2); // lay out at full size
        // concentric: the artwork's corner radius is the island's radius minus the margin
        DrawArt(g, artBig, oldBig, x + m, y + m, art, (XR - XM) * P, a);
        float tx = x + MathF.Round(m + art + 12 * P), right = x + MathF.Round(XW * P - m - 4 * P);
        DrawWave(g, right - WAVE_W * P, y + m + 9 * P, a, paused, now, dt);
        var clip = g.Save();
        g.IntersectClip(new RectangleF(tx, y, right - WAVE_W * P - 10 * P - tx, XH * P));
        // a new song: the old title and artist rise and fade, the new ones rise in
        float sw2 = Ease((now - trackAt) / (float)SWAP_MS), lift = 6 * P * (1 - sw2);
        if (sw2 < 1 && prevTitle != null)
        {
            Blit(g, prevTitle, prevTitle.Lit, tx, y + MathF.Round(m + 9 * P - prevTitle.CapMid) - 6 * P * sw2, a * (1 - sw2));
            if (prevArtist != null) Blit(g, prevArtist, prevArtist.Lit, tx, y + MathF.Round(m + 27 * P - prevArtist.CapMid) - 6 * P * sw2, a * (1 - sw2));
        }
        Blit(g, title, title.Lit, tx, y + MathF.Round(m + 9 * P - title.CapMid) + lift, a * sw2);
        Blit(g, artist, artist.Lit, tx, y + MathF.Round(m + 27 * P - artist.CapMid) + lift, a * sw2);
        g.Restore(clip);

        // progress: elapsed, a capsule track, remaining, on one row level with the artwork's lower edge
        if (pb.DurationMs > 0)
        {
            float rowY = y + m + art - 7 * P;
            // emptied before both labels are made: emptying it between them freed the first while it was still to be drawn
            if (times.Count > 16) { foreach (var v in times.Values) v.Dispose(); times.Clear(); }
            var t1 = Time(Fmt(pb.PositionMs)); var t2 = Time("-" + Fmt(Math.Max(0, pb.DurationMs - pb.PositionMs)));
            Blit(g, t1, t1.Lit, tx, rowY - t1.CapMid, a);
            Blit(g, t2, t2.Lit, right - t2.Width, rowY - t2.CapMid, a);
            float bx = tx + t1.Width + 8 * P, bw = right - t2.Width - 8 * P - bx, bh = 4 * P;
            if (bw > 10)
            {
                float prog = Math.Clamp(pb.PositionMs / (float)pb.DurationMs, 0, 1);
                using var track = Shapes.Round(new RectangleF(bx, rowY - bh / 2, bw, bh), bh / 2);
                using (var tb = new SolidBrush(Color.FromArgb((int)(60 * a), 255, 255, 255))) g.FillPath(tb, track);
                if (prog > 0)
                {
                    using var fill = Shapes.Round(new RectangleF(bx, rowY - bh / 2, Math.Max(bh, bw * prog), bh), bh / 2);
                    using var fb = new SolidBrush(Color.FromArgb((int)(255 * a), 255, 255, 255));
                    g.FillPath(fb, fill);
                }
            }
        }

        // playback controls, while hovered: they rise into place and fade in as the island grows down to them
        float ca = a * Math.Clamp((pill.Height - XH * P) / (CTRL_H * P), 0, 1);
        shownPaused = now - optimisticAt < 1500 ? optimisticPaused : paused;
        float target = shownPaused ? 0 : 1;
        playMorph = playMorph < 0 ? target : playMorph < target ? Math.Min(target, playMorph + dt / 0.22f) : Math.Max(target, playMorph - dt / 0.22f);
        if (ca > 0.01f)
        {
            float cy = y + (XH + CTRL_H / 2 - 4) * P + (1 - ca) * 6 * P;
            for (int i = 0; i < 3; i++)
            {
                var c = new PointF(x + XW * P / 2 + (i - 1) * 76 * P, cy);
                float hr = (i == 1 ? 22 : 19) * P;
                ctrl[i] = ca > 0.5f ? new RectangleF(c.X - hr, c.Y - hr, hr * 2, hr * 2) : RectangleF.Empty;
                bool over = ctrl[i].Contains(mouse);
                press[i] += ((pressed == i && over ? 0.86f : 1f) - press[i]) * (1 - MathF.Exp(-dt * 28));
                if (over) using (var hb = new SolidBrush(Color.FromArgb((int)(20 * ca), 255, 255, 255))) g.FillEllipse(hb, c.X - hr, c.Y - hr, hr * 2, hr * 2);
                float ia = ca * (over ? 1f : 0.86f); // a touch dim at rest, full white under the cursor
                if (i != 1) Symbol(g, i, false, c, press[i], ia);
                else
                {
                    float t = Ease(playMorph); // SF Symbols' replace: one shrinks and fades out as the other grows in
                    if (t < 1) Symbol(g, 1, true, c, press[i] * (0.6f + 0.4f * (1 - t)), ia * (1 - t));
                    if (t > 0) Symbol(g, 1, false, c, press[i] * (0.6f + 0.4f * t), ia * t);
                }
            }
        }
        g.Restore(st);
    }

    /// Previous, play or pause, next: filled shapes with rounded joins, like SF Symbols' backward.fill, play.fill, pause.fill.
    /// Previous, play or pause, next, drawn like SF Symbols' backward.fill, play.fill, pause.fill and forward.fill:
    /// filled shapes with rounded joins, centred on c and scaled by k (pressed buttons shrink a little).
    void Symbol(Graphics g, int i, bool play, PointF c, float k, float a)
    {
        if (a <= 0.01f) return;
        var st = g.Save();
        g.TranslateTransform(c.X, c.Y); g.ScaleTransform(k, k);
        using var b = new SolidBrush(Color.FromArgb((int)(255 * a), 255, 255, 255));
        using var pen = new Pen(b, 2.2f * P) { LineJoin = LineJoin.Round };
        void Tri(float x0, float x1, float h)
        {
            var pts = new[] { new PointF(x0, -h), new PointF(x1, 0), new PointF(x0, h) };
            g.FillPolygon(b, pts); g.DrawPolygon(pen, pts);
        }
        if (i == 1 && play) Tri(-7 * P, 10 * P, 11 * P); // sits a little right of centre, where the eye puts a triangle's middle
        else if (i == 1)
        {
            float bw = 5 * P, bh = 21 * P, gap = 5.5f * P;
            foreach (var bx in new[] { -gap / 2 - bw, gap / 2 })
                using (var bar = Shapes.Round(new RectangleF(bx, -bh / 2, bw, bh), 1.8f * P)) g.FillPath(b, bar);
        }
        else { float d = i == 2 ? 1 : -1, w = 9.5f * P, h = 7.5f * P; Tri(-d * w, 0, h); Tri(0, d * w, h); }
        g.Restore(st);
    }

    /// Opens the island with its controls when a free cursor rests on it. A game that hides the cursor or locks it to its
    /// window never sets it off, and neither does passing over it with a button held. Clicks only land while it's open.
    void Hover(bool allowed, long now)
    {
        if (holdOpen) { hovering = allowed; return; } // never takes clicks or reads the mouse
        var cp = new Point(-1, -1);
        bool free = allowed && CursorFree(out cp);
        var hit = Pill; hit.Inflate(6 * P, 6 * P);
        bool over = free && hit.Contains(cp) && (hovering || (Native.GetAsyncKeyState(0x01) & 0x8000) == 0);
        if (over) { awaySince = -1; if (overSince < 0) overSince = now; if (now - overSince >= HOVER_MS) hovering = true; }
        else
        {
            overSince = -1;
            if (hovering && awaySince < 0) awaySince = now;
            if (hovering && (!free || now - awaySince >= LEAVE_MS)) { hovering = false; awaySince = -1; }
        }
        mouse = new Point(cp.X - ScreenPos.X, cp.Y - ScreenPos.Y);
        if (hovering != clickable && IsHandleCreated)
        {
            clickable = hovering;
            long ex = Native.GetWindowLongPtr(Handle, -20).ToInt64(); // GWL_EXSTYLE
            Native.SetWindowLongPtr(Handle, -20, (IntPtr)(clickable ? ex & ~0x20L : ex | 0x20)); // WS_EX_TRANSPARENT off while open
        }
    }

    static bool CursorFree(out Point p)
    {
        p = new Point(-1, -1);
        var ci = new Native.CURSORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.CURSORINFO>() };
        if (!Native.GetCursorInfo(ref ci) || (ci.flags & 1) == 0) return false; // hidden: a game has the mouse
        var vs = SystemInformation.VirtualScreen;
        if (Native.GetClipCursor(out var r) && (r.Right - r.Left < vs.Width || r.Bottom - r.Top < vs.Height)) return false; // locked to a window
        p = new Point(ci.ptScreenPos.X, ci.ptScreenPos.Y);
        return true;
    }

    int Under(Point p) { for (int i = 0; i < 3; i++) if (ctrl[i].Contains(p)) return i; return -1; }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (hovering && e.Button == MouseButtons.Left) pressed = Under(e.Location);
    }

    // a button acts on release, and only if the press started on it (slide off to cancel, as on iPhone)
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        int i = Under(e.Location);
        if (hovering && e.Button == MouseButtons.Left && i >= 0 && i == pressed)
        {
            if (i == 1) { optimisticPaused = !shownPaused; optimisticAt = clock; }
            Control?.Invoke(i);
        }
        pressed = -1;
    }

    Run Time(string s)
    {
        if (times.TryGetValue(s, out var t)) return t;
        return times[s] = Bake(s, null, Fonts.UiBold, FontStyle.Regular, TIME_PX * P, Theme.Secondary, false, false);
    }

    static string Fmt(long ms) { long sec = ms / 1000; return $"{sec / 60}:{sec % 60:00}"; }

    /// Apple Music's waveform: capsule bars in the artwork's colour, centred on the row. Flat dots while paused.
    void DrawWave(Graphics g, float x, float cy, float a, bool paused, long now, float dt)
    {
        float bw = 3 * P, gap = 1.5f * P, max = 16 * P;
        using var b = new SolidBrush(Color.FromArgb((int)(255 * a), Tint));
        for (int i = 0; i < wave.Length; i++)
        {
            // shortcut: an even sway, not the real audio (reading audio would cost CPU); upgrade with WASAPI loopback if wanted
            float level = paused ? 0 : 0.3f + 0.7f * (float)Math.Abs(Math.Sin(now / (210.0 + i * 37) + i * 1.3) * Math.Sin(now / 530.0 + i));
            wave[i] += (level - wave[i]) * (1 - (float)Math.Exp(-14 * dt));
            float bh = Math.Max(bw, max * wave[i]);
            using var bar = Shapes.Round(new RectangleF(x + i * (bw + gap), cy - bh / 2, bw, bh), bw / 2);
            g.FillPath(b, bar);
        }
    }

    /// The artwork; when it changes, the new one fades in over the old (or over the grey placeholder).
    void DrawArt(Graphics g, Bitmap img, Bitmap old, float x, float y, float size, float rad, float a)
    {
        float t = ArtT;
        bool was = smooth; smooth = geoMoving;
        if (t < 1) OneArt(g, old, x, y, size, rad, a);
        OneArt(g, img, x, y, size, rad, a * Ease(t));
        smooth = was;
    }

    void OneArt(Graphics g, Bitmap img, float x, float y, float size, float rad, float a)
    {
        if (a <= 0.01f) return;
        if (img != null) { Place(g, img, new RectangleF(0, 0, img.Width, img.Height), x, y, a); return; }
        using var path = Shapes.Round(new RectangleF(x, y, size, size), rad);
        using var b = new SolidBrush(Color.FromArgb((int)(255 * a), 44, 44, 46));
        g.FillPath(b, path);
    }

    void MakeArt(Bitmap src, bool fadeIn)
    {
        coverSrc = src;
        // keep the old artwork to fade out under the new one
        oldSmall?.Dispose(); oldBig?.Dispose(); oldSmall = artSmall; oldBig = artBig; artSmall = artBig = null;
        if (!fadeIn) { oldSmall?.Dispose(); oldBig?.Dispose(); oldSmall = oldBig = null; }
        tintFrom = Tint; artAt = fadeIn && shown ? Environment.TickCount64 : 0;
        capsule?.Dispose(); capsule = null; // the key line takes the artwork's colour
        tint = Color.White;
        if (src == null) return;
        try
        {
            artSmall = Rounded(src, (int)Math.Round(ART * P), ART_R * P);
            artBig = Rounded(src, (int)Math.Round(XART * P), (XR - XM) * P);
            tint = Vivid(src);
        }
        catch (Exception e) { Log.Write("island art: " + e.Message); }
    }

    /// The artwork's most colourful tone, lifted so it reads on black; white when the artwork is grey.
    static Color Vivid(Bitmap src)
    {
        using var tiny = new Bitmap(src, 12, 12);
        Color best = Color.White; float bestScore = 0.12f;
        for (int y = 0; y < 12; y++)
            for (int x = 0; x < 12; x++)
            {
                var c = tiny.GetPixel(x, y);
                float max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255f, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255f;
                float sat = max <= 0 ? 0 : (max - min) / max, score = sat * (0.35f + max);
                if (score > bestScore) { bestScore = score; best = c; }
            }
        if (best == Color.White) return best;
        float top = Math.Max(best.R, Math.Max(best.G, best.B)), k = 235f / Math.Max(1, top);
        return Color.FromArgb(Math.Min(255, (int)(best.R * k)), Math.Min(255, (int)(best.G * k)), Math.Min(255, (int)(best.B * k)));
    }

    static Bitmap Rounded(Bitmap src, int size, float rad)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        // shrunk with good filtering: 256 px down to 24 px with the default filter looks jaggy
        using var scaled = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using (var sg = Graphics.FromImage(scaled))
        {
            sg.InterpolationMode = InterpolationMode.HighQualityBicubic; sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var wrap = new ImageAttributes(); wrap.SetWrapMode(WrapMode.TileFlipXY); // no dark fringe at the edges
            sg.DrawImage(src, new Rectangle(0, 0, size, size), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, wrap);
        }
        using var tb = new TextureBrush(scaled, WrapMode.Clamp);
        using var path = Shapes.Round(new RectangleF(0, 0, size, size), rad);
        g.FillPath(tb, path);
        return bmp;
    }

    static float Marquee(long now, float travel)
    {
        double period = 3000 + travel * 40.0, t = now % (long)(period * 2) / period, f = t < 1 ? t : 2 - t;
        return (float)(travel * Math.Clamp((f - 0.2) / 0.6, 0, 1));
    }

    /// The line being sung, or the last one through short gaps. Instrumental breaks over 4 s show the song title.
    internal static Line Held(LyricSet set, long pos)
    {
        if (set == null) return null;
        int i = Array.FindLastIndex(set.Lines, l => l.Start <= pos);
        if (i < 0) return null;
        return pos <= set.Lines[i].End + HOLD_MS ? set.Lines[i] : null;
    }

    static void Free(ref Run t) { t?.Dispose(); t = null; }

    protected override void Dispose(bool disposing)
    {
        cur?.Dispose(); prev?.Dispose(); title?.Dispose(); artist?.Dispose(); prevTitle?.Dispose(); prevArtist?.Dispose();
        capsule?.Dispose(); artSmall?.Dispose(); artBig?.Dispose(); oldSmall?.Dispose(); oldBig?.Dispose(); fade.Dispose();
        foreach (var t in times.Values) t.Dispose();
        base.Dispose(disposing);
    }
}

/// Apple's spring, set by perceptual duration and bounce (WWDC23 "Animate with springs"):
/// stiffness = (2π / duration)², damping = 4π (1 − bounce) / duration, mass 1. bounce 0 = no overshoot.
sealed class Spring
{
    public float X, V;
    public void Reset(float x) { X = x; V = 0; }

    /// Advances toward target; false once it has come to rest there.
    public bool Step(float target, float dt, float duration, float bounce)
    {
        float k = MathF.Pow(2 * MathF.PI / duration, 2), c = 4 * MathF.PI * (1 - bounce) / duration;
        int n = Math.Max(1, (int)Math.Ceiling(dt / 0.002f));
        float h = dt / n;
        for (int i = 0; i < n; i++) { V += (k * (target - X) - c * V) * h; X += V * h; }
        if (Math.Abs(target - X) < 0.02f && Math.Abs(V) < 0.5f) { X = target; V = 0; return false; }
        return true;
    }

    /// Self-check: settles, a bounce overshoots a little, no bounce never overshoots.
    public static bool Test()
    {
        static (float Peak, bool Settled) Run(float bounce)
        {
            var s = new Spring(); s.Reset(0); float peak = 0; bool moving = true;
            for (int i = 0; i < 300 && moving; i++) { moving = s.Step(100, 1 / 120f, 0.5f, bounce); peak = Math.Max(peak, s.X); }
            return (peak, !moving);
        }
        var b = Run(0.2f); var z = Run(0);
        return b.Settled && z.Settled && b.Peak > 101 && b.Peak < 115 && z.Peak <= 100.01f;
    }
}
