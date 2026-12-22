using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using EseNT.Core.Sorting.Internal;

namespace EseNT.Core.Sorting;

/// <summary>
/// The sorting tables of Windows, <c>%SystemRoot%\Globalization\Sorting\SortDefault.nls</c>, supplied by the caller. The
/// table holds the weights of every character and a number of sorts (<see cref="NlsSort"/>) that build sort keys from them.
/// The reader needs it for the keys of Unicode text index segments (<see cref="EseDatabase.MakeKey"/>). Immutable; safe for
/// concurrent use.
/// </summary>
/// <remarks>The layout was recovered from kernel32.dll 10.0.26100 and is described in sortkeys.md section 2.</remarks>
public sealed class NlsSortTable
{
    private const int CodeUnits = 0x10000;

    private readonly byte[] _data;
    private readonly Dictionary<Guid, NlsSort> _sortsById;
    private readonly long _weightsOffset;
    private readonly long _expansionsOffset;
    private readonly long _compressionTablesOffset;
    private readonly uint _compressionCount;
    private readonly long _jamoOffset;
    private readonly ushort _jamoCount;

    private NlsSortTable(byte[] data)
    {
        _data = data;
        var header = new SortDefaultHeader(Read(0, SortDefaultHeader.Size));
        _weightsOffset = header.WeightsOffset;

        // Tables of variable length, one after the other (kernel32 GetDefaultSortTablesInfo).
        Version = ReadUInt32(header.SortTablesOffset);
        uint sortCount = ReadUInt32(header.SortTablesOffset + 4L);
        long sortIdsOffset = header.SortTablesOffset + 8L;
        long expansionCountOffset = sortIdsOffset + ((long)sortCount * SortIdEntry.Size);
        _expansionsOffset = expansionCountOffset + 4;
        long compressionCountOffset = _expansionsOffset + ((long)ReadUInt32(expansionCountOffset) * SortExpansion.Size);
        _compressionCount = ReadUInt32(compressionCountOffset);
        long compressionHeadersOffset = compressionCountOffset + 4;
        _compressionTablesOffset = compressionHeadersOffset + ((long)_compressionCount * SortCompressionHeader.Size);

        // The tables of the last compression header are the last ones. A word table that sort keys do not use follows, then the jamo.
        long wordTableOffset = _compressionTablesOffset;

        if (_compressionCount > 0)
        {
            wordTableOffset += sizeof(char) * ReadCompressionHeader(_compressionCount - 1).GetTableOffset(SortCompressionHeader.MaxLength + 1);
        }

        long jamoCountOffset = wordTableOffset + 4 + (2L * ReadUInt16(wordTableOffset));
        _jamoCount = ReadUInt16(jamoCountOffset);
        _jamoOffset = jamoCountOffset + 4;

        // The count is bounded by now: the tables after the sort ids were found inside the file.
        var sorts = new NlsSort[sortCount];
        _sortsById = new Dictionary<Guid, NlsSort>(sorts.Length);

        for (int i = 0; i < sorts.Length; i++)
        {
            var entry = new SortIdEntry(Read(sortIdsOffset + ((long)i * SortIdEntry.Size), SortIdEntry.Size));
            SortCompressionHeader? compression = entry.CompressionIndex == SortIdEntry.NoCompression ? null : ReadCompressionHeader(entry.CompressionIndex);
            sorts[i] = new NlsSort(this, entry, compression);
            _sortsById.TryAdd(entry.Id, sorts[i]);
        }

        Sorts = sorts.AsReadOnly();

        SortCompressionHeader ReadCompressionHeader(uint index) =>
            new(Read(compressionHeadersOffset + ((long)index * SortCompressionHeader.Size), SortCompressionHeader.Size));
    }

    /// <summary>The NLS version, for example 0x00060502 for sort version 6.5.2 (<see cref="Schema.IndexDef.NlsVersion"/>).</summary>
    public uint Version { get; }

    /// <summary>The sorts of the table, in its order.</summary>
    public IReadOnlyList<NlsSort> Sorts { get; }

    /// <summary>The first sort of the table, which most locales use.</summary>
    public NlsSort DefaultSort => Sorts[0];

    /// <summary>Loads a table from a file.</summary>
    /// <exception cref="InvalidDataException">The file is not a sorting table.</exception>
    public static NlsSortTable FromPath(string path) => FromBytes(File.ReadAllBytes(path));

    /// <summary>Loads a table from a stream, which is read to its end and left open.</summary>
    /// <exception cref="InvalidDataException">The data is not a sorting table.</exception>
    public static NlsSortTable FromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return FromBytes(copy.ToArray());
    }

    /// <summary>Loads a table from its bytes. The array is kept, not copied, and must not be changed afterwards.</summary>
    /// <exception cref="InvalidDataException">The data is not a sorting table.</exception>
    public static NlsSortTable FromBytes(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var table = new NlsSortTable(data);
        table.Validate();
        return table;
    }

    /// <summary>Finds a sort by its id (<see cref="Schema.IndexDef.SortId"/>).</summary>
    public bool TryGetSort(Guid id, [NotNullWhen(true)] out NlsSort? sort) => _sortsById.TryGetValue(id, out sort);

    /// <summary>The weight of a code unit, with the pages of <paramref name="pageTable"/> (0: the default weights).</summary>
    internal SortWeight GetWeight(char unit, uint pageTable)
    {
        long index = unit;

        if (pageTable != 0)
        {
            uint page = ReadUInt32(_weightsOffset + (((long)pageTable + (unit >> 8)) * SortWeight.Size));
            index = (long)page + (unit & 0xFF);
        }

        return new SortWeight(Read(_weightsOffset + (index * SortWeight.Size), SortWeight.Size));
    }

    /// <summary>
    /// An expansion. The index is not checked against the number of expansions, as in Windows: the Croatian sort has entries
    /// (U+01F1..01F3) whose index carries contraction bits and so lies after the table.
    /// </summary>
    internal SortExpansion GetExpansion(ushort index) => new(Read(_expansionsOffset + ((long)index * SortExpansion.Size), SortExpansion.Size));

    /// <summary>The entry of a conjoining jamo.</summary>
    internal JamoWeight GetJamo(char jamo)
    {
        // kernel32 GetJamoIndex: the four blocks of jamo are numbered in one row.
        int index = jamo switch
        {
            <= '\u11FF' => jamo - 0x1100,
            <= '\uA97C' => jamo - 0xA960 + 0x100,
            <= '\uD7C6' => jamo - 0xD7B0 + 0x11D,
            _ => jamo - 0xD7CB + 0x134,
        };

        return index >= 0 && index < _jamoCount ? new JamoWeight(Read(_jamoOffset + ((long)index * JamoWeight.Size), JamoWeight.Size)) : throw Malformed();
    }

    /// <summary>Finds the contraction that is exactly <paramref name="units"/> (binary search; the entries are sorted).</summary>
    internal bool TryGetContraction(SortCompressionHeader compression, ReadOnlySpan<char> units, out SortWeight weight)
    {
        long table = _compressionTablesOffset + (sizeof(char) * compression.GetTableOffset(units.Length));
        int entrySize = sizeof(char) * SortCompressionHeader.GetEntryLength(units.Length);
        int low = 0, high = compression.GetCount(units.Length) - 1;

        while (low <= high)
        {
            int middle = (low + high) / 2;
            ReadOnlySpan<byte> entry = Read(table + ((long)middle * entrySize), entrySize);
            int comparison = 0;

            for (int i = 0; i < units.Length && comparison == 0; i++)
            {
                comparison = units[i] - BinaryPrimitives.ReadUInt16LittleEndian(entry[(sizeof(char) * i)..]);
            }

            switch (comparison)
            {
                case 0:
                    weight = new SortWeight(entry[^SortWeight.Size..]);
                    return true;
                case > 0:
                    low = middle + 1;
                    break;
                default:
                    high = middle - 1;
                    break;
            }
        }

        weight = default;
        return false;
    }

    internal static InvalidDataException Malformed() => new("not a sorting table (SortDefault.nls), or a damaged one");

    /// <summary>What every key relies on. kernel32 trusts its file and checks none of this.</summary>
    private void Validate()
    {
        Read(_weightsOffset, CodeUnits * SortWeight.Size); // the default weights are all there

        if (Sorts.Count == 0 || Sorts.Any(s => s.Entry.CompressionIndex != SortIdEntry.NoCompression && s.Entry.CompressionIndex >= _compressionCount))
        {
            throw Malformed();
        }
    }

    private ushort ReadUInt16(long offset) => BinaryPrimitives.ReadUInt16LittleEndian(Read(offset, sizeof(ushort)));

    private uint ReadUInt32(long offset) => BinaryPrimitives.ReadUInt32LittleEndian(Read(offset, sizeof(uint)));

    /// <summary>Bytes of the file. Every read goes through here, so an offset that leads out of the file is found.</summary>
    private ReadOnlySpan<byte> Read(long offset, int length) => offset <= _data.Length - (long)length ? _data.AsSpan((int)offset, length) : throw Malformed();
}