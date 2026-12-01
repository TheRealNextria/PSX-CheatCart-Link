using System.Diagnostics;
using System.Globalization;

namespace XplorerLink.App;

/// <summary>"Mem Edit": read console memory and show it as a hex dump.</summary>
internal sealed class MemoryForm : Form
{
    private readonly MainForm _main;
    private readonly TextBox _addrBox = Field("80010000", 100);
    private readonly TextBox _lenBox = Field("800", 80);
    private readonly ComboBox _modeBox = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 190, FlatStyle = FlatStyle.Flat,
        BackColor = Theme.Field, ForeColor = Theme.Text,
    };
    private readonly FireButton _readButton = new() { Text = "Read", Width = 90 };
    private readonly FireButton _saveButton = new() { Text = "Save...", Width = 90, Enabled = false };
    private readonly TextBox _hex = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
        Font = new Font("Consolas", 9.5f), BackColor = Theme.Field, ForeColor = Theme.Text,
        BorderStyle = BorderStyle.FixedSingle,
    };
    private readonly TextBox _writeBox = new()
    {
        Width = 300, BackColor = Theme.Field, ForeColor = Theme.Accent,
        BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 10f),
        PlaceholderText = "hex bytes, e.g. 63 00",
    };
    private readonly FireButton _writeButton = new() { Text = "Write", Width = 90 };
    private byte[]? _data;
    private uint _dataAddr;

    public MemoryForm(MainForm main)
    {
        _main = main;
        Text = "Mem Edit";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(720, 520);
        MinimumSize = new Size(600, 300);
        Font = new Font("Segoe UI", 9f);
        ForeColor = Theme.Text;
        BackColor = Theme.Back1;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.CenterParent;

        _modeBox.Items.AddRange(["GetMem (5747h, menu)", "TurboGetMem (5754h, game)"]);
        _modeBox.SelectedIndex = 0;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 8, 8, 0), BackColor = Color.Transparent, WrapContents = false };
        bar.Controls.AddRange([Lbl("Address"), _addrBox, Lbl("Length"), _lenBox, _modeBox, _readButton, _saveButton]);
        foreach (Control c in bar.Controls) c.Margin = new Padding(3, c is Label ? 6 : 2, 3, 0);

        var writeBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(8, 2, 8, 0), BackColor = Color.Transparent, WrapContents = false };
        writeBar.Controls.AddRange([Lbl("Write at Address"), _writeBox, _writeButton]);
        foreach (Control c in writeBar.Controls) c.Margin = new Padding(3, c is Label ? 6 : 2, 3, 0);

        _hex.Dock = DockStyle.Fill;
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 10), BackColor = Color.Transparent };
        body.Controls.Add(_hex);
        Controls.Add(body);
        Controls.Add(writeBar);
        Controls.Add(bar);

        _hex.Text = "Address and length are hex. GetMem works in the Xplorer menu;" + Environment.NewLine +
                    "TurboGetMem is the trainer's fast read and works in a game." + Environment.NewLine + Environment.NewLine +
                    "Write sends the hex bytes to the address with SetMem (5753h) and reads them back." + Environment.NewLine +
                    "PS1 values are little endian: 99 as a 16-bit value is 63 00.";

        _readButton.Click += async (_, _) => await ReadAsync();
        _writeButton.Click += async (_, _) => await WriteAsync();
        _saveButton.Click += (_, _) => Save();
        _main.BusyChanged += SyncButtons;
        FormClosed += (_, _) => _main.BusyChanged -= SyncButtons;
        SyncButtons();
    }

    private static TextBox Field(string text, int width) => new()
    {
        Text = text, Width = width, BackColor = Theme.Field, ForeColor = Theme.Accent,
        BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 10f),
    };

    private static Label Lbl(string text) => new() { Text = text, AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackground(e.Graphics, ClientRectangle);

    private void SyncButtons()
    {
        _readButton.Enabled = _main.Connected && !_main.Busy;
        _writeButton.Enabled = _main.Connected && !_main.Busy;
        _saveButton.Enabled = _data is not null && !_main.Busy;
    }

    private async Task ReadAsync()
    {
        if (!TryHex(_addrBox.Text, out uint addr) || !TryHex(_lenBox.Text, out uint len) || len == 0 || len > 0x1000000)
        {
            MessageBox.Show(this, "Enter a hex address and a hex length (1 .. 1000000h).", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        bool turbo = _modeBox.SelectedIndex == 1;
        await _main.RunAsync(turbo ? "Turbo reading" : "Reading", (c, p, ct) =>
        {
            var sw = Stopwatch.StartNew();
            var data = turbo ? c.TurboGetMem(addr, (int)len, p, ct) : c.GetMem(addr, (int)len, p, ct);
            var text = HexFormat.Format(data, addr, 256 * 1024);
            var secs = sw.Elapsed.TotalSeconds;
            return () =>
            {
                _data = data;
                _dataAddr = addr;
                _hex.Text = text;
                _main.SetStatus($"{data.Length} bytes in {secs:F1} s ({data.Length / Math.Max(0.001, secs) / 1024:F1} KB/s), checksum OK");
                SyncButtons();
            };
        }, (int)len);
    }

    private async Task WriteAsync()
    {
        var hex = _writeBox.Text.Replace(" ", "").Replace(",", "").Replace("-", "");
        if (!TryHex(_addrBox.Text, out uint addr) || hex.Length == 0 || hex.Length % 2 != 0 ||
            !hex.All(Uri.IsHexDigit) || hex.Length / 2 > 0x10000)
        {
            MessageBox.Show(this, "Enter a hex address above, and the bytes to write as hex pairs (e.g. 63 00).",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var data = Convert.FromHexString(hex);
        if (MessageBox.Show(this,
                $"Write {data.Length} byte(s) at {addr:X8}h?{Environment.NewLine}{Environment.NewLine}" +
                "A wrong address can make the game or the Xplorer menu hang (a reset fixes that; the cartridge flash is not touched).",
                "Write", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        bool turbo = _modeBox.SelectedIndex == 1;
        await _main.RunAsync("Writing", (c, p, ct) =>
        {
            var sw = Stopwatch.StartNew();
            c.SetMem(addr, data, p, ct);
            var ms = sw.ElapsedMilliseconds;
            // read back with the mode chosen for reading (GetMem in the menu, turbo in a game)
            var back = turbo ? c.TurboGetMem(addr, data.Length, null, ct) : c.GetMem(addr, data.Length, null, ct);
            bool same = back.AsSpan().SequenceEqual(data);
            var text = HexFormat.Format(back, addr, 4096);
            return () =>
            {
                _hex.Text = text;
                _main.SetStatus(same
                    ? $"Wrote {data.Length} bytes at {addr:X8} in {ms} ms, read back OK"
                    : $"Wrote {data.Length} bytes at {addr:X8} (reply OK), but the read-back differs: the game may have changed it already");
            };
        }, data.Length);
    }

    private void Save()
    {
        if (_data is null) return;
        using var dlg = new SaveFileDialog { Filter = "Binary file (*.bin)|*.bin|All files|*.*", FileName = $"mem_{_dataAddr:X8}.bin" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        File.WriteAllBytes(dlg.FileName, _data);
        _main.SetStatus($"Saved {_data.Length} bytes to {dlg.FileName}");
    }

    private static bool TryHex(string s, out uint v)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        if (s.EndsWith('h') || s.EndsWith('H')) s = s[..^1];
        return uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);
    }
}

/// <summary>Cartridge information window.</summary>
internal sealed class InfoForm : Form
{
    public InfoForm(CartInfo info, string port)
    {
        Text = "Cart Info";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(640, 360);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Back1;
        DoubleBuffered = true;

        var text = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
            Font = new Font("Consolas", 9.5f), BackColor = Theme.Field, ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle, Bounds = new Rectangle(12, 12, 616, 300),
            Text =
                $"Port     : {port}{Environment.NewLine}" +
                $"Firmware : {info.Release}{Environment.NewLine}" +
                $"Date     : {info.Date}{Environment.NewLine}" +
                $"Type     : {info.Type}{Environment.NewLine}" +
                $"Version  : {info.Version}{Environment.NewLine}{Environment.NewLine}" +
                HexFormat.Format(info.Raw, XplorerClient.InfoAddress),
        };
        var ok = new FireButton { Text = "OK", Location = new Point(538, 322), Width = 90, DialogResult = DialogResult.OK };
        Controls.Add(text);
        Controls.Add(ok);
        AcceptButton = ok;
    }

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackground(e.Graphics, ClientRectangle);
}
