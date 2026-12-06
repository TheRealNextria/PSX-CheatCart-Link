using System.IO.Ports;
using System.Text;

namespace SharkLink;

/// <summary>
/// Serial connection to the LPTUSB adapter (Pro Micro firmware in firmware/ at the repository root), Datel V3 side.
/// Wraps the firmware commands that GSPro's LPTUSB.dll uses:
///   'X' b tmo     exchange one byte (two nibble handshakes)      -> reply, ok
///   'B' lo hi     send 0 n times and collect the replies           -> n bytes + status (1 = ok)
///   'W' reg value write a port register (0 = data)
///   'R' reg       read a port register (1 = status)                -> 1 byte
///   '?'           identification ("LPTUSB7", "LPTUSB8", ...)
/// The firmware keeps the slow digitalRead / digitalWrite timing for these commands
/// (the GameShark stalls with faster pin access, see PROTOCOL.md).
/// </summary>
public sealed class LptUsbLink : IDisposable
{
    /// <summary>Lowest accepted firmware: "LPTUSB7" (Pro Micro). Later versions keep its commands
    /// and add to them, e.g. "LPTUSB8" (RP2350-Plus) adds the Comms Link command 'C'.</summary>
    public const int MinVersion = 7;
    public const string RequiredId = "LPTUSB7";

    /// <summary>Largest 'B' block per command (as LPTUSB.dll).</summary>
    public const int MaxReceiveBlock = 4096;

    private const byte Abort = 0x1B;
    private readonly SerialPort _port;

    /// <summary>Give up (send abort) when no data arrived for this long.</summary>
    public int IdleTimeoutMs { get; set; } = 10000;

    public string PortName => _port.PortName;
    public string Firmware { get; private set; } = "";

    /// <summary>Firmware version from the identification ("LPTUSB8" -> 8), 0 if unknown.</summary>
    public int Version => ParseVersion(Firmware);

    /// <summary>True when the firmware has the Comms Link command 'C' (LPTUSB8 or later).</summary>
    public bool HasCommsLink => Version >= 8;

    /// <summary>"LPTUSB" followed by a number; anything else gives 0.</summary>
    public static int ParseVersion(string id) =>
        id.StartsWith("LPTUSB", StringComparison.Ordinal) && int.TryParse(id.AsSpan(6), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : 0;

    private LptUsbLink(SerialPort port) => _port = port;

    /// <summary>Opens a port and checks that LPTUSB7 or later firmware answers.</summary>
    public static LptUsbLink Open(string portName)
    {
        var sp = new SerialPort(portName, 115200)   // NOT 1200: that starts the bootloader
        {
            DtrEnable = true,                        // the 32u4 only sends data with DTR on
            RtsEnable = true,
            ReadTimeout = 100,
            WriteTimeout = 5000,
            ReadBufferSize = 1 << 16,
            WriteBufferSize = 1 << 16,
        };
        sp.Open();
        var link = new LptUsbLink(sp);
        try
        {
            link.Firmware = link.Identify();
            if (link.Version < MinVersion)
                throw new SharkException(
                    $"{portName}: adapter firmware '{link.Firmware}' found, '{RequiredId}' or later required.");
            link.WriteRegister(0, 0x00);              // data lines idle: no "valid" flag
            return link;
        }
        catch
        {
            link.Dispose();
            throw;
        }
    }

    /// <summary>Tries all COM ports and returns the first one with LPTUSB7 or later firmware.</summary>
    public static string? FindAdapter()
    {
        foreach (var name in SerialPort.GetPortNames().Distinct().OrderBy(n => n.Length).ThenBy(n => n))
        {
            try
            {
                using var link = Open(name);
                return name;
            }
            catch
            {
                // not the adapter, busy, or old firmware
            }
        }
        return null;
    }

    private string Identify()
    {
        _port.DiscardInBuffer();
        _port.Write("?");
        var sb = new StringBuilder();
        var deadline = Environment.TickCount64 + 1500;
        while (Environment.TickCount64 < deadline)
        {
            int c;
            try { c = _port.ReadByte(); }
            catch (TimeoutException) { continue; }
            if (c == '\n') return sb.ToString().Trim();
            if (sb.Length > 32) break;
            sb.Append((char)c);
        }
        throw new SharkException($"{PortName}: no answer from LPTUSB firmware.");
    }

    private void Write(params byte[] b) => _port.Write(b, 0, b.Length);

    /// <summary>Writes a port register directly (0 = data).</summary>
    public void WriteRegister(byte reg, byte value) => Write((byte)'W', reg, value);

    /// <summary>Reads a port register (1 = status).</summary>
    public byte ReadRegister(byte reg)
    {
        Write((byte)'R', reg);
        return ReadExactly(1, CancellationToken.None, allowAbort: false)[0];
    }

    /// <summary>
    /// One nibble handshake through the registers, as GSPro's 0x40aca1 (used to get back in step
    /// while connecting): flag + nibble out, wait for the cartridge's flag (at most
    /// <paramref name="tries"/> status reads), take its nibble, clear the flag, wait for its flag to drop.
    /// Returns the nibble, or -1 when the cartridge did not answer.
    /// </summary>
    public int ExchangeNibble(int nibble, int tries = 100)
    {
        WriteRegister(0, (byte)((nibble & 0x0F) | 0x10));
        int s = 0;
        bool seen = false;
        for (int i = 0; i < tries; i++)
        {
            s = ReadRegister(1);
            if ((s & 0x08) != 0) { seen = true; break; }
        }
        int reply = ((s & 0xF0) ^ 0x80) >> 4;
        WriteRegister(0, 0x00);
        bool dropped = false;
        for (int i = 0; i < tries; i++)
        {
            if ((ReadRegister(1) & 0x08) == 0) { dropped = true; break; }
        }
        return seen && dropped ? reply : -1;
    }

    /// <summary>
    /// Firmware timeout per wait step for pipelined exchanges, in ms. The cartridge answers a step
    /// within microseconds (in a game: at its next poll), so this only ends a dead transfer.
    /// A step timeout is needed: an abort byte (1Bh) cannot reach the firmware while more commands
    /// wait in front of it.
    /// </summary>
    public const int StepTimeoutMs = 250;

    /// <summary>Bytes per pipelined batch: the replies must fit the PC's receive buffer.</summary>
    private const int Batch = 512;

    /// <summary>
    /// Exchanges bytes ('X' per byte, sent in batches without waiting for each reply) and returns the
    /// cartridge's replies. Throws when the cartridge did not answer a byte.
    /// </summary>
    public byte[] Exchange(ReadOnlySpan<byte> data, IProgress<int>? progress = null)
    {
        var reply = new byte[data.Length];
        for (int pos = 0; pos < data.Length;)
        {
            int k = Math.Min(Batch, data.Length - pos);
            var cmd = new byte[k * 3];
            for (int i = 0; i < k; i++)
            {
                cmd[i * 3] = (byte)'X';
                cmd[i * 3 + 1] = data[pos + i];
                cmd[i * 3 + 2] = StepTimeoutMs;
            }
            _port.Write(cmd, 0, cmd.Length);
            var raw = ReadExactly(k * 2, CancellationToken.None, allowAbort: false);
            for (int i = 0; i < k; i++)
            {
                if (raw[i * 2 + 1] != 1)
                    throw new SharkException("The GameShark does not respond (timeout). Is the console on and the cable plugged in?");
                reply[pos + i] = raw[i * 2];
            }
            pos += k;
            progress?.Report(pos);
        }
        return reply;
    }

    /// <summary>Exchanges one byte (with the step timeout).</summary>
    public byte Exchange(byte b) => Exchange([b])[0];

    /// <summary>
    /// Exchanges one byte and waits for the cartridge as long as it takes (it may be busy, e.g. burning
    /// its flash). Gives up after <see cref="IdleTimeoutMs"/> or on cancel.
    /// </summary>
    public byte ExchangeWait(byte b, CancellationToken ct = default)
    {
        Write((byte)'X', b, 0);                    // 0 = no timeout; the only command pending, so 1Bh can stop it
        var raw = ReadExactly(2, ct, allowAbort: true);
        if (raw[1] != 1)
            throw new SharkException("The GameShark did not answer in time.");
        return raw[0];
    }

    /// <summary>
    /// Exchanges one byte with a short timeout. Returns -1 instead of throwing when the cartridge
    /// does not answer (used while getting in step).
    /// </summary>
    public int TryExchange(byte b, int stepTimeoutMs)
    {
        Write((byte)'X', b, (byte)stepTimeoutMs);
        var raw = ReadExactly(2, CancellationToken.None, allowAbort: false);
        return raw[1] == 1 ? raw[0] : -1;
    }

    /// <summary>Receives n bytes: sends 0 n times and keeps the replies ('B', in blocks of 4 KB).</summary>
    public byte[] Receive(int n, IProgress<int>? progress = null)
    {
        var data = new byte[n];
        for (int pos = 0; pos < n;)
        {
            int k = Math.Min(MaxReceiveBlock, n - pos);
            Write((byte)'B', (byte)k, (byte)(k >> 8));
            var block = ReadExactly(k + 1, CancellationToken.None, allowAbort: true);
            if (block[k] != 1)
                throw new SharkException("The GameShark stopped answering during a transfer (timeout).");
            Array.Copy(block, 0, data, pos, k);
            pos += k;
            progress?.Report(pos);
        }
        return data;
    }

    /// <summary>Sends bytes and ignores the replies (pipelined 'X', so a stall is noticed at once).</summary>
    public void Send(ReadOnlySpan<byte> data, IProgress<int>? progress = null) => Exchange(data, progress);

    /// <summary>
    /// Comms Link exchanges ('C', LPTUSB8 or later), the 8-bit link of GameShark 2.x carts: sent in
    /// batches without waiting for each reply. Returns the cartridge's replies; throws when it did not
    /// answer a byte.
    /// </summary>
    public byte[] CommsExchange(ReadOnlySpan<byte> data, IProgress<int>? progress = null)
    {
        if (!HasCommsLink)
            throw new SharkException($"The adapter firmware '{Firmware}' has no Comms Link: LPTUSB8 (RP2350-Plus) or later is needed.");
        var reply = new byte[data.Length];
        for (int pos = 0; pos < data.Length;)
        {
            int k = Math.Min(Batch, data.Length - pos);
            var cmd = new byte[k * 3];
            for (int i = 0; i < k; i++)
            {
                cmd[i * 3] = (byte)'C';
                cmd[i * 3 + 1] = data[pos + i];
                cmd[i * 3 + 2] = StepTimeoutMs;
            }
            try
            {
                _port.Write(cmd, 0, cmd.Length);
            }
            catch (Exception e) when (e is IOException or TimeoutException)
            {
                // the adapter takes no more commands while it waits for a cartridge that stopped answering
                throw new SharkException($"The cartridge stopped answering after about {pos} of {data.Length} bytes " +
                                         "(the PS1 may have crashed: reset it, then Connect again).");
            }
            var raw = ReadExactly(k * 4, CancellationToken.None, allowAbort: false);
            for (int i = 0; i < k; i++)
            {
                byte st = raw[i * 4 + 1];
                if (st == 3) throw new SharkException("The adapter cannot use its pins for the Comms Link.");
                if (st != 1)
                    throw new SharkException($"The GameShark stopped answering after {pos + i} of {data.Length} bytes (timeout).");
                reply[pos + i] = raw[i * 4];
            }
            pos += k;
            progress?.Report(pos);
        }
        return reply;
    }

    /// <summary>One Comms Link exchange with a timeout; -1 when the cartridge did not answer.</summary>
    public int TryCommsExchange(byte b, int timeoutMs)
    {
        if (!HasCommsLink)
            throw new SharkException($"The adapter firmware '{Firmware}' has no Comms Link: LPTUSB8 (RP2350-Plus) or later is needed.");
        Write((byte)'C', b, (byte)Math.Clamp(timeoutMs, 1, 255));
        var raw = ReadExactly(4, CancellationToken.None, allowAbort: false);
        if (raw[1] == 3) throw new SharkException("The adapter cannot use its pins for the Comms Link.");
        return raw[1] == 1 ? raw[0] : -1;
    }

    /// <summary>
    /// One Comms Link exchange that waits as long as it takes (e.g. until the console is switched on).
    /// Gives up after <paramref name="timeoutMs"/> or on cancel; returns -1 then.
    /// </summary>
    public int CommsExchangeWait(byte b, int timeoutMs, CancellationToken ct = default)
    {
        if (!HasCommsLink)
            throw new SharkException($"The adapter firmware '{Firmware}' has no Comms Link: LPTUSB8 (RP2350-Plus) or later is needed.");
        int idle = IdleTimeoutMs;
        IdleTimeoutMs = timeoutMs;
        try
        {
            Write((byte)'C', b, 0);                   // 0 = no timeout; 1Bh stops it
            var raw = ReadExactly(4, ct, allowAbort: true);
            if (raw[1] == 3) throw new SharkException("The adapter cannot use its pins for the Comms Link.");
            return raw[1] == 1 ? raw[0] : -1;
        }
        finally
        {
            IdleTimeoutMs = idle;
        }
    }

    /// <summary>
    /// Reads exactly n bytes. When nothing arrives for <see cref="IdleTimeoutMs"/> (or on cancel, when
    /// <paramref name="allowAbort"/>), the firmware's wait is aborted with 1Bh; its reply then
    /// reports the failure.
    /// </summary>
    private byte[] ReadExactly(int n, CancellationToken ct, bool allowAbort)
    {
        var buf = new byte[n];
        int have = 0;
        bool aborted = false;
        long last = Environment.TickCount64;
        while (have < n)
        {
            int got = 0;
            try { got = _port.Read(buf, have, n - have); }
            catch (TimeoutException) { }
            long now = Environment.TickCount64;
            if (got > 0)
            {
                have += got;
                last = now;
                continue;
            }
            if (allowAbort && !aborted && (ct.IsCancellationRequested || now - last > IdleTimeoutMs))
            {
                Write(Abort);
                aborted = true;
                last = now;
            }
            else if ((aborted && now - last > 3000) || (!allowAbort && now - last > IdleTimeoutMs))
            {
                throw new SharkException("The adapter does not respond (USB connection lost?).");
            }
        }
        return buf;
    }

    public void Dispose()
    {
        try
        {
            if (_port.IsOpen)
            {
                // stop a pending wait, then leave the data lines idle
                _port.Write([Abort, (byte)'W', 0, 0x00], 0, 4);
                _port.BaseStream.Flush();
            }
        }
        catch
        {
            // closing anyway
        }
        _port.Dispose();
    }
}

public sealed class SharkException(string message) : Exception(message);
