using EseNT.Core.Enums;

namespace EseNT.Core.Redo.Internal;

/// <summary>
/// One node of a page image: full key (prefix applied), data and node flags (fNDVersion, fNDDeleted, fNDCompressed; btree.md 2.2). Prefix compression is not reproduced on write (logical equivalence only).
/// </summary>
internal sealed class PageNode
{
    public required byte[] Key { get; init; }
    public required byte[] Data { get; set; }
    public NodeFlags Flags { get; set; }
}