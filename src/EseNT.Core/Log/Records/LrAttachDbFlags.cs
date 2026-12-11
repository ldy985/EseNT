namespace EseNT.Core.Log.Records;

/// <summary>m_fLRAttachDbFlags of LRATTACHDB (logapi.hxx:1692-1693). Bits 0x02 and 0x04 are no longer used.</summary>
[Flags]
public enum LrAttachDbFlags : byte
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>fLRAttachDbUnicodeNames: the path is UTF-16.</summary>
    UnicodeNames = 0x08,

    /// <summary>fLRAttachDbSparseEnabledFile.</summary>
    SparseEnabledFile = 0x10,
}