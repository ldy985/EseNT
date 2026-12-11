namespace EseNT.Core.Storage;

/// <summary>BKINFOTYPE (daedef.hxx:2887-2894, the enum inside DBFILEHDR): kind of the backup a BKINFO describes.</summary>
public enum BkInfoType : uint
{
    /// <summary>backupNormal.</summary>
    Normal = 0,

    /// <summary>backupOSSnapshot.</summary>
    OsSnapshot = 1,

    /// <summary>backupSnapshot.</summary>
    Snapshot = 2,

    /// <summary>backupSurrogate: used by the log, not persisted in a header.</summary>
    Surrogate = 3,
}