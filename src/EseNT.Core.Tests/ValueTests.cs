using EseNT.Core.Log;
using EseNT.Core.Records;
using EseNT.Core.Values;

namespace EseNT.Core.Tests;

/// <summary>The small value types: stored dates and log positions.</summary>
public class ValueTests
{
    [Theory]
    [InlineData(0.0, "1899-12-30T00:00:00.0000000")]
    [InlineData(1.5, "1899-12-31T12:00:00.0000000")]
    [InlineData(-1.25, "1899-12-29T06:00:00.0000000")]
    [InlineData(25569.0, "1970-01-01T00:00:00.0000000")]
    [InlineData(45000.75, "2023-03-15T18:00:00.0000000")]
    public void EseDateTime_FiniteValueInRange_ConvertsExactly(double oleDate, string iso)
    {
        var value = new EseDateTime(BitConverter.DoubleToUInt64Bits(oleDate));
        Assert.Equal(oleDate, value.Value);
        Assert.True(value.TryGetTicks(out long ticks));
        Assert.Equal(iso, value.Iso);
        Assert.Equal(iso, value.ToString());
        Assert.Equal(new DateTime(ticks), value.ToDateTime());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(1e300)]
    [InlineData(-1e300)]
    public void EseDateTime_ValueOutsideDateTime_IsKeptAndNotConverted(double stored)
    {
        var value = new EseDateTime(BitConverter.DoubleToUInt64Bits(stored));
        Assert.False(value.TryGetTicks(out _));
        Assert.Null(value.ToDateTime());
        Assert.Equal(string.Empty, value.Iso);
        Assert.StartsWith("oa:0x", value.ToString(), StringComparison.Ordinal);
        Assert.Equal(BitConverter.DoubleToUInt64Bits(stored), value.Bits);
    }

    [Theory]
    [InlineData(1, 0, 0, 1, 0, 0, 0)]
    [InlineData(1, 5, 0, 2, 0, 0, -1)]
    [InlineData(2, 0, 0, 1, 0xFFFF, 0xFFFF, 1)]
    [InlineData(3, 4, 9, 3, 5, 0, -1)]
    [InlineData(3, 4, 9, 3, 4, 8, 1)]
    public void LgPos_Compares_ByGenerationSectorOffset(int genA, int isecA, int ibA, int genB, int isecB, int ibB, int expected)
    {
        var a = new LgPos(genA, (ushort)isecA, (ushort)ibA);
        var b = new LgPos(genB, (ushort)isecB, (ushort)ibB);
        Assert.Equal(expected, Math.Sign(a.CompareTo(b)));
        Assert.Equal(expected < 0, a < b);
        Assert.Equal(expected <= 0, a <= b);
        Assert.Equal(expected > 0, a > b);
        Assert.Equal(expected >= 0, a >= b);
        Assert.Equal(expected == 0, a == b);
    }
}