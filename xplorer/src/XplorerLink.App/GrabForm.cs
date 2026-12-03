using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace XplorerLink.App;

/// <summary>
/// "Grab": read the PS1 video memory (5713h, as X-Link 95), show it, step the game frame by frame
/// (Freeze Frame, as the DOS X-Link) and save the picture or a part of it as PNG or BMP.
/// On firmware 1.x-3.x Grab uses the DOS X-Link 1.091 screen grab (5750h, Xplorer menu only): the cartridge sends the screen as a PCX file.
/// The last grab is kept in %APPDATA%\XplorerLink\grabs (last_vram.bin or last_grab.pcx), so the window also works offline.
/// </summary>
internal sealed class GrabForm : Form
{
    private readonly MainForm _main;
    private readonly FireButton _grabButton = new() { Text = "Grab", Width = 90 };
    private readonly FireButton _stepButton = new() { Text = "Step frame", Width = 100 };
    private readonly NumericUpDown _delayBox = new()
    {
        Minimum = 1, Maximum = 1000, Value = 20, Width = 60, BackColor = Theme.Field, ForeColor = Theme.Accent,
        BorderStyle = BorderStyle.FixedSingle,
    };
    private readonly ComboBox _modeBox = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, FlatStyle = FlatStyle.Flat,
        BackColor = Theme.Field, ForeColor = Theme.Text,
    };
    private readonly ComboBox _areaBox = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, FlatStyle = FlatStyle.Flat,
        BackColor = Theme.Field, ForeColor = Theme.Text,
    };
    private readonly CheckBox _lowerBox = new() { Text = "Lower buffer", AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };
    private static readonly Size[] Areas = [Size.Empty, new(256, 240), new(320, 240), new(368, 240), new(512, 240), new(640, 240), new(640, 480)];
    private readonly CheckBox _swapBox = new() { Text = "Swap R/B", AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };
    private readonly CheckBox _zoomBox = new() { Text = "2x", AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };
    private readonly FireButton _saveButton = new() { Text = "Save...", Width = 90, Enabled = false };
    private readonly Panel _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Field };
    private readonly PictureBox _picture = new() { SizeMode = PictureBoxSizeMode.StretchImage, Location = Point.Empty };
    private readonly Label _info = new() { Dock = DockStyle.Bottom, Height = 22, ForeColor = Theme.TextDim, BackColor = Color.Transparent, Padding = new Padding(10, 4, 0, 0) };
    private readonly ToolTip _tips = new();

    private byte[]? _vram;
    private byte[]? _pcx;                         // a 5750h grab; when set it is shown instead of _vram
    private DateTime _grabbed;
    private Bitmap? _bitmap;
    private Rectangle _selection;                 // in image pixels; empty = whole image
    private Point? _dragStart;

    private static string GrabDir => Path.Combine(Settings.Dir, "grabs");
    private static string LastFile => Path.Combine(GrabDir, "last_vram.bin");
    private static string LastPcxFile => Path.Combine(GrabDir, "last_grab.pcx");

    public GrabForm(MainForm main)
    {
        _main = main;
        Text = "Grab";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(1060, 640);
        MinimumSize = new Size(640, 320);
        Font = new Font("Segoe UI", 9f);
        ForeColor = Theme.Text;
        BackColor = Theme.Back1;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.CenterParent;

        _modeBox.Items.AddRange(["15 bit (normal)", "24 bit (FMV)"]);
        _modeBox.SelectedIndex = 0;
        _areaBox.Items.AddRange(["Whole video memory", "Screen 256 x 240", "Screen 320 x 240", "Screen 368 x 240",
            "Screen 512 x 240", "Screen 640 x 240", "Screen 640 x 480"]);
        _areaBox.SelectedIndex = 2;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 8, 8, 0), BackColor = Color.Transparent, WrapContents = false };
        bar.Controls.AddRange([_grabButton, _stepButton, Lbl("Delay ms"), _delayBox, _modeBox, _areaBox, _lowerBox, _swapBox, _zoomBox, _saveButton]);
        foreach (Control c in bar.Controls) c.Margin = new Padding(3, c is Label or CheckBox ? 6 : 2, 3, 0);
        _modeBox.Margin = new Padding(16, 2, 3, 0);

        _tips.SetToolTip(_grabButton, "Firmware 1.x-3.x (as the DOS X-Link): freeze the game on the frame you want (Step frame), " +
            "press RESET on the PS1, then click Grab in the Xplorer menu; the cartridge sends the screen as a PCX picture. " +
            "Firmware 4.x (as X-Link 95): reads the video memory in the game or the menu. Takes a few minutes.");
        _tips.SetToolTip(_stepButton, "Freeze Frame: the first click freezes the game, every next click lets it run for the delay and freezes it again");
        _tips.SetToolTip(_delayBox, "How long the game runs per step (one frame is about 17 ms NTSC, 20 ms PAL)");
        _tips.SetToolTip(_modeBox, "Most games use 15 bit; movies (FMV) are often 24 bit");
        _tips.SetToolTip(_areaBox, "Show and save only the screen picture: the part at the top left of the video memory. " +
            "Most games use 320 x 240; choose Whole video memory to see textures and everything else");
        _tips.SetToolTip(_lowerBox, "Games draw two pictures (double buffer): the second one is 240 lines lower");
        _tips.SetToolTip(_swapBox, "Exchange red and blue, for a movie whose colours look wrong");
        _tips.SetToolTip(_saveButton, "Save the selection (drag with the mouse), or the whole picture, as PNG or BMP");

        _scroll.Controls.Add(_picture);
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 0), BackColor = Color.Transparent };
        body.Controls.Add(_scroll);
        Controls.Add(body);
        Controls.Add(_info);
        Controls.Add(bar);

        _grabButton.Click += async (_, _) =>
        {
            // 1.x-3.x: only the DOS X-Link grab (5750h) works; 5713h / 5714h are "new" (4.x) commands:
            // 2.008 does not answer 5714h and hangs, 2.19 PRO sends no data for 5713h.
            if (XplorerRom.MajorRelease(_main.CartRelease) is > 0 and < 4) await GrabPcxAsync();
            else await GrabVramAsync();
        };
        _stepButton.Click += async (_, _) => await StepAsync();
        _saveButton.Click += (_, _) => Save();
        _modeBox.SelectedIndexChanged += (_, _) => Render(keepSelection: false);
        _swapBox.CheckedChanged += (_, _) => Render(keepSelection: true);
        _areaBox.SelectedIndexChanged += (_, _) => Render(keepSelection: false);
        _lowerBox.CheckedChanged += (_, _) => Render(keepSelection: false);
        _zoomBox.CheckedChanged += (_, _) => Render(keepSelection: true);
        _picture.MouseDown += PictureMouseDown;
        _picture.MouseMove += PictureMouseMove;
        _picture.MouseUp += (_, _) => { _dragStart = null; ShowInfo(); };
        _picture.Paint += PaintSelection;
        _main.BusyChanged += SyncButtons;
        FormClosed += (_, _) =>
        {
            _main.BusyChanged -= SyncButtons;
            _picture.Image = null;
            _bitmap?.Dispose();
        };

        LoadLast();
        SyncButtons();
    }

    private static Label Lbl(string text) => new() { Text = text, AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackground(e.Graphics, ClientRectangle);

    private void SyncButtons()
    {
        _grabButton.Enabled = _main.Connected && !_main.Busy;
        _stepButton.Enabled = _main.Connected && !_main.Busy;
        _saveButton.Enabled = _bitmap is not null && !_main.Busy;
    }

    private void LoadLast()
    {
        try
        {
            if (File.Exists(LastPcxFile) && (!File.Exists(LastFile) || File.GetLastWriteTime(LastPcxFile) > File.GetLastWriteTime(LastFile)))
            {
                _pcx = File.ReadAllBytes(LastPcxFile);
                _grabbed = File.GetLastWriteTime(LastPcxFile);
                Render(keepSelection: false);
                return;
            }
            if (!File.Exists(LastFile)) { ShowInfo(); return; }
            var data = File.ReadAllBytes(LastFile);
            if (data.Length != PsxVram.RowBytes * XplorerClient.VramHeight) { ShowInfo(); return; }
            _vram = data;
            _grabbed = File.GetLastWriteTime(LastFile);
            Render(keepSelection: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowInfo();
        }
    }

    private async Task GrabVramAsync()
    {
        bool paused = _main.Paused;
        await _main.RunAsync("Grabbing the video memory", (c, p, ct) =>
        {
            var state = c.GetState(ct);
            AppLog.Write($"Grab: state {state}, paused {paused}");
            if (state == CartState.Unknown)
                throw new XplorerException("The cartridge did not say whether it is in the menu or in a game. Try Get State, then grab again.");
            // in a game: freeze it during the grab, unless it was paused already (then it stays paused)
            bool freeze = state == CartState.Game && !paused;
            if (freeze)
            {
                c.Freeze();
                Thread.Sleep(100);                 // X-Link 95 freezes well before the grab starts
                AppLog.Write("Grab: frozen");
            }
            byte[] vram;
            try
            {
                vram = c.GetVram(p, ct, AppLog.Write);
            }
            finally
            {
                if (freeze) c.Unfreeze();
            }
            return () =>
            {
                _vram = vram;
                _pcx = null;
                _grabbed = DateTime.Now;
                try
                {
                    Directory.CreateDirectory(GrabDir);
                    File.WriteAllBytes(LastFile, vram);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    AppLog.Write($"Grab: could not keep {LastFile}: {e.Message}");
                }
                Render(keepSelection: true);
                _main.SetStatus($"Video memory grabbed ({(state == CartState.Game ? "game" : "menu")}). Drag over the picture to select a part, then Save.");
            };
        }, PsxVram.RowBytes * XplorerClient.VramHeight);
        SyncButtons();
    }

    private async Task GrabPcxAsync()
    {
        const int expected = 1 + 512 * 3;          // packets: header, then a row per plane (as 2.19 PRO sends it)
        await _main.RunAsync("Screen grab (5750h)", (c, p, ct) =>
        {
            var state = c.GetState(ct);
            AppLog.Write($"Grab PCX: state {state}");
            if (state != CartState.Menu)
                throw new XplorerException("With this cartridge Grab only works in the Xplorer menu. Freeze the game on the frame you want " +
                    "(Step frame), press RESET on the PS1 (the picture stays in the video memory), then click Grab.");
            var progress = new Progress<int>(n => p.Report(Math.Min(n, expected)));
            var pcx = c.GrabPcx(progress, AppLog.Write);
            if (pcx.Length == 0) throw new XplorerException("The cartridge ended the screen grab without picture data.");
            Pcx.ToArgb(pcx, out int w, out int h);  // check that it can be shown before replacing the last grab
            AppLog.Write($"Grab PCX: {pcx.Length} bytes, {w} x {h}");
            return () =>
            {
                _pcx = pcx;
                _grabbed = DateTime.Now;
                try
                {
                    Directory.CreateDirectory(GrabDir);
                    File.WriteAllBytes(LastPcxFile, pcx);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    AppLog.Write($"Grab: could not keep {LastPcxFile}: {e.Message}");
                }
                Render(keepSelection: false);
                _main.SetStatus($"Screen grabbed ({w} x {h}). Drag over the picture to select a part, then Save.");
            };
        }, expected);
        SyncButtons();
    }

    private async Task StepAsync()
    {
        bool paused = _main.Paused;
        int delay = (int)_delayBox.Value;
        await _main.RunAsync(paused ? "Stepping one frame" : "Freezing", (c, _, ct) =>
        {
            if (c.GetState(ct) != CartState.Game)
                throw new XplorerException("Freeze Frame only works in a game.");
            if (paused)
            {
                c.Unfreeze();
                Thread.Sleep(delay);
            }
            c.Freeze();
            return () =>
            {
                _main.SetPaused(true);
                _main.SetStatus(paused
                    ? $"Stepped {delay} ms and frozen again. Grab to see this frame; untick Pause PSX to continue the game."
                    : "Game frozen. Step frame lets it run a little; Grab reads this frame.");
            };
        });
        SyncButtons();
    }

    private void Render(bool keepSelection)
    {
        _modeBox.Enabled = _swapBox.Enabled = _pcx is null;   // a PCX grab already holds the colours
        int[] px;
        int w, h;
        if (_pcx is not null)
        {
            try { px = Pcx.ToArgb(_pcx, out w, out h); }
            catch (InvalidDataException) { _pcx = null; ShowInfo(); return; }
        }
        else if (_vram is not null)
            px = PsxVram.ToArgb(_vram, _modeBox.SelectedIndex == 1, _swapBox.Checked, out w, out h);
        else { ShowInfo(); return; }
        // the screen area: the top left of the video memory (or 240 lines lower for the second buffer)
        var area = new Rectangle(0, 0, w, h);
        var size = Areas[Math.Max(0, _areaBox.SelectedIndex)];
        _lowerBox.Enabled = size.Height == 240;
        if (!size.IsEmpty)
        {
            int top = _lowerBox.Checked && size.Height == 240 ? 240 : 0;
            area = Rectangle.Intersect(area, new Rectangle(0, top, size.Width, size.Height));
        }
        int fullW = w;
        w = area.Width; h = area.Height;
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var lockData = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy(px, (area.Y + y) * fullW + area.X, lockData.Scan0 + y * lockData.Stride, w);
        }
        finally
        {
            bmp.UnlockBits(lockData);
        }
        _picture.Image = bmp;
        _bitmap?.Dispose();
        _bitmap = bmp;
        int zoom = _zoomBox.Checked ? 2 : 1;
        _picture.Size = new Size(w * zoom, h * zoom);
        if (!keepSelection || !new Rectangle(0, 0, w, h).Contains(_selection)) _selection = Rectangle.Empty;
        _picture.Invalidate();
        ShowInfo();
        SyncButtons();
    }

    private int Zoom => _zoomBox.Checked ? 2 : 1;

    private Point ToImage(Point p)
    {
        if (_bitmap is null) return Point.Empty;
        return new Point(Math.Clamp(p.X / Zoom, 0, _bitmap.Width), Math.Clamp(p.Y / Zoom, 0, _bitmap.Height));
    }

    private void PictureMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _bitmap is null) return;
        _dragStart = ToImage(e.Location);
        _selection = Rectangle.Empty;
        _picture.Invalidate();
        ShowInfo();
    }

    private void PictureMouseMove(object? sender, MouseEventArgs e)
    {
        if (_dragStart is not { } s || _bitmap is null) return;
        var p = ToImage(e.Location);
        _selection = Rectangle.FromLTRB(Math.Min(s.X, p.X), Math.Min(s.Y, p.Y), Math.Max(s.X, p.X), Math.Max(s.Y, p.Y));
        _picture.Invalidate();
        ShowInfo();
    }

    private void PaintSelection(object? sender, PaintEventArgs e)
    {
        if (_selection.Width < 2 || _selection.Height < 2) return;
        var r = new Rectangle(_selection.X * Zoom, _selection.Y * Zoom, _selection.Width * Zoom - 1, _selection.Height * Zoom - 1);
        using var pen = new Pen(Theme.AccentBright, 1) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
        e.Graphics.DrawRectangle(pen, r);
    }

    private bool HasSelection => _selection.Width >= 2 && _selection.Height >= 2;

    private void ShowInfo()
    {
        if (_vram is null && _pcx is null)
        {
            _info.Text = "No grab yet. Connect, start a game (or stay in the Xplorer menu) and click Grab (firmware 1.x-3.x: in the Xplorer menu, after RESET).";
            return;
        }
        string sel = HasSelection
            ? $"selection {_selection.X},{_selection.Y}  {_selection.Width} x {_selection.Height}"
            : "no selection: Save takes the whole picture (drag to select a part)";
        _info.Text = $"{(_pcx is not null ? "Screen grab (PCX)" : "Video memory")} grabbed {_grabbed:d MMM HH:mm:ss}   ·   {(_bitmap is { } b ? $"{b.Width} x {b.Height}" : "")}   ·   {sel}";
    }

    private void Save()
    {
        if (_bitmap is null) return;
        Directory.CreateDirectory(GrabDir);
        using var dlg = new SaveFileDialog
        {
            Filter = "PNG picture (*.png)|*.png|BMP picture (*.bmp)|*.bmp",
            FileName = $"grab_{_grabbed:yyyyMMdd_HHmmss}.png",
            InitialDirectory = GrabDir,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var area = HasSelection ? _selection : new Rectangle(0, 0, _bitmap.Width, _bitmap.Height);
        try
        {
            using var part = _bitmap.Clone(area, PixelFormat.Format24bppRgb);
            part.Save(dlg.FileName, dlg.FilterIndex == 2 ? ImageFormat.Bmp : ImageFormat.Png);
            _main.SetStatus($"Saved {area.Width} x {area.Height} to {dlg.FileName}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show(this, $"Could not save the picture: {e.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
