// The whole verification of the reader in one run: clean build, the default tests, then the explicit sweeps.
//
//   dotnet run tools\Gates.cs [-- <dataset folder>]
//
// 1. Clean Release build of EseNT.slnx (warnings are errors).
// 2. The default tests on net10.0 and net11.0: only the data in the samples folder.
// 3. With a dataset (the argument, or the ESENT_DATASET variable): the explicit sweep tests over the full sample set, the
//    copies of real databases and the sort-key corpora, and the golden test (every output of the reader over the samples
//    and the real databases, as hashes against the recorded baseline). The golden test runs on both frameworks, the other
//    sweeps on net11.0. The groups read the same files and write to folders of their own, so they run at the same time,
//    each in its own process; the output of a group is printed when it ends.
//
// The dataset folder holds sample\out, sample\real, sample\golden.sums and review\out\sortkey_corpora (README.md).
// The sweeps report names and counts only; contents of the real databases are never printed.
// Exit code 0 and the line GATES OK when every step passed.
#:property TargetFramework=net11.0
#:property PublishAot=false

using System.Diagnostics;
using System.Runtime.CompilerServices;

string repo = Path.GetDirectoryName(Path.GetDirectoryName(ThisFile()))!;
string? dataset = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("ESENT_DATASET");
if (args.Length > 1)
{
    Console.Error.WriteLine("usage: dotnet run tools\\Gates.cs [-- <dataset folder>]");
    return 2;
}

if (!string.IsNullOrEmpty(dataset) && !Directory.Exists(dataset))
{
    Console.Error.WriteLine($"dataset folder not found: {dataset}");
    return 2;
}

string[] test = ["test", "--project", Path.Combine("src", "EseNT.Core.Tests"), "-c", "Release", "--no-build"];
if (!await Step("build", ["build", "EseNT.slnx", "-c", "Release", "--no-incremental", "-v", "q"])
    || !await Step("default tests", test))
{
    return 1;
}

if (string.IsNullOrEmpty(dataset))
{
    Console.WriteLine("No dataset: the sweeps were not run.");
}
else
{
    (string Name, string Framework)[] sweeps =
    [
        ("Samples_", "net11.0"), ("RealDatabases_", "net11.0"), ("SortKeyCorpora_", "net11.0"), ("Golden_", "net11.0"), ("Golden_", "net10.0"),
    ];
    bool[] passed = await Task.WhenAll(sweeps.Select(sweep =>
        Step($"sweep {sweep.Name} {sweep.Framework}", [.. test, "-f", sweep.Framework, "--filter-method", $"*SweepTests.{sweep.Name}*", "--", "-explicit", "only"])));
    if (passed.Contains(false))
    {
        return 1;
    }
}

Console.WriteLine("GATES OK");
return 0;

// Runs one dotnet command in the repository and prints its output in one piece; false when it failed.
async Task<bool> Step(string name, string[] arguments)
{
    var start = new ProcessStartInfo("dotnet", arguments)
    {
        WorkingDirectory = repo,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    if (!string.IsNullOrEmpty(dataset))
    {
        start.Environment["ESENT_DATASET"] = Path.GetFullPath(dataset);
    }

    long began = Stopwatch.GetTimestamp();
    using Process process = Process.Start(start) ?? throw new InvalidOperationException("dotnet did not start");
    Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    bool ok = process.ExitCode == 0;
    string text = $"== {name}: {(ok ? "passed" : $"FAILED (exit {process.ExitCode})")} in {Stopwatch.GetElapsedTime(began):m\\:ss}{Environment.NewLine}{await output}{await error}";
    Console.WriteLine(text);
    return ok;
}

static string ThisFile([CallerFilePath] string path = "") => path;
