using System.Diagnostics;
using System.IO.Ports;

namespace XplorerLink.App;

/// <summary>
/// Main window, laid out like the classic X-Link window: tool buttons on top,
/// the trainer result list in the middle, "Search Operation" and "Control"
/// groups below. Built in code (no designer file).
/// </summary>
internal sealed class MainForm : Form
{
    private const string AutoPort = "Auto";
    private const string Later = "Coming in a later version";

    private readonly Panel _header = new() { BackColor = Color.Transparent };
    private readonly ComboBox _portBox = Combo(90);
    private readonly FireButton _refreshButton = new() { Text = "↻", Width = 32 };
    private readonly FireButton _connectButton = new() { Text = "Connect" };
    private readonly Label _cartLabel = Lbl("Not connected");

    // tool row
    private readonly FireButton _trainerButton = new() { Text = "Trainer", Enabled = false };
    private readonly FireButton _memButton = new() { Text = "Mem Edit" };
    private readonly FireButton _infoButton = new() { Text = "Cart Info" };
    private readonly FireButton _prefsButton = new() { Text = "Prefs", Enabled = false };

    // trainer result list
    private readonly ListView _list = new()
    {
        View = View.Details,
        FullRowSelect = true,
        OwnerDraw = true,
        BackColor = Theme.Field,
        ForeColor = Theme.Text,
        BorderStyle = BorderStyle.FixedSingle,
        Font = new Font("Consolas", 9.5f),
    };

    // search operation
    private readonly FireButton _beginButton = new() { Text = "Begin", Enabled = false };
    private readonly TextBox _possibilities = new()
    {
        ReadOnly = true, Width = 90, BackColor = Theme.Field, ForeColor = Theme.Accent,
        BorderStyle = BorderStyle.FixedSingle, TextAlign = HorizontalAlignment.Right,
    };
    private readonly FireButton[] _searchButtons =
    [
        new() { Text = "Greater", Enabled = false, Width = 90 },
        new() { Text = "Less", Enabled = false, Width = 90 },
        new() { Text = "Equal", Enabled = false, Width = 90 },
        new() { Text = "Different", Enabled = false, Width = 90 },
        new() { Text = "Value", Enabled = false, Width = 90 },
        new() { Text = "Ranged", Enabled = false, Width = 90 },
    ];

    // control
    private readonly FireButton _stateButton = new() { Text = "Get State" };
    private readonly FireButton _grabButton = new() { Text = "Grab BMP", Enabled = false };
    private readonly FireButton _editCheatsButton = new() { Text = "Edit Cheats" };
    private readonly FireButton _uploadButton = new() { Text = "Upload Cheats" };
    private readonly FireButton _downloadButton = new() { Text = "Download Cheats" };
    private readonly CheckBox _pauseBox = new() { Text = "Pause PSX", AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };

    private readonly FireProgress _progress = new();
    private readonly FireButton _cancelButton = new() { Text = "Cancel", Enabled = false, Width = 80, Height = 24 };
    private readonly Label _status = Lbl("Ready");
    private readonly ToolTip _tips = new();

    private XplorerClient? _client;
    private CancellationTokenSource? _cts;
    private MemoryForm? _memForm;
    private bool _busy;
    private bool _settingPause;

    public event Action? BusyChanged;

    public bool Busy => _busy;
    public bool Connected => _client is not null;

    public MainForm()
    {
        Text = "Xplorer Link";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(660, 650);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Font = new Font("Segoe UI", 9f);
        ForeColor = Theme.Text;
        DoubleBuffered = true;
        BackColor = Theme.Back1;
        Icon = Theme.EmblemIcon();

        // header with the title
        _header.SetBounds(0, 0, 660, 96);
        _header.Paint += (_, e) =>
        {
            Theme.PaintTitle(e.Graphics, "PLORER LINK", new RectangleF(0, 4, _header.Width, 66), 46f, emblemX: true);
            TextRenderer.DrawText(e.Graphics, "for the Xplorer / Xploder cartridge  ·  via LPTUSB", Font,
                new Rectangle(0, 77, _header.Width, 18), Theme.TextDim, TextFormatFlags.HorizontalCenter);
        };

        // connection row
        Place(Lbl("Adapter:"), 18, 104);
        Place(_portBox, 76, 101);
        Place(_refreshButton, 172, 100);
        Place(_connectButton, 210, 100);
        Place(_cartLabel, 330, 104);
        _cartLabel.ForeColor = Theme.Accent;

        // tool row (as X-Link: Trainer, Mem Edit, ..., Prefs)
        Place(_trainerButton, 18, 142);
        Place(_memButton, 140, 142);
        Place(_infoButton, 262, 142);
        Place(_prefsButton, 532, 142);

        // trainer results
        _list.SetBounds(18, 182, 624, 190);
        _list.Columns.Add("Address", 110);
        _list.Columns.Add("Current", 90);
        _list.Columns.Add("History", _list.ClientSize.Width - 200);   // fill: no blank header area
        _list.DrawColumnHeader += DrawListHeader;
        _list.DrawItem += (_, e) => e.DrawDefault = true;
        _list.DrawSubItem += (_, e) => e.DrawDefault = true;
        Controls.Add(_list);

        // Search Operation
        var search = new FireGroup { Title = "Search Operation" };
        search.SetBounds(18, 384, 624, 100);
        AddTo(search, _beginButton, 14, 26);
        AddTo(search, Lbl("Possibilities"), 418, 31);
        AddTo(search, _possibilities, 512, 28);
        for (int i = 0; i < _searchButtons.Length; i++)
            AddTo(search, _searchButtons[i], 14 + i * 100, 62);
        Controls.Add(search);

        // Control
        var control = new FireGroup { Title = "Control" };
        control.SetBounds(18, 494, 624, 100);
        AddTo(control, _stateButton, 14, 26);
        AddTo(control, _grabButton, 134, 26);
        AddTo(control, _editCheatsButton, 254, 26);
        AddTo(control, _uploadButton, 374, 26);
        _downloadButton.Width = 120;
        AddTo(control, _downloadButton, 494, 62);
        AddTo(control, _pauseBox, 18, 66);
        Controls.Add(control);

        // progress + status
        _progress.SetBounds(18, 606, 534, 12);
        Controls.Add(_progress);
        Place(_cancelButton, 562, 600);
        _status.SetBounds(18, 624, 624, 20);
        _status.AutoSize = false;
        _status.ForeColor = Theme.TextDim;
        Controls.Add(_status);
        Controls.Add(_header);

        foreach (var b in new Control[] { _trainerButton, _prefsButton, _beginButton, _grabButton }
                     .Concat(_searchButtons))
            _tips.SetToolTip(b, Later);
        _tips.SetToolTip(_downloadButton, "Download the cheat list from the Xplorer (read only). Save it as an X-Link cheat file or as a ROM backup.");
        _tips.SetToolTip(_editCheatsButton, "View and edit the cheat list (kept on this PC, also works offline)");
        _tips.SetToolTip(_pauseBox, "Freeze / unfreeze the game");
        _tips.SetToolTip(_memButton, "Read memory as a hex dump (GetMem or turbo)");

        _refreshButton.Click += (_, _) => FillPorts();
        _connectButton.Click += async (_, _) => await ToggleConnectAsync();
        _infoButton.Click += (_, _) => ShowInfo();
        _memButton.Click += (_, _) => ShowMemory();
        _stateButton.Click += async (_, _) => await RunAsync("Getting state", (c, _, ct) =>
        {
            var s = c.GetState(ct);
            return () => SetStatus($"Console state: {s}");
        });
        _pauseBox.CheckedChanged += async (_, _) =>
        {
            if (_settingPause) return;
            bool pause = _pauseBox.Checked;
            await RunAsync(pause ? "Freezing" : "Unfreezing", (c, _, _) =>
            {
                if (pause) c.Freeze(); else c.Unfreeze();
                return () => SetStatus(pause ? "Game frozen" : "Game running");
            });
        };
        _downloadButton.Click += async (_, _) => await DownloadCheatsAsync();
        _editCheatsButton.Click += (_, _) => ShowCheats();
        _uploadButton.Click += async (_, _) => await UploadCheatsAsync();
        _tips.SetToolTip(_uploadButton, "Write the cheat list from Edit Cheats to the cartridge (PS1 in the Xplorer menu). A ROM backup is made first.");
        _cancelButton.Click += (_, _) => _cts?.Cancel();

        FillPorts();
        UpdateUi();
    }

    private static ComboBox Combo(int width) => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = width, FlatStyle = FlatStyle.Flat,
        BackColor = Theme.Field, ForeColor = Theme.Text,
    };

    private static Label Lbl(string text) => new() { Text = text, AutoSize = true, BackColor = Color.Transparent, ForeColor = Theme.Text };

    private void Place(Control c, int x, int y)
    {
        c.Location = new Point(x, y);
        Controls.Add(c);
    }

    private static void AddTo(Control parent, Control c, int x, int y)
    {
        c.Location = new Point(x, y);
        parent.Controls.Add(c);
    }

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackground(e.Graphics, ClientRectangle);

    private void DrawListHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        using (var b = new SolidBrush(Theme.HeaderBack)) e.Graphics.FillRectangle(b, e.Bounds);
        using (var p = new Pen(Color.FromArgb(150, Theme.Accent)))
            e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text, Font, Rectangle.Inflate(e.Bounds, -6, 0), Theme.Accent,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }

    public void SetStatus(string text) => _status.Text = text;

    private void FillPorts()
    {
        var keep = _portBox.SelectedItem as string ?? Settings.LastPort;
        _portBox.Items.Clear();
        _portBox.Items.Add(AutoPort);
        foreach (var p in SerialPort.GetPortNames().Distinct().OrderBy(n => n.Length).ThenBy(n => n))
            _portBox.Items.Add(p);
        _portBox.SelectedItem = keep is not null && _portBox.Items.Contains(keep) ? keep : AutoPort;
    }

    private void UpdateUi()
    {
        bool connected = _client is not null;
        _portBox.Enabled = !_busy && !connected;
        _refreshButton.Enabled = !_busy && !connected;
        _connectButton.Enabled = !_busy;
        _connectButton.Text = connected ? "Disconnect" : "Connect";
        foreach (var b in new Control[] { _infoButton, _stateButton, _downloadButton, _uploadButton, _pauseBox })
            b.Enabled = !_busy && connected;
        _memButton.Enabled = true;               // the window itself also works offline
        _cancelButton.Enabled = _busy;
        UseWaitCursor = _busy;
        BusyChanged?.Invoke();
    }

    private void SetDisconnected(string label)
    {
        _client?.Dispose();
        _client = null;
        _cartLabel.Text = label;
        _settingPause = true;
        _pauseBox.Checked = false;
        _settingPause = false;
    }

    private async Task ToggleConnectAsync()
    {
        if (_client is not null)
        {
            SetDisconnected("Not connected");
            SetStatus("Disconnected");
            UpdateUi();
            return;
        }

        var choice = _portBox.SelectedItem as string ?? AutoPort;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _busy = true;
        UpdateUi();
        SetStatus("Connecting...");
        try
        {
            _client = await Task.Run(() =>
            {
                var port = choice == AutoPort
                    ? LptUsbLink.FindAdapter() ?? throw new XplorerException("No LPTUSB7 adapter found. Is it plugged in, and is X-Link closed?")
                    : choice;
                return XplorerClient.Connect(port, ct);
            }, ct);
            Settings.LastPort = _client.PortName;
            _cartLabel.Text = $"{_client.PortName}  ·  {_client.Info!.Release}";
            SetStatus("Connected");
        }
        catch (Exception e)
        {
            _client = null;
            ShowError(e);
        }
        finally
        {
            _busy = false;
            UpdateUi();
        }
    }

    /// <summary>
    /// Runs a cartridge operation on a worker thread. The work returns an
    /// action that updates the UI afterwards.
    /// </summary>
    public async Task RunAsync(string what, Func<XplorerClient, IProgress<int>, CancellationToken, Action> work, int total = 0)
    {
        if (_client is null || _busy) return;
        var client = _client;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _progress.Value = 0;
        _progress.Maximum = Math.Max(1, total);
        var progress = new Progress<int>(n => _progress.Value = n);
        SetStatus(what + "...");
        _busy = true;
        UpdateUi();
        try
        {
            var done = await Task.Run(() => work(client, progress, ct), ct);
            done();
        }
        catch (Exception e)
        {
            ShowError(e);
            // the cartridge may be out of step now: connect again to start cleanly
            SetDisconnected("Not connected (connect again)");
        }
        finally
        {
            _busy = false;
            UpdateUi();
        }
    }

    private void ShowInfo()
    {
        if (_client?.Info is not { } info) return;
        using var dlg = new InfoForm(info, _client.PortName);
        dlg.ShowDialog(this);
    }

    private void ShowMemory()
    {
        if (_memForm is { IsDisposed: false })
        {
            _memForm.Activate();
            return;
        }
        _memForm = new MemoryForm(this);
        _memForm.Show(this);
    }

    /// <summary>Download Cheats: read the cheat ROM, decode the cheat list and show it.</summary>
    private async Task DownloadCheatsAsync()
    {
        if (CheatStore.Edited && MessageBox.Show(this,
                "Your cheat list on this PC has changes that are not on the cartridge." + Environment.NewLine +
                "Downloading replaces them with the list from the cartridge. Continue?" + Environment.NewLine + Environment.NewLine +
                "(Tip: use Save List... in Edit Cheats first to keep your changes.)",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        await RunAsync("Downloading cheats", (c, p, ct) =>
        {
            var sw = Stopwatch.StartNew();
            var rom = c.GetMem(XplorerClient.RomAddress, XplorerClient.RomLength, p, ct);
            var secs = sw.Elapsed.TotalSeconds;
            CheatList? list = null;
            string? problem = null;
            try { list = CheatList.FromRom(rom); }
            catch (XplorerException e) { problem = e.Message; }
            return () =>
            {
                if (list is null)
                {
                    SetStatus($"Downloaded {rom.Length / 1024} KB in {secs:F1} s, but: {problem}");
                    SaveRomDialog(rom);
                    return;
                }
                CheatStore.SetDownloaded(list, rom);
                SetStatus($"Downloaded {list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes in {secs:F1} s");
                ShowCheats();
            };
        }, XplorerClient.RomLength);
    }

    /// <summary>
    /// Upload Cheats: back up the ROM, build a new image with only the cheat list replaced,
    /// burn it with 5755h (as X-Link does) and read the cheat area back to check it.
    /// </summary>
    private async Task UploadCheatsAsync()
    {
        if (CheatStore.List is not { } list)
        {
            MessageBox.Show(this, "There is no cheat list yet. Use Download Cheats first, or open a file in Edit Cheats.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_cheatForm is { IsDisposed: false } && !_cheatForm.ApplyPending()) return;
        try
        {
            list.ToRomBytes();                           // catches bad names / $NoCode before anything is sent
        }
        catch (XplorerException e)
        {
            MessageBox.Show(this, "The cheat list cannot be uploaded:" + Environment.NewLine + Environment.NewLine + e.Message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var nl = Environment.NewLine;
        if (MessageBox.Show(this,
                $"Write this cheat list to the cartridge?{nl}{nl}" +
                $"{list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes{nl}{nl}" +
                $"1. The ROM is read and saved as a backup (about 1 minute).{nl}" +
                $"2. The new ROM is sent and burned into the flash.{nl}" +
                $"3. You press RESET on the PS1, then the whole ROM is read back to check it.{nl}{nl}" +
                $"The PS1 must be in the Xplorer main menu. Do NOT switch the PS1 off and do NOT unplug the adapter " +
                $"until the app says the flash is burned.",
                "Upload Cheats", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            return;

        // work on a copy: the editor may stay open during the upload
        var upload = CheatList.FromXlinkText(list.ToXlinkText());
        (byte[] Image, string Backup, string Reply)? burned = null;
        await RunAsync("Uploading cheats", (c, p, ct) =>
        {
            void Status(string s) => BeginInvoke(() => SetStatus(s));
            var sw = Stopwatch.StartNew();

            // 1. menu?
            if (c.GetState(ct) != CartState.Menu)
                throw new XplorerException("The PS1 is not in the Xplorer menu. Go to the Xplorer main menu and try again.");

            // 2. backup
            Status("Step 1/3: reading the ROM for the backup...");
            var baseRom = c.GetMem(XplorerClient.RomAddress, XplorerClient.RomLength, p, ct);
            Directory.CreateDirectory(Settings.BackupDir);
            var backup = Path.Combine(Settings.BackupDir, $"rom_before_upload_{DateTime.Now:yyyyMMdd_HHmmss}.bin");
            File.WriteAllBytes(backup, baseRom);

            // 3. new image
            var image = CheatList.BuildRomImage(baseRom, upload, out int start, out int end);
            if (image.AsSpan().SequenceEqual(baseRom))
                return () => SetStatus("The cartridge already has this cheat list: nothing to upload.");

            // 4. burn
            Status("Step 2/3: sending the new ROM (do not switch off)...");
            var offset = new Progress<int>(n => p.Report(XplorerClient.RomLength + n));
            var reply = c.BurnRom(image, offset, () => Status("Step 2/3: burning the flash (do not switch off)..."), ct);
            return () => burned = (image, backup, reply);
        }, 2 * XplorerClient.RomLength);

        if (burned is not { } b) return;

        // The upload buffer (80080000h, 512 KB) overwrites the menu's own RAM, so after the burn the
        // Xplorer menu hangs (frozen progress bar, then a purple or red screen). The flash is written
        // by then: a reset is safe and needed before the cartridge answers again.
        SetDisconnected("Not connected (reset the PS1)");
        UpdateUi();
        SetStatus($"Burn finished (cartridge replied {b.Reply}). Press RESET on the PS1.");
        if (MessageBox.Show(this,
                $"The flash has been burned (the cartridge replied \"{b.Reply}\").{nl}{nl}" +
                $"The TV may now show a frozen progress bar or a purple / red screen: that is normal.{nl}{nl}" +
                $"Step 3/3: press RESET on the PS1 and wait for the Xplorer main menu. Then click OK: " +
                $"the whole ROM is read back to check it (about 1 minute).",
                "Upload Cheats", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
        {
            SetStatus("Upload not checked yet. Connect and use Download Cheats to check the list.");
            return;
        }
        await CheckUploadAsync(b.Image, b.Backup, b.Reply);
    }

    /// <summary>After an upload and a PS1 reset: connect again, read the whole ROM and compare.</summary>
    private async Task CheckUploadAsync(byte[] image, string backup, string reply)
    {
        var nl = Environment.NewLine;
        await ToggleConnectAsync();
        if (_client is null)
        {
            SetStatus("Upload not checked: no connection. Connect and use Download Cheats to check the list.");
            return;
        }
        await RunAsync("Step 3/3: reading the ROM back to check it", (c, p, ct) =>
        {
            var back = c.GetMem(XplorerClient.RomAddress, XplorerClient.RomLength, p, ct);
            int wrong = Enumerable.Range(0, image.Length).Count(i => back[i] != image[i]);
            if (wrong > 0)
                File.WriteAllBytes(Path.Combine(Settings.BackupDir, $"rom_after_upload_{DateTime.Now:yyyyMMdd_HHmmss}.bin"), back);
            return () =>
            {
                if (wrong == 0)
                {
                    CheatStore.SetDownloaded(CheatList.FromRom(image), image);
                    SetStatus($"Upload done and checked: the ROM is exactly right. Backup: {Path.GetFileName(backup)}");
                    MessageBox.Show(this,
                        "The cheat list is on the cartridge and the whole ROM has been checked: it is exactly right." +
                        (reply == "OF" ? "" : $"{nl}(The cartridge replied \"{reply}\", but the flash is correct.)") +
                        $"{nl}{nl}Backup of the old ROM:{nl}{backup}",
                        "Upload Cheats", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    SetStatus($"Upload FAILED: {wrong} bytes in the flash are wrong (reply {reply}).");
                    MessageBox.Show(this,
                        $"The check found {wrong} wrong bytes in the flash (reply \"{reply}\").{nl}{nl}" +
                        $"Do NOT switch the PS1 off. Try Upload Cheats again; the backup of the old ROM is:{nl}{backup}",
                        "Upload Cheats", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
        }, XplorerClient.RomLength);
    }

    private CheatForm? _cheatForm;

    private void ShowCheats()
    {
        if (_cheatForm is { IsDisposed: false })
        {
            if (_cheatForm.WindowState == FormWindowState.Minimized) _cheatForm.WindowState = FormWindowState.Normal;
            _cheatForm.Activate();
            return;
        }
        _cheatForm = new CheatForm();
        _cheatForm.Show(this);
    }

    private void SaveRomDialog(byte[] rom)
    {
        using var dlg = new SaveFileDialog
        {
            Title = "Save the Xplorer cheat ROM",
            Filter = "Binary file (*.bin)|*.bin|All files|*.*",
            FileName = $"xplorer_rom_{DateTime.Now:yyyyMMdd_HHmm}.bin",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) File.WriteAllBytes(dlg.FileName, rom);
    }

    private void ShowError(Exception e)
    {
        var msg = e is OperationCanceledException ? "Cancelled." : e.Message;
        SetStatus(msg);
        if (e is not OperationCanceledException)
            MessageBox.Show(this, msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _cts?.Cancel();
        _client?.Dispose();
        base.OnFormClosed(e);
    }
}
