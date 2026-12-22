using System.Text.Json;
using EseNT.Core.Sorting;

namespace EseNT.Testing;

/// <summary>
/// The test data. Everything the default tests need is in the repository's <c>samples</c> folder (copied next to the test
/// binaries as <c>Resources</c>) and came from the engine or from Windows: see tools\MakeTestResources.cs. The explicit
/// sweep tests read larger sets from the dataset folder, which one environment variable names.
/// </summary>
internal static class TestData
{
    /// <summary>Environment variable: the dataset folder, for the explicit sweep tests.</summary>
    public const string DatasetVariable = "ESENT_DATASET";

    /// <summary>In the dataset: the full sample set, one folder per case.</summary>
    public const string SampleFolder = @"sample\out";

    /// <summary>In the dataset: copies of real databases, each in &lt;name&gt;\pristine\test.edb.</summary>
    public const string RealFolder = @"sample\real";

    /// <summary>In the dataset: oracle_*.jsonl sort-key corpora (verify\sortkey_oracle.py).</summary>
    public const string SortKeyCorpusFolder = @"review\out\sortkey_corpora";

    /// <summary>In the dataset: the recorded baseline of output hashes, for the explicit golden test.</summary>
    public const string GoldenSumsFile = @"sample\golden.sums";

    /// <summary>Environment variable: a file the sample sweep writes its per-database counts to (optional).</summary>
    public const string SweepSummaryVariable = "ESE_SWEEP_SUMMARY";

    private static readonly Lock ConsoleGate = new();

    /// <summary>The Resources folder next to the test binaries.</summary>
    public static string Resources { get; } = Path.Combine(AppContext.BaseDirectory, "Resources");

    /// <summary>The folder of whole databases: one sub-folder per case with test.edb and, from the engine, expected.json.</summary>
    public static string DatabaseRoot => Path.Combine(Resources, "Databases");

    /// <summary>
    /// The sorting weight table of the running Windows. It is a file of Windows and not part of the repository. Skips the
    /// test when it is missing or has another NLS version than the keys in <see cref="SortKeysPath"/>.
    /// </summary>
    public static string SortTablePath
    {
        get
        {
            Assert.SkipWhen(SortTableObstacle.Value is not null, SortTableObstacle.Value ?? "");
            return SystemSortTable;
        }
    }

    /// <summary>The same table for an explicit sweep test, which fails instead of being skipped.</summary>
    public static string SweepSortTablePath
    {
        get
        {
            Assert.True(SortTableObstacle.Value is null, SortTableObstacle.Value);
            return SystemSortTable;
        }
    }

    /// <summary>Sort keys LCMapStringEx returned, per locale and flag set.</summary>
    public static string SortKeysPath => Path.Combine(Resources, "Nls", "SortKeys.json");

    private static string SystemSortTable { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Globalization", "Sorting", "SortDefault.nls");

    /// <summary>Why the table of the running Windows cannot be used; null when it can.</summary>
    private static readonly Lazy<string?> SortTableObstacle = new(() =>
    {
        if (!File.Exists(SystemSortTable))
        {
            return $"needs the sorting weight table of Windows ({SystemSortTable})";
        }

        using JsonDocument keys = JsonDocument.Parse(File.ReadAllText(SortKeysPath));
        uint expected = keys.RootElement.GetProperty("nlsVersion").GetUInt32(), actual = NlsSortTable.FromPath(SystemSortTable).Version;
        return actual == expected ? null : $"the sorting weight table of this Windows has NLS version 0x{actual:X8}, the test data 0x{expected:X8}";
    });

    /// <summary>The database review\UniKeys made through esent.dll: every key column type and index kind.</summary>
    public const string EngineKeys = "enginekeys";

    /// <summary>The cases under <see cref="DatabaseRoot"/>, by folder name.</summary>
    public static IEnumerable<string> DatabaseCases() => Directory.EnumerateDirectories(DatabaseRoot)
        .Where(d => File.Exists(Path.Combine(d, "test.edb")))
        .Select(d => Path.GetFileName(d)!)
        .Order(StringComparer.Ordinal);

    public static string Database(string name) => Path.Combine(DatabaseRoot, name, "test.edb");

    /// <summary>The negative controls and format versions: byte patches of a clean database with the outcome the engine had.</summary>
    public static IReadOnlyList<PatchCase> PatchCases()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(DatabaseRoot, "Patches.json")));
        return [.. doc.RootElement.EnumerateArray().Select(e => new PatchCase(
            e.GetProperty("name").GetString()!,
            e.GetProperty("base").GetString()!,
            e.GetProperty("readsLikeBase").GetBoolean(),
            e.GetProperty("regress").GetRawText(),
            [.. e.GetProperty("patches").EnumerateArray().Select(p => (p.GetProperty("offset").GetInt32(), Convert.FromHexString(p.GetProperty("bytes").GetString()!)))]))];
    }

    /// <summary>
    /// The folder an explicit sweep test reads: <paramref name="folder"/> of the dataset. A variable that is not set, or
    /// a folder that is not there, fails the test: a sweep never passes without having read anything.
    /// </summary>
    public static string SweepRoot(string folder)
    {
        string path = Path.Combine(Dataset(), folder);
        Assert.True(Directory.Exists(path), $"the dataset has no folder {folder}: {path}");
        return path;
    }

    /// <summary>The dataset folder named by <see cref="DatasetVariable"/>; fails the test when it is not set or not there.</summary>
    public static string Dataset()
    {
        string? value = Environment.GetEnvironmentVariable(DatasetVariable);
        Assert.False(string.IsNullOrEmpty(value), $"set {DatasetVariable} to run this test");
        Assert.True(Directory.Exists(value), $"{DatasetVariable} names a folder that does not exist: {value}");
        return value!;
    }

    /// <summary>
    /// Runs a check that reports on the console and returns its exit code and what it printed. One at a time: the console
    /// is shared by the process (the tests that use this are in the <see cref="ConsoleCollection"/>).
    /// </summary>
    public static (int ExitCode, string Output) Run(Func<int> check)
    {
        lock (ConsoleGate)
        {
            (TextWriter originalOut, TextWriter originalError) = (Console.Out, Console.Error);
            using var captured = new StringWriter();
            Console.SetOut(captured);
            Console.SetError(captured);
            try
            {
                int exitCode = check();
                return (exitCode, captured.ToString());
            }
            finally
            {
                Console.SetOut(originalOut);
                Console.SetError(originalError);
            }
        }
    }

    /// <summary>The last lines of a check's output, for a failure message.</summary>
    public static string Tail(string text, int lines = 16) => string.Join(Environment.NewLine, text.Split('\n').TakeLast(lines));

    /// <summary>The summary line of a check (it has counts only), for failures on databases whose contents must not be shown.</summary>
    public static string Summary(string text, string check) =>
        text.Split('\n').LastOrDefault(l => l.StartsWith(check + ":", StringComparison.Ordinal))?.Trim() ?? "(no summary line)";

    /// <summary>A new empty folder under the temp folder; deleted when disposed.</summary>
    public static TempFolder NewTempFolder() => new(Directory.CreateTempSubdirectory("esereader_tests_").FullName);
}

/// <summary>One entry of Databases\Patches.json.</summary>
/// <param name="Name">The sample the patch was taken from.</param>
/// <param name="Base">The clean database it patches.</param>
/// <param name="ReadsLikeBase">True when the engine read the patched file and its dump equals the base's.</param>
/// <param name="RegressJson">The sample's regress.json (an empty object when it had none).</param>
/// <param name="Patches">Offset and new bytes.</param>
internal sealed record PatchCase(string Name, string Base, bool ReadsLikeBase, string RegressJson, IReadOnlyList<(int Offset, byte[] Bytes)> Patches)
{
    /// <summary>
    /// Writes the patched database as a sample folder under <paramref name="root"/>: test.edb, the regress.json, and the
    /// base's engine dump when the patched file must read like the base.
    /// </summary>
    public string WriteTo(string root)
    {
        string dir = Path.Combine(root, Name);
        Directory.CreateDirectory(dir);
        byte[] data = File.ReadAllBytes(TestData.Database(Base));
        foreach ((int offset, byte[] bytes) in Patches)
        {
            bytes.CopyTo(data, offset);
        }

        File.WriteAllBytes(Path.Combine(dir, "test.edb"), data);
        if (RegressJson != "{}")
        {
            File.WriteAllText(Path.Combine(dir, "regress.json"), RegressJson);
        }

        if (ReadsLikeBase)
        {
            File.Copy(Path.Combine(TestData.DatabaseRoot, Base, "expected.json"), Path.Combine(dir, "expected.json"));
        }

        return dir;
    }

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>A temp folder deleted on dispose.</summary>
internal sealed class TempFolder(string path) : IDisposable
{
    public string Path { get; } = path;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
