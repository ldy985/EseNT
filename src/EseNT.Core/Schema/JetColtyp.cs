namespace EseNT.Core.Schema;

/// <summary>JET_coltyp values (published/inc/jethdr.w:5451-5501, checked against the header: Nil 0 .. UnsignedLongLong 18; catalog.md 2.4, record.md 3.1). The native type is JET_COLTYP, an unsigned long (jethdr.w:114).</summary>
public enum JetColtyp : uint
{
    /// <summary>Nil.</summary>
    Nil = 0,
    /// <summary>Bit, 1 byte.</summary>
    Bit = 1,
    /// <summary>UnsignedByte, 1 byte.</summary>
    UnsignedByte = 2,
    /// <summary>Short, 2 bytes.</summary>
    Short = 3,
    /// <summary>Long, 4 bytes.</summary>
    Long = 4,
    /// <summary>Currency, 8 bytes, int64 scaled value.</summary>
    Currency = 5,
    /// <summary>IEEESingle, 4 bytes.</summary>
    IEEESingle = 6,
    /// <summary>IEEEDouble, 8 bytes.</summary>
    IEEEDouble = 7,
    /// <summary>DateTime, OLE automation date, 8 bytes.</summary>
    DateTime = 8,
    /// <summary>Binary (fixed or variable).</summary>
    Binary = 9,
    /// <summary>Text (fixed or variable).</summary>
    Text = 10,
    /// <summary>LongBinary (LV-capable).</summary>
    LongBinary = 11,
    /// <summary>LongText (LV-capable).</summary>
    LongText = 12,
    /// <summary>SLV, obsolete.</summary>
    Slv = 13,
    /// <summary>UnsignedLong, 4 bytes.</summary>
    UnsignedLong = 14,
    /// <summary>LongLong, 8 bytes.</summary>
    LongLong = 15,
    /// <summary>GUID, 16 bytes.</summary>
    Guid = 16,
    /// <summary>UnsignedShort, 2 bytes.</summary>
    UnsignedShort = 17,
    /// <summary>UnsignedLongLong, 8 bytes.</summary>
    UnsignedLongLong = 18,
}