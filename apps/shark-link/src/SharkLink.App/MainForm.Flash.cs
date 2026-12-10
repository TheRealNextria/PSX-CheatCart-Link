namespace SharkLink.App;

/// <summary>
/// Flash ROM: a whole new ROM for a Pro 3.0 - 3.2 over the cable (command 67h, as GSPro's Upgrade). The image
/// may be a plain dump (.bin, Shark Link encrypts it) or an encrypted upgrade file (.enc, as psxgs_p.enc).
/// </summary>
internal sealed partial class MainForm
{
    private async Task FlashRomAsync()
    {
        var nl = Environment.NewLine;
        if (_client is not GameSharkClient { Info: { } info } || info.Version < GameSharkClient.MinUpgradeVersion)
        {
            MessageBox.Show(this,
                "Flash ROM works with a GameShark Pro / Action Replay Pro 3.0, 3.1 or 3.2 (V3 cable) in its main menu." + nl + nl +
                "Choose Pro 3.x next to Connect and connect while the cartridge shows its main menu.",
                "Flash ROM", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new OpenFileDialog
        {
            Title = "Choose the ROM to flash onto the cartridge",
            Filter = "ROM image (*.bin;*.enc;*.rom)|*.bin;*.enc;*.rom|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        byte[] plain, encrypted;
        try
        {
            (plain, encrypted) = DatelRom.Load(File.ReadAllBytes(dlg.FileName));
        }
        catch (Exception e) when (e is SharkException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, e.Message, "Flash ROM", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        string file = Path.GetFileName(dlg.FileName);
        string brand = DatelRom.Brand(plain);
        string version = GameSharkRom.VersionText(plain);
        // the text is not exact: the Pro 3.2 ROMs say "Version 3.1" (the menu's 66h answer has the real version)
        string image = $"{(brand.Length > 0 ? brand : "unknown brand")}, ROM text \"{version}\"";

        // another brand (GameShark on an Action Replay or the other way round) works, but ask first
        string imageKey = DatelRom.BrandKey(brand), cartKey = DatelRom.BrandKey(info.TypeName);
        if (imageKey.Length > 0 && cartKey.Length > 0 && imageKey != cartKey &&
            MessageBox.Show(this,
                $"{file} is a {brand} ROM; the cartridge is a {info.TypeName}.{nl}{nl}" +
                $"The two share boot code and cheat engine, so this works, but the cartridge then starts as {brand} " +
                $"(its name, title picture, code list and menu functions).{nl}{nl}Flash it anyway?",
                "Flash ROM: another brand", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        if (DatelRom.NeedsBigCart(plain) &&
            MessageBox.Show(this,
                $"{file} holds data after 384 KB: it needs a cartridge with 512 KB of flash. On a 384 KB cartridge the " +
                $"write fails and the cartridge may no longer start.{nl}{nl}Is this a 512 KB cartridge?",
                "Flash ROM: 512 KB image", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        var keepAnswer = MessageBox.Show(this,
            $"Keep the code list that is on the cartridge now?{nl}{nl}" +
            $"Yes: the cartridge copies its current code list and settings into the new ROM.{nl}" +
            $"No: the code list in {file} is used.",
            "Flash ROM: code list", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (keepAnswer == DialogResult.Cancel) return;
        bool keep = keepAnswer == DialogResult.Yes;
        bool canCheck = info.SupportsCodeList;

        if (MessageBox.Show(this,
                $"Flash {file} ({image}, {encrypted.Length / 1024} KB) onto the {info.TypeName}?{nl}{nl}" +
                (canCheck ? $"1. The code list on the cartridge is downloaded and saved as a backup.{nl}" : "") +
                $"{(canCheck ? "2" : "1")}. The image is sent (about a minute); the cartridge decrypts it and writes both flash chips.{nl}" +
                $"{(canCheck ? "3" : "2")}. The cartridge restarts the PS1; Shark Link waits for the new main menu" +
                (canCheck && keep ? " and compares the code list with the backup." : ".") + nl + nl +
                $"The cartridge's own ROM cannot be read over the cable, so there is no backup of it. If the write fails " +
                $"or the new ROM does not start, the upgrade receiver is gone too: then only Unirom or a flash programmer " +
                $"can bring the cartridge back.{nl}{nl}" +
                $"Do NOT switch the PS1 off and do NOT unplug the adapter until Shark Link says it is done.",
                "Flash ROM", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return;

        int steps = canCheck ? 3 : 2;
        await RunAsync("Flash ROM", (c, p, ct) =>
        {
            var g = c as GameSharkClient ?? throw new SharkException("Not connected to a Pro 3.x.");
            if (g.GetMode(ct) != CartMode.Menu)
                throw new SharkException("The cartridge is not in its main menu. Reset the PS1 to the menu and try again.");
            g.GetInfo(ct);
            int step = 1;
            byte[]? old = null;
            string? backup = null;
            if (canCheck)
            {
                StatusFromWorker($"Step 1/{steps}: downloading the code list for the backup...");
                old = g.DownloadCodes(p, SetProgressMaximum, ct);
                backup = SaveBackup(old, "codes_before_flash");
                try { CheatList.FromCodeBlob(old).SaveText(Path.ChangeExtension(backup, ".txt")); }
                catch (SharkException) { /* the .bin is the backup */ }
                step++;
            }
            int s = step;
            SetProgressMaximum(encrypted.Length);
            g.UpgradeRom(encrypted, keep, p, stage => StatusFromWorker(stage switch
            {
                GameSharkClient.UpgradeStage.WaitingForCartridge => $"Step {s}/{steps}: waiting for the cartridge's upgrade receiver...",
                GameSharkClient.UpgradeStage.Sending => $"Step {s}/{steps}: sending {file} (do not switch off)...",
                GameSharkClient.UpgradeStage.Decrypting => $"Step {s}/{steps}: the cartridge decrypts the image (do not switch off)...",
                _ => $"Step {s}/{steps}: the cartridge writes its flash (do not switch off)...",
            }), ct);

            StatusFromWorker($"Step {steps}/{steps}: the cartridge restarts the PS1; waiting for its main menu...");
            string? menuProblem = null;
            try { g.WaitForMenu(TimeSpan.FromSeconds(120), CancellationToken.None); }
            catch (SharkException) { menuProblem = "The new ROM was written, but its main menu did not answer within 2 minutes."; }
            var now = menuProblem is null ? g.Info : null;
            bool? listSame = null;
            string? after = null;
            if (now is { SupportsCodeList: true } && keep && old is not null)
            {
                StatusFromWorker($"Step {steps}/{steps}: downloading the code list to compare it...");
                var back = g.DownloadCodes(p, SetProgressMaximum, CancellationToken.None);
                listSame = back.AsSpan().SequenceEqual(old);
                if (listSame == false) after = SaveBackup(back, "codes_after_flash");
            }
            return () =>
            {
                ShowCart();
                string result = menuProblem ?? $"Flashed: the cartridge now reports {now?.Summary}.";
                if (listSame == true) result += " The code list is the same as before.";
                if (listSame == false) result += $" The code list differs from the backup (saved as {Path.GetFileName(after)}).";
                SetStatus(result);
                MessageBox.Show(this,
                    result + (backup is null ? "" : $"{nl}{nl}Backup of the old code list:{nl}{backup}") +
                    (menuProblem is null ? "" : $"{nl}{nl}Look at the TV: if the cartridge's intro or menu shows, click Connect. " +
                                                "If the screen stays black, the cartridge needs Unirom or a programmer."),
                    "Flash ROM", MessageBoxButtons.OK, menuProblem is null && listSame != false ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            };
        }, encrypted.Length);
    }
}
