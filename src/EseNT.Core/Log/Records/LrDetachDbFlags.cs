namespace EseNT.Core.Log.Records;

/// <summary>m_fLRDetachDbFlags of LRDETACHCOMMON (logapi.hxx). Bits 0x01, 0x02 and 0x04 are no longer used.</summary>
[Flags]
public enum LrDetachDbFlags : byte
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>fLRDetachDBUnicodeNames: the path is UTF-16.</summary>
    UnicodeNames = 0x10,
}