using System.Diagnostics;

namespace SharkLink.App;

/// <summary>
/// GameShark 2.0 - 2.4 over the Comms Link (RP2350 adapter). Connect talks to the main menu or a game
/// (<see cref="GameShark2Client"/>). The code list is only reachable while the PS1 starts (boot update
/// link): Download / Upload Codes ask for a reset, load a small program that keeps the PS1 waiting (black
/// screen) and reads the ROM and writes the code list area of the flash (<see cref="GameShark2Session"/>),
/// until Disconnect restarts the PS1 and Shark Link connects to its menu again.
/// </summary>
internal sealed partial class MainForm
{
    /// <summary>Reports to the UI thread from a worker (status text).</summary>
    private sealed class UiProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    /// <summary>
    /// Connect with a 2.x: the Comms Link of its main menu or of a game (memory, search, memory cards).
    /// </summary>
    private async Task ConnectGs2MenuAsync()
    {
        var choice = _portBox.SelectedItem as string ?? AutoPort;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _busy = true;
        UpdateUi();
        SetStatus("Connecting...");
        try
        {
            bool eq = IsEqualizerChosen;
            _client = await Task.Run(() => GameShark2Client.Connect(ResolvePort(choice), ct, eq), ct);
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

    private bool IsEqualizerChosen => _cartBox.SelectedItem as string == CartEq;

    private static string ResolvePort(string choice) => choice == AutoPort
        ? LptUsbLink.FindAdapter() ?? throw new SharkException("No LPTUSB adapter found. Is it plugged in, and are GSPro / X-Link closed?")
        : choice;

    /// <summary>
    /// The code list of a 2.x is only reachable while the PS1 starts (boot update link): ask for a reset, load
    /// the Shark Link program and read the ROM. True when that worked; the PS1 then waits until Disconnect.
    /// </summary>
    private async Task<bool> StartGs2BootAsync()
    {
        var nl = Environment.NewLine;
        // in a game the program can be started through the cheat engine (the only way on an Equalizer)
        var inGame = _client as GameShark2Client;
        if (inGame is not null)
        {
            _busy = true;
            UpdateUi();
            try
            {
                if (await Task.Run(() => inGame.GetMode()) != CartMode.Game) inGame = null;
            }
            catch (Exception)
            {
                inGame = null;
            }
            finally
            {
                _busy = false;
                UpdateUi();
            }
        }
        bool equalizer = IsEqualizerChosen;
        if (inGame is null && equalizer)
        {
            MessageBox.Show(this,
                $"The Equalizer gives its code list only from a running game (it has no start-up update link).{nl}{nl}" +
                $"Start a game from the Equalizer menu, click Connect (if not connected), then try again. Shark Link stops " +
                $"the game, reads the ROM and the code list, and Disconnect restarts the PS1 into the Equalizer menu.",
                "Equalizer code list", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        string title = equalizer ? "Equalizer code list" : "GameShark 2.x code list";
        if (inGame is not null)
        {
            if (MessageBox.Show(this,
                    $"A game is running. Shark Link stops it and takes over the PS1 to read the ROM and the code list " +
                    $"(black screen). Disconnect restarts the PS1 into the cartridge's menu.{nl}{nl}Continue?",
                    title, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
                return false;
        }
        else if (MessageBox.Show(this,
                $"The code list of a GameShark 2.0 – 2.4 is read and written while the PS1 starts.{nl}{nl}" +
                $"1. Click OK.{nl}" +
                $"2. Then press the PS1's reset button (or switch it off and on) within 2 minutes, with the cartridge switch ON.{nl}{nl}" +
                $"The PS1 then waits with a black screen while you work on the code list. Disconnect restarts it into the " +
                $"GameShark menu.{nl}{nl}" +
                $"No reset needed when a game runs: start one from the GameShark menu, Connect, then try again.",
                title, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
            return false;
        if (inGame is null) _client?.Dispose();
        _client = null;

        var choice = _portBox.SelectedItem as string ?? AutoPort;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _busy = true;
        UpdateUi();
        _progress.Value = 0;
        _progress.Maximum = GameShark2Boot.RomSize;
        var progress = new Progress<int>(n => _progress.Value = Math.Min(n, _progress.Maximum));
        SetStatus("Opening the adapter...");
        try
        {
            var (session, rom, backup) = await Task.Run(() =>
            {
                GameShark2Session s;
                if (inGame is not null)
                {
                    StatusFromWorker("Starting the Shark Link program from the game...");
                    try { s = inGame.StartSession(ct); }
                    finally { inGame.Dispose(); }    // the link now belongs to the session (or is closed)
                }
                else
                {
                    s = GameShark2Session.Start(ResolvePort(choice), 120_000, new UiProgress<string>(StatusFromWorker), ct);
                }
                try
                {
                    StatusFromWorker("Reading the GameShark ROM (256 KB, about 20 seconds)...");
                    var r = s.ReadRom(progress);
                    Directory.CreateDirectory(Settings.BackupDir);
                    var file = Path.Combine(Settings.BackupDir, $"gs2_rom_{DateTime.Now:yyyyMMdd_HHmmss}.bin");
                    File.WriteAllBytes(file, r);
                    return (s, r, file);
                }
                catch
                {
                    s.Dispose();
                    throw;
                }
            }, ct);
            _gs2 = session;
            _gs2Rom = rom;
            Settings.LastPort = session.PortName;
            string version = GameSharkRom.VersionText(rom).Replace("Version ", "");
            var found = GameSharkRom.Find(rom);
            string cart = $"{GameShark2Boot.CartName(rom)} {version}";
            _cartLabel.Text = $"{cart}  ·  PS1 waits";
            SetStatus($"Connected: {cart}" +
                      (found is null ? ", no code list found in the ROM" : $", {found.List.Games.Count} games on the cartridge") +
                      $". ROM saved as {Path.GetFileName(backup)}. Disconnect restarts the PS1.");
        }
        catch (Exception e)
        {
            _cartLabel.Text = "Not connected";
            ShowError(e);
        }
        finally
        {
            _busy = false;
            UpdateUi();
        }
        return _gs2 is not null;
    }

    private async Task DisconnectGs2Async()
    {
        var s = _gs2;
        _gs2 = null;
        _gs2Rom = null;
        _busy = true;
        UpdateUi();
        try
        {
            if (s is not null) await Task.Run(s.Dispose);
        }
        finally
        {
            _busy = false;
            _cartLabel.Text = "Not connected";
            SetStatus($"Disconnected: the PS1 restarts into the {(IsEqualizerChosen ? "Equalizer" : "GameShark")} menu.");
            UpdateUi();
        }
        await ReconnectGs2MenuAsync();
    }

    /// <summary>After the PS1 restarted: connect to its menu again (it takes a few seconds to start).</summary>
    private async Task ReconnectGs2MenuAsync()
    {
        var choice = _portBox.SelectedItem as string ?? AutoPort;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _busy = true;
        UpdateUi();
        bool eq = IsEqualizerChosen;
        string cart = eq ? "Equalizer" : "GameShark";
        SetStatus($"The PS1 restarts into the {cart} menu; connecting again...");
        try
        {
            _client = await Task.Run(() =>
            {
                var port = ResolvePort(choice);
                long until = Environment.TickCount64 + 30_000;
                while (true)
                {
                    try
                    {
                        return GameShark2Client.Connect(port, ct, eq);
                    }
                    catch (SharkException) when (Environment.TickCount64 < until)
                    {
                        // the menu is not up yet
                    }
                }
            }, ct);
            ShowCart();
            SetStatus($"Connected to the {cart} menu again.");
        }
        catch (Exception e)
        {
            _client = null;
            SetStatus($"Disconnected. Click Connect when the {cart} menu shows" + (e is OperationCanceledException ? "." : $" ({e.Message})"));
        }
        finally
        {
            _busy = false;
            UpdateUi();
        }
    }

    /// <summary>Runs a 2.x operation on a worker thread; the work returns an action that updates the UI.</summary>
    private async Task RunGs2Async(string what, Func<GameShark2Session, IProgress<int>, CancellationToken, Action> work)
    {
        if (_gs2 is not { } session || _busy) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _progress.Value = 0;
        _progress.Maximum = 1;
        var progress = new Progress<int>(n => _progress.Value = Math.Min(n, _progress.Maximum));
        SetStatus(what + "...");
        _busy = true;
        UpdateUi();
        try
        {
            var done = await Task.Run(() => work(session, progress, ct), ct);
            done();
        }
        catch (Exception e)
        {
            ShowError(e);
            if (e is not OperationCanceledException)
            {
                // out of step: give up the session (the PS1 must be switched off and on again)
                _gs2 = null;
                _gs2Rom = null;
                _ = Task.Run(session.Dispose);
                _cartLabel.Text = "Not connected (switch the PS1 off, then Connect again)";
            }
        }
        finally
        {
            _busy = false;
            UpdateUi();
        }
    }

    /// <summary>The code list area of the ROM read when connecting.</summary>
    private static RomList FindGs2List(byte[] rom) =>
        GameSharkRom.Find(rom) ?? throw new SharkException("No code list found in this GameShark's ROM.");

    /// <summary>Download Codes on a 2.x: read the code list area again and show the list.</summary>
    private async Task DownloadGs2Async()
    {
        var rom0 = _gs2Rom;
        if (rom0 is null) return;
        await RunGs2Async("Reading the code list", (s, p, ct) =>
        {
            var rom = (byte[])rom0.Clone();
            var layout = FindGs2List(rom).Layout;
            int off = layout.Offset, len = layout.End - off;
            SetProgressMaximum(len);
            var sw = Stopwatch.StartNew();
            s.ReadRom(off, len, p).CopyTo(rom, off);
            var found = FindGs2List(rom);
            var blob = rom[off..found.ListEnd];
            var secs = sw.Elapsed.TotalSeconds;
            return () =>
            {
                _gs2Rom = rom;
                CheatStore.SetDownloaded(found.List, blob);
                SetStatus($"Downloaded {found.List.Games.Count} games, {found.List.CheatCount} cheats, {found.List.CodeCount} codes " +
                          $"({blob.Length:N0} bytes) in {secs:F1} s");
                ShowCheats();
            };
        });
    }

    /// <summary>
    /// Upload Codes on a 2.x: build the new code list area from the ROM read when connecting, write only the
    /// flash pages that change (the GameShark's program is never touched), then read the area back and compare.
    /// </summary>
    private async Task UploadGs2Async(CheatList list)
    {
        var rom = _gs2Rom;
        if (rom is null) return;
        var nl = Environment.NewLine;
        RomList found;
        byte[] image;
        try
        {
            found = FindGs2List(rom);
            if (found.Layout.Offset < 0x20000)
                throw new SharkException($"Writing the code list of a GameShark {found.Layout.Releases} is not supported.");
            image = GameSharkRom.BuildImage(rom, found, list);
            // the Equalizer menu loads only 0xC000 bytes of list (1F04C000h-1F057FFFh) at start
            if (GameShark2Boot.CartName(rom) == "Equalizer" && GameSharkRom.Find(image) is { } built && built.ListEnd > 0x38000)
                throw new SharkException($"The list is {built.ListEnd - found.Layout.Offset:N0} bytes; the Equalizer reads at most 49,152 bytes. Remove some games or cheats.");
            // self-check before anything is sent: the new image must read back as the same list
            var check = GameSharkRom.Find(image)?.List;
            var plain = list.Clone();
            foreach (var cheat in plain.Games.SelectMany(g => g.Cheats)) cheat.IsMaster = false;
            if (check is null || !check.SameContent(plain))
                throw new SharkException("Internal check failed: the encoded list does not read back the same. Nothing was sent.");
        }
        catch (SharkException e)
        {
            MessageBox.Show(this, "The code list cannot be written:" + nl + nl + e.Message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        int off = found.Layout.Offset, len = found.Layout.End - off;
        var area = image[off..(off + len)];
        int pages = 0;
        for (int i = 0; i < len; i += 128)
            if (!rom.AsSpan(off + i, 128).SequenceEqual(area.AsSpan(i, 128))) pages++;
        if (pages == 0)
        {
            SetStatus("The GameShark already has this list: nothing to write.");
            return;
        }
        if (MessageBox.Show(this,
                $"Write this code list to the GameShark?{nl}{nl}" +
                $"{list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes{nl}" +
                $"{pages} of {len / 128} flash pages of the code list area change.{nl}{nl}" +
                $"Only the code list area is written; the GameShark's own program is not touched. The whole ROM was " +
                $"saved in the backups folder when you connected. The list is read back and compared afterwards.{nl}{nl}" +
                $"Do NOT switch the PS1 off and do NOT unplug the adapter until the app says it is done.",
                "Upload Codes", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            return;

        await RunGs2Async("Writing the code list (do not switch off)", (s, p, ct) =>
        {
            SetProgressMaximum(len);
            var sw = Stopwatch.StartNew();
            var (written, failed) = s.Flash(off, area, p, ct);
            StatusFromWorker("Reading the code list back to check it...");
            var back = s.ReadRom(off, len, p);
            var now = (byte[])rom.Clone();
            back.CopyTo(now, off);
            bool same = back.AsSpan().SequenceEqual(area);
            string? after = null;
            if (!same)
            {
                Directory.CreateDirectory(Settings.BackupDir);
                after = Path.Combine(Settings.BackupDir, $"gs2_rom_after_write_{DateTime.Now:yyyyMMdd_HHmmss}.bin");
                File.WriteAllBytes(after, now);
            }
            var secs = sw.Elapsed.TotalSeconds;
            return () =>
            {
                _gs2Rom = now;
                if (same)
                {
                    var f = FindGs2List(now);
                    CheatStore.SetDownloaded(f.List, now[off..f.ListEnd]);
                    SetStatus($"Code list written and checked: {written} pages in {secs:F1} s. Disconnect restarts the PS1.");
                    MessageBox.Show(this,
                        $"The code list is on the GameShark and has been read back: it is exactly right.{nl}{nl}" +
                        $"Click Disconnect to restart the PS1 into the GameShark menu.",
                        "Upload Codes", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    SetStatus($"Writing FAILED ({failed} pages could not be written).");
                    MessageBox.Show(this,
                        $"The code list read back from the GameShark is not the list that was sent ({failed} pages failed).{nl}{nl}" +
                        $"Do NOT switch the PS1 off: try Upload Codes again. The GameShark's own program was not touched." +
                        $"{nl}{nl}What is on the cartridge now is saved as:{nl}{after}",
                        "Upload Codes", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
        });
    }
}
