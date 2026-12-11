namespace EseNT.Core.Pages;

/// <summary>
/// Page flags, PGHDR fFlags at offset 0x24 (a ULONG); fPage* of src\inc\cpage.hxx:676-724 (the obsolete 0x0100 and 0x0200 are not
/// defined there).
/// </summary>
[Flags]
public enum PageFlags : uint
{
    /// <summary>fPagePrimary (cpage.hxx:685): the page belongs to a primary (data) tree; no bit.</summary>
    Primary = 0x0000,
    /// <summary>fPageRoot (cpage.hxx:676).</summary>
    Root = 0x0001,
    /// <summary>fPageLeaf (cpage.hxx:677).</summary>
    Leaf = 0x0002,
    /// <summary>fPageParentOfLeaf (cpage.hxx:678).</summary>
    ParentOfLeaf = 0x0004,
    /// <summary>fPageEmpty (cpage.hxx:681).</summary>
    Empty = 0x0008,
    /// <summary>fPageRepair (cpage.hxx:682).</summary>
    Repair = 0x0010,
    /// <summary>fPageSpaceTree (cpage.hxx:686).</summary>
    SpaceTree = 0x0020,
    /// <summary>fPageIndex (cpage.hxx:687).</summary>
    Index = 0x0040,
    /// <summary>fPageLongValue (cpage.hxx:688).</summary>
    LongValue = 0x0080,
    /// <summary>fPageNonUniqueKeys (cpage.hxx:693).</summary>
    NonUniqueKeys = 0x0400,
    /// <summary>fPageNewRecordFormat (cpage.hxx:696).</summary>
    NewRecordFormat = 0x0800,
    /// <summary>fPageNewChecksumFormat (cpage.hxx:703).</summary>
    NewChecksumFormat = 0x2000,
    /// <summary>fPageScrubbed (cpage.hxx:708).</summary>
    Scrubbed = 0x4000,
    /// <summary>maskFlushType (cpage.hxx:713): the two bits holding the flush type, not flags.</summary>
    FlushTypeMask = 0x18000,
    /// <summary>fPagePreInit (cpage.hxx:719).</summary>
    PreInit = 0x20000,
    /// <summary>fPageFDPDelete (cpage.hxx:724).</summary>
    FdpDelete = 0x40000,
}