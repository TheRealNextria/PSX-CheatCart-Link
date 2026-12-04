namespace SharkLink;

public enum SearchSize
{
    Byte = 1,
    Word = 2,
    Dword = 4,
}

public enum SearchOp
{
    Greater,
    Less,
    Equal,
    Different,
    Value,
    Range,
}

/// <summary>One possible address left by the search.</summary>
public readonly record struct SearchHit(uint Address, uint Value, IReadOnlyList<uint> History);

/// <summary>
/// The trainer search ("Search Operation"): find a value in the PS1 RAM by comparing
/// snapshots (greater / less / equal / different) or with a known value or range.
/// Values are little endian and aligned to their size.
/// </summary>
/// <remarks>
/// Only the first two steps read the whole RAM. After that only the memory around the
/// remaining possibilities is read (<see cref="ReadPlan"/>), so a step takes seconds
/// once the list is small, instead of reading all of the RAM (about 9 minutes) every time.
/// </remarks>
public sealed class MemorySearch
{
    /// <summary>
    /// The searched RAM: 80010000h..801FFFFFh. The GameShark answers reads of the first 64 KB (kernel)
    /// with RAM from 80010000h, so that part is left out.
    /// </summary>
    public const uint RamBase = 0x80010000;
    public const int RamSize = 0x1F0000;

    /// <summary>History is kept once this few possibilities are left.</summary>
    public const int HistoryLimit = 5000;

    /// <summary>
    /// Ranges closer than this are read in one go. All ranges go in one 01h command, so a range costs only its
    /// 8-byte block header (about as much as reading 16 more bytes).
    /// </summary>
    public const int MergeGap = 16;

    private byte[]? _snapshot;          // after Begin: the whole RAM; null once there is a list
    private bool _fresh;                // started without Begin: all addresses, no previous values
    private int[] _offsets = [];        // remaining offsets (sorted)
    private uint[] _values = [];        // their last value
    private List<uint>[]? _history;     // older values, oldest first

    public MemorySearch(SearchSize size) => Size = size;

    public SearchSize Size { get; }

    /// <summary>Number of possibilities left.</summary>
    public int Count => _snapshot is not null || _fresh ? RamSize / (int)Size : _offsets.Length;

    /// <summary>
    /// A search without Begin (as X-Link allows): the first step must be Value or Range
    /// (there are no previous values to compare with), and reads the whole RAM once.
    /// </summary>
    public static MemorySearch StartWithoutSnapshot(SearchSize size) => new(size) { _fresh = true };

    /// <summary>True when only Value and Range can be used (no previous values yet).</summary>
    public bool NeedsValue => _fresh;

    /// <summary>Number of compare steps done after Begin.</summary>
    public int Steps { get; private set; }

    /// <summary>Starts a search with a snapshot of the whole searched RAM.</summary>
    public static MemorySearch Begin(SearchSize size, byte[] ram)
    {
        if (ram.Length != RamSize) throw new ArgumentException("The RAM snapshot has the wrong size.", nameof(ram));
        return new MemorySearch(size) { _snapshot = ram };
    }

    /// <summary>The RAM ranges (offset, length) that the next step must read.</summary>
    public List<(int Offset, int Length)> ReadPlan()
    {
        var plan = new List<(int, int)>();
        if (_snapshot is not null || _fresh)
        {
            plan.Add((0, RamSize));
            return plan;
        }
        int size = (int)Size;
        int i = 0;
        while (i < _offsets.Length)
        {
            int start = _offsets[i], end = start + size;
            while (++i < _offsets.Length && _offsets[i] - end <= MergeGap) end = _offsets[i] + size;
            plan.Add((start, end - start));
        }
        return plan;
    }

    /// <summary>Bytes the next step reads.</summary>
    public int ReadBytes => ReadPlan().Sum(r => r.Length);

    /// <summary>
    /// Keeps the possibilities that match. <paramref name="ram"/> holds at least the ranges of
    /// <see cref="ReadPlan"/>. <paramref name="a"/> / <paramref name="b"/>: the value (Value) or range (Range).
    /// </summary>
    public void Apply(SearchOp op, SparseRam ram, uint a = 0, uint b = 0)
    {
        int size = (int)Size;
        var keepOffsets = new List<int>();
        var keepValues = new List<uint>();
        var keepHistory = new List<List<uint>>();

        bool Match(uint prev, uint now) => op switch
        {
            SearchOp.Greater => now > prev,
            SearchOp.Less => now < prev,
            SearchOp.Equal => now == prev,
            SearchOp.Different => now != prev,
            SearchOp.Value => now == a,
            SearchOp.Range => now >= a && now <= b,
            _ => false,
        };

        if (_fresh && op is not (SearchOp.Value or SearchOp.Range))
            throw new InvalidOperationException("Without Begin the first step must be Value or Ranged.");

        if (_snapshot is not null || _fresh)
        {
            var snap = _snapshot;
            for (int o = 0; o < RamSize; o += size)
            {
                uint prev = snap is null ? 0 : Read(snap, o, size), now = ram.Read(o, size);
                if (!Match(prev, now)) continue;
                keepOffsets.Add(o);
                keepValues.Add(now);
            }
        }
        else
        {
            for (int i = 0; i < _offsets.Length; i++)
            {
                int o = _offsets[i];
                uint now = ram.Read(o, size);
                if (!Match(_values[i], now)) continue;
                keepOffsets.Add(o);
                keepValues.Add(now);
                if (_history is not null)
                {
                    var h = _history[i];
                    h.Add(_values[i]);
                    keepHistory.Add(h);
                }
            }
        }

        _snapshot = null;
        _fresh = false;
        _offsets = keepOffsets.ToArray();
        _values = keepValues.ToArray();
        _history = _history is not null ? keepHistory.ToArray()
            : _offsets.Length <= HistoryLimit ? _offsets.Select(_ => new List<uint>()).ToArray()
            : null;
        Steps++;
    }

    /// <summary>The first <paramref name="max"/> possibilities.</summary>
    public IEnumerable<SearchHit> Hits(int max)
    {
        if (_snapshot is not null || _fresh) yield break;
        for (int i = 0; i < _offsets.Length && i < max; i++)
            yield return new SearchHit(RamBase + (uint)_offsets[i], _values[i],
                _history is not null ? _history[i] : []);
    }

    private const string FileMagic = "GSSEARCH1";

    /// <summary>
    /// Writes the whole search state (gzip), so it can be resumed after the program closed.
    /// After Begin this includes the RAM snapshot (the slow part to read again).
    /// </summary>
    public void Save(Stream stream)
    {
        using var z = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true);
        using var w = new BinaryWriter(z);
        w.Write(FileMagic);
        w.Write((byte)Size);
        w.Write(Steps);
        w.Write(_fresh);
        w.Write(_snapshot is not null);
        if (_snapshot is not null) w.Write(_snapshot);
        w.Write(_offsets.Length);
        foreach (var o in _offsets) w.Write(o);
        foreach (var v in _values) w.Write(v);
        w.Write(_history is not null);
        if (_history is not null)
        {
            foreach (var h in _history)
            {
                w.Write(h.Count);
                foreach (var v in h) w.Write(v);
            }
        }
    }

    /// <summary>Reads a state written by <see cref="Save"/>.</summary>
    /// <exception cref="InvalidDataException">not a search file, or damaged</exception>
    public static MemorySearch Load(Stream stream)
    {
        try
        {
            using var z = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Decompress, leaveOpen: true);
            using var r = new BinaryReader(z);
            if (r.ReadString() != FileMagic) throw new InvalidDataException("Not a search file.");
            var size = (SearchSize)r.ReadByte();
            if (size is not (SearchSize.Byte or SearchSize.Word or SearchSize.Dword)) throw new InvalidDataException("Bad value size.");
            var s = new MemorySearch(size) { Steps = r.ReadInt32(), _fresh = r.ReadBoolean() };
            if (r.ReadBoolean())
            {
                s._snapshot = r.ReadBytes(RamSize);
                if (s._snapshot.Length != RamSize) throw new InvalidDataException("Snapshot cut short.");
            }
            int n = r.ReadInt32();
            if (n < 0 || n > RamSize) throw new InvalidDataException("Bad count.");
            s._offsets = new int[n];
            s._values = new uint[n];
            for (int i = 0; i < n; i++)
            {
                int o = r.ReadInt32();
                if (o < 0 || o > RamSize - (int)size || o % (int)size != 0 || (i > 0 && o <= s._offsets[i - 1]))
                    throw new InvalidDataException("Bad address list.");
                s._offsets[i] = o;
            }
            for (int i = 0; i < n; i++) s._values[i] = r.ReadUInt32();
            if (r.ReadBoolean())
            {
                s._history = new List<uint>[n];
                for (int i = 0; i < n; i++)
                {
                    int m = r.ReadInt32();
                    if (m < 0 || m > 100_000) throw new InvalidDataException("Bad history.");
                    var h = new List<uint>(m);
                    for (int k = 0; k < m; k++) h.Add(r.ReadUInt32());
                    s._history[i] = h;
                }
            }
            return s;
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException("Search file cut short.");
        }
    }

    private static uint Read(byte[] d, int o, int size) => size switch
    {
        1 => d[o],
        2 => (uint)(d[o] | d[o + 1] << 8),
        _ => (uint)(d[o] | d[o + 1] << 8 | d[o + 2] << 16 | d[o + 3] << 24),
    };

    /// <summary>
    /// GameShark code(s) that keep <paramref name="value"/> at <paramref name="address"/>
    /// (30aaaaaa 00dd = 8 bit, 80aaaaaa dddd = 16 bit; 32 bit as two 16-bit codes).
    /// </summary>
    public static List<CheatCode> CodesFor(uint address, uint value, SearchSize size)
    {
        uint a = address & 0x00FFFFFF;
        return size switch
        {
            SearchSize.Byte => [new CheatCode(0x30000000 | a, (ushort)(value & 0xFF))],
            SearchSize.Word => [new CheatCode(0x80000000 | a, (ushort)value)],
            _ => [new CheatCode(0x80000000 | a, (ushort)value), new CheatCode(0x80000000 | (a + 2), (ushort)(value >> 16))],
        };
    }
}

/// <summary>Parts of the PS1 RAM that were read, addressed by offset from <see cref="MemorySearch.RamBase"/>.</summary>
public sealed class SparseRam
{
    private readonly List<(int Offset, byte[] Data)> _parts = [];

    public void Add(int offset, byte[] data)
    {
        _parts.Add((offset, data));
        _parts.Sort((x, y) => x.Offset.CompareTo(y.Offset));
    }

    public uint Read(int offset, int size)
    {
        // last part that starts at or before offset
        int lo = 0, hi = _parts.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (_parts[mid].Offset <= offset) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        if (found < 0) throw new InvalidOperationException($"RAM offset {offset:X6}h was not read.");
        var (start, d) = _parts[found];
        int o = offset - start;
        if (o + size > d.Length) throw new InvalidOperationException($"RAM offset {offset:X6}h was not read.");
        return size switch
        {
            1 => d[o],
            2 => (uint)(d[o] | d[o + 1] << 8),
            _ => (uint)(d[o] | d[o + 1] << 8 | d[o + 2] << 16 | d[o + 3] << 24),
        };
    }
}
