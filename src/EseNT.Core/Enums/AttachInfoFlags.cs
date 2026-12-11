namespace EseNT.Core.Enums;

/// <summary>ATTACHINFO m_fATCHINFOFlags (log.hxx:82-83).</summary>
[Flags]
public enum AttachInfoFlags : byte
{
    /// <summary>No flag set.</summary>
    None = 0,

    /// <summary>fATCHINFOUnicodeNames (0x20): szNames is UTF-16LE.</summary>
    UnicodeNames = 0x20,

    /// <summary>fATCHINFOSparseEnabledFile (0x40).</summary>
    SparseEnabledFile = 0x40,
}
