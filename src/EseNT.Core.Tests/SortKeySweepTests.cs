using System.Collections.Concurrent;
using System.Runtime.Versioning;
using EseNT.Core.Enums;
using EseNT.Core.Sorting;

namespace EseNT.Core.Tests;

/// <summary>
/// Explicit: the managed sort keys against the keys of the running Windows, about 50 million of them, and damaged sorting
/// tables. They need Windows but no dataset.
/// </summary>
[Trait("Category", "Sweep")]
[SupportedOSPlatform("windows")]
public class SortKeySweepTests
{
    private static readonly Lazy<List<string>> Strings = new(() => SortKeyCorpus.Strings(seed: 5));

    [Fact(Explicit = true)]
    public void GetSortKey_EveryKeyEqualsWindows()
    {
        NlsSortTable table = NlsSortTable.FromPath(TestData.WindowsSortTablePath);
        List<string> strings = Strings.Value;
        IReadOnlyList<(string Locale, SortKeyFlags Flags)> cases = SortKeyCorpus.Cases(WindowsSortKeys.LocalePerSortId());
        Assert.True(cases.Count >= 150, $"only {cases.Count} locale and flag sets");

        var failures = new ConcurrentBag<string>();
        long total = 0;
        Parallel.ForEach(cases, set =>
        {
            (int compared, string? difference) = Checks.CompareSortKeys(table, set.Locale, set.Flags, strings);
            Interlocked.Add(ref total, compared);
            if (difference is not null || compared < strings.Count * 0.99)
            {
                failures.Add($"{set.Locale} 0x{(uint)set.Flags:X}: {compared} of {strings.Count} compared. {difference}");
            }
        });

        Assert.True(failures.IsEmpty, string.Join(Environment.NewLine, failures.Order(StringComparer.Ordinal)));
        TestContext.Current.SendDiagnosticMessage($"{cases.Count} locale and flag sets, {total} keys");
    }

    [Fact(Explicit = true)]
    public void DamagedTables_FailOnlyWithExpectedExceptions() =>
        Checks.FuzzSortTable(File.ReadAllBytes(TestData.WindowsSortTablePath), Strings.Value, TimeSpan.FromSeconds(30), seed: 9);
}
