using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Records;

/// <summary>
/// Merge2 (lrtyp 63), LRMERGENEW (logapi.hxx:1012): 96 bytes, then the separator key and the page before image.
/// <code>
/// +0x00 88 LRMERGE_
/// +0x58  4 ULONG le_flags                 how the before image is stored
/// +0x5C  4 ULONG le_cbPageBeforeImage
/// +0x60    separator key of the parent (cbKeyParentSep), before image (cbPageBeforeImage)
/// </code>
/// The spans point into the record and are valid as long as it is.
/// </summary>
public readonly ref struct LrMergeNew
{
    /// <summary>sizeof(LRMERGENEW).</summary>
    public const int Size = 96;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrMergeNew(ReadOnlySpan<byte> record)
    {
        _record = record;
        Merge = new LrMerge(record);
        Flags = (PreimageFlags)BinaryPrimitives.ReadUInt32LittleEndian(record[0x58..]);
        CbPageBeforeImage = BinaryPrimitives.ReadUInt32LittleEndian(record[0x5C..]);
    }

    /// <summary>LRMERGE_ (0x00).</summary>
    public LrMerge Merge { get; }

    /// <summary>le_flags (0x58).</summary>
    public PreimageFlags Flags { get; }

    /// <summary>le_cbPageBeforeImage (0x5C).</summary>
    public uint CbPageBeforeImage { get; }

    /// <summary>Length of the record: the fixed part and the two trailing parts.</summary>
    public long Length => (long)Size + Merge.CbKeyParentSep + CbPageBeforeImage;

    /// <summary>Separator key of the parent, the first trailing part.</summary>
    public ReadOnlySpan<byte> KeyParentSep => _record.Slice(Size, Merge.CbKeyParentSep);

    /// <summary>Before image as stored (see <see cref="Flags"/>), after the separator key.</summary>
    public ReadOnlySpan<byte> PageBeforeImage => _record.Slice(Size + Merge.CbKeyParentSep, (int)Math.Min(CbPageBeforeImage, int.MaxValue));
}