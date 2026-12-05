namespace XplorerLink.App;

/// <summary>
/// Picks the FreePSXBoot image to write to one card: the BIOS (this PS1's by default, or another one from
/// the folder, for a card made for another console) and the slot the card will boot from (by default the
/// slot it is written in; the image for the other slot can be written to take the card there later).
/// </summary>
internal sealed class FreePsxBootDialog : Form
{
    private sealed record BiosItem(uint Crc, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly int _cardSlot;                      // 0 or 1
    private readonly uint? _thisCrc;
    private readonly BiosInfo? _thisBios;
    private string _folder;
    private List<FreePsxBootImage> _images = [];

    private readonly Label _folderLabel = new() { AutoEllipsis = true, ForeColor = Theme.Text, BackColor = Color.Transparent };
    private readonly ComboBox _biosBox = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
        BackColor = Theme.Field, ForeColor = Theme.Text,
    };
    private readonly RadioButton _boot1 = new() { Text = "Slot 1", AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };
    private readonly RadioButton _boot2 = new() { Text = "Slot 2", AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent };
    private readonly Label _info = new() { ForeColor = Theme.Text, BackColor = Color.Transparent };
    private readonly Label _warning = new() { ForeColor = Theme.AccentBright, BackColor = Color.Transparent, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
    private readonly FireButton _write = new() { Text = "Write", Width = 92 };
    private readonly FireButton _cancel = new() { Text = "Cancel", Width = 92, DialogResult = DialogResult.Cancel };

    /// <summary>The image to write; set when the dialog returns OK.</summary>
    public FreePsxBootImage? Image { get; private set; }

    public string Folder => _folder;

    public FreePsxBootDialog(int cardSlot, string folder, BiosInfo? thisBios, uint? thisCrc)
    {
        _cardSlot = cardSlot;
        _folder = folder;
        _thisBios = thisBios;
        _thisCrc = thisCrc;

        Text = $"FreePSXBoot for the card in slot {cardSlot + 1}";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(620, 282);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9f);
        ForeColor = Theme.Text;
        BackColor = Theme.Back1;
        DoubleBuffered = true;
        Icon = Theme.EmblemIcon();

        Label Caption(string text, int y) => new()
        {
            Text = text, Location = new Point(14, y + 3), AutoSize = true, ForeColor = Theme.TextDim, BackColor = Color.Transparent,
        };
        var change = new FireButton { Text = "Change...", Width = 88, Location = new Point(518, 12) };
        _folderLabel.SetBounds(110, 16, 400, 20);
        _biosBox.SetBounds(110, 48, 496, 24);
        var bootPanel = new FlowLayoutPanel
        {
            Location = new Point(106, 82), Size = new Size(300, 28), BackColor = Color.Transparent, WrapContents = false,
        };
        bootPanel.Controls.AddRange([_boot1, _boot2]);
        _boot1.Margin = new Padding(3, 3, 24, 0);
        _boot2.Margin = new Padding(3, 3, 3, 0);
        _info.SetBounds(14, 120, 592, 60);
        _warning.SetBounds(14, 184, 592, 40);
        _write.Location = new Point(410, 238);
        _cancel.Location = new Point(514, 238);

        Controls.AddRange([
            Caption("Folder:", 14), _folderLabel, change,
            Caption("BIOS:", 48), _biosBox,
            Caption("Boots from:", 84), bootPanel,
            _info, _warning, _write, _cancel,
        ]);
        AcceptButton = _write;
        CancelButton = _cancel;

        (cardSlot == 0 ? _boot1 : _boot2).Checked = true;
        _biosBox.SelectedIndexChanged += (_, _) => UpdateChoice();
        _boot1.CheckedChanged += (_, _) => UpdateChoice();
        _boot2.CheckedChanged += (_, _) => UpdateChoice();
        change.Click += (_, _) => ChangeFolder();
        _write.Click += (_, _) =>
        {
            if (Image is null) return;
            DialogResult = DialogResult.OK;
        };
        LoadFolder();
    }

    protected override void OnPaintBackground(PaintEventArgs e) => Theme.PaintBackground(e.Graphics, ClientRectangle);

    private void ChangeFolder()
    {
        using var pick = new FolderBrowserDialog
        {
            Description = "The folder with the FreePSXBoot memory card images (subfolders such as slot1 and slot2 are searched too)",
            UseDescriptionForTitle = true,
            InitialDirectory = _folder,
        };
        if (pick.ShowDialog(this) != DialogResult.OK) return;
        _folder = pick.SelectedPath;
        LoadFolder();
    }

    private void LoadFolder()
    {
        _folderLabel.Text = _folder;
        try { _images = FreePsxBoot.All(_folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _images = [];
            _folderLabel.Text = $"{_folder}  ({e.Message})";
        }

        uint? keep = (_biosBox.SelectedItem as BiosItem)?.Crc ?? _thisCrc;
        _biosBox.Items.Clear();
        if (_thisCrc is uint crc)
        {
            string name = _thisBios is null ? "this PS1" : $"{_thisBios.Version} {_thisBios.Region}  {_thisBios.TextDate}";
            bool has = _images.Any(i => i.Crc == crc);
            _biosBox.Items.Add(new BiosItem(crc, $"{name}  ({crc:x8})  - this PS1{(has ? "" : ", no images in this folder")}"));
        }
        foreach (var bios in _images.Where(i => i.Crc != _thisCrc).GroupBy(i => i.Crc)
                     .Select(g => g.First()).OrderBy(i => i.BiosVersion).ThenBy(i => i.Region))
            _biosBox.Items.Add(new BiosItem(bios.Crc, bios.BiosLabel));

        int at = 0;
        for (int n = 0; n < _biosBox.Items.Count; n++)
            if (_biosBox.Items[n] is BiosItem item && item.Crc == keep) { at = n; break; }
        if (_biosBox.Items.Count > 0) _biosBox.SelectedIndex = at;
        UpdateChoice();
    }

    private void UpdateChoice()
    {
        int boot = _boot1.Checked ? 1 : 2;
        var bios = _biosBox.SelectedItem as BiosItem;
        Image = bios is null ? null : FreePsxBoot.Pick(_images, bios.Crc, boot);
        _write.Enabled = Image is not null;

        string target = $"Writes to: the card in slot {_cardSlot + 1} (everything on it is replaced; a backup is made first).";
        if (bios is null)
            _info.Text = $"{target}{Environment.NewLine}No FreePSXBoot images in this folder.";
        else if (Image is null)
            _info.Text = $"{target}{Environment.NewLine}No image in this folder for this BIOS and slot {boot}.";
        else
            _info.Text = $"{target}{Environment.NewLine}Image: {Path.GetFileName(Image.Path)}{Environment.NewLine}" +
                         $"Build {Image.Build} (the newest in the folder for this BIOS and slot).";

        var notes = new List<string>();
        if (Image is not null && boot != _cardSlot + 1)
            notes.Add($"This card only boots FreePSXBoot from slot {boot}: put it in slot {boot} before you switch on the PS1.");
        if (Image is not null && _thisCrc is uint mine && bios!.Crc != mine)
            notes.Add("This image is for another BIOS: it does not boot on this PS1.");
        _warning.Text = string.Join(Environment.NewLine, notes);
    }
}
