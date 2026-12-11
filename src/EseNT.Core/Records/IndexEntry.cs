namespace EseNT.Core.Records;

/// <summary>One entry of an index: the normalized index key and the primary key (bookmark) of the row it points to.</summary>
/// <param name="Key">Normalized index key bytes (keys.md 2.1).</param>
/// <param name="Bookmark">Primary key of the row (<see cref="Row.Key"/>); for the primary index the same bytes as <paramref name="Key"/>.</param>
public readonly record struct IndexEntry(byte[] Key, byte[] Bookmark);