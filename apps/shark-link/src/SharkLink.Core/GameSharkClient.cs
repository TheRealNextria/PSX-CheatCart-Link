using System.Text;

namespace SharkLink;

public enum CartMode
{
    Unknown,
    Menu,
    Game,
}

/// <summary>The cartridge's reply to command 66h (only answered in the main menu).</summary>
public sealed record CartInfo(byte Console, byte Type, int Version, string Text)
{
    /// <summary>
    /// Lowest version with the code list commands 7Ch / 7Dh. The cartridges send 2Ch (GameShark Pro 3.0),
    /// 2Dh (Action Replay Pro France 3.0), 2Fh (GameShark Pro 3.1) and 31h (all Pro 3.2 releases), plus 100h.
    /// The 3.0 menus have no 7Ch / 7Dh; the 2.41 / 2.42 / 2.8x menus do not answer the cable at all. All 3.1 and
    /// 3.2 menus (GameShark, Action Replay UK / France / Japan, Game Buster) run the same 7Ch / 7Dh code.
    /// GSPro itself asks for 131h.
    /// </summary>
    public const int MinCodeListVersion = 0x12F;

    /// <summary>Which cartridges can send and receive their code list (for messages).</summary>
    public const string CodeListCarts = "Pro 3.1 and 3.2 releases (GameShark Pro, Action Replay Pro, Pro Action Replay 3, Game Buster)";

    public bool SupportsCodeList => Version >= MinCodeListVersion;

    /// <summary>The release that reports this type and version (from the ROMs' menu programs), or null if unknown.</summary>
    public string? ReleaseName
    {
        get
        {
            string? release = Version switch
            {
                0x12C or 0x12D => "3.0",
                0x12F => "3.1",
                0x131 => "3.2",
                _ => null,
            };
            string? brand = Type switch
            {
                1 => "GameShark Pro",
                2 => "Action Replay Pro (UK)",
                3 => "Pro Action Replay 3 (Japan)",
                4 => "Game Buster (Germany)",
                5 => "Action Replay Pro (France)",
                _ => null,
            };
            return release is null ? null : $"{brand ?? "Pro"} {release}";
        }
    }

    /// <summary>Why code list transfers are refused for this cartridge.</summary>
    public string CodeListRefusal =>
        $"This cartridge ({ReleaseName ?? $"version {Version:X3}h"}) cannot send or receive its code list over the cable. " +
        $"Code list download and upload work with the {CodeListCarts} only.";

    public string ConsoleName => Console == (byte)'P' ? "PlayStation" : $"unknown console ({Console:X2}h)";

    /// <summary>Cartridge types in GSPro's order (1 = the US GameShark, as a GameShark Pro 3.2 reports).</summary>
    public string TypeName => Type switch
    {
        1 => "GameShark (US - Interact)",
        2 => "Action Replay (UK - Datel)",
        3 => "Action Replay (Japan - Karat)",
        4 => "GameBuster (German - DataFlash)",
        5 => "Action Replay (France)",
        _ => $"unknown cartridge type {Type}",
    };

    public string Summary => Text.Length > 0 ? $"{TypeName}, {Text}" : $"{TypeName}, {ReleaseName ?? $"version {Version:X3}h"}";
}

/// <summary>
/// GameShark / Action Replay (Datel V3, PlayStation) commands, as GSPro ("PSX Utilities" 1.05) uses them.
/// Every command starts with the handshake 'G' -> 'g', 'T' -> 't', then one command byte.
/// Multi-byte values go MSB first, every byte is an exchange (the reply is the cartridge's byte).
/// See PROTOCOL.md ("Datel V3 commands").
/// </summary>
public sealed class GameSharkClient : Cartridge
{
    private const byte CmdReadMem = 0x01;      // in game: blocks of (addr32, len32) until (0, 0), then sum
    private const byte CmdWriteMem = 0x02;     // in game: same, PC -> cartridge
    private const byte CmdResume = 0x64;       // in game: leave the comms handler, the game continues
    private const byte CmdMode = 0x65;         // reply 1 = main menu, 2 = in game (and the game continues)
    private const byte CmdInfo = 0x66;         // menu: console, type, version, text
    private const byte CmdUpgrade = 0x67;      // menu: whole ROM upgrade (encrypted image), Pro 3.0 - 3.2
    private const byte CmdUploadCodes = 0x7C;  // menu: len32, data, sum32 -> 2 = flash written, 1 = sum error
    private const byte CmdDownloadCodes = 0x7D;// menu: -> len32, data, sum32
    private const byte CmdCardRead = 0x73;     // menu: name[20], slot, len32 -> len bytes of the file (no status)
    private const byte CmdCardDir = 0x74;      // menu: slot -> the saves on that card (BIOS firstfile / nextfile)
    private const byte CmdCardWrite = 0x78;    // menu: name[20], slot, len32, data -> 0 = written, 1-3 = error
    private const byte CmdCardDelete = 0x79;   // menu: name[20], slot -> 0 (always)
    private const byte CmdCardFormat = 0x7A;   // menu: slot -> 0 (always)
    private const byte CmdCardExists = 0x7B;   // menu: name[20], slot -> 1 = the file is there

    /// <summary>A memory card block: saves are whole blocks.</summary>
    public const int CardBlock = 8192;

    /// <summary>Longest save file name on a memory card (the directory holds 20 characters + 0).</summary>
    public const int CardNameLength = 20;

    /// <summary>Largest code list GSPro sends ("of 86016 bytes"); 1F01F000h..1F033FFFh on a Pro 3.x.</summary>
    public const int MaxCodeListSize = 86016;

    /// <summary>Memory reads and writes go in blocks of this size; cancel is checked between blocks.</summary>
    public const int MemoryBlock = 4096;

    private readonly LptUsbLink _link;

    private CartInfo? _info;
    public override CartInfo? Info => _info;
    public override string PortName => _link.PortName;
    public override string Name => _info?.TypeName ?? "GameShark";
    public override bool HasCardFileCommands => true;

    private GameSharkClient(LptUsbLink link) => _link = link;

    /// <summary>Optional step log for hardware debugging (the CLI's --log).</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>Opens the adapter, gets in step with the cartridge and asks where it is (menu / game).</summary>
    public static GameSharkClient Connect(string portName, CancellationToken ct = default)
    {
        var link = LptUsbLink.Open(portName);
        var client = new GameSharkClient(link);
        try
        {
            client.Synchronize(ct);
            if (client.GetMode(ct) == CartMode.Menu) client.GetInfo(ct);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets in step with the cartridge, as GSPro's 0x40b13a(3): one nibble handshake on its own, then
    /// byte 3 with a short timeout, until the reply is 'g' or 't'.
    /// </summary>
    public void Synchronize(CancellationToken ct = default)
    {
        // GSPro tries 60 times, then 100 times more with a pause; over USB each try costs a few ms per
        // status read, so fewer tries give the same total wait (a few seconds without a console)
        for (int i = 0; i < 80; i++)
        {
            ct.ThrowIfCancellationRequested();
            _link.ExchangeNibble(3, tries: 20);
            int r = _link.TryExchange(3, 5);
            if (r is 'g' or 't') { Log?.Invoke($"sync: {r:X2} after {i + 1} tries"); return; }
            if (i >= 40) Thread.Sleep(10);
        }
        throw new SharkException(
            "No answer from the GameShark. Check that the console is on, the cable is plugged in, and the " +
            "cartridge shows its main menu (or a game is running). Note: in the main menu only the Pro 3.0, " +
            "3.1 and 3.2 releases answer the cable.");
    }

    /// <summary>
    /// After a successful upload the cartridge restarts the console (menu program 800923BCh jumps to the BIOS
    /// at BFC00000h), so it does not answer until its main menu is back. Waits for that, up to
    /// <paramref name="timeout"/>, then reads mode and info again.
    /// </summary>
    public void WaitForMenu(TimeSpan timeout, CancellationToken ct = default)
    {
        var until = DateTime.UtcNow + timeout;
        Thread.Sleep(2000);                    // let the restart begin, so the old menu does not answer
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Synchronize(ct);
                if (GetMode(ct) == CartMode.Menu)
                {
                    GetInfo(ct);
                    return;
                }
            }
            catch (SharkException)
            {
                // still starting up
            }
            if (DateTime.UtcNow >= until)
                throw new SharkException("The GameShark did not come back to its main menu after writing the codes. " +
                                         "If the console shows the intro, go on to the main menu and use Download Codes to check the list.");
            Thread.Sleep(500);
        }
    }

    /// <summary>
    /// 'G' until 'g', then 'T' -> 't' (GSPro 0x40b061). In a game the first 'G' waits for the cartridge's poll.
    /// The cartridge only enters its command handler when it reads byte 3 (menu program 8009314Ch, Pro 3.2),
    /// and goes back to its loop (menu) or to the game after every command, so each command starts by getting
    /// in step. Measured on a Pro 3.2 in a game: 'G' without it times out (500 ms per try), with it the handshake
    /// takes about 10 ms. Inside a command (before 64h) it is not needed, but does no harm.
    /// </summary>
    private void Handshake()
    {
        for (int round = 0; round < 4; round++)
        {
            Synchronize();
            for (int i = 0; i < 25; i++)
            {
                int g = _link.TryExchange((byte)'G', LptUsbLink.StepTimeoutMs);
                if (g != 'g') { Log?.Invoke($"G -> {g:X2}"); continue; }
                int t = _link.TryExchange((byte)'T', LptUsbLink.StepTimeoutMs);
                Log?.Invoke($"G -> 67, T -> {t:X2}");
                if (t == 't') return;
            }
        }
        throw new SharkException("The GameShark does not accept commands (no reply to the handshake). Connect again.");
    }

    private void Command(byte cmd)
    {
        Handshake();
        var r = _link.Exchange(cmd);
        Log?.Invoke($"command {cmd:X2}h -> {r:X2}");
    }

    private byte Byte(byte send = 0) => _link.Exchange(send);

    private uint Exchange32(uint v)
    {
        var r = _link.Exchange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        return (uint)(r[0] << 24 | r[1] << 16 | r[2] << 8 | r[3]);
    }

    /// <summary>65h: main menu or in a game. In a game the cartridge lets the game continue afterwards.</summary>
    public override CartMode GetMode(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Command(CmdMode);
        Mode = Byte() switch
        {
            1 => CartMode.Menu,
            2 => CartMode.Game,
            _ => CartMode.Unknown,
        };
        return Mode;
    }

    /// <summary>66h (main menu): console 'P', cartridge type, version, text.</summary>
    public CartInfo GetInfo(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Command(CmdInfo);
        var head = _link.Exchange(new byte[4]);
        var text = head[3] > 0 ? _link.Exchange(new byte[head[3]]) : [];
        _info = new CartInfo(head[0], head[1], 0x100 + head[2], Encoding.Latin1.GetString(text).TrimEnd('\0').Trim());
        return _info;
    }

    /// <summary>
    /// 74h (main menu, Pro 3.2): the saves on a memory card, through the BIOS's firstfile / nextfile on
    /// "bu00:*" / "bu10:*" (menu program 800AB9D4h). Slot 0 = slot 1, 1 = slot 2.
    /// Null (FFh) when the cartridge does not count the card as ready. It sets that only when the card's
    /// status changes (800AC400h compares with the last status, which starts as "ready"): a card that has
    /// been in the slot since the PS1 was switched on gives FFh until it is pulled out and put back once
    /// while the GameShark menu runs. Tested on a Pro 3.2: after that the list works every time.
    /// The first card command after power-on also runs the BIOS _bu_init, which hangs the PS1 when a
    /// FreePSXBoot card is in a slot.
    /// </summary>
    public override List<CardSave>? ListCardFiles(int slot, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Command(CmdCardDir);
        var t = System.Diagnostics.Stopwatch.StartNew();
        int idle = _link.IdleTimeoutMs;
        _link.IdleTimeoutMs = 60_000;           // the BIOS card functions can be slow
        try { return ReadCardDir(slot, t, ct); }
        finally { _link.IdleTimeoutMs = idle; }
    }

    // The file commands (73h, 78h, 79h, 7Ah, 7Bh) call the BIOS file functions on "bu00:name" / "bu10:name"
    // directly (menu program 800AB6A8h..800AB9D0h). They do not set up the card BIOS themselves: 74h does
    // that the first time (InitCARD, StartCARD, _bu_init), so list a card before using these.

    /// <summary>
    /// 73h: reads <paramref name="length"/> bytes of a save (a whole number of 128-byte frames). The cartridge
    /// gives no status: check that the file exists first (it sends whatever its buffer holds otherwise).
    /// </summary>
    public override byte[] ReadCardFile(int slot, string name, int length, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (length <= 0 || length % 128 != 0 || length > 15 * CardBlock)
            throw new ArgumentOutOfRangeException(nameof(length));
        ct.ThrowIfCancellationRequested();
        Command(CmdCardRead);
        SendCardName(name, slot);
        Exchange32((uint)length);
        return WithIdleTimeout(() =>
        {
            var data = new byte[length];
            data[0] = _link.ExchangeWait(0, ct);   // the BIOS reads the whole file first
            if (length > 1) _link.Receive(length - 1, progress is null ? null : new Progress1(progress)).CopyTo(data, 1);
            return data;
        });
    }

    /// <summary>
    /// 78h: writes a save (whole 8 KB blocks). An existing file with that name is deleted first by the
    /// cartridge. Returns the cartridge's result: 0 = written, 1 = not all written, 2 = open failed,
    /// 3 = could not create the file (card full, bad name).
    /// </summary>
    public override int WriteCardFile(int slot, string name, byte[] data, IProgress<int>? progress = null, Action? writing = null,
        CancellationToken ct = default)
    {
        if (data.Length == 0 || data.Length % CardBlock != 0 || data.Length > 15 * CardBlock)
            throw new SharkException($"A save must be whole 8 KB blocks (1 to 15); this one is {data.Length} bytes.");
        ct.ThrowIfCancellationRequested();
        Command(CmdCardWrite);
        SendCardName(name, slot);
        Exchange32((uint)data.Length);
        _link.Send(data, progress);
        writing?.Invoke();
        int r = WithIdleTimeout(() => _link.ExchangeWait(0));   // not cancellable: the card is being written
        Log?.Invoke($"78h {name} slot {slot}: {r}");
        return r;
    }

    /// <summary>79h: deletes a save (the cartridge gives no result: check with <see cref="CardFileExists"/>).</summary>
    public override void DeleteCardFile(int slot, string name, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Command(CmdCardDelete);
        SendCardName(name, slot);
        WithIdleTimeout(() => _link.ExchangeWait(0));
    }

    /// <summary>7Ah: formats a card (all saves are lost; no result).</summary>
    public override void FormatCard(int slot, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Command(CmdCardFormat);
        Byte((byte)slot);
        WithIdleTimeout(() => _link.ExchangeWait(0));
    }

    /// <summary>7Bh: is there a file with this name (BIOS firstfile, so ? and * work as wildcards)?</summary>
    public override bool CardFileExists(int slot, string name, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Command(CmdCardExists);
        SendCardName(name, slot);
        return WithIdleTimeout(() => _link.ExchangeWait(0)) == 1;
    }

    // Characters tried first when scanning names: what product codes and titles use.
    private const string NameChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_ ";

    /// <summary>
    /// The file names on a card without 74h, by asking 7Bh with wildcards ("BA*", "BAS*", ...). Slower than
    /// 74h (one command per letter tried) but works when 74h answers FFh. Returns the names, sorted.
    /// </summary>
    public List<string> ScanCardNames(int slot, Action<int>? queries = null, CancellationToken ct = default)
    {
        var names = new List<string>();
        int n = 0;
        bool Ask(string pattern)
        {
            queries?.Invoke(++n);
            // the cartridge takes 20 characters: "...?*" at the end becomes "...?" (same matches)
            return CardFileExists(slot, pattern.Length > CardNameLength ? pattern.TrimEnd('*') : pattern, ct);
        }
        // prefix* matches at least one name
        void Walk(string prefix)
        {
            if (prefix.Length == CardNameLength || !Ask(prefix + "?*"))
            {
                names.Add(prefix);                  // nothing longer: prefix itself is the name
                return;
            }
            if (prefix.Length > 0 && Ask(prefix)) names.Add(prefix);
            bool found = false;
            foreach (char c in NameChars)
                if (Ask(prefix + c + "*")) { found = true; Walk(prefix + c); }
            if (found) return;
            // an unusual character (only looked for where no usual one goes on)
            foreach (char c in Enumerable.Range(0x21, 0x5E).Select(i => (char)i))
                if (c is not ('?' or '*') && !NameChars.Contains(c) && Ask(prefix + c + "*")) Walk(prefix + c);
        }
        if (Ask("*")) Walk("");
        Log?.Invoke($"card scan slot {slot}: {names.Count} name(s), {n} queries");
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    private void SendCardName(string name, int slot)
    {
        if (name.Length == 0 || name.Length > CardNameLength || name.Any(c => c is < ' ' or > '~'))
            throw new SharkException($"\"{name}\" is not a memory card file name (1 to {CardNameLength} ASCII characters).");
        var b = new byte[CardNameLength + 1];
        System.Text.Encoding.ASCII.GetBytes(name).CopyTo(b, 0);
        b[CardNameLength] = (byte)slot;
        _link.Exchange(b);
    }

    private T WithIdleTimeout<T>(Func<T> f)
    {
        int idle = _link.IdleTimeoutMs;
        _link.IdleTimeoutMs = 60_000;           // the BIOS card functions are slow (a full card write: seconds)
        try { return f(); }
        finally { _link.IdleTimeoutMs = idle; }
    }

    /// <summary>Progress for the rest of a transfer whose first byte came separately.</summary>
    private sealed class Progress1(IProgress<int> inner) : IProgress<int>
    {
        public void Report(int value) => inner.Report(value + 1);
    }

    private List<CardSave>? ReadCardDir(int slot, System.Diagnostics.Stopwatch t, CancellationToken ct)
    {
        var r0 = Byte((byte)slot);
        Log?.Invoke($"74h slot byte -> {r0:X2} after {t.ElapsedMilliseconds} ms");
        // 1 = card there, FFh = none. The cartridge answers only after the BIOS card calls; for a card it
        // has not seen yet (new card: clear + load directory) that takes far longer than the 250 ms step
        // timeout. If we give up, the cartridge waits for us forever (its exchange has no timeout).
        var first = _link.ExchangeWait(0, ct);
        Log?.Invoke($"74h slot {slot}: {first:X2}");
        if (first != 1) return null;
        Byte(1);                                // go on
        var files = new List<CardSave>();
        while (true)
        {
            var more = Byte();
            Log?.Invoke($"74h entry flag {more:X2}");
            if (more != 1) break;
            var name = _link.Exchange(new byte[20]);
            int size = (int)Exchange32(0);
            int len = Array.IndexOf(name, (byte)0);  // the rest of the 20 bytes is left-over memory
            files.Add(new CardSave(System.Text.Encoding.ASCII.GetString(name, 0, len < 0 ? name.Length : len), size));
            Log?.Invoke($"74h {Convert.ToHexString(name)} size {size}");
        }
        return files;
    }

    /// <summary>
    /// 7Dh (main menu): the whole code list as stored in the flash (count32 + games + 00h), checked with
    /// the cartridge's 32-bit sum. Whatever some cartridges send after the list's end byte (erased flash, the
    /// end of an older list) is left off; see <see cref="LastListExtent"/>. Not cancellable once started: a stopped transfer leaves the cartridge waiting.
    /// </summary>
    public byte[] DownloadCodes(IProgress<int>? progress = null, Action<int>? started = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        RequireCodeList();
        Command(CmdDownloadCodes);
        uint len = Exchange32(0);
        if (len < 5 || len > 0x80000)
            throw new SharkException($"The GameShark reported a code list of {len} bytes; that cannot be right. Connect again.");
        started?.Invoke((int)len);
        var data = _link.Receive((int)len, progress);
        uint sum = Exchange32(0);
        uint mine = Sum32(data);
        if (sum != mine)
            throw new SharkException($"Checksum error in the downloaded code list (cartridge {sum:X8}h, received {mine:X8}h). Check the cable and try again.");
        LastListExtent = CheatList.UsedLength(data);
        var list = CheatList.TrimAfterList(data, out int leftover);
        LastLeftoverBytes = leftover;
        return list;
    }

    /// <summary>
    /// From the last <see cref="DownloadCodes"/>: how far the list area was in use (the list plus any leftover
    /// bytes of an older list, without the erased flash). An upload pads up to here with FFh to clear them.
    /// </summary>
    public int LastListExtent { get; private set; }

    /// <summary>From the last <see cref="DownloadCodes"/>: bytes of an older, longer list behind the list's end byte.</summary>
    public int LastLeftoverBytes { get; private set; }

    /// <summary>
    /// 7Ch (main menu): sends a code list; the cartridge checks the sum, writes its flash and replies 1.
    /// </summary>
    /// <param name="burning">called when all data is sent and the cartridge writes the flash</param>
    /// <param name="clearTo">the cartridge writes only the bytes it gets, so the list is padded with FFh up to
    /// here to clear the end of an older, longer list (<see cref="LastListExtent"/>)</param>
    public void UploadCodes(byte[] list, IProgress<int>? progress = null, Action? burning = null, CancellationToken ct = default,
        int clearTo = 0)
    {
        if (list.Length > MaxCodeListSize)
            throw new SharkException($"The code list is {list.Length:N0} bytes; the GameShark holds at most {MaxCodeListSize:N0}.");
        int padded = Math.Min(Math.Max(list.Length, clearTo), MaxCodeListSize);
        if (padded > list.Length)
        {
            var buf = new byte[padded];
            list.CopyTo(buf, 0);
            buf.AsSpan(list.Length).Fill(0xFF);
            list = buf;
        }
        ct.ThrowIfCancellationRequested();
        RequireCodeList();
        Command(CmdUploadCodes);
        Exchange32((uint)list.Length);
        _link.Send(list, progress);
        Exchange32(Sum32(list));
        burning?.Invoke();
        int idle = _link.IdleTimeoutMs;
        _link.IdleTimeoutMs = 120_000;            // erasing and writing the flash takes a while
        try
        {
            // menu program 80093004h (Pro 3.2): 1 = the sum does not match, the flash is NOT written (the list
            // stays in RAM only, so a 7Dh read-back still matches); 2 = the flash is written. GSPro: 1 = "Failed
            // to update codes!", anything else = "Codes updated OK".
            var r = _link.ExchangeWait(0);
            if (r == 1)
                throw new SharkException("The GameShark received the codes with a checksum error and did not write them to its flash " +
                                         "(the old list is still there). Try again.");
        }
        finally
        {
            _link.IdleTimeoutMs = idle;
        }
    }

    /// <summary>The upgrade command 67h is in the menus of the Pro 3.0 - 3.2 releases (version 12Ch and up).</summary>
    public const int MinUpgradeVersion = 0x12C;

    /// <summary>The stages of <see cref="UpgradeRom"/>, for the status line.</summary>
    public enum UpgradeStage { WaitingForCartridge, Sending, Decrypting, Flashing }

    /// <summary>
    /// 67h (main menu, Pro 3.0 - 3.2): replaces the whole ROM, as GSPro's "Upgrade" (0x40933d). The cartridge
    /// decrypts the image, checks it, and writes both flash chips; then it restarts the console.
    /// <code>
    ///   sync, G/T, 67h; 55h until the cartridge answers 67h; G/T (no sync); length32 (MSB first); the image
    ///   (12-bit byte sum); sum low, sum high; keep-codes flag -> 1 = sum OK; 0 (decrypting) -> ?;
    ///   0 (flashing) -> 1 = upgraded, 0 = flash error
    /// </code>
    /// With <paramref name="keepCodes"/> the cartridge puts its current code list (1F01F000h, 5000h bytes) and
    /// settings (1F03FF00h) into the new image before writing. A failed write leaves no working menu, and so no
    /// 67h: then only Unirom or a programmer can bring the cartridge back.
    /// </summary>
    /// <param name="encrypted">the image as psxgs_p.enc (see <see cref="DatelRom"/>)</param>
    public void UpgradeRom(byte[] encrypted, bool keepCodes, IProgress<int>? progress = null, Action<UpgradeStage>? stage = null,
        CancellationToken ct = default)
    {
        if (encrypted.Length == 0 || encrypted.Length > DatelRom.MaxSize || encrypted.Length % 4 != 0)
            throw new SharkException("The ROM image has a size the cartridge cannot take.");
        if (Info is not { } info || info.Version < MinUpgradeVersion)
            throw new SharkException("Only the Pro 3.0, 3.1 and 3.2 releases can be upgraded over the cable (command 67h). " +
                                     "Connect in the cartridge's main menu first.");
        ct.ThrowIfCancellationRequested();
        Command(CmdUpgrade);
        stage?.Invoke(UpgradeStage.WaitingForCartridge);
        // the menu shows "Upgrade Request Detected" and answers 67h once its receiver runs
        long until = Environment.TickCount64 + 30_000;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int r = _link.TryExchange(0x55, LptUsbLink.StepTimeoutMs);
            if (r == 0x67) break;
            if (Environment.TickCount64 > until)
                throw new SharkException("The GameShark did not start its upgrade receiver (no 67h). Nothing was written.");
        }
        // G / T again, without the sync byte (GSPro 0x409432 calls only its G/T handshake here)
        bool inStep = false;
        for (int i = 0; i < 50 && !inStep; i++)
        {
            if (_link.TryExchange((byte)'G', LptUsbLink.StepTimeoutMs) != 'g') continue;
            inStep = _link.TryExchange((byte)'T', LptUsbLink.StepTimeoutMs) == 't';
        }
        if (!inStep) throw new SharkException("The GameShark's upgrade receiver did not answer the handshake. Nothing was written.");
        stage?.Invoke(UpgradeStage.Sending);
        int sum = 0;
        foreach (byte b in encrypted) sum = (sum + b) & 0xFFF;
        Exchange32((uint)encrypted.Length);
        _link.Send(encrypted, progress);       // not cancellable: the cartridge waits for every byte
        _link.Exchange([(byte)sum, (byte)(sum >> 8)]);
        int ok = _link.Exchange(keepCodes ? (byte)1 : (byte)0);
        Log?.Invoke($"67h: sum {sum:X3}h, flag -> {ok:X2}");
        if (ok != 1)
            throw new SharkException("The GameShark received the ROM image with a checksum error and did not write it " +
                                     "(the old ROM is still there). Try again.");
        int idle = _link.IdleTimeoutMs;
        _link.IdleTimeoutMs = 300_000;          // decrypting (security chip) and writing 512 KB take a while
        try
        {
            stage?.Invoke(UpgradeStage.Decrypting);
            int p = _link.ExchangeWait(0);
            Log?.Invoke($"67h: decrypted -> {p:X2}");
            stage?.Invoke(UpgradeStage.Flashing);
            int done = _link.ExchangeWait(0);
            Log?.Invoke($"67h: flashed -> {done:X2}");
            if (done != 1)
                throw new SharkException("The GameShark reports a flash error while writing the new ROM. The cartridge may no longer " +
                                         "start: if it does not, restore it with Unirom or a programmer.");
        }
        finally
        {
            _link.IdleTimeoutMs = idle;
        }
    }

    /// <summary>Refuses code list commands on a cartridge that does not have them (once 66h has been asked).</summary>
    private void RequireCodeList()
    {
        if (Info is { SupportsCodeList: false } info) throw new SharkException(info.CodeListRefusal);
    }

    /// <summary>
    /// 01h with several ranges in one command: the block list takes any number of (address, length) pairs,
    /// so the game is stopped once and there is one handshake, one sum and one resume for all of them
    /// (a handshake in a game waits for the cartridge's poll, which made one command per range very slow).
    /// Returns the data of each range, in order. <paramref name="progress"/> counts bytes over all ranges.
    /// </summary>
    public override byte[][] ReadMemory(IReadOnlyList<(uint Address, int Length)> ranges, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (ranges.Count == 0 || ranges.Any(r => r.Length <= 0)) throw new ArgumentOutOfRangeException(nameof(ranges));
        ct.ThrowIfCancellationRequested();
        var result = ranges.Select(r => new byte[r.Length]).ToArray();
        Command(CmdReadMem);
        byte sum = 0;
        int done = 0;
        for (int i = 0; i < ranges.Count && !ct.IsCancellationRequested; i++)
        {
            var (address, length) = ranges[i];
            for (int pos = 0; pos < length && !ct.IsCancellationRequested; pos += MemoryBlock)
            {
                int n = Math.Min(MemoryBlock, length - pos);
                ExchangeBlockHeader(address + (uint)pos, (uint)n);
                Log?.Invoke($"block {address + (uint)pos:X8} {n}: header sent");
                int before = done;
                var part = _link.Receive(n, progress is null ? null : new Progress<int>(k => progress.Report(before + k)));
                part.CopyTo(result[i], pos);
                foreach (var b in part) sum += b;
                done += n;
            }
        }
        Log?.Invoke("data received");
        ExchangeBlockHeader(0, 0);             // end of the block list
        var theirs = Byte(sum);
        Log?.Invoke($"sum {sum:X2} -> {theirs:X2}");
        Resume();                              // the transfer is complete: let the game continue
        if (theirs != sum)
            throw new SharkException($"Checksum error while reading memory (cartridge {theirs:X2}h, received {sum:X2}h).");
        ct.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Address and length of a 01h / 02h block, both MSB first, in one pipelined exchange.</summary>
    private void ExchangeBlockHeader(uint address, uint length) =>
        _link.Exchange([(byte)(address >> 24), (byte)(address >> 16), (byte)(address >> 8), (byte)address,
                        (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length]);

    /// <summary>02h (in a game): writes memory, checked with the cartridge's 8-bit sum.</summary>
    public override void WriteMemory(uint address, byte[] data, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (data.Length == 0) throw new ArgumentException("No data to write.", nameof(data));
        ct.ThrowIfCancellationRequested();
        Command(CmdWriteMem);
        byte sum = 0;
        for (int pos = 0; pos < data.Length && !ct.IsCancellationRequested; pos += MemoryBlock)
        {
            int n = Math.Min(MemoryBlock, data.Length - pos);
            Exchange32(address + (uint)pos);
            Exchange32((uint)n);
            int before = pos;
            _link.Send(data.AsSpan(pos, n), progress is null ? null : new Progress<int>(k => progress.Report(before + k)));
            for (int i = pos; i < pos + n; i++) sum += data[i];
        }
        Exchange32(0);
        Exchange32(0);
        var theirs = Byte(sum);
        Resume();                              // the transfer is complete: let the game continue
        if (theirs != sum)
            throw new SharkException($"Checksum error while writing memory (cartridge {theirs:X2}h, sent {sum:X2}h).");
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>64h: the game continues (after a memory read or write).</summary>
    private void Resume() => Command(CmdResume);

    public static uint Sum32(ReadOnlySpan<byte> data)
    {
        uint s = 0;
        foreach (var b in data) s += b;
        return s;
    }

    public override void Dispose() => _link.Dispose();
}
