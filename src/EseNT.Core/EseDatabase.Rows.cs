using System.Diagnostics.CodeAnalysis;
using EseNT.Core.BTree;
using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Keys;
using EseNT.Core.Records.Internal;
using EseNT.Core.Schema;
using EseNT.Core.Sorting;
using EseNT.Core.Storage;
using EseNT.Core.Values;

namespace EseNT.Core;

public sealed partial class EseDatabase
{
    /// <summary>Finds a table by name (case-insensitive, catalog.md 4.6).</summary>
    public bool TryFindTable(string name, [NotNullWhen(true)] out TableDef? table)
    {
        foreach (var t in _tables)
        {
            if (string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                table = t;
                return true;
            }
        }

        table = null;
        return false;
    }

    /// <summary>
    /// Returns every row of a table in primary-key (leaf chain) order, one at a time as the enumeration advances. All
    /// columns are decoded; a long value stored outside its record is returned as an <see cref="EseLongValue"/> handle and
    /// is read only when the handle is used (<see cref="EseLongValue.OpenRead"/>, <see cref="EseLongValue.GetValue"/>).
    /// Use <see cref="EseReadOptions.Materialized"/> to get every long value decoded in the row instead.
    /// </summary>
    /// <exception cref="EseUnsupportedException">The table is a template table (holds no rows) or a derived table of an ESE97 template.</exception>
    /// <exception cref="EseException">Any malformed data (raised while enumerating).</exception>
    public IEnumerable<Row> ReadRows(TableDef table) => ReadRows(table, EseReadOptions.Default);

    /// <summary>
    /// Returns the rows of a table one at a time, in primary-key order or in the order of
    /// <see cref="EseReadOptions.Index"/>, optionally bounded by <see cref="EseReadOptions.StartKey"/>,
    /// <see cref="EseReadOptions.KeyPrefix"/> and <see cref="EseReadOptions.EndKey"/>, decoding only the columns selected by <paramref name="options"/>. Unless <see cref="EseLongValueMode.Materialize"/> is selected, separated long values are
    /// left unread (they are returned as <see cref="EseLongValue"/> handles that can be streamed).
    /// </summary>
    /// <exception cref="ArgumentException">A projected column or the index does not belong to <paramref name="table"/>.</exception>
    /// <exception cref="EseUnsupportedException">The table is a template table (holds no rows) or a derived table of an ESE97 template.</exception>
    /// <exception cref="EseException">Any malformed data (raised while enumerating).</exception>
    public IEnumerable<Row> ReadRows(TableDef table, EseReadOptions options)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(options);
        int[]? projection = Prepare(table, ref options);

        if (options.Index is { } index && !table.Indexes.Contains(index))
        {
            throw new ArgumentException($"index {index.Name} is not an index of table {table.Name}", nameof(options));
        }

        return ReadRowsCore(table, options, projection);
    }

    /// <summary>
    /// Finds the row with exactly this primary key (the bytes of <see cref="Row.Key"/>, <see cref="IndexEntry.Bookmark"/> or
    /// <see cref="EseDatabase.MakeKey"/> for the primary index) by descending the tree; false when there is none.
    /// <paramref name="options"/> selects columns and the long-value mode; its index and key settings are not used.
    /// </summary>
    /// <exception cref="EseUnsupportedException">The table is a template table or a derived table of an ESE97 template.</exception>
    /// <exception cref="EseException">Any malformed data.</exception>
    public bool TryFindRow(TableDef table, ReadOnlySpan<byte> key, out Row row, EseReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        options ??= EseReadOptions.Default;
        int[]? projection = Prepare(table, ref options);
        var cursor = new BTreeCursor(this, table.PgnoFdp, table.Objid, expectLongValue: false);

        if (!cursor.Seek(key))
        {
            row = default;
            return false;
        }

        row = MakeRow(cursor, table, options, projection, Wanted(table, projection), indexKey: null);
        return true;
    }

    /// <summary>
    /// Finds the row whose primary-key columns have these values (one per key segment, in order); false when there is none.
    /// See <see cref="EseDatabase.MakeKey"/> for the value types and for what cannot be looked up this way.
    /// </summary>
    /// <exception cref="ArgumentException">The number of values differs from the number of key segments, or a value does not fit.</exception>
    /// <exception cref="EseUnsupportedException">The table has no primary index, or its key cannot be built.</exception>
    public bool TryFindRowByValues(TableDef table, out Row row, params ReadOnlySpan<object?> keyValues)
    {
        ArgumentNullException.ThrowIfNull(table);
        IndexDef primary = table.PrimaryIndex
                           ?? throw new EseUnsupportedException($"table {table.Name} has no primary index (its rows are keyed by an engine counter)");

        if (keyValues.Length != primary.Segments.Count)
        {
            throw new ArgumentException($"the primary key of {table.Name} has {primary.Segments.Count} segments; {keyValues.Length} values given", nameof(keyValues));
        }

        return TryFindRow(table, EseKey.Make(SortTable, table, primary, keyValues), out row);
    }

    /// <summary>
    /// The sorting weight table used for keys of Unicode text segments: the context's (<see cref="EseContext.SortTable"/>)
    /// unless set here. Without one such keys cannot be built; everything else works.
    /// </summary>
    public NlsSortTable? SortTable
    {
        get => field ?? _context.SortTable;
        set;
    }

    /// <summary>Builds a key as <see cref="EseKey"/> does, with this database's <see cref="SortTable"/> for Unicode text segments.</summary>
    public byte[] MakeKey(TableDef table, IndexDef index, params ReadOnlySpan<object?> values) => EseKey.Make(SortTable, table, index, values);

    /// <summary>
    /// Builds a key as <see cref="MakeKey"/> does when every segment of <paramref name="index"/> can be built
    /// (<see cref="CanMakeKey"/>); false when one cannot, for example Unicode text without a matching <see cref="SortTable"/>.
    /// </summary>
    /// <exception cref="ArgumentException">A value does not fit its key column.</exception>
    public bool TryMakeKey(TableDef table, IndexDef index, [NotNullWhen(true)] out byte[]? key, params ReadOnlySpan<object?> values)
    {
        if (!CanMakeKey(table, index))
        {
            key = null;
            return false;
        }

        key = MakeKey(table, index, values);
        return true;
    }

    /// <summary>True when <see cref="MakeKey"/> can build every segment of <paramref name="index"/>.</summary>
    public bool CanMakeKey(TableDef table, IndexDef index) => EseKey.CanMake(table, index, SortTable);

    /// <summary>
    /// The index <see cref="FindRows(TableDef, ColumnDef, object?, EseReadOptions?, bool)"/> uses to find the rows whose
    /// <paramref name="column"/> has a value (<paramref name="forNull"/>: is NULL): one that starts with the column, holds
    /// every such row and whose keys this reader can build. The primary index is preferred, then the index with the fewest
    /// segments. False when there is none (the rows are then found by a scan).
    /// </summary>
    /// <remarks>
    /// Left out: tuple and conditional indexes, an index that skips rows with NULL segments where that could hide a match,
    /// an index without the multi-valued flag on a multi-valued column (it holds first values only), and an index on
    /// Unicode text without a matching sorting weight table (<see cref="SortTable"/>).
    /// </remarks>
    public bool TryFindIndexFor(TableDef table, ColumnDef column, [NotNullWhen(true)] out IndexDef? best, bool forNull = false)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(column);
        best = null;

        foreach (IndexDef index in table.Indexes)
        {
            // A multi-valued column in an index without the Multivalued flag: only its first value is in the key.
            if (index.Segments.Count == 0 || index.Segments[0].ColumnId != column.ColumnId || index.IsConditional || index.HasTuples
                || (column.FieldFlags.HasFlag(FieldFlags.Multivalued) && !index.Fidb.HasFlag(IdbFlags.Multivalued))
                || EseKey.Obstacle(table, index, SortTable) is not null)
            {
                continue;
            }

            // An index made with IgnoreNull / IgnoreFirstNull / IgnoreAnyNull has no entry for some rows (catalog.md 2.5b).
            bool someNulls = index.Segments.Count == 1 || index.Fidb.HasFlag(IdbFlags.AllowSomeNulls);
            bool complete = forNull
                ? someNulls && index.Fidb.HasFlag(IdbFlags.AllowFirstNull) && index.Fidb.HasFlag(IdbFlags.AllowAllNulls)
                : someNulls;

            bool primary = index.Fidb.HasFlag(IdbFlags.Primary);
            bool bestPrimary = best is not null && best.Fidb.HasFlag(IdbFlags.Primary);

            if (complete && (best is null || (primary && !bestPrimary)
                                          || (primary == bestPrimary && index.Segments.Count < best.Segments.Count)))
            {
                best = index;
            }
        }

        return best is not null;
    }

    /// <summary>
    /// Returns the rows whose <paramref name="column"/> equals <paramref name="value"/> (null: the rows where it is NULL),
    /// one at a time. An index that starts with the column is used when there is one
    /// (<see cref="TryFindIndexFor"/>), else every row is read and compared. For a multi-valued column a row matches when
    /// any of its values does, and is returned once; null matches a row that has no value in it.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="column">A column of the table.</param>
    /// <param name="value">
    /// The value: the type the reader returns for the column, or one convertible to it. Text for a code page 1252 column
    /// must consist of characters of that code page; for a column of any other code page than 1252 and 1200 the value is an
    /// <see cref="EseRawText"/>.
    /// </param>
    /// <param name="options">Columns and long-value mode of the rows returned; its index and key bounds are not used. Null: the defaults.</param>
    /// <param name="exact">
    /// True (default): the stored value must be equal (text: the same characters; binary: the same bytes), whichever way
    /// the rows are found. False: rows are matched as the index compares them - text as its locale and flags say (the
    /// engine default ignores case, kana type and width), any value by its beginning up to the index's key size - and an
    /// index is required.
    /// </param>
    /// <exception cref="ArgumentException">The column is not a column of the table, or the value cannot be a value of the column.</exception>
    /// <exception cref="EseUnsupportedException"><paramref name="exact"/> is false and no index can be used.</exception>
    public IEnumerable<Row> FindRows(TableDef table, ColumnDef column, object? value, EseReadOptions? options = null, bool exact = true)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(column);

        if (!table.Columns.Contains(column))
        {
            throw new ArgumentException($"column {column.Name} is not a column of table {table.Name}", nameof(column));
        }

        if (value is EseLongValue lv)
        {
            value = lv.GetValue();
        }

        EseReadOptions result = (options ?? EseReadOptions.Default) with { Index = null, StartKey = null, KeyPrefix = null, EndKey = null };

        if (!TryFindIndexFor(table, column, out IndexDef? index, forNull: value is null) && !exact)
        {
            throw new EseUnsupportedException($"no index of table {table.Name} can be used to compare column {column.Name}; only exact matching is possible");
        }

        // Both check that the value can be a value of the column, before anything is read: MakeKey when an index is used,
        // ExactForm also when the rows are found by a scan.
        byte[]? prefix = index is null ? null : MakeKey(table, index, value);
        byte[]? wanted = value is null ? null : EseKey.ExactForm(column, value);
        return FindRowsCore(table, column, wanted, result, exact, index, prefix);
    }

    /// <summary><see cref="FindRows(TableDef, ColumnDef, object?, EseReadOptions?, bool)"/> by column name (case-insensitive).</summary>
    /// <exception cref="ArgumentException">The table has no such column.</exception>
    public IEnumerable<Row> FindRows(TableDef table, string columnName, object? value, EseReadOptions? options = null, bool exact = true)
    {
        ArgumentNullException.ThrowIfNull(table);

        if (!table.TryFindColumn(columnName, out ColumnDef? column))
        {
            throw new ArgumentException($"table {table.Name} has no column {columnName}", nameof(columnName));
        }

        return FindRows(table, column, value, options, exact);
    }

    private IEnumerable<Row> FindRowsCore(TableDef table, ColumnDef column, byte[]? wanted, EseReadOptions result, bool exact, IndexDef? index, byte[]? prefix)
    {
        // Candidates are read with the one column only; a match is then fetched as the caller wants it.
        var candidates = new EseReadOptions { Columns = [column], Index = index is not null && !index.Fidb.HasFlag(IdbFlags.Primary) ? index : null, KeyPrefix = prefix };
        HashSet<string>? seen = index is not null && index.Fidb.HasFlag(IdbFlags.Multivalued) ? [] : null;

        foreach (Row candidate in ReadRows(table, candidates))
        {
            if ((exact || index is null) && !ValueMatches(column, candidate.Values[0], wanted))
            {
                continue;
            }

            if (seen is not null && !seen.Add(Convert.ToHexString(candidate.Key)))
            {
                continue;
            }

            if (TryFindRow(table, candidate.Key, out Row row, result))
            {
                yield return row;
            }
        }
    }

    /// <summary>Exact equality of a stored value (any of the values of a multi-valued column) and the wanted one (<see cref="EseKey.ExactForm"/>; null: NULL).</summary>
    private static bool ValueMatches(ColumnDef column, object? stored, byte[]? wanted) => stored switch
    {
        null => wanted is null,

        // A multi-valued column without a value is an empty array.
        object?[] many when wanted is null => many.All(static v => v is null),
        object?[] many => many.Any(v => v is not null && ValueMatches(column, v, wanted)),
        _ => wanted is not null && EseKey.ExactForm(column, stored).AsSpan().SequenceEqual(wanted),
    };

    /// <summary>
    /// Returns the entries of an index in key order without fetching rows: key and bookmark (<see cref="TryFindRow"/> takes the
    /// bookmark). Optional bounds as in <see cref="EseReadOptions.StartKey"/>, <see cref="EseReadOptions.KeyPrefix"/> and
    /// <see cref="EseReadOptions.EndKey"/>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="index"/> is not an index of <paramref name="table"/>.</exception>
    /// <exception cref="EseException">Any malformed data (raised while enumerating).</exception>
    public IEnumerable<IndexEntry> ReadIndex(TableDef table, IndexDef index, byte[]? startKey = null, byte[]? keyPrefix = null, byte[]? endKey = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(index);
        ThrowIfDisposed();

        if (!table.Indexes.Contains(index))
        {
            throw new ArgumentException($"index {index.Name} is not an index of table {table.Name}", nameof(index));
        }

        if (table.ObjectFlags.HasFlag(ObjectFlags.TableTemplate))
        {
            throw new EseUnsupportedException($"table {table.Name} is a template table; it holds no rows");
        }

        return ReadIndexCore(table, index, new KeyRange(startKey, keyPrefix, endKey));
    }

    /// <summary>Bounds of a key-ordered read (<see cref="EseReadOptions.StartKey"/>, KeyPrefix, EndKey).</summary>
    private readonly record struct KeyRange(byte[]? StartKey, byte[]? Prefix, byte[]? EndKey)
    {
        /// <summary>Where to seek: the greater of the start key and the prefix; null for the beginning of the tree.</summary>
        public byte[]? Start => StartKey is null || (Prefix is not null && Prefix.AsSpan().SequenceCompareTo(StartKey) > 0) ? Prefix : StartKey;

        /// <summary>False for the first key past the range (keys arrive in order, so the read ends there).</summary>
        public bool Contains(ReadOnlySpan<byte> key) =>
            (Prefix is null || key.StartsWith(Prefix))
            && (EndKey is null || key.SequenceCompareTo(EndKey) <= 0 || key.StartsWith(EndKey));
    }

    private IEnumerable<IndexEntry> ReadIndexCore(TableDef table, IndexDef index, KeyRange range)
    {
        bool primary = index.Fidb.HasFlag(IdbFlags.Primary);
        (uint root, uint objid) = primary ? (table.PgnoFdp, table.Objid) : (index.PgnoFdp, index.Objid);
        var cursor = new BTreeCursor(this, root, objid, expectLongValue: false, uniqueKeys: primary);

        bool more = Start(cursor, range.Start);

        while (more)
        {
            if (!range.Contains(cursor.Key))
            {
                yield break;
            }

            byte[] key = cursor.Key.ToArray();
            yield return new IndexEntry(key, primary ? key : cursor.Data.ToArray());
            more = Advance(cursor, first: false);
        }
    }

    /// <summary>Checks that the rows of <paramref name="table"/> can be read and resolves the projection to column positions.</summary>
    private int[]? Prepare(TableDef table, ref EseReadOptions options)
    {
        ThrowIfDisposed();

        if (table.ObjectFlags.HasFlag(ObjectFlags.TableTemplate))
        {
            throw new EseUnsupportedException($"table {table.Name} is a template table; it holds no rows");
        }

        if (table.IsEse97Derived)
        {
            throw new EseUnsupportedException(
                $"table {table.Name} derives from an ESE97 template (template columns lack ffieldTemplateColumnESE98): " +
                "its tagged-column derived-bit rule is not implemented (record.md 4.x); refusing instead of returning wrong values");
        }

        if (options.Columns is not { } columns)
        {
            return null;
        }

        // Copied once: the rows must not change when the caller changes its list afterwards.
        columns = [.. columns];
        options = options with { Columns = columns };
        int[] projection = new int[columns.Count];

        for (int i = 0; i < columns.Count; i++)
        {
            int index = table.Columns.IndexOf(columns[i]);

            if (index < 0)
            {
                throw new ArgumentException($"column {columns[i]?.Name} is not a column of table {table.Name}", nameof(options));
            }

            projection[i] = index;
        }

        return projection;
    }

    private static bool[]? Wanted(TableDef table, int[]? projection)
    {
        if (projection is null)
        {
            return null;
        }

        bool[] wanted = new bool[table.Columns.Count];

        foreach (int index in projection)
        {
            wanted[index] = true;
        }

        return wanted;
    }

    private IEnumerable<Row> ReadRowsCore(TableDef table, EseReadOptions options, int[]? projection)
    {
        bool[]? wanted = Wanted(table, projection);
        var cursor = new BTreeCursor(this, table.PgnoFdp, table.Objid, expectLongValue: false);
        var range = new KeyRange(options.StartKey, options.KeyPrefix, options.EndKey);

        if (options.Index is not { } index || index.Fidb.HasFlag(IdbFlags.Primary))
        {
            bool more = Start(cursor, range.Start);

            while (more && range.Contains(cursor.Key))
            {
                yield return MakeRow(cursor, table, options, projection, wanted, indexKey: null);
                more = Advance(cursor, first: false);
            }

            yield break;
        }

        // Secondary index order: every entry's data is the primary key of its row (keys.md 2.7).
        foreach (IndexEntry entry in ReadIndexCore(table, index, range))
        {
            ThrowIfDisposed();

            if (!cursor.Seek(entry.Bookmark))
            {
                throw new EseCorruptException(
                    $"table {table.Name} index {index.Name}: no row with the bookmark {Convert.ToHexString(entry.Bookmark)} of key {Convert.ToHexString(entry.Key)}");
            }

            yield return MakeRow(cursor, table, options, projection, wanted, entry.Key);
        }
    }

    /// <summary>Positions a cursor on the first node (no key) or on the first node at or after <paramref name="key"/>.</summary>
    private bool Start(BTreeCursor cursor, byte[]? key)
    {
        if (key is null)
        {
            return Advance(cursor, first: true);
        }

        ThrowIfDisposed();
        cursor.Seek(key);
        return cursor.HasCurrent;
    }

    private bool Advance(BTreeCursor cursor, bool first)
    {
        ThrowIfDisposed();
        return first ? cursor.MoveFirst() : cursor.MoveNext();
    }

    private Row MakeRow(BTreeCursor cursor, TableDef table, EseReadOptions options, int[]? projection, bool[]? wanted, byte[]? indexKey)
    {
        try
        {
            bool defer = options.LongValues == EseLongValueMode.Deferred;
            object?[] all = RecordDecoder.Decode(this, table, cursor.Data, wanted, defer);
            byte[] key = cursor.Key.ToArray();

            if (projection is null)
            {
                return new Row(table, key, all) { IndexKey = indexKey };
            }

            var values = new object?[projection.Length];

            for (int i = 0; i < projection.Length; i++)
            {
                values[i] = all[projection[i]];
            }

            return new Row(table, key, values, options.Columns) { IndexKey = indexKey };
        }
        catch (Exception ex) when (EseGuard.IsBackstop(ex))
        {
            throw EseGuard.Convert(Diagnostics, ex);
        }
    }
}