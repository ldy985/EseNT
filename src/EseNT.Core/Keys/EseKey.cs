using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Schema;
using EseNT.Core.Sorting;
using EseNT.Core.Values;

namespace EseNT.Core.Keys;

/// <summary>
/// Builds normalized index keys from typed values (keys.md 4.1), for <see cref="EseDatabase.TryFindRow"/>,
/// <see cref="EseReadOptions.StartKey"/> and <see cref="EseReadOptions.KeyPrefix"/>.
/// </summary>
public static class EseKey
{
    private const byte PrefixNull = 0x00;        // bPrefixNull, fldnorm.cxx:8
    private const byte PrefixZeroLength = 0x40;  // bPrefixZeroLength, fldnorm.cxx:9
    private const byte PrefixNullHigh = 0xC0;    // bPrefixNullHigh, fldnorm.cxx:10
    private const byte PrefixData = 0x7F;        // bPrefixData, fldnorm.cxx:11
    private const int BinaryChunk = 8;           // cbFLDBinaryChunk, rec.hxx:981
    private const ushort KeyMostOld = 255;       // JET_cbKeyMost_OLD

    // Without the default best-fit fallback, which turns a character that is not in the code page into a similar one.
    private static readonly Encoding? Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    /// <summary>
    /// Normalizes <paramref name="values"/> into a key of <paramref name="index"/>: one value per index segment, in segment
    /// order. Fewer values than segments give a key prefix (exact for whole leading segments, keys.md 4.3). A value has the
    /// type the reader returns for the column (or one convertible to it); null is a NULL segment.
    /// </summary>
    /// <remarks>
    /// The result is cut at the index's KeyMost / VarSegMac as the engine does; a key of length KeyMost may stand for several
    /// values. Not supported: tuple indexes, and - without a sorting weight table - non-empty Unicode text segments (use the
    /// overload that takes an <see cref="NlsSortTable"/>, or <see cref="EseDatabase.MakeKey"/>). For those, walk the index
    /// (<see cref="EseDatabase.ReadIndex"/>) or scan the rows.
    /// </remarks>
    /// <exception cref="ArgumentException">No value, too many values, or a value that does not fit its column type.</exception>
    /// <exception cref="EseUnsupportedException">A segment this builder cannot normalize (see remarks).</exception>
    public static byte[] Make(TableDef table, IndexDef index, params ReadOnlySpan<object?> values) => Make(null, table, index, values);

    /// <summary>
    /// Make with a sorting weight table: Unicode text segments get the Windows sort key of the index's locale and flags
    /// (keys.md 2.4), built in managed code from <paramref name="sortTable"/>. Refused when the table's NLS version or sort
    /// ids do not match what the index was built with, because the keys would then not be the engine's.
    /// </summary>
    /// <exception cref="ArgumentException">No value, too many values, or a value that does not fit its column type.</exception>
    /// <exception cref="EseUnsupportedException">A segment this builder cannot normalize.</exception>
    public static byte[] Make(NlsSortTable? sortTable, TableDef table, IndexDef index, params ReadOnlySpan<object?> values)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(index);
        if (values.Length == 0)
        {
            // A literal null argument binds as an empty list, and an empty key would match every row.
            throw new ArgumentException("at least one value is needed; for a single NULL value pass (object?)null", nameof(values));
        }

        if (values.Length > index.Segments.Count)
        {
            throw new ArgumentException($"index {index.Name} has {index.Segments.Count} key segments; {values.Length} values given", nameof(values));
        }

        if (index.HasTuples)
        {
            throw new EseUnsupportedException($"index {index.Name} is a tuple index; building its keys is not supported");
        }

        // The engine builds an entry's key from the first cbDataMost bytes of each value, starting at KeyMost and doubling
        // while a text segment used all of them without filling its space (ErrRECIRetrieveKey, fldnorm.cxx:875-928). Only
        // Unicode sort keys depend on it: the key of a prefix is not a prefix of the key of the whole text.
        int keyMost = index.KeyMost;
        object?[]? loaded = null;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] is EseLongValue lv)
            {
                loaded ??= values.ToArray();
                loaded[i] = lv.GetValue(); // read once, not once per pass
            }
        }

        if (loaded is not null)
        {
            values = loaded;
        }

        for (int dataMost = keyMost; ; dataMost = checked(dataMost * 2))
        {
            bool needMoreData = false;
            byte[] key = Build(sortTable, table, index, values, dataMost, ref needMoreData);
            if (!needMoreData)
            {
                return key;
            }
        }
    }

    private static byte[] Build(NlsSortTable? sortTable, TableDef table, IndexDef index, ReadOnlySpan<object?> values, int dataMost, ref bool needMoreData)
    {
        int keyMost = index.KeyMost;
        int capVar = index.VarSegMac < keyMost ? index.VarSegMac : int.MaxValue;
        var key = new List<byte>(Math.Min(keyMost, 64));
        for (int s = 0; s < values.Length && key.Count < keyMost; s++)
        {
            IndexSegment segment = index.Segments[s];
            if (!table.TryGetColumn(segment.ColumnId, out ColumnDef? column))
            {
                throw new EseCorruptException($"index {index.Name} segment {s}: column id {segment.ColumnId} is not a column of table {table.Name}");
            }

            int cap = Math.Min(keyMost - key.Count, capVar);
            byte[] seg;
            try
            {
                seg = Segment(index, column, values[s], cap, sortTable, dataMost, ref needMoreData);
            }
            catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
            {
                throw new ArgumentException($"value {s} ({values[s]?.GetType().Name}) does not fit column {column.Name} ({column.Coltyp}): {ex.Message}", nameof(values), ex);
            }

            if (seg.Length > cap)
            {
                seg = seg[..cap];
            }

            if (!segment.Ascending)
            {
                for (int i = 0; i < seg.Length; i++)
                {
                    seg[i] ^= 0xFF;
                }
            }

            key.AddRange(seg);
        }

        return [.. key];
    }

    /// <summary>
    /// True when Make can normalize every segment of <paramref name="index"/> for any value. Unicode text segments need
    /// <paramref name="sortTable"/>, of the index's NLS version and with its sort id.
    /// </summary>
    public static bool CanMake(TableDef table, IndexDef index, NlsSortTable? sortTable = null) => Obstacle(table, index, sortTable) is null;

    private static bool IsText(ColumnDef c) => c.Coltyp is JetColtyp.Text or JetColtyp.LongText;

    /// <summary>The sort that builds the Unicode text keys of <paramref name="index"/>; false, with the reason, when they cannot be built.</summary>
    private static bool TryGetSort(IndexDef index, NlsSortTable? sortTable, [NotNullWhen(true)] out NlsSort? sort, [NotNullWhen(false)] out string? obstacle)
    {
        sort = null;
        obstacle = null;
        if (sortTable is null)
        {
            obstacle = "Unicode text keys are Windows sort keys and need the sorting weight table (SortDefault.nls): set EseContext.SortTable " +
                       "or EseDatabase.SortTable, or walk the index or scan the rows instead";
        }
        else if (!index.LCMapFlags.HasFlag(SortKeyFlags.SortKey))
        {
            obstacle = $"its LCMapFlags 0x{(uint)index.LCMapFlags:X} do not ask for a sort key";
        }
        else if (index.NlsVersion == 0 || index.SortId == Guid.Empty)
        {
            obstacle = "the catalog does not record the NLS version and sort id it was built with";
        }
        else if (index.NlsVersion != sortTable.Version)
        {
            // The engine treats an index as built with another sort unless the versions are equal (FNORMNLSVersionEquals,
            // os/norm.cxx:615-653; its exceptions are pairs of versions older than any table this code was checked with).
            obstacle = $"it was built with NLS version 0x{index.NlsVersion:X8}; the sorting weight table supplied is version 0x{sortTable.Version:X8}";
        }
        else if (!sortTable.TryGetSort(index.SortId, out sort))
        {
            obstacle = $"the sorting weight table does not define sort id {index.SortId}";
        }
        else if (!sort.IsSupported(index.LCMapFlags))
        {
            obstacle = $"sort {sort} cannot build sort keys with its LCMapFlags 0x{(uint)index.LCMapFlags:X}";
        }

        return obstacle is null;
    }

    /// <summary>
    /// Why Make cannot build keys of <paramref name="index"/> (a tuple index, a Unicode text segment without a usable
    /// sorting weight table); null when it can.
    /// </summary>
    public static string? Obstacle(TableDef table, IndexDef index, NlsSortTable? sortTable = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(index);
        if (index.HasTuples)
        {
            return "it is a tuple index";
        }

        foreach (IndexSegment segment in index.Segments)
        {
            if (!table.TryGetColumn(segment.ColumnId, out ColumnDef? c))
            {
                return "a key column is not a column of the table";
            }

            if (IsText(c) && c.CodePage == CodePage.Unicode && !TryGetSort(index, sortTable, out _, out string? obstacle))
            {
                return obstacle;
            }
        }

        return null;
    }

    private static byte[] Segment(IndexDef index, ColumnDef c, object? value, int cap, NlsSortTable? sortTable, int dataMost, ref bool needMoreData)
    {
        if (value is EseLongValue lv)
        {
            value = lv.GetValue();
        }

        if (value is null)
        {
            return [index.Fidb.HasFlag(IdbFlags.SortNullsHigh) ? PrefixNullHigh : PrefixNull];
        }

        if (value is object?[])
        {
            throw new ArgumentException($"column {c.Name}: a multi-valued column takes one instance per key, not the array of instances");
        }

        if (FixedSegment(c, value, index.FIdx.HasFlag(IdxFlags.DotNetGuid)) is { } fixedSegment)
        {
            return fixedSegment;
        }

        switch (c.Coltyp)
        {
            case JetColtyp.Binary:
            case JetColtyp.LongBinary:
            {
                byte[] bytes = value as byte[] ?? throw new InvalidCastException("a byte[] is expected");
                if (bytes.Length == 0)
                {
                    return [PrefixZeroLength];
                }

                // Fixed binary: raw bytes, no chunks (fldnorm.cxx:243-300, fFixedField).
                return c.IsFixed ? [PrefixData, .. bytes] : BinarySegment(bytes, cap);
            }

            case JetColtyp.Text:
            case JetColtyp.LongText:
                return TextSegment(index, c, value, cap, sortTable, dataMost, ref needMoreData);
            default:
                throw new EseUnsupportedException($"column {c.Name}: coltyp {c.Coltyp} cannot be part of a key");
        }
    }

    /// <summary>The key segment of a value of a fixed-size column type; null for text and binary columns.</summary>
    private static byte[]? FixedSegment(ColumnDef c, object value, bool dotNetGuid)
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        switch (c.Coltyp)
        {
            case JetColtyp.Bit:
                return [PrefixData, Convert.ToBoolean(value, inv) ? (byte)0xFF : (byte)0x00];
            case JetColtyp.UnsignedByte:
                return [PrefixData, Convert.ToByte(value, inv)];
            case JetColtyp.Short:
                return Fixed16(unchecked((ushort)(Convert.ToInt16(value, inv) ^ 0x8000)));
            case JetColtyp.UnsignedShort:
                return Fixed16(Convert.ToUInt16(value, inv));
            case JetColtyp.Long:
                return Fixed32(unchecked((uint)Convert.ToInt32(value, inv)) ^ 0x80000000u);
            case JetColtyp.UnsignedLong:
                return Fixed32(Convert.ToUInt32(value, inv));
            case JetColtyp.Currency:
            case JetColtyp.LongLong:
                return Fixed64(unchecked((ulong)Convert.ToInt64(value, inv)) ^ 0x8000000000000000UL);
            case JetColtyp.UnsignedLongLong:
                return Fixed64(Convert.ToUInt64(value, inv));
            case JetColtyp.IEEESingle:
            {
                // Sign set: all bits inverted; else the sign bit set (fldnorm.cxx:592-612).
                uint bits = BitConverter.SingleToUInt32Bits(Convert.ToSingle(value, inv));
                return Fixed32((bits & 0x80000000u) != 0 ? ~bits : bits ^ 0x80000000u);
            }

            case JetColtyp.IEEEDouble:
                return Fixed64(DoubleBody(BitConverter.DoubleToUInt64Bits(Convert.ToDouble(value, inv))));
            case JetColtyp.DateTime:
                return Fixed64(DoubleBody(value switch
                {
                    EseDateTime d => d.Bits,
                    DateTime d => BitConverter.DoubleToUInt64Bits(d.ToOADate()),
                    _ => BitConverter.DoubleToUInt64Bits(Convert.ToDouble(value, inv)),
                }));
            case JetColtyp.Guid:
                return GuidSegment(value is Guid g ? g : Guid.Parse(Convert.ToString(value, inv)!), dotNetGuid);
            default:
                return null;
        }
    }

    /// <summary>
    /// A value of a column as bytes that are equal exactly when the stored values are: the ascending key segment of a
    /// fixed-size type (the conversions <c>Make</c> does), the bytes of text and binary.
    /// </summary>
    /// <exception cref="ArgumentException">The value cannot be a value of the column.</exception>
    internal static byte[] ExactForm(ColumnDef c, object value)
    {
        if (value is EseLongValue lv)
        {
            value = lv.GetValue() ?? throw new ArgumentException($"column {c.Name}: the long value is NULL");
        }

        try
        {
            return c.Coltyp switch
            {
                JetColtyp.Binary or JetColtyp.LongBinary => value as byte[] ?? throw new InvalidCastException("a byte[] is expected"),
                JetColtyp.Text or JetColtyp.LongText => TextSource(c, value),
                _ => FixedSegment(c, value, dotNetGuid: false) ?? throw new EseUnsupportedException($"column {c.Name}: values of coltyp {c.Coltyp} cannot be compared"),
            };
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            throw new ArgumentException($"value ({value.GetType().Name}) does not fit column {c.Name} ({c.Coltyp}): {ex.Message}", nameof(value), ex);
        }
    }

    /// <summary>
    /// The stored bytes of a text value. A string that the column's code page cannot hold is refused: no row can have it.
    /// Text of a code page other than 1200, 1252 and 0 (which the engine takes as 1252) is read as <see cref="EseRawText"/>,
    /// so only that is accepted for it.
    /// </summary>
    private static byte[] TextSource(ColumnDef c, object value) => value switch
    {
        EseRawText raw => raw.Bytes,
        string s when c.CodePage == CodePage.Unicode => System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.AsSpan()).ToArray(), // code units as they are
        string s when c.CodePage is CodePage.English or CodePage.None => Encode1252(s),
        string => throw new InvalidCastException($"text of code page {(ushort)c.CodePage} is compared by its bytes ({nameof(EseRawText)})"),
        _ => throw new InvalidCastException("a string is expected"),
    };

    private static byte[] Encode1252(string s)
    {
        Encoding encoding = Windows1252 ?? throw new EseUnsupportedException("the Windows-1252 code page is not available");
        try
        {
            return encoding.GetBytes(s);
        }
        catch (EncoderFallbackException ex)
        {
            throw new InvalidCastException("the text has a character that is not in code page 1252", ex);
        }
    }

    private static ulong DoubleBody(ulong bits) => (bits & 0x8000000000000000UL) != 0 ? ~bits : bits ^ 0x8000000000000000UL;

    private static byte[] Fixed16(ushort v)
    {
        byte[] s = [PrefixData, 0, 0];
        BinaryPrimitives.WriteUInt16BigEndian(s.AsSpan(1), v);
        return s;
    }

    private static byte[] Fixed32(uint v)
    {
        byte[] s = [PrefixData, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32BigEndian(s.AsSpan(1), v);
        return s;
    }

    private static byte[] Fixed64(ulong v)
    {
        byte[] s = new byte[9];
        s[0] = PrefixData;
        BinaryPrimitives.WriteUInt64BigEndian(s.AsSpan(1), v);
        return s;
    }

    /// <summary>GUID body: a fixed permutation of the stored little-endian bytes (fldnorm.cxx:644-675).</summary>
    private static byte[] GuidSegment(Guid g, bool dotNetOrder)
    {
        ReadOnlySpan<byte> order = dotNetOrder
            ? [3, 2, 1, 0, 5, 4, 7, 6, 8, 9, 10, 11, 12, 13, 14, 15]
            : [10, 11, 12, 13, 14, 15, 8, 9, 6, 7, 4, 5, 0, 1, 2, 3];
        byte[] le = g.ToByteArray();
        byte[] s = new byte[17];
        s[0] = PrefixData;
        for (int i = 0; i < 16; i++)
        {
            s[1 + i] = le[order[i]];
        }

        return s;
    }

    /// <summary>
    /// Variable binary (keys.md 2.5): 8-byte chunks, each followed by a count byte (9 = more follow, 8 = last and full,
    /// 1..7 = last, zero-padded). When the whole form does not fit <paramref name="cap"/>: whole chunks with 9, then raw bytes.
    /// </summary>
    private static byte[] BinarySegment(byte[] bytes, int cap)
    {
        var seg = new List<byte>(1 + (9 * ((bytes.Length + 7) / 8))) { PrefixData };
        long full = 1 + (9L * ((bytes.Length + 7) / 8));
        int pos = 0;
        if (full <= cap)
        {
            while (pos < bytes.Length)
            {
                int n = Math.Min(BinaryChunk, bytes.Length - pos);
                seg.AddRange(bytes.AsSpan(pos, n));
                for (int pad = n; pad < BinaryChunk; pad++)
                {
                    seg.Add(0);
                }

                pos += n;
                seg.Add(pos < bytes.Length ? (byte)9 : (byte)n);
            }

            return [.. seg];
        }

        while (cap - seg.Count >= BinaryChunk + 1 && bytes.Length - pos >= BinaryChunk)
        {
            seg.AddRange(bytes.AsSpan(pos, BinaryChunk));
            seg.Add(9);
            pos += BinaryChunk;
        }

        int rest = Math.Min(Math.Max(cap - seg.Count, 0), bytes.Length - pos);
        seg.AddRange(bytes.AsSpan(pos, rest));
        return [.. seg];
    }

    /// <summary>
    /// Text segment (ErrFLDNormalizeTextSegment, fldnorm.cxx:23-175): the Windows sort key for Unicode (ErrNORMMapString,
    /// os/norm.cxx:871-1055), ErrUtilNormText for a code page (keys.md 2.4, normu.cxx:31-107).
    /// </summary>
    private static byte[] TextSegment(IndexDef index, ColumnDef c, object value, int cap, NlsSortTable? sortTable, int dataMost, ref bool needMoreData)
    {
        byte[] src = TextSource(c, value);
        if (src.Length == 0)
        {
            return [PrefixZeroLength];
        }

        if (c.CodePage == CodePage.Unicode)
        {
            if (!TryGetSort(index, sortTable, out NlsSort? sort, out string? obstacle))
            {
                throw new EseUnsupportedException($"index {index.Name}, column {c.Name}: {obstacle}");
            }

            // The first dataMost bytes, whole characters only (fldnorm.cxx:1581-1583, 75). An old-format index (KeyMost 255)
            // never asks for more, so its keys come from the first 254 bytes of the text (fldnorm.cxx:1777-1793).
            int field = Math.Min(src.Length, dataMost);
            int cb = field & ~1;
            if (cb == 0)
            {
                // A single byte: the engine cannot normalize it (LCMapStringEx refuses an empty string), so no entry has such a key.
                throw new EseUnsupportedException($"index {index.Name}, column {c.Name}: a Unicode text value of one byte has no key");
            }

            ReadOnlySpan<char> text = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(src.AsSpan(0, cb));
            byte[] sortKey = sort.GetSortKey(text, index.LCMapFlags);
            int body = Math.Min(sortKey.Length, Math.Max(cap - 1, 0)); // cut, without a terminator, when it does not fit (norm.cxx:1043-1053)
            byte[] unicode = new byte[1 + body];
            unicode[0] = PrefixData;
            sortKey.AsSpan(0, body).CopyTo(unicode.AsSpan(1));
            needMoreData |= field == dataMost && unicode.Length < cap && index.KeyMost != KeyMostOld;
            return unicode;
        }

        if (index.KeyMost == KeyMostOld && src.Length > KeyMostOld)
        {
            src = src[..KeyMostOld];
        }

        // Three cases of ErrUtilNormText with cbT = segment space - 1 (the header).
        int cbT = cap - 1;
        if (cbT <= 0)
        {
            return [PrefixData];
        }

        int nul = Array.IndexOf(src, (byte)0);
        int len = nul >= 0 ? nul : src.Length;
        if (cbT > len)
        {
            // Fits (or ends at an embedded NUL): uppercased bytes and the terminator.
            byte[] seg = new byte[1 + len + 1];
            seg[0] = PrefixData;
            for (int i = 0; i < len; i++)
            {
                seg[1 + i] = Upper(src[i]);
            }

            return seg;
        }

        // Cut: cbT - 1 uppercased bytes, then the next byte minus 0x20 without a range check (normu.cxx:80-86), no terminator.
        byte[] cut = new byte[1 + cbT];
        cut[0] = PrefixData;
        for (int i = 0; i < cbT - 1; i++)
        {
            cut[1 + i] = Upper(src[i]);
        }

        cut[cbT] = unchecked((byte)(src[cbT - 1] - 0x20));
        return cut;
    }

    /// <summary>C-locale uppercase: a-z only.</summary>
    private static byte Upper(byte b) => b is >= (byte)'a' and <= (byte)'z' ? (byte)(b - 0x20) : b;
}