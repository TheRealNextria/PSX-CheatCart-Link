namespace XplorerLink.App;

/// <summary>
/// "Mem Card": both memory cards side by side, read and written through the Xplorer as the DOS X-Link 1.09
/// does it (5707h, 570Bh card present, 570Dh / 570Eh 128-byte frames, Xplorer menu only). Saves can be copied
/// between the cards, exported as DOS X-Link .PSX files and imported from them; a whole card can be saved as
/// a raw 128 KB .mcd image (for emulators and memory card editors).
/// </summary>
internal sealed class MemoryCardForm : Form
{
    private readonly MainForm _main;
    private readonly CardPanel[] _cards;
    private readonly FireButton _copyRight = new() { Text = "Copy  →", Width = 96, Enabled = false };
    private readonly FireButton _copyLeft = new() { Text = "←  Copy", Width = 96, Enabled = false };
    // this PS1's BIOS, read once per window (512 KB takes a while)
    private BiosInfo? _bios;
    private uint? _biosCrc;
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 24, Padding = new Padding(12, 4, 0, 0), BackColor = Color.Transparent, ForeColor = Theme.TextDim };
    private readonly ToolTip _tips = new();

    private static string SaveDir => Path.Combine(Settings.Dir, "saves");

    public MemoryCardForm(MainForm main)
    {
        _main = main;
        Text = "Memory Card";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(1240, 560);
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
            c.FormatButton.Click += async (_, _) => await FormatAsync(c);
            c.ExportButton.Click += async (_, _) => await ExportAsync(c);
            c.ImportButton.Click += async (_, _) => await ImportAsync(c);
            c.WholeButton.Click += async (_, _) => await SaveWholeCardAsync(c);
            c.WriteImageButton.Click += async (_, _) => await WriteImageFileAsync(c);
            c.FreeBootButton.Click += async (_, _) => await FreePsxBootAsync(c);
            c.List.DoubleClick += async (_, _) => await ExportAsync(c);
            c.List.SelectedIndexChanged += (_, _) => SyncButtons();
        }
        _main.BusyChanged += SyncButtons;
        FormClosed += (_, _) =>
        {
            _main.BusyChanged -= SyncButtons;
            foreach (var c in _cards) c.DisposeIcons();
        };

        _status.Text = "Select a save and use Copy to put it on the other card. The PS1 must be in the Xplorer main menu.";
        SyncButtons();
        Shown += async (_, _) => await ScanAsync(_cards);
    }

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackground(e.Graphics, ClientRectangle);

    private void SyncButtons()
    {
        bool ready = _main.Connected && !_main.Busy;
        foreach (var c in _cards) c.SyncButtons(ready);
        _copyRight.Enabled = ready && _cards[0].Selected is not null && _cards[1].Directory is not null;
        _copyLeft.Enabled = ready && _cards[1].Selected is not null && _cards[0].Directory is not null;
    }

    // ---- card access (all on the worker thread) ----

    // The memory card commands only work in the Xplorer menu (the DOS X-Link checks this first).
    private static void PrepareCards(XplorerClient c, CancellationToken ct, params int[] slots)
    {
        if (c.GetState(ct) != CartState.Menu)
            throw new XplorerException("The memory cards can only be used in the Xplorer main menu. Press RESET on the PS1, then try again.");
        byte init = c.InitMemoryCards();
        AppLog.Write($"Memory card: 5707h answered {init:X2}h");
        foreach (int slot in slots)
            if (!c.MemoryCardPresent(slot))
                throw new XplorerException($"No memory card in slot {slot + 1}.");
    }

    /// <summary>
    /// For a FreePSXBoot card: which image it is (BIOS, boot slot, build), found by comparing the directory and
    /// frame 16 with the images in the FreePSXBoot folder. Null for a normal card.
    /// </summary>
    private static string? DescribeFreePsxBoot(XplorerClient c, int slot, byte[] dir)
    {
        if (!MemoryCard.IsFreePsxBoot(dir)) return null;
        string text = "FreePSXBoot card";
        string? folder = Settings.FreePsxBootFolder;
        if (folder is null || !Directory.Exists(folder)) return text;
        try
        {
            var head = new byte[(MemoryCard.DirectoryFrames + 1) * MemoryCard.FrameSize];
            dir.CopyTo(head, 0);
            c.ReadMemoryCardFrame(slot, MemoryCard.DirectoryFrames).CopyTo(head, dir.Length);
            var found = FreePsxBoot.Identify(folder, head);
            if (found.Count == 0) return text + " (not one of the images in the FreePSXBoot folder)";
            var first = found[0];
            if (found.Any(i => i.Crc != first.Crc || i.Slot != first.Slot)) return text;
            var builds = found.Select(i => i.Build).Distinct().ToList();
            text = $"FreePSXBoot for BIOS {first.BiosVersion} {first.Region} ({first.Crc:x8}), boots from slot {first.Slot}" +
                   (builds.Count == 1 ? $", build {builds[0]}" : "");
            if (first.Slot != slot + 1) text += $": put it in slot {first.Slot} to boot";
            AppLog.Write($"Memory card slot {slot + 1}: {text}");
            return text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return text;
        }
    }

    /// <summary>The directory (16 frames) and the saves with their icons.</summary>
    private static (byte[] Directory, List<MemoryCardSave> Saves) ReadDirectory(XplorerClient c, int slot, Action<int>? progress, CancellationToken ct)
    {
        var dir = new byte[MemoryCard.DirectoryFrames * MemoryCard.FrameSize];
        for (int f = 0; f < MemoryCard.DirectoryFrames; f++)
        {
            ct.ThrowIfCancellationRequested();
            c.ReadMemoryCardFrame(slot, f).CopyTo(dir, f * MemoryCard.FrameSize);
            progress?.Invoke(f + 1);
        }
        if (!MemoryCard.IsFormatted(dir))
            throw new XplorerException($"The card in slot {slot + 1} is not formatted (no \"MC\" header).");
        var saves = new List<MemoryCardSave>();
        foreach (int block in MemoryCard.FirstBlocks(dir))
        {
            ct.ThrowIfCancellationRequested();
            var first = c.ReadMemoryCardFrame(slot, block * MemoryCard.FramesPerBlock);
            var icon = c.ReadMemoryCardFrame(slot, block * MemoryCard.FramesPerBlock + 1);
            try
            {
                saves.Add(MemoryCard.ReadEntry(dir, block, first) with { Icon = MemoryCard.IconToArgb(first, icon) });
            }
            catch (XplorerException e)
            {
                if (!MemoryCard.IsFreePsxBoot(dir)) AppLog.Write($"Memory card slot {slot + 1}: {e.Message}");
            }
            progress?.Invoke(MemoryCard.DirectoryFrames + block);
        }
        AppLog.Write($"Memory card slot {slot + 1}: {saves.Count} saves: " +
                     string.Join(", ", saves.Select(s => $"{s.Block}:{s.FileName}")));
        return (dir, saves);
    }

    private static byte[] ReadSave(XplorerClient c, int slot, MemoryCardSave save, Action<int>? progress, CancellationToken ct)
    {
        var data = new byte[save.Size];
        int n = 0;
        foreach (int f in MemoryCard.FramesOf(save))
        {
            ct.ThrowIfCancellationRequested();
            c.ReadMemoryCardFrame(slot, f).CopyTo(data, n * MemoryCard.FrameSize);
            progress?.Invoke(++n);
        }
        if (data[0] != 'S' || data[1] != 'C')
            throw new XplorerException("The save does not start with \"SC\": the card may have changed. Read Card again.");
        return data;
    }

    /// <summary>
    /// Writes a save to the card in the free blocks (data first, directory last), then reads every written
    /// frame back and compares. Returns the new directory and saves of that card.
    /// </summary>
    private static (byte[] Directory, List<MemoryCardSave> Saves) WriteSave(XplorerClient c, int slot, string fileName,
        byte[] data, Action<int> progress, CancellationToken ct)
    {
        var (dir, _) = ReadDirectory(c, slot, null, ct);     // the card as it is now, not as it was listed
        var plan = MemoryCard.WritePlan(dir, fileName, data);
        AppLog.Write($"Memory card slot {slot + 1}: writing {fileName}, {data.Length / MemoryCard.BlockSize} block(s), " +
                     $"frames {string.Join(",", plan.Where(w => w.Frame < MemoryCard.DirectoryFrames).Select(w => w.Frame))} of the directory");
        int done = 0;
        foreach (var (frame, bytes) in plan)
        {
            // cancel only while the data goes in: the directory frames come last and go in one run
            if (frame >= MemoryCard.DirectoryFrames) ct.ThrowIfCancellationRequested();
            c.WriteMemoryCardFrame(slot, frame, bytes);
            progress(++done);
        }
        int wrong = 0;
        foreach (var (frame, bytes) in plan)
        {
            if (!c.ReadMemoryCardFrame(slot, frame).AsSpan().SequenceEqual(bytes))
            {
                wrong++;
                AppLog.Write($"Memory card slot {slot + 1}: frame {frame} reads back different");
            }
            progress(++done);
        }
        if (wrong > 0)
            throw new XplorerException($"{wrong} frame(s) read back different after writing to slot {slot + 1}. " +
                                       "Read Card to see the card as it is now (details in the log).");
        AppLog.Write($"Memory card slot {slot + 1}: {fileName} written and checked");
        return ReadDirectory(c, slot, null, CancellationToken.None);
    }

    // ---- actions ----

    /// <summary>
    /// Reads the cards (both when the window opens). A missing or unformatted card is shown in its panel,
    /// not as an error; outside the Xplorer menu nothing is read.
    /// </summary>
    private async Task ScanAsync(params CardPanel[] cards)
    {
        if (!_main.Connected || _main.Busy)
        {
            foreach (var c in cards) if (c.Directory is null) c.ShowMessage(_main.Connected ? "Busy: click Read Card." : "Not connected.");
            return;
        }
        string what = cards.Length == 1 ? $"Reading the memory card in slot {cards[0].Slot + 1}" : "Reading the memory cards";
        await _main.RunAsync(what, (c, p, ct) =>
        {
            if (c.GetState(ct) != CartState.Menu)
                return () =>
                {
                    foreach (var card in cards) card.ShowMessage("The PS1 is not in the Xplorer main menu.");
                    _main.SetStatus("Memory cards: press RESET on the PS1 (Xplorer main menu), then Read Card.");
                };
            byte init = c.InitMemoryCards();
            AppLog.Write($"Memory card: 5707h answered {init:X2}h");
            var results = new List<Action>();
            int i = 0;
            foreach (var card in cards)
            {
                int slot = card.Slot, offset = i++ * MemoryCard.DirectoryFrames * 2;
                if (!c.MemoryCardPresent(slot))
                {
                    AppLog.Write($"Memory card slot {slot + 1}: no card");
                    results.Add(() => card.ShowMessage($"No memory card in slot {slot + 1}."));
                    continue;
                }
                try
                {
                    var (dir, saves) = ReadDirectory(c, slot, n => p.Report(offset + n), ct);
                    string? note = DescribeFreePsxBoot(c, slot, dir);
                    results.Add(() => card.Show(dir, saves, freeBoot: note));
                }
                catch (XplorerException e) when (e.Message.Contains("not formatted"))
                {
                    AppLog.Write($"Memory card slot {slot + 1}: not formatted");
                    results.Add(() => card.ShowMessage($"The card in slot {slot + 1} is not formatted: use Format."));
                }
            }
            return () =>
            {
                foreach (var r in results) r();
                _main.SetStatus(cards.Length == 1 ? $"Memory card in slot {cards[0].Slot + 1} read." : "Memory cards read.");
            };
        }, cards.Length * MemoryCard.DirectoryFrames * 2);
        SyncButtons();
    }

    private async Task FormatAsync(CardPanel card)
    {
        if (!_main.Connected || _main.Busy) return;
        int slot = card.Slot;
        int saves = card.List.Items.Count;
        string lose = card.Directory is null
            ? "Everything on it is lost."
            : saves == 0 ? "The card has no saves." : $"All {saves} save{(saves == 1 ? "" : "s")} on it will be lost.";
        if (MessageBox.Show(this,
                $"Format the memory card in slot {slot + 1}?{Environment.NewLine}{Environment.NewLine}{lose}" +
                $"{Environment.NewLine}{Environment.NewLine}Tip: Save Image... saves a copy of the card on this PC first.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        var plan = MemoryCard.FormatPlan();
        await _main.RunAsync($"Formatting the memory card in slot {slot + 1}", (c, p, ct) =>
        {
            PrepareCards(c, ct, slot);
            AppLog.Write($"Memory card slot {slot + 1}: formatting");
            int done = 0;
            foreach (var (frame, bytes) in plan)          // not cancellable: a half format is worse than none
            {
                c.WriteMemoryCardFrame(slot, frame, bytes);
                p.Report(++done);
            }
            int wrong = plan.Count(w => !c.ReadMemoryCardFrame(slot, w.Frame).AsSpan().SequenceEqual(w.Data));
            p.Report(2 * plan.Count);
            if (wrong > 0)
                throw new XplorerException($"{wrong} frame(s) read back different after formatting slot {slot + 1}. Try Format again.");
            AppLog.Write($"Memory card slot {slot + 1}: formatted and checked");
            var (dir, list) = ReadDirectory(c, slot, null, CancellationToken.None);
            return () =>
            {
                card.Show(dir, list);
                _main.SetStatus($"Memory card in slot {slot + 1} formatted.");
            };
        }, 2 * plan.Count);
        SyncButtons();
    }

    private async Task CopyAsync(CardPanel from, CardPanel to)
    {
        if (from.Selected is not { } save || to.Directory is null || !_main.Connected || _main.Busy) return;
        if (MemoryCard.HasFile(to.Directory, save.FileName))
        {
            MessageBox.Show(this, $"The card in slot {to.Slot + 1} already has a save named {save.FileName}.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (MessageBox.Show(this,
                $"Copy \"{save.Title}\" ({save.BlockCount} block{(save.BlockCount == 1 ? "" : "s")}) from slot {from.Slot + 1} " +
                $"to the card in slot {to.Slot + 1}?{Environment.NewLine}{Environment.NewLine}" +
                "Only free blocks are written; the other saves on that card are not touched.",
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        int src = from.Slot, dst = to.Slot;
        int frames = save.Blocks.Length * MemoryCard.FramesPerBlock;
        await _main.RunAsync($"Copying \"{save.Title}\" to slot {dst + 1}", (c, p, ct) =>
        {
            PrepareCards(c, ct, src, dst);
            var data = ReadSave(c, src, save, p.Report, ct);
            var (dir, saves) = WriteSave(c, dst, save.FileName, data, n => p.Report(frames + n), ct);
            return () =>
            {
                to.Show(dir, saves, select: save.FileName);
                _main.SetStatus($"\"{save.Title}\" copied to slot {dst + 1} and checked.");
            };
        }, frames + 2 * (frames + save.Blocks.Length));
        SyncButtons();
    }

    private async Task ImportAsync(CardPanel card)
    {
        if (card.Directory is null || !_main.Connected || _main.Busy) return;
        Directory.CreateDirectory(SaveDir);
        using var dlg = new OpenFileDialog
        {
            Filter = "X-Link save (*.PSX)|*.PSX|All files (*.*)|*.*",
            InitialDirectory = SaveDir,
            Title = $"Import a save to the card in slot {card.Slot + 1}",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string fileName;
        byte[] data;
        try
        {
            (fileName, data) = MemoryCard.FromPsxFile(File.ReadAllBytes(dlg.FileName));
            MemoryCard.WritePlan(card.Directory, fileName, data);     // checks name, size and free blocks first
        }
        catch (Exception e) when (e is XplorerException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        int blocks = data.Length / MemoryCard.BlockSize;
        if (MessageBox.Show(this,
                $"Write {Path.GetFileName(dlg.FileName)} ({fileName}, {blocks} block{(blocks == 1 ? "" : "s")}) " +
                $"to the card in slot {card.Slot + 1}?{Environment.NewLine}{Environment.NewLine}" +
                "Only free blocks are written; the other saves on that card are not touched.",
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;
        int slot = card.Slot;
        int frames = blocks * (MemoryCard.FramesPerBlock + 1);
        await _main.RunAsync($"Writing {fileName} to slot {slot + 1}", (c, p, ct) =>
        {
            PrepareCards(c, ct, slot);
            var (dir, saves) = WriteSave(c, slot, fileName, data, p.Report, ct);
            return () =>
            {
                card.Show(dir, saves, select: fileName);
                _main.SetStatus($"{fileName} written to slot {slot + 1} and checked.");
            };
        }, 2 * frames);
        SyncButtons();
    }

    private async Task ExportAsync(CardPanel card)
    {
        if (card.Selected is not { } save || !_main.Connected || _main.Busy) return;
        Directory.CreateDirectory(SaveDir);
        using var dlg = new SaveFileDialog
        {
            Filter = "X-Link save (*.PSX)|*.PSX",
            FileName = MemoryCard.DosFileName(save.Title.Length > 0 ? save.Title : save.FileName) + ".PSX",
            InitialDirectory = SaveDir,
            Title = "Export memory card save",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string path = dlg.FileName;
        int slot = card.Slot;
        await _main.RunAsync($"Reading \"{save.Title}\" ({save.BlockCount} block{(save.BlockCount == 1 ? "" : "s")})", (c, p, ct) =>
        {
            PrepareCards(c, ct, slot);
            var data = ReadSave(c, slot, save, p.Report, ct);
            File.WriteAllBytes(path, MemoryCard.ToPsxFile(save, data));
            AppLog.Write($"Memory card: exported slot {slot + 1} block {save.Block} {save.FileName} ({save.Size} bytes) to {path}");
            return () => _main.SetStatus($"Saved \"{save.Title}\" to {path}");
        }, save.Blocks.Length * MemoryCard.FramesPerBlock);
        SyncButtons();
    }

    private async Task WriteImageFileAsync(CardPanel card)
    {
        if (!_main.Connected || _main.Busy) return;
        Directory.CreateDirectory(SaveDir);
        using var dlg = new OpenFileDialog
        {
            Filter = "Memory card image (*.mcd;*.mcr)|*.mcd;*.mcr|All files (*.*)|*.*",
            InitialDirectory = SaveDir,
            Title = $"Write a whole memory card image to the card in slot {card.Slot + 1}",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        await WriteImageAsync(card, dlg.FileName, Path.GetFileName(dlg.FileName));
    }

    /// <summary>
    /// Writes a whole 128 KB card image: first the card is read and kept as a backup (saves\backup_slotN_*.mcd),
    /// then only the frames that differ are written (the "MC" header last), then those frames are read back.
    /// </summary>
    private async Task WriteImageAsync(CardPanel card, string path, string what)
    {
        byte[] image;
        try { image = File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not read {path}: {e.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (image.Length != MemoryCard.CardSize)
        {
            MessageBox.Show(this, $"{Path.GetFileName(path)} is not a memory card image: it must be exactly 128 KB ({MemoryCard.CardSize} bytes).",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        int slot = card.Slot;
        if (MessageBox.Show(this,
                $"Write {what} to the card in slot {slot + 1}?{Environment.NewLine}{Environment.NewLine}" +
                "Everything on that card is replaced. The card is read first and kept as a backup in " +
                $"{SaveDir} (backup_slot{slot + 1}_....mcd). This takes a few minutes.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        string backup = Path.Combine(SaveDir, $"backup_slot{slot + 1}_{DateTime.Now:yyyyMMdd_HHmmss}.mcd");
        await _main.RunAsync($"Writing {what} to slot {slot + 1}", (c, p, ct) =>
        {
            PrepareCards(c, ct, slot);
            // 1. backup (cancellable: nothing written yet)
            var old = new byte[MemoryCard.CardSize];
            for (int f = 0; f < MemoryCard.Frames; f++)
            {
                ct.ThrowIfCancellationRequested();
                c.ReadMemoryCardFrame(slot, f).CopyTo(old, f * MemoryCard.FrameSize);
                p.Report(f + 1);
            }
            Directory.CreateDirectory(SaveDir);
            File.WriteAllBytes(backup, old);
            AppLog.Write($"Memory card slot {slot + 1}: backup {backup}");

            // 2. the frames that differ; block 0 last, frame 0 (the header) at the very end
            var frames = Enumerable.Range(MemoryCard.FramesPerBlock, MemoryCard.Frames - MemoryCard.FramesPerBlock)
                .Concat(Enumerable.Range(1, MemoryCard.FramesPerBlock - 1)).Append(0)
                .Where(f => !old.AsSpan(f * MemoryCard.FrameSize, MemoryCard.FrameSize)
                    .SequenceEqual(image.AsSpan(f * MemoryCard.FrameSize, MemoryCard.FrameSize)))
                .ToList();
            AppLog.Write($"Memory card slot {slot + 1}: writing {what}, {frames.Count} of {MemoryCard.Frames} frames differ");
            int total = MemoryCard.Frames + 2 * frames.Count, done = MemoryCard.Frames;
            int n = 0;
            foreach (int f in frames)
            {
                // cancel only before the directory block: from there on it goes in one run
                if (f >= MemoryCard.FramesPerBlock) ct.ThrowIfCancellationRequested();
                c.WriteMemoryCardFrame(slot, f, image.AsSpan(f * MemoryCard.FrameSize, MemoryCard.FrameSize));
                p.Report((int)((long)++done * MemoryCard.Frames * 3 / Math.Max(total, 1)));
                n++;
            }
            // 3. check
            int wrong = 0;
            foreach (int f in frames)
            {
                if (!c.ReadMemoryCardFrame(slot, f).AsSpan().SequenceEqual(image.AsSpan(f * MemoryCard.FrameSize, MemoryCard.FrameSize)))
                {
                    wrong++;
                    AppLog.Write($"Memory card slot {slot + 1}: frame {f} reads back different");
                }
                p.Report((int)((long)++done * MemoryCard.Frames * 3 / Math.Max(total, 1)));
            }
            if (wrong > 0)
                throw new XplorerException($"{wrong} frame(s) read back different after writing slot {slot + 1}. " +
                                           $"Write the image again; the old card is in {backup}.");
            AppLog.Write($"Memory card slot {slot + 1}: {what} written and checked ({n} frames)");
            Action show;
            try
            {
                var (dir, saves) = ReadDirectory(c, slot, null, CancellationToken.None);
                string? note = DescribeFreePsxBoot(c, slot, dir);
                show = () => card.Show(dir, saves, freeBoot: note);
            }
            catch (XplorerException)
            {
                show = () => card.ShowMessage("Image written (the card has no normal save list).");
            }
            return () =>
            {
                show();
                _main.SetStatus($"{what} written to slot {slot + 1} and checked ({n} frames changed). Backup: {Path.GetFileName(backup)}");
            };
        }, MemoryCard.Frames * 3);
        SyncButtons();
    }

    /// <summary>
    /// FreePSXBoot for one card: reads this PS1's whole BIOS once (CRC-32), then a dialog picks the image:
    /// the BIOS (this PS1's or another from the folder) and the slot the card will boot from.
    /// </summary>
    private async Task FreePsxBootAsync(CardPanel card)
    {
        if (!_main.Connected || _main.Busy) return;
        string? folder = Settings.FreePsxBootFolder;
        if (folder is null || !Directory.Exists(folder))
        {
            using var pick = new FolderBrowserDialog
            {
                Description = "The folder with the FreePSXBoot memory card images (subfolders such as slot1 and slot2 are searched too)",
                UseDescriptionForTitle = true,
            };
            if (pick.ShowDialog(this) != DialogResult.OK) return;
            folder = pick.SelectedPath;
            Settings.FreePsxBootFolder = folder;
        }
        if (_biosCrc is null)
        {
            await _main.RunAsync("Reading the PS1 BIOS (512 KB) to pick the FreePSXBoot image", (c, p, ct) =>
            {
                var info = c.ReadBiosInfo(ct);
                var data = c.ReadBios(p, ct);
                uint sum = PsxBios.Crc32(data);
                AppLog.Write($"PS1 BIOS: {info} CRC-32 {sum:x8}");
                return () => { _bios = info; _biosCrc = sum; };
            }, PsxBios.Size);
            SyncButtons();
            if (_biosCrc is null) return;
        }

        using var dlg = new FreePsxBootDialog(card.Slot, folder, _bios, _biosCrc);
        var answer = dlg.ShowDialog(this);
        if (dlg.Folder != folder) Settings.FreePsxBootFolder = dlg.Folder;
        if (answer != DialogResult.OK || dlg.Image is not { } image) return;
        await WriteImageAsync(card, image.Path,
            $"FreePSXBoot (BIOS {image.BiosVersion} {image.Region}, boots from slot {image.Slot}, build {image.Build})");
    }

    private async Task SaveWholeCardAsync(CardPanel card)
    {
        int slot = card.Slot;
        Directory.CreateDirectory(SaveDir);
        using var dlg = new SaveFileDialog
        {
            Filter = "Memory card image (*.mcd)|*.mcd",
            FileName = $"card{slot + 1}_{DateTime.Now:yyyyMMdd_HHmmss}.mcd",
            InitialDirectory = SaveDir,
            Title = "Save the whole memory card",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string path = dlg.FileName;
        await _main.RunAsync($"Reading the whole memory card in slot {slot + 1}", (c, p, ct) =>
        {
            PrepareCards(c, ct, slot);
            var image = new byte[MemoryCard.CardSize];
            for (int f = 0; f < MemoryCard.Frames; f++)
            {
                ct.ThrowIfCancellationRequested();
                c.ReadMemoryCardFrame(slot, f).CopyTo(image, f * MemoryCard.FrameSize);
                p.Report(f + 1);
            }
            if (!MemoryCard.IsFormatted(image))
                throw new XplorerException($"The card in slot {slot + 1} is not formatted (no \"MC\" header). Nothing saved.");
            File.WriteAllBytes(path, image);
            var dir = image[..(MemoryCard.DirectoryFrames * MemoryCard.FrameSize)];
            var saves = new List<MemoryCardSave>();
            foreach (int block in MemoryCard.FirstBlocks(image))
            {
                int at = block * MemoryCard.BlockSize;
                var first = image[at..(at + MemoryCard.FrameSize)];
                var icon = image[(at + MemoryCard.FrameSize)..(at + 2 * MemoryCard.FrameSize)];
                try { saves.Add(MemoryCard.ReadEntry(image, block, first) with { Icon = MemoryCard.IconToArgb(first, icon) }); }
                catch (XplorerException e) { AppLog.Write($"Memory card: {e.Message}"); }
            }
            AppLog.Write($"Memory card slot {slot + 1}: whole card saved to {path}");
            return () =>
            {
                card.Show(dir, saves);
                _main.SetStatus($"Memory card in slot {slot + 1} saved to {path}");
            };
        }, MemoryCard.Frames);
        SyncButtons();
    }

    /// <summary>One card: its buttons, the list of saves with icons, and the free space.</summary>
    private sealed class CardPanel : Panel
    {
        public int Slot { get; }
        public FireButton ReadButton { get; } = new() { Text = "Read Card", Width = 92 };
        public FireButton ExportButton { get; } = new() { Text = "Export...", Width = 80 };
        public FireButton ImportButton { get; } = new() { Text = "Import...", Width = 80 };
        public FireButton WholeButton { get; } = new() { Text = "Save Image...", Width = 104 };
        public FireButton WriteImageButton { get; } = new() { Text = "Write Image...", Width = 108 };
        public FireButton FormatButton { get; } = new() { Text = "Format...", Width = 80 };
        public FireButton FreeBootButton { get; } = new() { Text = "FreePSXBoot...", Width = 106 };
        public ListView List { get; } = new()
        {
            View = View.Details, FullRowSelect = true, OwnerDraw = true, HideSelection = false, MultiSelect = false,
            BackColor = Theme.Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 10f), Dock = DockStyle.Fill,
        };
        public byte[]? Directory { get; private set; }

        private readonly ImageList _icons = new() { ImageSize = new Size(32, 32), ColorDepth = ColorDepth.Depth32Bit };
        private readonly Label _title;
        private readonly Label _free = new() { Dock = DockStyle.Bottom, Height = 22, Padding = new Padding(2, 4, 0, 0), BackColor = Color.Transparent, ForeColor = Theme.TextDim };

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
            bar.Controls.AddRange([_title, ReadButton, ExportButton, ImportButton]);
            var bar2 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, Padding = new Padding(0, 0, 0, 0), BackColor = Color.Transparent, WrapContents = false };
            bar2.Controls.AddRange([WholeButton, WriteImageButton, FormatButton, FreeBootButton]);
            foreach (Control c in bar.Controls) c.Margin = new Padding(3, c is Label ? 6 : 2, 3, 0);
            foreach (Control c in bar2.Controls) c.Margin = new Padding(3, 2, 3, 0);
            _title.Margin = new Padding(0, 6, 10, 0);
            _title.MinimumSize = new Size(56, 0);
            bar2.Padding = new Padding(66, 0, 0, 0);       // under the buttons, not under the slot name

            List.Columns.Add("Block", 74);
            List.Columns.Add("Title", 220);
            List.Columns.Add("Game ID", 140);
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

            tips.SetToolTip(ReadButton, $"Read the list of saves on the card in slot {slot + 1} (PS1 in the Xplorer main menu)");
            tips.SetToolTip(ExportButton, "Save the selected save on this PC as a .PSX file (the DOS X-Link format); double-click does the same");
            tips.SetToolTip(ImportButton, $"Write a .PSX save from this PC to the card in slot {slot + 1} (free blocks only)");
            tips.SetToolTip(WholeButton, "Save the whole card (128 KB) as a .mcd image, for emulators and memory card editors. Takes a few minutes.");
            tips.SetToolTip(FreeBootButton, $"Put FreePSXBoot on the card in slot {slot + 1}: reads this PS1's BIOS, then pick " +
                "the slot the card will boot from (and another BIOS if the card is for another PS1)");
            tips.SetToolTip(WriteImageButton, $"Write a whole .mcd image to the card in slot {slot + 1}: everything on it is replaced (a backup is made first)");
            tips.SetToolTip(FormatButton, $"Format the card in slot {slot + 1} (as the PS1 does): all saves on it are lost");
            _free.Text = "Not read yet.";
        }

        public MemoryCardSave? Selected => List.SelectedItems.Count == 1 ? List.SelectedItems[0].Tag as MemoryCardSave : null;

        public void SyncButtons(bool ready)
        {
            ReadButton.Enabled = ready;
            WholeButton.Enabled = ready;
            ExportButton.Enabled = ready && Selected is not null;
            ImportButton.Enabled = ready && Directory is not null;
            FormatButton.Enabled = ready;
            WriteImageButton.Enabled = ready;
            FreeBootButton.Enabled = ready;
        }

        public void Show(byte[] directory, List<MemoryCardSave> saves, string? select = null, string? freeBoot = null)
        {
            if (freeBoot is null && MemoryCard.IsFreePsxBoot(directory)) freeBoot = "FreePSXBoot card";
            Directory = directory;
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
                var item = new ListViewItem(s.Block.ToString(), image) { Tag = s };
                item.SubItems.Add(s.Title);
                item.SubItems.Add(s.FileName);
                item.SubItems.Add(s.BlockCount.ToString());
                List.Items.Add(item);
                if (s.FileName == select) item.Selected = true;
            }
            if (freeBoot is not null)
            {
                // the exploit's directory entry: shown as one row, no save behind it (no Tag: not exported or copied)
                var item = new ListViewItem("1-15") { ForeColor = Theme.Accent };
                item.SubItems.Add(freeBoot.Split(": ")[0]);
                item.SubItems.Add("FreePSXBoot");
                item.SubItems.Add("15");
                List.Items.Add(item);
            }
            List.EndUpdate();
            if (freeBoot is not null)
            {
                var parts = freeBoot.Split(": ", 2);
                _free.Text = (parts.Length > 1 ? $"{char.ToUpperInvariant(parts[1][0])}{parts[1][1..]}.   " : "") +
                             "No normal saves; Format makes it a normal card again.";
                return;
            }
            int free = MemoryCard.FreeBlocks(directory).Count;
            _free.Text = $"{saves.Count} save{(saves.Count == 1 ? "" : "s")}   ·   {free} of 15 blocks free";
        }

        /// <summary>No list (no card, not formatted, not in the menu): the text below the empty list.</summary>
        public void ShowMessage(string text)
        {
            Directory = null;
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
            for (int i = 0; i < List.Columns.Count; i++) if (i != 1) others += List.Columns[i].Width;
            List.Columns[1].Width = Math.Max(120, List.ClientSize.Width - others);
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
                    bmp.SetPixel(x, y, Color.FromArgb(px[(y / 2) * MemoryCard.IconSize + x / 2]));
            return bmp;
        }
    }
}
