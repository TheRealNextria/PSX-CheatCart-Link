namespace XplorerLink.App;

/// <summary>
/// "Watch": named addresses per game, with their live value. Values can be set once
/// (SetMem) or locked: the main window writes locked values again five times a second,
/// a trainer from the PC without uploading a cheat.
/// </summary>
internal sealed class WatchForm : Form
{
    private static readonly Color ChangedColor = Color.FromArgb(255, 200, 60);
    private static readonly Color LockedColor = Color.FromArgb(120, 200, 255);

    private readonly MainForm _main;
    private readonly ComboBox _game = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, FlatStyle = FlatStyle.Flat,
        BackColor = Theme.Field, ForeColor = Theme.Text,
    };
    private readonly FireButton _add = new() { Text = "Add...", Width = 80 };
    private readonly FireButton _edit = new() { Text = "Edit...", Width = 80 };
    private readonly FireButton _delete = new() { Text = "Delete", Width = 80 };
    private readonly FireButton _refresh = new() { Text = "Read", Width = 80 };
    private readonly CheckBox _live = new() { Text = "Live", AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };
    private readonly ListView _list = new()
    {
        View = View.Details, FullRowSelect = true, OwnerDraw = true, HideSelection = false, MultiSelect = false,
        BackColor = Theme.Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
        Font = new Font("Consolas", 9.5f),
    };
    private readonly ContextMenuStrip _menu = new();
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 24, Padding = new Padding(12, 4, 0, 0), BackColor = Color.Transparent, ForeColor = Theme.TextDim };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly ToolTip _tips = new();
    private bool _filling;

    public WatchForm(MainForm main)
    {
        _main = main;
        Text = "Watch";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(700, 420);
        MinimumSize = new Size(560, 260);
        Font = new Font("Segoe UI", 9f);
        ForeColor = Theme.Text;
        BackColor = Theme.Back1;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.CenterParent;
        Icon = Theme.EmblemIcon();

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 8, 8, 0), BackColor = Color.Transparent, WrapContents = false };
        bar.Controls.AddRange([Lbl("Game"), _game, _add, _edit, _delete, _refresh, _live]);
        foreach (Control c in bar.Controls) c.Margin = new Padding(3, c is Label or CheckBox ? 6 : 2, 3, 0);
        _live.Margin = new Padding(12, 6, 3, 0);

        _list.Columns.Add("Name", 220);
        _list.Columns.Add("Address", 90);
        _list.Columns.Add("Size", 60);
        _list.Columns.Add("Value", 130);
        _list.Columns.Add("Lock", 150);
        _list.DrawColumnHeader += DrawHeader;
        _list.DrawItem += (_, e) => e.DrawDefault = true;
        _list.DrawSubItem += (_, e) => e.DrawDefault = true;
        _list.Dock = DockStyle.Fill;
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 4), BackColor = Color.Transparent };
        body.Controls.Add(_list);
        Controls.Add(body);
        Controls.Add(_status);
        Controls.Add(bar);

        _menu.Items.Add("Set Value...", null, async (_, _) => await SetValueAsync());
        _menu.Items.Add("Lock Value...", null, (_, _) => LockSelected());
        _menu.Items.Add("Unlock", null, (_, _) => Unlock());
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Add to Cheats...", null, (_, _) => AddToCheats());
        _menu.Items.Add("Edit...", null, (_, _) => EditSelected());
        _menu.Items.Add("Delete", null, (_, _) => DeleteSelected());
        _menu.Opening += (_, e) =>
        {
            var w = Selected;
            if (w is null) { e.Cancel = true; return; }
            _menu.Items[0].Enabled = _menu.Items[1].Enabled = _main.Connected;
            _menu.Items[2].Enabled = w.Locked;
        };
        _list.ContextMenuStrip = _menu;
        _list.DoubleClick += async (_, _) => await SetValueAsync();
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) { DeleteSelected(); e.Handled = true; } };
        _list.SelectedIndexChanged += (_, _) => SyncButtons();

        _tips.SetToolTip(_add, "Add an address to watch");
        _tips.SetToolTip(_refresh, "Read the values once (game running)");
        _tips.SetToolTip(_live, "Read the values every second; changed values are shown in yellow");
        _tips.SetToolTip(_list, "Double-click: set a value. Right-click: lock, add to cheats, ...");

        _game.SelectedIndexChanged += (_, _) => { if (!_filling) { WatchStore.LastGame = _game.SelectedItem as string; FillList(); } };
        _add.Click += (_, _) => AddEntry();
        _edit.Click += (_, _) => EditSelected();
        _delete.Click += (_, _) => DeleteSelected();
        _refresh.Click += async (_, _) => await ReadAsync(quiet: false);
        _live.CheckedChanged += async (_, _) =>
        {
            if (_live.Checked) { _timer.Start(); await ReadAsync(quiet: true); }
            else _timer.Stop();
            SyncButtons();
        };
        _timer.Tick += async (_, _) => await ReadAsync(quiet: true);

        WatchStore.Changed += OnChanged;
        WatchStore.ValuesRead += ShowValues;
        _main.BusyChanged += SyncButtons;
        FormClosed += (_, _) =>
        {
            _timer.Stop();
            _timer.Dispose();
            WatchStore.Changed -= OnChanged;
            WatchStore.ValuesRead -= ShowValues;
            _main.BusyChanged -= SyncButtons;
        };
        FillGames(WatchStore.LastGame);
    }

    private static Label Lbl(string text) => new() { Text = text, AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackground(e.Graphics, ClientRectangle);

    private void DrawHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        using (var b = new SolidBrush(Theme.HeaderBack)) e.Graphics.FillRectangle(b, e.Bounds);
        using (var p = new Pen(Color.FromArgb(150, Theme.Accent)))
            e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text, Font, Rectangle.Inflate(e.Bounds, -6, 0), Theme.Accent,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }

    /// <summary>Shows a game (after an entry was added from the search list, for example).</summary>
    public void ShowGame(string game) => FillGames(game);

    private string? CurrentGame => _game.SelectedItem as string;

    private IEnumerable<WatchEntry> GameEntries =>
        WatchStore.Entries.Where(e => string.Equals(e.Game, CurrentGame, StringComparison.OrdinalIgnoreCase));

    private WatchEntry? Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as WatchEntry : null;

    private void OnChanged() => FillGames(CurrentGame);

    private void FillGames(string? select)
    {
        _filling = true;
        _game.BeginUpdate();
        _game.Items.Clear();
        foreach (var g in WatchStore.Games) _game.Items.Add(g);
        var pick = _game.Items.Cast<string>().FirstOrDefault(g => string.Equals(g, select, StringComparison.OrdinalIgnoreCase));
        _game.SelectedItem = pick ?? (_game.Items.Count > 0 ? _game.Items[0] : null);
        _game.EndUpdate();
        _filling = false;
        FillList();
    }

    private void FillList()
    {
        var keep = Selected;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var e in GameEntries)
        {
            var item = new ListViewItem([e.Name, $"{e.Address:X8}", $"{(int)e.Size * 8} bit", "", ""]) { Tag = e, UseItemStyleForSubItems = false };
            _list.Items.Add(item);
            UpdateItem(item);
            if (e == keep) item.Selected = true;
        }
        if (_list.Items.Count == 0)
            _list.Items.Add(new ListViewItem(["Nothing to watch yet: use Add..., or right-click an address in the search list."]));
        _list.EndUpdate();
        UpdateStatus();
        SyncButtons();
    }

    private void UpdateItem(ListViewItem item)
    {
        if (item.Tag is not WatchEntry e) return;
        var value = item.SubItems[3];
        value.Text = e.Current is { } v ? e.Format(v) : "-";
        value.ForeColor = e.Current is not null && e.Previous is not null && e.Current != e.Previous ? ChangedColor : Theme.Text;
        var lck = item.SubItems[4];
        lck.Text = e.Locked ? "locked at " + e.Format(e.LockValue) : "";
        lck.ForeColor = LockedColor;
    }

    private void ShowValues()
    {
        foreach (ListViewItem item in _list.Items) UpdateItem(item);
    }

    private void UpdateStatus()
    {
        int locked = WatchStore.LockedCount;
        _status.Text = locked == 0
            ? "Values are read with the fast (turbo) read: the game must be running."
            : $"{locked} value(s) locked: written 5 times a second while connected. Unlock with right-click, or disconnect.";
    }

    private void SyncButtons()
    {
        bool connected = _main.Connected;
        if (_live.Checked && !connected) _live.Checked = false;   // connection lost: stop
        bool has = Selected is not null;
        _edit.Enabled = _delete.Enabled = has;
        _refresh.Enabled = connected && !_main.Busy && !_live.Checked;
        _live.Enabled = connected || _live.Checked;
    }

    /// <summary>Reads the values of this game's entries (nearby addresses in one read).</summary>
    private async Task ReadAsync(bool quiet)
    {
        var entries = GameEntries.ToList();
        if (entries.Count == 0 || !_main.Connected || (quiet && _main.Busy)) return;
        var plan = Ranges(entries);
        await _main.RunAsync("Reading watched values", (c, _, ct) =>
        {
            var results = new List<(uint Start, byte[] Data)>();
            foreach (var (start, length) in plan)
                results.Add((start, c.TurboGetMem(start, length, null, ct)));
            return () =>
            {
                foreach (var e in entries)
                {
                    var (start, data) = results.Last(r => r.Start <= e.Address);
                    WatchStore.SetValue(e, CheatPoke.Value(data, (int)(e.Address - start), e.Size));
                }
                WatchStore.RaiseValuesRead();
                if (!quiet) _main.SetStatus($"Read {entries.Count} watched value(s)");
            };
        }, quiet: quiet);
    }

    /// <summary>Merges the entries into a few reads (gaps up to 64 bytes are read along).</summary>
    private static List<(uint Start, int Length)> Ranges(IEnumerable<WatchEntry> entries)
    {
        var plan = new List<(uint Start, int Length)>();
        foreach (var e in entries.OrderBy(e => e.Address))
        {
            uint end = e.Address + (uint)e.Size;
            if (plan.Count > 0 && e.Address <= plan[^1].Start + (uint)plan[^1].Length + MemorySearch.MergeGap)
            {
                var (s, l) = plan[^1];
                plan[^1] = (s, (int)Math.Max(s + (uint)l, end) - (int)s);
            }
            else
            {
                plan.Add((e.Address, (int)e.Size));
            }
        }
        return plan;
    }

    private void AddEntry()
    {
        var games = WatchStore.Games.Concat(CheatStore.List?.Games.Select(g => g.Name) ?? []).Distinct(StringComparer.OrdinalIgnoreCase);
        using var dlg = new WatchEntryDialog("Add Watch", null, games, CurrentGame);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        WatchStore.Add(new WatchEntry { Game = dlg.GameName, Name = dlg.EntryName, Address = dlg.Address, Size = dlg.ValueSize });
        FillGames(dlg.GameName);
    }

    private void EditSelected()
    {
        if (Selected is not { } e) return;
        using var dlg = new WatchEntryDialog("Edit Watch", e, WatchStore.Games, CurrentGame);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        bool moved = e.Address != dlg.Address || e.Size != dlg.ValueSize;
        (e.Game, e.Name, e.Address, e.Size) = (dlg.GameName, dlg.EntryName, dlg.Address, dlg.ValueSize);
        if (moved) (e.Current, e.Previous, e.Locked) = (null, null, false);
        WatchStore.Update();
        FillGames(e.Game);
    }

    private void DeleteSelected()
    {
        if (Selected is not { } e) return;
        if (MessageBox.Show(this, $"Delete \"{e.Name}\" ({e.Address:X8}) from the watch list?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        WatchStore.Remove(e);
    }

    private async Task SetValueAsync()
    {
        if (Selected is not { } e || !_main.Connected) return;
        using var dlg = new SetValueDialog(e.Address, e.Current ?? 0, e.Size);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        await _main.WriteValueAsync(e, dlg.Value);
    }

    private void LockSelected()
    {
        if (Selected is not { } e) return;
        _main.LockWithDialog(this, e);
    }

    private void Unlock()
    {
        if (Selected is not { } e) return;
        e.Locked = false;
        WatchStore.Update();
    }

    private void AddToCheats()
    {
        if (Selected is not { } e) return;
        _main.AddCheatFor(this, e.Address, e.Locked ? e.LockValue : e.Current ?? 0, e.Size, e.Game, e.Name);
    }
}
