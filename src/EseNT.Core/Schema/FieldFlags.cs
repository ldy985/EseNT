namespace EseNT.Core.Schema;

/// <summary>
/// FIELD flags persisted in the catalog Flags column of a column record (FIELDFLAG is a ULONG, src\inc\tdb.hxx:171; ffield*,
/// tdb.hxx:175-187; ffieldPersistedMask 0xffff, tdb.hxx:189). The in-memory-only bits (tdb.hxx:196-198) are not listed.
/// </summary>
[Flags]
public enum FieldFlags : uint
{
    /// <summary>ffieldNotNull (tdb.hxx:175).</summary>
    NotNull = 0x0001,
    /// <summary>ffieldVersion (tdb.hxx:176).</summary>
    Version = 0x0002,
    /// <summary>ffieldAutoincrement (tdb.hxx:177).</summary>
    Autoincrement = 0x0004,
    /// <summary>ffieldMultivalued (tdb.hxx:178).</summary>
    Multivalued = 0x0008,
    /// <summary>ffieldDefault (tdb.hxx:179): the column has an ISAM default value.</summary>
    Default = 0x0010,
    /// <summary>ffieldEscrowUpdate (tdb.hxx:180).</summary>
    EscrowUpdate = 0x0020,
    /// <summary>ffieldFinalize (tdb.hxx:181).</summary>
    Finalize = 0x0040,
    /// <summary>ffieldUserDefinedDefault (tdb.hxx:182).</summary>
    UserDefinedDefault = 0x0080,
    /// <summary>ffieldTemplateColumnESE98 (tdb.hxx:183).</summary>
    TemplateColumnEse98 = 0x0100,
    /// <summary>ffieldDeleteOnZero (tdb.hxx:184).</summary>
    DeleteOnZero = 0x0200,
    /// <summary>ffieldPrimaryIndexPlaceholder (tdb.hxx:185).</summary>
    PrimaryIndexPlaceholder = 0x0800,
    /// <summary>ffieldCompressed (tdb.hxx:186).</summary>
    Compressed = 0x1000,
    /// <summary>ffieldEncrypted (tdb.hxx:187).</summary>
    Encrypted = 0x2000,
}