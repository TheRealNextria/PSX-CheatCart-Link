using System.Diagnostics;
using System.Globalization;

namespace SharkLink.App;

/// <summary>"Memory": read and write console memory in a game (commands 01h / 02h), shown as a hex dump.</summary>
internal sealed class MemoryForm : Form
{
    /// <summary>Largest block for Auto refresh (one read per second must stay short).</summary>
    private const int MaxRefresh = 0x100;

    private static readonly Color Changed = Color.FromArgb(255, 200, 60);

    private readonly MainForm _main;
    private readonly TextBox _addrBox = Field("80010000", 100);
    private readonly TextBox _lenBox = Field("800", 80);
    private readonly FireButton _readButton = new() { Text = "Read", Width = 90 };
    private readonly FireButton _saveButton = new() { Text = "Save...", Width = 90, Enabled = false };
    private readonly RichTextBox _hex = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = RichTextBoxScrollBars.Both, WordWrap = false,
        Font = new Font("Consolas", 9.5f), BackColor = Theme.Field, ForeColor = Theme.Text,
        BorderStyle = BorderStyle.FixedSingle, DetectUrls = false,
    };
    private readonly TextBox _writeBox = new()
    {
        Width = 300, BackColor = Theme.Field, ForeColor = Theme.Accent,
        BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 10f),
        PlaceholderText = "hex bytes, e.g. 63 00",
    };
    private readonly FireButton _writeButton = new() { Text = "Write", Width = 90 };
    private readonly CheckBox _autoBox = new() { Text = "Auto refresh", AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly ToolTip _tips = new();
    private byte[]? _data;
    private uint _dataAddr;
    private uint _autoAddr;
    private int _autoLen;

    public MemoryForm(MainForm main)
    {
        _main = main;
        Text = "Memory";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(720, 520);
        MinimumSize = new Size(600, 300);
        Font = new Font("Segoe UI", 9f);
        ForeColor = Theme.Text;
        BackColor = Theme.Back1;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.CenterParent;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 8, 8, 0), BackColor = Color.Transparent, WrapContents = false };
        bar.Controls.AddRange([Lbl("Address"), _addrBox, Lbl("Length"), _lenBox, _readButton, _saveButton]);
        foreach (Control c in bar.Controls) c.Margin = new Padding(3, c is Label ? 6 : 2, 3, 0);

        var writeBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(8, 2, 8, 0), BackColor = Color.Transparent, WrapContents = false };
        writeBar.Controls.AddRange([Lbl("Write at Address"), _writeBox, _writeButton, _autoBox]);
        foreach (Control c in writeBar.Controls) c.Margin = new Padding(3, c is Label or CheckBox ? 6 : 2, 3, 0);
        _autoBox.Margin = new Padding(16, 6, 3, 0);
        _tips.SetToolTip(_autoBox, $"Read the address again every second (at most {MaxRefresh:X}h bytes); changed bytes are shown in yellow");

        _hex.Dock = DockStyle.Fill;
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 10), BackColor = Color.Transparent };
        body.Controls.Add(_hex);
        Controls.Add(body);
        Controls.Add(writeBar);
        Controls.Add(bar);

        _hex.Text = "Address and length are hex. The GameShark reads and writes memory while a game runs" + Environment.NewLine +
                    "(not in its menu); the game stops for the moment of the transfer. About 4 KB per second." + Environment.NewLine + Environment.NewLine +
                    "Write sends the hex bytes to the address and reads them back." + Environment.NewLine +
                    "PS1 values are little endian: 99 as a 16-bit value is 63 00." + Environment.NewLine +
                    "After a read, double-click a byte in the dump to change it." + Environment.NewLine + Environment.NewLine +
                    "Addresses that can be used: " + PsxMemory.Summary + ".";

        _readButton.Click += async (_, _) => await ReadAsync();
        _writeButton.Click += async (_, _) => await WriteAsync();
        _saveButton.Click += (_, _) => Save();
        _hex.MouseDoubleClick += async (_, e) => await EditByteAtAsync(e.Location);
        _autoBox.CheckedChanged += (_, _) => AutoChanged();
        _timer.Tick += async (_, _) => await RefreshAsync();
        _main.BusyChanged += SyncButtons;
        FormClosed += (_, _) =>
        {
            _timer.Stop();
            _timer.Dispose();
            _main.BusyChanged -= SyncButtons;
        };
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
        bool auto = _autoBox.Checked;
        _readButton.Enabled = _main.Connected && !_main.Busy && !auto;
        _writeButton.Enabled = _main.Connected && !_main.Busy;
        _saveButton.Enabled = _data is not null && !_main.Busy;
        _autoBox.Enabled = _main.Connected || auto;
        if (auto && !_main.Connected) _autoBox.Checked = false;   // connection lost: stop
    }

    /// <summary>
    /// Reads the address box and checks the range against the PS1 memory map. A cheat code
    /// typed as an address (300C8789) is offered as the RAM address it points at (800C8789).
    /// </summary>
    private bool TryRange(int length, bool write, out uint addr)
    {
        if (!TryHex(_addrBox.Text, out addr))
        {
            MessageBox.Show(this, "Enter a hex address, e.g. 800C8789.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (PsxMemory.RamAddressFromCode(addr) is { } ram)
        {
            if (MessageBox.Show(this,
                    $"{addr:X8} looks like a cheat code, not an address: nothing is mapped there, " +
                    $"and reading it would make the console hang.{Environment.NewLine}{Environment.NewLine}" +
                    $"The code points at RAM address {ram:X8}. Use that address?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return false;
            addr = ram;
            _addrBox.Text = ram.ToString("X8");
        }
        if (PsxMemory.Check(addr, length, write) is { } error)
        {
            MessageBox.Show(this, $"{error}{Environment.NewLine}{Environment.NewLine}Addresses that can be used: {PsxMemory.Summary}.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        return true;
    }

    private bool TryLength(out uint len)
    {
        if (TryHex(_lenBox.Text, out len) && len is > 0 and <= 0x1000000) return true;
        MessageBox.Show(this, "Enter a hex length (1 .. 1000000h).", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    private async Task ReadAsync()
    {
        if (!TryLength(out uint len) || !TryRange((int)len, false, out uint addr)) return;
        await _main.RunAsync("Reading", (c, p, ct) =>
        {
            var sw = Stopwatch.StartNew();
            var data = c.ReadMemory(addr, (int)len, p, ct);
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

    private void AutoChanged()
    {
        if (!_autoBox.Checked)
        {
            _timer.Stop();
            SyncButtons();
            return;
        }
        if (!TryLength(out uint len) || !TryRange((int)Math.Min(len, MaxRefresh), false, out uint addr))
        {
            _autoBox.Checked = false;
            return;
        }
        if (len > MaxRefresh)
        {
            len = MaxRefresh;
            _lenBox.Text = len.ToString("X");
        }
        (_autoAddr, _autoLen) = (addr, (int)len);
        _data = null;                        // first refresh shows the block without highlights
        SyncButtons();
        _timer.Start();
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (!_autoBox.Checked || !_main.Connected || _main.Busy) return;
        uint addr = _autoAddr;
        int len = _autoLen;
        await _main.RunAsync("", (c, _, ct) =>
        {
            var data = c.ReadMemory(addr, len, null, ct);
            return () =>
            {
                var old = _data is not null && _dataAddr == addr && _data.Length == data.Length ? _data : null;
                _data = data;
                _dataAddr = addr;
                ShowWithChanges(data, addr, old);
                _main.SetStatus($"Auto refresh {addr:X8} ({len:X}h bytes) at {DateTime.Now:HH:mm:ss}");
            };
        }, quiet: true);
        SyncButtons();
    }

    /// <summary>Shows a hex dump and marks the bytes that differ from <paramref name="old"/>.</summary>
    private void ShowWithChanges(byte[] data, uint addr, byte[]? old)
    {
        int first = _hex.GetCharIndexFromPosition(new Point(1, 1));
        _hex.SuspendLayout();
        _hex.Text = HexFormat.Format(data, addr);
        if (old is not null)
        {
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] == old[i]) continue;
                int line = _hex.GetFirstCharIndexFromLine(i / 16);
                int k = i % 16;
                if (line < 0) break;
                _hex.Select(line + 10 + k * 3 + (k >= 8 ? 1 : 0), 2);
                _hex.SelectionColor = Changed;
            }
            _hex.Select(0, 0);
        }
        if (first > 0)
        {
            _hex.Select(first, 0);
            _hex.ScrollToCaret();
        }
        _hex.ResumeLayout();
    }

    /// <summary>The index in <see cref="_data"/> of the hex byte at a point in the dump, or -1.</summary>
    private int ByteAt(Point p)
    {
        if (_data is null) return -1;
        int ch = _hex.GetCharIndexFromPosition(p);
        int line = _hex.GetLineFromCharIndex(ch);
        int col = ch - _hex.GetFirstCharIndexFromLine(line) - 10;   // "XXXXXXXX  " before the bytes
        if (col < 0) return -1;
        if (col >= 24) col--;                                        // extra space after byte 7
        int k = col / 3;
        if (k > 15 || col % 3 == 2) return -1;                       // the space between two bytes
        int index = line * 16 + k;
        return index < _data.Length && index < 256 * 1024 ? index : -1;
    }

    /// <summary>Double-click on a byte: ask for new hex bytes and write them from there.</summary>
    private async Task EditByteAtAsync(Point p)
    {
        int i = ByteAt(p);
        if (i < 0 || _data is null || !_main.Connected || _main.Busy) return;
        uint addr = _dataAddr + (uint)i;
        using var dlg = new HexBytesDialog(addr, _data[i]);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var data = dlg.Data;
        if (PsxMemory.Check(addr, data.Length, write: true) is { } bad)
        {
            MessageBox.Show(this, bad, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var old = _data;
        await _main.RunAsync("Writing", (c, _, ct) =>
        {
            c.WriteMemory(addr, data, null, ct);
            var back = c.ReadMemory(addr, data.Length, null, ct);
            return () =>
            {
                if (_data != old) return;                            // a refresh came in between
                var now = (byte[])old.Clone();
                Array.Copy(back, 0, now, i, Math.Min(back.Length, now.Length - i));
                _data = now;
                ShowWithChanges(now, _dataAddr, old);
                bool same = back.AsSpan().SequenceEqual(data);
                _main.SetStatus(same
                    ? $"Wrote {data.Length} byte(s) at {addr:X8}, read back OK"
                    : $"Wrote {data.Length} byte(s) at {addr:X8}, but the read-back differs: the game changed it already");
            };
        }, data.Length);
    }

    private async Task WriteAsync()
    {
        var hex = _writeBox.Text.Replace(" ", "").Replace(",", "").Replace("-", "");
        if (hex.Length == 0 || hex.Length % 2 != 0 || !hex.All(Uri.IsHexDigit) || hex.Length / 2 > 0x10000)
        {
            MessageBox.Show(this, "Enter the bytes to write as hex pairs (e.g. 63 00), and the address above.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var data = Convert.FromHexString(hex);
        if (!TryRange(data.Length, true, out uint addr)) return;
        if (MessageBox.Show(this,
                $"Write {data.Length} byte(s) at {addr:X8}h?{Environment.NewLine}{Environment.NewLine}" +
                "A wrong address can make the game hang (a reset fixes that; the cartridge flash is not touched).",
                "Write", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        await _main.RunAsync("Writing", (c, p, ct) =>
        {
            var sw = Stopwatch.StartNew();
            c.WriteMemory(addr, data, p, ct);
            var ms = sw.ElapsedMilliseconds;
            var back = c.ReadMemory(addr, data.Length, null, ct);
            bool same = back.AsSpan().SequenceEqual(data);
            var text = HexFormat.Format(back, addr, 4096);
            return () =>
            {
                if (!_autoBox.Checked) _hex.Text = text;   // with Auto refresh the next refresh shows it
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
    /// <param name="bios">the BIOS as last read ("summary|version text"), or null</param>
    /// <param name="biosFresh">read just now (in a game), not remembered from earlier</param>
    public InfoForm(GameSharkClient client, string? bios = null, bool biosFresh = false)
    {
        Text = "Cart Info";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(560, 260);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Back1;
        DoubleBuffered = true;

        var nl = Environment.NewLine;
        var info = client.Info;
        var text = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true,
            Font = new Font("Consolas", 9.5f), BackColor = Theme.Field, ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle, Bounds = new Rectangle(12, 12, 536, 200),
            Text =
                $"Port       : {client.PortName}{nl}" +
                $"State      : {(client.Mode == CartMode.Menu ? "main menu" : client.Mode == CartMode.Game ? "in a game" : "unknown")}{nl}" +
                (info is null
                    ? $"{nl}The cartridge only gives its details in the main menu.{nl}"
                    : $"Console    : {info.ConsoleName}{nl}" +
                      $"Cartridge  : {info.TypeName}{nl}" +
                      $"Version    : {info.Version:X3}h{(info.ReleaseName is { } rn ? $" ({rn})" : "")}{nl}" +
                      $"Text       : {info.Text}{nl}{nl}" +
                      (info.SupportsCodeList
                          ? "Code list download and upload: supported."
                          : $"Code list download and upload: not available ({CartInfo.CodeListCarts} only).")) +
                $"{nl}{nl}" + BiosLines(bios, biosFresh, nl),
        };
        var ok = new FireButton { Text = "OK", Location = new Point(458, 222), Width = 90, DialogResult = DialogResult.OK };
        Controls.Add(text);
        Controls.Add(ok);
        AcceptButton = ok;
    }

    private static string BiosLines(string? bios, bool fresh, string nl)
    {
        if (bios is null) return "PS1 BIOS   : not read yet (start a game, then Cart Info or Dump BIOS)";
        var lines = bios.Split('|');
        return $"PS1 BIOS   : {lines[0]}" + (lines.Length > 1 ? $"{nl}             {lines[1]}" : "") +
               (fresh ? "" : $"{nl}             (read earlier in a game: the menu cannot read memory)");
    }

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackground(e.Graphics, ClientRectangle);
}
