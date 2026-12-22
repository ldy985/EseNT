using System.Security.Cryptography;
using EseNT.Core.Exceptions;
using static EseNT.Cli.Program;

namespace EseNT.Core.Tests;

/// <summary>
/// Explicit: the full sweeps over the dataset (<see cref="TestData.Dataset"/>), which is too large for the repository.
/// <c>dotnet run tools\Gates.cs -- &lt;dataset&gt;</c> runs them all.
/// </summary>
[Collection(ConsoleCollection.Name)]
[Trait("Category", "Sweep")]
public class SweepTests
{
    private const string Samples = "out";
    private const string RealDatabases = "real";

    public static TheoryData<string> SampleDatabases() => [.. TestData.DatasetDatabases(Samples)];

    /// <summary>One <c>&lt;name&gt;\pristine\test.edb</c> per database; the engine's working copies next to it are not read.</summary>
    public static TheoryData<string> RealDatabasePaths() => [.. TestData.DatasetDatabases(RealDatabases).Where(path => Path.GetFileName(Path.GetDirectoryName(path)) == "pristine")];

    [Theory(Explicit = true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SampleDump_EqualsTheEngineDump(bool lazy, bool streams)
    {
        using TempFolder output = TestData.NewTempFolder();
        (int exit, string text) = TestData.Run(() => Checks.RegressWith(lazy, streams, TestData.InDataset(Samples), output.Path));
        Assert.True(exit == 0, TestData.Tail(text));
        Assert.Contains("0 not OK, total mismatches 0", text);
        Assert.DoesNotContain("regress: 0 of 0", text);
    }

    [Theory(Explicit = true)]
    [InlineData(false, 7)]
    [InlineData(true, 8)]
    public void SampleFuzz_FailsOnlyWithReaderExceptions(bool lazy, int seed)
    {
        using TempFolder output = TestData.NewTempFolder();
        (int exit, string text) = TestData.Run(() => Checks.FuzzWith(lazy, TestData.InDataset(Samples), seconds: 40, seed, output.Path));
        Assert.True(exit == 0, TestData.Tail(text));
        Assert.Contains("FUZZ OK", text);
    }

    [Theory(Explicit = true, SkipTestWithoutData = true)]
    [MemberData(nameof(SampleDatabases))]
    public void SampleLookups_AgreeWithAScan(string database)
    {
        string edb = Path.Combine(TestData.InDataset(Samples), database);

        // A negative control is named by its regress.json, never by how the reader behaves.
        string regress = Path.Combine(Path.GetDirectoryName(edb)!, "regress.json");
        string outcome = File.Exists(regress) ? File.ReadAllText(regress) : "";
        if (outcome.Contains("\"defaultMustFail\"", StringComparison.Ordinal) || outcome.Contains("\"expectError\"", StringComparison.Ordinal))
        {
            Assert.ThrowsAny<EseException>(() => Checks.ProjTest(edb));
            return;
        }

        AssertPasses(() => Checks.ProjTest(edb));
        AssertPasses(() => Checks.KeyTest(edb));
        AssertPasses(() => Checks.KeyTest(edb, TestData.SortTablePath));
        AssertPasses(() => Checks.FindTest(edb, TestData.SortTablePath));

        static void AssertPasses(Func<int> check)
        {
            (int exit, string text) = TestData.Run(check);
            Assert.True(exit == 0, TestData.Tail(text));
        }
    }

    /// <summary>Copies of real databases: only names and counts are reported, never contents.</summary>
    [Theory(Explicit = true, SkipTestWithoutData = true)]
    [MemberData(nameof(RealDatabasePaths))]
    public void RealDatabaseLookups_AgreeWithAScan(string database)
    {
        string edb = Path.Combine(TestData.InDataset(RealDatabases), database);
        AssertPasses("projtest", () => Checks.ProjTest(edb));
        AssertPasses("keytest", () => Checks.KeyTest(edb, TestData.SortTablePath));
        AssertPasses("findtest", () => Checks.FindTest(edb, TestData.SortTablePath));

        static void AssertPasses(string name, Func<int> check)
        {
            (int exit, string text) = TestData.Run(check);
            Assert.True(exit == 0, TestData.Summary(text, name));
        }
    }

    /// <summary>
    /// Every observable output of the reader over the samples and the real databases, as SHA-256 sums, against a recorded
    /// baseline (<c>golden.sums</c>: lines of "hash  ./path"). Guards a refactoring: nothing the reader produces may
    /// change. Only the names of differing outputs are reported. The baseline belongs to the databases it was recorded on:
    /// newly generated samples have other time stamps and signatures and need a baseline of their own.
    /// </summary>
    [Fact(Explicit = true)]
    public void Golden_EveryOutputEqualsTheBaseline()
    {
        string samples = TestData.InDataset(Samples), real = TestData.InDataset(RealDatabases), sums = TestData.InDataset("golden.sums");

        // Dumps of the real databases stay under the real root; the folder is deleted when the test ends.
        using var output = new TempFolder(Directory.CreateDirectory(Path.Combine(real, "_golden_" + Guid.NewGuid().ToString("N"))).FullName);
        string o = output.Path;
        foreach (string sub in (string[])["reg", "raw", "nu", "real"])
        {
            Directory.CreateDirectory(Path.Combine(o, sub));
        }

        // The baseline was recorded with the sample root given as "sample/out"; the regress header prints the root.
        void Capture(string file, Func<int> run) =>
            File.WriteAllText(Path.Combine(o, file), TestData.Run(run).Output.Replace($"samples under {samples}", "samples under sample/out", StringComparison.Ordinal));
        Capture("regress.txt", () => Checks.Regress(Mode.Auto, samples, Path.Combine(o, "reg")));
        Capture("raw.txt", () => Checks.Regress(Mode.Raw, samples, Path.Combine(o, "raw")));
        Capture("noundo.txt", () => Checks.Regress(Mode.NoUndo, samples, Path.Combine(o, "nu")));
        Capture("lrtyp.txt", () => Main(["lrtyp"]));
        foreach (string name in (string[])["catdb_small", "catdb_big", "wu_datastore", "srudb"])
        {
            string edb = Path.Combine(real, name, "pristine", "test.edb");
            TestData.Run(() => Main([edb, Path.Combine(o, "real", name + ".json")]));
            Capture(Path.Combine("real", name + ".selftest.txt"), () => Main(["selftest", edb]));
        }

        Capture("logscan_wu.txt", () => Main(["logscan", Path.Combine(real, "wu_datastore", "pristine"), "edb"]));
        Capture("logscan_sru.txt", () => Main(["logscan", Path.Combine(real, "srudb", "pristine"), "SRU"]));

        var expected = File.ReadLines(sums).Where(l => l.Length > 66).ToDictionary(l => l[66..].Trim(), l => l[..64], StringComparer.Ordinal);
        string[] differing = [.. expected.Where(e => HashOf(Path.Combine(o, e.Key[2..].Replace('/', Path.DirectorySeparatorChar))) != e.Value).Select(e => e.Key)];
        Assert.True(expected.Count > 100, $"only {expected.Count} baseline entries");
        Assert.True(differing.Length == 0, $"{differing.Length} of {expected.Count} outputs differ from the baseline: {string.Join(", ", differing.Take(20))}");

        static string HashOf(string file) => File.Exists(file) ? Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))) : "(missing)";
    }
}
