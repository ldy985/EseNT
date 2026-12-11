using EseNT.Core.Schema;
using EseNT.Core.Values.Internal;

namespace EseNT.Core.Values;

/// <summary>One row of a table: primary key bytes and decoded column values in table column order.</summary>
/// <param name="Table">Owning table.</param>
/// <param name="Key">Leaf key of the primary index (normalized key, not used to rebuild values).</param>
/// <param name="Values">Column values; index i corresponds to <c>Columns[i]</c> (<c>Table.Columns[i]</c> unless the read was projected).</param>
/// <param name="Projection">The columns <paramref name="Values"/> holds when the read was projected; null when it holds every column.</param>
public readonly record struct Row(TableDef Table, byte[] Key, object?[] Values, IReadOnlyList<ColumnDef>? Projection = null)
{
    /// <summary>The columns of <see cref="Values"/>, in the same order: the projection, or all columns of the table.</summary>
    public IReadOnlyList<ColumnDef> Columns => Projection ?? Table.Columns;

    /// <summary>The key of the index entry this row was reached through; null when the rows were read in primary order.</summary>
    public byte[]? IndexKey { get; init; }

    /// <summary>Value by position in <see cref="Columns"/>.</summary>
    public object? this[int ordinal] => Values[ordinal];

    /// <summary>Value by column name (case-insensitive).</summary>
    /// <exception cref="ArgumentException">The row has no such column (unknown, or left out by the projection).</exception>
    public object? this[string name] => Values[GetOrdinal(name)];

    /// <summary>Position of a column in <see cref="Columns"/> by name (case-insensitive); false when the row does not have it.</summary>
    public bool TryGetOrdinal(string name, out int ordinal)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Projection is null)
        {
            ordinal = Table.GetOrdinal(name);
            return ordinal >= 0;
        }

        for (ordinal = 0; ordinal < Projection.Count; ordinal++)
        {
            if (string.Equals(Projection[ordinal].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        ordinal = -1;
        return false;
    }

    /// <summary>Position of a column in <see cref="Columns"/> by name (case-insensitive).</summary>
    /// <exception cref="ArgumentException">The row has no such column (unknown, or left out by the projection).</exception>
    public int GetOrdinal(string name) => TryGetOrdinal(name, out int ordinal)
        ? ordinal
        : throw new ArgumentException($"table {Table.Name}: the row has no column '{name}'", nameof(name));

    /// <summary>True when the column is NULL (no value and no default).</summary>
    public bool IsNull(string name) => Values[GetOrdinal(name)] is null;

    /// <summary>
    /// The value of a column as <typeparamref name="T"/>. NULL gives null when T can hold it (a reference type or
    /// <c>Nullable</c>), otherwise it throws. A deferred long value is read and decoded first (unless T is
    /// <see cref="EseLongValue"/> or object). Numbers convert to other numeric types with a range check;
    /// <see cref="EseDateTime"/> converts to <see cref="DateTime"/>. Nothing lossy is done: text the reader returns as
    /// <see cref="EseRawText"/> is not turned into a string.
    /// </summary>
    /// <exception cref="InvalidCastException">The value cannot be represented as T, is NULL for a non-nullable T, or is multi-valued (use <see cref="GetValues"/>).</exception>
    /// <exception cref="OverflowException">A number outside the range of T.</exception>
    public T? Get<T>(string name) => Get<T>(GetOrdinal(name));

    /// <inheritdoc cref="Get{T}(string)"/>
    public T? Get<T>(int ordinal)
    {
        object? v = Values[ordinal];
        if (v is EseLongValue lv && typeof(T) != typeof(EseLongValue) && typeof(T) != typeof(object))
        {
            v = lv.GetValue();
        }

        return RowValue.To<T>(v, Columns[ordinal]);
    }

    /// <summary>Text column as a string (null when NULL).</summary>
    public string? GetString(string name) => Get<string>(name);

    /// <summary>Binary column as bytes (null when NULL); a deferred long value is read completely.</summary>
    public byte[]? GetBytes(string name) => Get<byte[]>(name);

    /// <summary>Integer column as Int32 (null when NULL).</summary>
    public int? GetInt32(string name) => Get<int?>(name);

    /// <summary>Integer column as Int64 (null when NULL).</summary>
    public long? GetInt64(string name) => Get<long?>(name);

    /// <summary>DateTime column (null when NULL).</summary>
    public DateTime? GetDateTime(string name) => Get<DateTime?>(name);

    /// <summary>GUID column (null when NULL).</summary>
    public Guid? GetGuid(string name) => Get<Guid?>(name);

    /// <summary>
    /// A stream over a binary or long column: chunk by chunk for a deferred long value, otherwise over the bytes already in
    /// the row. Null when the column is NULL.
    /// </summary>
    /// <exception cref="InvalidCastException">The value is neither bytes nor a deferred long value (for example decoded text).</exception>
    public Stream? OpenStream(string name)
    {
        int ordinal = GetOrdinal(name);
        return Values[ordinal] switch
        {
            null => null,
            EseLongValue lv => lv.OpenRead(),
            byte[] bytes => new MemoryStream(bytes, writable: false),
            EseRawText raw => new MemoryStream(raw.Bytes, writable: false),
            var other => throw new InvalidCastException($"column {Columns[ordinal].Name}: a {other.GetType().Name} value has no byte stream"),
        };
    }

    /// <summary>
    /// All instances of a column: several for a multi-valued column, one for a single value, none for NULL. Deferred long
    /// values stay <see cref="EseLongValue"/> handles.
    /// </summary>
    public IReadOnlyList<object?> GetValues(string name) => Values[GetOrdinal(name)] switch
    {
        null => [],
        object?[] many => many,
        var one => [one],
    };
}