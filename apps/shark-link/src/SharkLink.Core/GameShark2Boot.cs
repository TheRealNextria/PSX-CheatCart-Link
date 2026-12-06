namespace SharkLink;

/// <summary>
/// The boot update link of GameShark 1.99 - 2.4 (not in 2.41 and later), over the Comms Link
/// (8-bit, firmware command 'C'). These carts have no code list transfer in their menu (its link only
/// knows memory card files); their boot code does this at power-on (or reset) when the cartridge switch
/// is on and the PC holds 'W' on the data lines:
/// <code>
///   cart 'R' until the PC sends 'W', cart 'W' until the PC sends 'B'
///   PC: command 'U' or 'X', address32 BE, length32 BE, data, sum16 BE (12-bit byte sum); the cart echoes each byte
///   cart: 'O' 'K' / 'B' 'C' (checksum) / 'B' 'F' (flash failed) / 'B' 'X' (unknown command)
///   'X': the data is stored at the address and called (jalr); when it returns, the console restarts.
///   'U': the data is stored at the address, both 128 KB flash chips (1F000000, 1F040000) are erased and
///        written from it. Not used: a failure would leave no boot code (and no link) on the cartridge.
/// </code>
/// The cartridge's byte port: wait for the PC's byte (1F020010 bit 0), read it at 1F060000, write the
/// reply to 1F060008. The same in 2.0 - 2.4.
/// </summary>
public static class GameShark2Boot
{
    public const int RomSize = 0x40000;          // two 128 KB chips
    public const uint LoadAddress = 0x80100000;  // above the boot code (80040000 - 80063000)
    public const uint BufferAddress = 0x80110000;
    public const uint UncachedLoadAddress = LoadAddress | 0x20000000;

    /// <summary>Optional trace output.</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>"Equalizer" when the ROM header says so (Datel's name for some 2.x releases), else "GameShark".</summary>
    public static string CartName(byte[] rom) =>
        System.Text.Encoding.ASCII.GetString(rom, 0, Math.Min(rom.Length, 0x100)).Contains("EQUALIZER") ? "Equalizer" : "GameShark";

    /// <summary>The flash address of a ROM image offset (chip 0 at 1F000000, chip 1 at 1F040000).</summary>
    public static uint FlashAddress(int romOffset) =>
        romOffset < 0x20000 ? 0x1F000000u + (uint)romOffset : 0x1F040000u + (uint)(romOffset - 0x20000);

    /// <summary>
    /// Waits for the console to be switched on or reset (the PC holds 'W'), then does the R/W/B handshake.
    /// </summary>
    public static void Connect(LptUsbLink link, int waitMs, IProgress<string>? status = null, CancellationToken ct = default)
    {
        status?.Report("Waiting for the PS1: switch it on (or press reset) now, with the cartridge switch on.");
        int r = link.CommsExchangeWait((byte)'W', waitMs, ct);
        if (r < 0)
        {
            ct.ThrowIfCancellationRequested();
            throw new SharkException("The GameShark did not start its update link. Was the PS1 switched on (or reset) " +
                                     "with the cartridge switch on? Only GameShark 2.0 - 2.4 have this link.");
        }
        // switching on can give a false ACK pulse (reply FFh); keep offering 'W' until the cart says 'R'
        var seen = new List<int> { r };
        long until = Environment.TickCount64 + 10_000;
        while (r != 'R' && Environment.TickCount64 < until)
        {
            r = link.CommsExchangeWait((byte)'W', 3000, ct);
            seen.Add(r);
        }
        Log?.Invoke("power-on replies: " + string.Join(" ", seen.Select(x => x < 0 ? "--" : x.ToString("X2"))));
        if (r != 'R')
            throw new SharkException($"No 'R' from the GameShark (replies {string.Join(" ", seen.Take(12).Select(x => x < 0 ? "--" : x.ToString("X2")))}): " +
                                     "no 2.x update link, or the cartridge switch is off?");
        // the cart sends 'R' until it sees 'W' (done), then 'W' until it sees 'B'
        r = link.CommsExchange([(byte)'B'])[0];
        if (r != 'W') throw new SharkException($"Unexpected answer {r:X2}h instead of 'W' in the handshake.");
    }

    /// <summary>Sends a 'U' or 'X' command with its data, checking every echo.</summary>
    public static void SendCommand(LptUsbLink link, char command, uint address, byte[] data, IProgress<int>? progress = null)
    {
        int sum = 0;
        foreach (byte x in data) sum = (sum + x) & 0xFFF;
        var msg = new byte[1 + 8 + data.Length + 2];
        msg[0] = (byte)command;
        WriteBe(msg.AsSpan(1), address);
        WriteBe(msg.AsSpan(5), (uint)data.Length);
        data.CopyTo(msg, 9);
        msg[^2] = (byte)(sum >> 8);
        msg[^1] = (byte)sum;
        CheckEcho(msg, link.CommsExchange(msg, progress));
    }

    /// <summary>Reads the cartridge's answer to a command: "OK", "BC", "BF" or "BX".</summary>
    public static string ReadResult(LptUsbLink link, int waitMs, CancellationToken ct = default)
    {
        int a = link.CommsExchangeWait(0, waitMs, ct);
        if (a < 0) throw new SharkException("The GameShark did not answer the command.");
        var b = link.CommsExchange([0])[0];
        return $"{(char)a}{(char)b}";
    }

    internal static void CheckEcho(byte[] sent, byte[] echo)
    {
        for (int i = 0; i < sent.Length; i++)
            if (echo[i] != sent[i])
                throw new SharkException($"The GameShark echoed {echo[i]:X2}h instead of {sent[i]:X2}h at byte {i}.");
    }

    internal static void WriteBe(Span<byte> d, uint v)
    {
        d[0] = (byte)(v >> 24); d[1] = (byte)(v >> 16); d[2] = (byte)(v >> 8); d[3] = (byte)v;
    }

    /// <summary>
    /// The program Shark Link loads with 'X'. It stays on the console (black screen) and serves the PC
    /// until 'Q'. Every byte is one exchange; bytes the PC sends are echoed.
    /// <code>
    ///   'P'                      -> 'p'
    ///   'R' addr32 len32         -> len bytes from addr (ROM or RAM)
    ///   'F' dst32 len32 chip32 data(len)
    ///       writes the flash at dst (whole 128-byte pages) from data, only pages that differ: AT29C010A
    ///       style page write (AAh/55h/A0h at chip+5555h/2AAAh, 128 bytes, the chip erases the page itself;
    ///       wait for bit 6 to start and stop toggling), check, up to 3 tries a page
    ///                          -> 'D', pages written16, pages failed16 (low byte first)
    ///   'Q'                      returns to the boot code: the console restarts into the GameShark menu
    /// </code>
    /// <paramref name="fromGame"/>: started from the in-game link instead (<see cref="GameShark2Client.StartSession"/>):
    /// interrupts off first, and 'Q' restarts the console (BFC00000h).
    /// </summary>
    public static byte[] ServerProgram(bool fromGame = false)
    {
        const int v0 = 2, v1 = 3, a0 = 4, a1 = 5, a2 = 6, t0 = 8, t1 = 9, t2 = 10, t3 = 11, t4 = 12, t7 = 15,
                  s0 = 16, s1 = 17, s2 = 18, s3 = 19, s5 = 21, s6 = 22, s7 = 23, t8 = 24, t9 = 25, ra = 31;
        // from a game it runs uncached (A0100000h): the instruction cache may still hold the game's code there
        var m = new Mips(fromGame ? UncachedLoadAddress : LoadAddress);
        if (fromGame)
        {
            const int at = 1;
            m.Mfc0(t0, 12); m.Nop();                        // status register: interrupts off (IEc = 0)
            m.Addiu(at, 0, -2); m.And(t0, t0, at); m.Mtc0(t0, 12); m.Nop();
            m.Lui(ra, 0xBFC0);                              // 'Q' -> the BIOS reset
        }
        m.Lui(t3, 0x1F06); m.Lui(t4, 0x1F02);
        m.Addu(s7, ra, 0);
        m.Label("loop");
        m.Jal("recv"); m.Nop();
        m.Addu(s6, v0, 0);
        m.Addiu(v1, 0, 'P'); m.Beq(s6, v1, "ping"); m.Nop();
        m.Addiu(v1, 0, 'R'); m.Beq(s6, v1, "read"); m.Nop();
        m.Addiu(v1, 0, 'F'); m.Beq(s6, v1, "flash"); m.Nop();
        m.Addiu(v1, 0, 'Q'); m.Beq(s6, v1, "quit"); m.Nop();
        m.Beq(0, 0, "loop"); m.Nop();

        m.Label("ping");
        m.Addiu(a0, 0, 'p'); m.Jal("send"); m.Nop();
        m.Beq(0, 0, "loop"); m.Nop();

        m.Label("read");
        m.Jal("recv32"); m.Nop(); m.Addu(t1, v0, 0);
        m.Jal("recv32"); m.Nop(); m.Addu(t2, t1, v0);
        m.Label("rd");
        m.Beq(t1, t2, "loop"); m.Nop();
        m.Lbu(a0, 0, t1); m.Jal("send"); m.Nop();
        m.Addiu(t1, t1, 1);
        m.Beq(0, 0, "rd"); m.Nop();

        m.Label("flash");
        m.Jal("recv32"); m.Nop(); m.Addu(t1, v0, 0);        // destination
        m.Jal("recv32"); m.Nop(); m.Addu(s5, v0, 0);        // length
        m.Jal("recv32"); m.Nop(); m.Addu(t8, v0, 0);        // chip base
        m.Addu(t2, t1, s5);
        m.Li(t0, BufferAddress);
        m.Addu(s3, 0, 0);
        m.Label("fr");                                      // the new bytes into the buffer
        m.Beq(s3, s5, "frdone"); m.Nop();
        m.Jal("recv"); m.Nop();
        m.Addu(v1, t0, s3); m.Sb(v0, 0, v1);
        m.Addiu(s3, s3, 1);
        m.Beq(0, 0, "fr"); m.Nop();
        m.Label("frdone");
        m.Addu(s0, 0, 0); m.Addu(s1, 0, 0);
        m.Label("page");
        m.Beq(t1, t2, "report"); m.Nop();
        m.Addu(a1, 0, 0);                                   // compare the page
        m.Label("cmp");
        m.Addu(v0, t0, a1); m.Lbu(v0, 0, v0); m.Addu(v1, t1, a1); m.Lbu(v1, 0, v1); m.Nop();
        m.Bne(v0, v1, "write"); m.Nop();
        m.Addiu(a1, a1, 1); m.Slti(v0, a1, 128); m.Bne(v0, 0, "cmp"); m.Nop();
        m.Beq(0, 0, "next"); m.Nop();
        m.Label("write");
        m.Addiu(s2, 0, 3);
        m.Label("wr");
        m.Addiu(v0, 0, 0xAA); m.Sb(v0, 0x5555, t8);         // page write command
        m.Addiu(v0, 0, 0x55); m.Sb(v0, 0x2AAA, t8);
        m.Addiu(v0, 0, 0xA0); m.Sb(v0, 0x5555, t8);
        m.Addu(a1, 0, 0);
        m.Label("copy");
        m.Addu(v0, t0, a1); m.Lbu(v0, 0, v0); m.Addu(v1, t1, a1); m.Sb(v0, 0, v1);
        m.Addiu(a1, a1, 1); m.Slti(v0, a1, 128); m.Bne(v0, 0, "copy"); m.Nop();
        m.Lui(a2, 0x0010);                                  // wait until bit 6 toggles (write started)
        m.Label("wstart");
        m.Lbu(v0, 0, t1); m.Lbu(v1, 0, t1); m.Nop(); m.Xor(v0, v0, v1); m.Andi(v0, v0, 0x40);
        m.Bne(v0, 0, "started"); m.Nop();
        m.Addiu(a2, a2, -1); m.Bne(a2, 0, "wstart"); m.Nop();
        m.Label("started");
        m.Lui(a2, 0x0040);                                  // wait until it stops (write done)
        m.Label("wend");
        m.Lbu(v0, 0, t1); m.Lbu(v1, 0, t1); m.Nop(); m.Xor(v0, v0, v1); m.Andi(v0, v0, 0x40);
        m.Beq(v0, 0, "written"); m.Nop();
        m.Addiu(a2, a2, -1); m.Bne(a2, 0, "wend"); m.Nop();
        m.Label("written");
        m.Addu(a1, 0, 0);                                   // check the page
        m.Label("verify");
        m.Addu(v0, t0, a1); m.Lbu(v0, 0, v0); m.Addu(v1, t1, a1); m.Lbu(v1, 0, v1); m.Nop();
        m.Bne(v0, v1, "bad"); m.Nop();
        m.Addiu(a1, a1, 1); m.Slti(v0, a1, 128); m.Bne(v0, 0, "verify"); m.Nop();
        m.Addiu(s0, s0, 1);
        m.Beq(0, 0, "next"); m.Nop();
        m.Label("bad");
        m.Addiu(s2, s2, -1); m.Bne(s2, 0, "wr"); m.Nop();
        m.Addiu(s1, s1, 1);
        m.Label("next");
        m.Addiu(t0, t0, 128); m.Addiu(t1, t1, 128);
        m.Beq(0, 0, "page"); m.Nop();
        m.Label("report");
        m.Addiu(a0, 0, 'D'); m.Jal("send"); m.Nop();
        m.Andi(a0, s0, 0xFF); m.Jal("send"); m.Nop();
        m.Srl(a0, s0, 8); m.Jal("send"); m.Nop();
        m.Andi(a0, s1, 0xFF); m.Jal("send"); m.Nop();
        m.Srl(a0, s1, 8); m.Jal("send"); m.Nop();
        m.Beq(0, 0, "loop"); m.Nop();

        m.Label("quit");
        m.Addu(ra, s7, 0); m.Jr(ra); m.Addu(v0, 0, 0);

        m.Label("recv");                                    // v0 <- the PC's byte (echoed)
        m.Lbu(v0, 0x10, t4); m.Nop(); m.Andi(v0, v0, 1); m.Beq(v0, 0, "recv"); m.Nop();
        m.Lbu(v0, 0, t3); m.Nop(); m.Sb(v0, 8, t3);
        m.Jr(ra); m.Nop();

        m.Label("send");                                    // a0 -> the PC
        m.Lbu(v0, 0x10, t4); m.Nop(); m.Andi(v0, v0, 1); m.Beq(v0, 0, "send"); m.Nop();
        m.Lbu(v0, 0, t3); m.Nop(); m.Sb(a0, 8, t3);
        m.Jr(ra); m.Nop();

        m.Label("recv32");                                  // v0 <- 4 bytes, big endian
        m.Addu(t9, ra, 0); m.Addu(t7, 0, 0);
        for (int i = 0; i < 4; i++)
        {
            m.Jal("recv"); m.Nop();
            m.Sll(t7, t7, 8); m.Or(t7, t7, v0);
        }
        m.Addu(v0, t7, 0); m.Jr(t9); m.Nop();
        var code = m.Build();
        if (code.Length > BufferAddress - LoadAddress) throw new InvalidOperationException("The server program is too long.");
        return code;
    }
}

/// <summary>
/// A connection to a GameShark 2.0 - 2.4 through its boot update link: after the power-on (or reset)
/// handshake the PC loads <see cref="GameShark2Boot.ServerProgram"/>, which keeps the console waiting
/// (black screen) and serves reads and flash writes until <see cref="Quit"/>. The same program can also
/// be started from a running game (<see cref="GameShark2Client.StartSession"/>), which is the only way on
/// a Datel Equalizer: its boot code has no update link.
/// </summary>
public sealed class GameShark2Session : IDisposable
{
    private readonly LptUsbLink _link;
    private bool _quit;

    private GameShark2Session(LptUsbLink link) => _link = link;

    /// <summary>
    /// Takes over a link on which the server program was just started from a game
    /// (<see cref="GameShark2Client.StartSession"/>).
    /// </summary>
    internal static GameShark2Session Attach(LptUsbLink link)
    {
        var s = new GameShark2Session(link);
        try
        {
            s.Ping();
        }
        catch (SharkException e)
        {
            s._quit = true;                         // nothing to quit: the program did not start
            link.Dispose();
            throw new SharkException("The Shark Link program did not start from the game (" + e.Message + "). " +
                                     "Reset the PS1 to its menu and try again.");
        }
        return s;
    }

    public string PortName => _link.PortName;

    /// <summary>
    /// Opens the adapter, waits up to <paramref name="waitMs"/> for the PS1 to be switched on or reset,
    /// and loads the server program.
    /// </summary>
    public static GameShark2Session Start(string port, int waitMs, IProgress<string>? status = null, CancellationToken ct = default)
    {
        var link = LptUsbLink.Open(port);
        try
        {
            if (!link.HasCommsLink)
                throw new SharkException($"The adapter firmware '{link.Firmware}' has no Comms Link. GameShark 2.x needs the " +
                                         "RP2350-Plus adapter (LPTUSB8 or later).");
            GameShark2Boot.Connect(link, waitMs, status, ct);
            status?.Report("Loading the Shark Link program into the PS1...");
            GameShark2Boot.SendCommand(link, 'X', GameShark2Boot.LoadAddress, GameShark2Boot.ServerProgram());
            var res = GameShark2Boot.ReadResult(link, 5000, ct);
            if (res != "OK") throw new SharkException($"The GameShark refused the program ('{res}').");
            var s = new GameShark2Session(link);
            s.Ping();
            return s;
        }
        catch
        {
            link.Dispose();
            throw;
        }
    }

    public void Ping()
    {
        GameShark2Boot.CheckEcho([(byte)'P'], _link.CommsExchange([(byte)'P']));
        int r = _link.CommsExchange([0])[0];
        if (r != 'p') throw new SharkException($"The Shark Link program does not answer (got {r:X2}h).");
    }

    /// <summary>Reads memory or ROM (addresses as the console sees them).</summary>
    public byte[] Read(uint address, int length, IProgress<int>? progress = null)
    {
        var cmd = new byte[9];
        cmd[0] = (byte)'R';
        GameShark2Boot.WriteBe(cmd.AsSpan(1), address);
        GameShark2Boot.WriteBe(cmd.AsSpan(5), (uint)length);
        GameShark2Boot.CheckEcho(cmd, _link.CommsExchange(cmd));
        return _link.CommsExchange(new byte[length], progress);
    }

    /// <summary>Reads part of the ROM image (offsets as in a 256 KB dump file).</summary>
    public byte[] ReadRom(int romOffset, int length, IProgress<int>? progress = null)
    {
        if (romOffset < 0x20000 && romOffset + length > 0x20000)
        {
            int first = 0x20000 - romOffset;
            var a = Read(GameShark2Boot.FlashAddress(romOffset), first, progress);
            var b = Read(GameShark2Boot.FlashAddress(0x20000), length - first,
                progress is null ? null : new Progress<int>(n => progress.Report(first + n)));
            return [.. a, .. b];
        }
        return Read(GameShark2Boot.FlashAddress(romOffset), length, progress);
    }

    /// <summary>The whole ROM (256 KB, 19 s).</summary>
    public byte[] ReadRom(IProgress<int>? progress = null) => ReadRom(0, GameShark2Boot.RomSize, progress);

    /// <summary>
    /// Writes [romOffset, romOffset + data.Length) of the flash (whole 128-byte pages in one chip; only
    /// pages that differ are written). Returns the pages written and the pages that failed.
    /// </summary>
    public (int Written, int Failed) Flash(int romOffset, byte[] data, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (romOffset % 128 != 0 || data.Length % 128 != 0 || data.Length == 0)
            throw new ArgumentException("The area must be whole 128-byte pages.");
        if (romOffset < 0x20000 && romOffset + data.Length > 0x20000)
            throw new ArgumentException("The area must lie in one chip.");
        if (data.Length > 0x10000) throw new ArgumentException("At most 64 KB at a time.");
        uint dst = GameShark2Boot.FlashAddress(romOffset);
        var cmd = new byte[13 + data.Length];
        cmd[0] = (byte)'F';
        GameShark2Boot.WriteBe(cmd.AsSpan(1), dst);
        GameShark2Boot.WriteBe(cmd.AsSpan(5), (uint)data.Length);
        GameShark2Boot.WriteBe(cmd.AsSpan(9), dst & 0xFFFC0000u);
        data.CopyTo(cmd, 13);
        GameShark2Boot.CheckEcho(cmd, _link.CommsExchange(cmd, progress is null ? null : new Progress<int>(n => progress.Report(Math.Max(0, n - 13)))));
        int d = _link.CommsExchangeWait(0, 120_000, ct);
        if (d != 'D') throw new SharkException(d < 0 ? "The GameShark did not finish writing (no answer)." : $"Unexpected answer {d:X2}h after writing.");
        var c = _link.CommsExchange(new byte[4]);
        return (c[0] | c[1] << 8, c[2] | c[3] << 8);
    }

    /// <summary>Ends the session: the program returns and the console restarts into the GameShark menu.</summary>
    public void Quit()
    {
        if (_quit) return;
        _quit = true;
        _link.CommsExchange([(byte)'Q']);
    }

    public void Dispose()
    {
        try { Quit(); }
        catch { /* the console may be off */ }
        _link.Dispose();
    }
}

/// <summary>A very small MIPS R3000 assembler with labels, for the programs Shark Link runs on the console.</summary>
internal sealed class Mips(uint origin)
{
    private readonly List<uint> _code = [];
    private readonly Dictionary<string, int> _labels = [];
    private readonly List<(int At, string Label, bool Jump)> _fixups = [];

    public void Label(string name) => _labels.Add(name, _code.Count);
    private void I(uint op, int rs, int rt, int imm) => _code.Add(op << 26 | (uint)rs << 21 | (uint)rt << 16 | (uint)(imm & 0xFFFF));
    private void R(int rs, int rt, int rd, int sa, uint fn) => _code.Add((uint)rs << 21 | (uint)rt << 16 | (uint)rd << 11 | (uint)sa << 6 | fn);

    public void Nop() => _code.Add(0);
    public void Lui(int rt, int imm) => I(0x0F, 0, rt, imm);
    public void Ori(int rt, int rs, int imm) => I(0x0D, rs, rt, imm);
    public void Andi(int rt, int rs, int imm) => I(0x0C, rs, rt, imm);
    public void Addiu(int rt, int rs, int imm) => I(0x09, rs, rt, imm);
    public void Slti(int rt, int rs, int imm) => I(0x0A, rs, rt, imm);
    public void Lbu(int rt, int off, int rs) => I(0x24, rs, rt, off);
    public void Sb(int rt, int off, int rs) => I(0x28, rs, rt, off);
    public void Addu(int rd, int rs, int rt) => R(rs, rt, rd, 0, 0x21);
    public void Or(int rd, int rs, int rt) => R(rs, rt, rd, 0, 0x25);
    public void And(int rd, int rs, int rt) => R(rs, rt, rd, 0, 0x24);
    public void Mfc0(int rt, int rd) => _code.Add(0x40000000u | (uint)rt << 16 | (uint)rd << 11);
    public void Mtc0(int rt, int rd) => _code.Add(0x40800000u | (uint)rt << 16 | (uint)rd << 11);
    public void Xor(int rd, int rs, int rt) => R(rs, rt, rd, 0, 0x26);
    public void Sll(int rd, int rt, int sa) => R(0, rt, rd, sa, 0x00);
    public void Srl(int rd, int rt, int sa) => R(0, rt, rd, sa, 0x02);
    public void Jr(int rs) => R(rs, 0, 0, 0, 0x08);
    public void Li(int rt, uint value) { Lui(rt, (int)(value >> 16)); Ori(rt, rt, (int)(value & 0xFFFF)); }
    public void Beq(int rs, int rt, string label) { _fixups.Add((_code.Count, label, false)); I(0x04, rs, rt, 0); }
    public void Bne(int rs, int rt, string label) { _fixups.Add((_code.Count, label, false)); I(0x05, rs, rt, 0); }
    public void Jal(string label) { _fixups.Add((_code.Count, label, true)); _code.Add(0x03u << 26); }

    public byte[] Build()
    {
        foreach (var (at, label, jump) in _fixups)
        {
            int target = _labels[label];
            if (jump) _code[at] |= ((origin + (uint)target * 4) >> 2) & 0x03FFFFFF;
            else _code[at] |= (uint)((target - at - 1) & 0xFFFF);
        }
        var b = new byte[_code.Count * 4];
        for (int i = 0; i < _code.Count; i++) BitConverter.TryWriteBytes(b.AsSpan(i * 4), _code[i]);
        return b;
    }
}
