// Colours, the rounded shape every part uses, and the fonts (each loaded only when it is picked).
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace LyricDrop;

static class Theme
{
    // Apple's dark-mode system colours: one accent, greys for hierarchy, red only for the destructive action.
    public static readonly Color Panel = Color.FromArgb(28, 28, 30);        // systemBackground (elevated, dark)
    public static readonly Color Group = Color.FromArgb(44, 44, 46);        // secondarySystemGroupedBackground
    public static readonly Color Separator = Color.FromArgb(56, 56, 58);
    public static readonly Color Label = Color.FromArgb(255, 255, 255);
    public static readonly Color Secondary = Color.FromArgb(153, 235, 235, 245); // secondaryLabel: 60 %
    public static readonly Color Tertiary = Color.FromArgb(77, 235, 235, 245);   // tertiaryLabel: 30 %
    public static readonly Color Accent = Color.FromArgb(10, 132, 255);     // systemBlue (dark)
    public static readonly Color Blue = Color.FromArgb(10, 132, 255);       // systemBlue (dark), the update button
    public static readonly Color Green = Color.FromArgb(48, 209, 88);       // systemGreen (dark), switch "on"
    public static readonly Color Red = Color.FromArgb(255, 69, 58);         // systemRed (dark)
    public static readonly Color Fill = Color.FromArgb(91, 120, 120, 128);  // systemFill: off switch, steppers

    public static Color A(Color c, float a) => Color.FromArgb(Math.Clamp((int)(c.A * a), 0, 255), c.R, c.G, c.B);

    public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
}

static class Shapes
{
    /// A rounded rectangle with Apple's continuous corners: each curve starts earlier than a circle's and eases out of the
    /// straight edge, through the same point on the diagonal. With no straight edge to spare (a capsule) it's a plain circle.
    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float half = Math.Min(r.Width, r.Height) / 2;
        rad = Math.Max(0.5f, Math.Min(rad, half));
        float e = rad * Math.Clamp(half / rad, 1, 1.4f), c = (2.343f * rad - e) / 3; // e: where the curve starts, c: its handles
        p.AddBezier(r.X, r.Y + e, r.X, r.Y + c, r.X + c, r.Y, r.X + e, r.Y);
        p.AddBezier(r.Right - e, r.Y, r.Right - c, r.Y, r.Right, r.Y + c, r.Right, r.Y + e);
        p.AddBezier(r.Right, r.Bottom - e, r.Right, r.Bottom - c, r.Right - c, r.Bottom, r.Right - e, r.Bottom);
        p.AddBezier(r.X + e, r.Bottom, r.X + c, r.Bottom, r.X, r.Bottom - c, r.X, r.Bottom - e);
        p.CloseFigure();
        return p;
    }

    /// A MacBook-style notch: a flat top on the screen's edge, rounded bottom corners, and small inward curves ("ears")
    /// where the sides meet the edge, reaching `ear` past each side.
    public static GraphicsPath Notch(RectangleF r, float rad, float ear)
    {
        var p = new GraphicsPath();
        rad = Math.Max(0.5f, Math.Min(rad, Math.Min(r.Width / 2, r.Height)));
        ear = Math.Max(0.5f, Math.Min(ear, r.Height - rad));
        float d = rad * 2, e = ear * 2;
        p.AddLine(r.X - ear, r.Y, r.Right + ear, r.Y);
        p.AddArc(r.Right, r.Y, e, e, 270, -90);         // right ear, curving in to the side
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.AddArc(r.X - e, r.Y, e, e, 0, -90);           // left ear
        p.CloseFigure();
        return p;
    }

    /// The island's outline: a notch hanging from the top edge, or a free-floating capsule.
    public static GraphicsPath Island(RectangleF r, float rad, float ear) => ear > 0 ? Notch(r, rad, ear) : Round(r, rad);

    /// Corner radius and ear size for a notch of height h: the corners grow with the notch, up to cap.
    public static (float Rad, float Ear) NotchCorners(float h, float cap, float scale) { float rad = Math.Min(h * 0.32f, cap); return (rad, Math.Min(8 * scale, rad)); }
}

/// A font from the fonts folder. Nothing is loaded until it's first drawn, so 36 fonts cost no memory until picked.
sealed class FontRef
{
    public readonly string Name, File;
    public readonly bool Italic;   // true italic face: no fake slant needed
    FontFamily family;
    FontStyle style;
    float capTop, capH;            // cap-height box as a fraction of the em size

    public FontRef(string name, string file, bool italic, FontFamily system = null)
    {
        Name = name; File = file; Italic = italic; family = system;
        if (system != null) Measure();
    }

    public FontFamily Family { get { Load(); return family; } }
    public FontStyle Style { get { Load(); return style; } }
    public float CapTop { get { Load(); return capTop; } }
    public float CapH { get { Load(); return capH; } }

    void Load()
    {
        if (capH > 0) return;
        lock (this)
        {
            if (capH > 0) return;
            family ??= Fonts.FamilyFrom(File);
            Measure();
        }
    }

    void Measure()
    {
        style = new[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic }.First(family.IsStyleAvailable);
        using var p = new GraphicsPath();
        p.AddString("HXE", family, (int)style, 100, PointF.Empty, StringFormat.GenericTypographic);
        var b = p.GetBounds();
        capTop = b.Top / 100f;
        capH = Math.Max(0.01f, b.Height / 100f);
    }

    const float Lean = 0.19f; // fake slant for upright faces, ~11°

    /// Text as a path, with the top of capitals at y=0 and the baseline at y=CapH*px.
    public GraphicsPath Path(string s, float px, bool slant = true)
    {
        var p = new GraphicsPath();
        p.AddString(s, Family, (int)Style, px, new PointF(0, -CapTop * px), StringFormat.GenericTypographic);
        if (slant && !Italic)
            using (var m = new Matrix(1, 0, -Lean, 1, Lean * CapH * px, 0)) p.Transform(m);
        return p;
    }
}

static class Fonts
{
    public static readonly List<FontRef> All = new();
    // The collections must stay referenced: when one is garbage-collected its fonts die and drawing throws "Parameter is not valid".
    static readonly List<PrivateFontCollection> Keep = new();

    /// Windows' own UI font, the way Apple uses its system font: Segoe UI Semibold for emphasis, Segoe UI for the rest.
    public static readonly FontFamily UiBold = Sys("Segoe UI Semibold"), UiRegular = Sys("Segoe UI");
    static FontFamily Sys(string name) { try { return new FontFamily(name); } catch { return FontFamily.GenericSansSerif; } }

    public static void Load(string dir)
    {
        All.Add(new FontRef("System", null, false, UiBold));
        if (Directory.Exists(dir))
            foreach (var file in Directory.GetFiles(dir).Where(f => f.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)).Order())
            {
                // "BarlowCondensed-BlackItalic.ttf" -> "Barlow Condensed"
                var stem = Path.GetFileNameWithoutExtension(file).Split('-')[0];
                var name = System.Text.RegularExpressions.Regex.Replace(stem, "(?<=[a-z0-9])(?=[A-Z])", " ");
                All.Add(new FontRef(name, file, file.Contains("Italic", StringComparison.OrdinalIgnoreCase)));
            }
    }

    public static FontFamily FamilyFrom(string file)
    {
        var pfc = new PrivateFontCollection();
        lock (Keep) Keep.Add(pfc);
        pfc.AddFontFile(file);
        return pfc.Families[0];
    }

    public static FontRef Get(string name) => All.FirstOrDefault(f => f.Name == name) ?? All[0];

    static readonly Dictionary<FontFamily, bool> cyrillic = new();

    /// Bungee, Lilita One and Righteous have no Cyrillic letters, and Windows would swap in a thin system font for them.
    /// Such text is drawn in Montserrat ExtraBold instead, all of it, so letters and punctuation match.
    public static (FontFamily Family, FontStyle Style) For(string text, FontFamily fam, FontStyle style)
    {
        if (text == null || !text.Any(c => c is >= '\u0400' and <= '\u052F') || HasCyrillic(fam)) return (fam, style);
        var m = Get("Montserrat"); // the system font if that file is gone
        return (m.Family, m.Style);
    }

    public static bool HasCyrillic(FontFamily fam)
    {
        if (!cyrillic.TryGetValue(fam, out bool has))
            cyrillic[fam] = has = !Outline(fam, "\u0416").SequenceEqual(Outline(fam, "\u0378")); // U+0378 is no letter: always the "missing" box
        return has;
    }

    static PointF[] Outline(FontFamily fam, string s)
    {
        using var fmt = new StringFormat(StringFormat.GenericTypographic);
        fmt.FormatFlags |= StringFormatFlags.NoFontFallback;
        using var p = new GraphicsPath();
        p.AddString(s, fam, (int)new[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic }.First(fam.IsStyleAvailable), 100, PointF.Empty, fmt);
        return p.PointCount == 0 ? Array.Empty<PointF>() : p.PathPoints;
    }

    public static string Next(string name, int dir)
    {
        int i = All.IndexOf(Get(name));
        return All[Settings.Wrap(i + dir, All.Count)].Name;
    }
}
