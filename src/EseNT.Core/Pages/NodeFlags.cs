namespace EseNT.Core.Pages;

/// <summary>Node (key/data) flags, the three bits of a tag's flags (fND*, src\inc\node.hxx:247-249; btree.md 2.2).</summary>
[Flags]
public enum NodeFlags : byte
{
    /// <summary>fNDVersion (node.hxx:247).</summary>
    Version = 0x01,
    /// <summary>fNDDeleted (node.hxx:248).</summary>
    Deleted = 0x02,
    /// <summary>fNDCompressed (node.hxx:249): the node stores a key prefix length.</summary>
    Compressed = 0x04,
}