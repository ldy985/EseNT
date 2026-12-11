using System.Globalization;
using System.Text;
using System.Text.Json;
using EseNT.Cli;
using EseNT.Core;
using EseNT.Core.Exceptions;
using EseNT.Core.Keys;
using EseNT.Core.Log;
using EseNT.Core.Records;
using EseNT.Core.Redo;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using static EseNT.Cli.Program;

namespace EseNT.Testing;

internal static partial class Checks
{
    /// <summary>
    /// Dumps and compares every sample under <paramref name="root"/> (a directory holding expected.json and test.edb),
    /// writes the dumps, comparisons and replay counters to <paramref name="outDir"/>, and prints one table.
    /// </summary>
    internal static int Regress(Mode mode, string root, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var samples = Directory.EnumerateFiles(root, "test.edb", SearchOption.AllDirectories)
            .Select(f => Path.GetDirectoryName(f)!)
            .Where(d => File.Exists(Path.Combine(d, "expected.json")) || File.Exists(Path.Combine(d, "regress.json")))
            .OrderBy(d => Path.GetRelativePath(root, d), StringComparer.Ordinal)
            .ToList();

        var original = Console.Out;
        Console.WriteLine($"regress mode {mode}: {samples.Count} samples under {root}");
        Console.WriteLine($"{"sample",-30} {"state",-15} {"values",7} {"mismatch",8} {"applied",8} {"skipped",8} {"undone",7} {"unimpl",7} {"pages",6} result");
        int failing = 0;
        long totalMismatch = 0;
        foreach (var dir in samples)
        {
            string name = Path.GetRelativePath(root, dir).Replace('\\', '_').Replace('/', '_');
            string json = Path.Combine(outDir, name + ".json");
            string cmpPath = Path.Combine(outDir, name + ".compare.txt");
            var cmpText = new StringWriter();
            var side = RegressSidecar.Load(Path.Combine(dir, "regress.json"));
            string expectedPath = Path.Combine(dir, "expected.json");
            DumpResult dr;
            int cmpRc = -1;
            long compared = -1, mismatch = -1;
            string extra = "";
            try
            {
                Console.SetOut(TextWriter.Null);
                dr = DumpCore(Path.Combine(dir, "test.edb"), json, mode, verbose: false, side.ToOptions());
                if (dr.Rc == 0 && File.Exists(expectedPath) && side.ExpectError is null)
                {
                    Console.SetOut(cmpText);
                    cmpRc = Compare(json, expectedPath);
                }

                if (side.DefaultMustFail is not null)
                {
                    var d2 = DumpCore(Path.Combine(dir, "test.edb"), json + ".default.json", mode, verbose: false, null);
                    if (d2.Rc == 0 || d2.ErrorType != side.DefaultMustFail)
                    {
                        extra = $"default options did not fail with {side.DefaultMustFail} (rc {d2.Rc} {d2.ErrorType})";
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                dr = new DumpResult(1, "error", null, $"{ex.GetType().Name}: {ex.Message}", ErrorType: ex.GetType().Name);
            }
            finally
            {
                Console.SetOut(original);
            }

            File.WriteAllText(cmpPath, cmpText.ToString());
            var m = System.Text.RegularExpressions.Regex.Match(cmpText.ToString(), @"TOTAL values\+schema compared (\d+), mismatches (\d+)");
            if (m.Success)
            {
                compared = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                mismatch = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                totalMismatch += mismatch;
            }

            var rs = dr.Stats;
            long applied = rs is null ? 0 : rs.Applied.Values.Sum();
            long skipped = rs is null ? 0 : rs.SkippedDbtime.Values.Sum();
            long undone = rs is null ? 0 : rs.Undone.Values.Sum();
            long unimpl = rs is null ? 0 : rs.Unimplemented.Values.Sum();
            long pages = rs is null ? 0 : rs.PagesChanged;
            string result;
            if (side.ExpectError is not null)
            {
                result = dr.Rc != 0 && dr.ErrorType == side.ExpectError
                    ? "OK (refused: " + dr.ErrorType + ")"
                    : $"ERROR expected {side.ExpectError}, got rc {dr.Rc} {dr.ErrorType}";
            }
            else if (dr.Rc != 0)
            {
                result = "ERROR " + dr.Error;
            }
            else if (mismatch < 0)
            {
                result = "ERROR no compare total";
            }
            else
            {
                result = mismatch == 0 && cmpRc == 0 ? "OK" : "MISMATCH";
            }

            if (result.StartsWith("OK", StringComparison.Ordinal) && side.ExpectCorrections is int ec && dr.Corrections != ec)
            {
                result = $"ERROR expected {ec} corrections, got {dr.Corrections}";
            }

            string recDir = dir + "_recovered";
            if (result == "OK" && mode == Mode.Auto && File.Exists(Path.Combine(recDir, "test.edb")))
            {
                // Strict page-level comparison against the engine-recovered copy (ReplayStrict.cs); fails on any non-benign difference.
                var sr = ReplayStrict.Compare(Path.Combine(dir, "test.edb"), Path.Combine(recDir, "test.edb"));
                using (var sw = new StreamWriter(Path.Combine(outDir, name + ".strict.txt")))
                {
                    ReplayStrict.Write(sw, sr);
                }

                result = sr.NonBenign == 0 ? $"OK (strict: {sr.BenignCount} benign)" : $"STRICT {sr.NonBenign} non-benign differences (see {name}.strict.txt)";
            }

            if (result.StartsWith("OK", StringComparison.Ordinal) && side.ExpectShadow is bool es && dr.CatalogFromShadow != es)
            {
                result = $"ERROR expected CatalogFromShadow={es}, got {dr.CatalogFromShadow}";
            }

            if (result.StartsWith("OK", StringComparison.Ordinal) && dr.Backstops != 0)
            {
                result = $"ERROR {dr.Backstops} backstop conversions";
            }

            if (result.StartsWith("OK", StringComparison.Ordinal) && extra.Length > 0)
            {
                result = "ERROR " + extra;
            }
            else if (result.StartsWith("OK", StringComparison.Ordinal) && dr.Corrections > 0)
            {
                result += $" ({dr.Corrections} corrected)";
            }

            if (!result.StartsWith("OK", StringComparison.Ordinal))
            {
                failing++;
            }

            string Cell(long v) => v < 0 ? "-" : v.ToString(CultureInfo.InvariantCulture);
            Console.WriteLine($"{name,-30} {dr.State,-15} {Cell(compared),7} {Cell(mismatch),8} {applied,8} {skipped,8} {undone,7} {unimpl,7} {pages,6} {result}");
        }

        Console.WriteLine($"regress: {samples.Count - failing} of {samples.Count} OK, {failing} not OK, total mismatches {totalMismatch}");
        return failing == 0 ? 0 : 1;
    }
}
