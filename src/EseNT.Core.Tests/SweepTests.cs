using EseNT.Core.Exceptions;
using static EseNT.Cli.Program;

namespace EseNT.Core.Tests;

/// <summary>
/// The full sweeps over data that is too large for the project: explicit tests, run on request
/// (<c>dotnet test --project src\EseNT.Core.Tests -- -explicit only</c>) with the dataset variable
/// (<see cref="TestData.DatasetVariable"/>) set. A sweep fails when it is not set or its folder is missing.
/// </summary>
[Collection(ConsoleCollection.Name)]
[Trait("Category", "Sweep")]
public class SweepTests
{
    [Fact(Explicit = true)]
    public void Samples_Dump_EqualsTheEngineDump()
    {
        string root = TestData.SweepRoot(TestData.SampleFolder);
        foreach ((bool lazy, bool streams) in new[] { (false, false), (true, false), (true, true) })
        {
            using TempFolder output = TestData.NewTempFolder();
            (int exit, string text) = TestData.Run(() => Checks.RegressWith(lazy, streams, root, output.Path));
            Assert.True(exit == 0, TestData.Tail(text));
            Assert.Contains("0 not OK, total mismatches 0", text);
        }
    }

    [Fact(Explicit = true)]
    public void Samples_Projection_Keys_FindRows()
    {
        string root = TestData.SweepRoot(TestData.SampleFolder);
        int read = 0, refused = 0;
        var summaries = new List<string>();
        foreach (string edb in Directory.EnumerateFiles(root, "test.edb", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            // A negative control is named by its regress.json, never by how the reader behaves.
            string regress = Path.Combine(Path.GetDirectoryName(edb)!, "regress.json");
            if (File.Exists(regress) && (File.ReadAllText(regress).Contains("\"defaultMustFail\"", StringComparison.Ordinal) || File.ReadAllText(regress).Contains("\"expectError\"", StringComparison.Ordinal)))
            {
                Assert.ThrowsAny<EseException>(() => Checks.ProjTest(edb));
                refused++;
                continue;
            }

            foreach (Func<int> check in new Func<int>[]
                     {
                         () => Checks.ProjTest(edb), () => Checks.KeyTest(edb), () => Checks.KeyTest(edb, TestData.SweepSortTablePath), () => Checks.FindTest(edb, TestData.SweepSortTablePath),
                     })
            {
                (int exit, string text) = TestData.Run(check);
                Assert.True(exit == 0, edb + Environment.NewLine + TestData.Tail(text));
                summaries.Add(Path.GetFileName(Path.GetDirectoryName(edb)) + ": " + text.Split('\n').LastOrDefault(l => l.Contains("test: ", StringComparison.Ordinal))?.Trim());
            }

            read++;
        }

        Assert.True(read > 0, "no database under the sample root");
        summaries.Add($"samples: {read} read, {refused} refused");

        // The counts of the run, when a file is named for them (the samples are synthetic: nothing private).
        if (Environment.GetEnvironmentVariable(TestData.SweepSummaryVariable) is { Length: > 0 } summaryPath)
        {
            File.WriteAllLines(summaryPath, summaries);
        }
    }

    [Fact(Explicit = true)]
    public void Samples_Fuzz_DamagedDatabasesFailOnlyWithReaderExceptions()
    {
        string root = TestData.SweepRoot(TestData.SampleFolder);
        foreach ((bool lazy, int seed) in new[] { (false, 7), (true, 8) })
        {
            using TempFolder output = TestData.NewTempFolder();
            (int exit, string text) = TestData.Run(() => Checks.FuzzWith(lazy, root, seconds: 40, seed, output.Path));
            Assert.True(exit == 0, TestData.Tail(text));
            Assert.Contains("FUZZ OK", text);
        }
    }

    /// <summary>Copies of real databases: only names and counts are reported, never contents.</summary>
    [Fact(Explicit = true)]
    public void RealDatabases_Projection_Keys_FindRows()
    {
        string root = TestData.SweepRoot(TestData.RealFolder);
        var failures = new List<string>();
        int read = 0;
        foreach (string dir in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            string edb = Path.Combine(dir, "pristine", "test.edb");
            if (!File.Exists(edb))
            {
                continue;
            }

            read++;
            foreach ((string name, Func<int> check) in new (string, Func<int>)[]
                     {
                         ("projtest", () => Checks.ProjTest(edb)), ("keytest", () => Checks.KeyTest(edb, TestData.SweepSortTablePath)), ("findtest", () => Checks.FindTest(edb, TestData.SweepSortTablePath)),
                     })
            {
                (int exit, string text) = TestData.Run(check);
                string summary = $"{Path.GetFileName(dir)}: {TestData.Summary(text, name)}";
                TestContext.Current.SendDiagnosticMessage(summary);
                if (exit != 0)
                {
                    failures.Add(summary);
                }
            }
        }

        Assert.True(read > 0, "no <name>\\pristine\\test.edb under the real root");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// Every observable output of the reader over the samples and the real databases, as SHA-256 sums, against a recorded
    /// baseline (<see cref="TestData.GoldenSumsFile"/> of the dataset: lines of "hash  ./path"). Guards a refactoring: nothing the
    /// reader produces may change. Only the names of differing outputs are reported.
    /// </summary>
    [Fact(Explicit = true)]
    public void Golden_EveryOutputEqualsTheBaseline()
    {
        string samples = TestData.SweepRoot(TestData.SampleFolder), real = TestData.SweepRoot(TestData.RealFolder);
        string sumsPath = Path.Combine(TestData.Dataset(), TestData.GoldenSumsFile);
        Assert.True(File.Exists(sumsPath), $"the dataset has no {TestData.GoldenSumsFile}");
        // Dumps of the real databases stay under the real root; the folder is deleted when the test ends.
        using var output = new TempFolder(Directory.CreateDirectory(Path.Combine(real, "_golden_" + Guid.NewGuid().ToString("N"))).FullName);
        string o = output.Path;
        foreach (string sub in new[] { "reg", "raw", "nu", "real" })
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
        foreach (string name in new[] { "catdb_small", "catdb_big", "wu_datastore", "srudb" })
        {
            string edb = Path.Combine(real, name, "pristine", "test.edb");
            TestData.Run(() => Main([edb, Path.Combine(o, "real", name + ".json")]));
            Capture(Path.Combine("real", name + ".selftest.txt"), () => Main(["selftest", edb]));
        }

        Capture("logscan_wu.txt", () => Main(["logscan", Path.Combine(real, "wu_datastore", "pristine"), "edb"]));
        Capture("logscan_sru.txt", () => Main(["logscan", Path.Combine(real, "srudb", "pristine"), "SRU"]));

        var expected = File.ReadLines(sumsPath!).Where(l => l.Length > 66).ToDictionary(l => l[66..].Trim(), l => l[..64], StringComparer.Ordinal);
        var differing = new List<string>();
        foreach ((string path, string hash) in expected)
        {
            string file = Path.Combine(o, path[2..].Replace('/', Path.DirectorySeparatorChar));
            string actual = File.Exists(file) ? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))) : "(missing)";
            if (actual != hash)
            {
                differing.Add(path);
            }
        }

        Assert.True(expected.Count > 100, $"only {expected.Count} baseline entries");
        Assert.True(differing.Count == 0, $"{differing.Count} of {expected.Count} outputs differ from the baseline: {string.Join(", ", differing.Take(20))}");
    }

    [Fact(Explicit = true)]
    public void SortKeyCorpora_EveryKeyEqualsWindows()
    {
        string root = TestData.SweepRoot(TestData.SortKeyCorpusFolder);
        string[] corpora = Directory.GetFiles(root, "oracle_*.jsonl");
        Assert.NotEmpty(corpora);
        foreach (string corpus in corpora)
        {
            (int exit, string text) = TestData.Run(() => Checks.SortKeyTest(TestData.SweepSortTablePath, corpus, Guid.Empty));
            Assert.True(exit == 0, corpus + Environment.NewLine + TestData.Tail(text));
            Assert.Contains("different 0, refused 0", text);
        }
    }

    [Fact(Explicit = true)]
    public void SortKeyCorpora_DamagedTables_FailOnlyWithExpectedExceptions()
    {
        string corpus = Directory.GetFiles(TestData.SweepRoot(TestData.SortKeyCorpusFolder), "oracle_*.jsonl").First();
        (int exit, string text) = TestData.Run(() => Checks.SortKeyFuzz(TestData.SweepSortTablePath, corpus, seconds: 30, seed: 9));
        Assert.True(exit == 0, TestData.Tail(text));
    }
}