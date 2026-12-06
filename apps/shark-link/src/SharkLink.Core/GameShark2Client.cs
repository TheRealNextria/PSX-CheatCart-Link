namespace SharkLink;

/// <summary>
/// GameShark 2.0 - 2.4 (and Datel Equalizer) over the Comms Link (8-bit, firmware command 'C', LPTUSB8).
/// "x -> y" = the PC sends x, the cartridge answers y; one exchange per byte, 32-bit values MSB first.
/// <code>
///   Main menu (menu program, polled in its main loop): 'i' on the lines; 'i' -> 'd', 'n' -> 'o', cmd -> 00
///     7: ping, 4 bytes -> 00 00 00 01        5 n: jump to menu item n        9: code list upload (not used)
///   In a game (cheat engine in the ROM, polled at every ReturnFromException): 'i' -> 'd', 'n' -> 'o', cmd -> 00;
///   the game stays stopped and every next command starts with the handshake again, until 13.
///     7: ping -> 00 00 00 02
///     1: read: 4 bytes -> 12 34 56 78, then blocks {addr32, len32, len bytes, 8-bit sum} until len 0, then 'O' 'K'
///     8: poke byte: addr32, byte          9: write: addr32, len32, 1 byte (ignored), len bytes
///     13: leave (the game continues)
///     14: set a saved register: n, value32 (n 28 = ra: where the handler returns to on 13)
///   Memory card screen ("PC in control", opened with main menu 5 then 1; ~5 s to load the cards):
///   'I' -> 'D', 'N' -> 'O', cmd -> AAh.  7: nothing (used as a ping)   5, 0 -> 55h: back to the main menu
///     6: 32-bit (slot &lt;&lt; 8 | sub) -> 61h
///       sub 1 directory: 32-bit 0, 32-bit count, per save {32-byte title, 32-bit size / 64}, 8-bit sum of the titles
///       sub 2 read save: 32-bit index -> 62h, title 32, file name 20, 0, title 32, 0, sum (name + 2nd title);
///             then per 128 bytes: 64 data, sum, 64 data, sum
///       sub 4 write save: 32-bit size / 64 -> 64h, title 32, file name 20, 1 byte, 33 bytes, 1 byte (the card
///             creates the file, deleting one with the same name first), then per 128 bytes: 64 data, 1, 64 data, 1.
///             No result: read the save back to check.
///       sub 3 (delete) shows its own dialog on the TV and is not used.
/// </code>
/// The code list is not reachable this way (see <see cref="GameShark2Session"/>: boot update link).
/// </summary>
public sealed class GameShark2Client : Cartridge
{
    private const byte CmdRead = 1, CmdPing = 7, CmdWrite = 9, CmdLeave = 13, CmdSetRegister = 14;
    private const byte MenuJump = 5, ScreenLeave = 5, ScreenCard = 6, ScreenNothing = 7;
    private const byte CardDirectory = 1, CardRead = 2, CardWrite = 4;

    /// <summary>Bytes per read block (the cart adds an 8-bit sum to each).</summary>
    public const int ReadBlock = 4096;

    /// <summary>Tries per block when its sum is wrong.</summary>
    private const int ReadTries = 3;

    private readonly LptUsbLink _link;

    private GameShark2Client(LptUsbLink link, bool equalizer)
    {
        _link = link;
        IsEqualizer = equalizer;
    }

    public override string PortName => _link.PortName;

    /// <summary>A Datel Equalizer (chosen by the user: the link looks the same). It has no boot update link,
    /// so its code list is only reachable from a game (<see cref="StartSession"/>).</summary>
    public bool IsEqualizer { get; }

    public override string Name => IsEqualizer ? "Equalizer" : "GameShark 2.x";

    /// <summary>"Equalizer" or "GameShark", for messages.</summary>
    private string Cart => IsEqualizer ? "Equalizer" : "GameShark";

    /// <summary>Optional step log.</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>Opens the adapter and finds the cartridge in its main menu or in a game.</summary>
    public static GameShark2Client Connect(string portName, CancellationToken ct = default, bool equalizer = false)
    {
        var link = LptUsbLink.Open(portName);
        var c = new GameShark2Client(link, equalizer);
        try
        {
            if (!link.HasCommsLink)
                throw new SharkException($"The adapter firmware '{link.Firmware}' has no Comms Link. The {c.Name} needs the " +
                                         "RP2350-Plus adapter (LPTUSB8 or later).");
            c.GetMode(ct);
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 'i' -> 'd', 'n' -> 'o'. The menu and the cheat engine poll the lines, so the first byte is offered
    /// until it is taken (up to <paramref name="waitMs"/>).
    /// </summary>
    private void Handshake(int waitMs, CancellationToken ct, bool screen = false)
    {
        byte hello = (byte)(screen ? 'I' : 'i'), answer = (byte)(screen ? 'D' : 'd');
        long until = Environment.TickCount64 + waitMs;
        int r;
        do
        {
            ct.ThrowIfCancellationRequested();
            r = _link.TryCommsExchange(hello, 200);
        } while (r != answer && Environment.TickCount64 < until);
        if (r != answer)
            throw new SharkException(r < 0
                ? $"No answer from the {Cart}. Is the PS1 on and showing the {Cart} main menu (or a game started from it), " +
                  "with the cartridge switch on?"
                : $"Unexpected answer {r:X2}h instead of '{(char)answer}' (is this a GameShark 2.x or an Equalizer?).");
        r = _link.CommsExchange([(byte)(screen ? 'N' : 'n')])[0];
        if (r != (screen ? 'O' : 'o')) throw new SharkException($"Unexpected answer {r:X2}h instead of '{(screen ? 'O' : 'o')}' in the handshake.");
    }

    private void Command(byte cmd, CancellationToken ct, int waitMs = 3000)
    {
        Handshake(waitMs, ct);
        _link.CommsExchange([cmd]);
    }

    private uint Exchange32(uint v = 0)
    {
        var r = _link.CommsExchange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        return (uint)(r[0] << 24 | r[1] << 16 | r[2] << 8 | r[3]);
    }

    /// <summary>In a game: let it continue (13).</summary>
    private void Leave(CancellationToken ct) => Command(CmdLeave, CancellationToken.None);

    /// <summary>Ping 7: the menu answers 1, the cheat engine in a game 2 (and the game continues).</summary>
    public override CartMode GetMode(CancellationToken ct = default)
    {
        if (_inCardScreen)
        {
            try
            {
                ScreenCommand(ScreenNothing, ct);
                return Mode = CartMode.Menu;
            }
            catch (SharkException)
            {
                ForgetCardScreen();          // the PS1 was reset, or the screen was left: ask the menu below
            }
        }
        Command(CmdPing, ct);
        uint r = Exchange32();
        Log?.Invoke($"ping -> {r:X8}");
        Mode = r switch
        {
            1 => CartMode.Menu,
            2 => CartMode.Game,
            _ => CartMode.Unknown,
        };
        if (Mode == CartMode.Game) Leave(ct);
        return Mode;
    }

    private void RequireGame()
    {
        if (Mode != CartMode.Game)
            throw new SharkException($"A game must be running: start one from the {Cart} menu, then try again.");
    }

    /// <summary>
    /// The address to send for a read. The Equalizer's cheat engine treats every address below 1F800000h as
    /// signed, so it sends KSEG0/KSEG1 addresses of the BIOS, scratchpad and I/O (BFC00000h, ...) to RAM at
    /// (address &amp; FFFFFFh) | 80000000h, which hangs the PS1. Their KUSEG mirror (1FC00000h, ...) is not remapped.
    /// RAM addresses are left as they are.
    /// </summary>
    private static uint ReadAddress(uint address) =>
        (address & 0x80000000) != 0 && (address & 0x1FFFFFFF) >= 0x1F800000 ? address & 0x1FFFFFFF : address;

    /// <summary>1 (in a game): reads memory. Any address can be read, the cartridge's ROM (1F000000h) too.</summary>
    public override byte[][] ReadMemory(IReadOnlyList<(uint Address, int Length)> ranges, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (ranges.Count == 0 || ranges.Any(r => r.Length <= 0)) throw new ArgumentOutOfRangeException(nameof(ranges));
        ct.ThrowIfCancellationRequested();
        RequireGame();
        var result = ranges.Select(r => new byte[r.Length]).ToArray();
        Command(CmdRead, ct);
        uint magic = Exchange32();
        if (magic != 0x12345678) throw new SharkException($"Unexpected answer {magic:X8}h to the memory read.");
        int done = 0;
        bool cancelled = false;
        for (int i = 0; i < ranges.Count && !cancelled; i++)
        {
            var (address, length) = ranges[i];
            for (int pos = 0; pos < length; pos += ReadBlock)
            {
                if (ct.IsCancellationRequested) { cancelled = true; break; }
                int n = Math.Min(ReadBlock, length - pos);
                int before = done;
                byte[]? good = null, last = null;
                var errors = new List<string>();
                // a block with a bad sum is asked for again (the cartridge just sends the next block asked for)
                for (int attempt = 0; attempt < ReadTries && good is null; attempt++)
                {
                    Exchange32(ReadAddress(address + (uint)pos));
                    Exchange32((uint)n);
                    var part = _link.CommsExchange(new byte[n + 1], progress is null ? null : new Progress<int>(k => progress.Report(before + Math.Min(k, n))));
                    byte sum = 0;
                    for (int k = 0; k < n; k++) sum += part[k];
                    if (part[n] == sum)
                    {
                        good = part;
                        break;
                    }
                    int differ = last is null ? -1 : Enumerable.Range(0, n).Count(k => part[k] != last[k]);
                    errors.Add($"sum {part[n]:X2}h/{sum:X2}h" + (differ >= 0 ? $", {differ} bytes differ from the try before" : ""));
                    Log?.Invoke($"read {address + (uint)pos:X8}h: bad sum ({errors[^1]})");
                    last = part;
                }
                if (good is null)
                    throw new SharkException($"Checksum error while reading memory at {address + (uint)pos:X8}h, {ReadTries} tries ({string.Join("; ", errors)}).");
                Array.Copy(good, 0, result[i], pos, n);
                done += n;
            }
        }
        Exchange32();                          // end of the block list: address, length 0
        Exchange32();
        var ok = _link.CommsExchange(new byte[2]);
        Leave(ct);
        if (ok[0] != 'O' || ok[1] != 'K') throw new SharkException($"Unexpected end of the memory read ({ok[0]:X2} {ok[1]:X2}).");
        ct.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>9 (in a game): writes memory (no checksum on this cartridge: read it back to check).</summary>
    public override void WriteMemory(uint address, byte[] data, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (data.Length == 0) throw new ArgumentException("No data to write.", nameof(data));
        ct.ThrowIfCancellationRequested();
        RequireGame();
        Command(CmdWrite, ct);
        Exchange32(address);
        Exchange32((uint)data.Length);
        _link.CommsExchange([0]);
        _link.CommsExchange(data, progress);
        Leave(ct);
    }

    // ---- memory cards (main menu, "PC in control" screen) ----

    /// <summary>How long the card screen needs to load the card directories after it opens (and after a write).</summary>
    public static int CardLoadMs { get; set; } = 5000;

    /// <summary>Wait after a write before the next card command (the screen reloads that card's directory).</summary>
    public static int CardSettleMs { get; set; } = 2500;

    /// <summary>How long a card command waits for the screen to take the handshake (it may still be loading).</summary>
    public static int CardBusyWaitMs { get; set; } = 30000;

    private bool _inCardScreen;
    private long _cardReadyAt;

    /// <summary>
    /// A save as the card screen lists it, with what was read of it. The screen tells only title and size;
    /// the file name comes with the save's data (sub 2), so every save is read once per screen session.
    /// </summary>
    private sealed class CardEntry(byte[] title, int size)
    {
        public readonly string Key = Convert.ToHexString(title) + "/" + size;
        public readonly int Size = size;
        public string? Name;
        public byte[]? Data;
    }

    private readonly List<CardEntry>?[] _cardCache = new List<CardEntry>?[2];

    public override bool HasCardFileCommands => true;
    public override bool CanDeleteCardFiles => false;
    public override bool CanFormatCards => false;
    public override bool CardListIsSlow => true;

    private void ForgetCardScreen()
    {
        _inCardScreen = false;
        _cardCache[0] = _cardCache[1] = null;
    }

    /// <summary>Main menu 5, 1: the memory card screen in "PC in control".</summary>
    private void EnterCardScreen(CancellationToken ct)
    {
        if (_inCardScreen) return;
        if (GetMode(ct) != CartMode.Menu)
            throw new SharkException($"The memory cards can only be used in the {Cart} main menu. Reset the PS1 to the {Cart} menu, then try again.");
        Handshake(3000, ct);
        var r = _link.CommsExchange([MenuJump, 1]);
        if (r[0] != 0 || r[1] != 0) throw new SharkException($"Unexpected answer {r[0]:X2} {r[1]:X2} when opening the memory card screen.");
        Log?.Invoke("card screen opened");
        ForgetCardScreen();
        _inCardScreen = true;
        _cardReadyAt = Environment.TickCount64 + CardLoadMs;
    }

    private void WaitCardsLoaded(CancellationToken ct)
    {
        long wait = _cardReadyAt - Environment.TickCount64;
        if (wait > 0 && ct.WaitHandle.WaitOne((int)wait)) ct.ThrowIfCancellationRequested();
    }

    private void ScreenCommand(byte cmd, CancellationToken ct, int waitMs = 3000)
    {
        Handshake(waitMs, ct, screen: true);
        int r = _link.CommsExchange([cmd])[0];
        if (r != 0xAA)
        {
            ForgetCardScreen();
            throw new SharkException($"The memory card screen gave {r:X2}h instead of AAh: it is no longer open.");
        }
    }

    /// <summary>Command 6 with a sub-command for a slot; the screen answers 61h.</summary>
    private void CardCommand(int slot, byte sub, CancellationToken ct)
    {
        if (slot is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(slot));
        // the screen does not look at the link while it loads the cards (longer on the Equalizer, with full cards)
        ScreenCommand(ScreenCard, ct, CardBusyWaitMs);
        uint a = Exchange32((uint)(slot << 8 | sub));
        if (a != 0x61) throw new SharkException($"Unexpected answer {a:X8}h to the memory card command.");
    }

    /// <summary>Back to the main menu (5, 0 -> 55h). Nothing happens when the screen is not open.</summary>
    public override void EndCardSession(CancellationToken ct = default) => LeaveCardScreen(3000, ct);

    private void LeaveCardScreen(int waitMs, CancellationToken ct)
    {
        if (!_inCardScreen) return;
        try
        {
            ScreenCommand(ScreenLeave, ct, waitMs);
            int r = _link.CommsExchange([0])[0];
            Log?.Invoke($"card screen left ({r:X2})");
        }
        finally
        {
            ForgetCardScreen();
        }
    }

    /// <summary>"Read Card": the card screen is opened again, so it loads the cards as they are now.</summary>
    public override void RefreshCards(CancellationToken ct = default) => LeaveCardScreen(3000, ct);

    /// <summary>Sub 1: title and size of every save (no file names).</summary>
    private List<CardEntry> ReadDirectory(int slot, CancellationToken ct)
    {
        CardCommand(slot, CardDirectory, ct);
        Exchange32();
        uint count = Exchange32();
        if (count > 15) throw new SharkException($"The card screen reports {count} saves in slot {slot + 1}: this cannot be right.");
        var raw = _link.CommsExchange(new byte[count * 36 + 1]);
        var list = new List<CardEntry>();
        byte sum = 0;
        for (int i = 0; i < count; i++)
        {
            var title = raw.AsSpan(i * 36, 32).ToArray();
            foreach (var b in title) sum += b;
            int units = raw[i * 36 + 32] << 24 | raw[i * 36 + 33] << 16 | raw[i * 36 + 34] << 8 | raw[i * 36 + 35];
            list.Add(new CardEntry(title, units * 64));
        }
        if (raw[^1] != sum) throw new SharkException($"Checksum error in the directory of slot {slot + 1}. Try again.");
        return list;
    }

    /// <summary>Sub 2: one save with its file name.</summary>
    private (string Name, byte[] Data) ReadEntry(int slot, int index, int size, IProgress<int>? progress, CancellationToken ct)
    {
        if (size <= 0 || size % 128 != 0) throw new SharkException($"Save {index + 1} in slot {slot + 1} has a size the card screen cannot send ({size}).");
        CardCommand(slot, CardRead, ct);
        uint a = Exchange32((uint)index);
        if (a != 0x62) throw new SharkException($"Unexpected answer {a:X8}h to the save read.");
        var head = _link.CommsExchange(new byte[32 + 20 + 1 + 32 + 1 + 1]);
        byte sum = 0;
        for (int k = 32; k < 52; k++) sum += head[k];
        for (int k = 53; k < 85; k++) sum += head[k];
        if (head[^1] != sum) throw new SharkException($"Checksum error in the header of save {index + 1} in slot {slot + 1}. Try again.");
        int end = Array.IndexOf(head, (byte)0, 32, 20);
        string name = System.Text.Encoding.ASCII.GetString(head, 32, (end < 0 ? 52 : end) - 32);
        // 65 exchanges per 64 bytes (data + 8-bit sum); the save is not cancelled half way (the screen would wait)
        int halves = size / 64;
        var raw = _link.CommsExchange(new byte[halves * 65], progress is null ? null : new Progress<int>(k => progress.Report(k / 65 * 64)));
        var data = new byte[size];
        for (int h = 0; h < halves; h++)
        {
            byte s = 0;
            for (int k = 0; k < 64; k++) s += data[h * 64 + k] = raw[h * 65 + k];
            if (raw[h * 65 + 64] != s)
                throw new SharkException($"Checksum error while reading {name} from slot {slot + 1} (offset {h * 64:X}h). Try again.");
        }
        Log?.Invoke($"slot {slot + 1} #{index}: {name}, {size} bytes");
        return (name, data);
    }

    /// <summary>
    /// The saves on a card (the screen opens first if needed). Saves not read yet in this screen session are
    /// read whole (about 3 s per block): the card screen sends a file name only with the save's data.
    /// Never null: the screen shows an empty card and no card the same way.
    /// </summary>
    public override List<CardSave>? ListCardFiles(int slot, CancellationToken ct = default) =>
        CardEntries(slot, ct).Select(e => new CardSave(e.Name!, e.Size)).ToList();

    private List<CardEntry> CardEntries(int slot, CancellationToken ct)
    {
        EnterCardScreen(ct);
        WaitCardsLoaded(ct);
        var now = ReadDirectory(slot, ct);
        // keep what was read: saves with the same title and size, in the same order, as long as their number did not change
        if (_cardCache[slot] is { } old)
        {
            foreach (var group in now.GroupBy(e => e.Key))
            {
                var before = old.Where(e => e.Key == group.Key).ToList();
                if (before.Count != group.Count()) continue;
                foreach (var (e, o) in group.Zip(before))
                {
                    e.Name = o.Name;
                    e.Data = o.Data;
                }
            }
        }
        _cardCache[slot] = now;
        for (int i = 0; i < now.Count; i++)
        {
            if (now[i].Data is not null) continue;
            ct.ThrowIfCancellationRequested();
            (now[i].Name, now[i].Data) = ReadEntry(slot, i, now[i].Size, null, ct);
        }
        return now;
    }

    public override bool CardFileExists(int slot, string name, CancellationToken ct = default) =>
        CardEntries(slot, ct).Any(e => e.Name == name);

    public override byte[] ReadCardFile(int slot, string name, int length, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var e = _cardCache[slot]?.FirstOrDefault(x => x.Name == name && x.Data is not null)
                ?? CardEntries(slot, ct).FirstOrDefault(x => x.Name == name)
                ?? throw new SharkException($"{name} is not on the card in slot {slot + 1}.");
        if (length > e.Data!.Length) throw new SharkException($"{name} has only {e.Data.Length} bytes.");
        progress?.Report(length);
        return e.Data[..length];
    }

    /// <summary>
    /// Sub 4: writes a save (one with the same name is deleted first). The card screen reports nothing back:
    /// returns 0, read the save back to check (it is read fresh from the card).
    /// </summary>
    public override int WriteCardFile(int slot, string name, byte[] data, IProgress<int>? progress = null, Action? writing = null,
        CancellationToken ct = default)
    {
        if (data.Length == 0 || data.Length % GameSharkClient.CardBlock != 0)
            throw new SharkException($"A save is a whole number of 8 KB blocks; {name} has {data.Length} bytes.");
        if (name.Length is 0 or > 20 || name.Any(ch => ch is < ' ' or > '~'))
            throw new SharkException($"\"{name}\" cannot be a memory card file name (1 to 20 ASCII characters).");
        EnterCardScreen(ct);
        WaitCardsLoaded(ct);
        CardCommand(slot, CardWrite, ct);
        uint a = Exchange32((uint)(data.Length / 64));
        if (a != 0x64) throw new SharkException($"Unexpected answer {a:X8}h to the save write.");
        // title (first 32 bytes of the save's title), file name, 1, 33 bytes (ignored), 1; the screen counts 64h, 65h, ...
        var head = new byte[32 + 20 + 1 + 33 + 1];
        data.AsSpan(4, 32).CopyTo(head);
        System.Text.Encoding.ASCII.GetBytes(name).CopyTo(head, 32);
        var r = _link.CommsExchange(head);
        for (int k = 0; k < 32; k++)
            if (r[k] != 100 + k) throw new SharkException($"Unexpected answer {r[k]:X2}h while sending the save's title.");
        writing?.Invoke();
        // the screen makes the file before the first data byte and writes 128 bytes before every next part
        _cardCache[slot]?.RemoveAll(e => e.Name == name);
        try
        {
            for (int pos = 0; pos < data.Length; pos += 128)
            {
                if (_link.CommsExchangeWait(data[pos], 10000) < 0)
                    throw new SharkException($"The {Cart} stopped answering while writing {name} to slot {slot + 1}.");
                var part = new byte[128 + 1];
                data.AsSpan(pos + 1, 63).CopyTo(part);
                data.AsSpan(pos + 64, 64).CopyTo(part.AsSpan(64));
                _link.CommsExchange(part);
                progress?.Report(pos + 128);
            }
        }
        finally
        {
            _cardReadyAt = Environment.TickCount64 + CardSettleMs;
        }
        Log?.Invoke($"slot {slot + 1}: wrote {name}, {data.Length} bytes");
        return 0;
    }

    // ---- the Shark Link program, started from a game ----

    private bool _handedOver;

    /// <summary>
    /// In a game: writes <see cref="GameShark2Boot.ServerProgram"/> into RAM (9), makes the cheat engine
    /// return into it (14, ra) and leaves (13). The game stops for good; the program reads the ROM and
    /// writes the flash like after the boot update link, and its 'Q' restarts the PS1. This client is done
    /// afterwards (the link belongs to the session; Dispose only lets go of it).
    /// </summary>
    public GameShark2Session StartSession(CancellationToken ct = default)
    {
        if (GetMode(ct) != CartMode.Game)
            throw new SharkException($"No game is running: start one from the {Cart} menu first.");
        var code = GameShark2Boot.ServerProgram(fromGame: true);
        Command(CmdWrite, ct);
        Exchange32(GameShark2Boot.LoadAddress);
        Exchange32((uint)code.Length);
        _link.CommsExchange([0]);
        _link.CommsExchange(code);
        Command(CmdSetRegister, ct);
        _link.CommsExchange([28]);
        Exchange32(GameShark2Boot.UncachedLoadAddress);
        Log?.Invoke($"program written ({code.Length} bytes), ra set, leaving");
        Command(CmdLeave, ct);
        _handedOver = true;
        _inCardScreen = false;
        return GameShark2Session.Attach(_link);
    }

    public override void Dispose()
    {
        if (_handedOver) return;
        try { LeaveCardScreen(1000, CancellationToken.None); }
        catch (Exception e) when (e is SharkException or IOException or InvalidOperationException or TimeoutException) { }
        _link.Dispose();
    }
}
