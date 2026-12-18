// Base for LyricDrop's see-through windows: draws into a bitmap and hands it to Windows, so a still window costs nothing.
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using static LyricDrop.Native;

namespace LyricDrop;

/// A per-pixel-alpha window. We draw into a DIB with GDI+ and hand it to Windows with UpdateLayeredWindow,
/// so nothing is redrawn unless we ask, and an idle overlay costs nothing.
class LayeredForm : Form
{
    readonly bool passThrough;
    IntPtr memDc, dib, oldBmp;
    Bitmap surface;
    Graphics g;
    int sw, sh;

    public LayeredForm(bool passThrough)
    {
        this.passThrough = passThrough;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Text = "LyricDrop";
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80000 /*LAYERED*/ | 0x80 /*TOOLWINDOW*/ | 0x8 /*TOPMOST*/;
            if (passThrough) cp.ExStyle |= 0x20 /*TRANSPARENT: clicks go through*/ | 0x08000000 /*NOACTIVATE: never steals focus*/;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => passThrough;

    protected Graphics BeginFrame(int w, int h)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        if (w != sw || h != sh) Alloc(w, h);
        g.ResetTransform();
        g.ResetClip();
        g.Clear(Color.Transparent);
        return g;
    }

    /// alpha fades the whole window for free (Windows applies it while compositing).
    /// Where the window really is on screen (WinForms' Bounds doesn't see UpdateLayeredWindow moves).
    public Point ScreenPos { get; private set; }

    protected void EndFrame(int x, int y, byte alpha = 255)
    {
        ScreenPos = new Point(x, y);
        var dst = new POINT { X = x, Y = y };
        var size = new SIZE { cx = sw, cy = sh };
        var src = new POINT();
        var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = alpha, AlphaFormat = 1 /*AC_SRC_ALPHA*/ };
        var screen = GetDC(IntPtr.Zero);
        UpdateLayeredWindow(Handle, screen, ref dst, ref size, memDc, ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
        ReleaseDC(IntPtr.Zero, screen);
    }

    /// The current surface without clearing it, for redrawing just part of the last frame.
    protected Graphics Surface => g;

    /// Like EndFrame, but tells Windows only this part changed, so only it gets copied.
    protected unsafe void EndFrame(int x, int y, Rectangle dirty)
    {
        ScreenPos = new Point(x, y);
        var dst = new POINT { X = x, Y = y };
        var size = new SIZE { cx = sw, cy = sh };
        var src = new POINT();
        var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
        dirty.Intersect(new Rectangle(0, 0, sw, sh));
        var rc = new RECT { Left = dirty.Left, Top = dirty.Top, Right = dirty.Right, Bottom = dirty.Bottom };
        var screen = GetDC(IntPtr.Zero);
        var info = new ULWINFO
        {
            cbSize = (uint)sizeof(ULWINFO), hdcDst = screen, pptDst = &dst, psize = &size, hdcSrc = memDc, pptSrc = &src,
            pblend = &blend, dwFlags = 2 /*ULW_ALPHA*/, prcDirty = &rc,
        };
        if (!UpdateLayeredWindowIndirect(Handle, &info)) EndFrame(x, y); // fall back to a full update
        ReleaseDC(IntPtr.Zero, screen);
    }

    /// Moves the window and sets its fade without sending new pixels: Windows reuses the picture it has.
    protected unsafe void MoveAlpha(int x, int y, byte alpha)
    {
        ScreenPos = new Point(x, y);
        var pt = new POINT { X = x, Y = y };
        var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = alpha, AlphaFormat = 1 };
        MoveLayeredWindow(Handle, IntPtr.Zero, &pt, null, IntPtr.Zero, null, 0, &blend, 2);
    }

    void Alloc(int w, int h)
    {
        FreeSurface();
        var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var screen = GetDC(IntPtr.Zero);
        memDc = CreateCompatibleDC(screen);
        dib = CreateDIBSection(screen, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        ReleaseDC(IntPtr.Zero, screen);
        oldBmp = SelectObject(memDc, dib);
        surface = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, bits);
        g = Graphics.FromImage(surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias; // speed over gamma-correct blending: images are pre-scaled
        sw = w; sh = h;
    }

    /// Releases the pixel buffer (a 1080p menu is ~8 MB) while the window is hidden.
    /// Windows keeps a hidden layered window's last picture and shows it for a frame on the next Show,
    /// so blank it on the way out: the next opening then starts from nothing instead of a stale frame.
    protected override void SetVisibleCore(bool value)
    {
        if (!value && memDc != IntPtr.Zero && IsHandleCreated) EndFrame(ScreenPos.X, ScreenPos.Y, 0);
        base.SetVisibleCore(value);
    }

    protected void FreeSurface()
    {
        g?.Dispose(); g = null;
        surface?.Dispose(); surface = null;
        if (memDc != IntPtr.Zero) { SelectObject(memDc, oldBmp); DeleteDC(memDc); memDc = IntPtr.Zero; }
        if (dib != IntPtr.Zero) { DeleteObject(dib); dib = IntPtr.Zero; }
        sw = sh = 0;
    }

    protected void RaiseTopmost() =>
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    protected override void Dispose(bool disposing)
    {
        FreeSurface();
        base.Dispose(disposing);
    }
}
