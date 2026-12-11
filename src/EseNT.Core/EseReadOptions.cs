using EseNT.Core.Enums;
using EseNT.Core.Records;
using EseNT.Core.Schema;
using EseNT.Core.Values;

namespace EseNT.Core;

/// <summary>Options of one row enumeration.</summary>
public sealed record EseReadOptions
{
    /// <summary>
    /// Columns to decode, in the order wanted (columns of the table being read). Null (default) decodes every column.
    /// With a projection <see cref="Row.Values"/> holds only these columns, in this order; the others are not decoded and
    /// their long values are not read.
    /// </summary>
    public IReadOnlyList<ColumnDef>? Columns { get; init; }

    /// <summary>
    /// Index that gives the order of the rows. Null (default) or the primary index: primary-key order. A secondary index:
    /// rows come in the order of its entries and each is fetched by its bookmark; a row appears once per entry (several
    /// times for a multi-valued key column, not at all when the index leaves it out), and <see cref="Row.IndexKey"/> is set.
    /// </summary>
    public IndexDef? Index { get; init; }

    /// <summary>
    /// Start at the first entry whose key (of <see cref="Index"/>, or the primary key) is greater than or equal to these
    /// bytes (<see cref="EseDatabase.MakeKey"/>). Null: start at the beginning (or at <see cref="KeyPrefix"/>). With both set, the
    /// read starts at the greater of the two.
    /// </summary>
    public byte[]? StartKey { get; init; }

    /// <summary>
    /// Return only entries whose key starts with these bytes, and stop at the first that does not. A key made from whole
    /// leading segments (<see cref="EseDatabase.MakeKey"/>) selects exactly the rows with those values.
    /// </summary>
    public byte[]? KeyPrefix { get; init; }

    /// <summary>
    /// Inclusive upper bound: stop at the first entry whose key is greater than these bytes. A key that starts with them is
    /// not greater, so a key made from whole leading segments (<see cref="EseDatabase.MakeKey"/>) includes every row with those values.
    /// </summary>
    public byte[]? EndKey { get; init; }

    /// <summary>How separated long values are returned. Default: <see cref="EseLongValueMode.Deferred"/>.</summary>
    public EseLongValueMode LongValues { get; init; } = EseLongValueMode.Deferred;

    /// <summary>Every column, separated long values deferred: what <see cref="EseDatabase.ReadRows(TableDef)"/> does.</summary>
    public static EseReadOptions Default { get; } = new();

    /// <summary>Every column, every long value read completely and decoded (no <see cref="EseLongValue"/> handles in the rows).</summary>
    public static EseReadOptions Materialized { get; } = new() { LongValues = EseLongValueMode.Materialize };
}