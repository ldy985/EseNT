namespace EseNT.Core.Schema;

/// <summary>IDB flags persisted in the low word of the catalog Flags column of an index record (IDBFLAG is a USHORT, src\inc\idb.hxx:5; fidb*, idb.hxx:7-26).</summary>
[Flags]
public enum IdbFlags : ushort
{
    /// <summary>fidbUnique (idb.hxx:7).</summary>
    Unique = 0x0001,
    /// <summary>fidbAllowAllNulls (idb.hxx:8).</summary>
    AllowAllNulls = 0x0002,
    /// <summary>fidbAllowFirstNull (idb.hxx:9).</summary>
    AllowFirstNull = 0x0004,
    /// <summary>fidbAllowSomeNulls (idb.hxx:10).</summary>
    AllowSomeNulls = 0x0008,
    /// <summary>fidbNoNullSeg (idb.hxx:11).</summary>
    NoNullSeg = 0x0010,
    /// <summary>fidbPrimary (idb.hxx:12).</summary>
    Primary = 0x0020,
    /// <summary>fidbLocaleSet (idb.hxx:13).</summary>
    LocaleSet = 0x0040,
    /// <summary>fidbMultivalued (idb.hxx:14).</summary>
    Multivalued = 0x0080,
    /// <summary>fidbTemplateIndex (idb.hxx:15).</summary>
    TemplateIndex = 0x0100,
    /// <summary>fidbDerivedIndex (idb.hxx:16).</summary>
    DerivedIndex = 0x0200,
    /// <summary>fidbLocalizedText (idb.hxx:20).</summary>
    LocalizedText = 0x0400,
    /// <summary>fidbSortNullsHigh (idb.hxx:21).</summary>
    SortNullsHigh = 0x0800,
    /// <summary>fidbUnicodeFixupOn_Deprecated (idb.hxx:23).</summary>
    UnicodeFixupOnDeprecated = 0x1000,
    /// <summary>fidbCrossProduct (idb.hxx:24).</summary>
    CrossProduct = 0x2000,
    /// <summary>fidbDisallowTruncation (idb.hxx:25).</summary>
    DisallowTruncation = 0x4000,
    /// <summary>fidbNestedTable (idb.hxx:26).</summary>
    NestedTable = 0x8000,
}