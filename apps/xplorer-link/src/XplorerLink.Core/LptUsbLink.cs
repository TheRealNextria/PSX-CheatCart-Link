using System.IO.Ports;
using System.Text;

namespace XplorerLink;

/// <summary>
/// Serial connection to the LPTUSB adapter (Pro Micro firmware in firmware/ at the repository root).
/// Wraps the firmware's Xplorer commands:
///   'x' b tmo            send one byte to the cartridge (no reply)
///   'y' lo hi flags tmo  receive n bytes (+ 1 status byte)
///   't' lo hi flags tmo  turbo receive n bytes (+ 1 status byte)
///   'W' reg value        write a port register (0 = data, 2 = control)
///   '?'                  identification ("LPTUSB7", "LPTUSB8", ...)
///   'Z'                  reset the adapter state (not used: see Open)
///   'o' opts             Xplorer options (LPTUSB9, RP2350; stable time in bits 4-7 in later builds;
///                        only Xplorer64 Link uses them)
/// The firmware puts the lines back to idle after a failed or aborted transfer, and
/// stops waiting when the port is closed (DTR off).
/// Sends are queued and written in one go before the next read.
/// </summary>
public sealed class LptUsbLink : IDisposable
{
    /// <summary>Lowest accepted firmware: "LPTUSB7" (Pro Micro). Later versions keep its commands
    /// and add to them, e.g. "LPTUSB8" (RP2350-Plus) adds the Comms Link command 'C'.</summary>
    public const int MinVersion = 7;
    public const string RequiredId = "LPTUSB7";
    public const int MaxBlock = 4096;           // largest 'y'/'t' block per command

    private const byte Abort = 0x1B;
    private readonly SerialPort _port;
    private readonly List<byte> _pending = new(8192);

    /// <summary>'x' timeout per wait step, in 100 ms units (1..255).</summary>
    public byte SendTimeout { get; set; } = 50;

    /// <summary>Give up (send abort) when no data arrived for this long.</summary>
    public int IdleTimeoutMs { get; set; } = 10000;

    public string PortName => _port.PortName;
    public string Firmware { get; private set; } = "";

    /// <summary>Firmware version from the identification ("LPTUSB8" -> 8), 0 if unknown.</summary>
    public int Version => ParseVersion(Firmware);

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
                throw new XplorerException(
                    $"{portName}: adapter firmware '{link.Firmware}' found, '{RequiredId}' or later required.");
            // No 'Z' here: its reset sets the control register to 04h, which asserts SELECT IN,
            // the Xplorer's "byte ready" strobe. The cartridge then reads a phantom byte and gets
            // out of step with the commands (send timeouts on the next connection). Put the lines
            // in X-Link's idle state instead: data 00h, control 08h.
            link.WriteRegister(0, 0x00);
            link.WriteRegister(2, 0x08);
            link.Flush();
            return link;
        }
        catch
        {
            link.Dispose();
            throw;
        }
    }

    /// <summary>Tries all COM ports and returns the first one with LPTUSB firmware.</summary>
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
        throw new XplorerException($"{PortName}: no answer from LPTUSB firmware.");
    }

    private void Raw(params byte[] b) => _pending.AddRange(b);

    /// <summary>Writes all queued commands to the adapter.</summary>
    public void Flush()
    {
        if (_pending.Count == 0) return;
        var buf = _pending.ToArray();
        _pending.Clear();
        _port.Write(buf, 0, buf.Length);
    }

    /// <summary>Queues one byte to the cartridge (PC -> Xplorer handshake).</summary>
    public void Send(byte b)
    {
        Raw((byte)'x', b, SendTimeout);
        if (_pending.Count >= 3000) Flush();
    }

    public void Send(ReadOnlySpan<byte> data)
    {
        foreach (var b in data) Send(b);
    }

    public void Send32(uint v)
    {
        Send((byte)(v >> 24));
        Send((byte)(v >> 16));
        Send((byte)(v >> 8));
        Send((byte)v);
    }

    /// <summary>Xplorer options of the RP2350 firmware ('o', LPTUSB9 or later), kept until the port
    /// is closed: bit 0 = ACK must be stable before it counts, bit 1 = drive SELECT IN high,
    /// bits 4-7 = that stable time in us, 1-15 (0 = 10 us; older LPTUSB9 builds ignore these bits
    /// and always use 10 us). Used by Xplorer64 Link; Xplorer Link does not need them.</summary>
    public const int MinOptionsVersion = 9;

    public void SetXplorerOptions(byte options)
    {
        if (Version < MinOptionsVersion)
            throw new XplorerException($"The adapter firmware '{Firmware}' has no Xplorer options: LPTUSB9 (RP2350-Plus) or later is needed.");
        Raw((byte)'o', options);
        Flush();
    }

    /// <summary>Reads the status register ('R' 1) like a PC port: bit 6 = ACK, 7 = BUSY inverted,
    /// 5 = PE, 4 = SLCT, 3 = ERROR. Sends the queued commands first.</summary>
    public byte ReadStatus()
    {
        Flush();
        _port.Write(new[] { (byte)'R', (byte)1 }, 0, 2);
        var deadline = Environment.TickCount64 + 1500;
        while (Environment.TickCount64 < deadline)
        {
            try { return (byte)_port.ReadByte(); }
            catch (TimeoutException) { }
        }
        throw new XplorerException("Adapter does not respond (USB connection lost?).");
    }

    /// <summary>Writes a port register directly (0 = data, 2 = control).</summary>
    public void WriteRegister(byte reg, byte value) => Raw((byte)'W', reg, value);

    /// <summary>Receives n bytes with the normal 3-bit handshake.</summary>
    /// <param name="newer">cartridge version &gt; 2: extra wait after each byte</param>
    public byte[] Receive(int n, bool newer, CancellationToken ct = default) =>
        Block((byte)'y', n, newer ? (byte)1 : (byte)0, ct);

    /// <summary>Turbo receive (command 5754h); start = first block of a transfer.</summary>
    public byte[] TurboReceive(int n, bool start, CancellationToken ct = default) =>
        Block((byte)'t', n, start ? (byte)1 : (byte)0, ct);

    private byte[] Block(byte cmd, int n, byte flags, CancellationToken ct)
    {
        if (n < 1 || n > MaxBlock) throw new ArgumentOutOfRangeException(nameof(n));
        // tmo 0 = the firmware waits forever; we watch the time and send an abort
        Raw(cmd, (byte)n, (byte)(n >> 8), flags, 0);
        Flush();

        var buf = new byte[n + 1];
        int have = 0;
        bool aborted = false;
        long last = Environment.TickCount64;
        while (have < buf.Length)
        {
            int got = 0;
            try { got = _port.Read(buf, have, buf.Length - have); }
            catch (TimeoutException) { }
            long now = Environment.TickCount64;
            if (got > 0)
            {
                have += got;
                last = now;
                continue;
            }
            if (!aborted && (ct.IsCancellationRequested || now - last > IdleTimeoutMs))
            {
                _port.Write(new[] { Abort }, 0, 1);
                aborted = true;
                last = now;
            }
            else if (aborted && now - last > 3000)
            {
                throw new XplorerException("Adapter does not respond (USB connection lost?).");
            }
        }

        ct.ThrowIfCancellationRequested();
        switch (buf[n])
        {
            case 1:
                Array.Resize(ref buf, n);
                return buf;
            case 2:
                throw new XplorerException("Cartridge answered without start marker (wrong mode or firmware?).");
            default:
                throw new XplorerException(aborted
                    ? "Cartridge does not respond (timeout). Is the console on and the Xplorer switch set?"
                    : "Cartridge did not accept a byte (send timeout).");
        }
    }

    public void Dispose()
    {
        try
        {
            if (_port.IsOpen)
            {
                _pending.Clear();
                // stop a pending wait, then leave the lines idle (data 00h, SELECT IN low):
                // a cartridge that still sees "byte ready" hangs on the next console reset
                _port.Write([Abort, (byte)'W', 0, 0x00, (byte)'W', 2, 0x08], 0, 7);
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

public sealed class XplorerException(string message) : Exception(message);
