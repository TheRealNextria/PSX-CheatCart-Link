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

    private readonly Panel _header = new() { BackColor = Color.Transparent };
    private readonly ComboBox _portBox = Combo(90);
    private readonly FireButton _refreshButton = new() { Text = "↻", Width = 32 };
    private readonly FireButton _connectButton = new() { Text = "Connect" };
    private readonly Label _cartLabel = Lbl("Not connected");

    // tool row
    private readonly FireButton _trainerButton = new() { Text = "Watch" };
    private readonly FireButton _memButton = new() { Text = "Mem Edit" };
    private readonly FireButton _infoButton = new() { Text = "Cart Info" };
    private readonly FireButton _cardButton = new() { Text = "Mem Card" };
    private readonly FireButton _biosButton = new() { Text = "Dump BIOS" };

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
    private readonly FireButton _beginButton = new() { Text = "Begin" };
    private readonly FireButton _clearButton = new() { Text = "Clear", Width = 90 };
    private readonly TextBox _possibilities = new()
    {
        ReadOnly = true, Width = 90, BackColor = Theme.Field, ForeColor = Theme.Accent,
        BorderStyle = BorderStyle.FixedSingle, TextAlign = HorizontalAlignment.Right,
    };
    private readonly FireButton[] _searchButtons =
    [
        new() { Text = "Greater", Width = 90 },
        new() { Text = "Less", Width = 90 },
        new() { Text = "Equal", Width = 90 },
        new() { Text = "Different", Width = 90 },
        new() { Text = "Value", Width = 90 },
        new() { Text = "Ranged", Width = 90 },
    ];

    // control
    private readonly FireButton _stateButton = new() { Text = "Get State" };
    private readonly FireButton _grabButton = new() { Text = "Grab" };
    private readonly FireButton _editCheatsButton = new() { Text = "Edit Cheats" };
    private readonly FireButton _uploadButton = new() { Text = "Upload Cheats" };
    private readonly FireButton _restoreButton = new() { Text = "Restore ROM" };
    private readonly FireButton _downloadButton = new() { Text = "Download Cheats" };
    private readonly CheckBox _pauseBox = new() { Text = "Pause PSX", AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };

    private readonly FireProgress _progress = new();
    private readonly FireButton _cancelButton = new() { Text = "Cancel", Enabled = false, Width = 80, Height = 24 };
    private readonly Label _status = Lbl("Ready");
    private readonly ToolTip _tips = new();

    private XplorerClient? _client;
    private CancellationTokenSource? _cts;
    private MemoryForm? _memForm;
    private GrabForm? _grabForm;
    private WatchForm? _watchForm;
    private MemoryCardForm? _cardForm;
    private bool _busy;
    private Task? _quietTask;     // a background read/write (Auto refresh, Live, locks) in progress
    private readonly System.Windows.Forms.Timer _lockTimer = new() { Interval = 200 };
    private bool _settingPause;
    private readonly ComboBox _sizeBox = Combo(80);
    private readonly ContextMenuStrip _listMenu = new();
    private MemorySearch? _search;
    private string? _lastGame;
    private bool _beginExplained;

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

        // tool row (as X-Link: Trainer, Mem Edit, Cart Info; Mem Card from the DOS X-Link)
        Place(_trainerButton, 18, 142);
        Place(_memButton, 140, 142);
        Place(_infoButton, 262, 142);
        Place(_cardButton, 384, 142);
        Place(_biosButton, 506, 142);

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
        AddTo(search, _clearButton, 314, 26);       // above Different
        AddTo(search, Lbl("Size"), 140, 31);
        AddTo(search, _sizeBox, 176, 28);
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
        AddTo(control, _restoreButton, 374, 62);
        _downloadButton.Width = 120;
        AddTo(control, _downloadButton, 494, 26);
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

        _tips.SetToolTip(_grabButton, "Screen grab and Freeze Frame: read the PS1 video memory, step the game frame by frame, save as PNG or BMP");
        _grabButton.Click += (_, _) => ShowGrab();
        _tips.SetToolTip(_downloadButton, "Download the cheat list from the Xplorer (read only). Save it as an X-Link cheat file or as a ROM backup.");
        _tips.SetToolTip(_editCheatsButton, "View and edit the cheat list (kept on this PC, also works offline)");
        _tips.SetToolTip(_pauseBox, "Freeze / unfreeze the game");
        _tips.SetToolTip(_memButton, "Read memory as a hex dump (GetMem or turbo)");
        _tips.SetToolTip(_trainerButton, "Watch list: named addresses with their live value; set or lock values (game running)");

        _refreshButton.Click += (_, _) => FillPorts();
        _connectButton.Click += async (_, _) => await ToggleConnectAsync();
        _infoButton.Click += (_, _) => ShowInfo();
        _memButton.Click += (_, _) => ShowMemory();
        _trainerButton.Click += (_, _) => ShowWatch();
        _cardButton.Click += (_, _) => ShowMemoryCard();
        _biosButton.Click += async (_, _) => await DumpBiosAsync();
        _tips.SetToolTip(_biosButton, "Read the PS1 BIOS (512 KB) and save it as a .bin file, with its CRC-32 " +
            "(checked against the BIOSes in the FreePSXBoot folder). For your own use only: the BIOS is Sony's.");
        _tips.SetToolTip(_cardButton, "Memory Card Manager (as the DOS X-Link): list the saves on a memory card, export a save as .PSX or the whole card as .mcd (PS1 in the Xplorer menu)");
        WatchStore.Load();
        WatchStore.Changed += SyncLocks;
        _lockTimer.Tick += async (_, _) => await WriteLocksAsync();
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
        _restoreButton.Click += async (_, _) => await RestoreRomAsync();
        _tips.SetToolTip(_restoreButton, "Burn a saved ROM backup (.bin, 512 KB) or a chip dump (256 / 384 KB) into the cartridge byte for byte, " +
            "for example the one Upload Cheats made (PS1 in the Xplorer menu). A backup of the current ROM is made first.");
        _cancelButton.Click += (_, _) => _cts?.Cancel();

        // trainer search
        _sizeBox.Items.AddRange(["8 bit", "16 bit", "32 bit"]);
        _sizeBox.SelectedIndex = 0;              // 8 bit: most game values
        _tips.SetToolTip(_sizeBox, "Size of the value you look for (most games: 8 or 16 bit)");
        _tips.SetToolTip(_beginButton, "Start a new search: read all 2 MB of PS1 RAM (in a game)");
        var tipsFor = new[]
        {
            "Keep the addresses whose value went up since the last step",
            "Keep the addresses whose value went down since the last step",
            "Keep the addresses whose value did not change",
            "Keep the addresses whose value changed",
            "Keep the addresses that now have a value you enter",
            "Keep the addresses whose value is now within a range you enter",
        };
        var ops = new[] { SearchOp.Greater, SearchOp.Less, SearchOp.Equal, SearchOp.Different, SearchOp.Value, SearchOp.Range };
        for (int i = 0; i < _searchButtons.Length; i++)
        {
            var op = ops[i];
            _tips.SetToolTip(_searchButtons[i], tipsFor[i]);
            _searchButtons[i].Click += async (_, _) => await SearchStepAsync(op);
        }
        _beginButton.Click += async (_, _) => await BeginSearchAsync();
        _clearButton.Click += (_, _) => ClearSearch();
        _tips.SetToolTip(_clearButton, "Throw the current search away (nothing is read). Then Begin, or Value / Ranged straight away");
        _sizeBox.SelectedIndexChanged += (_, _) =>
        {
            if (_search is not null && (int)_search.Size != SelectedSize switch { SearchSize.Byte => 1, SearchSize.Word => 2, _ => 4 })
                SetStatus("The size applies to the next Begin.");
        };
        _listMenu.Items.Add("Set Value...", null, async (_, _) => await SetSelectedValueAsync());
        _listMenu.Items.Add("Lock Value...", null, (_, _) => AddSelectedToWatch(lockIt: true));
        _listMenu.Items.Add("Add to Watch...", null, (_, _) => AddSelectedToWatch(lockIt: false));
        _listMenu.Items.Add("Add to Cheats...", null, (_, _) => AddSelectedToCheats());
        _listMenu.Items.Add("Copy Code", null, (_, _) => CopySelectedCode());
        _list.ContextMenuStrip = _listMenu;
        _list.DoubleClick += (_, _) => AddSelectedToCheats();
        _tips.SetToolTip(_list, "Double-click an address to add it to the cheat list");

        FillPorts();
        UpdateUi();
        Shown += (_, _) => OfferResumeSearch();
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

    public void SetStatus(string text)
    {
        _status.Text = text;
        if (!text.StartsWith("Auto refresh", StringComparison.Ordinal)) AppLog.Write(text);   // not every refresh
    }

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
        foreach (var b in new Control[] { _infoButton, _biosButton, _stateButton, _downloadButton, _uploadButton, _restoreButton, _pauseBox })
            b.Enabled = !_busy && connected;
        _memButton.Enabled = true;               // the window itself also works offline
        _grabButton.Enabled = true;              // shows the last grab offline
        _trainerButton.Enabled = true;            // the list can be edited offline
        _cardButton.Enabled = true;               // the window opens offline; reading needs a connection
        _beginButton.Enabled = !_busy && connected;
        _clearButton.Enabled = !_busy && _search is not null;
        _sizeBox.Enabled = !_busy;
        for (int i = 0; i < _searchButtons.Length; i++)
        {
            bool valueOrRange = i >= 4;   // Value, Ranged: also without Begin, as in X-Link
            _searchButtons[i].Enabled = !_busy && connected &&
                (valueOrRange || _search is { Count: > 0, NeedsValue: false });
        }
        _cancelButton.Enabled = _busy;
        UseWaitCursor = _busy;
        BusyChanged?.Invoke();
    }

    /// <summary>The release text of the connected cartridge ("release 2.008"), or null.</summary>
    public string? CartRelease => _client?.Info?.Release;

    /// <summary>"Xplorer release 2.19 PRO": the product name before the release, unless the text has one already.</summary>
    private static string DisplayRelease(string release) =>
        System.Text.RegularExpressions.Regex.IsMatch(release, @"Xpl|X-?Term", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            ? release : "Xplorer " + release;

    /// <summary>Pause PSX is ticked: the game is frozen.</summary>
    public bool Paused => _pauseBox.Checked;

    /// <summary>Shows a freeze done elsewhere (Grab's Step frame) on Pause PSX, without sending it again.</summary>
    public void SetPaused(bool paused)
    {
        _settingPause = true;
        _pauseBox.Checked = paused;
        _settingPause = false;
    }

    private void SetDisconnected(string label)
    {
        WatchStore.UnlockAll();                  // no lock keeps running unseen after a reconnect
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
                    ? LptUsbLink.FindAdapter() ?? throw new XplorerException("No LPTUSB adapter found. Is it plugged in, and is X-Link closed?")
                    : choice;
                return XplorerClient.Connect(port, ct);
            }, ct);
            Settings.LastPort = _client.PortName;
            _cartLabel.Text = DisplayRelease(_client.Info!.Release);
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
    /// <param name="quiet">short background read (Auto refresh): no status text, progress or
    /// button changes, so the window does not flicker every second</param>
    public Task RunAsync(string what, Func<XplorerClient, IProgress<int>, CancellationToken, Action> work, int total = 0,
        bool quiet = false)
    {
        if (!quiet) return RunUserAsync(what, work, total);
        if (_client is null || _busy) return Task.CompletedTask;
        var t = RunCoreAsync(what, work, total, true);
        _quietTask = t;
        return t;
    }

    /// <summary>A user action waits for a short background read/write instead of being ignored.</summary>
    private async Task RunUserAsync(string what, Func<XplorerClient, IProgress<int>, CancellationToken, Action> work, int total)
    {
        while (_busy && _quietTask is { IsCompleted: false } q)
        {
            try { await q; }
            catch { /* reported by that task */ }
        }
        await RunCoreAsync(what, work, total, false);
    }

    private async Task RunCoreAsync(string what, Func<XplorerClient, IProgress<int>, CancellationToken, Action> work, int total,
        bool quiet)
    {
        if (_client is null || _busy) return;
        var client = _client;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IProgress<int>? progress = null;
        bool finished = false;      // Progress<T> posts: a late report must not pull a full bar back
        if (!quiet)
        {
            _progress.Value = 0;
            _progress.Maximum = Math.Max(1, total);
            progress = new Progress<int>(n => { if (!finished) _progress.Value = Math.Clamp(n, 0, _progress.Maximum); });
            SetStatus(what + "...");
        }
        _busy = true;
        if (!quiet) UpdateUi();
        try
        {
            var done = await Task.Run(() => work(client, progress!, ct), ct);
            done();
            // done: a full bar, also when a step was skipped (no card in a slot, few frames to write)
            finished = true;
            if (!quiet) _progress.Value = _progress.Maximum;
        }
        catch (OperationCanceledException e)
        {
            // XplorerClient only cancels between whole commands: the cartridge is still in step
            ShowError(e);
            quiet = false;
        }
        catch (Exception e)
        {
            ShowError(e);
            // the cartridge may be out of step now: connect again to start cleanly
            SetDisconnected("Not connected (connect again)");
            quiet = false;
        }
        finally
        {
            _busy = false;
            if (quiet) BusyChanged?.Invoke();
            else UpdateUi();
        }
    }

    private async void ShowInfo()
    {
        if (_client?.Info is not { } info) return;
        string port = _client.PortName;
        // the console's BIOS (for FreePSXBoot and the like): two short reads, in the menu or in a game
        BiosInfo? bios = null;
        string? biosError = null;
        await RunAsync("Reading the PS1 BIOS version", (c, _, ct) =>
        {
            try
            {
                var b = c.ReadBiosInfo(ct);
                AppLog.Write($"PS1 BIOS: {b} {b.VersionText}");
                return () => bios = b;
            }
            catch (XplorerException e)
            {
                AppLog.Write($"PS1 BIOS: {e.Message}");
                return () => biosError = e.Message;
            }
        });
        using var dlg = new InfoForm(info, port, bios, biosError);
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

    private void ShowGrab()
    {
        if (_grabForm is { IsDisposed: false })
        {
            _grabForm.Activate();
            return;
        }
        _grabForm = new GrabForm(this);
        _grabForm.Show(this);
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

        if (XplorerRom.MajorRelease(_client?.Info?.Release) >= 3 && MessageBox.Show(this,
                $"This cartridge ({_client!.Info!.Release}) stores its cheat list compressed.{nl}{nl}" +
                $"Xplorer Link compresses the list exactly like FCD's own tool (checked byte for byte against 21 " +
                $"FX / LIT ROMs), but uploading to a 3.x / 4.x cartridge has not been tested on real hardware yet.{nl}{nl}" +
                $"The backup of step 1 is kept. Continue?",
                "Upload Cheats", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        // work on a copy: the editor may stay open during the upload
        var upload = list.Clone();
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
            AppLog.Write($"Upload: {c.Info?.Release}, {upload.Games.Count} games / {upload.CheatCount} cheats / " +
                         $"{upload.CodeCount} codes, cheat area {start:X5}h..{end:X5}h, chip end {XplorerRom.ChipEnd(baseRom):X5}h, " +
                         $"backup {Path.GetFileName(backup)}");
            if (image.AsSpan().SequenceEqual(baseRom))
                return () => SetStatus("The cartridge already has this cheat list: nothing to upload.");

            // 4. burn
            Status("Step 2/3: sending the new ROM (do not switch off)...");
            // a 256 KB chip (1.x / 2.00x) is burned with 256 KB, as the DOS X-Link does: with 512 KB the
            // cartridge answers "FF" and shows a purple screen
            int burnLength = BurnLength(XplorerRom.ChipEnd(baseRom));
            AppLog.Write($"Upload: burning {burnLength / 1024} KB");
            var offset = new Progress<int>(n => p.Report(XplorerClient.RomLength + (int)((long)n * XplorerClient.RomLength / burnLength)));
            var reply = c.BurnRom(XplorerRom.ForBurn(image), offset, () => Status("Step 2/3: burning the flash (do not switch off)..."), ct, burnLength);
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
                (b.Reply == "OF"
                    ? $"The TV should show a green screen.{nl}{nl}"
                    : $"The TV may now show a frozen progress bar or a purple / red screen.{nl}{nl}") +
                $"Step 3/3: press RESET on the PS1 and wait for the Xplorer main menu. Then click OK: " +
                $"the whole ROM is read back to check it (about 1 minute).",
                "Upload Cheats", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
        {
            SetStatus("Upload not checked yet. Connect and use Download Cheats to check the list.");
            return;
        }
        await CheckUploadAsync(b.Image, b.Backup, b.Reply);
    }

    /// <summary>
    /// Bytes to burn: only the chip the PS1 sees. 256 KB chips (1.x / 2.00x) answer "FF" with 512 KB;
    /// on an FX cartridge (384 KB visible of a 512 KB AT29C040A) a 512 KB burn wipes the "VMSF" marker
    /// at the top of the chip that the 4.50 PRO needs.
    /// </summary>
    private static int BurnLength(int chipEnd) => chipEnd switch
    {
        XplorerClient.SmallChip => XplorerClient.SmallChip,
        XplorerClient.FxChip => XplorerClient.FxChip,
        _ => XplorerClient.RomLength,
    };

    /// <summary>
    /// Restore ROM: burn a saved 512 KB ROM backup back into the flash, byte for byte (no cheat list rebuild),
    /// with the same steps as Upload Cheats: back up the current ROM, burn, reset, read back and compare.
    /// </summary>
    private async Task RestoreRomAsync()
    {
        var nl = Environment.NewLine;
        Directory.CreateDirectory(Settings.BackupDir);
        using var open = new OpenFileDialog
        {
            Title = "Restore ROM: pick a ROM backup or ROM dump",
            Filter = "ROM file (*.bin; *.rom)|*.bin;*.rom|All files (*.*)|*.*",
            InitialDirectory = Settings.BackupDir,
        };
        if (open.ShowDialog(this) != DialogResult.OK) return;

        byte[] file;
        try { file = File.ReadAllBytes(open.FileName); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Cannot read the file:{nl}{e.Message}", "Restore ROM", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        // a 512 KB backup from Xplorer Link, or a dump of the chip itself (256 KB or 384 KB)
        if (XplorerRom.ToFullImage(file) is not { } image)
        {
            MessageBox.Show(this, $"This is not an Xplorer ROM file: it has {file.Length:N0} bytes. A ROM backup from " +
                                  $"Xplorer Link has 512 KB, a chip dump 256 KB or 384 KB.",
                "Restore ROM", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        int info = XplorerRom.FindInfo(image);
        if (info < 0)
        {
            MessageBox.Show(this, "No Xplorer information block found in this file: it does not look like an Xplorer ROM. Not restoring.",
                "Restore ROM", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        string fileRelease = CartInfo.Parse(image.AsSpan(info, XplorerClient.InfoLength).ToArray()).Release ?? "unknown release";
        string listText;
        try
        {
            var l = CheatList.FromRom(image);
            listText = $"{l.Games.Count} games, {l.CheatCount} cheats, {l.CodeCount} codes";
        }
        catch (XplorerException) { listText = "no readable cheat list"; }

        string cartRelease = _client?.Info?.Release ?? "unknown";
        bool otherRelease = !string.Equals(cartRelease, fileRelease, StringComparison.Ordinal);
        if (MessageBox.Show(this,
                $"Burn this ROM backup into the cartridge?{nl}{nl}" +
                $"{Path.GetFileName(open.FileName)} ({file.Length / 1024} KB){nl}{fileRelease}, {listText}{nl}{nl}" +
                (otherRelease
                    ? $"WARNING: the cartridge reports \"{cartRelease}\", the file is \"{fileRelease}\". " +
                      $"Only restore a backup of this cartridge.{nl}{nl}"
                    : "") +
                $"1. The current ROM is read and saved as a backup (about 1 minute).{nl}" +
                $"2. The file is sent and burned into the flash, byte for byte.{nl}" +
                $"3. You press RESET on the PS1, then the whole ROM is read back to check it.{nl}{nl}" +
                $"The PS1 must be in the Xplorer main menu. Do NOT switch the PS1 off and do NOT unplug the adapter " +
                $"until the app says the flash is burned.",
                "Restore ROM", MessageBoxButtons.OKCancel, otherRelease ? MessageBoxIcon.Error : MessageBoxIcon.Warning,
                otherRelease ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1) != DialogResult.OK)
            return;

        (string Backup, string Reply)? burned = null;
        await RunAsync("Restoring ROM", (c, p, ct) =>
        {
            void Status(string s) => BeginInvoke(() => SetStatus(s));
            if (c.GetState(ct) != CartState.Menu)
                throw new XplorerException("The PS1 is not in the Xplorer menu. Go to the Xplorer main menu and try again.");

            Status("Step 1/3: reading the current ROM for the backup...");
            var current = c.GetMem(XplorerClient.RomAddress, XplorerClient.RomLength, p, ct);
            var backup = Path.Combine(Settings.BackupDir, $"rom_before_restore_{DateTime.Now:yyyyMMdd_HHmmss}.bin");
            File.WriteAllBytes(backup, current);

            // the file must be for the same flash chip (256 KB chips mirror at 40000h, the FX carts have 384 KB)
            int chipEnd = XplorerRom.ChipEnd(current);
            if (XplorerRom.ChipEnd(image) != chipEnd)
                throw new XplorerException($"The file is for another flash size (chip end {XplorerRom.ChipEnd(image):X5}h, " +
                                           $"this cartridge {chipEnd:X5}h). Not restoring.");
            AppLog.Write($"Restore: {Path.GetFileName(open.FileName)} ({fileRelease}) to {c.Info?.Release}, " +
                         $"chip end {chipEnd:X5}h, backup {Path.GetFileName(backup)}");
            if (image.AsSpan(0, chipEnd).SequenceEqual(current.AsSpan(0, chipEnd)))
                return () => SetStatus("The cartridge already has exactly this ROM: nothing to restore.");

            Status("Step 2/3: sending the ROM (do not switch off)...");
            int burnLength = BurnLength(chipEnd);
            AppLog.Write($"Restore: burning {burnLength / 1024} KB");
            var offset = new Progress<int>(n => p.Report(XplorerClient.RomLength + (int)((long)n * XplorerClient.RomLength / burnLength)));
            var reply = c.BurnRom(XplorerRom.ForBurn(image), offset, () => Status("Step 2/3: burning the flash (do not switch off)..."), ct, burnLength);
            return () => burned = (backup, reply);
        }, 2 * XplorerClient.RomLength);

        if (burned is not { } b) return;
        SetDisconnected("Not connected (reset the PS1)");
        UpdateUi();
        SetStatus($"Burn finished (cartridge replied {b.Reply}). Press RESET on the PS1.");
        if (MessageBox.Show(this,
                $"The flash has been burned (the cartridge replied \"{b.Reply}\").{nl}{nl}" +
                $"Step 3/3: press RESET on the PS1 and wait for the Xplorer main menu. Then click OK: " +
                $"the whole ROM is read back to check it (about 1 minute).",
                "Restore ROM", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
        {
            SetStatus("Restore not checked yet. Connect and use Download Cheats to check the list.");
            return;
        }
        await CheckUploadAsync(image, b.Backup, b.Reply, "Restore ROM");
    }

    /// <summary>After an upload (or a restore) and a PS1 reset: connect again, read the whole ROM and compare.</summary>
    private async Task CheckUploadAsync(byte[] image, string backup, string reply, string title = "Upload Cheats")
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
            // Only the flash chip counts. Above it the 512 KB read sees no flash: on a 2.008 cartridge
            // the first byte of every 16 KB block from 60000h reads differently each time.
            int chipEnd = Math.Min(XplorerRom.ChipEnd(image), Math.Min(image.Length, back.Length));
            // The 3.x / 4.x firmware writes its own settings into the information block (+40h..+5Fh) at the
            // first start after a burn; a fresh ROM dump has 00 there. Those bytes are not burn errors.
            int info = XplorerRom.FindInfo(image);
            bool FirmwareSettings(int i) => info >= 0 && i >= info + 0x40 && i < info + 0x60 && image[i] == 0;
            var bad = Enumerable.Range(0, chipEnd).Where(i => back[i] != image[i] && !FirmwareSettings(i)).ToList();
            int settings = Enumerable.Range(0, chipEnd).Count(i => back[i] != image[i] && FirmwareSettings(i));
            int outside = Enumerable.Range(chipEnd, Math.Min(image.Length, back.Length) - chipEnd).Count(i => back[i] != image[i]);
            int wrong = bad.Count;
            string where = string.Join(", ", bad.Take(8).Select(i => $"{i:X5}h"));
            AppLog.Write($"Upload check (chip 00000h..{chipEnd:X5}h): {wrong} wrong byte(s)" +
                         (wrong > 0 ? $" at {string.Join(", ", bad.Take(32).Select(i => $"{i:X5}h={back[i]:X2}/{image[i]:X2}"))}" : "") +
                         (settings > 0 ? $"; {settings} settings byte(s) at {info + 0x40:X5}h written by the firmware (ignored)" : "") +
                         $"; {outside} different byte(s) above the chip (ignored)");
            if (wrong > 0)
                File.WriteAllBytes(Path.Combine(Settings.BackupDir, $"rom_after_upload_{DateTime.Now:yyyyMMdd_HHmmss}.bin"), back);
            return () =>
            {
                if (wrong == 0)
                {
                    try { CheatStore.SetDownloaded(CheatList.FromRom(image), image); }
                    catch (XplorerException) { }       // a restored ROM without a readable list
                    SetStatus($"{title}: done and checked, the ROM is exactly right. Backup: {Path.GetFileName(backup)}");
                    MessageBox.Show(this,
                        (title == "Upload Cheats" ? "The cheat list is on the cartridge and the whole ROM has been checked: it is exactly right." : "The ROM is restored and the whole ROM has been checked: it is exactly right.") +
                        (reply == "OF" ? "" : $"{nl}(The cartridge replied \"{reply}\", but the flash is correct.)") +
                        $"{nl}{nl}Backup of the old ROM:{nl}{backup}",
                        title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    SetStatus($"{title} FAILED: {wrong} bytes in the flash are wrong (reply {reply}).");
                    MessageBox.Show(this,
                        $"The check found {wrong} wrong bytes in the flash (reply \"{reply}\"), at {where}" +
                        $"{(wrong > 8 ? ", ..." : "")}.{nl}{nl}Details are in {Settings.LogFile}.{nl}{nl}" +
                        $"Do NOT switch the PS1 off. Try {title} again; the backup of the old ROM is:{nl}{backup}",
                        title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
        }, XplorerClient.RomLength);
    }

    // ------------------------------------------------------------ trainer search

    private const int MaxListed = 500;

    private SearchSize SelectedSize => _sizeBox.SelectedIndex switch
    {
        0 => SearchSize.Byte,
        2 => SearchSize.Dword,
        _ => SearchSize.Word,
    };

    private async Task BeginSearchAsync()
    {
        var nl = Environment.NewLine;
        if (_search is not null && MessageBox.Show(this, "Start a new search? The current possibilities are lost.", "Begin",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        if (!_beginExplained)
        {
            if (MessageBox.Show(this,
                    $"Begin reads all 2 MB of PS1 RAM. The cartridge is slow at this (about 3.5 KB/s), " +
                    $"so it takes about 10 minutes. The next step reads it once more; after that only the " +
                    $"addresses that are left are read, which takes seconds.{nl}{nl}" +
                    $"The game must be running (not the Xplorer menu).",
                    "Begin", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
                return;
            _beginExplained = true;
        }

        var size = SelectedSize;
        await RunAsync("Begin: reading 2 MB of RAM", (c, p, ct) =>
        {
            RequireGame(c, ct);
            var sw = Stopwatch.StartNew();
            var ram = c.TurboGetMem(MemorySearch.RamBase, MemorySearch.RamSize, p, ct);
            var secs = sw.Elapsed.TotalSeconds;
            var search = MemorySearch.Begin(size, ram);
            var saved = SaveSearch(search);
            return () =>
            {
                _search = search;
                ShowResults();
                if (saved is not null) SetStatus(saved);
                else SetStatus($"Search started ({(int)size * 8} bit) in {secs:F0} s. Change the value in the game, then pick Greater, Less, ...");
            };
        }, MemorySearch.RamSize);
    }

    private async Task SearchStepAsync(SearchOp op)
    {
        var search = _search;
        if (search is null || search.Count == 0)
        {
            // as X-Link: Value / Ranged can start a search without Begin (one 2 MB read instead of two)
            if (op is not (SearchOp.Value or SearchOp.Range)) return;
            if (!_beginExplained)
            {
                if (MessageBox.Show(this,
                        "This first search reads all 2 MB of PS1 RAM. The cartridge is slow at this (about 3.5 KB/s), " +
                        "so it takes about 10 minutes. After that only the addresses that are left are read, which takes seconds." +
                        Environment.NewLine + Environment.NewLine + "The game must be running (not the Xplorer menu).",
                        op == SearchOp.Value ? "Value" : "Ranged", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
                    return;
                _beginExplained = true;
            }
            search = MemorySearch.StartWithoutSnapshot(SelectedSize);
        }
        uint a = 0, b = 0;
        if (op is SearchOp.Value or SearchOp.Range)
        {
            using var dlg = new ValueDialog(op == SearchOp.Range, search.Size);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            (a, b) = (dlg.A, dlg.B);
        }

        var plan = search.ReadPlan();
        int total = plan.Sum(r => r.Length);
        await RunAsync($"{op}: reading {total / 1024.0:F1} KB in {plan.Count} parts", (c, p, ct) =>
        {
            RequireGame(c, ct);
            var sw = Stopwatch.StartNew();
            var ram = new SparseRam();
            int done = 0;
            foreach (var (offset, length) in plan)
            {
                int before = done;
                var part = c.TurboGetMem(MemorySearch.RamBase + (uint)offset, length,
                    new Progress<int>(n => p.Report(before + n)), ct);
                ram.Add(offset, part);
                done += length;
            }
            int was = search.Count;
            search.Apply(op, ram, a, b);
            var secs = sw.Elapsed.TotalSeconds;
            var saved = SaveSearch(search);
            return () =>
            {
                _search = search;
                ShowResults();
                if (saved is not null) SetStatus(saved);
                else SetStatus($"{op}: {was:N0} -> {search.Count:N0} possibilities ({total / 1024.0:F1} KB read in {secs:F1} s)");
            };
        }, Math.Max(1, total));
    }

    /// <summary>
    /// Clear: throw the current search away without reading anything (after a wrong step there is no undo;
    /// Begin would read all 2 MB again). Asks first when the search has had a step.
    /// </summary>
    private void ClearSearch()
    {
        if (_search is not { } s) return;
        if (s.Steps > 0 && MessageBox.Show(this,
                $"Clear the search? The {s.Count:N0} possibilities after {s.Steps} step(s) are lost.",
                "Clear", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        _search = null;
        try { File.Delete(Settings.SearchFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        ShowResults();
        SetStatus("Search cleared. Begin starts a new one; Value or Ranged start one straight away (without Begin).");
    }

    /// <summary>Saves the search state for the next session; returns an error text or null.</summary>
    private static string? SaveSearch(MemorySearch search)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Settings.SearchFile)!);
            var tmp = Settings.SearchFile + ".tmp";
            using (var f = File.Create(tmp)) search.Save(f);
            File.Move(tmp, Settings.SearchFile, overwrite: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"The search could not be saved ({e.Message}); it still works until the program closes.";
        }
    }

    /// <summary>At start: offer to continue the search from the last session.</summary>
    private void OfferResumeSearch()
    {
        var file = new FileInfo(Settings.SearchFile);
        if (!file.Exists) return;
        MemorySearch search;
        try
        {
            using var f = file.OpenRead();
            search = MemorySearch.Load(f);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            SetStatus($"The saved search could not be read ({e.Message}).");
            return;
        }
        var nl = Environment.NewLine;
        string what = search.Steps == 0 && search.NeedsValue
            ? "a search without steps"
            : search.Steps == 0
                ? "a search right after Begin (2 MB snapshot)"
                : $"{search.Count:N0} possibilities after {search.Steps} step(s)";
        var answer = MessageBox.Show(this,
            $"Continue the search from {file.LastWriteTime:d MMM HH:mm}?{nl}{nl}" +
            $"{(int)search.Size * 8} bit, {what}.{nl}{nl}" +
            "This only makes sense when the same game is still running (the addresses can differ " +
            "after the game was restarted). No starts fresh; the saved search is then deleted.",
            "Search", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes)
        {
            _search = search;
            _sizeBox.SelectedIndex = search.Size switch { SearchSize.Byte => 0, SearchSize.Dword => 2, _ => 1 };
            ShowResults();
            SetStatus($"Search restored: {(int)search.Size * 8} bit, {search.Count:N0} possibilities.");
        }
        else
        {
            try { file.Delete(); } catch (IOException) { }
        }
    }

    private static void RequireGame(XplorerClient c, CancellationToken ct)
    {
        if (c.GetState(ct) != CartState.Game)
            throw new XplorerException("The PS1 is not in a game. Start the game first (the search reads the game's RAM).");
    }

    private void ShowResults()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        if (_search is { } s)
        {
            _possibilities.Text = s.Count.ToString("N0");
            if (s.Steps == 0)
            {
                _list.Items.Add(new ListViewItem(["", "", "Search started: change the value in the game, then compare."]));
            }
            else if (s.Count == 0)
            {
                _list.Items.Add(new ListViewItem(["", "", "Nothing left. Press Clear (or Begin) to start again."]));
            }
            else if (s.Count > MaxListed)
            {
                _list.Items.Add(new ListViewItem(["", "", $"{s.Count:N0} possibilities: compare again to get below {MaxListed}."]));
            }
            else
            {
                int digits = (int)s.Size * 2;
                string Fmt(uint v) => $"{v.ToString("X" + digits)} ({v})";
                foreach (var hit in s.Hits(MaxListed))
                {
                    _list.Items.Add(new ListViewItem([
                        $"{hit.Address:X8}", Fmt(hit.Value),
                        string.Join("  ", hit.History.Reverse().Take(8).Select(Fmt)),
                    ]) { Tag = hit });
                }
            }
        }
        else
        {
            _possibilities.Text = "";
        }
        _list.EndUpdate();
        UpdateUi();
    }

    private SearchHit? SelectedHit => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as SearchHit? : null;

    /// <summary>Writes a new value to the selected address now (SetMem 5753h) and reads it back.</summary>
    private async Task SetSelectedValueAsync()
    {
        if (SelectedHit is not { } hit || _search is null || _client is null) return;
        var size = _search.Size;
        using var dlg = new SetValueDialog(hit.Address, hit.Value, size);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        uint v = dlg.Value;
        var data = new byte[(int)size];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(v >> (8 * i));   // little endian
        var item = _list.SelectedItems[0];
        await RunAsync("Writing value", (c, _, ct) =>
        {
            c.SetMem(hit.Address, data, null, ct);
            var back = c.TurboGetMem(hit.Address, data.Length, null, ct);
            uint now = 0;
            for (int i = 0; i < back.Length; i++) now |= (uint)back[i] << (8 * i);
            return () =>
            {
                item.SubItems[1].Text = $"{now.ToString("X" + data.Length * 2)} ({now})";
                SetStatus(now == v
                    ? $"Wrote {v} at {hit.Address:X8}, read back OK"
                    : $"Wrote {v} at {hit.Address:X8}, but it reads {now} now: the game changed it again");
            };
        });
    }

    private void CopySelectedCode()
    {
        if (SelectedHit is not { } hit || _search is null) return;
        Clipboard.SetText(string.Join(Environment.NewLine, MemorySearch.CodesFor(hit.Address, hit.Value, _search.Size)));
        SetStatus("Code copied to the clipboard");
    }

    private void AddSelectedToCheats()
    {
        if (SelectedHit is not { } hit || _search is null) return;
        AddCheatFor(this, hit.Address, hit.Value, _search.Size, _lastGame, null);
    }

    /// <summary>Adds a cheat that keeps <paramref name="value"/> at <paramref name="address"/> to the cheat list.</summary>
    public void AddCheatFor(IWin32Window owner, uint address, uint value, SearchSize size, string? gameName, string? name)
    {
        var games = CheatStore.List?.Games.Select(g => g.Name) ?? [];
        using var dlg = new AddCheatDialog(address, value, size, games, gameName ?? _lastGame, name);
        if (dlg.ShowDialog(owner) != DialogResult.OK) return;

        if (CheatStore.List is null) CheatStore.SetOpened(new CheatList());
        var list = CheatStore.List!;
        var game = list.Games.FirstOrDefault(g => string.Equals(g.Name, dlg.GameName, StringComparison.OrdinalIgnoreCase));
        if (game is null)
        {
            game = new CheatGame(dlg.GameName);
            int at = list.Games.FindIndex(g => string.Compare(g.Name, game.Name, StringComparison.OrdinalIgnoreCase) > 0);
            list.Games.Insert(at < 0 ? list.Games.Count : at, game);
        }
        if (game.Cheats.Count >= CheatList.MaxItems)
        {
            MessageBox.Show(owner, $"\"{game.Name}\" already has {CheatList.MaxItems} cheats.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var cheat = new Cheat(dlg.CheatName);
        cheat.Codes.AddRange(dlg.Codes);
        game.Cheats.Add(cheat);
        _lastGame = game.Name;
        CheatStore.SetOpened(list);   // refreshes an open editor; marks the list as edited
        SetStatus($"Added \"{cheat.Name}\" to {game.Name}. Use Upload Cheats to put it on the cartridge.");
    }

    private void ShowMemoryCard()
    {
        if (_cardForm is { IsDisposed: false })
        {
            if (_cardForm.WindowState == FormWindowState.Minimized) _cardForm.WindowState = FormWindowState.Normal;
            _cardForm.Activate();
            return;
        }
        _cardForm = new MemoryCardForm(this);
        _cardForm.Show(this);
    }

    private void ShowWatch()
    {
        if (_watchForm is { IsDisposed: false })
        {
            if (_watchForm.WindowState == FormWindowState.Minimized) _watchForm.WindowState = FormWindowState.Normal;
            _watchForm.Activate();
            return;
        }
        _watchForm = new WatchForm(this);
        _watchForm.Show(this);
    }

    /// <summary>Search list: put the selected address in the watch list, optionally locked.</summary>
    private void AddSelectedToWatch(bool lockIt)
    {
        if (SelectedHit is not { } hit || _search is null) return;
        var size = _search.Size;
        var entry = WatchStore.Entries.FirstOrDefault(e => e.Address == hit.Address && e.Size == size);
        if (entry is null)
        {
            var games = WatchStore.Games.Concat(CheatStore.List?.Games.Select(g => g.Name) ?? []).Distinct(StringComparer.OrdinalIgnoreCase);
            var proposal = new WatchEntry { Address = hit.Address, Size = size };
            using var dlg = new WatchEntryDialog("Add to Watch", proposal, games, WatchStore.LastGame ?? _lastGame);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            entry = new WatchEntry { Game = dlg.GameName, Name = dlg.EntryName, Address = dlg.Address, Size = dlg.ValueSize };
            WatchStore.SetValue(entry, hit.Value);
            WatchStore.Add(entry);
        }
        ShowWatch();
        _watchForm?.ShowGame(entry.Game);
        if (lockIt) LockWithDialog(_watchForm ?? (IWin32Window)this, entry);
    }

    /// <summary>Asks for the value and locks the entry at it.</summary>
    public void LockWithDialog(IWin32Window owner, WatchEntry e)
    {
        using var dlg = new SetValueDialog("Lock Value",
            $"Keep {e.Address:X8}h ({(int)e.Size * 8} bit) at this value: it is written again 5 times a second " +
            "while the program is connected. Unlock it in the Watch window.",
            e.Locked ? e.LockValue : e.Current ?? 0, e.Size);
        if (dlg.ShowDialog(owner) != DialogResult.OK) return;
        e.LockValue = dlg.Value;
        e.Locked = true;
        WatchStore.Update();
        SetStatus($"{e.Name} locked at {e.Format(e.LockValue)}");
    }

    /// <summary>Starts or stops the lock timer when locks are added or removed.</summary>
    private void SyncLocks()
    {
        bool any = WatchStore.LockedCount > 0;
        if (any && !_lockTimer.Enabled) _lockTimer.Start();
        else if (!any) _lockTimer.Stop();
    }

    /// <summary>Writes all locked values once (a background write, skipped while something else runs).</summary>
    private async Task WriteLocksAsync()
    {
        if (_client is null || _busy) return;
        var writes = WatchStore.Entries.Where(e => e.Locked)
            .Select(e => new MemoryWrite(e.Address, CheatPoke.Bytes(e.LockValue, e.Size))).ToList();
        if (writes.Count == 0) return;
        await RunAsync("", (c, _, ct) =>
        {
            foreach (var w in writes) c.SetMem(w.Address, w.Data, null, ct);
            return () => { };
        }, quiet: true);
    }

    /// <summary>Writes one value now (Watch: Set Value) and reads it back.</summary>
    public async Task WriteValueAsync(WatchEntry e, uint value)
    {
        var data = CheatPoke.Bytes(value, e.Size);
        await RunAsync("Writing value", (c, _, ct) =>
        {
            c.SetMem(e.Address, data, null, ct);
            var now = CheatPoke.Value(c.TurboGetMem(e.Address, data.Length, null, ct), 0, e.Size);
            return () =>
            {
                WatchStore.SetValue(e, now);
                WatchStore.RaiseValuesRead();
                SetStatus(now == value
                    ? $"Wrote {value} at {e.Address:X8}, read back OK"
                    : $"Wrote {value} at {e.Address:X8}, but it reads {now} now: the game changed it again (use Lock Value)");
            };
        });
    }

    /// <summary>
    /// Runs cheat code steps once (Edit Cheats: Test now): each condition is read first, the write is
    /// done only when they all hold. Returns (written, skipped), or null when it failed.
    /// </summary>
    public async Task<(int Written, int Skipped)?> PokeAsync(List<PokeStep> steps, string what)
    {
        (int, int)? result = null;
        await RunAsync(what, (c, _, ct) =>
        {
            int written = 0, skipped = 0;
            foreach (var s in steps)
            {
                bool all = true;
                foreach (var k in s.Conditions)
                {
                    var now = (ushort)CheatPoke.Value(c.TurboGetMem(k.Address, 2, null, ct), 0, SearchSize.Word);
                    if (!k.Holds(now)) { all = false; break; }
                }
                if (!all) { skipped++; continue; }
                c.SetMem(s.Write.Address, s.Write.Data, null, ct);
                written++;
            }
            return () =>
            {
                result = (written, skipped);
                SetStatus($"{what}: {written} write(s) done" + (skipped > 0 ? $", {skipped} skipped (condition not met)" : ""));
            };
        });
        return result;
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
        _cheatForm = new CheatForm(this);
        _cheatForm.Show(this);
    }

    /// <summary>
    /// Dump BIOS: reads BFC00000h-BFC7FFFFh (every block checked by the cartridge's checksum), takes the CRC-32
    /// and looks it up in the FreePSXBoot folder's image names (a known good BIOS); then saves it as .bin.
    /// </summary>
    private async Task DumpBiosAsync()
    {
        byte[]? data = null;
        BiosInfo? info = null;
        await RunAsync("Reading the PS1 BIOS (512 KB)", (c, p, ct) =>
        {
            var i = c.ReadBiosInfo(ct);
            var d = c.ReadBios(p, ct);
            return () => { info = i; data = d; };
        }, PsxBios.Size);
        if (data is null || info is null) return;

        uint crc = PsxBios.Crc32(data);
        AppLog.Write($"PS1 BIOS dumped: {info} CRC-32 {crc:x8}");
        string known;
        string? folder = Settings.FreePsxBootFolder;
        try
        {
            var match = folder is not null && Directory.Exists(folder) ? FreePsxBoot.Find(folder, crc).FirstOrDefault() : null;
            known = match is not null
                ? $"Known BIOS: the FreePSXBoot list has {match.BiosVersion} {match.Region} ({match.BiosDate}) with this CRC-32, so the dump is good."
                : "This CRC-32 is not in the FreePSXBoot folder's list" + (folder is null ? " (no folder chosen yet)" : "") +
                  ": the dump may still be good. Dump it again and compare the CRC-32 to be sure.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            known = $"The FreePSXBoot folder could not be read ({e.Message}).";
        }
        SetStatus($"PS1 BIOS {info.Version} {info.Region} read: CRC-32 {crc:x8}");

        string name = $"ps1_bios_{info.Version}{info.Region}_{crc:x8}.bin";
        if (MessageBox.Show(this,
                $"PS1 BIOS: {info}{Environment.NewLine}{info.VersionText}{Environment.NewLine}" +
                $"CRC-32: {crc:x8}{Environment.NewLine}{Environment.NewLine}{known}{Environment.NewLine}{Environment.NewLine}" +
                "Save it as a file? (For your own use only, such as an emulator: the BIOS is Sony's.)",
                "Dump BIOS", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
            return;
        using var dlg = new SaveFileDialog
        {
            Title = "Save the PS1 BIOS",
            Filter = "Binary file (*.bin)|*.bin|All files|*.*",
            FileName = name,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try { File.WriteAllBytes(dlg.FileName, data); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not save {dlg.FileName}: {e.Message}", "Dump BIOS", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        SetStatus($"PS1 BIOS saved: {Path.GetFileName(dlg.FileName)} (CRC-32 {crc:x8})");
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
        if (e is not OperationCanceledException) AppLog.Write($"ERROR {e.GetType().Name}: {e.Message}");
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
