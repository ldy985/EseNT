using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Records;

/// <summary>
/// Split2 (lrtyp 62), LRSPLITNEW (logapi.hxx:926): 110 bytes, then the parent key, the two prefixes and the page before image.
/// <code>
/// +0x00 102 LRSPLIT_
/// +0x66   4 ULONG le_flags                 how the before image is stored
/// +0x6A   4 ULONG le_cbPageBeforeImage
/// +0x6E     key for the parent (cbKeyParent), prefix of the split page (cbPrefixSplitOld),
///           prefix of the new page (cbPrefixSplitNew), before image of the split page (cbPageBeforeImage)
/// </code>
/// The spans point into the record and are valid as long as it is.
/// </summary>
public readonly ref struct LrSplitNew
{
    /// <summary>sizeof(LRSPLITNEW).</summary>
    public const int Size = 110;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrSplitNew(ReadOnlySpan<byte> record)
    {
        _record = record;
        Split = new LrSplit(record);
        Flags = (PreimageFlags)BinaryPrimitives.ReadUInt32LittleEndian(record[0x66..]);
        CbPageBeforeImage = BinaryPrimitives.ReadUInt32LittleEndian(record[0x6A..]);
    }

    /// <summary>LRSPLIT_ (0x00).</summary>
    public LrSplit Split { get; }

    /// <summary>le_flags (0x66).</summary>
    public PreimageFlags Flags { get; }

    /// <summary>le_cbPageBeforeImage (0x6A).</summary>
    public uint CbPageBeforeImage { get; }

    /// <summary>Length of the record: the fixed part and the four trailing parts.</summary>
    public long Length => (long)ImageOffset + CbPageBeforeImage;

    /// <summary>Key to insert in the parent, the first trailing part.</summary>
    public ReadOnlySpan<byte> KeyParent => _record.Slice(Size, Split.CbKeyParent);

    /// <summary>Prefix of the split page, after the parent key.</summary>
    public ReadOnlySpan<byte> PrefixSplitOld => _record.Slice(Size + Split.CbKeyParent, Split.CbPrefixSplitOld);

    /// <summary>Prefix of the new page, after the split page's prefix.</summary>
    public ReadOnlySpan<byte> PrefixSplitNew => _record.Slice(Size + Split.CbKeyParent + Split.CbPrefixSplitOld, Split.CbPrefixSplitNew);

    /// <summary>Before image of the split page as stored (see <see cref="Flags"/>), the last trailing part.</summary>
    public ReadOnlySpan<byte> PageBeforeImage => _record.Slice(ImageOffset, (int)Math.Min(CbPageBeforeImage, int.MaxValue));

    private int ImageOffset => Size + Split.CbKeyParent + Split.CbPrefixSplitOld + Split.CbPrefixSplitNew;
}