using System.Diagnostics;
using System.Globalization;
using SharkLink;

// Command-line front end, for testing the ROM formats offline and the protocol with real hardware.
//   sharklink roundtrip <rom or folder>...        parse every ROM / code list file and rebuild it byte for byte
//   sharklink parse <rom.bin | codes.bin> <file.txt>   code list -> GSPro text file
//   sharklink check <in.txt> <out.txt>          read a GSPro text file and write it back
//   sharklink image <rom.bin> <list.txt> <out.bin>     ROM image with a new code list (for a flash programmer)
//   sharklink [--port COM6] info                connect, show mode and cartridge info
//   sharklink [--port COM6] trace               log every step of getting in step and two handshakes
//   sharklink [--port COM6] download <codes.bin> [list.txt]
//   sharklink [--port COM6] upload <list.txt | codes.bin>
//   sharklink [--port COM6] [--log] read <addr> <len> [file]    in a game (addr in hex, len decimal or 0x / h)
//   sharklink [--port COM6] write <addr> <hex bytes>    in a game

var argList = args.ToList();
string? port = null;
int pi = argList.IndexOf("--port");
if (pi >= 0 && pi + 1 < argList.Count)
{
    port = argList[pi + 1];
    argList.RemoveRange(pi, 2);
}

if (argList.Remove("--log"))
{
    var lt = Stopwatch.StartNew();
    GameSharkClient.Log = m => Console.WriteLine($"[{lt.ElapsedMilliseconds,6} ms] {m}");
}

if (argList.Count == 0)
{
    Console.WriteLine("usage: sharklink roundtrip <rom|folder>... | parse <rom|codes.bin> <out.txt> | check <in.txt> <out.txt> | image <rom> <list.txt> <out.bin>");
    Console.WriteLine("       sharklink [--port COMn] info | download <codes.bin> [list.txt] | upload <list.txt|codes.bin> | read <addr> <len> [file] | write <addr> <hex>");
    return 1;
}

try
{
    switch (argList[0])
    {
        case "roundtrip" when argList.Count >= 2:
            return RoundTrip.Run(argList.Skip(1));

        case "parse" when argList.Count == 3:
        {
            var list = LoadBinary(argList[1], out var where);
            list.SaveText(argList[2]);
            Console.WriteLine($"{list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes ({where}) saved to {argList[2]}");
            return 0;
        }

        case "check" when argList.Count == 3:
        {
            var list = CheatList.LoadText(argList[1]);
            list.SaveText(argList[2]);
            var blob = list.ToCodeBlob();
            Console.WriteLine($"{list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes; {blob.Length:N0} bytes for the cartridge (max {GameSharkClient.MaxCodeListSize:N0})");
            return 0;
        }

        case "image" when argList.Count == 4:
        {
            var rom = File.ReadAllBytes(argList[1]);
            var found = GameSharkRom.Find(rom) ?? throw new SharkException("No code list found in this ROM.");
            var list = CheatList.LoadText(argList[2]);
            var image = GameSharkRom.BuildImage(rom, found, list);
            File.WriteAllBytes(argList[3], image);
            int changed = 0;
            for (int i = 0; i < rom.Length; i++) if (rom[i] != image[i]) changed++;
            Console.WriteLine($"list at {found.Layout.Offset:X5}h ({found.Layout.Releases}), {changed:N0} bytes differ from the ROM");
            return 0;
        }

        case "trace":
        {
            // logs every step of getting in step and the first handshake (for hardware debugging)
            using var link = LptUsbLink.Open(port ?? LptUsbLink.FindAdapter() ?? throw new SharkException("No LPTUSB7 adapter found."));
            var t = Stopwatch.StartNew();
            for (int i = 0; i < 80; i++)
            {
                int n = link.ExchangeNibble(3, tries: 20);
                int r = link.TryExchange(3, 5);
                Console.WriteLine($"[{t.ElapsedMilliseconds,6} ms] sync {i}: nibble {n}, X 03 -> {r:X2}");
                if (r is 'g' or 't') break;
            }
            for (int i = 0; i < 8; i++)
            {
                int g = link.TryExchange((byte)'G', LptUsbLink.StepTimeoutMs);
                Console.WriteLine($"[{t.ElapsedMilliseconds,6} ms] G -> {g:X2}");
                if (g != 'g') continue;
                int tt = link.TryExchange((byte)'T', LptUsbLink.StepTimeoutMs);
                Console.WriteLine($"[{t.ElapsedMilliseconds,6} ms] T -> {tt:X2}");
                if (tt != 't') continue;
                Console.WriteLine($"[{t.ElapsedMilliseconds,6} ms] 65 -> {link.TryExchange(0x65, LptUsbLink.StepTimeoutMs):X2}, mode -> {link.TryExchange(0, LptUsbLink.StepTimeoutMs):X2}");
                break;
            }
            // second command, as Connect does in the main menu: handshake + 66h
            for (int i = 0; i < 12; i++)
            {
                int g = link.TryExchange((byte)'G', LptUsbLink.StepTimeoutMs);
                int tt = g == 'g' ? link.TryExchange((byte)'T', LptUsbLink.StepTimeoutMs) : -2;
                Console.WriteLine($"[{t.ElapsedMilliseconds,6} ms] 2nd: G -> {g:X2}, T -> {tt:X2}");
                if (tt != 't') continue;
                var info = Enumerable.Range(0, 5).Select(k => link.TryExchange(k == 0 ? (byte)0x66 : (byte)0, LptUsbLink.StepTimeoutMs));
                Console.WriteLine($"[{t.ElapsedMilliseconds,6} ms] 66 + 4 bytes -> {string.Join(" ", info.Select(v => v.ToString("X2")))}");
                break;
            }
            return 0;
        }

        case "tracegame":
        {
            // in a game: times each handshake with and without getting in step first (for hardware debugging)
            using var link = LptUsbLink.Open(port ?? LptUsbLink.FindAdapter() ?? throw new SharkException("No LPTUSB7 adapter found."));
            var t = Stopwatch.StartNew();
            void Log(string s) => Console.WriteLine($"[{t.ElapsedMilliseconds,6} ms] {s}");
            bool Hand(string label, int tries)
            {
                for (int i = 0; i < tries; i++)
                {
                    int g = link.TryExchange((byte)'G', LptUsbLink.StepTimeoutMs);
                    if (g != 'g') { Log($"{label}: G -> {g:X2}"); continue; }
                    int tt = link.TryExchange((byte)'T', LptUsbLink.StepTimeoutMs);
                    Log($"{label}: G -> 67, T -> {tt:X2}");
                    if (tt == 't') return true;
                }
                return false;
            }
            void Sync(string label)
            {
                for (int i = 0; i < 80; i++)
                {
                    link.ExchangeNibble(3, tries: 20);
                    int r = link.TryExchange(3, 5);
                    if (r is 'g' or 't') { Log($"{label}: in step after {i + 1} tries ({r:X2})"); return; }
                }
                Log($"{label}: no answer to the sync");
            }
            int X(byte b) => link.TryExchange(b, LptUsbLink.StepTimeoutMs);

            if (argList.Contains("resume"))
            {
                // recover a game left stopped inside a command: handshake, then 64h
                Log($"G -> {X((byte)'G'):X2}, T -> {X((byte)'T'):X2}, 64 -> {X(0x64):X2}");
                return 0;
            }
            if (argList.Contains("always"))
            {
                // the way GameSharkClient now does it: sync before every handshake, all single 'X' with a timeout
                Sync("1 sync"); Hand("1", 2);
                Log($"65 -> {X(0x65):X2}, mode -> {X(0):X2}");
                Sync("2 sync"); Hand("2", 2);
                Log($"01 -> {X(0x01):X2}");
                byte[] h = [0x80, 0x01, 0x00, 0x00, 0, 0, 0, 16];
                Log("header -> " + (argList.Contains("p")
                    ? Convert.ToHexString(link.Exchange(h))                     // pipelined, as ReadMemory does
                    : string.Join(" ", h.Select(b => X(b).ToString("X2")))));
                int[] d;
                if (argList.Contains("b"))
                {
                    // the firmware's block receive ('B'); on a stall abort it and finish with single exchanges
                    link.IdleTimeoutMs = 2000;
                    try { d = link.Receive(16).Select(v => (int)v).ToArray(); }
                    catch (SharkException e)
                    {
                        Log($"B failed: {e.Message}");
                        d = Enumerable.Range(0, 16).Select(_ => X(0)).ToArray();
                    }
                }
                else d = Enumerable.Range(0, 16).Select(_ => X(0)).ToArray();
                Log("data -> " + string.Join(" ", d.Select(v => v.ToString("X2"))));
                Log("end -> " + string.Join(" ", Enumerable.Range(0, 8).Select(_ => X(0).ToString("X2"))));
                byte s = (byte)d.Sum(v => v & 0xFF);
                Log($"sum {s:X2} -> {X(s):X2}");
                Sync("3 sync"); Hand("3", 2);
                Log($"64 -> {X(0x64):X2} (game continues)");
                return 0;
            }
            if (!Hand("A no sync", 4)) { Sync("A sync"); Hand("A after sync", 4); }
            Log($"65 -> {X(0x65):X2}, mode -> {X(0):X2}");
            if (!Hand("B no sync", 4)) { Sync("B sync"); Hand("B after sync", 4); }
            Log($"01 -> {X(0x01):X2}");
            byte[] head = [0x80, 0x01, 0x00, 0x00, 0, 0, 0, 4];
            foreach (var b in head) X(b);
            var data = Enumerable.Range(0, 4).Select(_ => (byte)X(0)).ToArray();
            for (int i = 0; i < 8; i++) X(0);
            byte sum = (byte)data.Sum(b => b);
            Log($"read 80010000: {Convert.ToHexString(data)}, sum {sum:X2} -> cartridge {X(sum):X2}");
            if (!Hand("C no sync", 4)) { Sync("C sync"); Hand("C after sync", 4); }
            Log($"64 -> {X(0x64):X2} (game continues)");
            return 0;
        }
    }

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
    port ??= LptUsbLink.FindAdapter() ?? throw new SharkException("No LPTUSB7 adapter found.");
    var sw = Stopwatch.StartNew();
    using var gs = GameSharkClient.Connect(port, cts.Token);
    Console.WriteLine($"{port}: {gs.Mode}" + (gs.Info is { } ci ? $", {ci.ConsoleName}, {ci.Summary} (version {ci.Version:X3}h)" : "") +
                      $"  [{sw.ElapsedMilliseconds} ms]");
    var progress = new Progress<int>(n => Console.Write($"\r{n,8} bytes"));
    switch (argList[0])
    {
        case "info":
            break;

        case "download" when argList.Count >= 2:
        {
            sw.Restart();
            var blob = gs.DownloadCodes(progress, n => Console.WriteLine($"code list: {n:N0} bytes"), cts.Token);
            File.WriteAllBytes(argList[1], blob);
            var list = CheatList.FromCodeBlob(blob);
            Console.WriteLine($"\r{blob.Length:N0} bytes in {sw.Elapsed.TotalSeconds:F1} s, checksum OK: {list.Games.Count} games, {list.CheatCount} cheats, {list.CodeCount} codes");
            if (argList.Count > 2) list.SaveText(argList[2]);
            break;
        }

        case "upload" when argList.Count == 2:
        {
            var blob = argList[1].EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                ? CheatList.LoadText(argList[1]).ToCodeBlob()
                : File.ReadAllBytes(argList[1]);
            CheatList.FromCodeBlob(blob);                       // check before sending
            sw.Restart();
            gs.UploadCodes(blob, progress, () => Console.WriteLine("\rall sent, the GameShark writes its flash..."), cts.Token);
            Console.WriteLine($"upload OK ({blob.Length:N0} bytes in {sw.Elapsed.TotalSeconds:F1} s); waiting for the restart...");
            gs.WaitForMenu(TimeSpan.FromSeconds(90), cts.Token);
            Console.WriteLine("back in the main menu; reading back...");
            var back = gs.DownloadCodes(progress, null, cts.Token);
            Console.WriteLine(back.AsSpan().SequenceEqual(blob) ? "\rread back: exactly the same" : "\rread back: DIFFERENT!");
            break;
        }

        case "read" when argList.Count >= 3:
        {
            uint addr = ParseAddress(argList[1]);
            int len = (int)ParseNum(argList[2]);
            sw.Restart();
            var data = gs.ReadMemory(addr, len, progress, cts.Token);
            Console.WriteLine($"\r{len} bytes in {sw.ElapsedMilliseconds} ms, checksum OK");
            if (argList.Count > 3) File.WriteAllBytes(argList[3], data);
            else Console.WriteLine(HexFormat.Format(data, addr, 4096));
            break;
        }

        case "write" when argList.Count >= 3:
        {
            uint addr = ParseAddress(argList[1]);
            var data = Convert.FromHexString(string.Concat(argList.Skip(2)).Replace(" ", ""));
            gs.WriteMemory(addr, data, null, cts.Token);
            Console.WriteLine($"wrote {data.Length} bytes at {addr:X8}, checksum OK");
            break;
        }

        default:
            throw new SharkException($"unknown command '{argList[0]}'");
    }
    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("\ncancelled");
    return 2;
}
catch (Exception e) when (e is SharkException or IOException or UnauthorizedAccessException or FormatException)
{
    Console.Error.WriteLine($"\nerror: {e.Message}");
    return 1;
}

static CheatList LoadBinary(string path, out string where)
{
    var data = File.ReadAllBytes(path);
    if (GameSharkRom.Find(data) is { } found)
    {
        where = $"ROM, list at {found.Layout.Offset:X5}h, {GameSharkRom.VersionText(data)}";
        return found.List;
    }
    where = "code list from the cartridge";
    return CheatList.FromCodeBlob(data);
}

// addresses are always hex (80010000 = 80010000h), with or without 0x / h
static uint ParseAddress(string s) =>
    uint.Parse(s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s[2..] : s.TrimEnd('h', 'H'), NumberStyles.HexNumber);

static uint ParseNum(string s) =>
    s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? uint.Parse(s[2..], NumberStyles.HexNumber)
        : s.EndsWith('h') ? uint.Parse(s[..^1], NumberStyles.HexNumber) : uint.Parse(s);
