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
public sealed partial class EseSortTable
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
}
