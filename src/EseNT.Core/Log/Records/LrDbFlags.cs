namespace EseNT.Core.Log;

/// <summary>m_fLRCreateDbFlags of LRCREATEDB (logapi.hxx:1603-1605). Bits 0x01 and 0x02 are no longer used.</summary>
[Flags]
public enum LrCreateDbFlags : byte
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>fLRCreateDbVersionInfo: a VersionInfo precedes the path.</summary>
    VersionInfo = 0x04,

    /// <summary>fLRCreateDbUnicodeNames: the path is UTF-16.</summary>
    UnicodeNames = 0x08,

    /// <summary>fLRCreateDbSparseEnabledFile.</summary>
    SparseEnabledFile = 0x10,
}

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

/// <summary>m_fLRDetachDbFlags of LRDETACHCOMMON (logapi.hxx). Bits 0x01, 0x02 and 0x04 are no longer used.</summary>
[Flags]
public enum LrDetachDbFlags : byte
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>fLRDetachDBUnicodeNames: the path is UTF-16.</summary>
    UnicodeNames = 0x10,
}
