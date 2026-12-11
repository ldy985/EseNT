namespace EseNT.Core.Schema;

/// <summary>One segment of an index key (catalog.md 2.5a, 4.3).</summary>
/// <param name="ColumnId">Column id (template bit 0x80000000 may be set).</param>
/// <param name="Ascending">False when the segment is descending (bFlags 0x40).</param>
public readonly record struct IndexSegment(uint ColumnId, bool Ascending);