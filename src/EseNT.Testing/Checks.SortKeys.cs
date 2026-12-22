using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Sorting;

namespace EseNT.Testing;

internal static partial class Checks
{
    /// <summary>
    /// Compares the managed key of every string with the one Windows gives for the locale. Returns the number of keys
    /// compared (Windows refuses a few strings) and describes the first that differs.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static (int Compared, string? Difference) CompareSortKeys(NlsSortTable table, string locale, SortKeyFlags flags, IReadOnlyList<string> strings)
    {
        Guid sortId = WindowsSortKeys.GetVersion(locale).SortId;
        if (!table.TryGetSort(sortId, out NlsSort? sort))
        {
            return (0, $"the table does not define sort id {sortId}");
        }

        byte[] expected = new byte[4096], actual = new byte[4096];
        int compared = 0;
        foreach (string text in strings)
        {
            int expectedLength = WindowsSortKeys.GetSortKey(locale, text, expected, flags);
            if (expectedLength == 0)
            {
                continue;
            }

            compared++;
            bool fits = sort.TryGetSortKey(text, actual, out int length, flags);
            if (!fits || !actual.AsSpan(0, length).SequenceEqual(expected.AsSpan(0, expectedLength)))
            {
                string units = Convert.ToHexString(MemoryMarshal.AsBytes(text.AsSpan()));
                return (compared, $"UTF-16LE {units}: Windows {Convert.ToHexString(expected, 0, expectedLength)}, managed {Convert.ToHexString(actual, 0, length)}");
            }
        }

        return (compared, null);
    }

    /// <summary>
    /// Loads damaged copies of the sorting table, which is caller-supplied input, and builds keys with them. Only
    /// InvalidDataException and EseUnsupportedException may be thrown, and no table may take long.
    /// </summary>
    internal static void FuzzSortTable(byte[] original, IReadOnlyList<string> strings, TimeSpan duration, int seed)
    {
        Guid[] ids = [.. NlsSortTable.FromBytes(original).Sorts.Select(s => s.Id)];
        int sortTables = BitConverter.ToInt32(original, 12);
        var random = new Random(seed);
        long loaded = 0, keys = 0;
        for (long start = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(start) < duration;)
        {
            byte[] data = Damage(original, sortTables, random);
            long began = Stopwatch.GetTimestamp();
            try
            {
                NlsSortTable table = NlsSortTable.FromBytes(data);
                loaded++;
                for (int i = 0; i < 400; i++)
                {
                    string text = strings[random.Next(strings.Count)];
                    if (table.TryGetSort(ids[random.Next(ids.Length)], out NlsSort? sort) && TryBuild(sort, text))
                    {
                        keys++;
                    }
                }
            }
            catch (InvalidDataException)
            {
                // The table is refused.
            }

            Assert.True(Stopwatch.GetElapsedTime(began) < TimeSpan.FromSeconds(10), "a damaged table took more than 10 s");
        }

        Assert.True(loaded > 0 && keys > 0, "every damaged table was refused");

        static bool TryBuild(NlsSort sort, string text)
        {
            try
            {
                sort.GetSortKey(text);
                return true;
            }
            catch (Exception ex) when (ex is InvalidDataException or EseUnsupportedException)
            {
                return false;
            }
        }
    }

    /// <summary>A copy with up to five short runs overwritten: in the header, in the tables after the weights, or anywhere; now and then cut short.</summary>
    private static byte[] Damage(byte[] original, int sortTables, Random random)
    {
        byte[] data = [.. original];
        for (int edits = random.Next(1, 6); edits > 0; edits--)
        {
            int at = random.Next(3) switch
            {
                0 => random.Next(16),
                1 => sortTables + random.Next(Math.Min(data.Length - sortTables, 120000)),
                _ => random.Next(data.Length),
            };
            foreach (ref byte value in data.AsSpan(at, Math.Min(random.Next(1, 9), data.Length - at)))
            {
                value = random.Next(4) == 0 ? (byte)0xFF : (byte)random.Next(256);
            }
        }

        return random.Next(20) == 0 ? data[..random.Next(data.Length)] : data;
    }
}
