using System.Diagnostics;
using System.IO.Ports;

namespace SharkLink.App;

/// <summary>
/// Main window, laid out like Xplorer Link: tool buttons on top, the search result list in the
/// middle, "Search Operation" and "Control" groups below. Built in code (no designer file).
/// </summary>
internal sealed partial class MainForm : Form
{
    private const string AutoPort = "Auto";

    private readonly Panel _header = new() { BackColor = Color.Transparent };
    private readonly ComboBox _portBox = Combo(90);
    private readonly FireButton _refreshButton = new() { Text = "↻", Width = 32 };
    private readonly FireButton _connectButton = new() { Text = "Connect", Width = 96 };
    private readonly ComboBox _cartBox = Combo(100);
    private readonly Label _cartLabel = Lbl("Not connected");
    private const string CartPro = "Pro 3.x";
    private const string Cart2x = "2.0 – 2.4";
    private const string CartEq = "Equalizer";

    // tool row
    private readonly FireButton _memButton = new() { Text = "Memory" };
    private readonly FireButton _cardButton = new() { Text = "Mem Card" };
    private readonly FireButton _biosButton = new() { Text = "Dump BIOS..." };
    private readonly FireButton _infoButton = new() { Text = "Cart Info" };
    private readonly FireButton _backupsButton = new() { Text = "Backups..." };

    // search result list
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
        ReadOnly = true, Width = 90, BackColor = Theme.Field, ForeColor = Theme.AccentBright,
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
    private readonly FireButton _editCheatsButton = new() { Text = "Edit Cheats" };
    private readonly FireButton _uploadButton = new() { Text = "Upload Codes" };
    private readonly FireButton _flashButton = new() { Text = "Flash ROM..." };
    private readonly FireButton _downloadButton = new() { Text = "Download Codes", Width = 120 };

    private readonly FireProgress _progress = new();
    private readonly FireButton _cancelButton = new() { Text = "Cancel", Enabled = false, Width = 80, Height = 24 };
    private readonly Label _status = Lbl("Ready");
    private readonly ToolTip _tips = new();

    private Cartridge? _client;
    private GameShark2Session? _gs2;   // GameShark 2.0 - 2.4 (boot update link, the console waits)
    private byte[]? _gs2Rom;           // its ROM, read when connecting
    private CancellationTokenSource? _cts;
    private MemoryForm? _memForm;
    private MemoryCardForm? _cardForm;
    private CheatForm? _cheatForm;
    private bool _busy;
    private Task? _quietTask;     // a background read (Auto refresh) in progress
    private readonly ComboBox _sizeBox = Combo(80);
    private readonly ContextMenuStrip _listMenu = new();
    private MemorySearch? _search;
    private string? _lastGame;
    private bool _beginExplained;

    public event Action? BusyChanged;

    public bool Busy => _busy;
    public bool Connected => _client is not null;

    /// <summary>The connected cartridge (for what it can do; use <see cref="RunAsync"/> to talk to it).</summary>
    public Cartridge? Client => _client;

    public MainForm()
    {
        Text = "Shark Link";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(740, 790);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Font = new Font("Segoe UI", 9f);
        ForeColor = Theme.Text;
        DoubleBuffered = true;
        BackColor = Theme.Back1;
        Icon = Theme.EmblemIcon();

        // header with the title
        _header.SetBounds(0, 0, 740, 96);
        _header.Paint += (_, e) =>
        {
            Theme.PaintTitle(e.Graphics, "SHARK LINK", new RectangleF(0, 4, _header.Width, 66), 40f, emblemX: true);
            TextRenderer.DrawText(e.Graphics, "For The GameShark / Action Replay / Equalizer  ·  via LPTUSB", Font,
                new Rectangle(0, 77, _header.Width, 18), Theme.TextDim, TextFormatFlags.HorizontalCenter);
        };

        // connection row
        Place(Lbl("Adapter:"), 18, 104);
        Place(_portBox, 76, 101);
        Place(_refreshButton, 172, 100);
        Place(_cartBox, 210, 101);
        Place(_connectButton, 316, 100);
        Place(_cartLabel, 420, 104);
        _cartBox.Items.AddRange([CartPro, Cart2x, CartEq]);
        _cartBox.SelectedItem = Settings.CartType is Cart2x or CartEq ? Settings.CartType : CartPro;
        _cartBox.SelectedIndexChanged += (_, _) => Settings.CartType = _cartBox.SelectedItem as string;
        _tips.SetToolTip(_cartBox, "Pro 3.x: the Datel V3 cable protocol.\n" +
                                   "2.0 – 2.4: GameShark 2.x over the Comms Link (RP2350 adapter): main menu or a game. For the code " +
                                   "list the PS1 restarts once (press reset when asked), or, in a game, Shark Link takes over from it.\n" +
                                   "Equalizer: Datel Equalizer, the same link. Its code list is only reachable from a running game.");
        _cartLabel.ForeColor = Theme.AccentBright;

        // tool row
        Place(_memButton, 18, 142);
        Place(_infoButton, 158, 142);
        Place(_cardButton, 298, 142);
        Place(_biosButton, 438, 142);
        Place(_backupsButton, 612, 142);

        // search results
        _list.SetBounds(18, 182, 704, 330);
        _list.Columns.Add("Address", 110);
        _list.Columns.Add("Current", 90);
        _list.Columns.Add("History", _list.ClientSize.Width - 200);   // fill: no blank header area
        _list.DrawColumnHeader += DrawListHeader;
        _list.DrawItem += (_, e) => e.DrawDefault = true;
        _list.DrawSubItem += (_, e) => e.DrawDefault = true;
        Controls.Add(_list);

        // Search Operation
        var search = new FireGroup { Title = "Search Operation" };
        search.SetBounds(18, 524, 704, 100);
        AddTo(search, _beginButton, 14, 26);
        AddTo(search, Lbl("Size"), 140, 31);
        AddTo(search, _sizeBox, 176, 28);
        AddTo(search, _clearButton, 362, 26);          // above Different
        AddTo(search, Lbl("Possibilities"), 500, 31);
        AddTo(search, _possibilities, 594, 28);
        for (int i = 0; i < _searchButtons.Length; i++)
            AddTo(search, _searchButtons[i], 14 + i * 116, 62);
        Controls.Add(search);

        // Control
        var control = new FireGroup { Title = "Control" };
        control.SetBounds(18, 634, 704, 100);
        AddTo(control, _stateButton, 14, 26);
        AddTo(control, _flashButton, 153, 26);
        AddTo(control, _editCheatsButton, 292, 26);
        AddTo(control, _uploadButton, 431, 26);
        AddTo(control, _downloadButton, 570, 26);
        Controls.Add(control);

        // progress + status
        _progress.SetBounds(18, 746, 614, 12);
        Controls.Add(_progress);
        Place(_cancelButton, 642, 740);
        _status.SetBounds(18, 764, 704, 20);
        _status.AutoSize = false;
        _status.ForeColor = Theme.TextDim;
        Controls.Add(_status);
        Controls.Add(_header);

        _tips.SetToolTip(_downloadButton, "Download the code list from the GameShark (main menu). It becomes the list in Edit Cheats.");
        _tips.SetToolTip(_editCheatsButton, "View and edit the code list (kept on this PC, also works offline)");
        _tips.SetToolTip(_uploadButton, "Write the code list from Edit Cheats to the GameShark (main menu). The list on the cartridge is backed up first.");
        _tips.SetToolTip(_memButton, "Read and write memory as a hex dump (a game must be running)");
        _tips.SetToolTip(_biosButton, "Read the PS1 BIOS (512 KB from BFC00000h) and save it as a file, with its version and CRC-32 (a game must be running)");
        _tips.SetToolTip(_cardButton, "The saves on both memory cards: copy, export, import, delete, format (main menu)");
        _tips.SetToolTip(_infoButton, "Cartridge type and version (main menu)");
        _tips.SetToolTip(_stateButton, "Is the GameShark in its main menu or in a game?");
        _tips.SetToolTip(_backupsButton, "Open a backup of the cartridge's code list (made before every upload) to put it back");

        _refreshButton.Click += (_, _) => FillPorts();
        _connectButton.Click += async (_, _) => await ToggleConnectAsync();
        _infoButton.Click += async (_, _) => await ShowInfoAsync();
        _memButton.Click += (_, _) => ShowMemory();
        _cardButton.Click += (_, _) => ShowMemoryCards();
        _biosButton.Click += async (_, _) => await DumpBiosAsync();
        _backupsButton.Click += (_, _) => OpenBackup();
        _stateButton.Click += async (_, _) => await RunAsync("Getting state", (c, _, ct) =>
        {
            var m = c.GetMode(ct);
            return () =>
            {
                ShowCart();
                SetStatus(m switch
                {
                    CartMode.Menu => "The GameShark is in its main menu.",
                    CartMode.Game => "A game is running (the GameShark answers from the game).",
                    _ => "The GameShark answered with an unknown state.",
                });
            };
        });
        _downloadButton.Click += async (_, _) => await DownloadCodesAsync();
        _editCheatsButton.Click += (_, _) => ShowCheats();
        _uploadButton.Click += async (_, _) => await UploadCodesAsync();
        _flashButton.Click += async (_, _) => await FlashRomAsync();
        _tips.SetToolTip(_flashButton, "Write a whole new ROM onto a Pro 3.0 - 3.2 (main menu, command 67h): a .bin dump or an .enc upgrade file");
        _cancelButton.Click += (_, _) => _cts?.Cancel();

        // trainer search
        _sizeBox.Items.AddRange(["8 bit", "16 bit", "32 bit"]);
        _sizeBox.SelectedIndex = 0;             // 8 bit
        _tips.SetToolTip(_sizeBox, "Size of the value you look for (most games: 8 or 16 bit)");
        _tips.SetToolTip(_beginButton, "Start a new search: read the PS1 RAM (in a game)");
        _tips.SetToolTip(_clearButton, "Throw the current search away (nothing is read). Then Begin, or Value / Ranged straight away");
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
        _sizeBox.SelectedIndexChanged += (_, _) =>
        {
            if (_search is not null && (int)_search.Size != SelectedSize switch { SearchSize.Byte => 1, SearchSize.Word => 2, _ => 4 })
                SetStatus("The size applies to the next Begin.");
        };
        _listMenu.Items.Add("Set Value...", null, async (_, _) => await SetSelectedValueAsync());
        _listMenu.Items.Add("Add to Cheats...", null, (_, _) => AddSelectedToCheats());
        _listMenu.Items.Add("Copy Code", null, (_, _) => CopySelectedCode());
        _list.ContextMenuStrip = _listMenu;
        _list.DoubleClick += (_, _) => AddSelectedToCheats();
        _tips.SetToolTip(_list, "Double-click an address to add it to the code list");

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
        TextRenderer.DrawText(e.Graphics, e.Header?.Text, Font, Rectangle.Inflate(e.Bounds, -6, 0), Theme.AccentBright,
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
        bool any = connected || _gs2 is not null;
        _portBox.Enabled = !_busy && !any;
        _refreshButton.Enabled = !_busy && !any;
        _cartBox.Enabled = !_busy && !any;
        _connectButton.Enabled = !_busy;
        _connectButton.Text = any ? "Disconnect" : "Connect";
        foreach (var b in new Control[] { _infoButton, _biosButton, _stateButton })
            b.Enabled = !_busy && connected;
        _infoButton.Enabled &= _client is GameSharkClient;
        _downloadButton.Enabled = _uploadButton.Enabled = !_busy && any;
        _flashButton.Enabled = !_busy && _client is GameSharkClient { Info.Version: >= GameSharkClient.MinUpgradeVersion };
        if (_client?.Info is { SupportsCodeList: false })   // only Pro 3.1 and 3.2 have the code list commands
            _downloadButton.Enabled = _uploadButton.Enabled = false;
        _memButton.Enabled = true;              // the window itself also works offline
        _backupsButton.Enabled = !_busy;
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

    private void ShowCart()
    {
        if (_client is not { } c) return;
        _cartLabel.Text = c.Mode switch
        {
            // the port is already shown in the Adapter box
            CartMode.Menu when c.Info is { } i => i.TypeName + (i.Text.Length > 0 ? $"  ·  {i.Text}" : "") +
                                                 (i.SupportsCodeList ? "" : "  ·  no code list transfer"),
            CartMode.Menu => $"{c.Name}  ·  main menu",
            CartMode.Game => c is GameSharkClient ? "In a game" : $"{c.Name}  ·  in a game",
            _ => "Connected",
        };
    }

    private void SetDisconnected(string label)
    {
        _client?.Dispose();
        _client = null;
        _cartLabel.Text = label;
    }

    private async Task ToggleConnectAsync()
    {
        if (_gs2 is not null)
        {
            await DisconnectGs2Async();
            return;
        }
        if (_client is null && _cartBox.SelectedItem as string is Cart2x or CartEq)
        {
            await ConnectGs2MenuAsync();
            return;
        }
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
                    ? LptUsbLink.FindAdapter() ?? throw new SharkException("No LPTUSB adapter found. Is it plugged in, and are GSPro / X-Link closed?")
                    : choice;
                return GameSharkClient.Connect(port, ct);
            }, ct);
            Settings.LastPort = _client.PortName;
            ShowCart();
            SetStatus(_client.Mode == CartMode.Game ? "Connected (a game is running)" : "Connected");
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
    public Task RunAsync(string what, Func<Cartridge, IProgress<int>, CancellationToken, Action> work, int total = 0,
        bool quiet = false)
    {
        if (!quiet) return RunUserAsync(what, work, total);
        if (_client is null || _busy) return Task.CompletedTask;
        var t = RunCoreAsync(what, work, total, true);
        _quietTask = t;
        return t;
    }

    /// <summary>A user action waits for a short background read instead of being ignored.</summary>
    private async Task RunUserAsync(string what, Func<Cartridge, IProgress<int>, CancellationToken, Action> work, int total)
    {
        while (_busy && _quietTask is { IsCompleted: false } q)
        {
            try { await q; }
            catch { /* reported by that task */ }
        }
        await RunCoreAsync(what, work, total, false);
    }

    private async Task RunCoreAsync(string what, Func<Cartridge, IProgress<int>, CancellationToken, Action> work, int total,
        bool quiet)
    {
        if (_client is null || _busy) return;
        var client = _client;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IProgress<int>? progress = null;
        if (!quiet)
        {
            _progress.Value = 0;
            _progress.Maximum = Math.Max(1, total);
            progress = new Progress<int>(n => _progress.Value = n);
            SetStatus(what + "...");
        }
        _busy = true;
        if (!quiet) UpdateUi();
        try
        {
            var done = await Task.Run(() => work(client, progress!, ct), ct);
            done();
        }
        catch (OperationCanceledException e)
        {
            // GameSharkClient only cancels between whole commands: the cartridge is still in step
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

    /// <summary>Sets the progress bar's end from the worker thread (e.g. once the list size is known).</summary>
    private void SetProgressMaximum(int max) => BeginInvoke(() =>
    {
        _progress.Value = 0;
        _progress.Maximum = Math.Max(1, max);
    });

    private void StatusFromWorker(string s) => BeginInvoke(() => SetStatus(s));

    private async Task ShowInfoAsync()
    {
        await RunAsync("Reading the cartridge details", (cart, _, ct) =>
        {
            var c = (GameSharkClient)cart;
            // the BIOS version: in a game two short reads (the menu has no memory read), else the last one read
            bool fresh = false;
            if (c.GetMode(ct) == CartMode.Menu) c.GetInfo(ct);
            else if (c.Mode == CartMode.Game)
            {
                var parts = c.ReadMemory([(PsxBios.DateAddress, 4), (PsxBios.TailAddress, PsxBios.TailLength)], null, ct);
                Settings.LastBios = BiosText(PsxBios.Identify(parts[0], parts[1]), null);
                fresh = true;
            }
            return () =>
            {
                ShowCart();
                SetStatus("Ready");
                using var dlg = new InfoForm(c, Settings.LastBios, fresh);
                dlg.ShowDialog(this);
            };
        });
    }

    /// <summary>
    /// Reads the whole BIOS through 01h (in a game: BFC00000h is readable like RAM), saves it and shows
    /// its version and CRC-32. The file name says the version, region and CRC.
    /// </summary>
    private async Task DumpBiosAsync()
    {
        string dir = Path.Combine(Settings.Dir, "bios");
        Directory.CreateDirectory(dir);
        using var dlg = new SaveFileDialog
        {
            Filter = "BIOS image (*.bin)|*.bin|All files (*.*)|*.*",
            FileName = $"bios_{DateTime.Now:yyyyMMdd_HHmmss}.bin",
            InitialDirectory = dir,
            Title = "Save the PS1 BIOS",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string path = dlg.FileName;
        await RunAsync("Reading the PS1 BIOS (512 KB)", (c, p, ct) =>
        {
            RequireGame(c, ct);
            var bios = c.ReadMemory(PsxBios.Base, PsxBios.Size, p, ct);
            var info = PsxBios.Identify(bios);       // throws when the date is not a date: not a BIOS
            uint crc = PsxBios.Crc32(bios);
            File.WriteAllBytes(path, bios);
            Settings.LastBios = BiosText(info, crc);
            return () =>
            {
                string region = PsxBios.RegionName(info.Region);
                SetStatus($"BIOS {info} CRC-32 {crc:x8} saved to {path}");
                MessageBox.Show(this,
                    $"BIOS {info.Version}{(region.Length > 0 ? $", {region}" : "")}, {info.TextDate}{Environment.NewLine}" +
                    (info.VersionText.Length > 0 ? $"\"{info.VersionText}\"{Environment.NewLine}" : "") +
                    $"CRC-32: {crc:x8}{Environment.NewLine}{Environment.NewLine}Saved to {path}",
                    "PS1 BIOS", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
        }, PsxBios.Size);
    }

    /// <summary>The BIOS for Cart Info: "version, region, date|version text" (| splits the two lines).</summary>
    private static string BiosText(BiosInfo info, uint? crc)
    {
        string region = PsxBios.RegionName(info.Region);
        string line = $"{info.Version}{(region.Length > 0 ? $", {region}" : "")}, {info.TextDate}" + (crc is { } c ? $", CRC-32 {c:x8}" : "");
        return info.VersionText.Length > 0 ? line + "|" + info.VersionText : line;
    }

    private void ShowMemoryCards()
    {
        if (_cardForm is { IsDisposed: false })
        {
            _cardForm.Activate();
            return;
        }
        _cardForm = new MemoryCardForm(this);
        _cardForm.Show(this);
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

    /// <summary>The code list commands work in the main menu only, and on the Pro 3.1 and 3.2 releases only.</summary>
    private static GameSharkClient RequireMenu(Cartridge cart, CancellationToken ct)
    {
        var c = cart as GameSharkClient ?? throw new SharkException("This cartridge has no code list commands in its menu.");
        if (c.GetMode(ct) != CartMode.Menu)
            throw new SharkException("The GameShark is not in its main menu. Reset the PS1 to the GameShark menu and try again.");
        var info = c.Info ?? c.GetInfo(ct);
        if (!info.SupportsCodeList) throw new SharkException(info.CodeListRefusal);
        return c;
    }

    /// <summary>Download Codes: read the code list (7Dh), decode it and show it.</summary>
    private async Task DownloadCodesAsync()
    {
        if (CheatStore.Edited && MessageBox.Show(this,
                "Your code list on this PC has changes that are not on the cartridge." + Environment.NewLine +
                "Downloading replaces them with the list from the cartridge. Continue?" + Environment.NewLine + Environment.NewLine +
                "(Tip: use Save List... in Edit Cheats first to keep your changes.)",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        if (_client is GameShark2Client && !await StartGs2BootAsync()) return;
        if (_gs2 is not null)
        {
            await DownloadGs2Async();
            return;
        }
        await RunAsync("Downloading codes", (c, p, ct) =>
        {
            var g = RequireMenu(c, ct);
            var sw = Stopwatch.StartNew();
            var blob = g.DownloadCodes(p, SetProgressMaximum, ct);
            var secs = sw.Elapsed.TotalSeconds;
            int leftover = g.LastLeftoverBytes;
            CheatList list;
            try
            {
                list = CheatList.FromCodeBlob(blob);
            }
            catch (SharkException e)
            {
                var file = SaveBackup(blob, "codes_unreadable");
                throw new SharkException($"{e.Message} The data was saved as {file}.");
            }
            return () =>
            {
                CheatStore.SetDownloaded(list, blob);
                SetStatus($"Downloaded {list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes ({blob.Length:N0} bytes) in {secs:F1} s" +
                          (leftover > 0 ? $"; {leftover} bytes of an older list behind it were ignored (the next upload clears them)" : ""));
                ShowCheats();
            };
        }, 60000);
    }

    /// <summary>Writes a code list to the backup folder; returns the file name.</summary>
    private static string SaveBackup(byte[] blob, string prefix)
    {
        Directory.CreateDirectory(Settings.BackupDir);
        var file = Path.Combine(Settings.BackupDir, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}.bin");
        File.WriteAllBytes(file, blob);
        return file;
    }

    /// <summary>
    /// Upload Codes: download the cartridge's list as a backup, send the new list (7Ch), the cartridge
    /// writes its flash, then download it again and compare byte for byte.
    /// </summary>
    private async Task UploadCodesAsync()
    {
        if (CheatStore.List is not { } list)
        {
            MessageBox.Show(this, "There is no code list yet. Use Download Codes first, or open a file in Edit Cheats.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_cheatForm is { IsDisposed: false } && !_cheatForm.ApplyPending()) return;
        if (_client is GameShark2Client && !await StartGs2BootAsync()) return;
        if (_gs2 is not null)
        {
            await UploadGs2Async(list);
            return;
        }

        // self-check before anything is sent: encode, decode again and compare
        byte[] blob;
        try
        {
            blob = list.ToCodeBlob();
            if (blob.Length > GameSharkClient.MaxCodeListSize)
                throw new SharkException($"The list is {blob.Length:N0} bytes; the GameShark holds at most {GameSharkClient.MaxCodeListSize:N0}. Delete some cheats.");
            var check = CheatList.FromCodeBlob(blob);
            var plain = list.Clone();
            foreach (var cheat in plain.Games.SelectMany(g => g.Cheats)) cheat.IsMaster = false;
            if (!check.SameContent(plain))
                throw new SharkException("Internal check failed: the encoded list does not read back the same. Nothing was sent.");
        }
        catch (SharkException e)
        {
            MessageBox.Show(this, "The code list cannot be uploaded:" + Environment.NewLine + Environment.NewLine + e.Message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var nl = Environment.NewLine;
        if (MessageBox.Show(this,
                $"Write this code list to the GameShark?{nl}{nl}" +
                $"{list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes ({blob.Length:N0} bytes){nl}{nl}" +
                $"1. The list on the cartridge is downloaded and saved as a backup.{nl}" +
                $"2. The new list is sent and the GameShark writes it into its flash.{nl}" +
                $"3. The list is downloaded again and compared byte for byte.{nl}{nl}" +
                $"Each step takes about 15 seconds. The PS1 must be in the GameShark main menu. Do NOT switch the PS1 off " +
                $"and do NOT unplug the adapter until the app says it is done.",
                "Upload Codes", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            return;

        string? backup = null;
        await RunAsync("Uploading codes", (c, p, ct) =>
        {
            var g = RequireMenu(c, ct);

            StatusFromWorker("Step 1/3: downloading the current list for the backup...");
            var old = g.DownloadCodes(p, SetProgressMaximum, ct);
            backup = SaveBackup(old, "codes_before_upload");
            try { CheatList.FromCodeBlob(old).SaveText(Path.ChangeExtension(backup, ".txt")); }
            catch (SharkException) { /* the .bin is the backup */ }
            if (old.AsSpan().SequenceEqual(blob) && g.LastLeftoverBytes == 0)
                return () => SetStatus($"The GameShark already has this list: nothing to upload. Backup: {Path.GetFileName(backup)}");

            // the cartridge writes only the bytes it gets: pad with FFh over the end of the old list
            int clearTo = g.LastListExtent;
            StatusFromWorker("Step 2/3: sending the new list (do not switch off)...");
            SetProgressMaximum(Math.Max(blob.Length, Math.Min(clearTo, GameSharkClient.MaxCodeListSize)));
            g.UploadCodes(blob, p, () => StatusFromWorker("Step 2/3: the GameShark writes its flash (do not switch off)..."), ct, clearTo);

            // the cartridge restarts the console once the flash is written: wait for its main menu
            StatusFromWorker("Step 3/3: the GameShark restarts the console; waiting for its main menu...");
            g.WaitForMenu(TimeSpan.FromSeconds(90), ct);
            StatusFromWorker("Step 3/3: downloading the list again to check it...");
            var back = g.DownloadCodes(p, SetProgressMaximum, CancellationToken.None);
            bool same = back.AsSpan().SequenceEqual(blob) && g.LastLeftoverBytes == 0;
            string? after = same ? null : SaveBackup(back, "codes_after_upload");
            return () =>
            {
                if (same)
                {
                    CheatStore.SetDownloaded(CheatList.FromCodeBlob(back), back);
                    SetStatus($"Upload done and checked: the list on the GameShark is exactly right. Backup: {Path.GetFileName(backup)}");
                    MessageBox.Show(this,
                        $"The code list is on the GameShark and has been read back: it is exactly right.{nl}{nl}" +
                        $"Backup of the old list:{nl}{backup}",
                        "Upload Codes", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    SetStatus("Upload FAILED: the list read back is not the list that was sent.");
                    MessageBox.Show(this,
                        $"The list read back from the GameShark differs from the list that was sent.{nl}{nl}" +
                        $"Do NOT switch the PS1 off. Try Upload Codes again. The old list is saved as:{nl}{backup}{nl}" +
                        $"What was read back is saved as:{nl}{after}",
                        "Upload Codes", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
        }, 60000);
    }

    /// <summary>Backups...: open a saved code list (or any list file) as the working list.</summary>
    private void OpenBackup()
    {
        Directory.CreateDirectory(Settings.BackupDir);
        using var dlg = new OpenFileDialog
        {
            Title = "Open a code list backup",
            Filter = "Code list backup (*.bin)|*.bin|GSPro code list (*.txt)|*.txt|All files|*.*",
            InitialDirectory = Settings.BackupDir,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (CheatStore.List is not null && MessageBox.Show(this,
                "Replace the code list in Edit Cheats with this backup? Upload Codes then puts it on the GameShark.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        try
        {
            var (list, rom, what) = CheatForm.LoadFile(dlg.FileName);
            CheatStore.SetOpened(list, rom);
            SetStatus($"Opened {Path.GetFileName(dlg.FileName)} ({what}): {list.Games.Count} games. Use Upload Codes to put it on the GameShark.");
            ShowCheats();
        }
        catch (Exception e) when (e is FormatException or IOException or SharkException)
        {
            MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ------------------------------------------------------------ trainer search

    private const int MaxListed = 500;

    private SearchSize SelectedSize => _sizeBox.SelectedIndex switch
    {
        0 => SearchSize.Byte,
        2 => SearchSize.Dword,
        _ => SearchSize.Word,
    };

    private bool ExplainFullRead(string title)
    {
        if (_beginExplained) return true;
        if (MessageBox.Show(this,
                $"This step reads the whole PS1 RAM (about 2 MB). The GameShark sends about 4 KB per second, " +
                $"so it takes about 8 minutes; the game stops during each 4 KB part. After the next step only the " +
                $"addresses that are left are read, which takes seconds.{Environment.NewLine}{Environment.NewLine}" +
                $"The game must be running (not the GameShark menu).",
                title, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
            return false;
        _beginExplained = true;
        return true;
    }

    private async Task BeginSearchAsync()
    {
        if (_search is not null && MessageBox.Show(this, "Start a new search? The current possibilities are lost.", "Begin",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        if (!ExplainFullRead("Begin")) return;

        var size = SelectedSize;
        await RunAsync("Begin: reading the RAM", (c, p, ct) =>
        {
            RequireGame(c, ct);
            var sw = Stopwatch.StartNew();
            var ram = c.ReadMemory(MemorySearch.RamBase, MemorySearch.RamSize, p, ct);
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
            // Value / Ranged can start a search without Begin (one full read instead of two)
            if (op is not (SearchOp.Value or SearchOp.Range)) return;
            if (!ExplainFullRead(op == SearchOp.Value ? "Value" : "Ranged")) return;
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
            // all ranges in one 01h command: one handshake and one stop of the game
            var parts = c.ReadMemory(plan.Select(r => (MemorySearch.RamBase + (uint)r.Offset, r.Length)).ToList(), p, ct);
            for (int i = 0; i < plan.Count; i++) ram.Add(plan[i].Offset, parts[i]);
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

    /// <summary>Clear: the search is thrown away (also the saved one), without reading anything.</summary>
    private void ClearSearch()
    {
        if (_search is not { } s || _busy) return;
        if (s.Steps > 0 && MessageBox.Show(this, $"Clear the search? The {s.Count:N0} possibilities after {s.Steps} step(s) are lost.",
                "Clear", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        _search = null;
        try { File.Delete(Settings.SearchFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        ShowResults();
        UpdateUi();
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
                ? "a search right after Begin (RAM snapshot)"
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

    private static void RequireGame(Cartridge c, CancellationToken ct)
    {
        if (c.GetMode(ct) != CartMode.Game)
            throw new SharkException("No game is running. Start the game from the GameShark menu first (memory can only be read in a game).");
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

    /// <summary>Writes a new value to the selected address now and reads it back.</summary>
    private async Task SetSelectedValueAsync()
    {
        if (SelectedHit is not { } hit || _search is null || _client is null) return;
        var size = _search.Size;
        using var dlg = new SetValueDialog(hit.Address, hit.Value, size);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        uint v = dlg.Value;
        var data = GameSharkCode.Bytes(v, size);
        var item = _list.SelectedItems[0];
        await RunAsync("Writing value", (c, _, ct) =>
        {
            c.WriteMemory(hit.Address, data, null, ct);
            uint now = GameSharkCode.Value(c.ReadMemory(hit.Address, data.Length, null, ct), 0, size);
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

    /// <summary>Adds a cheat that keeps <paramref name="value"/> at <paramref name="address"/> to the code list.</summary>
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
        if (game.Cheats.Count >= CheatList.MaxCheats)
        {
            MessageBox.Show(owner, $"\"{game.Name}\" already has {CheatList.MaxCheats} cheats.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var cheat = new Cheat(dlg.CheatName);
        cheat.Codes.AddRange(dlg.Codes);
        game.Cheats.Add(cheat);
        _lastGame = game.Name;
        CheatStore.SetOpened(list, CheatStore.SourceRom);   // refreshes an open editor; marks the list as edited
        SetStatus($"Added \"{cheat.Name}\" to {game.Name}. Use Upload Codes to put it on the GameShark.");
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
            RequireGame(c, ct);
            int written = 0, skipped = 0;
            foreach (var s in steps)
            {
                bool all = true;
                foreach (var k in s.Conditions)
                {
                    var now = GameSharkCode.Value(c.ReadMemory(k.Address, (int)k.Size, null, ct), 0, k.Size);
                    if (!k.Holds(now)) { all = false; break; }
                }
                if (!all) { skipped++; continue; }
                c.WriteMemory(s.Write.Address, s.Write.Data, null, ct);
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
        _gs2?.Dispose();             // the console restarts into the GameShark menu
        base.OnFormClosed(e);
    }
}
