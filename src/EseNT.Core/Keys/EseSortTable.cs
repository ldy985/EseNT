using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;

namespace EseNT.Core.Keys;

/// <summary>
/// The Windows sorting weight table (<c>%SystemRoot%\Globalization\Sorting\SortDefault.nls</c>), supplied by the caller,
/// and a managed implementation of the sort-key algorithm of kernel32!SortGetSortKey (the worker behind LCMapStringEx with
/// LCMAP_SORTKEY for sort version 6.5). With it the reader builds the keys of Unicode text index segments
/// (<see cref="EseDatabase.MakeKey"/>) without calling Windows. Immutable after loading; safe for concurrent use.
/// </summary>
/// <remarks>
/// Layout and algorithm were recovered from kernel32.dll 10.0.26100 (SetupDefaultSortTables, GetDefaultSortTablesInfo,
/// GetSortTablesInfo, MakeSortNode, InitializeSortInfo, SortGetSortKey, SpecialCaseHandler2) and are checked against keys
/// produced by LCMapStringEx (verify\sortkey_oracle.py, EseNT.Cli sortkeytest). Not implemented, and refused with
/// <see cref="EseUnsupportedException"/>: SORT_DIGITSASNUMBERS.
/// </remarks>
public sealed class EseSortTable
{
    // kernel32 pXWDrop: the filler of each extra-weight run (runs 0, 2 and 3 hold case weight bits, run 1 a selector).
    private static readonly byte[] XwDrop =
    [
        (byte)(CaseWeights.ExtraBase | CaseWeights.Small),
        0x03,
        (byte)(CaseWeights.ExtraBase | CaseWeights.Kana),
        (byte)(CaseWeights.ExtraBase | CaseWeights.Width),
    ];


    private static readonly byte[] XwSeparator = [0xFF, 0x02, 0xFF, 0xFF];   // kernel32 pXWSeparator

    private readonly byte[] _data;
    private readonly int _weights;      // default weight table: 4 bytes per UTF-16 code unit
    private readonly int _expansions;   // 4 bytes each: two UTF-16 code units
    private readonly int _sortIds;      // 36 bytes each
    private readonly int _sortIdCount;
    private readonly int _compressionHeaders; // 24 bytes each
    private readonly int _compressionData;
    private readonly int _jamo;         // 8 bytes per conjoining jamo
    private readonly int _jamoCount;
    private readonly Dictionary<Guid, int> _sortIdOffsets = [];

    private EseSortTable(byte[] data)
    {
        _data = data;
        _weights = checked((int)U32(0));
        int info = checked((int)U32(12));
        Version = U32(info);
        _sortIdCount = checked((int)U32(info + 4));
        _sortIds = info + 8;
        int p = checked(_sortIds + (36 * _sortIdCount));
        int expansionCount = checked((int)U32(p));
        _expansions = p + 4;
        p = checked(_expansions + (4 * expansionCount));
        int compressionCount = checked((int)U32(p));
        _compressionHeaders = p + 4;
        _compressionData = checked(_compressionHeaders + (24 * compressionCount));
        // After the tables of the last compression header: a word table, then the jamo table (GetDefaultSortTablesInfo).
        p = _compressionData;
        if (compressionCount > 0)
        {
            int last = _compressionHeaders + (24 * (compressionCount - 1));
            int words = checked((int)U32(last) + (4 * U16(last + 8)) + (6 * (U16(last + 10) + U16(last + 12)))
                + (8 * (U16(last + 14) + U16(last + 16))) + (10 * (U16(last + 18) + U16(last + 20))));
            p = checked(_compressionData + (2 * words));
        }

        p = checked(p + 4 + (2 * U16(p)));
        _jamoCount = U16(p);
        _jamo = p + 4;
        for (int i = _sortIdCount - 1; i >= 0 && _sortIdCount <= 4096; i--)
        {
            _sortIdOffsets[new Guid(data.AsSpan(_sortIds + (36 * i), 16))] = _sortIds + (36 * i);
        }

        if (_sortIdCount is < 1 or > 4096 || _weights < 16 || (long)_weights + (4 * 0x10000) > data.Length || _compressionData > data.Length)
        {
            throw new InvalidDataException("not a sorting weight table (SortDefault.nls): header fields out of range");
        }
    }

    /// <summary>The table's NLS version (for example 0x00060502 for sort version 6.5.2).</summary>
    public uint Version { get; }

    /// <summary>The sort ids (GUIDs) the table defines; the first is the default sort, used by most locales.</summary>
    public IReadOnlyList<Guid> SortIds => [.. Enumerable.Range(0, _sortIdCount).Select(i => new Guid(_data.AsSpan(_sortIds + (36 * i), 16)))];

    /// <summary>The LCMapStringEx flags this implementation builds sort keys for (each checked against Windows).</summary>
    public const SortKeyFlags SupportedFlags = SortKeyFlags.IgnoreCase | SortKeyFlags.IgnoreNonSpace | SortKeyFlags.IgnoreSymbols
        | SortKeyFlags.LinguisticIgnoreCase | SortKeyFlags.LinguisticIgnoreDiacritic | SortKeyFlags.SortKey
        | SortKeyFlags.StringSort | SortKeyFlags.IgnoreKanaType | SortKeyFlags.IgnoreWidth | SortKeyFlags.LinguisticCasing;

    /// <summary>The sort id flags this implementation knows; a sort id with any other bit is refused.</summary>
    public const SortIdFlags KnownSortIdFlags = SortIdFlags.ThreeByteWeights | SortIdFlags.ReverseDiacritics
        | SortIdFlags.DoubleCompression | SortIdFlags.Untested40;

    /// <summary>The flags of a sort id of this table (<see cref="Guid.Empty"/>: the default sort).</summary>
    /// <exception cref="EseUnsupportedException">The table does not define the sort id.</exception>
    public SortIdFlags GetSortIdFlags(Guid sortId) => (SortIdFlags)U32(FindSortId(sortId) + 16);

    /// <summary>
    /// Why a sort key cannot be built for these flags and this sort id; null when it can. Refused: flags outside
    /// <see cref="SupportedFlags"/>, a sort id the table does not define, a sort id with properties this implementation
    /// does not know.
    /// </summary>
    public string? Obstacle(SortKeyFlags flags, Guid sortId)
    {
        if ((flags & ~SupportedFlags) != 0)
        {
            return $"sort key flags 0x{(uint)(flags & ~SupportedFlags):X} are not supported";
        }

        if (sortId != Guid.Empty && !_sortIdOffsets.ContainsKey(sortId))
        {
            return $"the sorting weight table does not define sort id {sortId}";
        }

        SortIdFlags idFlags = GetSortIdFlags(sortId);
        return (idFlags & ~KnownSortIdFlags) == 0 ? null : $"sort id {sortId} has flags 0x{(uint)idFlags:X} this implementation does not know";
    }

    /// <summary>Loads a table from a stream (read to its end).</summary>
    /// <exception cref="InvalidDataException">The data is not a sorting weight table.</exception>
    public static EseSortTable Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Load(copy.ToArray());
    }

    /// <summary>Loads a table from a file (for example <c>C:\Windows\Globalization\Sorting\SortDefault.nls</c>).</summary>
    /// <exception cref="InvalidDataException">The data is not a sorting weight table.</exception>
    public static EseSortTable Load(string path) => Load(File.ReadAllBytes(path));

    /// <summary>Loads a table from its bytes (the array is kept, not copied).</summary>
    /// <exception cref="InvalidDataException">The data is not a sorting weight table.</exception>
    public static EseSortTable Load(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        try
        {
            return new EseSortTable(data);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("not a sorting weight table (SortDefault.nls): truncated or malformed", ex);
        }
    }

    /// <summary>
    /// The sort key of <paramref name="text"/> (UTF-16 code units, not validated, as the engine passes them), terminator
    /// included: what LCMapStringEx(LCMAP_SORTKEY) returns for a locale with this sort id.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="flags">The LCMapStringEx flags (an index's LCMapFlags).</param>
    /// <param name="sortId">The sort id (an index's SortID); <see cref="Guid.Empty"/> selects the default sort.</param>
    /// <exception cref="EseUnsupportedException">An unknown sort id, an unsupported flag, or text this implementation refuses.</exception>
    /// <exception cref="InvalidDataException">The table is malformed where this text needs it.</exception>
    public byte[] GetSortKey(ReadOnlySpan<char> text, SortKeyFlags flags = SortKeyFlags.EseDefault, Guid sortId = default)
    {
        if (Obstacle(flags, sortId) is { } obstacle)
        {
            throw new EseUnsupportedException(obstacle);
        }

        try
        {
            var builder = new Builder(this, FindSortId(sortId), flags);
            return builder.Build(text);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("the sorting weight table is malformed", ex);
        }
    }

    /// <summary>True when the table defines <paramref name="sortId"/> (<see cref="Guid.Empty"/>: the default sort, always defined).</summary>
    public bool HasSortId(Guid sortId) => sortId == Guid.Empty || _sortIdOffsets.ContainsKey(sortId);

    private int FindSortId(Guid sortId)
    {
        if (sortId == Guid.Empty)
        {
            return _sortIds;
        }

        if (_sortIdOffsets.TryGetValue(sortId, out int offset))
        {
            return offset;
        }

        throw new EseUnsupportedException($"the sorting weight table does not define sort id {sortId}");
    }

    private ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(offset, 2));

    private uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset, 4));

    /// <summary>One weight entry: Alphanumeric weight, Script member, Diacritic weight, Case weight (bytes 0..3).</summary>
    private readonly record struct Weight(byte Aw, byte Sm, byte Dw, CaseWeights Cw)
    {
        public ushort Unicode => (ushort)(Aw | (Sm << 8));

        /// <summary>Bytes 2..3 as a word: the expansion index of an expansion entry.</summary>
        public ushort Extra => (ushort)(Dw | ((byte)Cw << 8));

        public uint Bits => (uint)(Aw | (Sm << 8) | (Dw << 16) | ((byte)Cw << 24));
    }

    /// <summary>State of one SortGetSortKey call.</summary>
    private ref struct Builder
    {
        // kernel32 carries newer variants of four details behind feature switches that are off (Feature_FixBug32498229:
        // expansions whose parts are special characters; 32772476: saturating nonspacing sums; 32772516 and 32793759:
        // diacritics of Far East special characters). The keys LCMapStringEx produces (Windows 10.0.26200, NLS 6.5.2)
        // follow the older variants; only those are implemented. A build with a switch on would give other keys.

        private readonly EseSortTable _t;
        private readonly SortKeyFlags _flags;
        private readonly int _exceptions;        // offset of the 256-entry page table of this sort id, or 0
        private readonly SortIdFlags _sortFlags;
        private readonly int _compression;       // offset of this sort id's compression header, or 0
        private readonly CaseWeights _caseMask;       // the case weight bits the caller's flags keep
        private readonly bool _ignoreDiacritic;
        private readonly bool _ignoreCase;
        private readonly List<byte> _uw = [];
        private readonly List<byte> _dw = [];
        private readonly List<byte> _cw = [];
        private readonly List<byte>[] _xw = [[], [], [], []];
        private readonly List<byte> _sw = [];
        private ReadOnlySpan<char> _s;
        private int _i;

        public Builder(EseSortTable table, int sortIdEntry, SortKeyFlags flags)
        {
            _t = table;
            _flags = flags;
            _sortFlags = (SortIdFlags)table.U32(sortIdEntry + 16);
            uint compression = table.U32(sortIdEntry + 20);
            _compression = compression == 0xFFFFFFFF ? 0 : checked(table._compressionHeaders + (24 * (int)compression));
            uint first = table.U32(sortIdEntry + 24), second = table.U32(sortIdEntry + 28);
            // Two page tables: the second (Turkic sorts only) applies with NORM_LINGUISTIC_CASING (MakeSortNode, InitializeSortInfo; order checked against LCMapStringEx).
            uint pages = flags.HasFlag(SortKeyFlags.LinguisticCasing) && second != 0 ? second : first;
            _exceptions = pages == 0 ? 0 : checked(table._weights + (4 * (int)pages));
            // InitializeSortInfo: each of the three flags clears its bits of the case weight (0xE7, 0xDF, 0xFE and their products).
            _caseMask = CaseWeights.All
                & (flags.HasFlag(SortKeyFlags.IgnoreCase) ? ~CaseWeights.Case : CaseWeights.All)
                & (flags.HasFlag(SortKeyFlags.IgnoreKanaType) ? ~CaseWeights.Kana : CaseWeights.All)
                & (flags.HasFlag(SortKeyFlags.IgnoreWidth) ? ~CaseWeights.Width : CaseWeights.All);
            _ignoreDiacritic = flags.HasFlag(SortKeyFlags.LinguisticIgnoreDiacritic);
            _ignoreCase = flags.HasFlag(SortKeyFlags.LinguisticIgnoreCase);
        }

        private readonly Weight Lookup(int unit)
        {
            int index = _exceptions == 0 ? unit : checked((int)_t.U32(_exceptions + (4 * (unit >> 8))) + (unit & 0xFF));
            ReadOnlySpan<byte> w = _t._data.AsSpan(checked(_t._weights + (4 * index)), 4);
            return new Weight(w[0], w[1], w[2], (CaseWeights)w[3]);
        }

        private static bool IsLinguisticScript(byte sm) => sm <= 0x14 || sm == 41;

        private readonly bool ThreeByteScript(byte sm) => sm is >= 0xA9 and <= 0xAF || (_sortFlags.HasFlag(SortIdFlags.ThreeByteWeights) && sm is >= 0xC0 and <= 0xF9);

        private readonly byte Diacritic(Weight w) => _ignoreDiacritic && IsLinguisticScript(w.Sm) ? (byte)2 : w.Dw;

        private readonly byte Case(Weight w) => (byte)(_caseMask & (_ignoreCase && IsLinguisticScript(w.Sm) ? CaseWeights.Small : w.Cw & CaseWeights.Weight));

        public byte[] Build(ReadOnlySpan<char> text)
        {
            _s = text;
            for (_i = 0; _i < _s.Length; _i++)
            {
                Weight w = Lookup(_s[_i]);
                if (w.Sm > 12)
                {
                    bool doubled = false;
                    if (_compression != 0 && (w.Cw.HasFlag(CaseWeights.Contraction3) || w.Cw.HasFlag(CaseWeights.Contraction5)))
                    {
                        Compress(ref w, ref doubled);
                    }

                    EmitMain(w);
                    if (doubled)
                    {
                        _uw.Add(w.Sm);
                        _uw.Add(w.Aw);
                        _dw.Add(Diacritic(w));
                        _cw.Add(Case(w));
                    }
                }
                else
                {
                    Special(w);
                }
            }

            return Assemble();
        }

        /// <summary>Unicode, diacritic and case weights of an ordinary character.</summary>
        private readonly void EmitMain(Weight w)
        {
            _uw.Add(w.Sm);
            _uw.Add(w.Aw);
            if (ThreeByteScript(w.Sm))
            {
                _uw.Add(w.Dw);
            }
            else
            {
                _dw.Add(Diacritic(w));
            }

            _cw.Add(Case(w));
        }

        /// <summary>Weights of one character of an expansion (two-byte unicode weight always).</summary>
        private readonly void EmitPlain(Weight w)
        {
            _uw.Add(w.Sm);
            _uw.Add(w.Aw);
            _dw.Add(Diacritic(w));
            _cw.Add(Case(w));
        }

        /// <summary>
        /// Compression (contraction): the two top bits of the case weight say how long a sequence starting here may be
        /// (0x40: 2-3, 0x80: 2-5, 0xC0: 2-8 units); the longest match in this sort id's tables replaces the weight.
        /// </summary>
        private void Compress(ref Weight w, ref bool doubled)
        {
            int header = _compression;
            int min = _t.U16(header + 4), max = _t.U16(header + 6);
            int run = 0;
            while (run < 9 && _i + run < _s.Length && _s[_i + run] >= min && _s[_i + run] <= max)
            {
                run++;
            }

            int longest = (w.Cw & CaseWeights.ContractionClass) switch { CaseWeights.ContractionClass => 8, CaseWeights.Contraction5 => 5, _ => 3 };
            ReadOnlySpan<int> entryWords = [0, 0, 4, 6, 6, 8, 8, 10, 10];
            int table = checked(_t._compressionData + (2 * (int)_t.U32(header)));
            Span<int> start = stackalloc int[9];
            for (int n = 2; n <= 8; n++)
            {
                start[n] = table;
                table = checked(table + (2 * entryWords[n] * _t.U16(header + 4 + (2 * n))));
            }

            for (int n = longest; n >= 2; n--)
            {
                int count = _t.U16(header + 4 + (2 * n));
                if (count == 0 || run < n)
                {
                    continue;
                }

                // Double compression: a doubled first unit ("ddz") matches from the second unit and the weight is emitted twice.
                int skip = 0;
                if (_sortFlags.HasFlag(SortIdFlags.DoubleCompression) && _i + n < _s.Length
                    && ((Lookup(_s[_i]).Bits ^ Lookup(_s[_i + 1]).Bits) & ~((uint)CaseWeights.Case << 24)) == 0)
                {
                    skip = 1;
                }

                int size = 2 * entryWords[n];
                int lo = 0, hi = count - 1;
                while (lo <= hi)
                {
                    int mid = (lo + hi) / 2;
                    int entry = start[n] + (size * mid);
                    int cmp = 0;
                    for (int k = 0; k < n && cmp == 0; k++)
                    {
                        cmp = _s[_i + skip + k] - _t.U16(entry + (2 * k));
                    }

                    if (cmp == 0)
                    {
                        ReadOnlySpan<byte> b = _t._data.AsSpan(entry + size - 4, 4);
                        w = new Weight(b[0], b[1], b[2], (CaseWeights)b[3]);
                        doubled = skip != 0;
                        _i += skip + n - 1;
                        return;
                    }

                    if (cmp > 0)
                    {
                        lo = mid + 1;
                    }
                    else
                    {
                        hi = mid - 1;
                    }
                }
            }
        }

        /// <summary>Script members 0..12 (kernel32 SpecialCaseHandler2).</summary>
        private void Special(Weight w)
        {
            while (true)
            {
                switch (w.Sm)
                {
                    case 0: // unsortable; a variation selector supplement pair (DB40 DD00..DDEF) is skipped whole
                        if (_s[_i] == 0xDB40 && _i + 1 < _s.Length && _s[_i + 1] is >= (char)0xDD00 and <= (char)0xDDEF)
                        {
                            _i++;
                        }

                        return;

                    case 1: // nonspacing mark: its diacritic weight is added to the previous character's
                    {
                        byte dw = Diacritic(w);
                        if (_dw.Count == 0)
                        {
                            _dw.Add(dw);
                        }
                        else
                        {
                            _dw[^1] = unchecked((byte)(_dw[^1] + dw)); // the sum wraps (no saturation)
                        }

                        return;
                    }

                    case 2: // expansion: two characters, the second possibly another expansion
                    {
                        Weight current = w;
                        int links = 0;
                        do
                        {
                            if (++links > 64)
                            {
                                throw new InvalidDataException("the sorting weight table has an endless chain of expansions");
                            }

                            int e = checked(_t._expansions + (4 * current.Extra));
                            // No check against the table's entry count: Windows has none, and the Croatian sort has entries
                            // (U+01F1..01F3) whose index carries compression bits and so reads past the table.
                            EmitPlain(Lookup(_t.U16(e)));
                            current = Lookup(_t.U16(e + 2));
                        }
                        while (current.Sm == 2);
                        EmitPlain(current);
                        return;
                    }

                    case 3:
                        FarEastSpecial(w);
                        return;

                    case 4: // conjoining jamo: up to three are composed into one syllable weight
                    {
                        Span<byte> extra = stackalloc byte[3];
                        int used = OldHangul(out ushort unicode, extra);
                        if (used > 0)
                        {
                            _uw.Add((byte)(unicode >> 8));
                            _uw.Add(unchecked((byte)unicode));
                            foreach (byte b in extra)
                            {
                                _uw.Add(0xFF);
                                _uw.Add(b);
                            }

                            _dw.Add(2);
                            _cw.Add(2);
                            _i += used - 1;
                        }
                        else
                        {
                            _uw.Add(w.Aw);
                            _uw.Add(w.Dw);
                            _dw.Add(2);
                            _cw.Add((byte)(w.Cw & CaseWeights.Weight));
                        }

                        return;
                    }

                    case 5:
                        _uw.Add(0xFD);
                        _uw.Add(0xFF);
                        _uw.Add(w.Aw);
                        _uw.Add(w.Dw);
                        _dw.Add(2);
                        _cw.Add(2);
                        return;

                    case 6 when !_flags.HasFlag(SortKeyFlags.StringSort): // special weight: position and weight go to the last section
                    {
                        int position = unchecked((ushort)~(_uw.Count >> 1));
                        if (position <= 1)
                        {
                            position = 2;
                        }

                        _sw.Add((byte)(position >> 8));
                        _sw.Add(unchecked((byte)position));
                        int word = (w.Aw << 8) + ((8 * Diacritic(w)) | Case(w));
                        _sw.Add(unchecked((byte)(word >> 8)));
                        _sw.Add(unchecked((byte)word));
                        return;
                    }

                    default: // 6 with StringSort, 7..12: symbols and punctuation
                        if (!_flags.HasFlag(SortKeyFlags.IgnoreSymbols))
                        {
                            _uw.Add(w.Sm);
                            _uw.Add(w.Aw);
                            _dw.Add(w.Dw);
                            _cw.Add((byte)(_caseMask & w.Cw & CaseWeights.Weight));
                        }

                        return;
                }
            }
        }

        private readonly ReadOnlySpan<byte> Jamo(int unit)
        {
            // kernel32 GetJamoIndex: 1100..11FF, then A960..A97C, D7B0..D7C6, D7CB..D7FB
            int index = unit - 0x1100;
            if (unchecked((uint)index) > 0xFF)
            {
                index = unchecked((uint)(unit - 0xA960)) <= 0x1C ? unit - 0xA860 : unchecked((uint)(unit - 0xD7B0)) <= 0x16 ? unit - 54931 : unit - 54935;
            }

            if (index < 0 || index >= _t._jamoCount)
            {
                throw new InvalidDataException("the sorting weight table has no entry for a conjoining jamo");
            }

            return _t._data.AsSpan(_t._jamo + (8 * index), 8);
        }

        /// <summary>
        /// kernel32 MapOldHangulSortKey: composes a leading consonant, a vowel and a trailing consonant (fillers where one is
        /// missing) starting at the current unit. Returns the units used (0: not a jamo sequence), the unicode weight of the
        /// syllable and three extra weights.
        /// </summary>
        private readonly int OldHangul(out ushort unicode, Span<byte> extra)
        {
            unicode = 0;
            int limit = _i;
            while (limit < _s.Length && limit - _i < 3 && _s[limit] != 0)
            {
                limit++;
            }

            if (limit == _i)
            {
                return 0;
            }

            static bool Leading(int c) => unchecked((uint)(c - 0x1100)) <= 0x5F || unchecked((uint)(c - 0xA960)) <= 0x1C;
            static bool Vowel(int c) => unchecked((uint)(c - 0x1160)) <= 0x47 || unchecked((uint)(c - 0xD7B0)) <= 0x16;
            static bool Trailing(int c) => unchecked((uint)(c - 0x11A8)) <= 0x57 || unchecked((uint)(c - 0xD7CB)) <= 0x30;

            int flags = 0, l = 0, v = 0, t = 0;
            byte extraL = 0, extraV = 0, extraT = 0;
            void Update(ReadOnlySpan<byte> e, ref byte own)
            {
                flags |= e[0];
                l = Math.Max(l, (sbyte)e[1]);
                v = Math.Max(v, (sbyte)e[2]);
                t = Math.Max(t, (sbyte)e[3]);
                own = Math.Max(own, e[4]);
            }

            int c = _s[_i];
            int next = _i;
            bool fill = false;
            if (Leading(c))
            {
                next = _i + 1;
                fill = c == 0x115F;
            }
            else if (Vowel(c) || Trailing(c))
            {
                c = 0x115F; // no leading consonant: the filler stands in and nothing is consumed
                fill = true;
            }
            else
            {
                return 0;
            }

            Update(Jamo(c), ref extraL);
            int vowel = 0x1160;
            if (next < limit && Vowel(_s[next]))
            {
                vowel = _s[next++];
            }

            fill |= vowel == 0x1160;
            Update(Jamo(vowel), ref extraV);
            if (next < limit && Trailing(_s[next]))
            {
                Update(Jamo(_s[next++]), ref extraT);
            }

            if (flags == 0)
            {
                // Only modern jamo: the first unit alone, with a vowel filler.
                l = v = t = 0;
                extraL = extraV = extraT = 0;
                Update(Jamo(_s[_i]), ref extraL);
                next = _i + 1;
                Update(Jamo(0x1160), ref extraV);
                fill = true;
            }

            int syllable = unchecked((ushort)((((l * 21) + v) * 28) + t + 0xAC00));
            if (fill)
            {
                syllable = unchecked((ushort)(syllable - 1));
                if (syllable < 0xAC00)
                {
                    syllable = 0x3260;
                }

                extraL = unchecked((byte)(extraL + 0x80));
            }

            unicode = Lookup(syllable).Unicode;
            extra[0] = Math.Max(extraL, (byte)2);
            extra[1] = Math.Max(extraV, (byte)2);
            extra[2] = Math.Max(extraT, (byte)2);
            return next - _i;
        }

        /// <summary>Script member 3: Far East special characters (repeat and prolonged-sound marks) that take the previous character's weight.</summary>
        private readonly void FarEastSpecial(Weight w)
        {
            int wch = 0xFFFF;
            CaseWeights own = (_caseMask & w.Cw) | CaseWeights.ExtraBase;
            if (w.Aw > 1)
            {
                wch = w.Aw | 0x2200;
                _xw[0].Add((byte)((_caseMask & w.Cw & CaseWeights.Small) | CaseWeights.ExtraBase));
                _xw[1].Add(3);
                _xw[2].Add((byte)(own & (CaseWeights.ExtraBase | CaseWeights.Kana)));
                _xw[3].Add((byte)(own & (CaseWeights.ExtraBase | CaseWeights.Width)));
            }
            else
            {
                for (int p = _i - 1; p >= 0; p--)
                {
                    Weight prev = Lookup(_s[p]);
                    if (prev.Sm < 3)
                    {
                        if (prev.Sm == 2)
                        {
                            break;
                        }

                        continue;
                    }

                    if (prev.Sm != 3)
                    {
                        wch = prev.Unicode;
                        break;
                    }

                    if (prev.Aw <= 1)
                    {
                        continue;
                    }

                    wch = prev.Aw | 0x2200;
                    CaseWeights t = (_caseMask & prev.Cw) | CaseWeights.ExtraBase;
                    _xw[0].Add((byte)(t & (CaseWeights.ExtraBase | CaseWeights.Small)));
                    _xw[2].Add((byte)(t & (CaseWeights.ExtraBase | CaseWeights.Kana)));
                    if (w.Aw == 0)
                    {
                        _xw[1].Add(4);
                        _xw[3].Add((byte)(t & (CaseWeights.ExtraBase | CaseWeights.Width)));
                    }
                    else
                    {
                        _xw[1].Add(5);
                        wch &= 0xFF87;
                        _xw[3].Add((byte)(own & (CaseWeights.ExtraBase | CaseWeights.Width)));
                    }

                    break;
                }
            }

            byte dw = _ignoreDiacritic && IsLinguisticScript(w.Sm) ? (byte)2 : w.Dw;
            _uw.Add(unchecked((byte)(wch >> 8)));
            _uw.Add(unchecked((byte)wch));
            if (ThreeByteScript(unchecked((byte)(wch >> 8))))
            {
                _uw.Add(_i == 0 ? (byte)0 : Lookup(_s[_i - 1]).Dw);
            }

            if (wch == 0xFFFF)
            {
                return;
            }

            _dw.Add(dw);

            _cw.Add(2);
        }

        private readonly byte[] Assemble()
        {
            var key = new List<byte>(_uw.Count + _dw.Count + _cw.Count + _sw.Count + 8);
            key.AddRange(_uw);
            key.Add(1);
            if (!_flags.HasFlag(SortKeyFlags.IgnoreNonSpace))
            {
                if (_sortFlags.HasFlag(SortIdFlags.ReverseDiacritics))
                {
                    // Reverse diacritics (French): leading minimal weights dropped, the rest written back to front.
                    int first = 0;
                    while (first < _dw.Count && _dw[first] <= 2)
                    {
                        first++;
                    }

                    for (int k = _dw.Count - 1; k >= first; k--)
                    {
                        key.Add(_dw[k]);
                    }
                }
                else
                {
                    AddTrimmed(key, _dw);
                }
            }

            key.Add(1);
            if (!_flags.HasFlag(SortKeyFlags.IgnoreCase | SortKeyFlags.IgnoreWidth))
            {
                AddTrimmed(key, _cw);
            }

            key.Add(1);
            if (_xw[0].Count > 0)
            {
                int from = 0;
                if (_flags.HasFlag(SortKeyFlags.IgnoreNonSpace))
                {
                    key.Add(0xFF);
                    key.Add(0x02);
                    from = 2;
                }

                for (int k = from; k < 4; k++)
                {
                    int end = _xw[k].Count;
                    while (end > 0 && _xw[k][end - 1] == XwDrop[k])
                    {
                        end--;
                    }

                    key.AddRange(_xw[k].GetRange(0, end));
                    key.Add(XwSeparator[k]);
                }
            }

            key.Add(1);
            if (!_flags.HasFlag(SortKeyFlags.IgnoreSymbols))
            {
                key.AddRange(_sw);
            }

            key.Add(0);
            return [.. key];
        }

        /// <summary>Appends weights without the trailing minimal ones (values up to 2).</summary>
        private static void AddTrimmed(List<byte> key, List<byte> weights)
        {
            int end = weights.Count;
            while (end > 0 && weights[end - 1] <= 2)
            {
                end--;
            }

            key.AddRange(weights.GetRange(0, end));
        }
    }
}