using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace EseNT.Core.Sorting.Internal;

/// <summary>
/// A compression header of SortDefault.nls (kernel32 GetSortTablesInfo; sortkeys.md 2): 24 bytes. It describes the
/// contractions of a sort, sequences of 2 to 8 code units that sort as one character.
/// <code>
/// +0   4 u32    offset of the tables, in 2-byte words from the end of the headers
/// +4   2 u16    lowest code unit that takes part
/// +6   2 u16    highest code unit that takes part
/// +8  14 u16[7] number of contractions of 2, 3, ... 8 units
/// +22  2 u16    unused
/// </code>
/// There is one table per length, one after the other. An entry holds the units, padded to an even number, then a
/// <see cref="SortWeight"/>; the entries are sorted by their units.
/// </summary>
internal readonly struct SortCompressionHeader
{
    /// <summary>The size of a header.</summary>
    public const int Size = 24;

    /// <summary>The length of the shortest contraction.</summary>
    public const int MinLength = 2;

    /// <summary>The length of the longest contraction.</summary>
    public const int MaxLength = 8;

    private readonly CountBuffer _counts;

    /// <summary>Decodes a header.</summary>
    public SortCompressionHeader(ReadOnlySpan<byte> header)
    {
        TablesOffset = BinaryPrimitives.ReadUInt32LittleEndian(header);
        MinUnit = (char)BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
        MaxUnit = (char)BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
        for (int i = 0; i < CountBuffer.Length; i++)
        {
            _counts[i] = BinaryPrimitives.ReadUInt16LittleEndian(header[(8 + (2 * i))..]);
        }

        Unused = BinaryPrimitives.ReadUInt16LittleEndian(header[22..]);
    }

    /// <summary>Where the tables start, in words from the end of the headers.</summary>
    public uint TablesOffset { get; }

    /// <summary>The lowest code unit in any of the contractions.</summary>
    public char MinUnit { get; }

    /// <summary>The highest code unit in any of the contractions.</summary>
    public char MaxUnit { get; }

    /// <summary>The last word; 0 in every header of NLS version 6.5.2.</summary>
    public ushort Unused { get; }

    /// <summary>The number of contractions of <paramref name="length"/> units.</summary>
    public ushort GetCount(int length) => _counts[length - MinLength];

    /// <summary>
    /// Where the table of the contractions of <paramref name="length"/> units starts, in words from the end of the headers.
    /// One more than <see cref="MaxLength"/> gives the end of the last table.
    /// </summary>
    public long GetTableOffset(int length)
    {
        long offset = TablesOffset;
        for (int shorter = MinLength; shorter < length; shorter++)
        {
            offset += (long)GetEntryLength(shorter) * GetCount(shorter);
        }

        return offset;
    }

    /// <summary>The size of a table entry for a contraction of <paramref name="length"/> units, in words.</summary>
    public static int GetEntryLength(int length) => length + (length % 2) + (SortWeight.Size / sizeof(char));

    [InlineArray(Length)]
    private struct CountBuffer
    {
        public const int Length = MaxLength - MinLength + 1;

        private ushort _first;
    }
}
