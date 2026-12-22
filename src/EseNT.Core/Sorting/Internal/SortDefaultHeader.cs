using System.Buffers.Binary;

namespace EseNT.Core.Sorting.Internal;

/// <summary>
/// The header of SortDefault.nls (kernel32 SetupDefaultSortTables; sortkeys.md 2): 16 bytes, four offsets into the file.
/// <code>
/// +0  4 u32 weights
/// +4  4 u32 casing tables
/// +8  4 u32 two further tables (not used for sort keys)
/// +12 4 u32 sort tables
/// </code>
/// </summary>
internal readonly struct SortDefaultHeader
{
    /// <summary>The size of the header.</summary>
    public const int Size = 16;

    /// <summary>Decodes the header.</summary>
    public SortDefaultHeader(ReadOnlySpan<byte> header)
    {
        WeightsOffset = BinaryPrimitives.ReadUInt32LittleEndian(header);
        CasingOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        FurtherTablesOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        SortTablesOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
    }

    /// <summary>The weights: one <see cref="SortWeight"/> per UTF-16 code unit, then the page tables of the sorts and their pages.</summary>
    public uint WeightsOffset { get; }

    /// <summary>The casing tables.</summary>
    public uint CasingOffset { get; }

    /// <summary>Two tables that sort keys do not use.</summary>
    public uint FurtherTablesOffset { get; }

    /// <summary>The version, the sort ids, expansions, contractions and jamo.</summary>
    public uint SortTablesOffset { get; }
}
