using System.Diagnostics;
using System.Globalization;
using XplorerLink;

// Command-line front end, mainly for testing the protocol with real hardware.
//   xplorer [--port COM6] info
//   xplorer [--port COM6] state
//   xplorer [--port COM6] read  <addr> <len> [file]     5747h GetMem
//   xplorer [--port COM6] turbo <addr> <len> [file]     5754h TurboGetMem
//   xplorer [--port COM6] backup <file>                 read the 512 KB cheat ROM
//   xplorer [--port COM6] cheats <file.txt>             download the cheat list as an X-Link text file
//   xplorer parse <rom.bin> <file.txt>                  same, from a ROM backup (no cartridge needed)
//   xplorer check <in.txt> <out.txt>                    read an X-Link cheat file and write it back

var argList = args.ToList();
string? port = null;
int pi = argList.IndexOf("--port");
if (pi >= 0 && pi + 1 < argList.Count)
{
    port = argList[pi + 1];
    argList.RemoveRange(pi, 2);
}

if (argList.Count == 0)
{
    Console.WriteLine("usage: xplorer [--port COMn] info | state | read <addr> <len> [file] | turbo <addr> <len> [file] | backup <file> | cheats <file.txt> | parse <rom.bin> <file.txt>");
    return 1;
}

if (argList[0] == "parse" && argList.Count == 3)
{
    // offline: ROM backup -> X-Link cheat file
    var list = CheatList.FromRom(File.ReadAllBytes(argList[1]));
    list.SaveXlinkText(argList[2]);
    Console.WriteLine($"{list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes (list at 1F{list.RomOffset:X6}h) saved to {argList[2]}");
    return 0;
}

if (argList[0] == "check" && argList.Count == 3)
{
    // offline: read an X-Link cheat file and write it back (format check)
    var list = CheatList.LoadXlinkText(argList[1]);
    list.SaveXlinkText(argList[2]);
    Console.WriteLine($"{list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes read from {argList[1]}");
    return 0;
}

if (argList[0] == "image" && argList.Count == 4)
{
    // offline: ROM backup + cheat file -> new ROM image (what 'upload' would burn)
    var rom = File.ReadAllBytes(argList[1]);
    var list = CheatList.LoadXlinkText(argList[2]);
    var image = CheatList.BuildRomImage(rom, list, out int start, out int end);
    File.WriteAllBytes(argList[3], image);
    int changed = 0;
    for (int i = 0; i < rom.Length; i++) if (rom[i] != image[i]) changed++;
    Console.WriteLine($"cheat area 1F{start:X6}h..1F{end:X6}h, list {list.ToRomBytes().Length:N0} bytes, {changed:N0} bytes differ from the ROM, sum {XplorerClient.Sum16(image):X4}h");
    return 0;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

try
{
    port ??= LptUsbLink.FindAdapter() ?? throw new XplorerException("No LPTUSB7 adapter found.");
    using var x = XplorerClient.Connect(port, cts.Token);
    var info = x.Info!;
    Console.WriteLine($"{port}: {info.Release}  {info.Date}  (type {info.Type}, version {info.Version})");

    var progress = new Progress<int>(n => Console.Write($"\r{n,8} bytes"));
    switch (argList[0])
    {
        case "info":
            Dump(info.Raw, XplorerClient.InfoAddress);
            break;
        case "state":
            Console.WriteLine($"state: {x.GetState(cts.Token)}");
            break;
        case "read":
        case "turbo":
        {
            uint addr = ParseNum(argList[1]);
            int len = (int)ParseNum(argList[2]);
            var sw = Stopwatch.StartNew();
            var data = argList[0] == "read"
                ? x.GetMem(addr, len, progress, cts.Token)
                : x.TurboGetMem(addr, len, progress, cts.Token);
            Console.WriteLine($"\r{len} bytes in {sw.ElapsedMilliseconds} ms ({len / Math.Max(1, sw.Elapsed.TotalSeconds) / 1024:F1} KB/s), checksum OK");
            if (argList.Count > 3) File.WriteAllBytes(argList[3], data);
            else Dump(data, addr);
            break;
        }
        case "write":
        {
            // write <addr> <hex bytes, e.g. 11223344>
            uint addr = ParseNum(argList[1]);
            var hex = string.Concat(argList.Skip(2)).Replace(" ", "");
            var data = Convert.FromHexString(hex);
            var sw = Stopwatch.StartNew();
            x.SetMem(addr, data, null, cts.Token);
            Console.WriteLine($"wrote {data.Length} bytes at {addr:X8} in {sw.ElapsedMilliseconds} ms, reply OK");
            break;
        }
        case "cheats":
        {
            var sw = Stopwatch.StartNew();
            var data = x.GetMem(XplorerClient.RomAddress, XplorerClient.RomLength, progress, cts.Token);
            var list = CheatList.FromRom(data);
            list.SaveXlinkText(argList[1]);
            Console.WriteLine($"\r{list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes saved to {argList[1]} in {sw.Elapsed.TotalSeconds:F1} s");
            break;
        }
        case "backup":
        {
            var sw = Stopwatch.StartNew();
            var data = x.GetMem(XplorerClient.RomAddress, XplorerClient.RomLength, progress, cts.Token);
            File.WriteAllBytes(argList[1], data);
            Console.WriteLine($"\rsaved {data.Length} bytes to {argList[1]} in {sw.Elapsed.TotalSeconds:F1} s, checksum OK");
            break;
        }
        default:
            throw new XplorerException($"unknown command '{argList[0]}'");
    }
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("\ncancelled");
    return 2;
}
catch (Exception e) when (e is XplorerException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"\nerror: {e.Message}");
    return 1;
}

static uint ParseNum(string s) =>
    s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? uint.Parse(s[2..], NumberStyles.HexNumber)
        : s.EndsWith('h') ? uint.Parse(s[..^1], NumberStyles.HexNumber) : uint.Parse(s);

static void Dump(byte[] data, uint baseAddr)
{
    Console.WriteLine();
    Console.WriteLine(HexFormat.Format(data, baseAddr, 4096));
}
