// Builds the data of the samples folder (the Resources of the test projects) from engine-written samples and from
// Windows itself.
//
//   dotnet run tools\MakeTestResources.cs -- <sample root (…\sample\out)> <samples folder>
//
// Everything written here comes from esent.dll (the sample databases and their engine dumps) or from LCMapStringEx (the
// sort keys); nothing comes from the reader. Windows only. The engine-keys database is made separately by review\UniKeys
// (UniKeys <Resources>\Databases\enginekeys <oracle.jsonl> 150 small).
#:property TargetFramework=net11.0
#:property AllowUnsafeBlocks=true
#:property TreatWarningsAsErrors=false
#:property PublishAot=false
#:property NoWarn=IL2026;IL3050

using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: MakeTestResources <sample root> <samples folder>");
    return 2;
}

string sampleRoot = Path.GetFullPath(args[0]), resources = Path.GetFullPath(args[1]);
var json = new JsonSerializerOptions { WriteIndented = true };

// 1. Whole databases with the engine's own dump (expected.json): small page, large page, no primary key, deleted
//    columns, the edge-case set, and a dirty database with its logs.
string[] databases =
[
    "review_values_p4096", "review_values_p16384", "review_nopk_p4096", "review_delcols_p4096", "edge_p4096",
    // Dirty, with their logs: flag-insert redo; random operations with undo; splits and merges; a second page size.
    "review_replay_flaginsert_p4096", "review_replay_rand4_dupundo_p4096", "review_replay_merge6_p4096", "review_replay_rand3_p8192",
];
foreach (string name in databases)
{
    string from = Path.Combine(sampleRoot, name), to = Path.Combine(resources, "Databases", name);
    Directory.CreateDirectory(to);
    foreach (string file in Directory.GetFiles(from))
    {
        string leaf = Path.GetFileName(file);
        // The database, its logs and checkpoint, the engine dump and the case description; not the engine's reserve and temp files.
        if (leaf is "test.edb" or "expected.json" or "regress.json" or "tst.chk" || (leaf.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && leaf != "tsttmp.log"))
        {
            File.Copy(file, Path.Combine(to, leaf), overwrite: true);
        }
    }
}

// 2. Negative controls and format versions as patches of a clean base: every sample that differs from review_values
//    of its page size in at most 64 bytes. The outcome the engine had is in the sample's regress.json; a sample with
//    an expected.json must read like the base (the same dump) once it is opened as regress.json says.
var patches = new JsonArray();
foreach (string dir in Directory.GetDirectories(sampleRoot).Order(StringComparer.Ordinal))
{
    string name = Path.GetFileName(dir);
    string edb = Path.Combine(dir, "test.edb");
    string baseName = name.EndsWith("_p4096", StringComparison.Ordinal) ? "review_values_p4096" : name.EndsWith("_p16384", StringComparison.Ordinal) ? "review_values_p16384" : "";
    if (baseName.Length == 0 || name == baseName || !File.Exists(edb) || Directory.GetFiles(dir, "*.log").Length > 0)
    {
        continue;
    }

    byte[] a = File.ReadAllBytes(Path.Combine(sampleRoot, baseName, "test.edb")), b = File.ReadAllBytes(edb);
    if (a.Length != b.Length)
    {
        continue;
    }

    var runs = new JsonArray();
    int differing = 0;
    for (int i = 0; i < a.Length && differing <= 64; i++)
    {
        if (a[i] == b[i])
        {
            continue;
        }

        int start = i;
        while (i < a.Length && a[i] != b[i])
        {
            i++;
        }

        differing += i - start;
        runs.Add(new JsonObject { ["offset"] = start, ["bytes"] = Convert.ToHexString(b, start, i - start) });
    }

    if (differing is 0 or > 64)
    {
        continue;
    }

    string expected = Path.Combine(dir, "expected.json");
    bool sameDump = File.Exists(expected) && File.ReadAllBytes(expected).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(sampleRoot, baseName, "expected.json")));
    if (File.Exists(expected) && !sameDump)
    {
        continue; // its own data: not a patch of the base
    }

    string regress = Path.Combine(dir, "regress.json");
    patches.Add(new JsonObject
    {
        ["name"] = name,
        ["base"] = baseName,
        ["readsLikeBase"] = sameDump,
        ["regress"] = File.Exists(regress) ? JsonNode.Parse(File.ReadAllText(regress)) : new JsonObject(),
        ["patches"] = runs,
    });
}

Directory.CreateDirectory(Path.Combine(resources, "Databases"));
File.WriteAllText(Path.Combine(resources, "Databases", "Patches.json"), patches.ToJsonString(json));
Console.WriteLine($"databases {databases.Length}, patch cases {patches.Count}");

// 3. Sort keys from LCMapStringEx: per locale and flag set a fixed list of strings chosen to reach each part of the
//    algorithm, plus seeded random strings over the same alphabets. The weight table itself (SortDefault.nls) is a file
//    of Windows and is not copied: the tests read the one of the running system when its version is the recorded one.
Directory.CreateDirectory(Path.Combine(resources, "Nls"));

string[] alphabets =
[
    "abcxyzABCXYZ019 ",                                   // letters, digits, space
    "éÉàôüßÆæœñåø", // precomposed, expansions
    "áèôüñç̣̄", // nonspacing marks
    "-'.,;:!?_/\\()[]{}@#$%&*+<=>|~^\"`",                 // special weights, punctuation, symbols
    "chCHllLLrrdzDZszSZcsCSgyGYnyNYtyTYzsZSljLJnjNJdžDžǄǅǆ", // contractions
    "iİıI",                                     // Turkic casing
    "あいアイｱｲーゝゞヽヾ々ﾞﾟっッ", // kana, repeat and length marks
    "Ａａ０　①²",              // width
    "각낸ᅟᅠꥠힰퟋ가한", // hangul and old jamo
    "一二三字漢語龥㐀",   // ideographs
    "𠀀😀󠄀𐏿",    // surrogates, variation selectors
    "абвАΑαאاकก", // other scripts
    "\u0001\u0009\u007F­​￾͸",   // controls, ignorables, unassigned, private use
];
(string Locale, uint Flags)[] specs =
[
    ("en-US", 0x30401), ("en-US", 0x400), ("en-US", 0x401), ("en-US", 0x10400), ("en-US", 0x20400), ("en-US", 0x20401), ("en-US", 0x30400),
    ("en-US", 0x1400), ("en-US", 0x1404), ("en-US", 0x402), ("en-US", 0x404), ("en-US", 0x410), ("en-US", 0x420), ("en-US", 0x430),
    ("en-US", 0x30403), ("en-US", 0x30405), ("en-US", 0x8030401),
    ("fr-FR", 0x30401), ("fr-FR", 0x400), ("fr-FR", 0x402), ("hu-HU", 0x30401), ("hu-HU", 0x400), ("hu-HU", 0x1402),
    ("tr-TR", 0x30401), ("tr-TR", 0x8030401), ("tr-TR", 0x8010420), ("az-Latn-AZ", 0x8000400), ("lt-LT", 0x8000400), ("lv-LV", 0x30401),
    ("hr-HR", 0x30401), ("es-ES_tradnl", 0x30401), ("de-DE_phoneb", 0x30401), ("cs-CZ", 0x30401), ("da-DK", 0x30401), ("sv-SE", 0x30401),
    ("ja-JP", 0x30401), ("ja-JP", 0x400), ("ja-JP", 0x10400), ("ja-JP", 0x20400), ("ja-JP_radstr", 0x30401), ("ko-KR", 0x30401), ("ko-KR", 0x400),
    ("zh-CN", 0x30401), ("zh-CN_stroke", 0x30401), ("zh-TW", 0x30401), ("zh-TW_pronun", 0x30401), ("zh-HK", 0x30401), ("zh-TW_radstr", 0x30401),
    ("ka-GE_modern", 0x30401), ("th-TH", 0x30401), ("ar-SA", 0x30401), ("hi-IN", 0x30401), ("ru-RU", 0x30401),
];

byte[] nls = File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Globalization", "Sorting", "SortDefault.nls"));
uint tableVersion = BitConverter.ToUInt32(nls, checked((int)BitConverter.ToUInt32(nls, 12)));
var cases = new JsonArray();
long keys = 0;
foreach ((string locale, uint flags) in specs)
{
    var info = new NLSVERSIONINFOEX { dwNLSVersionInfoSize = (uint)Marshal.SizeOf<NLSVERSIONINFOEX>() };
    if (!Native.GetNLSVersionEx(1 /* COMPARE_STRING */, locale, ref info))
    {
        Console.Error.WriteLine($"{locale}: not a locale of this Windows, left out");
        continue;
    }

    if (info.dwNLSVersion != tableVersion)
    {
        Console.Error.WriteLine($"{locale} has NLS version 0x{info.dwNLSVersion:X8}, the SortDefault.nls of this Windows 0x{tableVersion:X8}");
        return 1;
    }

    var rng = new Random(StableSeed(locale) ^ unchecked((int)flags));
    var texts = new List<string> { "" };
    foreach (string alphabet in alphabets)
    {
        texts.Add(alphabet);
        for (int i = 0; i + 1 < alphabet.Length; i += 2)
        {
            texts.Add(alphabet.Substring(i, 2));
        }
    }

    for (int n = 0; n < 220; n++)
    {
        var sb = new StringBuilder();
        // Mostly one alphabet per string (so contractions and jamo sequences form), sometimes a mix.
        string home = alphabets[rng.Next(alphabets.Length)];
        int length = rng.Next(1, n % 20 == 0 ? 90 : 12);
        for (int i = 0; i < length; i++)
        {
            string alphabet = rng.Next(5) == 0 ? alphabets[rng.Next(alphabets.Length)] : home;
            sb.Append(alphabet[rng.Next(alphabet.Length)]);
        }

        texts.Add(sb.ToString());
    }

    var rows = new JsonArray();
    foreach (string text in texts)
    {
        byte[]? key = SortKey(locale, flags, text);
        if (key is not null)
        {
            rows.Add(new JsonObject { ["s"] = Convert.ToHexString(MemoryMarshal.AsBytes(text.AsSpan())), ["k"] = Convert.ToHexString(key) });
            keys++;
        }
    }

    cases.Add(new JsonObject { ["locale"] = locale, ["flags"] = flags, ["sortId"] = info.guidCustomVersion.ToString(), ["rows"] = rows });
}

var sortKeys = new JsonObject { ["nlsVersion"] = tableVersion, ["cases"] = cases };
File.WriteAllText(Path.Combine(resources, "Nls", "SortKeys.json"), sortKeys.ToJsonString());
Console.WriteLine($"sort key cases {cases.Count}, keys {keys}");
return 0;

static int StableSeed(string s)
{
    int h = 17;
    foreach (char c in s)
    {
        h = unchecked((h * 31) + c);
    }

    return h;
}

static byte[]? SortKey(string locale, uint flags, string text)
{
    // LCMapStringEx refuses an empty source; the key of the empty string is the four separators and the terminator.
    if (text.Length == 0)
    {
        return [1, 1, 1, 1, 0];
    }

    int size = Native.LCMapStringEx(locale, flags, text, text.Length, null, 0, 0, 0, 0);
    if (size <= 0)
    {
        return null;
    }

    byte[] key = new byte[size];
    return Native.LCMapStringEx(locale, flags, text, text.Length, key, size, 0, 0, 0) == size ? key : null;
}

[StructLayout(LayoutKind.Sequential)]
struct NLSVERSIONINFOEX
{
    public uint dwNLSVersionInfoSize;
    public uint dwNLSVersion;
    public uint dwDefinedVersion;
    public uint dwEffectiveId;
    public Guid guidCustomVersion;
}

static partial class Native
{
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial int LCMapStringEx(string locale, uint flags, string source, int sourceLength, byte[]? destination, int destinationSize, nint versionInfo, nint reserved, nint sortHandle);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetNLSVersionEx(uint function, string locale, ref NLSVERSIONINFOEX info);
}
