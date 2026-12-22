using System.Buffers.Binary;

namespace EseNT.Core.Sorting.Internal;

/// <summary>
/// An expansion of SortDefault.nls (sortkeys.md 2): 4 bytes, the two characters another character sorts as.
/// <code>
/// +0 2 WCHAR first character
/// +2 2 WCHAR second character (it may be an expansion itself)
/// </code>
/// </summary>
internal readonly struct SortExpansion
{
    /// <summary>The size of an entry.</summary>
    public const int Size = 4;

    /// <summary>Decodes an entry.</summary>
    public SortExpansion(ReadOnlySpan<byte> entry)
    {
        First = (char)BinaryPrimitives.ReadUInt16LittleEndian(entry);
        Second = (char)BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
    }

    /// <summary>The first character.</summary>
    public char First { get; }

    /// <summary>The second character.</summary>
    public char Second { get; }
}
