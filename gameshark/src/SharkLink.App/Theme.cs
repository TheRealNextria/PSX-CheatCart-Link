using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SharkLink.App;

/// <summary>
/// GameShark look: deep navy with steel and sky blue and chrome, a glowing title, chunky bevelled
/// buttons. Everything is drawn in code.
/// </summary>
internal static class Theme
{
    public static readonly Color Back1 = Color.FromArgb(4, 7, 16);
    public static readonly Color Back2 = Color.FromArgb(10, 30, 60);
    public static readonly Color Accent = Color.FromArgb(84, 160, 222);        // GameShark sky blue
    public static readonly Color AccentBright = Color.FromArgb(176, 220, 246);
    public static readonly Color AccentDark = Color.FromArgb(22, 62, 112);
    public static readonly Color Ocean = Color.FromArgb(40, 132, 230);         // the water around the shark
    public static readonly Color Text = Color.FromArgb(230, 236, 246);
    public static readonly Color TextDim = Color.FromArgb(108, 120, 142);
    public static readonly Color Panel = Color.FromArgb(170, 3, 6, 14);
    public static readonly Color Field = Color.FromArgb(7, 12, 24);
    public static readonly Color HeaderBack = Color.FromArgb(14, 26, 48);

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

    /// <summary>Background: dark blue gradient, a blue glow like deep water, faint diagonal stripes.</summary>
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
                CenterColor = Color.FromArgb(80, 20, 110, 220),
                SurroundColors = [Color.FromArgb(0, 10, 60, 140)],
                CenterPoint = new PointF(glow.X + glow.Width / 2, glow.Y + glow.Height * 0.55f),
            };
            g.FillPath(pg, path);
        }

        using var stripe = new Pen(Color.FromArgb(9, 120, 190, 255), 6);
        for (int x = -r.Height; x < r.Width; x += 22)
            g.DrawLine(stripe, x, r.Bottom, x + r.Height, r.Top);
    }

    /// <summary>
    /// Badge: a tilted chrome oval with a light-blue inside and a silver shark swimming across it,
    /// leaving the oval at the nose and the tail.
    /// </summary>
    public static void PaintEmblem(Graphics g, RectangleF r)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = Math.Min(r.Width, r.Height);
        var c = new PointF(r.X + r.Width / 2, r.Y + r.Height / 2);
        var state = g.Save();
        g.TranslateTransform(c.X, c.Y);
        g.RotateTransform(-14f);

        float w = s * 0.40f, h = s * 0.27f;                  // half axes of the oval
        var outer = new RectangleF(-w, -h, w * 2, h * 2);
        var inner = RectangleF.Inflate(outer, -s * 0.07f, -s * 0.07f);

        // soft blue glow
        for (int i = 3; i >= 1; i--)
        {
            using var glow = new Pen(Color.FromArgb(30, Ocean), s * 0.025f * i);
            g.DrawEllipse(glow, outer);
        }

        // chrome ring
        using (var ring = new LinearGradientBrush(outer, Color.White, Color.Gray, LinearGradientMode.Vertical))
        {
            ring.InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(250, 252, 255), Color.FromArgb(168, 178, 192), Color.FromArgb(236, 240, 246),
                    Color.FromArgb(96, 106, 122), Color.FromArgb(200, 208, 218)],
                Positions = [0f, 0.35f, 0.5f, 0.8f, 1f],
            };
            g.FillEllipse(ring, outer);
        }
        using (var dark = new Pen(Color.FromArgb(28, 36, 52), s * 0.012f))
            g.DrawEllipse(dark, outer);

        // light-blue inside: dark at the bottom like deep water
        using (var water = new LinearGradientBrush(inner, Color.White, Color.Blue, LinearGradientMode.Vertical))
        {
            water.InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(222, 240, 252), Color.FromArgb(132, 198, 238), Color.FromArgb(32, 74, 146),
                    Color.FromArgb(12, 30, 74)],
                Positions = [0f, 0.42f, 0.72f, 1f],
            };
            g.FillEllipse(water, inner);
        }
        using (var edge = new Pen(Color.FromArgb(40, 70, 110), s * 0.01f))
            g.DrawEllipse(edge, inner);

        // the shark: angular, facing right with an open mouth, nose and fins leaving the oval
        PointF P(float x, float y) => new(x * w, y * w);
        PointF[] body =
        [
            P(1.14f, -0.22f),                                   // snout
            P(1.00f, -0.32f), P(0.78f, -0.38f), P(0.50f, -0.41f),
            P(0.28f, -0.40f),                                   // dorsal fin, front
            P(0.10f, -0.62f), P(-0.10f, -0.84f),
            P(-0.24f, -0.96f),                                  // dorsal fin tip, swept back
            P(-0.16f, -0.70f), P(-0.08f, -0.44f),
            P(-0.06f, -0.37f),                                  // dorsal fin, back
            P(-0.40f, -0.28f), P(-0.70f, -0.18f),
            P(-0.86f, -0.12f),                                  // tail root
            P(-1.02f, -0.40f),                                  // upper tail tip
            P(-0.96f, -0.06f),                                  // notch
            P(-1.00f, 0.16f),                                   // lower tail tip
            P(-0.84f, 0.02f), P(-0.55f, 0.08f),
            P(-0.20f, 0.14f),                                   // pectoral fin, back
            P(-0.42f, 0.46f),                                   // pectoral fin tip
            P(0.00f, 0.24f),
            P(0.20f, 0.18f),                                    // pectoral fin, front
            P(0.50f, 0.14f), P(0.74f, 0.08f),
            P(0.94f, -0.02f),                                   // lower jaw tip
            P(0.70f, -0.10f),                                   // corner of the mouth
            P(1.02f, -0.16f),                                   // upper lip
        ];
        using var shark = new GraphicsPath();
        shark.AddPolygon(body);
        using (var shadow = new SolidBrush(Color.FromArgb(80, 0, 16, 44)))
        {
            var t = g.Save();
            g.TranslateTransform(s * 0.014f, s * 0.022f);
            g.FillPath(shadow, shark);
            g.Restore(t);
        }

        // open mouth with teeth (drawn first: the body leaves a notch there)
        var ink = Color.FromArgb(16, 24, 44);
        using (var mouth = new SolidBrush(Color.FromArgb(40, 12, 24)))
            g.FillPolygon(mouth, [P(0.96f, -0.01f), P(0.66f, -0.10f), P(1.04f, -0.17f)]);
        using (var tooth = new SolidBrush(Color.White))
        {
            for (int i = 0; i < 4; i++)
            {
                float x = 0.98f - i * 0.07f, y = -0.155f + i * 0.013f;
                g.FillPolygon(tooth, [P(x, y), P(x - 0.05f, y + 0.012f), P(x - 0.03f, y + 0.06f)]);
            }
            for (int i = 0; i < 3; i++)
            {
                float x = 0.92f - i * 0.07f, y = -0.025f - i * 0.02f;
                g.FillPolygon(tooth, [P(x, y), P(x - 0.05f, y - 0.015f), P(x - 0.035f, y - 0.06f)]);
            }
        }

        // silver body: bright on top, steel grey below the countershading line
        var sb = shark.GetBounds();
        using (var silver = new LinearGradientBrush(sb, Color.White, Color.Gray, LinearGradientMode.Vertical))
        {
            silver.InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(206, 214, 226), Color.FromArgb(255, 255, 255), Color.FromArgb(226, 234, 244),
                    Color.FromArgb(196, 206, 220)],
                Positions = [0f, 0.4f, 0.62f, 1f],
            };
            g.FillPath(silver, shark);
        }
        var clip = g.Save();
        g.SetClip(shark, CombineMode.Intersect);
        using (var belly = new LinearGradientBrush(new RectangleF(-w, -0.2f * w, 2 * w, 0.8f * w),
                   Color.FromArgb(132, 146, 166), Color.FromArgb(64, 76, 98), LinearGradientMode.Vertical))
            g.FillPolygon(belly, [P(1.2f, -0.17f), P(0.62f, -0.12f), P(-0.20f, -0.07f), P(-1.2f, -0.06f),
                P(-1.2f, 0.7f), P(1.2f, 0.7f)]);
        using (var fin = new SolidBrush(Color.FromArgb(60, 40, 56, 84)))                  // back edge of the dorsal fin
            g.FillPolygon(fin, [P(-0.24f, -0.96f), P(-0.02f, -0.60f), P(-0.06f, -0.37f), P(-0.20f, -0.36f)]);
        using (var shine = new Pen(Color.FromArgb(200, 255, 255, 255), s * 0.012f))
            g.DrawLines(shine, [P(0.96f, -0.27f), P(0.70f, -0.33f), P(0.30f, -0.34f)]);
        g.Restore(clip);
        using (var outline = new Pen(ink, s * 0.016f) { LineJoin = LineJoin.MiterClipped, MiterLimit = 3f })
            g.DrawPath(outline, shark);

        // slanted eye and gill slits
        using (var eye = new SolidBrush(ink))
            g.FillPolygon(eye, [P(0.74f, -0.24f), P(0.88f, -0.29f), P(0.84f, -0.22f)]);
        using (var gill = new Pen(Color.FromArgb(150, 24, 32, 52), s * 0.009f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            for (int i = 0; i < 3; i++)
            {
                float x = 0.50f - i * 0.07f;
                g.DrawLine(gill, P(x, -0.20f), P(x - 0.04f, 0.04f));
            }

        g.Restore(state);
    }

    private static Icon? _appIcon;

    /// <summary>
    /// The badge as a window icon: SharkLink.ico (also the exe icon), with all sizes so the
    /// title bar and taskbar each get a sharp one; drawn here if the resource is missing.
    /// </summary>
    public static Icon EmblemIcon()
    {
        if (_appIcon is null)
        {
            using var s = typeof(Theme).Assembly.GetManifestResourceStream("SharkLink.ico");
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

    /// <summary>Big title: chrome-to-blue letters with a dark outline and a blue glow.</summary>
    /// <param name="emblemX">draw the round badge in front of the text</param>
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
            using var pen = new Pen(Color.FromArgb(26, 60, 150, 240), w) { LineJoin = LineJoin.Round };
            g.DrawPath(pen, path);
        }
        using (var outline = new Pen(Color.FromArgb(10, 22, 48), 5) { LineJoin = LineJoin.Round })
            g.DrawPath(outline, path);

        var b = path.GetBounds();
        using (var fill = new LinearGradientBrush(new RectangleF(b.X, b.Y - 1, b.Width, b.Height + 2),
                   Color.White, Color.Red, LinearGradientMode.Vertical))
        {
            fill.InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(250, 252, 255), Color.FromArgb(200, 214, 230), Color.FromArgb(70, 130, 200), Color.FromArgb(24, 60, 120)],
                Positions = [0f, 0.3f, 0.65f, 1f],
            };
            g.FillPath(fill, path);
        }
    }
}

/// <summary>Bevelled push button, dark blue with a sky-blue edge.</summary>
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
            top = Color.FromArgb(14, 18, 28); bottom = Color.FromArgb(6, 8, 14); border = Color.FromArgb(40, 48, 66);
            text = Theme.TextDim;
        }
        else if (_down)
        {
            top = Theme.AccentBright; bottom = Theme.Accent; border = Theme.AccentBright;
            text = Color.Black;
        }
        else
        {
            top = _hover ? Color.FromArgb(30, 70, 120) : Color.FromArgb(24, 36, 60);
            bottom = _hover ? Color.FromArgb(6, 20, 44) : Color.FromArgb(4, 8, 18);
            border = _hover ? Theme.AccentBright : Theme.Accent;
        }
        using (var lg = new LinearGradientBrush(r, top, bottom, LinearGradientMode.Vertical))
            g.FillPath(lg, path);
        if (Enabled && _hover && !_down)
        {
            using var glow = new Pen(Color.FromArgb(70, 120, 190, 255), 4);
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

/// <summary>Thin progress bar in sky blue.</summary>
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
