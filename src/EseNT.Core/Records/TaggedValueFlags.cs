namespace EseNT.Core.Records;

/// <summary>Header byte of a tagged column value (TAGFLD_HEADER, src\inc\tagfld.hxx:46-53).</summary>
[Flags]
public enum TaggedValueFlags : byte
{
    /// <summary>fLongValue (tagfld.hxx:46).</summary>
    LongValue = 0x01,
    /// <summary>fCompressed (tagfld.hxx:47).</summary>
    Compressed = 0x02,
    /// <summary>fSeparated (tagfld.hxx:48): the value is a LID into the LV tree.</summary>
    Separated = 0x04,
    /// <summary>fMultiValues (tagfld.hxx:49).</summary>
    MultiValues = 0x08,
    /// <summary>fTwoValues (tagfld.hxx:50).</summary>
    TwoValues = 0x10,
    /// <summary>fNull (tagfld.hxx:51): large pages only.</summary>
    Null = 0x20,
    /// <summary>fEncrypted (tagfld.hxx:52).</summary>
    Encrypted = 0x40,
}