using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Sorting.Internal;

/// <summary>
/// A sort id entry of SortDefault.nls (kernel32 MakeSortNode, GetSortTablesInfo; sortkeys.md 2): 36 bytes.
/// <code>
/// +0  16 GUID sort id
/// +16  4 u32  flags
/// +20  4 u32  index of the compression header; 0xFFFFFFFF = none
/// +24  4 u32  page table, in weights from the start of the weights; 0 = none
/// +28  4 u32  page table with NORM_LINGUISTIC_CASING; 0 = none
/// +32  4 u32  casing offset
/// </code>
/// </summary>
internal readonly struct SortIdEntry
{
    /// <summary>The size of an entry.</summary>
    public const int Size = 36;

    /// <summary>The value of <see cref="CompressionIndex"/> for a sort without contractions.</summary>
    public const uint NoCompression = 0xFFFFFFFF;

    /// <summary>Decodes an entry.</summary>
    public SortIdEntry(ReadOnlySpan<byte> entry)
    {
        Id = new Guid(entry[..16]);
        Flags = (SortIdFlags)BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]);
        CompressionIndex = BinaryPrimitives.ReadUInt32LittleEndian(entry[20..]);
        PageTable = BinaryPrimitives.ReadUInt32LittleEndian(entry[24..]);
        LinguisticPageTable = BinaryPrimitives.ReadUInt32LittleEndian(entry[28..]);
        CasingOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry[32..]);
    }

    /// <summary>The sort id.</summary>
    public Guid Id { get; }

    /// <summary>The properties of the sort.</summary>
    public SortIdFlags Flags { get; }

    /// <summary>The index of the sort's <see cref="SortCompressionHeader"/>, or <see cref="NoCompression"/>.</summary>
    public uint CompressionIndex { get; }

    /// <summary>The page table that replaces weights for this sort; 0 when it uses the default weights.</summary>
    public uint PageTable { get; }

    /// <summary>The page table used instead with NORM_LINGUISTIC_CASING (Turkic sorts only); 0 when there is none.</summary>
    public uint LinguisticPageTable { get; }

    /// <summary>The casing table of the sort (not used for sort keys).</summary>
    public uint CasingOffset { get; }
}
