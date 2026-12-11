using System.Diagnostics.CodeAnalysis;
using EseNT.Core.Enums;

namespace EseNT.Core.Schema;

/// <summary>Table definition built from the catalog (catalog.md 2.3, 4.2).</summary>
public sealed class TableDef
{
    /// <summary>Table name.</summary>
    public required string Name { get; init; }

    /// <summary>Table objid (catalog Id of the table record).</summary>
    public required uint Objid { get; init; }

    /// <summary>pgnoFDP of the primary index tree, which holds the rows.</summary>
    public required uint PgnoFdp { get; init; }

    /// <summary>JET_bitObject* flags.</summary>
    public required ObjectFlags ObjectFlags { get; init; }

    /// <summary>Catalog LVChunkMax (fid 12 of the table record); 0 means the default formula (longvalue.md 4.2).</summary>
    public int LvChunkMax { get; init; }  // catalog column LVChunkMax is JET_coltypLong (LONG), cat.hxx MSO definition

    /// <summary>Columns, sorted by column id (fixed, then variable, then tagged).</summary>
    public List<ColumnDef> Columns { get; } = new();

    /// <summary>
    /// Deleted-column stubs (catalog column rows with coltyp Nil, named JetStub_*; cat.cxx:3606-3633). The engine skips them;
    /// so does the reader. Listed only for diagnostics. Their column ids stay reserved: surviving columns keep their catalog
    /// ids and fixed offsets.
    /// </summary>
    public List<ColumnDef> DeletedColumns { get; } = new();

    /// <summary>Indexes, primary first.</summary>
    public List<IndexDef> Indexes { get; } = new();

    /// <summary>
    /// True when the table has no primary index (a "sequential" table, cat.cxx:8540-8553). Its rows live in the tree rooted at
    /// <see cref="PgnoFdp"/> and are keyed by an engine-generated 8-byte record id (DBK); order is insertion order.
    /// </summary>
    public bool IsSequential => PrimaryIndex is null;

    /// <summary>
    /// True for a derived table whose template has ESE97-format columns (a template column without ffieldTemplateColumnESE98,
    /// cat.cxx:6515-6518). Its records carry no fDerived bit on template tagged columns (tagfld.hxx:284-289, rec.hxx:257-270);
    /// this reader does not implement that rule and refuses to read the rows (fail closed).
    /// </summary>
    public bool IsEse97Derived { get; set; }

    /// <summary>Root pgno of the LV tree (catalog type 4 record), or 0 when the table has no LV tree.</summary>
    public uint LvPgnoFdp { get; set; }

    /// <summary>Objid of the LV tree (catalog type 4 record Id), or 0.</summary>
    public uint LvObjid { get; set; }

    /// <summary>TemplateTable name (catalog fid 130) of a derived table, or null.</summary>
    public string? TemplateName { get; init; }

    private Dictionary<string, int>? _ordinals;

    /// <summary>The primary index, or null for a sequential table.</summary>
    public IndexDef? PrimaryIndex => Indexes.FirstOrDefault(static i => i.Fidb.HasFlag(IdbFlags.Primary));

    /// <summary>Position of a column in <see cref="Columns"/> by name (case-insensitive, as in the engine), or -1.</summary>
    public int GetOrdinal(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Dictionary<string, int> map = LazyInitializer.EnsureInitialized(ref _ordinals, () =>
        {
            var d = new Dictionary<string, int>(Columns.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Columns.Count; i++)
            {
                d.TryAdd(Columns[i].Name, i);
            }

            return d;
        });
        return map.TryGetValue(name, out int ordinal) ? ordinal : -1;
    }

    /// <summary>Finds a column by name (case-insensitive).</summary>
    public bool TryFindColumn(string name, [NotNullWhen(true)] out ColumnDef? column)
    {
        int ordinal = GetOrdinal(name);
        column = ordinal >= 0 ? Columns[ordinal] : null;
        return column is not null;
    }

    /// <summary>Finds an index by name (case-insensitive).</summary>
    public bool TryFindIndex(string name, [NotNullWhen(true)] out IndexDef? index)
    {
        foreach (IndexDef i in Indexes)
        {
            if (string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                return true;
            }
        }

        index = null;
        return false;
    }

    /// <summary>Finds a column by id (template bit included for inherited columns).</summary>
    public bool TryGetColumn(uint id, [NotNullWhen(true)] out ColumnDef? column)
    {
        foreach (var c in Columns)
        {
            if (c.ColumnId == id)
            {
                column = c;
                return true;
            }
        }

        column = null;
        return false;
    }
}