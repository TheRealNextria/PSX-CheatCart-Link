using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace XplorerLink.App;

/// <summary>
/// Xplorer look: black with lime green, a glowing title, chunky bevelled
/// buttons. Everything is drawn in code.
/// </summary>
internal static class Theme
{
    public static readonly Color Back1 = Color.FromArgb(4, 6, 3);
    public static readonly Color Back2 = Color.FromArgb(14, 24, 6);
    public static readonly Color Accent = Color.FromArgb(178, 228, 24);        // Xplorer lime
    public static readonly Color AccentBright = Color.FromArgb(214, 255, 70);
    public static readonly Color AccentDark = Color.FromArgb(70, 100, 6);
    public static readonly Color Text = Color.FromArgb(232, 240, 224);
    public static readonly Color TextDim = Color.FromArgb(104, 116, 96);
    public static readonly Color Panel = Color.FromArgb(170, 4, 6, 2);
    public static readonly Color Field = Color.FromArgb(10, 14, 8);
    public static readonly Color HeaderBack = Color.FromArgb(22, 34, 8);

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // rendered backgrounds per window size: drawing a bitmap is fast and gives the exact same
    // pixels for the window and for the corners of the controls on it
    private static readonly List<(Size Size, Bitmap Image)> BackCache = [];

    /// <summary>Background: black gradient, green glow, faint diagonal stripes.</summary>
    public static void PaintBackground(Graphics g, Rectangle r)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        var hit = BackCache.FindIndex(x => x.Size == r.Size);
        Bitmap bmp;
        if (hit >= 0)
        {
            bmp = BackCache[hit].Image;
        }
        else
        {
            bmp = new Bitmap(r.Width, r.Height);
            using (var bg = Graphics.FromImage(bmp))
                RenderBackground(bg, new Rectangle(Point.Empty, r.Size));
            BackCache.Add((r.Size, bmp));
            if (BackCache.Count > 8)
            {
                BackCache[0].Image.Dispose();
                BackCache.RemoveAt(0);
            }
        }
        var mode = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(bmp, r.X, r.Y, r.Width, r.Height);
        g.InterpolationMode = mode;
    }

    /// <summary>
    /// Paints what lies behind <paramref name="c"/> (window background and the group frames it sits in),
    /// in <paramref name="c"/>'s own coordinates. Used instead of WinForms transparency, which can leave
    /// old pixels in the corners of the rounded controls.
    /// </summary>
    public static void PaintBehind(Control c, Graphics g)
    {
        var form = c.FindForm();
        if (form is null || !c.IsHandleCreated)
        {
            g.Clear(Back1);
            return;
        }
        var state = g.Save();
        var at = form.PointToClient(c.PointToScreen(Point.Empty));
        g.TranslateTransform(-at.X, -at.Y);
        PaintBackground(g, form.ClientRectangle);
        var groups = new List<FireGroup>();
        for (var p = c.Parent; p is not null && p != form; p = p.Parent)
            if (p is FireGroup fg) groups.Insert(0, fg);
        foreach (var fg in groups)
        {
            var o = form.PointToClient(fg.PointToScreen(Point.Empty));
            var s = g.Save();
            g.TranslateTransform(o.X, o.Y);
            fg.PaintFrame(g);
            g.Restore(s);
        }
        g.Restore(state);
    }

    private static void RenderBackground(Graphics g, Rectangle r)
    {
        using (var lg = new LinearGradientBrush(r, Back1, Back2, LinearGradientMode.Vertical))
            g.FillRectangle(lg, r);

        var glow = new RectangleF(r.Width * -0.15f, r.Height * 0.35f, r.Width * 1.3f, r.Height * 0.95f);
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(glow);
            using var pg = new PathGradientBrush(path)
            {
                CenterColor = Color.FromArgb(70, 150, 220, 10),
                SurroundColors = [Color.FromArgb(0, 100, 160, 0)],
                CenterPoint = new PointF(glow.X + glow.Width / 2, glow.Y + glow.Height * 0.55f),
            };
            g.FillPath(pg, path);
        }

        using var stripe = new Pen(Color.FromArgb(9, 200, 255, 120), 6);
        for (int x = -r.Height; x < r.Width; x += 22)
            g.DrawLine(stripe, x, r.Bottom, x + r.Height, r.Top);
    }

    /// <summary>Round badge: silver disc with a black ring and a big black X with a lime glow.</summary>
    public static void PaintEmblem(Graphics g, RectangleF r)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = Math.Min(r.Width, r.Height);
        var c = new PointF(r.X + r.Width / 2, r.Y + r.Height / 2);
        float rad = s / 2 - s * 0.06f;
        RectangleF Circle(float radius) => new(c.X - radius, c.Y - radius, radius * 2, radius * 2);

        // lime glow around the badge
        for (int i = 4; i >= 1; i--)
        {
            using var glow = new Pen(Color.FromArgb(34, Accent), s * 0.03f * i);
            g.DrawEllipse(glow, Circle(rad));
        }

        // silver disc, lighter at the top left
        using (var disc = new GraphicsPath())
        {
            disc.AddEllipse(Circle(rad));
            using var pg = new PathGradientBrush(disc)
            {
                CenterColor = Color.FromArgb(250, 252, 246),
                SurroundColors = [Color.FromArgb(150, 156, 146)],
                CenterPoint = new PointF(c.X - rad * 0.35f, c.Y - rad * 0.4f),
            };
            g.FillPath(pg, disc);
        }
        using (var ring = new Pen(Color.FromArgb(16, 18, 14), s * 0.055f))
            g.DrawEllipse(ring, Circle(rad));
        using (var inner = new Pen(Color.FromArgb(120, Accent), s * 0.012f))
            g.DrawEllipse(inner, Circle(rad - s * 0.035f));

        // the X: a heavy serif letter, black with a lime glow
        using var family = FontFamily.Families.Any(f => f.Name == "Georgia")
            ? new FontFamily("Georgia")
            : new FontFamily(GenericFontFamilies.Serif);
        using var x = new GraphicsPath();
        x.AddString("X", family, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
        var b = x.GetBounds();
        float scale = rad * 1.22f / Math.Max(b.Width, b.Height);
        using (var m = new Matrix())
        {
            m.Translate(c.X, c.Y);
            m.Shear(-0.08f, 0);
            m.Scale(scale, scale);
            m.Translate(-(b.X + b.Width / 2), -(b.Y + b.Height / 2));
            x.Transform(m);
        }
        for (int i = 4; i >= 1; i--)
        {
            using var glow = new Pen(Color.FromArgb(60, AccentBright), s * 0.025f * i) { LineJoin = LineJoin.Round };
            g.DrawPath(glow, x);
        }
        using (var fill = new SolidBrush(Color.FromArgb(10, 10, 8)))
            g.FillPath(fill, x);
    }

    private static Icon? _appIcon;

    /// <summary>
    /// The badge as a window icon: XplorerLink.ico (also the exe icon), with all sizes so the
    /// title bar and taskbar each get a sharp one; drawn here if the resource is missing.
    /// </summary>
    public static Icon EmblemIcon()
    {
        if (_appIcon is null)
        {
            using var s = typeof(Theme).Assembly.GetManifestResourceStream("XplorerLink.ico");
            if (s is not null) _appIcon = new Icon(s);
        }
        if (_appIcon is not null) return _appIcon;
        using var bmp = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            PaintEmblem(g, new RectangleF(0, 0, 64, 64));
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    /// <summary>Big title: lime letters with a black outline and a green glow.</summary>
    /// <param name="emblemX">draw the round badge in front of the text as its "X"</param>
    public static void PaintTitle(Graphics g, string text, RectangleF r, float size, bool emblemX = false)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var family = FontFamily.Families.Any(f => f.Name == "Arial Black")
            ? new FontFamily("Arial Black")
            : new FontFamily(GenericFontFamilies.SansSerif);
        using var path = new GraphicsPath();
        path.AddString(text, family, (int)FontStyle.Regular, size, PointF.Empty, StringFormat.GenericTypographic);
        var tb = path.GetBounds();

        // badge a bit taller than the capitals, then the text; the group is centred
        float badge = emblemX ? tb.Height * 2.2f : 0;
        float gap = emblemX ? tb.Height * 0.08f : 0;
        float total = badge + gap + tb.Width;
        float left = r.X + (r.Width - total) / 2;
        float midY = r.Y + r.Height / 2;
        using (var m = new Matrix())
        {
            m.Translate(left + badge + gap - tb.X, midY - tb.Height / 2 - tb.Y);
            path.Transform(m);
        }
        if (emblemX)
            PaintEmblem(g, new RectangleF(left, midY - badge / 2, badge, badge));

        for (int w = 20; w >= 8; w -= 4)
        {
            using var pen = new Pen(Color.FromArgb(26, 170, 240, 20), w) { LineJoin = LineJoin.Round };
            g.DrawPath(pen, path);
        }
        using (var outline = new Pen(Color.Black, 5) { LineJoin = LineJoin.Round })
            g.DrawPath(outline, path);

        var b = path.GetBounds();
        using (var fill = new LinearGradientBrush(new RectangleF(b.X, b.Y - 1, b.Width, b.Height + 2),
                   Color.White, Color.Green, LinearGradientMode.Vertical))
        {
            fill.InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(236, 255, 150), AccentBright, Accent, Color.FromArgb(110, 160, 0)],
                Positions = [0f, 0.3f, 0.65f, 1f],
            };
            g.FillPath(fill, path);
        }
    }
}

/// <summary>Bevelled push button, black with a lime edge.</summary>
internal sealed class FireButton : Button
{
    private bool _hover, _down;

    public FireButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        ForeColor = Theme.Text;
        Font = new Font("Segoe UI Semibold", 9f);
        Size = new Size(110, 28);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        base.OnEnabledChanged(e);
        SyncHover();
    }

    // a dialog opened by the click swallows MouseLeave: check where the mouse really is
    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        SyncHover();
    }

    private bool MouseIsOver =>
        IsHandleCreated && Visible && ClientRectangle.Contains(PointToClient(MousePosition));

    private void SyncHover()
    {
        _hover = Enabled && MouseIsOver;
        _down = false;
        Invalidate();
    }

    // ButtonBase sets ControlStyles.Opaque, so WinForms never paints its background:
    // without this the rounded corners keep old pixels.
    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBehind(this, e.Graphics);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.PaintBehind(this, g);
        bool _hover = this._hover && MouseIsOver;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(1, 1, Width - 3, Height - 3);
        using var path = Theme.Rounded(r, 5);

        Color top, bottom, border, text = ForeColor;
        if (!Enabled)
        {
            top = Color.FromArgb(18, 22, 16); bottom = Color.FromArgb(8, 10, 6); border = Color.FromArgb(44, 56, 30);
            text = Theme.TextDim;
        }
        else if (_down)
        {
            top = Theme.AccentBright; bottom = Theme.Accent; border = Theme.AccentBright;
            text = Color.Black;
        }
        else
        {
            top = _hover ? Color.FromArgb(52, 74, 12) : Color.FromArgb(34, 42, 26);
            bottom = _hover ? Color.FromArgb(14, 22, 4) : Color.FromArgb(6, 8, 4);
            border = _hover ? Theme.AccentBright : Theme.Accent;
        }
        using (var lg = new LinearGradientBrush(r, top, bottom, LinearGradientMode.Vertical))
            g.FillPath(lg, path);
        if (Enabled && _hover && !_down)
        {
            using var glow = new Pen(Color.FromArgb(70, 190, 255, 40), 4);
            g.DrawPath(glow, path);
        }
        using (var pen = new Pen(border, 1.4f))
            g.DrawPath(pen, path);
        using (var hi = new Pen(Color.FromArgb(Enabled ? 60 : 18, 255, 255, 255)))
            g.DrawLine(hi, r.X + 5, r.Y + 1.5f, r.Right - 5, r.Y + 1.5f);

        TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

/// <summary>Group frame with a title, on a see-through black panel.</summary>
internal sealed class FireGroup : Panel
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title { get; set; } = "";

    public FireGroup()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
    }

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBehind(this, e.Graphics);

    protected override void OnPaint(PaintEventArgs e) => PaintFrame(e.Graphics);

    /// <summary>The frame, fill and title (also drawn behind the controls in the group).</summary>
    public void PaintFrame(Graphics g)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(1, 8, Width - 3, Height - 10);
        using var path = Theme.Rounded(r, 8);
        using (var fill = new SolidBrush(Theme.Panel)) g.FillPath(fill, path);
        using (var pen = new Pen(Color.FromArgb(190, Theme.Accent), 1.2f)) g.DrawPath(pen, path);

        using var font = new Font("Segoe UI Semibold", 9f);
        var size = TextRenderer.MeasureText(Title, font);
        var tr = new Rectangle(12, 0, size.Width + 6, size.Height);
        using (var tb = new SolidBrush(Theme.Back1)) g.FillRectangle(tb, tr);
        TextRenderer.DrawText(g, Title, font, tr, Theme.Accent, TextFormatFlags.HorizontalCenter);
        g.SmoothingMode = smoothing;
    }
}

/// <summary>Thin progress bar in lime green.</summary>
internal sealed class FireProgress : Control
{
    private int _value, _max = 1;

    public FireProgress()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw, true);
        Height = 12;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum { get => _max; set { _max = Math.Max(1, value); Invalidate(); } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value { get => _value; set { _value = Math.Clamp(value, 0, _max); Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Back1);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.Rounded(r, Height / 2f - 1);
        using (var b = new SolidBrush(Theme.Field)) g.FillPath(b, path);
        if (_value > 0)
        {
            var w = r.Width * _value / _max;
            var fr = new RectangleF(r.X, r.Y, Math.Max(w, Height), r.Height);
            using var fp = Theme.Rounded(fr, Height / 2f - 1);
            using var lg = new LinearGradientBrush(r, Theme.AccentDark, Theme.AccentBright, LinearGradientMode.Horizontal);
            g.FillPath(lg, fp);
        }
        using var pen = new Pen(Color.FromArgb(170, Theme.Accent));
        g.DrawPath(pen, path);
    }
}
