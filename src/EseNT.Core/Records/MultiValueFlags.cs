namespace EseNT.Core.Records;

/// <summary>Flag in an offset word of the MULTIVALUES array (src\inc\tagfld.hxx:501; the mask of the offset is 0x7fff, tagfld.hxx:503).</summary>
[Flags]
public enum MultiValueFlags : ushort
{
    /// <summary>fSeparatedInstance (tagfld.hxx:501): this instance is a LID, not inline data.</summary>
    SeparatedInstance = 0x8000,
}