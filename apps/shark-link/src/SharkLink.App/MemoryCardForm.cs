namespace SharkLink.App;

/// <summary>
/// "Mem Card": both memory cards side by side, through the GameShark's file commands (main menu, Pro 3.2):
/// 74h list, 73h read, 78h write, 79h delete, 7Ah format, 7Bh exists. The cartridge works with whole save
/// files (the BIOS file system), not with raw card frames. Saves can be copied between the cards, exported
/// as DOS X-Link .PSX files and imported from them (the same files as Xplorer Link's Mem Card window).
/// Whole-card .mcd images go save by save (<see cref="CardImage"/>): not a raw copy of the card.
/// </summary>
internal sealed class MemoryCardForm : Form
{
    private const int CardBlocks = 15;

    private readonly MainForm _main;
    private readonly CardPanel[] _cards;
    private readonly FireButton _copyRight = new() { Text = "Copy  →", Width = 96, Enabled = false };
    private readonly FireButton _copyLeft = new() { Text = "←  Copy", Width = 96, Enabled = false };
    private readonly Label _status = new()
    {
        Dock = DockStyle.Bottom, Height = 42, Padding = new Padding(12, 4, 12, 0), BackColor = Color.Transparent, ForeColor = Theme.TextDim,
    };
    private readonly ToolTip _tips = new();

    private static string SaveDir => Path.Combine(Settings.Dir, "saves");

    public MemoryCardForm(MainForm main)
    {
        _main = main;
        Text = "Memory Card";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(1180, 540);
        MinimumSize = new Size(900, 320);
        Font = new Font("Segoe UI", 9f);
        ForeColor = Theme.Text;
        BackColor = Theme.Back1;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.CenterParent;
        Icon = Theme.EmblemIcon();

        _cards = [new CardPanel(0, _tips), new CardPanel(1, _tips)];

        var middle = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        middle.Controls.AddRange([_copyRight, _copyLeft]);
        middle.Resize += (_, _) =>
        {
            int x = (middle.Width - _copyRight.Width) / 2, y = middle.Height / 2;
            _copyRight.Location = new Point(x, y - _copyRight.Height - 6);
            _copyLeft.Location = new Point(x, y + 6);
        };

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Color.Transparent, Padding = new Padding(6, 6, 6, 0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(_cards[0], 0, 0);
        grid.Controls.Add(middle, 1, 0);
        grid.Controls.Add(_cards[1], 2, 0);
        Controls.Add(grid);
        Controls.Add(_status);

        _tips.SetToolTip(_copyRight, "Copy the selected save from slot 1 to the card in slot 2");
        _tips.SetToolTip(_copyLeft, "Copy the selected save from slot 2 to the card in slot 1");
        _copyRight.Click += async (_, _) => await CopyAsync(_cards[0], _cards[1]);
        _copyLeft.Click += async (_, _) => await CopyAsync(_cards[1], _cards[0]);
        foreach (var card in _cards)
        {
            var c = card;
            c.ReadButton.Click += async (_, _) => await ScanAsync(c);
            c.ExportButton.Click += async (_, _) => await ExportAsync(c);
            c.ImportButton.Click += async (_, _) => await ImportAsync(c);
            c.DeleteButton.Click += async (_, _) => await DeleteAsync(c);
            c.FormatButton.Click += async (_, _) => await FormatAsync(c);
            c.SaveImageButton.Click += async (_, _) => await SaveImageAsync(c);
            c.WriteImageButton.Click += async (_, _) => await WriteImageAsync(c);
            c.List.DoubleClick += async (_, _) => await ExportAsync(c);
            c.List.SelectedIndexChanged += (_, _) => SyncButtons();
        }
        _main.BusyChanged += SyncButtons;
        FormClosed += (_, _) =>
        {
            _main.BusyChanged -= SyncButtons;
            foreach (var c in _cards) c.DisposeIcons();
            // GameShark 2.x: back from its memory card screen to the main menu
            if (_main.Client is { CardListIsSlow: true } && !_main.Busy)
                _ = _main.RunAsync("Leaving the memory card screen", (c, _, ct) =>
                {
                    c.EndCardSession(ct);
                    return () => _main.SetStatus("Memory card screen closed: the GameShark is in its main menu.");
                });
        };

        _status.Text = _main.Client is { CardListIsSlow: true }
            ? $"{_main.Client.Name}: the PS1 must be in the cartridge's main menu; it shows its memory card screen while this window is open. " +
              "Reading a card reads every save (about 3 s per block). No Delete / Format on this cartridge."
            : "The PS1 must be in the GameShark main menu. Take FreePSXBoot memory cards out first: with one in a slot " +
              "the PS1 hangs when the GameShark reads the cards.";
        SyncButtons();
        Shown += async (_, _) => await ScanAsync(_cards);
    }

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackground(e.Graphics, ClientRectangle);

    private void SyncButtons()
    {
        bool ready = _main.Connected && !_main.Busy;
        var cart = _main.Client;
        foreach (var c in _cards) c.SyncButtons(ready, cart?.CanDeleteCardFiles ?? true, cart?.CanFormatCards ?? true);
        _copyRight.Enabled = ready && _cards[0].Selected is not null && _cards[1].Saves is not null;
        _copyLeft.Enabled = ready && _cards[1].Selected is not null && _cards[0].Saves is not null;
    }

    // ---- card access (all on the worker thread) ----

    private const string NotInMenu =
        "The memory cards can only be used in the GameShark main menu. Reset the PS1 to the GameShark menu, then try again.";

    private static void RequireMenu(Cartridge c, CancellationToken ct)
    {
        if (c.GetMode(ct) != CartMode.Menu) throw new SharkException(NotInMenu);
    }

    /// <summary>
    /// The saves on a card with their titles and icons, or the text to show instead (no card, not ready).
    /// 74h also sets up the card BIOS on the cartridge, so every action starts with it.
    /// </summary>
    private static (List<CardSave>? Saves, string? Message) ReadCard(Cartridge c, int slot, CancellationToken ct)
    {
        var files = c.ListCardFiles(slot, ct);
        if (files is null)
        {
            // FFh: no card, or a card the cartridge has not counted as ready (see ListCardFiles)
            bool hasFiles = c.CardFileExists(slot, "*", ct);
            return (null, hasFiles
                ? $"The GameShark has not seen this card since the PS1 was switched on: pull it out of slot {slot + 1}, put it back, then Read Card."
                : $"No memory card in slot {slot + 1}. If there is one: pull it out, put it back, then Read Card (the GameShark only sees a card once it has been put in while its menu runs).");
        }
        var saves = new List<CardSave>();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            if (f.IsFreePsxBoot || f.Size <= 0 || f.Size % GameSharkClient.CardBlock != 0)
            {
                saves.Add(f);
                continue;
            }
            saves.Add(f.WithHeader(c.ReadCardFile(slot, f.Name, CardSave.HeaderSize, ct: ct)));
        }
        return (saves, null);
    }

    /// <summary>Lists the card again and finds a save by name (the card may have changed since it was shown).</summary>
    private static CardSave? Find(Cartridge c, int slot, string name, CancellationToken ct)
    {
        var files = c.ListCardFiles(slot, ct)
                    ?? throw new SharkException($"The GameShark no longer sees the card in slot {slot + 1}. Read Card again.");
        return files.FirstOrDefault(f => f.Name == name);
    }

    private static byte[] ReadSave(Cartridge c, int slot, CardSave save, IProgress<int>? progress, CancellationToken ct)
    {
        if (Find(c, slot, save.Name, ct) is not { } now)
            throw new SharkException($"{save.Name} is no longer on the card in slot {slot + 1}. Read Card again.");
        var data = c.ReadCardFile(slot, now.Name, now.Size, progress, ct);
        if (data[0] != 'S' || data[1] != 'C')
            throw new SharkException($"{save.Name} does not start with \"SC\": it did not read correctly. Try again.");
        return data;
    }

    /// <summary>
    /// Writes a save (the cartridge deletes a save with the same name first), reads it back and compares.
    /// Progress: data.Length to send, then data.Length to read back.
    /// </summary>
    private static void WriteSave(Cartridge c, int slot, string name, byte[] data, IProgress<int> progress, CancellationToken ct)
    {
        int r = c.WriteCardFile(slot, name, data, progress, ct: ct);
        if (r != 0)
            throw new SharkException(r switch
            {
                3 => $"The card in slot {slot + 1} could not make the file {name} (card full?). Read Card to see it as it is now.",
                2 => $"The card in slot {slot + 1} could not open {name} for writing. Read Card to see it as it is now.",
                _ => $"Not all of {name} was written to the card in slot {slot + 1}. Read Card, then try again.",
            });
        var back = c.ReadCardFile(slot, name, data.Length, new Offset(progress, data.Length), CancellationToken.None);
        if (!back.AsSpan().SequenceEqual(data))
            throw new SharkException($"{name} reads back different after writing to slot {slot + 1}. Try again.");
    }

    private sealed class Offset(IProgress<int> inner, int add) : IProgress<int>
    {
        public void Report(int value) => inner.Report(add + value);
    }

    // ---- actions ----

    /// <summary>Reads the cards (both when the window opens). Problems are shown in the card's panel.</summary>
    private async Task ScanAsync(params CardPanel[] cards)
    {
        if (!_main.Connected || _main.Busy)
        {
            foreach (var c in cards) if (c.Saves is null) c.ShowMessage(_main.Connected ? "Busy: click Read Card." : "Not connected.");
            return;
        }
        string what = cards.Length == 1 ? $"Reading the memory card in slot {cards[0].Slot + 1}" : "Reading the memory cards";
        if (_main.Client is { CardListIsSlow: true }) what += " (every save, about 3 s per block)";
        await _main.RunAsync(what, (c, p, ct) =>
        {
            c.RefreshCards(ct);
            if (c.GetMode(ct) != CartMode.Menu)
                return () =>
                {
                    foreach (var card in cards) card.ShowMessage("The PS1 is not in the GameShark main menu.");
                    _main.SetStatus("Memory cards: reset the PS1 to the GameShark menu, then Read Card.");
                };
            var results = new List<Action>();
            int i = 0;
            foreach (var card in cards)
            {
                var (saves, message) = ReadCard(c, card.Slot, ct);
                results.Add(saves is null ? () => card.ShowMessage(message!) : () => card.Show(saves));
                p.Report(++i);
            }
            return () =>
            {
                foreach (var r in results) r();
                _main.SetStatus(cards.Length == 1 ? $"Memory card in slot {cards[0].Slot + 1} read." : "Memory cards read.");
            };
        }, cards.Length);
        SyncButtons();
    }

    private async Task ExportAsync(CardPanel card)
    {
        if (card.Selected is not { } save || save.IsFreePsxBoot || !_main.Connected || _main.Busy) return;
        Directory.CreateDirectory(SaveDir);
        using var dlg = new SaveFileDialog
        {
            Filter = "X-Link save (*.PSX)|*.PSX",
            FileName = CardSave.DosFileName(save.Title.Length > 0 ? save.Title : save.Name) + ".PSX",
            InitialDirectory = SaveDir,
            Title = "Export memory card save",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string path = dlg.FileName;
        int slot = card.Slot;
        await _main.RunAsync($"Reading \"{Show(save)}\" ({Blocks(save.Blocks)})", (c, p, ct) =>
        {
            RequireMenu(c, ct);
            var data = ReadSave(c, slot, save, p, ct);
            File.WriteAllBytes(path, save.ToPsxFile(data));
            return () => _main.SetStatus($"Saved \"{Show(save)}\" to {path}");
        }, save.Size);
        SyncButtons();
    }

    private async Task ImportAsync(CardPanel card)
    {
        if (card.Saves is null || !_main.Connected || _main.Busy) return;
        Directory.CreateDirectory(SaveDir);
        using var dlg = new OpenFileDialog
        {
            Filter = "X-Link save (*.PSX)|*.PSX|All files (*.*)|*.*",
            InitialDirectory = SaveDir,
            Title = $"Import a save to the card in slot {card.Slot + 1}",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string name;
        byte[] data;
        try
        {
            (name, data) = CardSave.FromPsxFile(File.ReadAllBytes(dlg.FileName));
        }
        catch (Exception e) when (e is SharkException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var save = new CardSave(name, data.Length).WithHeader(data);
        await PutAsync(card, save, data, $"{Path.GetFileName(dlg.FileName)} ({name}, {Blocks(save.Blocks)})", null);
    }

    private async Task CopyAsync(CardPanel from, CardPanel to)
    {
        if (from.Selected is not { } save || save.IsFreePsxBoot || to.Saves is null || !_main.Connected || _main.Busy) return;
        await PutAsync(to, save, null, $"\"{Show(save)}\" ({Blocks(save.Blocks)}) from slot {from.Slot + 1}", from.Slot);
    }

    /// <summary>
    /// Writes a save to a card: <paramref name="data"/> from a file, or read first from the card in
    /// <paramref name="fromSlot"/>. Checks the space and asks before replacing a save with the same name.
    /// </summary>
    private async Task PutAsync(CardPanel card, CardSave save, byte[]? data, string what, int? fromSlot)
    {
        int slot = card.Slot;
        var same = card.Saves!.FirstOrDefault(s => s.Name == save.Name);
        int free = CardBlocks - card.Saves!.Where(s => !s.IsFreePsxBoot).Sum(s => s.Blocks) + (same?.Blocks ?? 0);
        if (card.Saves!.Any(s => s.IsFreePsxBoot))
        {
            MessageBox.Show(this, $"The card in slot {slot + 1} is a FreePSXBoot card. Format it first to use it for saves.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (save.Blocks > free)
        {
            MessageBox.Show(this, $"{save.Name} needs {Blocks(save.Blocks)}; the card in slot {slot + 1} has {Blocks(free)} free.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        string nl = Environment.NewLine;
        string question = same is null
            ? $"Write {what} to the card in slot {slot + 1}?{nl}{nl}The other saves on that card are not touched."
            : $"The card in slot {slot + 1} already has a save named {save.Name} (\"{Show(same)}\").{nl}{nl}" +
              $"Replace it with {what}? The old save is deleted first: if writing fails, it is gone.";
        if (MessageBox.Show(this, question, Text, MessageBoxButtons.OKCancel,
                same is null ? MessageBoxIcon.Question : MessageBoxIcon.Warning,
                same is null ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return;

        int size = save.Size;
        int readFirst = fromSlot is null ? 0 : size;
        await _main.RunAsync($"Writing {save.Name} to slot {slot + 1}", (c, p, ct) =>
        {
            RequireMenu(c, ct);
            var bytes = data;
            if (fromSlot is int src)
            {
                if (c.ListCardFiles(src, ct) is null)
                    throw new SharkException($"The GameShark no longer sees the card in slot {src + 1}. Read Card again.");
                bytes = ReadSave(c, src, save, p, ct);
            }
            if (c.ListCardFiles(slot, ct) is null)
                throw new SharkException($"The GameShark no longer sees the card in slot {slot + 1}. Read Card again.");
            WriteSave(c, slot, save.Name, bytes!, new Offset(p, readFirst), ct);
            var (saves, message) = ReadCard(c, slot, CancellationToken.None);
            return () =>
            {
                if (saves is null) card.ShowMessage(message!);
                else card.Show(saves, select: save.Name);
                _main.SetStatus($"{save.Name} written to slot {slot + 1} and checked.");
            };
        }, readFirst + 2 * size);
        SyncButtons();
    }

    private async Task DeleteAsync(CardPanel card)
    {
        if (card.Selected is not { } save || !_main.Connected || _main.Busy) return;
        int slot = card.Slot;
        if (MessageBox.Show(this,
                $"Delete \"{Show(save)}\" ({save.Name}, {Blocks(save.Blocks)}) from the card in slot {slot + 1}?" +
                $"{Environment.NewLine}{Environment.NewLine}Tip: Export... saves a copy on this PC first.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        await _main.RunAsync($"Deleting {save.Name} from slot {slot + 1}", (c, _, ct) =>
        {
            RequireMenu(c, ct);
            if (c.ListCardFiles(slot, ct) is null)
                throw new SharkException($"The GameShark no longer sees the card in slot {slot + 1}. Read Card again.");
            c.DeleteCardFile(slot, save.Name, ct);
            bool gone = !c.CardFileExists(slot, save.Name, CancellationToken.None);
            var (saves, message) = ReadCard(c, slot, CancellationToken.None);
            return () =>
            {
                if (saves is null) card.ShowMessage(message!);
                else card.Show(saves);
                _main.SetStatus(gone ? $"{save.Name} deleted from slot {slot + 1}." : $"{save.Name} is still on the card in slot {slot + 1}: the delete did not work.");
            };
        });
        SyncButtons();
    }

    private async Task FormatAsync(CardPanel card)
    {
        if (!_main.Connected || _main.Busy) return;
        int slot = card.Slot;
        int saves = card.Saves?.Count ?? 0;
        string lose = card.Saves is null
            ? "Everything on it is lost."
            : saves == 0 ? "The card has no saves." : $"All {saves} save{(saves == 1 ? "" : "s")} on it will be lost.";
        if (MessageBox.Show(this,
                $"Format the memory card in slot {slot + 1}?{Environment.NewLine}{Environment.NewLine}{lose}" +
                $"{Environment.NewLine}{Environment.NewLine}Tip: Export... saves a copy of a save on this PC first.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        await _main.RunAsync($"Formatting the memory card in slot {slot + 1}", (c, _, ct) =>
        {
            RequireMenu(c, ct);
            c.ListCardFiles(slot, ct);          // sets up the card BIOS on the cartridge
            c.FormatCard(slot, ct);
            var (list, message) = ReadCard(c, slot, CancellationToken.None);
            return () =>
            {
                if (list is null) card.ShowMessage(message!);
                else card.Show(list);
                _main.SetStatus(list is { Count: 0 } ? $"Memory card in slot {slot + 1} formatted." : $"Format of slot {slot + 1} done; see the list.");
            };
        });
        SyncButtons();
    }

    /// <summary>
    /// Reads every save on the card and builds a 128 KB .mcd image from them (fresh directory, saves in
    /// blocks 1-15 in list order). Progress in bytes.
    /// </summary>
    private static byte[] ReadImage(Cartridge c, int slot, IProgress<int>? progress, CancellationToken ct)
    {
        var files = c.ListCardFiles(slot, ct)
                    ?? throw new SharkException($"The GameShark does not see the card in slot {slot + 1}. Read Card first.");
        if (files.Any(f => f.IsFreePsxBoot))
            throw new SharkException($"The card in slot {slot + 1} is a FreePSXBoot card: it has no saves to put in an image.");
        var saves = new List<(string, byte[])>();
        int done = 0;
        foreach (var f in files)
        {
            saves.Add((f.Name, ReadSave(c, slot, f, progress is null ? null : new Offset(progress, done), ct)));
            done += f.Size;
        }
        return CardImage.Build(saves);
    }

    private async Task SaveImageAsync(CardPanel card)
    {
        if (card.Saves is null || !_main.Connected || _main.Busy) return;
        int slot = card.Slot;
        Directory.CreateDirectory(SaveDir);
        using var dlg = new SaveFileDialog
        {
            Filter = "Memory card image (*.mcd)|*.mcd",
            FileName = $"card{slot + 1}_{DateTime.Now:yyyyMMdd_HHmmss}.mcd",
            InitialDirectory = SaveDir,
            Title = "Save the whole memory card as an image",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string path = dlg.FileName;
        int total = Math.Max(1, card.Saves.Sum(s => s.Size));
        await _main.RunAsync($"Reading all saves in slot {slot + 1}", (c, p, ct) =>
        {
            RequireMenu(c, ct);
            var image = ReadImage(c, slot, p, ct);
            File.WriteAllBytes(path, image);
            return () => _main.SetStatus($"Memory card in slot {slot + 1} saved to {path}");
        }, total);
        SyncButtons();
    }

    /// <summary>
    /// Writes the saves of a .mcd / .mcr image: the card's saves are kept in a backup image first
    /// (saves\backup_slotN_*.mcd), then the card is formatted and every save is written and read back.
    /// </summary>
    private async Task WriteImageAsync(CardPanel card)
    {
        if (!_main.Connected || _main.Busy) return;
        int slot = card.Slot;
        Directory.CreateDirectory(SaveDir);
        using var dlg = new OpenFileDialog
        {
            Filter = "Memory card image (*.mcd;*.mcr)|*.mcd;*.mcr|All files (*.*)|*.*",
            InitialDirectory = SaveDir,
            Title = $"Write a memory card image to the card in slot {slot + 1}",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        List<(string Name, byte[] Data)> saves;
        try
        {
            saves = CardImage.Saves(File.ReadAllBytes(dlg.FileName));
        }
        catch (Exception e) when (e is SharkException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        string nl = Environment.NewLine;
        int blocks = saves.Sum(s => s.Data.Length / GameSharkClient.CardBlock);
        string list = saves.Count == 0 ? "(no saves: the card ends up empty)" :
            string.Join(nl, saves.Select(s => $"  {s.Name}  ({Blocks(s.Data.Length / GameSharkClient.CardBlock)})"));
        if (MessageBox.Show(this,
                $"Write {Path.GetFileName(dlg.FileName)} to the card in slot {slot + 1}?{nl}{nl}{list}{nl}{nl}" +
                "Everything on that card is replaced: it is formatted, then these saves are written one by one " +
                "(the GameShark cannot copy a card image frame by frame). The saves now on the card are kept first " +
                $"as an image in {SaveDir} (backup_slot{slot + 1}_....mcd).",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        string backup = Path.Combine(SaveDir, $"backup_slot{slot + 1}_{DateTime.Now:yyyyMMdd_HHmmss}.mcd");
        int old = card.Saves?.Sum(s => s.Size) ?? 0;
        int size = saves.Sum(s => s.Data.Length);
        await _main.RunAsync($"Writing {Path.GetFileName(dlg.FileName)} to slot {slot + 1}", (c, p, ct) =>
        {
            RequireMenu(c, ct);
            // 1. backup (cancellable: nothing written yet)
            var files = c.ListCardFiles(slot, ct)
                        ?? throw new SharkException($"The GameShark does not see the card in slot {slot + 1}. Read Card first.");
            if (!files.Any(f => f.IsFreePsxBoot))
            {
                File.WriteAllBytes(backup, ReadImage(c, slot, p, ct));
            }
            ct.ThrowIfCancellationRequested();
            // 2. format and write (not cancellable: a half-written card is worse)
            c.FormatCard(slot, ct);
            int done = old;
            foreach (var (name, data) in saves)
            {
                WriteSave(c, slot, name, data, new Offset(p, done), CancellationToken.None);
                done += 2 * data.Length;
            }
            var (list2, message) = ReadCard(c, slot, CancellationToken.None);
            bool kept = File.Exists(backup);
            return () =>
            {
                if (list2 is null) card.ShowMessage(message!);
                else card.Show(list2);
                _main.SetStatus($"{saves.Count} save(s) written to slot {slot + 1} and checked." +
                                (kept ? $" Backup: {Path.GetFileName(backup)}" : ""));
            };
        }, old + 2 * size);
        SyncButtons();
    }

    private static string Show(CardSave s) => s.Title.Length > 0 ? s.Title : s.Name;
    private static string Blocks(int n) => $"{n} block{(n == 1 ? "" : "s")}";

    /// <summary>One card: its buttons, the list of saves with icons, and the free space.</summary>
    private sealed class CardPanel : Panel
    {
        public int Slot { get; }
        public FireButton ReadButton { get; } = new() { Text = "Read Card", Width = 92 };
        public FireButton ExportButton { get; } = new() { Text = "Export...", Width = 80 };
        public FireButton ImportButton { get; } = new() { Text = "Import...", Width = 80 };
        public FireButton DeleteButton { get; } = new() { Text = "Delete...", Width = 80 };
        public FireButton FormatButton { get; } = new() { Text = "Format...", Width = 80 };
        public FireButton SaveImageButton { get; } = new() { Text = "Save Image...", Width = 104 };
        public FireButton WriteImageButton { get; } = new() { Text = "Write Image...", Width = 108 };
        public ListView List { get; } = new()
        {
            View = View.Details, FullRowSelect = true, OwnerDraw = true, HideSelection = false, MultiSelect = false,
            BackColor = Theme.Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 10f), Dock = DockStyle.Fill,
        };

        /// <summary>The saves as last read; null when the card could not be read.</summary>
        public List<CardSave>? Saves { get; private set; }

        private readonly ImageList _icons = new() { ImageSize = new Size(32, 32), ColorDepth = ColorDepth.Depth32Bit };
        private readonly Label _title;
        private readonly Label _free = new()
        {
            Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(2, 4, 0, 0), BackColor = Color.Transparent, ForeColor = Theme.TextDim,
        };

        public CardPanel(int slot, ToolTip tips)
        {
            Slot = slot;
            Dock = DockStyle.Fill;
            BackColor = Color.Transparent;
            Margin = new Padding(4, 0, 4, 0);

            _title = new Label
            {
                Text = $"Slot {slot + 1}", AutoSize = true, ForeColor = Theme.Accent, BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(0, 4, 0, 0), BackColor = Color.Transparent, WrapContents = false };
            bar.Controls.AddRange([_title, ReadButton, ExportButton, ImportButton, DeleteButton]);
            foreach (Control c in bar.Controls) c.Margin = new Padding(3, c is Label ? 6 : 2, 3, 0);
            var bar2 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, BackColor = Color.Transparent, WrapContents = false };
            bar2.Controls.AddRange([SaveImageButton, WriteImageButton, FormatButton]);
            foreach (Control c in bar2.Controls) c.Margin = new Padding(3, 2, 3, 0);
            bar2.Padding = new Padding(66, 0, 0, 0);       // under the buttons, not under the slot name
            _title.Margin = new Padding(0, 6, 10, 0);
            _title.MinimumSize = new Size(56, 0);

            List.Columns.Add("Title", 220);
            List.Columns.Add("File name", 170);
            List.Columns.Add("Blocks", 56);
            List.SmallImageList = _icons;
            List.DrawColumnHeader += DrawHeader;
            List.DrawItem += (_, e) => e.DrawDefault = true;
            List.DrawSubItem += (_, e) => e.DrawDefault = true;
            List.ClientSizeChanged += (_, _) => FitColumns();

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0), BackColor = Color.Transparent };
            body.Controls.Add(List);
            Controls.Add(body);
            Controls.Add(_free);
            Controls.Add(bar2);
            Controls.Add(bar);

            tips.SetToolTip(ReadButton, $"Read the list of saves on the card in slot {slot + 1} (PS1 in the GameShark main menu)");
            tips.SetToolTip(ExportButton, "Save the selected save on this PC as a .PSX file (the DOS X-Link format); double-click does the same");
            tips.SetToolTip(ImportButton, $"Write a .PSX save from this PC to the card in slot {slot + 1}");
            tips.SetToolTip(DeleteButton, $"Delete the selected save from the card in slot {slot + 1}");
            tips.SetToolTip(SaveImageButton, "Save all saves on this card as one 128 KB .mcd image (for emulators and memory card " +
                "editors). Built from the saves: the same saves, not a raw copy of the card.");
            tips.SetToolTip(WriteImageButton, $"Write the saves in a .mcd image to the card in slot {slot + 1}: the card is formatted " +
                "first (a backup image is made). Not for FreePSXBoot images.");
            tips.SetToolTip(FormatButton, $"Format the card in slot {slot + 1}: all saves on it are lost");
            _free.Text = "Not read yet.";
        }

        public CardSave? Selected => List.SelectedItems.Count == 1 ? List.SelectedItems[0].Tag as CardSave : null;

        public void SyncButtons(bool ready, bool canDelete, bool canFormat)
        {
            var sel = Selected;
            ReadButton.Enabled = ready;
            ExportButton.Enabled = ready && sel is { IsFreePsxBoot: false };
            DeleteButton.Enabled = ready && canDelete && sel is not null;
            ImportButton.Enabled = ready && Saves is not null;
            FormatButton.Enabled = ready && canFormat;
            SaveImageButton.Enabled = ready && Saves is { Count: > 0 } && !Saves.Any(s => s.IsFreePsxBoot);
            WriteImageButton.Enabled = ready && canFormat && Saves is not null;
        }

        public void Show(List<CardSave> saves, string? select = null)
        {
            Saves = saves;
            List.BeginUpdate();
            List.Items.Clear();
            _icons.Images.Clear();
            foreach (var s in saves)
            {
                int image = -1;
                if (s.Icon is { } px)
                {
                    _icons.Images.Add(IconBitmap(px));
                    image = _icons.Images.Count - 1;
                }
                var item = new ListViewItem(s.IsFreePsxBoot ? "FreePSXBoot card" : s.Title, image) { Tag = s };
                if (s.IsFreePsxBoot) item.ForeColor = Theme.Accent;
                item.SubItems.Add(s.Name);
                item.SubItems.Add(s.IsFreePsxBoot ? "-" : s.Blocks.ToString());
                List.Items.Add(item);
                if (s.Name == select) item.Selected = true;
            }
            List.EndUpdate();
            if (saves.Any(s => s.IsFreePsxBoot))
            {
                _free.Text = "FreePSXBoot card: take it out while the GameShark uses the cards (the PS1 hangs). Format makes it a normal card again.";
                return;
            }
            int used = saves.Sum(s => s.Blocks);
            _free.Text = $"{saves.Count} save{(saves.Count == 1 ? "" : "s")}   ·   {Math.Max(0, CardBlocks - used)} of {CardBlocks} blocks free";
        }

        /// <summary>No list (no card, not ready, not in the menu): the text below the empty list.</summary>
        public void ShowMessage(string text)
        {
            Saves = null;
            List.Items.Clear();
            _icons.Images.Clear();
            _free.Text = text;
        }

        public void DisposeIcons()
        {
            List.SmallImageList = null;
            _icons.Dispose();
        }

        private void FitColumns()
        {
            int others = 0;
            for (int i = 1; i < List.Columns.Count; i++) others += List.Columns[i].Width;
            List.Columns[0].Width = Math.Max(140, List.ClientSize.Width - others);
        }

        private void DrawHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (var b = new SolidBrush(Theme.HeaderBack)) e.Graphics.FillRectangle(b, e.Bounds);
            using (var p = new Pen(Color.FromArgb(150, Theme.Accent)))
                e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text, List.Font, Rectangle.Inflate(e.Bounds, -6, 0), Theme.Accent,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        }

        /// <summary>The 16 x 16 icon at 2x, pixel sharp.</summary>
        private static Bitmap IconBitmap(int[] px)
        {
            var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++)
                    bmp.SetPixel(x, y, Color.FromArgb(px[(y / 2) * CardSave.IconSize + x / 2]));
            return bmp;
        }
    }
}
