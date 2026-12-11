namespace EseNT.Core.Storage;

/// <summary>
/// DBFILEHDR m_ulDbFlags (offset 0x0D0, daedef.hxx:2765-2777, 2831). The engine addresses it as m_rgbDbFlags[4]: byte 0 holds the
/// database flags and byte 3 the accumulated build flags; bytes 1 and 2 are unused.
/// </summary>
[Flags]
public enum DbFlags : uint
{
    /// <summary>No flag set.</summary>
    None = 0,

    /// <summary>fDbShadowingDisabled (m_rgbDbFlags[0] 0x01).</summary>
    ShadowingDisabled = 0x00000001,

    /// <summary>fDbUpgradeDb (m_rgbDbFlags[0] 0x02).</summary>
    UpgradeDb = 0x00000002,

    /// <summary>fDbBuildEsentAttached (m_rgbDbFlags[3] 0x01): an esent.dll build attached the file.</summary>
    BuildEsentAttached = 0x01000000,

    /// <summary>fDbBuildEseAttached (m_rgbDbFlags[3] 0x02): an ese.dll build attached the file.</summary>
    BuildEseAttached = 0x02000000,

    /// <summary>fDbBuildPrivate (m_rgbDbFlags[3] 0x04).</summary>
    BuildPrivate = 0x04000000,

    /// <summary>fDbExternalExtentCacheBuildOption (m_rgbDbFlags[3] 0x08).</summary>
    ExternalExtentCacheBuildOption = 0x08000000,
}