namespace EseNT.Core.Schema;

/// <summary>JET_bitColumn* column grbit (published\inc\jethdr.w:4550-4583).</summary>
[Flags]
public enum ColumnGrbit : uint
{
    /// <summary>JET_bitColumnFixed (jethdr.w:4550).</summary>
    Fixed = 0x00000001,
    /// <summary>JET_bitColumnTagged (jethdr.w:4551).</summary>
    Tagged = 0x00000002,
    /// <summary>JET_bitColumnNotNULL (jethdr.w:4552).</summary>
    NotNull = 0x00000004,
    /// <summary>JET_bitColumnVersion (jethdr.w:4553).</summary>
    Version = 0x00000008,
    /// <summary>JET_bitColumnAutoincrement (jethdr.w:4554).</summary>
    Autoincrement = 0x00000010,
    /// <summary>JET_bitColumnUpdatable (jethdr.w:4555; JetGetColumnInfo only).</summary>
    Updatable = 0x00000020,
    /// <summary>JET_bitColumnTTKey (jethdr.w:4556; JetOpenTempTable only).</summary>
    TTKey = 0x00000040,
    /// <summary>JET_bitColumnTTDescending (jethdr.w:4557; JetOpenTempTable only).</summary>
    TTDescending = 0x00000080,
    /// <summary>JET_bitColumnMultiValued (jethdr.w:4558).</summary>
    MultiValued = 0x00000400,
    /// <summary>JET_bitColumnEscrowUpdate (jethdr.w:4559).</summary>
    EscrowUpdate = 0x00000800,
    /// <summary>JET_bitColumnUnversioned (jethdr.w:4560; add column only).</summary>
    Unversioned = 0x00001000,
    /// <summary>JET_bitColumnMaybeNull (jethdr.w:4562).</summary>
    MaybeNull = 0x00002000,
    /// <summary>JET_bitColumnFinalize (jethdr.w:4563).</summary>
    Finalize = 0x00004000,
    /// <summary>JET_bitColumnUserDefinedDefault (jethdr.w:4564).</summary>
    UserDefinedDefault = 0x00008000,
    /// <summary>JET_bitColumnRenameConvertToPrimaryIndexPlaceholder (jethdr.w:4566).</summary>
    RenameConvertToPrimaryIndexPlaceholder = 0x00010000,
    /// <summary>JET_bitColumnDeleteOnZero (jethdr.w:4570).</summary>
    DeleteOnZero = 0x00020000,
    /// <summary>JET_bitColumnVariable (jethdr.w:4575).</summary>
    Variable = 0x00040000,
    /// <summary>JET_bitColumnCompressed (jethdr.w:4579).</summary>
    Compressed = 0x00080000,
    /// <summary>JET_bitColumnEncrypted (jethdr.w:4583).</summary>
    Encrypted = 0x00100000,
}