namespace EseNT.Core.Enums;

/// <summary>Flags byte of a DIFFHDR2 (src\inc\logapi.hxx:40-42; the offset is the separate word m_ib).</summary>
[Flags]
public enum DiffHdr2Flags : byte
{
    /// <summary>fReplaceWithSameLength (logapi.hxx:40).</summary>
    ReplaceWithSameLength = 1 << 5,
    /// <summary>fInsert (logapi.hxx:41).</summary>
    Insert = 1 << 6,
    /// <summary>fUseTwoBytesForDataLength (logapi.hxx:42).</summary>
    UseTwoBytesForDataLength = 1 << 7,
}