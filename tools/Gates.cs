// The whole verification of the reader in one run: clean build, the default tests, then the explicit sweeps.
//
//   dotnet run tools\Gates.cs [-- <dataset folder>]
//
// 1. Clean Release build of EseNT.slnx (warnings are errors).
// 2. The default tests on net10.0 and net11.0: only the data in the samples folder.
// 3. The sort key sweeps against the running Windows. They need no dataset.
// 4. With a dataset (the argument, or the ESENT_DATASET variable), the sweeps over what it holds:
//      out           the databases EseNT.SampleGenerator makes (required)
//      real          copies of real databases, <name>\pristine\test.edb
//      golden.sums   every output of the reader over exactly these samples and real databases, as hashes; on both frameworks
//    A sweep whose data is not there is named and not run.
//
// The groups read the same files and write to folders of their own, so they run at the same time, each in its own process;
// the output of a group is printed when it ends. A group in which no test ran, or one was skipped, counts as failed.
// The sweeps report names and counts only; contents of the real databases are never printed.
// Exit code 0 and the line GATES OK when every step passed.
#:property TargetFramework=net11.0
#:property PublishAot=false

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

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

var sweeps = new List<(string Name, string Framework)> { ("SortKeySweepTests.*", "net11.0") };
if (string.IsNullOrEmpty(dataset))
{
    Console.WriteLine("No dataset: only the sort key sweeps are run.");
}
else
{
    bool real = Directory.Exists(Path.Combine(dataset, "real")), golden = real && File.Exists(Path.Combine(dataset, "golden.sums"));
    sweeps.AddRange([("SweepTests.SampleDump_*", "net11.0"), ("SweepTests.SampleFuzz_*", "net11.0"), ("SweepTests.SampleLookups_*", "net11.0")]);
    sweeps.AddRange(real ? [("SweepTests.RealDatabaseLookups_*", "net11.0")] : []);
    sweeps.AddRange(golden ? [("SweepTests.Golden_*", "net11.0"), ("SweepTests.Golden_*", "net10.0")] : []);
    if (!real || !golden)
    {
        Console.WriteLine($"NOT RUN, the dataset lacks the data:{(real ? "" : " the real databases (real)")}{(golden ? "" : " the golden test (real and golden.sums)")}");
    }
}

bool[] passed = await Task.WhenAll(sweeps.Select(sweep =>
    Step($"sweep {sweep.Name} {sweep.Framework}", [.. test, "-f", sweep.Framework, "--filter-method", $"EseNT.Core.Tests.{sweep.Name}", "--", "-explicit", "only"], everyTestRuns: true)));
if (passed.Contains(false))
{
    return 1;
}

Console.WriteLine("GATES OK");
return 0;

// Runs one dotnet command in the repository and prints its output in one piece; false when it failed. A filter that matches
// nothing and a skipped test both pass in dotnet test, so a sweep must also show tests run and none skipped.
async Task<bool> Step(string name, string[] arguments, bool everyTestRuns = false)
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
    string results = await output;
    bool ok = process.ExitCode == 0 && (!everyTestRuns || (Count("total") > 0 && Count("skipped") == 0));
    Console.WriteLine($"== {name}: {(ok ? "passed" : $"FAILED (exit {process.ExitCode})")} in {Stopwatch.GetElapsedTime(began):m\\:ss}{Environment.NewLine}{results}{await error}");
    return ok;

    // The count in the summary of dotnet test; -1 when there is none.
    int Count(string what) => Regex.Match(results, $@"^\s+{what}: (\d+)", RegexOptions.Multiline) is { Success: true } match ? int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture) : -1;
}

static string ThisFile([CallerFilePath] string path = "") => path;
