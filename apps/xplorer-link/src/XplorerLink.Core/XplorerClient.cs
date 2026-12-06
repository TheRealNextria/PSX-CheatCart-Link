using System.Text;

namespace XplorerLink;

/// <summary>Cartridge information block (80h bytes), at 1F023000h on 2.00x; see <see cref="XplorerRom"/>.</summary>
public sealed record CartInfo(string Release, string Date, byte Type, byte Version, byte[] Raw)
{
    /// <summary>Where the block was found on the cartridge (it moved between releases).</summary>
    public uint Address { get; init; } = XplorerClient.InfoAddress;

    /// <summary>Version &gt; 2 needs the extra wait after each received byte.</summary>
    public bool Newer => Version > 2;

    public static CartInfo Parse(byte[] raw)
    {
        static string Str(byte[] b, int start, int max)
        {
            int end = start;
            while (end < start + max && end < b.Length && b[end] != 0) end++;
            return Encoding.ASCII.GetString(b, start, end - start).Trim();
        }

        var release = Str(raw, 0x00, 0x20).Replace('\t', ' ');
        int r = release.IndexOf("rel", StringComparison.Ordinal);
        if (r > 0) release = release[r..];                  // "release 2.19 PRO" without "(C) 1997-9 FCD" 
        var date = Str(raw, 0x20, 0x10);
        return new CartInfo(release, date, raw[0x38], raw[0x39], raw);
    }
}

public enum CartState
{
    Unknown,
    Menu,
    Game,
}

/// <summary>
/// Xplorer / Xploder (FCD) commands, as X-Link 95 uses them.
/// Commands are 16-bit IDs 57xxh followed by 32-bit arguments, all MSB first.
/// See PROTOCOL.md ("Xplorer protocol") and psx-spx "Cheat Devices".
/// </summary>
public sealed class XplorerClient : IDisposable
{
    public const uint InfoAddress = 0x1F023000;
    public const int InfoLength = 0x80;
    public const uint RomAddress = 0x1F000000;
    public const int RomLength = 0x80000;          // 512 KB, what X-Link's cheat download reads

    /// <summary>
    /// Longer reads are split into commands of this size. A cancel only takes effect between two
    /// commands: a cartridge stopped in the middle of a transfer keeps waiting for the PC (the game
    /// stays frozen and it does not answer a new connect until the console is reset).
    /// </summary>
    public const int ReadChunk = 16 * 1024;

    private const ushort CmdGetByte = 0x5702;
    private const ushort CmdGetMem = 0x5747;
    private const ushort CmdFreeze = 0x574C;
    private const ushort CmdUnfreeze = 0x5752;
    private const ushort CmdTurboGetMem = 0x5754;
    private const ushort CmdGetState = 0x5757;
    private const ushort CmdBurn = 0x5755;
    private const ushort CmdSetMem = 0x5753;
    private const ushort CmdGetVram = 0x5713;
    private const ushort CmdVideoWord = 0x5714;
    private const ushort CmdGrabPcx = 0x5750;
    private const ushort CmdCardInit = 0x5707;
    private const ushort CmdCardPresent = 0x570B;
    private const ushort CmdCardReadSector = 0x570D;
    private const ushort CmdCardWriteSector = 0x570E;

    /// <summary>PS1 video memory: 1024 x 512 pixels of 16 bit.</summary>
    public const int VramWidth = 1024, VramHeight = 512;
    private const int VramTile = 32;                 // 5713h returns 32 x 32 pixels (800h bytes)

    /// <summary>RAM buffer X-Link 95 uses for 5755h with a 512 KB image (from X-Link's upload log).</summary>
    public const uint BurnBuffer = 0x80080000;

    /// <summary>
    /// The DOS X-Link 1.09 burns 256 KB from 80040000h (code at 24CC0h in XLink.exe). A 256 KB chip
    /// (1.x / 2.00x) burned with 512 KB answers "FF": the cartridge also checks the upper half, where
    /// no flash is, and shows a purple screen; with 256 KB it answers "OF" and shows a green screen.
    /// </summary>
    public const uint SmallBurnBuffer = 0x80040000;
    public const int SmallChip = 0x40000;

    /// <summary>
    /// The visible part of an FX cartridge's AT29C040A (512 KB chip): 384 KB, burned from <see cref="BurnBuffer"/>.
    /// The top 128 KB is not visible to the PS1 but holds "VMSF" + 4 zero bytes at 7FFF8h, which the 4.50 PRO
    /// needs (without it the list loads slowly and the menu shows "0% used"). A 512 KB burn overwrites it;
    /// a 384 KB burn leaves it alone (as Unirom does).
    /// </summary>
    public const int FxChip = 0x60000;

    private readonly LptUsbLink _link;
    private bool _newer;

    public CartInfo? Info { get; private set; }
    public string PortName => _link.PortName;

    private XplorerClient(LptUsbLink link) => _link = link;

    /// <summary>Opens the adapter and reads the cartridge information.</summary>
    public static XplorerClient Connect(string portName, CancellationToken ct = default)
    {
        var link = LptUsbLink.Open(portName);
        var client = new XplorerClient(link);
        try
        {
            client.Initialize(ct);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private void Initialize(CancellationToken ct)
    {
        // rest state as X-Link sets it: data 00h, SELECT IN low (control 08h)
        _link.WriteRegister(0, 0x00);
        _link.WriteRegister(2, 0x08);

        // X-Link reads 1F00007Fh..1F00007Ch first; keeps the handshake in step
        for (uint a = 0x1F00007F; a >= 0x1F00007C; a--)
            GetByte(a, ct);

        // version unknown yet: read the info block without the extra wait.
        // Its address depends on the release: try each until one holds the block.
        _newer = false;
        foreach (var a in XplorerRom.InfoAddresses)
        {
            var raw = GetMem(a, InfoLength, null, ct);
            if (!XplorerRom.IsInfoBlock(raw)) continue;
            Info = CartInfo.Parse(raw) with { Address = a };
            break;
        }
        if (Info is null)
            throw new XplorerException("The cartridge answers, but no Xplorer information block was found (unknown firmware).");
        _newer = Info.Newer;
    }

    private void Command(ushort id)
    {
        _link.Send((byte)(id >> 8));
        _link.Send((byte)id);
    }

    private byte ReceiveByte(CancellationToken ct) => _link.Receive(1, _newer, ct)[0];

    /// <summary>5702h: one byte from a 32-bit address.</summary>
    public byte GetByte(uint address, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();       // only before the command, never halfway
        Command(CmdGetByte);
        _link.Send32(address);
        return ReceiveByte(CancellationToken.None);
    }

    /// <summary>5757h: is the console in the Xplorer menu or in a game?</summary>
    public CartState GetState(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Command(CmdGetState);
        return ReceiveByte(CancellationToken.None) switch
        {
            0x58 => CartState.Menu,   // 'X'
            0x47 => CartState.Game,   // 'G'
            _ => CartState.Unknown,
        };
    }

    /// <summary>574Ch: stop the game (the handler stays active for more commands).</summary>
    public void Freeze()
    {
        Command(CmdFreeze);
        _link.Flush();
    }

    /// <summary>5752h: let the game continue.</summary>
    public void Unfreeze()
    {
        Command(CmdUnfreeze);
        _link.Flush();
    }

    /// <summary>5747h GetMem: normal read with checksum check.</summary>
    public byte[] GetMem(uint address, int length, IProgress<int>? progress = null, CancellationToken ct = default) =>
        ReadChunked(address, length, turbo: false, progress, ct);

    /// <summary>5754h TurboGetMem: the trainer's fast read (mainly in game).</summary>
    public byte[] TurboGetMem(uint address, int length, IProgress<int>? progress = null, CancellationToken ct = default) =>
        ReadChunked(address, length, turbo: true, progress, ct);

    /// <summary>Reads in commands of <see cref="ReadChunk"/> bytes; cancel is checked between them.</summary>
    private byte[] ReadChunked(uint address, int length, bool turbo, IProgress<int>? progress, CancellationToken ct)
    {
        if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));
        var data = new byte[length];
        for (int pos = 0; pos < length;)
        {
            ct.ThrowIfCancellationRequested();
            int n = Math.Min(ReadChunk, length - pos);
            int before = pos;
            var part = ReadOne(address + (uint)pos, n, turbo,
                progress is null ? null : k => progress.Report(before + k));
            part.CopyTo(data, pos);
            pos += n;
        }
        return data;
    }

    // One complete read command. Deliberately not cancellable: it always runs to the checksum
    // exchange so the cartridge ends its transfer (a dead cartridge still ends in the idle timeout).
    private byte[] ReadOne(uint address, int length, bool turbo, Action<int>? progress)
    {
        Command(turbo ? CmdTurboGetMem : CmdGetMem);
        _link.Send32(address);
        _link.Send32((uint)length);

        var data = new byte[length];
        for (int pos = 0; pos < length;)
        {
            int n = Math.Min(LptUsbLink.MaxBlock, length - pos);
            var block = turbo ? _link.TurboReceive(n, start: pos == 0) : _link.Receive(n, _newer);
            block.CopyTo(data, pos);
            pos += n;
            progress?.Invoke(pos);
        }
        ExchangeChecksum(Sum16(data), turbo);
        return data;
    }

    // Tx(sum MSB) Rx, Tx(sum LSB) Rx, then 2 reply bytes: "OK", or "BG" (bad checksum).
    // Turbo: data lines 01h during the exchange and 00h before the reply (as X-Link).
    private void ExchangeChecksum(ushort sum, bool turbo)
    {
        var none = CancellationToken.None;
        if (turbo) _link.WriteRegister(0, 0x01);
        _link.Send((byte)(sum >> 8));
        ReceiveByte(none);
        _link.Send((byte)sum);
        ReceiveByte(none);
        if (turbo) _link.WriteRegister(0, 0x00);
        var r1 = ReceiveByte(none);
        var r2 = ReceiveByte(none);
        if (r1 != 'O')
            throw new XplorerException(
                $"Checksum not accepted by the cartridge (reply '{(char)r1}{(char)r2}', sum {sum:X4}h).");
    }

    /// <summary>
    /// 5753h SetMem: Tx(5753h, Addr32, Len32, Data[Len]), then the checksum exchange;
    /// the cartridge answers "OK", or "CF" when the sum is wrong.
    /// </summary>
    public void SetMem(uint address, byte[] data, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (data.Length == 0) throw new ArgumentException("No data to write.", nameof(data));
        // cancel only before the command: a half-sent write leaves the cartridge waiting for the rest
        ct.ThrowIfCancellationRequested();
        Command(CmdSetMem);
        _link.Send32(address);
        _link.Send32((uint)data.Length);
        const int chunk = 1024;
        for (int pos = 0; pos < data.Length; pos += chunk)
        {
            int n = Math.Min(chunk, data.Length - pos);
            _link.Send(data.AsSpan(pos, n));
            _link.Flush();
            progress?.Report(pos + n);
        }
        ExchangeChecksum(Sum16(data), turbo: false);
    }

    /// <summary>
    /// 5755h MenuSetMemAndBurnFirm, exactly as X-Link uploads a cheat list: the whole 512 KB ROM image
    /// goes to RAM at <see cref="BurnBuffer"/>, the cartridge checks the sum and only then burns its flash.
    /// Only works in the Xplorer menu. Replies "OF" (flash okay), "CF" (checksum fail, nothing burned)
    /// or "FF" (flash write fail).
    /// </summary>
    /// <param name="sending">progress of the transfer in bytes</param>
    /// <param name="burning">called once all data is sent and the cartridge is burning (no cancel after this)</param>
    /// <returns>
    /// "OF", or "FF": with firmware 2.008 the flash was found exactly right after an "FF",
    /// so the caller must read the ROM back and compare instead of trusting this reply.
    /// </returns>
    /// <param name="length">
    /// bytes to burn from the start of the image: <see cref="RomLength"/> (as X-Link 95), or
    /// <see cref="SmallChip"/> for a 256 KB chip (as the DOS X-Link, buffer <see cref="SmallBurnBuffer"/>),
    /// or <see cref="FxChip"/> for an FX cartridge (384 KB, buffer <see cref="BurnBuffer"/>)
    /// </param>
    public string BurnRom(byte[] image, IProgress<int>? sending, Action? burning, CancellationToken ct, int length = RomLength)
    {
        if (image.Length != RomLength) throw new ArgumentException("The ROM image must be 512 KB.", nameof(image));
        if (length != RomLength && length != SmallChip && length != FxChip) throw new ArgumentOutOfRangeException(nameof(length));
        image = image[..length];
        Command(CmdBurn);
        _link.Send32(length == SmallChip ? SmallBurnBuffer : BurnBuffer);
        _link.Send32((uint)image.Length);
        const int chunk = 1024;
        for (int pos = 0; pos < image.Length; pos += chunk)
        {
            // stopping halfway leaves the cartridge waiting for the rest: report it as an error
            // (the caller disconnects), not as a clean cancel. Without the checksum nothing is burned.
            if (ct.IsCancellationRequested)
                throw new XplorerException(
                    "Upload cancelled halfway. Nothing was written to the flash. Press RESET on the PS1, then connect again.");
            _link.Send(image.AsSpan(pos, chunk));
            _link.Flush();                     // blocks while the adapter is busy: real progress
            sending?.Report(pos + chunk);
        }

        burning?.Invoke();
        ushort sum = Sum16(image);
        _link.Send((byte)(sum >> 8));
        ReceiveByte(CancellationToken.None);
        _link.Send((byte)sum);
        ReceiveByte(CancellationToken.None);

        // the reply comes after the burn (X-Link log: about 5 s)
        int idle = _link.IdleTimeoutMs;
        _link.IdleTimeoutMs = 120_000;
        try
        {
            var r1 = ReceiveByte(CancellationToken.None);
            var r2 = ReceiveByte(CancellationToken.None);
            var reply = $"{(char)r1}{(char)r2}";
            switch (reply)
            {
                case "OF":
                case "FF":
                    return reply;
                case "CF":
                    throw new XplorerException(
                        $"The cartridge rejected the data (checksum fail, sum {sum:X4}h). Nothing was written to the flash.");
                default:
                    throw new XplorerException($"Unexpected reply '{reply}' ({r1:X2} {r2:X2}) after the burn.");
            }
        }
        finally
        {
            _link.IdleTimeoutMs = idle;
        }
    }

    /// <summary>
    /// 5714h: the cartridge sends a 16-bit value (MSB first) and then takes a new one. Meaning unknown;
    /// X-Link 95 sets it to 0 before a video grab and puts the old value back afterwards.
    /// </summary>
    public ushort ExchangeVideoWord(ushort value)
    {
        Command(CmdVideoWord);
        int hi = ReceiveByte(CancellationToken.None);
        int lo = ReceiveByte(CancellationToken.None);
        _link.Send((byte)(value >> 8));
        _link.Send((byte)value);
        _link.Flush();
        return (ushort)(hi << 8 | lo);
    }

    /// <summary>5713h GetVram: Tx(5713h, X32, Y32), Rx 32 x 32 pixels (800h bytes, rows of 64 bytes), no checksum.</summary>
    public byte[] GetVramTile(int x, int y, Action<string>? log = null)
    {
        Command(CmdGetVram);
        _link.Send32((uint)x);
        _link.Send32((uint)y);
        const int size = VramTile * VramTile * 2;
        if (log is null) return _link.Receive(size, _newer);
        // diagnostic: in parts, so the log shows how far the transfer got
        var tile = new byte[size];
        for (int pos = 0; pos < size; pos += 128)
        {
            try
            {
                _link.Receive(128, _newer).CopyTo(tile, pos);
            }
            catch (XplorerException)
            {
                log($"Grab: tile {x},{y}: stopped after {pos} of {size} bytes");
                throw;
            }
            if (pos == 0 || pos + 128 == size) log($"Grab: tile {x},{y}: {pos + 128} bytes, first {tile[0]:X2} {tile[1]:X2}");
        }
        return tile;
    }

    /// <summary>
    /// The whole video memory (1024 x 512 x 16 bit, little endian, 2048 bytes per row), tile by tile as
    /// X-Link 95 grabs it (5714h set to 0 around it). The game should be frozen first. Cancel is
    /// checked between tiles.
    /// </summary>
    public byte[] GetVram(IProgress<int>? progress = null, CancellationToken ct = default, Action<string>? log = null)
    {
        const int rowBytes = VramWidth * 2, tileRow = VramTile * 2;
        var vram = new byte[rowBytes * VramHeight];
        ct.ThrowIfCancellationRequested();
        log?.Invoke("Grab: 5714h ...");
        ushort old = ExchangeVideoWord(0);
        log?.Invoke($"Grab: 5714h old value {old:X4}h");
        try
        {
            int done = 0;
            for (int ty = 0; ty < VramHeight / VramTile; ty++)
                for (int tx = 0; tx < VramWidth / VramTile; tx++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (tx == 0) log?.Invoke($"Grab: tile row {ty} (y {ty * VramTile})");
                    var tile = GetVramTile(tx * VramTile, ty * VramTile, done == 0 ? log : null);
                    for (int r = 0; r < VramTile; r++)
                        Buffer.BlockCopy(tile, r * tileRow, vram, (ty * VramTile + r) * rowBytes + tx * tileRow, tileRow);
                    done += tile.Length;
                    progress?.Report(done);
                }
        }
        finally
        {
            ExchangeVideoWord(old);
        }
        return vram;
    }

    /// <summary>
    /// 5750h, the screen grab of the DOS X-Link 1.091 ("OldMenu" command in psx-spx; Xplorer menu only).
    /// The cartridge encodes the screen as a PCX file itself and sends it in packets:
    /// FFh EEh 'W' Len32 (MSB first) Data[Len], repeated, and FFh EEh 'C' x at the end.
    /// DOS X-Link writes the data bytes to the .PCX file unchanged. Tested on 2.19 PRO: the whole video memory
    /// (1024 x 512, 24 bit in 3 planes) in 1537 packets: the 128-byte header, then one per row and plane.
    /// Progress reports the number of packets received.
    /// </summary>
    public byte[] GrabPcx(IProgress<int>? progress = null, Action<string>? log = null)
    {
        var none = CancellationToken.None;
        Command(CmdGrabPcx);
        _link.Flush();
        var file = new MemoryStream();
        for (int packet = 0; ; packet++)
        {
            byte a = ReceiveByte(none), b = ReceiveByte(none), kind = ReceiveByte(none);
            if (a != 0xFF || b != 0xEE)
                throw new XplorerException($"Screen grab: unexpected packet start {a:X2} {b:X2} {kind:X2} after {file.Length} bytes.");
            if (kind == (byte)'C')
            {
                byte end = ReceiveByte(none);
                log?.Invoke($"Grab 5750h: end marker 'C' {end:X2}h after {packet} packets, {file.Length} bytes");
                return file.ToArray();
            }
            if (kind != (byte)'W')
                throw new XplorerException($"Screen grab: unknown packet type {kind:X2}h after {file.Length} bytes.");
            var len = _link.Receive(4, _newer);
            int n = (len[0] << 24) | (len[1] << 16) | (len[2] << 8) | len[3];
            if (n < 0 || n > 4 * 1024 * 1024)
                throw new XplorerException($"Screen grab: packet length {n} is not plausible.");
            if (packet == 0) log?.Invoke($"Grab 5750h: first packet {n} bytes");
            for (int pos = 0; pos < n;)
            {
                int k = Math.Min(LptUsbLink.MaxBlock, n - pos);
                file.Write(_link.Receive(k, _newer));
                pos += k;
            }
            progress?.Report(packet + 1);
        }
    }

    /// <summary>
    /// 5707h, sent by the DOS X-Link 1.09 before its Memory Card Manager ("Initialising Cards..");
    /// the cartridge answers one byte (meaning unknown). Xplorer menu only.
    /// </summary>
    public byte InitMemoryCards()
    {
        Command(CmdCardInit);
        return ReceiveByte(CancellationToken.None);
    }

    /// <summary>570Bh: Tx(Slot8: 0 or 1), Rx one byte; 0 = a card is in the slot (DOS X-Link 1.09).</summary>
    public bool MemoryCardPresent(int slot)
    {
        if (slot is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(slot));
        Command(CmdCardPresent);
        _link.Send((byte)slot);
        return ReceiveByte(CancellationToken.None) == 0;
    }

    /// <summary>
    /// 570Dh: one 128-byte frame of a memory card: Tx(Port8, Sector16), Rx 80h bytes, no checksum.
    /// Port 00h = slot 1, 10h = slot 2 (as the DOS X-Link 1.09).
    /// </summary>
    public byte[] ReadMemoryCardFrame(int slot, int frame)
    {
        if (slot is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(slot));
        if (frame is < 0 or >= MemoryCard.Frames) throw new ArgumentOutOfRangeException(nameof(frame));
        Command(CmdCardReadSector);
        _link.Send(slot == 0 ? (byte)0x00 : (byte)0x10);
        _link.Send((byte)(frame >> 8));
        _link.Send((byte)frame);
        return _link.Receive(MemoryCard.FrameSize, _newer);
    }

    /// <summary>
    /// 570Eh: writes one 128-byte frame: Tx(Port8, Sector16, Data[80h]), no reply and no checksum
    /// (as the DOS X-Link 1.09); the caller reads the frames back to check them.
    /// </summary>
    public void WriteMemoryCardFrame(int slot, int frame, ReadOnlySpan<byte> data)
    {
        if (slot is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(slot));
        if (frame is < 0 or >= MemoryCard.Frames) throw new ArgumentOutOfRangeException(nameof(frame));   // frame 0 (the "MC" header) only for Format
        if (data.Length != MemoryCard.FrameSize) throw new ArgumentException("A frame is 128 bytes.", nameof(data));
        Command(CmdCardWriteSector);
        _link.Send(slot == 0 ? (byte)0x00 : (byte)0x10);
        _link.Send((byte)(frame >> 8));
        _link.Send((byte)frame);
        _link.Send(data);
        _link.Flush();
    }

    /// <summary>Reads the BIOS date word and version text (5747h GetMem on BFC00100h and BFC7FF00h).</summary>
    public BiosInfo ReadBiosInfo(CancellationToken ct = default)
    {
        var date = GetMem(PsxBios.DateAddress, 4, null, ct);
        var tail = GetMem(PsxBios.TailAddress, PsxBios.TailLength, null, ct);
        return PsxBios.Identify(date, tail);
    }

    /// <summary>The whole BIOS (512 KB from BFC00000h, about a minute).</summary>
    public byte[] ReadBios(IProgress<int>? progress = null, CancellationToken ct = default) =>
        GetMem(PsxBios.Base, PsxBios.Size, progress, ct);

    public static ushort Sum16(ReadOnlySpan<byte> data)
    {
        uint s = 0;
        foreach (var b in data) s += b;
        return (ushort)s;
    }

    public void Dispose() => _link.Dispose();
}
