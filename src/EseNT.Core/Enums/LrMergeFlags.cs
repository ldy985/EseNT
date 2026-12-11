namespace EseNT.Core.Enums;

/// <summary>Flag byte of a Merge/Merge2 log record (m_fLRMergeFlags, src\inc\logapi.hxx:979; fLRMerge*, logapi.hxx:949-951).</summary>
[Flags]
public enum LrMergeFlags : byte
{
    /// <summary>fLRMergeKeyChange (logapi.hxx:949).</summary>
    KeyChange = 0x01,
    /// <summary>fLRMergeDeleteNode (logapi.hxx:950).</summary>
    DeleteNode = 0x02,
    /// <summary>fLRMergeEmptyPage (logapi.hxx:951).</summary>
    EmptyPage = 0x04,
}