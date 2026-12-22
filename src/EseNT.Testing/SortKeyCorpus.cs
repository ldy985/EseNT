using EseNT.Core.Enums;
using static EseNT.Core.Enums.SortKeyFlags;

namespace EseNT.Testing;

/// <summary>
/// The strings and the locale and flag sets the managed sort keys are compared with Windows on. Generated, always the same.
/// </summary>
internal static class SortKeyCorpus
{
    private const int RandomStrings = 60000;
    private const int LongestRandomString = 24;

    /// <summary>Flag sets besides the engine's default, each run on the locales of <see cref="FlagLocales"/>.</summary>
    private static readonly SortKeyFlags[] FlagSets =
    [
        SortKey,
        SortKey | IgnoreCase,
        SortKey | IgnoreKanaType,
        SortKey | IgnoreCase | IgnoreKanaType,
        SortKey | IgnoreWidth,
        SortKey | IgnoreCase | IgnoreWidth,
        SortKey | IgnoreKanaType | IgnoreWidth,
        SortKey | StringSort,
        SortKey | StringSort | IgnoreSymbols,
        SortKey | IgnoreNonSpace,
        SortKey | IgnoreSymbols,
        SortKey | LinguisticIgnoreCase,
        SortKey | LinguisticIgnoreDiacritic,
        SortKey | LinguisticIgnoreCase | LinguisticIgnoreDiacritic,
        EseDefault | IgnoreNonSpace,
        EseDefault | IgnoreSymbols,
        EseDefault | LinguisticCasing,
        SortKey | IgnoreKanaType | LinguisticIgnoreDiacritic | LinguisticCasing,
    ];

    /// <summary>Plain, kana, double compression, reverse diacritics, a linguistic page table.</summary>
    private static readonly string[] FlagLocales = ["en-US", "ja-JP", "hu-HU", "fr-FR", "tr-TR"];

    private static readonly string[] Words =
    [
        "file", "File", "FILE", "resume", "r\u00e9sum\u00e9", "co-op", "coop", "co op", "can't", "cant", "Stra\u00dfe", "Strasse",
        "\u00c6on", "aeon", "na\u00efve", "naive", "a\u0308", "\u00e4", "\uff21\uff22\uff23", "ABC", "\u30ab\u30bf\u30ab\u30ca", "\u304b\u305f\u304b\u306a",
        "\uff76\uff80\uff76\uff85", @"C:\Windows\System32", "{00000000-0000-0000-0000-000000000000}", "a\tb", " a", "a ", "-a", "a-", "--", "''",
    ];

    /// <summary>Every sort id a locale of this Windows uses with the engine's flags, and every flag set on a few locales.</summary>
    public static IReadOnlyList<(string Locale, SortKeyFlags Flags)> Cases(IEnumerable<string> localePerSortId) =>
    [
        .. localePerSortId.Select(locale => (locale, SortKeyFlags.EseDefault))
            .Concat(FlagSets.SelectMany(flags => FlagLocales.Select(locale => (locale, flags))))
            .Concat([("az-Latn-AZ", SortKey | LinguisticCasing), ("lt-LT", SortKey | LinguisticCasing), ("hu-HU", SortKey | StringSort | IgnoreNonSpace)])
            .Distinct(),
    ];

    /// <summary>
    /// The strings: every code unit alone (unpaired surrogates too, as the engine does not check UTF-16), the supplementary
    /// planes in steps, pairs of ASCII characters, code units between two letters, combining sequences, words, and random
    /// strings over mixed scripts.
    /// </summary>
    public static List<string> Strings(int seed)
    {
        char[] ascii = Range(0x20, 0x7F);
        char[] marks = [.. Range(0x300, 0x370), '\u3099', '\u309A', '\u064B', '\u05B0', '\u093C', '\u1AB0', '\u20D0'];
        var strings = new List<string>();
        strings.AddRange(Range(1, 0x10000).Select(c => c.ToString()));
        strings.AddRange(["\0", "A\0B"]);
        for (int codePoint = 0x10000; codePoint < 0x110000; codePoint += 7)
        {
            strings.Add(char.ConvertFromUtf32(codePoint));
        }

        strings.AddRange(ascii.SelectMany(a => ascii.Select(b => string.Concat([a, b]))));
        for (int unit = 1; unit < 0x10000; unit += 3)
        {
            strings.Add(string.Concat(['a', (char)unit, 'b']));
        }

        strings.AddRange("aE\u03B1\u0430\u3042\u30AB\uAC00".SelectMany(letter => marks.Select(mark => string.Concat([letter, mark]))));
        strings.AddRange(marks.Take(40).SelectMany(first => marks.Take(40).Where((_, i) => i % 3 == 0).Select(second => string.Concat(['a', first, second]))));
        strings.AddRange(Words);
        AddRandom(strings, ascii, marks, new Random(seed));
        return strings;
    }

    private static void AddRandom(List<string> strings, char[] ascii, char[] marks, Random random)
    {
        char[][] pools =
        [
            ascii, Range(0xA0, 0x250), Range(0x370, 0x530), Range(0x3040, 0x3100), Range(0xFF00, 0xFFF0), Range(0x4E00, 0x4F00), Range(0xAC00, 0xAD00),
            Range(0x1100, 0x1200), Range(0x5D0, 0x700), Range(0x900, 0xA00), Range(0xE00, 0xE80), marks, Range(0x2000, 0x2100), Range(1, 0x10000),
        ];
        char[][] withAscii = [.. pools.Select(pool => (char[])[.. ascii, .. pool])];
        for (int i = 0; i < RandomStrings; i++)
        {
            char[] pool = random.Next(5) < 3 ? pools[random.Next(pools.Length)] : withAscii[random.Next(pools.Length)];
            strings.Add(new string(random.GetItems(pool, random.Next(1, LongestRandomString + 1))));
        }
    }

    /// <summary>The code units from <paramref name="first"/> up to, not including, <paramref name="end"/>.</summary>
    private static char[] Range(int first, int end) => [.. Enumerable.Range(first, end - first).Select(unit => (char)unit)];
}
