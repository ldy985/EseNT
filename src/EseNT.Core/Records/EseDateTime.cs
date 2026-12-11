using System.Globalization;

namespace EseNT.Core.Records;

/// <summary>
/// A JET_coltypDateTime value exactly as stored: the 8 bytes are an IEEE-754 double (an OLE Automation date: days since
/// 1899-12-30, negative values keep the time of day positive). The engine stores any 8 bytes; it does not validate them, so
/// the value can be NaN, infinite, or outside the range of <see cref="System.DateTime"/>. This type keeps the raw bits and
/// offers a conversion that never throws and loses nothing the double can represent (up to the 100 ns tick).
/// </summary>
/// <param name="Bits">The 8 stored bytes read as a little-endian unsigned integer (the double's bit pattern).</param>
public readonly record struct EseDateTime(ulong Bits)
{
    private const long OleEpochTicks = 599264352000000000L; // 1899-12-30T00:00:00 in DateTime ticks
    private const long TicksPerDay = 864000000000L;

    /// <summary>The stored double.</summary>
    public double Value => BitConverter.UInt64BitsToDouble(Bits);

    /// <summary>
    /// Converts to ticks (100 ns since 0001-01-01). The integer day part is exact; the fractional part (the double minus its
    /// integer part, which is exact in binary floating point) is multiplied by 864e9 ticks per day and rounded to the nearest
    /// tick. Returns false for NaN, infinities, and values outside DateTime's range (never throws).
    /// </summary>
    public bool TryGetTicks(out long ticks)
    {
        ticks = 0;
        double v = Value;
        if (!double.IsFinite(v))
        {
            return false;
        }

        double n = Math.Truncate(v);
        if (Math.Abs(n) > 4.0e6)
        {
            return false;
        }

        double frac = Math.Abs(v - n); // OLE: the time of day is the absolute fractional part, also for negative dates
        long total = OleEpochTicks + ((long)n * TicksPerDay) + (long)Math.Round(frac * TicksPerDay, MidpointRounding.ToEven);
        if (total < 0 || total > DateTime.MaxValue.Ticks)
        {
            return false;
        }

        ticks = total;
        return true;
    }

    /// <summary>Converts to <see cref="System.DateTime"/> (Kind Unspecified) when representable; otherwise null. Never throws.</summary>
    public DateTime? ToDateTime() => TryGetTicks(out long t) ? new DateTime(t, DateTimeKind.Unspecified) : null;

    /// <summary>"yyyy-MM-ddTHH:mm:ss.fffffff" when representable, otherwise the empty string.</summary>
    public string Iso => ToDateTime() is DateTime d ? d.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture) : string.Empty;

    /// <inheritdoc />
    public override string ToString() => Iso.Length > 0 ? Iso : $"oa:0x{Bits:x16} ({Value.ToString("R", CultureInfo.InvariantCulture)})";
}