namespace EseNT.Core.Log.Records;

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