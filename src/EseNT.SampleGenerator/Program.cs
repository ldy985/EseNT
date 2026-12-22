using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using EseNT.Testing;

[assembly: SupportedOSPlatform("windows")]

namespace EseNT.SampleGenerator;

/// <summary>
/// Makes the test data that comes from Windows. The databases are written, recovered and dumped by esent.dll, the sort keys
/// come from LCMapStringEx; no code of the reader takes part.
/// </summary>
internal static class Program
{
    private const string Usage = """
        Usage:
          databases <output folder> [part of a name]   the sample databases (the folder out of the dataset)
          sortkeys <file>                              the sort keys of the default tests (samples\Nls\SortKeys.json)
        """;

    /// <summary>The files of a case; the engine also leaves reserve logs, a flush map and a temporary database.</summary>
    private static readonly string[] KeptFiles = [Engine.DatabaseFile, "expected.json", $"{Engine.LogBaseName}.chk"];

    public static async Task<int> Main(string[] args)
    {
        switch (args)
        {
            case ["databases", string output, ..] when args.Length <= 3:
                return await MakeDatabases(Path.GetFullPath(output), args.ElementAtOrDefault(2) ?? "");
            case ["sortkeys", string file]:
                SortKeySamples.Write(file);
                return 0;

            // One engine call sequence per process: the page size is a setting of the process, and a build may kill it.
            case ["build", string name, string folder]:
                SampleCase built = SampleCase.All.Single(c => c.Name == name);
                built.Build(new BuildContext(folder, built.PageSize, built.FormatVersion));
                return 0;
            case ["recover", string folder, string pageSize]:
                Engine.Start(folder, int.Parse(pageSize, CultureInfo.InvariantCulture)).Stop();
                return 0;
            case ["dump", string database, string pageSize, string json]:
                EngineDump.Write(database, int.Parse(pageSize, CultureInfo.InvariantCulture), json);
                return 0;
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    private static async Task<int> MakeDatabases(string output, string filter)
    {
        SampleCase[] cases = [.. SampleCase.All.Where(c => Matches(c.Name))];

        // Patches of two databases of the repository, which esent.dll made; it was also asked what it does with each of them.
        PatchCase[] damaged = [.. TestData.PatchCases().Where(p => Matches(p.Name))];
        if (cases.Select(c => c.Name).Concat(damaged.Select(p => p.Name)).FirstOrDefault(name => Directory.Exists(Path.Combine(output, name))) is { } existing)
        {
            Console.Error.WriteLine($"{Path.Combine(output, existing)} exists: nothing is overwritten.");
            return 1;
        }

        foreach (PatchCase patch in damaged)
        {
            patch.WriteTo(output);
        }

        var failures = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(cases, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) }, async (sample, _) =>
        {
            try
            {
                await Make(sample, Path.Combine(output, sample.Name));
                Console.WriteLine($"made {sample.Name}");
            }
            catch (InvalidOperationException ex)
            {
                failures.Add(sample.Name);
                Console.Error.WriteLine($"{sample.Name} FAILED: {ex.Message}");
            }
        });
        Console.WriteLine($"{cases.Length - failures.Count} of {cases.Length} databases, {damaged.Length} damaged copies, in {output}");
        return failures.IsEmpty ? 0 : 1;

        bool Matches(string name) => name.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Builds a case, lets the engine recover a copy when it is dirty, and writes the engine's dump next to it.</summary>
    private static async Task Make(SampleCase sample, string folder)
    {
        Directory.CreateDirectory(folder);
        await RunSelf(killed: sample.Shutdown != Shutdown.Clean, "build", sample.Name, folder);
        if (sample.Shutdown == Shutdown.KilledThenRecovered)
        {
            await RunSelf(killed: false, "recover", folder, $"{sample.PageSize}");
        }

        string database = Path.Combine(folder, Engine.DatabaseFile), copy = folder + "_recovered", readable = database;
        if (sample.Shutdown == Shutdown.Killed)
        {
            readable = Path.Combine(copy, Engine.DatabaseFile);
            await RecoverCopy(folder, copy);
            File.Move(Path.Combine(copy, sample.DatabaseFile), readable, overwrite: true);
            DeleteAllBut(copy, name => name == Engine.DatabaseFile);
        }

        File.Move(Path.Combine(folder, sample.DatabaseFile), database, overwrite: true);
        await RunSelf(killed: false, "dump", readable, $"{sample.PageSize}", Path.Combine(folder, "expected.json"));
        DeleteAllBut(folder, name => KeptFiles.Contains(name) || (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && name != $"{Engine.LogBaseName}tmp.log"));

        static void DeleteAllBut(string folder, Func<string, bool> keep)
        {
            foreach (string file in Directory.GetFiles(folder).Where(f => !keep(Path.GetFileName(f))))
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>
    /// Recovers a copy of a killed database in <c>&lt;case&gt;_recovered</c>, which stays for the page comparison. esentutl can
    /// point recovery at the copy; JetInit would open the original, whose path is in the logs.
    /// </summary>
    private static async Task RecoverCopy(string folder, string copy)
    {
        Directory.CreateDirectory(copy);
        foreach (string file in Directory.GetFiles(folder))
        {
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        }

        await Run("esentutl.exe", killed: false, "/r", Engine.LogBaseName, $"/d{copy}", $"/l{copy}", $"/s{copy}");
    }

    private static Task RunSelf(bool killed, params string[] arguments) => Run(Environment.ProcessPath!, killed, arguments);

    /// <summary>Runs a program to its end. One that kills itself must do so: an exit code of its own means it failed before.</summary>
    private static async Task Run(string program, bool killed, params string[] arguments)
    {
        const int KilledExitCode = -1;
        using Process process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != (killed ? KilledExitCode : 0))
        {
            throw new InvalidOperationException($"{Path.GetFileName(program)} {string.Join(' ', arguments)}: exit code {process.ExitCode}{Environment.NewLine}{await error}{await output}");
        }
    }
}
