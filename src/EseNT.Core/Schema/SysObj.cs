namespace EseNT.Core.Schema;

/// <summary>Catalog object type, the Type column of MSysObjects (SYSOBJ is a USHORT, src\inc\cat.hxx:27; sysobj*, cat.hxx:28-33; 6 and 7 are obsolete, cat.hxx:34-35).</summary>
public enum SysObj : ushort
{
    /// <summary>sysobjNil (cat.hxx:28).</summary>
    Nil = 0,
    /// <summary>sysobjTable (cat.hxx:29).</summary>
    Table = 1,
    /// <summary>sysobjColumn (cat.hxx:30).</summary>
    Column = 2,
    /// <summary>sysobjIndex (cat.hxx:31).</summary>
    Index = 3,
    /// <summary>sysobjLongValue (cat.hxx:32).</summary>
    LongValue = 4,
    /// <summary>sysobjCallback (cat.hxx:33).</summary>
    Callback = 5,
    /// <summary>sysobjSLVAvail (cat.hxx:34, obsolete, commented out in the source).</summary>
    SlvAvailObsolete = 6,
    /// <summary>sysobjSLVOwnerMap (cat.hxx:35, obsolete, commented out in the source).</summary>
    SlvOwnerMapObsolete = 7,
}