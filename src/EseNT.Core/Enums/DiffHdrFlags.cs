namespace EseNT.Core.Enums;

/// <summary>Flags of a DIFFHDR (ReplaceD diff entry header word; src\inc\logapi.hxx:22-24; the low 13 bits are the offset, ibOffsetMask 0x1FFF, logapi.hxx:20).</summary>
[Flags]
public enum DiffHdrFlags : ushort
{
    /// <summary>fReplaceWithSameLength (logapi.hxx:22).</summary>
    ReplaceWithSameLength = 0x2000,
    /// <summary>fInsert (logapi.hxx:23).</summary>
    Insert = 0x4000,
    /// <summary>fUseTwoBytesForDataLength (logapi.hxx:24).</summary>
    UseTwoBytesForDataLength = 0x8000,
}