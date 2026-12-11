using System.Runtime.InteropServices;
using System.Text.Json;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Keys;

namespace EseNT.Core.Tests;

/// <summary>Managed Windows sort keys (EseSortTable) against keys LCMapStringEx returned, and the table as untrusted input.</summary>
public class SortKeyTests
{
    private static readonly Lazy<EseSortTable> Table = new(() => EseSortTable.Load(TestData.SortTablePath));

    /// <summary>One row per locale and flag set of SortKeys.json.</summary>
    public static TheoryData<string, uint> Cases()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(TestData.SortKeysPath));
        return [.. doc.RootElement.GetProperty("cases").EnumerateArray()
            .Select(c => new TheoryDataRow<string, uint>(c.GetProperty("locale").GetString()!, c.GetProperty("flags").GetUInt32()))];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void GetSortKey_EveryKeyEqualsWindows(string locale, uint flags)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(TestData.SortKeysPath));
        Assert.Equal(Table.Value.Version, doc.RootElement.GetProperty("nlsVersion").GetUInt32());
        JsonElement set = doc.RootElement.GetProperty("cases").EnumerateArray()
            .Single(c => c.GetProperty("locale").GetString() == locale && c.GetProperty("flags").GetUInt32() == flags);
        var sortId = Guid.Parse(set.GetProperty("sortId").GetString()!);
        int compared = 0;
        foreach (JsonElement row in set.GetProperty("rows").EnumerateArray())
        {
            string unitsHex = row.GetProperty("s").GetString()!;
            ReadOnlySpan<char> text = MemoryMarshal.Cast<byte, char>(Convert.FromHexString(unitsHex));
            string actual = Convert.ToHexString(Table.Value.GetSortKey(text, (SortKeyFlags)flags, sortId));
            if (actual != row.GetProperty("k").GetString())
            {
                Assert.Fail($"{locale} 0x{flags:X}, UTF-16LE {unitsHex}: expected {row.GetProperty("k").GetString()}, got {actual}");
            }

            compared++;
        }

        Assert.True(compared >= 200, $"only {compared} keys");
    }

    [Fact]
    public void Cases_ReachEverySortIdProperty()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(TestData.SortKeysPath));
        SortIdFlags seen = SortIdFlags.None;
        var ids = new HashSet<Guid>();
        foreach (JsonElement set in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var id = Guid.Parse(set.GetProperty("sortId").GetString()!);
            ids.Add(id);
            seen |= Table.Value.GetSortIdFlags(id);
        }

        Assert.Equal(EseSortTable.KnownSortIdFlags, seen);
        Assert.True(ids.Count >= 20, $"only {ids.Count} sort ids");
    }

    [Fact]
    public void Version_SortIds_HasSortId()
    {
        EseSortTable table = Table.Value;
        Assert.Equal(0x0006u, table.Version >> 16);
        Assert.NotEmpty(table.SortIds);
        Assert.True(table.HasSortId(Guid.Empty));
        Assert.True(table.HasSortId(table.SortIds[0]));
        Assert.False(table.HasSortId(Guid.NewGuid()));
    }

    [Theory]
    [InlineData("\u0001", "01010101FFFF031200")]
    [InlineData("A", "0E020101010100")]
    [InlineData("a", "0E020101010100")]
    [InlineData("Ä", "0E02011301010100")]
    public void GetSortKey_DefaultSortAndEngineFlags_KnownKeys(string text, string expectedHex)
    {
        Assert.Equal(expectedHex, Convert.ToHexString(Table.Value.GetSortKey(text)));
    }

    [Fact]
    public void GetSortKey_CaseSensitiveFlags_DistinguishCase()
    {
        EseSortTable table = Table.Value;
        Assert.Equal(table.GetSortKey("File"), table.GetSortKey("FILE"));
        Assert.NotEqual(table.GetSortKey("File", SortKeyFlags.SortKey), table.GetSortKey("FILE", SortKeyFlags.SortKey));
    }

    [Theory]
    [InlineData(SortKeyFlags.SortKey | SortKeyFlags.DigitsAsNumbers)]
    [InlineData(SortKeyFlags.SortKey | SortKeyFlags.UpperCase)]
    [InlineData(SortKeyFlags.SortKey | SortKeyFlags.Hash)]
    public void GetSortKey_UnsupportedFlags_AreRefused(SortKeyFlags flags)
    {
        Assert.Throws<EseUnsupportedException>(() => Table.Value.GetSortKey("a", flags));
        Assert.NotNull(Table.Value.Obstacle(flags, Guid.Empty));
    }

    [Fact]
    public void GetSortKey_UnknownSortId_IsRefused()
    {
        var unknown = Guid.NewGuid();
        Assert.Throws<EseUnsupportedException>(() => Table.Value.GetSortKey("a", SortKeyFlags.EseDefault, unknown));
        Assert.NotNull(Table.Value.Obstacle(SortKeyFlags.EseDefault, unknown));
        Assert.Null(Table.Value.Obstacle(SortKeyFlags.EseDefault, Guid.Empty));
    }

    [Fact]
    public void Load_DamagedTable_IsRefusedOrHandled()
    {
        byte[] original = File.ReadAllBytes(TestData.SortTablePath);
        Assert.Throws<InvalidDataException>(() => EseSortTable.Load(new byte[64]));
        Assert.Throws<InvalidDataException>(() => EseSortTable.Load(original[..100_000]));
        var rng = new Random(5);
        string[] texts = ["Straße", "カート", "각", "á̂", "co-op", "Ǳ"];
        for (int n = 0; n < 300; n++)
        {
            byte[] data = (byte[])original.Clone();
            int at = n % 2 == 0 ? rng.Next(16) : BitConverter.ToInt32(original, 12) + rng.Next(4000);
            data[at] = (byte)rng.Next(256);
            data[at + 1] = 0xFF;
            try
            {
                EseSortTable table = EseSortTable.Load(data);
                foreach (string text in texts)
                {
                    foreach (Guid id in table.SortIds.Take(8))
                    {
                        try
                        {
                            table.GetSortKey(text, SortKeyFlags.EseDefault, id);
                        }
                        catch (Exception ex) when (ex is InvalidDataException or EseUnsupportedException)
                        {
                        }
                    }
                }
            }
            catch (InvalidDataException)
            {
            }
        }
    }
}