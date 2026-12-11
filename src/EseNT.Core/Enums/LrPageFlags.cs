namespace EseNT.Core.Enums;

// Enumerations and flag sets of log records and checkpoint headers. Names and values from ref\ese-src\dev\ese\src\inc.

/// <summary>LRPAGE_ flag byte of a page-operation log record (m_fLRPageFlags at record offset 31; src\inc\logapi.hxx:399; fLRPage*, logapi.hxx:369-374).</summary>
[Flags]
public enum LrPageFlags : byte
{
    /// <summary>fLRPageVersioned (logapi.hxx:369): the node was versioned.</summary>
    Versioned = 0x01,
    /// <summary>fLRPageDeleted (logapi.hxx:370).</summary>
    Deleted = 0x02,
    /// <summary>fLRPageUnique (logapi.hxx:371): the B-tree has unique keys.</summary>
    Unique = 0x04,
    /// <summary>fLRPageSpace (logapi.hxx:372): a space operation.</summary>
    Space = 0x08,
    /// <summary>fLRPageConcCI (logapi.hxx:373): a result of a concurrent create index.</summary>
    ConcCI = 0x10,
    /// <summary>fLRPageSystemTask (logapi.hxx:374): performed by a background system task.</summary>
    SystemTask = 0x20,
}