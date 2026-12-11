namespace EseNT.Core.Storage;

/// <summary>
/// LOGTIME (daedef.hxx:2209-2230), 8 bytes, packed:
/// <code>
/// +0 1 BYTE bSeconds
/// +1 1 BYTE bMinutes
/// +2 1 BYTE bHours
/// +3 1 BYTE bDay
/// +4 1 BYTE bMonth            stored 1-based (dbheader.md 2.0)
/// +5 1 BYTE bYear             year - 1900
/// +6 1 BYTE fTimeIsUTC:1, bMillisecondsLow:7
/// +7 1 BYTE fReserved:1 (fOSSnapshot), bMillisecondsHigh:3, fUnused:4
/// </code>
/// Two values are equal when their 8 bytes are equal.
/// </summary>
public readonly record struct LogTime
{
    /// <summary>Size of a LOGTIME in bytes.</summary>
    public const int Size = 8;

    private readonly byte _utcAndMillisecondsLow;
    private readonly byte _reservedAndMillisecondsHigh;

    /// <summary>Reads a LOGTIME from its 8 bytes.</summary>
    public LogTime(ReadOnlySpan<byte> logtime)
    {
        Seconds = logtime[0];
        Minutes = logtime[1];
        Hours = logtime[2];
        Day = logtime[3];
        Month = logtime[4];
        Year = logtime[5];
        _utcAndMillisecondsLow = logtime[6];
        _reservedAndMillisecondsHigh = logtime[7];
    }

    /// <summary>bSeconds (+0).</summary>
    public byte Seconds { get; }

    /// <summary>bMinutes (+1).</summary>
    public byte Minutes { get; }

    /// <summary>bHours (+2).</summary>
    public byte Hours { get; }

    /// <summary>bDay (+3), 1..31.</summary>
    public byte Day { get; }

    /// <summary>bMonth (+4), 1..12 as stored.</summary>
    public byte Month { get; }

    /// <summary>bYear (+5): the year minus 1900.</summary>
    public byte Year { get; }

    /// <summary>fTimeIsUTC (+6 bit 0).</summary>
    public bool TimeIsUtc => (_utcAndMillisecondsLow & 0x01) != 0;

    /// <summary>bMillisecondsLow (+6 bits 1-7).</summary>
    public byte MillisecondsLow => (byte)(_utcAndMillisecondsLow >> 1);

    /// <summary>fReserved (+7 bit 0), used as fOSSnapshot.</summary>
    public bool Reserved => (_reservedAndMillisecondsHigh & 0x01) != 0;

    /// <summary>bMillisecondsHigh (+7 bits 1-3).</summary>
    public byte MillisecondsHigh => (byte)((_reservedAndMillisecondsHigh >> 1) & 0x07);

    /// <summary>fUnused (+7 bits 4-7).</summary>
    public byte Unused => (byte)(_reservedAndMillisecondsHigh >> 4);

    /// <summary>LOGTIME::Milliseconds(): bMillisecondsLow | (bMillisecondsHigh &lt;&lt; 7).</summary>
    public ushort Milliseconds => (ushort)(MillisecondsLow | (MillisecondsHigh << 7));

    /// <summary>True when the date and time parts are equal; the engine's generation chain compares these six bytes only.</summary>
    public bool SameSecond(LogTime other) =>
        Seconds == other.Seconds && Minutes == other.Minutes && Hours == other.Hours
        && Day == other.Day && Month == other.Month && Year == other.Year;

    /// <summary>The time as a <see cref="DateTime"/>; false when the fields do not form a date (an all-zero LOGTIME, for example).</summary>
    public bool TryGetDateTime(out DateTime value)
    {
        if (Month is < 1 or > 12 || Day < 1 || Day > DateTime.DaysInMonth(1900 + Year, Month)
            || Hours > 23 || Minutes > 59 || Seconds > 59 || Milliseconds > 999)
        {
            value = default;
            return false;
        }

        value = new DateTime(1900 + Year, Month, Day, Hours, Minutes, Seconds, Milliseconds, TimeIsUtc ? DateTimeKind.Utc : DateTimeKind.Local);
        return true;
    }

    /// <inheritdoc />
    public override string ToString() =>
        $"{Month:D2}/{Day:D2}/{1900 + Year:D4} {Hours:D2}:{Minutes:D2}:{Seconds:D2}.{Milliseconds:D3}{(TimeIsUtc ? " UTC" : " LOC")}";
}