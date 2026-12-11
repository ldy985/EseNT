namespace EseNT.Core.Records;

/// <summary>
/// Flag bits in the offset word of a TAGFLD (the offset is masked with 0x1fff on small and 0x7fff on large pages, tagfld.hxx:181-183,
/// 243-245): fDerived (tagfld.hxx:177), fNullSmallPage (tagfld.hxx:178), fExtendedInfo (tagfld.hxx:182, 244; 0x4000 on small pages, none on large pages).
/// </summary>
[Flags]
public enum TagfldFlags : ushort
{
    /// <summary>fNullSmallPage (tagfld.hxx:178): the column is NULL, overriding its default.</summary>
    NullSmallPage = 0x2000,
    /// <summary>fExtendedInfo (tagfld.hxx:182, 244): the value starts with a header byte (small pages; large pages always have one).</summary>
    ExtendedInfo = 0x4000,
    /// <summary>fDerived (tagfld.hxx:177): the column is derived from a template table.</summary>
    Derived = 0x8000,
}