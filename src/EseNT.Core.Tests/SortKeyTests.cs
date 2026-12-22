using System.Runtime.InteropServices;
using System.Text.Json;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Sorting;
using EseNT.Core.Sorting.Internal;

namespace EseNT.Core.Tests;

/// <summary>Managed Windows sort keys (<see cref="NlsSort"/>) against keys LCMapStringEx returned, and the table as untrusted input.</summary>
public class SortKeyTests
{
    private static readonly Lazy<NlsSortTable> Table = new(() => NlsSortTable.FromPath(TestData.SortTablePath));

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
        NlsSort sort = Sort(set);
        byte[] destination = new byte[4096];
        int compared = 0;
        foreach (JsonElement row in set.GetProperty("rows").EnumerateArray())
        {
            string unitsHex = row.GetProperty("s").GetString()!;
            ReadOnlySpan<char> text = MemoryMarshal.Cast<byte, char>(Convert.FromHexString(unitsHex));
            string actual = Convert.ToHexString(sort.GetSortKey(text, (SortKeyFlags)flags));
            if (actual != row.GetProperty("k").GetString())
            {
                Assert.Fail($"{locale} 0x{flags:X}, UTF-16LE {unitsHex}: expected {row.GetProperty("k").GetString()}, got {actual}");
            }

            Assert.True(sort.TryGetSortKey(text, destination, out int written, (SortKeyFlags)flags));
            Assert.Equal(actual, Convert.ToHexString(destination, 0, written));
            compared++;
        }

        Assert.True(compared >= 200, $"only {compared} keys");
    }

    [Fact]
    public void Cases_ReachEverySortProperty()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(TestData.SortKeysPath));
        SortIdFlags seen = SortIdFlags.None;
        var ids = new HashSet<Guid>();
        foreach (JsonElement set in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            NlsSort sort = Sort(set);
            ids.Add(sort.Id);
            seen |= sort.Flags;
        }

        Assert.Equal(NlsSort.KnownFlags, seen);
        Assert.True(ids.Count >= 20, $"only {ids.Count} sort ids");
    }

    [Fact]
    public void Table_Sorts_AreFoundById()
    {
        NlsSortTable table = Table.Value;
        Assert.Equal(0x0006u, table.Version >> 16);
        Assert.Same(table.DefaultSort, table.Sorts[0]);
        foreach (NlsSort sort in table.Sorts)
        {
            Assert.True(table.TryGetSort(sort.Id, out NlsSort? found));
            Assert.Same(sort, found);
            Assert.True(sort.IsSupported(SortKeyFlags.EseDefault));
            Assert.Equal((ushort)0, sort.Compression?.Unused ?? 0);
        }

        Assert.False(table.TryGetSort(Guid.NewGuid(), out _));
    }

    /// <summary>The four areas of the real file, and the fields that sort keys do not use.</summary>
    [Fact]
    public void Header_AndCasingOffsets_LieInTheirAreas()
    {
        var header = new SortDefaultHeader(File.ReadAllBytes(TestData.SortTablePath));
        Assert.Equal((uint)SortDefaultHeader.Size, header.WeightsOffset);
        Assert.True(header.WeightsOffset < header.CasingOffset && header.CasingOffset < header.FurtherTablesOffset
            && header.FurtherTablesOffset < header.SortTablesOffset);
        uint casingWords = (header.FurtherTablesOffset - header.CasingOffset) / 2;
        Assert.All(Table.Value.Sorts, sort => Assert.InRange(sort.Entry.CasingOffset, 1u, casingWords - 1));
    }

    [Theory]
    [InlineData("\u0001", "01010101FFFF031200")]
    [InlineData("A", "0E020101010100")]
    [InlineData("a", "0E020101010100")]
    [InlineData("Ä", "0E02011301010100")]
    public void GetSortKey_DefaultSortAndEngineFlags_KnownKeys(string text, string expectedHex)
    {
        Assert.Equal(expectedHex, Convert.ToHexString(Table.Value.DefaultSort.GetSortKey(text)));
    }

    [Fact]
    public void GetSortKey_CaseSensitiveFlags_DistinguishCase()
    {
        NlsSort sort = Table.Value.DefaultSort;
        Assert.Equal(sort.GetSortKey("File"), sort.GetSortKey("FILE"));
        Assert.NotEqual(sort.GetSortKey("File", SortKeyFlags.SortKey), sort.GetSortKey("FILE", SortKeyFlags.SortKey));
    }

    [Theory]
    [InlineData(SortKeyFlags.SortKey | SortKeyFlags.DigitsAsNumbers)]
    [InlineData(SortKeyFlags.SortKey | SortKeyFlags.UpperCase)]
    [InlineData(SortKeyFlags.SortKey | SortKeyFlags.Hash)]
    public void GetSortKey_UnsupportedFlags_AreRefused(SortKeyFlags flags)
    {
        NlsSort sort = Table.Value.DefaultSort;
        Assert.False(sort.IsSupported(flags));
        Assert.Throws<EseUnsupportedException>(() => sort.GetSortKey("a", flags));
        Assert.Throws<EseUnsupportedException>(() => sort.TryGetSortKey("a", new byte[16], out _, flags));
    }

    [Fact]
    public void TryGetSortKey_NeedsRoomForTheWholeKey()
    {
        NlsSort sort = Table.Value.DefaultSort;
        byte[] key = sort.GetSortKey("Résumé");
        byte[] exact = new byte[key.Length];
        Assert.True(sort.TryGetSortKey("Résumé", exact, out int written));
        Assert.Equal(key.Length, written);
        Assert.Equal(key, exact);

        byte[] tooShort = new byte[key.Length - 1];
        Assert.False(sort.TryGetSortKey("Résumé", tooShort, out written));
        Assert.Equal(0, written);
        Assert.All(tooShort, b => Assert.Equal(0, b));
    }

    /// <summary>A key longer than the builder's own buffers is the key of its parts.</summary>
    [Fact]
    public void GetSortKey_LongText_GrowsItsBuffers()
    {
        // One "Ä-" gives 2 unicode, 1 diacritic, 1 case and 4 special weight bytes.
        const int Repeats = 5000;
        byte[] key = Table.Value.DefaultSort.GetSortKey(string.Concat(Enumerable.Repeat("Ä-", Repeats)), SortKeyFlags.SortKey);
        Assert.Equal((Repeats * 8) + 5, key.Length);
        Assert.Equal(0, key[^1]);
        Assert.All(key[..(2 * Repeats)].Chunk(2), pair => Assert.Equal(new byte[] { 0x0E, 0x02 }, pair));
    }

    [Fact]
    public void TryGetSortKey_AllocatesNothing()
    {
        NlsSort sort = Table.Value.DefaultSort;
        byte[] destination = new byte[256];
        sort.TryGetSortKey("warm up: カー", destination, out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            sort.TryGetSortKey("co-op Résumé カー 각", destination, out _);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    /// <summary>The structures decode a real table; sizes are those kernel32 steps with.</summary>
    [Fact]
    public void Structures_DecodeEveryField()
    {
        var entry = new SortIdEntry(Convert.FromHexString("03000000EE575C1E00B4D0000BB1E11E" + "10000000" + "FFFFFFFF" + "01000100" + "02000100" + "04030201"));
        Assert.Equal(Guid.Parse("00000003-57ee-1e5c-00b4-d0000bb1e11e"), entry.Id);
        Assert.Equal(SortIdFlags.ReverseDiacritics, entry.Flags);
        Assert.Equal(SortIdEntry.NoCompression, entry.CompressionIndex);
        Assert.Equal((0x10001u, 0x10002u, 0x01020304u), (entry.PageTable, entry.LinguisticPageTable, entry.CasingOffset));

        var compression = new SortCompressionHeader(Convert.FromHexString("0A000000" + "6100" + "7A00" + "0100020003000400050006000700" + "0800"));
        Assert.Equal((10u, 'a', 'z', (ushort)8), (compression.TablesOffset, compression.MinUnit, compression.MaxUnit, compression.Unused));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], Enumerable.Range(2, 7).Select(n => (int)compression.GetCount(n)));
        Assert.Equal([4, 6, 6, 8, 8, 10, 10], Enumerable.Range(2, 7).Select(SortCompressionHeader.GetEntryLength));
        Assert.Equal(10 + 4 + 12 + 18 + 32 + 40 + 60 + 70, compression.GetTableOffset(SortCompressionHeader.MaxLength + 1));

        var weight = new SortWeight([0x02, 0x0E, 0x13, 0x52]);
        Assert.Equal((0x0E02, 0x5213), (weight.Unicode, weight.ExpansionIndex));
        Assert.True(weight.EqualsIgnoringCase(new SortWeight([0x02, 0x0E, 0x13, 0x42])));
        Assert.False(weight.EqualsIgnoringCase(new SortWeight([0x02, 0x0E, 0x13, 0x53])));
    }

    [Fact]
    public void FromBytes_DamagedTable_IsRefusedOrHandled()
    {
        byte[] original = File.ReadAllBytes(TestData.SortTablePath);
        Assert.Throws<InvalidDataException>(() => NlsSortTable.FromBytes([]));
        Assert.Throws<InvalidDataException>(() => NlsSortTable.FromBytes(new byte[64]));
        Assert.Throws<InvalidDataException>(() => NlsSortTable.FromBytes(original[..100_000]));
        var rng = new Random(5);
        string[] texts = ["Straße", "カート", "각", "á̂", "co-op", "Ǳ"];
        for (int n = 0; n < 300; n++)
        {
            byte[] data = (byte[])original.Clone();
            int at = n % 2 == 0 ? rng.Next(16) : BitConverter.ToInt32(original, 12) + rng.Next(4000);
            data[at] = (byte)rng.Next(256);
            data[at + 1] = 0xFF;
            try
            {
                foreach (NlsSort sort in NlsSortTable.FromBytes(data).Sorts.Take(8))
                {
                    foreach (string text in texts)
                    {
                        try
                        {
                            sort.GetSortKey(text);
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

    private static NlsSort Sort(JsonElement set)
    {
        var id = Guid.Parse(set.GetProperty("sortId").GetString()!);
        Assert.True(Table.Value.TryGetSort(id, out NlsSort? sort), $"no sort {id}");
        return sort;
    }
}
