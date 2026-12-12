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
//   sharklink cards | cardscan <slot> | cardexists <slot> <name>    main menu, memory cards (slot 1 or 2)
//   sharklink cardread <slot> <name> <bytes> <file> | cardwrite <slot> <name> <file> | carddelete <slot> <name>
//   sharklink cardformat <slot> yes
//   sharklink mcdlist <image.mcd> [rebuilt.mcd]    offline: the saves in a card image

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
    Console.WriteLine("usage: sharklink roundtrip <rom|folder>... | parse <rom|codes.bin> <out.txt> | check <in.txt> <out.txt> | image <rom> <list.txt> <out.bin> | romcrypt encrypt|decrypt <in> <out>");
    Console.WriteLine("       sharklink [--port COMn] info | download <codes.bin> [list.txt] | upload <list.txt|codes.bin> | flash <rom.bin|rom.enc> yes [replace-codes] | read <addr> <len> [file] | write <addr> <hex>");
    return 1;
}

try
{
    switch (argList[0])
    {
        case "roundtrip" when argList.Count >= 2:
            return RoundTrip.Run(argList.Skip(1));

        case "romcrypt" when argList.Count == 4 && argList[1] is "encrypt" or "decrypt":
        {
            // offline: Datel V3 upgrade images (psxgs_p.enc), as tools/datel_enc.py
            var data = File.ReadAllBytes(argList[2]);
            var o = argList[1] == "encrypt" ? DatelRom.Encrypt(data) : DatelRom.Decrypt(data);
            var plain = argList[1] == "encrypt" ? data : o;
            File.WriteAllBytes(argList[3], o);
            Console.WriteLine($"{argList[1]}: {o.Length:N0} bytes -> {argList[3]}; " +
                              (DatelRom.IsPlain(plain) ? $"\"So\" OK, {DatelRom.Brand(plain)}, {GameSharkRom.VersionText(plain)}" : "NO \"So\" at 10h: the cartridge would refuse it") +
                              $"; self-test {(DatelRom.SelfTest() ? "OK" : "FAILED")}");
            return 0;
        }

        case "mcdlist" when argList.Count is 2 or 3:
        {
            // offline: the saves in a .mcd image; with a second file, rebuild the image from them (as Shark Link does)
            var saves = CardImage.Saves(File.ReadAllBytes(argList[1]));
            foreach (var (name, data) in saves)
            {
                var save = new CardSave(name, data.Length).WithHeader(data);
                Console.WriteLine($"  {name,-20} {save.Blocks,2} block(s)  {save.Title}");
            }
            Console.WriteLine($"{saves.Count} save(s), {saves.Sum(s => s.Data.Length) / CardImage.BlockSize} of {CardImage.SaveBlocks} blocks");
            if (argList.Count == 3)
            {
                var image = CardImage.Build(saves);
                File.WriteAllBytes(argList[2], image);
                var again = CardImage.Saves(image);
                bool same = again.Count == saves.Count && again.Zip(saves).All(z => z.First.Name == z.Second.Name && z.First.Data.SequenceEqual(z.Second.Data));
                Console.WriteLine(same ? "rebuilt: same saves" : "rebuilt: DIFFERENT");
            }
            return 0;
        }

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

        case "v2dump" when argList.Count == 2:
        {
            // GameShark 2.0-2.4: read the whole ROM through the boot update link (Comms Link, LPTUSB8)
            GameShark2Boot.Log = Console.WriteLine;
            using var gs2 = GameShark2Session.Start(port ?? LptUsbLink.FindAdapter() ?? throw new SharkException("No LPTUSB adapter found."),
                120_000, new Progress<string>(Console.WriteLine));
            var t = Stopwatch.StartNew();
            var rom = gs2.ReadRom(new Progress<int>(n => Console.Write($"\r{n,8} bytes")));
            Console.WriteLine($"\r{rom.Length} bytes in {t.Elapsed.TotalSeconds:F1} s");
            File.WriteAllBytes(argList[1], rom);
            Console.WriteLine($"ROM: {GameSharkRom.VersionText(rom)}");
            var found = GameSharkRom.Find(rom);
            Console.WriteLine(found is null ? "no code list found" : $"code list at {found.Layout.Offset:X5}h: {found.List.Games.Count} games, {found.Length} bytes");
            return 0;
        }

        case "v2prog" when argList.Count == 2:
            // the program loaded into the PS1, for checking it with a disassembler (base 80100000h)
            File.WriteAllBytes(argList[1], GameShark2Boot.ServerProgram());
            return 0;

        case "v2flash" when argList.Count == 2:
        {
            // GameShark 2.0-2.4: write a new code list (only changed 128-byte pages of the list area)
            // <list.txt | codes.bin | rom> = the new list. The ROM is read first (and saved as gs2_before_*.bin).
            GameShark2Boot.Log = Console.WriteLine;
            var list = argList[1].EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                ? CheatList.LoadText(argList[1])
                : (GameSharkRom.Find(File.ReadAllBytes(argList[1])) ?? throw new SharkException("No code list in that file.")).List;
            using var gs2 = GameShark2Session.Start(port ?? LptUsbLink.FindAdapter() ?? throw new SharkException("No LPTUSB adapter found."),
                120_000, new Progress<string>(Console.WriteLine));
            var p = new Progress<int>(n => Console.Write($"\r{n,8} bytes"));
            var rom = gs2.ReadRom(p);
            var backup = $"gs2_before_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
            File.WriteAllBytes(backup, rom);
            Console.WriteLine($"\rROM read ({GameSharkRom.VersionText(rom)}), saved as {backup}");
            var found = GameSharkRom.Find(rom) ?? throw new SharkException("No code list found in the ROM.");
            if (found.Layout.Offset < 0x20000) throw new SharkException($"Layout {found.Layout.Releases} is not supported.");
            var image = GameSharkRom.BuildImage(rom, found, list);
            int off = found.Layout.Offset, len = found.Layout.End - off;
            var area = image.AsSpan(off, len).ToArray();
            var t = Stopwatch.StartNew();
            var (written, failed) = gs2.Flash(off, area, p);
            var back = gs2.ReadRom(off, len, p);
            int bad = 0;
            for (int i = 0; i < len; i++) if (back[i] != area[i]) bad++;
            Console.WriteLine($"\r{written} pages written, {failed} failed, {t.Elapsed.TotalSeconds:F1} s; read back: " +
                              (bad == 0 ? "identical" : $"{bad} bytes differ!"));
            return bad == 0 && failed == 0 ? 0 : 2;
        }
        case "trace":
        {
            // logs every step of getting in step and the first handshake (for hardware debugging)
            using var link = LptUsbLink.Open(port ?? LptUsbLink.FindAdapter() ?? throw new SharkException("No LPTUSB adapter found."));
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
            using var link = LptUsbLink.Open(port ?? LptUsbLink.FindAdapter() ?? throw new SharkException("No LPTUSB adapter found."));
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
    port ??= LptUsbLink.FindAdapter() ?? throw new SharkException("No LPTUSB adapter found.");
    var sw = Stopwatch.StartNew();
    using var gs = GameSharkClient.Connect(port, cts.Token);
    Console.WriteLine($"{port}: {gs.Mode}" + (gs.Info is { } ci ? $", {ci.ConsoleName}, {ci.Summary} (version {ci.Version:X3}h)" : "") +
                      $"  [{sw.ElapsedMilliseconds} ms]");
    var progress = new Progress<int>(n => Console.Write($"\r{n,8} bytes"));
    switch (argList[0])
    {
        case "info":
            break;

        case "cards":
        {
            // the saves on both memory cards (74h, main menu)
            for (int slot = 0; slot < 2; slot++)
            {
                var files = gs.ListCardFiles(slot, cts.Token);
                Console.WriteLine(files is null ? $"slot {slot + 1}: FFh (no card, or the card is not ready)" : $"slot {slot + 1}: {files.Count} save(s)");
                foreach (var f in files ?? []) Console.WriteLine($"  {f.Name,-20} {f.Size,6} bytes ({f.Blocks} blocks)");
            }
            break;
        }

        case "cardscan" when argList.Count == 2:
        {
            sw.Restart();
            int q = 0;
            var names = gs.ScanCardNames(int.Parse(argList[1]) - 1, n => q = n, cts.Token);
            Console.WriteLine($"{names.Count} name(s), {q} queries in {sw.Elapsed.TotalSeconds:F1} s ({sw.ElapsedMilliseconds / Math.Max(1, q)} ms each)");
            foreach (var name in names) Console.WriteLine($"  {name}");
            break;
        }

        case "cardexists" when argList.Count == 3:
            Console.WriteLine(gs.CardFileExists(int.Parse(argList[1]) - 1, argList[2], cts.Token) ? "yes" : "no");
            break;

        case "cardread" when argList.Count == 5:
        {
            // cardread <slot 1|2> <name> <bytes> <out file>
            sw.Restart();
            var data = gs.ReadCardFile(int.Parse(argList[1]) - 1, argList[2], int.Parse(argList[3]), progress, cts.Token);
            File.WriteAllBytes(argList[4], data);
            Console.WriteLine($"\r{data.Length:N0} bytes in {sw.Elapsed.TotalSeconds:F1} s, starts {Convert.ToHexString(data, 0, Math.Min(16, data.Length))}");
            break;
        }

        case "cardwrite" when argList.Count == 4:
        {
            // cardwrite <slot 1|2> <name> <file>
            var data = File.ReadAllBytes(argList[3]);
            sw.Restart();
            int r = gs.WriteCardFile(int.Parse(argList[1]) - 1, argList[2], data, progress,
                () => Console.WriteLine("\rall sent, the PS1 writes the card..."), cts.Token);
            Console.WriteLine($"result {r} after {sw.Elapsed.TotalSeconds:F1} s");
            break;
        }

        case "carddelete" when argList.Count == 3:
            gs.DeleteCardFile(int.Parse(argList[1]) - 1, argList[2], cts.Token);
            Console.WriteLine("done");
            break;

        case "cardformat" when argList.Count == 3 && argList[2] == "yes":
            gs.FormatCard(int.Parse(argList[1]) - 1, cts.Token);
            Console.WriteLine("done");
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

        case "flash" when argList.Count is 3 or 4 && argList[2] == "yes":
        {
            // whole ROM upgrade (67h): flash <rom.bin|rom.enc> yes [replace-codes]
            var (plain, enc) = DatelRom.Load(File.ReadAllBytes(argList[1]));
            bool keep = !(argList.Count == 4 && argList[3] == "replace-codes");
            Console.WriteLine($"image: {DatelRom.Brand(plain)}, {GameSharkRom.VersionText(plain)}, {enc.Length:N0} bytes, " +
                              (keep ? "keep the cartridge's code list" : "use the image's code list"));
            sw.Restart();
            gs.UpgradeRom(enc, keep, progress, st => Console.WriteLine($"\r{st}..."), cts.Token);
            Console.WriteLine($"\rupgraded OK in {sw.Elapsed.TotalSeconds:F0} s; waiting for the restart...");
            gs.WaitForMenu(TimeSpan.FromSeconds(120), cts.Token);
            Console.WriteLine($"back in the main menu: {gs.Info?.Summary} (version {gs.Info?.Version:X3}h)");
            break;
        }

        case "upload" when argList.Count == 2:
        {
            var blob = argList[1].EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                ? CheatList.LoadText(argList[1]).ToCodeBlob()
                : File.ReadAllBytes(argList[1]);
            CheatList.FromCodeBlob(blob);                       // check before sending
            gs.DownloadCodes(progress, null, cts.Token);        // how far the old list reaches: pad over it with FFh
            Console.WriteLine($"\rold list area in use: {gs.LastListExtent:N0} bytes");
            sw.Restart();
            gs.UploadCodes(blob, progress, () => Console.WriteLine("\rall sent, the GameShark writes its flash..."), cts.Token,
                gs.LastListExtent);
            Console.WriteLine($"upload OK ({blob.Length:N0} bytes in {sw.Elapsed.TotalSeconds:F1} s); waiting for the restart...");
            gs.WaitForMenu(TimeSpan.FromSeconds(90), cts.Token);
            Console.WriteLine("back in the main menu; reading back...");
            var back = gs.DownloadCodes(progress, null, cts.Token);
            Console.WriteLine(back.AsSpan().SequenceEqual(blob) && gs.LastLeftoverBytes == 0
                ? "\rread back: exactly the same" : "\rread back: DIFFERENT!");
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
