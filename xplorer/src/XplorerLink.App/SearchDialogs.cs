using System.Globalization;

namespace XplorerLink.App;

/// <summary>Small themed dialog base: labels + text boxes + OK/Cancel.</summary>
internal abstract class FireDialog : Form
{
    private int _y = 14;
    private readonly ToolTip _tips = new();

    protected FireDialog(string title)
    {
        Text = title;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9f);
        ForeColor = Theme.Text;
        BackColor = Theme.Back1;
        DoubleBuffered = true;
        ClientSize = new Size(380, 100);
    }

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackground(e.Graphics, ClientRectangle);

    protected void AddText(string text)
    {
        var l = new Label { Text = text, AutoSize = false, BackColor = Color.Transparent, ForeColor = Theme.TextDim };
        l.SetBounds(14, _y, 352, 34);
        Controls.Add(l);
        _y += 38;
    }

    protected T AddField<T>(string label, T box, string? tip = null) where T : Control
    {
        var l = new Label { Text = label, AutoSize = false, BackColor = Color.Transparent, ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleLeft };
        l.SetBounds(14, _y, 110, 24);
        box.SetBounds(126, _y, 240, 24);
        box.BackColor = Theme.Field;
        box.ForeColor = Theme.Accent;
        if (box is TextBox t) t.BorderStyle = BorderStyle.FixedSingle;
        if (tip is not null) _tips.SetToolTip(box, tip);
        Controls.Add(l);
        Controls.Add(box);
        _y += 32;
        return box;
    }

    /// <summary>Adds OK/Cancel; <paramref name="validate"/> returns an error message or null.</summary>
    protected void AddButtons(Func<string?> validate)
    {
        var error = new Label { AutoSize = false, BackColor = Color.Transparent, ForeColor = Color.FromArgb(255, 120, 90) };
        error.SetBounds(14, _y + 4, 170, 34);
        var ok = new FireButton { Text = "OK", Width = 84 };
        var cancel = new FireButton { Text = "Cancel", Width = 84, DialogResult = DialogResult.Cancel };
        ok.Location = new Point(190, _y + 6);
        cancel.Location = new Point(282, _y + 6);
        ok.Click += (_, _) =>
        {
            var msg = validate();
            if (msg is null) DialogResult = DialogResult.OK;
            else error.Text = msg;
        };
        Controls.AddRange([error, ok, cancel]);
        AcceptButton = ok;
        CancelButton = cancel;
        ClientSize = new Size(380, _y + 50);
    }

    /// <summary>Parses "123", "0x7B", "$7B" or "7Bh".</summary>
    public static bool TryNumber(string s, out uint v)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return uint.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);
        if (s.StartsWith('$')) return uint.TryParse(s[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);
        if (s.EndsWith('h') || s.EndsWith('H')) return uint.TryParse(s[..^1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);
        return uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
    }

    protected static uint MaxFor(SearchSize size) => size switch
    {
        SearchSize.Byte => 0xFF,
        SearchSize.Word => 0xFFFF,
        _ => 0xFFFFFFFF,
    };
}

/// <summary>Asks for one value (Value) or a range (Ranged).</summary>
internal sealed class ValueDialog : FireDialog
{
    private readonly TextBox _a = new();
    private readonly TextBox? _b;

    public uint A { get; private set; }
    public uint B { get; private set; }

    public ValueDialog(bool range, SearchSize size) : base(range ? "Ranged" : "Value")
    {
        AddText(range
            ? "Keep the addresses whose value is now between these two values."
            : "Keep the addresses that now have this value.");
        const string tip = "Decimal (100), or hex as 0x64, $64 or 64h";
        AddField(range ? "From" : "Value", _a, tip);
        if (range) _b = AddField("To", new TextBox(), tip);
        AddButtons(() =>
        {
            if (!TryNumber(_a.Text, out var a) || a > MaxFor(size)) return $"Enter a number from 0 to {MaxFor(size)}.";
            uint b = a;
            if (_b is not null && (!TryNumber(_b.Text, out b) || b > MaxFor(size))) return $"Enter a number from 0 to {MaxFor(size)}.";
            A = Math.Min(a, b);
            B = Math.Max(a, b);
            return null;
        });
    }
}

/// <summary>Asks for a value to write to one address right now.</summary>
internal sealed class SetValueDialog : FireDialog
{
    private readonly TextBox _value = new();

    public uint Value { get; private set; }

    public SetValueDialog(uint address, uint current, SearchSize size) : base("Set Value")
    {
        AddText($"Write a new value at {address:X8}h ({(int)size * 8} bit) now. " +
                "The game can change it again later; for a value that stays, use Add to Cheats.");
        _value.Text = current.ToString(CultureInfo.InvariantCulture);
        AddField("Value", _value, "Decimal (100), or hex as 0x64, $64 or 64h");
        AddButtons(() =>
        {
            if (!TryNumber(_value.Text, out var v) || v > MaxFor(size)) return $"Enter a value from 0 to {MaxFor(size)}.";
            Value = v;
            return null;
        });
        Shown += (_, _) => { _value.Focus(); _value.SelectAll(); };
    }
}

/// <summary>Turns a found address into a cheat in the cheat list.</summary>
internal sealed class AddCheatDialog : FireDialog
{
    private readonly ComboBox _game = new() { DropDownStyle = ComboBoxStyle.DropDown, FlatStyle = FlatStyle.Flat };
    private readonly TextBox _name = new() { Text = "Infinite " };
    private readonly TextBox _value = new();
    private readonly Label _codes = new() { AutoSize = false, BackColor = Color.Transparent, ForeColor = Theme.Accent, Font = new Font("Consolas", 10f) };

    public string GameName => _game.Text.Trim();
    public string CheatName => _name.Text.Trim();
    public List<CheatCode> Codes { get; private set; } = [];

    public AddCheatDialog(uint address, uint value, SearchSize size, IEnumerable<string> games, string? lastGame)
        : base("Add to Cheats")
    {
        AddText($"Address {address:X8}h ({(int)size * 8} bit). The cheat keeps the value below at this address.");
        _game.Items.AddRange(games.Cast<object>().ToArray());
        _game.Text = lastGame ?? "";
        AddField("Game", _game, "Pick a game from the list, or type a new name");
        AddField("Cheat name", _name);
        _value.Text = value.ToString(CultureInfo.InvariantCulture);
        AddField("Value", _value, "Decimal (100), or hex as 0x64, $64 or 64h");
        AddField("Code", _codes);

        void Preview()
        {
            _codes.Text = TryNumber(_value.Text, out var v) && v <= MaxFor(size)
                ? string.Join("  ", MemorySearch.CodesFor(address, v, size))
                : "-";
        }
        _value.TextChanged += (_, _) => Preview();
        Preview();

        AddButtons(() =>
        {
            if (GameName.Length == 0) return "Enter a game name.";
            if (GameName.Contains('"')) return "The game name cannot contain a quote.";
            if (CheatName.Length == 0 || CheatName.StartsWith('$')) return "Enter a cheat name.";
            if (!TryNumber(_value.Text, out var v) || v > MaxFor(size)) return $"Enter a value from 0 to {MaxFor(size)}.";
            Codes = MemorySearch.CodesFor(address, v, size);
            return null;
        });
        Shown += (_, _) => { _name.Focus(); _name.SelectionStart = _name.Text.Length; };
    }
}
