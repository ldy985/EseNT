using EseNT.Core.Schema;

namespace EseNT.Core.Values.Internal;

/// <summary>Conversions behind <see cref="Row.Get{T}(string)"/>.</summary>
internal static class RowValue
{
    public static T? To<T>(object? v, ColumnDef column)
    {
        if (v is null)
        {
            return default(T) is null
                ? default
                : throw new InvalidCastException($"column {column.Name} is NULL; ask for a nullable type");
        }

        if (v is T exact)
        {
            return exact;
        }

        Type target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        if (v is object?[])
        {
            throw new InvalidCastException($"column {column.Name} holds several values; use GetValues");
        }

        if (target == typeof(DateTime) && v is EseDateTime date)
        {
            return date.TryGetTicks(out long ticks)
                ? (T)(object)new DateTime(ticks, DateTimeKind.Unspecified)
                : throw new InvalidCastException($"column {column.Name}: the stored date {date.Value:R} is outside the range of DateTime");
        }

        if (IsNumber(target) && IsNumber(v.GetType()))
        {
            return (T)Convert.ChangeType(v, target, System.Globalization.CultureInfo.InvariantCulture);
        }

        throw new InvalidCastException($"column {column.Name} ({column.Coltyp}): a {v.GetType().Name} value cannot be read as {target.Name}");
    }

    private static bool IsNumber(Type t) => Type.GetTypeCode(t) is >= TypeCode.SByte and <= TypeCode.Decimal && !t.IsEnum;
}