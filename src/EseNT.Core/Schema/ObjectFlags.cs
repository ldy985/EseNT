namespace EseNT.Core.Schema;

/// <summary>JET_bitObject* flags of a table record (the catalog Flags column; published\inc\jethdr.w:1002-1010).</summary>
[Flags]
public enum ObjectFlags : uint
{
    /// <summary>JET_bitObjectTableNoFixedVarColumnsInDerivedTables (jethdr.w:1010).</summary>
    TableNoFixedVarColumnsInDerivedTables = 0x04000000,
    /// <summary>The 0x08000000 bit of JET_bitObjectSystemDynamic (jethdr.w:1007 = System | 0x08000000).</summary>
    SystemDynamicBit = 0x08000000,
    /// <summary>JET_bitObjectTableDerived (jethdr.w:1005).</summary>
    TableDerived = 0x10000000,
    /// <summary>JET_bitObjectTableTemplate (jethdr.w:1004).</summary>
    TableTemplate = 0x20000000,
    /// <summary>JET_bitObjectTableFixedDDL (jethdr.w:1003).</summary>
    TableFixedDdl = 0x40000000,
    /// <summary>JET_bitObjectSystem (jethdr.w:1002).</summary>
    System = 0x80000000,
}