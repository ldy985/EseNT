using System.Text.Json;
using EseNT.Core.Sorting;

namespace EseNT.Testing;

/// <summary>
/// The test data. Everything the default tests need is in the repository's <c>samples</c> folder (copied next to the test
/// binaries as <c>Resources</c>) and came from the engine or from Windows: see EseNT.SampleGenerator. The explicit
/// sweep tests read a larger set from the dataset folder, which an environment variable names.
/// </summary>
internal static class TestData
{
    private static readonly Lock ConsoleGate = new();

    /// <summary>The Resources folder next to the test binaries.</summary>
    public static string Resources { get; } = Path.Combine(AppContext.BaseDirectory, "Resources");

    /// <summary>The folder of whole databases: one sub-folder per case with test.edb and, from the engine, expected.json.</summary>
    public static string DatabaseRoot => Path.Combine(Resources, "Databases");

    /// <summary>The sorting tables of the running Windows. It is a file of Windows and not part of the repository.</summary>
    public static string WindowsSortTablePath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Globalization", "Sorting", "SortDefault.nls");

    /// <summary>
    /// <see cref="WindowsSortTablePath"/> for tests on recorded keys. Skips the test when the file is missing or has another
    /// NLS version than the keys in <see cref="SortKeysPath"/>.
    /// </summary>
    public static string SortTablePath
    {
        get
        {
            Assert.SkipWhen(SortTableObstacle.Value is not null, SortTableObstacle.Value ?? "");
            return WindowsSortTablePath;
        }
    }

    /// <summary>Sort keys LCMapStringEx returned, per locale and flag set.</summary>
    public static string SortKeysPath => Path.Combine(Resources, "Nls", "SortKeys.json");

    /// <summary>Why the table of the running Windows cannot be used; null when it can.</summary>
    private static readonly Lazy<string?> SortTableObstacle = new(() =>
    {
        if (!File.Exists(WindowsSortTablePath))
        {
            return $"needs the sorting weight table of Windows ({WindowsSortTablePath})";
        }

        using JsonDocument keys = JsonDocument.Parse(File.ReadAllText(SortKeysPath));
        uint expected = keys.RootElement.GetProperty("nlsVersion").GetUInt32(), actual = NlsSortTable.FromPath(WindowsSortTablePath).Version;
        return actual == expected ? null : $"the sorting weight table of this Windows has NLS version 0x{actual:X8}, the test data 0x{expected:X8}";
    });

    /// <summary>The database with every key column type and index kind.</summary>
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
    /// The dataset of the explicit sweep tests, named by the environment variable <c>ESENT_DATASET</c>: <c>out</c> (what
    /// EseNT.SampleGenerator writes), <c>real</c> (copies of real databases) and <c>golden.sums</c>. Null when it is not set.
    /// </summary>
    public static string? Dataset { get; } = Environment.GetEnvironmentVariable("ESENT_DATASET") is { Length: > 0 } folder ? Path.GetFullPath(folder) : null;

    /// <summary>A file or folder of the dataset. Skips the test without a dataset; fails it when the dataset lacks the item.</summary>
    public static string InDataset(string name)
    {
        Assert.SkipWhen(Dataset is null, "needs ESENT_DATASET");
        string path = Path.Combine(Dataset!, name);
        Assert.True(Path.Exists(path), $"the dataset has no {name}: {path}");
        return path;
    }

    /// <summary>The databases of a dataset folder, as paths relative to it; none without a dataset.</summary>
    public static IEnumerable<string> DatasetDatabases(string folder)
    {
        string root = Path.Combine(Dataset ?? "", folder);
        return Dataset is null || !Directory.Exists(root)
            ? []
            : Directory.EnumerateFiles(root, "test.edb", SearchOption.AllDirectories).Select(edb => Path.GetRelativePath(root, edb)).Order(StringComparer.Ordinal);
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
