namespace SharkLink.App;

/// <summary>
/// Cheat editor: browse, add, rename, delete and reorder games and cheats, and edit codes.
/// Works on <see cref="CheatStore.List"/>; every change is saved locally at once.
/// </summary>
internal sealed class CheatForm : Form
{
    private const string NewGameName = "NEW GAME";
    private const string NewCheatName = "New Cheat";

    private readonly TreeView _tree = new()
    {
        BackColor = Theme.Field, ForeColor = Theme.Text, LineColor = Theme.AccentDark,
        BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 9.5f), HideSelection = false,
    };
    private readonly TextBox _filter = new()
    {
        Width = 200, BackColor = Theme.Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
        PlaceholderText = "Search game...",
    };
    private readonly FireButton _addGame = new() { Text = "Add Game", Width = 90 };
    private readonly FireButton _addCheat = new() { Text = "Add Cheat", Width = 90 };
    private readonly FireButton _delete = new() { Text = "Delete", Width = 74 };
    private readonly FireButton _up = new() { Text = "▲", Width = 34 };
    private readonly FireButton _down = new() { Text = "▼", Width = 34 };
    private readonly FireButton _open = new() { Text = "Open...", Width = 80 };
    private readonly FireButton _saveText = new() { Text = "Save List...", Width = 96 };
    private readonly FireButton _saveRom = new() { Text = "Save ROM...", Width = 96 };

    private readonly Label _nameLabel = new() { Text = "Name", AutoSize = true, BackColor = Color.Transparent, ForeColor = Theme.Text };
    private readonly TextBox _name = new()
    {
        BackColor = Theme.Field, ForeColor = Theme.Accent, BorderStyle = BorderStyle.FixedSingle,
        Font = new Font("Segoe UI", 10f),
        MaxLength = NameCodec.MaxLength,   // the GameShark shows at most 30 characters
    };
    private readonly CheckBox _onBox = new()
    {
        Text = "On by default", AutoSize = true, BackColor = Color.Transparent, ForeColor = Theme.Text,
    };
    private readonly Label _codesLabel = new()
    {
        Text = "Codes, one per line:  XXXXXXXX YYYY", AutoSize = true, BackColor = Color.Transparent, ForeColor = Theme.Text,
    };
    private readonly TextBox _codes = new()
    {
        Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
        Font = new Font("Consolas", 10.5f), BackColor = Theme.Field, ForeColor = Theme.Accent,
        BorderStyle = BorderStyle.FixedSingle, CharacterCasing = CharacterCasing.Upper,
    };
    private readonly TextBox _decoded = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
        Font = new Font("Consolas", 9f), BackColor = Theme.Back1, ForeColor = Theme.TextDim,
        BorderStyle = BorderStyle.FixedSingle, TabStop = false,
    };
    private readonly FireButton _apply = new() { Text = "Apply", Width = 90 };
    private readonly FireButton _test = new() { Text = "Test now", Width = 90 };
    private readonly MainForm _main;
    private readonly Label _error = new() { AutoSize = false, BackColor = Color.Transparent, ForeColor = Color.FromArgb(255, 120, 90) };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 24, Padding = new Padding(12, 4, 0, 0), BackColor = Color.Transparent, ForeColor = Theme.TextDim };

    private bool _loading;     // true while the fields are filled from the selection
    private bool _dirty;       // fields changed but not applied yet

    public CheatForm(MainForm main)
    {
        _main = main;
        Text = "Edit Cheats";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(900, 600);
        MinimumSize = new Size(760, 420);
        Font = new Font("Segoe UI", 9f);
        ForeColor = Theme.Text;
        BackColor = Theme.Back1;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.CenterParent;
        Icon = Theme.EmblemIcon();
        KeyPreview = true;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 8, 8, 0), BackColor = Color.Transparent, WrapContents = false };
        var gap = new Panel { Width = 16, Height = 1, BackColor = Color.Transparent };
        bar.Controls.AddRange([_filter, _addGame, _addCheat, _delete, _up, _down, gap, _open, _saveText, _saveRom]);
        foreach (Control c in bar.Controls) c.Margin = new Padding(3, c is TextBox ? 5 : 2, 3, 0);

        // right-hand edit panel
        var edit = new Panel { Dock = DockStyle.Right, Width = 360, Padding = new Padding(8, 4, 10, 10), BackColor = Color.Transparent };
        var editTop = new Panel { Dock = DockStyle.Top, Height = 104, BackColor = Color.Transparent };
        _nameLabel.Location = new Point(0, 4);
        _name.SetBounds(0, 24, 342, 26);
        _name.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _onBox.Location = new Point(0, 56);
        _codesLabel.Location = new Point(0, 82);
        editTop.Controls.AddRange([_nameLabel, _name, _onBox, _codesLabel]);
        var editBottom = new Panel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(0, 10, 0, 0), BackColor = Color.Transparent };
        _apply.Dock = DockStyle.Right;
        _apply.Height = 30;
        _error.Dock = DockStyle.Fill;
        editBottom.Controls.Add(_error);
        editBottom.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8, BackColor = Color.Transparent });
        editBottom.Controls.Add(_apply);
        _test.Dock = DockStyle.Right;
        _test.Height = 30;
        editBottom.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8, BackColor = Color.Transparent });
        editBottom.Controls.Add(_test);
        _codes.Dock = DockStyle.Fill;
        var decodedPanel = new Panel { Dock = DockStyle.Bottom, Height = 150, Padding = new Padding(0, 24, 0, 0), BackColor = Color.Transparent };
        decodedPanel.Controls.Add(new Label
        {
            Text = "Decoded (information only)",
            AutoSize = true, Location = new Point(0, 4), BackColor = Color.Transparent, ForeColor = Theme.TextDim,
        });
        _decoded.Dock = DockStyle.Fill;
        decodedPanel.Controls.Add(_decoded);
        // docking order: the control added first is laid out last, so Fill goes first
        edit.Controls.Add(_codes);
        edit.Controls.Add(decodedPanel);
        edit.Controls.Add(editBottom);
        edit.Controls.Add(editTop);

        var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 0, 10), BackColor = Color.Transparent };
        _tree.Dock = DockStyle.Fill;
        left.Controls.Add(_tree);

        Controls.Add(left);
        Controls.Add(edit);
        Controls.Add(_status);
        Controls.Add(bar);

        var tips = new ToolTip();
        tips.SetToolTip(_addGame, "Add a new game (sorted by name)");
        tips.SetToolTip(_addCheat, "Add a cheat to the selected game");
        tips.SetToolTip(_delete, "Delete the selected game or cheat (Del)");
        tips.SetToolTip(_up, "Move the selected cheat up");
        tips.SetToolTip(_down, "Move the selected cheat down");
        tips.SetToolTip(_open, "Open a GSPro code list (.txt), a code list backup (.bin) or a GameShark ROM dump");
        tips.SetToolTip(_saveText, "Save the list as a GSPro code list text file (.txt)");
        tips.SetToolTip(_saveRom, "Save a copy of the opened ROM file with this list in it (for a flash programmer)");
        tips.SetToolTip(_onBox, "The cheat is switched on when the game is picked in the GameShark menu");
        tips.SetToolTip(_test, "Write this cheat's codes into the running game once, to try it before uploading " +
            "(80/30 writes, Dx/Ex conditions and 50 repeaters)");

        _filter.TextChanged += (_, _) => { if (TryApply()) Rebuild(null); };
        _tree.BeforeSelect += (_, e) => { if (!TryApply()) e.Cancel = true; };
        _tree.AfterSelect += (_, _) => ShowSelection();
        _name.TextChanged += (_, _) => { if (!_loading) _dirty = true; };
        _codes.TextChanged += (_, _) => { if (!_loading) _dirty = true; ShowDecoded(); };
        _onBox.CheckedChanged += (_, _) => { if (!_loading) _dirty = true; };
        _apply.Click += (_, _) => TryApply();
        _test.Click += async (_, _) => await TestAsync();
        _main.BusyChanged += SyncButtons;
        _addGame.Click += (_, _) => AddGame();
        _addCheat.Click += (_, _) => AddCheat();
        _delete.Click += (_, _) => DeleteSelected();
        _up.Click += (_, _) => MoveCheat(-1);
        _down.Click += (_, _) => MoveCheat(+1);
        _open.Click += (_, _) => OpenFile();
        _saveText.Click += (_, _) => SaveText();
        _saveRom.Click += (_, _) => SaveRom();
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete && _tree.Focused) { DeleteSelected(); e.Handled = true; }
        };

        CheatStore.Replaced += OnReplaced;
        CheatStore.Changed += UpdateStatus;
        FormClosing += (_, e) => { if (!TryApply()) e.Cancel = true; };
        FormClosed += (_, _) =>
        {
            CheatStore.Replaced -= OnReplaced;
            CheatStore.Changed -= UpdateStatus;
            _main.BusyChanged -= SyncButtons;
        };

        Rebuild(null);
        UpdateStatus();
    }

    /// <summary>Applies unsaved field edits; false when they are not valid.</summary>
    public bool ApplyPending() => TryApply();

    private static CheatList List => CheatStore.List ?? throw new InvalidOperationException("no cheat list");

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackground(e.Graphics, ClientRectangle);

    private void OnReplaced()
    {
        _dirty = false;
        Rebuild(null);
    }

    // ------------------------------------------------------------ tree

    private static string GameText(CheatGame g) => $"{g.Name}  ({g.Cheats.Count})";

    private static TreeNode GameNode(CheatGame g)
    {
        var n = new TreeNode(GameText(g)) { Tag = g };
        foreach (var c in g.Cheats) n.Nodes.Add(CheatNode(c));
        return n;
    }

    private static TreeNode CheatNode(Cheat c) => new(CheatText(c)) { Tag = c, ForeColor = c.On ? Theme.Text : Theme.TextDim };

    private static string CheatText(Cheat c) =>
        (c.Name.Trim().Length == 0 ? "(no name)" : c.Name.Trim()) + (c.IsMaster ? "  [master]" : "") + (c.On ? "" : "  (off)");

    /// <summary>Fills the tree from the list and selects <paramref name="select"/> (a game or a cheat).</summary>
    private void Rebuild(object? select)
    {
        var filter = _filter.Text.Trim();
        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        TreeNode? toSelect = null;
        if (CheatStore.List is { } list)
        {
            foreach (var g in list.Games)
            {
                bool selected = ReferenceEquals(g, select) || g.Cheats.Any(c => ReferenceEquals(c, select));
                if (filter.Length > 0 && !selected && !g.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var gn = GameNode(g);
                _tree.Nodes.Add(gn);
                if (ReferenceEquals(g, select)) toSelect = gn;
                foreach (TreeNode cn in gn.Nodes)
                    if (ReferenceEquals(cn.Tag, select)) toSelect = cn;
            }
        }
        _tree.EndUpdate();
        if (toSelect is not null)
        {
            _tree.SelectedNode = toSelect;
            toSelect.EnsureVisible();
        }
        else
        {
            ShowSelection();
        }
    }

    private void ShowSelection()
    {
        _loading = true;
        _error.Text = "";
        var tag = _tree.SelectedNode?.Tag;
        switch (tag)
        {
            case CheatGame g:
                _nameLabel.Text = "Game name";
                SetCasing(CharacterCasing.Upper);   // the cartridge's game names are all capitals
                _name.Text = g.Name;
                _codesLabel.Text = $"{g.Cheats.Count} cheats, {g.Cheats.Sum(c => c.Codes.Count)} codes";
                _codes.Text = "";
                _codes.Enabled = false;
                _onBox.Checked = false;
                _onBox.Enabled = false;
                break;
            case Cheat c:
                _nameLabel.Text = c.IsMaster ? "Master codes (GameShark 1.99)" : "Cheat name";
                SetCasing(CharacterCasing.Normal);
                _name.Text = c.Name;
                _codesLabel.Text = "Codes, one per line:  XXXXXXXX YYYY";
                _codes.Text = string.Join(Environment.NewLine, c.Codes.Select(x => x.ToString()));
                _codes.Enabled = true;
                _onBox.Checked = c.On;
                _onBox.Enabled = true;
                break;
            default:
                _nameLabel.Text = "Name";
                _name.Text = "";
                _codes.Text = CheatStore.List is null
                    ? "No code list yet." + Environment.NewLine + Environment.NewLine +
                      "Use Download Codes in the main window, or Open... to load a GSPro code list, " +
                      "a backup or a GameShark ROM dump."
                    : "";
                _codes.Enabled = false;
                _onBox.Checked = false;
                _onBox.Enabled = false;
                break;
        }
        _name.Enabled = tag is not null;
        _apply.Enabled = tag is not null;
        _loading = false;
        _dirty = false;
        ShowDecoded();
        SyncButtons();
    }

    /// <summary>Fills the Decoded box from the code lines as they are typed.</summary>
    private void ShowDecoded()
    {
        if (!_codes.Enabled)
        {
            _decoded.Text = "";
            return;
        }
        var lines = new List<string>();
        foreach (var raw in _codes.Text.Split('\n'))
        {
            var t = raw.Trim();
            if (t.Length == 0) continue;
            if (!CheatCode.TryParse(t, out var code)) { lines.Add($"{t,-13}  not a code"); continue; }
            lines.Add($"{code}  {GameSharkCode.Describe(code)}");
        }
        _decoded.Text = string.Join(Environment.NewLine, lines);
    }

    private void SyncButtons()
    {
        bool hasList = CheatStore.List is not null;
        var tag = _tree.SelectedNode?.Tag;
        _addGame.Enabled = true;
        _addCheat.Enabled = hasList && tag is not null;
        _delete.Enabled = tag is not null;
        _up.Enabled = _down.Enabled = tag is Cheat;
        _test.Enabled = tag is Cheat && _main.Connected && !_main.Busy;
        _saveText.Enabled = hasList;
        _saveRom.Enabled = hasList && File.Exists(Settings.SourceRomFile);
    }

    private void UpdateStatus()
    {
        if (CheatStore.List is not { } list)
        {
            _status.Text = "No code list";
            return;
        }
        int size = SafeSize(list);
        _status.Text = $"{list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes   ·   " +
                       (size < 0 ? "" : $"{size:N0} of {GameSharkClient.MaxCodeListSize:N0} bytes   ·   ") +
                       (CheatStore.Edited ? "edited, not on the cartridge yet" : "same as the cartridge") +
                       "   ·   saved automatically";
        Text = CheatStore.Edited ? "Edit Cheats *" : "Edit Cheats";
    }

    /// <summary>Size of the list for the cartridge, or -1 when it cannot be encoded yet.</summary>
    private static int SafeSize(CheatList list)
    {
        try { return list.ToCodeBlob().Length; }
        catch (SharkException) { return -1; }
    }

    // ------------------------------------------------------------ edits

    /// <summary>Writes the name/code fields into the selected item. False when they are not valid.</summary>
    /// <summary>Test now: write the selected cheat's codes once with SetMem.</summary>
    private async Task TestAsync()
    {
        if (!TryApply() || _tree.SelectedNode?.Tag is not Cheat cheat) return;
        var steps = GameSharkCode.ToSteps(cheat.Codes, out var error);
        if (steps is null)
        {
            _error.Text = error;
            return;
        }
        _error.Text = "";
        _status.Text = $"Testing \"{cheat.Name}\"...";
        var r = await _main.PokeAsync(steps, $"Test \"{cheat.Name}\"");
        _status.Text = r is not { } done
            ? "Test failed (see the main window)."
            : $"\"{cheat.Name}\" written once ({done.Written} write(s)" +
              (done.Skipped > 0 ? $", {done.Skipped} skipped: condition not met" : "") +
              "). The game may change the value again; once uploaded, the cartridge keeps writing it.";
    }

    private bool TryApply()
    {
        if (!_dirty) return true;
        var node = _tree.SelectedNode;
        var name = NameCodec.ShowSymbols(_name.Text);
        if (name.Trim().Length == 0) return Fail("The name cannot be empty.");
        if (name.Contains('"')) return Fail("The name cannot contain a quote (\").");
        if (!NameCodec.IsValid(name.Trim(), ListFormat.V2, out var nameError)) return Fail(nameError!);
        if (!NameCodec.FitsLength(name.Trim(), ListFormat.V2, out nameError)) return Fail(nameError!);

        switch (node?.Tag)
        {
            case CheatGame g:
                g.Name = name.Trim().ToUpperInvariant();
                node.Text = GameText(g);
                // the cartridge shows the list in stored order: a renamed game moves to its place by name
                // (the tree is rebuilt afterwards, not inside a selection change)
                if (MoveToSortedPlace(g)) BeginInvoke(() => Rebuild(_tree.SelectedNode?.Tag ?? g));
                break;
            case Cheat c:
            {
                var codes = new List<CheatCode>();
                var lines = _codes.Text.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    var t = lines[i].Trim();
                    if (t.Length == 0) continue;
                    if (!CheatCode.TryParse(t, out var code))
                        return Fail($"Line {i + 1}: \"{t}\" is not a code. Use 8 + 4 hex digits, e.g. 80012345 FFFF.");
                    codes.Add(code);
                }
                if (codes.Count > CheatList.MaxCodes) return Fail($"A cheat can have at most {CheatList.MaxCodes} codes.");
                c.Name = name;
                c.On = _onBox.Checked;
                c.Codes.Clear();
                c.Codes.AddRange(codes);
                node.Text = CheatText(c);
                node.ForeColor = c.On ? Theme.Text : Theme.TextDim;
                _loading = true;
                _codes.Text = string.Join(Environment.NewLine, codes.Select(x => x.ToString()));
                _loading = false;
                break;
            }
            default:
                return true;
        }
        _dirty = false;
        _error.Text = "";
        CheatStore.MarkEdited();
        return true;
    }

    /// <summary>Game names are typed in capitals, cheat names as typed (changing it recreates the box, so only when needed).</summary>
    private void SetCasing(CharacterCasing casing)
    {
        if (_name.CharacterCasing != casing) _name.CharacterCasing = casing;
    }

    private static int CompareNames(string a, string b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where a game with this name belongs: the cartridge list is sorted by name, keep it that way.</summary>
    private static int SortedIndex(List<CheatGame> games, string name)
    {
        int at = games.FindIndex(g => CompareNames(g.Name, name) > 0);
        return at < 0 ? games.Count : at;
    }

    /// <summary>
    /// Moves a renamed game to its place by name when it is out of order with its neighbours
    /// (a list that is sorted a little differently is otherwise left alone). True when it moved.
    /// </summary>
    private bool MoveToSortedPlace(CheatGame game)
    {
        var games = List.Games;
        int i = games.IndexOf(game);
        if (i < 0) return false;
        bool afterPrev = i == 0 || CompareNames(games[i - 1].Name, game.Name) <= 0;
        bool beforeNext = i == games.Count - 1 || CompareNames(game.Name, games[i + 1].Name) <= 0;
        if (afterPrev && beforeNext) return false;
        games.RemoveAt(i);
        int at = SortedIndex(games, game.Name);
        games.Insert(at, game);
        return at != i;
    }

    private bool Fail(string message)
    {
        _error.Text = message;
        System.Media.SystemSounds.Beep.Play();
        return false;
    }

    private void AddGame()
    {
        if (!TryApply()) return;
        if (CheatStore.List is null) CheatStore.SetOpened(new CheatList());
        var game = new CheatGame(NewGameName);
        game.Cheats.Add(new Cheat(NewCheatName));
        List.Games.Insert(SortedIndex(List.Games, game.Name), game);
        _filter.Text = "";
        CheatStore.MarkEdited();
        Rebuild(game);
        FocusName();
    }

    private void AddCheat()
    {
        if (!TryApply()) return;
        var tag = _tree.SelectedNode?.Tag;
        var game = tag as CheatGame ?? (_tree.SelectedNode?.Parent?.Tag as CheatGame);
        if (game is null) return;
        if (game.Cheats.Count >= CheatList.MaxCheats)
        {
            Fail($"A game can have at most {CheatList.MaxCheats} cheats.");
            return;
        }
        var cheat = new Cheat(NewCheatName);
        int at = tag is Cheat c ? game.Cheats.IndexOf(c) + 1 : game.Cheats.Count;
        game.Cheats.Insert(at, cheat);
        CheatStore.MarkEdited();
        Rebuild(cheat);
        FocusName();
    }

    private void FocusName()
    {
        _name.Focus();
        _name.SelectAll();
    }

    private void DeleteSelected()
    {
        var node = _tree.SelectedNode;
        if (node is null) return;
        _dirty = false;
        object? next = null;
        switch (node.Tag)
        {
            case CheatGame g:
                if (MessageBox.Show(this, $"Delete the game \"{g.Name}\" with its {g.Cheats.Count} cheats?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                int gi = List.Games.IndexOf(g);
                List.Games.RemoveAt(gi);
                next = gi < List.Games.Count ? List.Games[gi] : List.Games.LastOrDefault();
                break;
            case Cheat c when node.Parent?.Tag is CheatGame g:
                if (MessageBox.Show(this, $"Delete the cheat \"{c.Name.Trim()}\" from {g.Name}?", Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                int ci = g.Cheats.IndexOf(c);
                g.Cheats.RemoveAt(ci);
                next = g.Cheats.Count == 0 ? g : g.Cheats[Math.Min(ci, g.Cheats.Count - 1)];
                break;
        }
        CheatStore.MarkEdited();
        Rebuild(next);
    }

    private void MoveCheat(int delta)
    {
        if (!TryApply()) return;
        if (_tree.SelectedNode is not { Tag: Cheat c, Parent.Tag: CheatGame g }) return;
        int i = g.Cheats.IndexOf(c), j = i + delta;
        if (j < 0 || j >= g.Cheats.Count) return;
        (g.Cheats[i], g.Cheats[j]) = (g.Cheats[j], g.Cheats[i]);
        CheatStore.MarkEdited();
        Rebuild(c);
    }

    // ------------------------------------------------------------ files

    private void OpenFile()
    {
        if (!TryApply()) return;
        using var dlg = new OpenFileDialog
        {
            Title = "Open a code list",
            Filter = "Code lists and ROM dumps (*.txt;*.bin;*.rom)|*.txt;*.bin;*.rom|GSPro code list (*.txt)|*.txt|" +
                     "Code list backup or ROM dump (*.bin;*.rom)|*.bin;*.rom|All files|*.*",
            InitialDirectory = Directory.Exists(Settings.BackupDir) ? Settings.BackupDir : null,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (CheatStore.List is not null &&
            MessageBox.Show(this, "Replace the current code list with this file?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            var (list, rom, what) = LoadFile(dlg.FileName);
            if (list.Games.Count == 0) throw new FormatException("No games found in the file.");
            CheatStore.SetOpened(list, rom);
            _status.Text = $"Opened {Path.GetFileName(dlg.FileName)} ({what}).";
        }
        catch (Exception e) when (e is FormatException or IOException or SharkException)
        {
            MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Reads a GSPro text file, a code list as the cartridge sends it, or a ROM dump.</summary>
    internal static (CheatList List, byte[]? Rom, string What) LoadFile(string path)
    {
        if (!path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".rom", StringComparison.OrdinalIgnoreCase))
            return (CheatList.LoadText(path), null, "GSPro code list");
        var data = File.ReadAllBytes(path);
        if (GameSharkRom.Find(data) is { } found)
            return (found.List, data, $"ROM dump, GameShark {found.Layout.Releases}, {GameSharkRom.VersionText(data)}");
        try
        {
            return (CheatList.FromCodeBlob(data), null, "code list from a cartridge");
        }
        catch (SharkException)
        {
            throw new FormatException("This file is neither a GameShark ROM dump with a known code list nor a code list backup.");
        }
    }

    private void SaveText()
    {
        if (!TryApply() || CheatStore.List is not { } list) return;
        using var dlg = new SaveFileDialog
        {
            Title = "Save the code list (GSPro format)",
            Filter = "GSPro code list (*.txt)|*.txt|All files|*.*",
            FileName = "codes.txt",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) list.SaveText(dlg.FileName);
    }

    /// <summary>Writes a copy of the opened ROM dump with the current list in it.</summary>
    private void SaveRom()
    {
        if (!TryApply() || CheatStore.List is not { } list || CheatStore.SourceRom is not { } rom) return;
        try
        {
            var found = GameSharkRom.Find(rom) ?? throw new SharkException("The opened ROM has no code list any more.");
            var image = GameSharkRom.BuildImage(rom, found, list);
            using var dlg = new SaveFileDialog
            {
                Title = "Save a ROM image with this code list",
                Filter = "ROM image (*.bin)|*.bin|All files|*.*",
                FileName = $"gameshark_rom_{DateTime.Now:yyyyMMdd_HHmm}.bin",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllBytes(dlg.FileName, image);
            int changed = 0;
            for (int i = 0; i < rom.Length; i++) if (rom[i] != image[i]) changed++;
            _status.Text = changed == 0
                ? "Saved: the image is the same as the opened ROM (the list is unchanged)."
                : $"Saved: {changed:N0} bytes differ from the opened ROM (code list at {found.Layout.Offset:X5}h).";
        }
        catch (SharkException e)
        {
            MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
