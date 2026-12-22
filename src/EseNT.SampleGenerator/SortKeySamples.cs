using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using EseNT.Core.Enums;
using EseNT.Testing;
using static EseNT.Core.Enums.SortKeyFlags;

namespace EseNT.SampleGenerator;

/// <summary>
/// The sort keys of the default tests: per locale and flag set, fixed strings that reach each part of the algorithm and
/// random ones over the same alphabets, with the key LCMapStringEx returns.
/// </summary>
internal static class SortKeySamples
{
    private const int RandomStrings = 220;

    private static readonly string[] Alphabets =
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

    private static readonly (string Locale, SortKeyFlags Flags)[] Cases =
    [
        ("en-US", EseDefault),
        ("en-US", SortKey),
        ("en-US", SortKey | IgnoreCase),
        ("en-US", SortKey | IgnoreKanaType),
        ("en-US", SortKey | IgnoreWidth),
        ("en-US", SortKey | IgnoreCase | IgnoreWidth),
        ("en-US", SortKey | IgnoreKanaType | IgnoreWidth),
        ("en-US", SortKey | StringSort),
        ("en-US", SortKey | StringSort | IgnoreSymbols),
        ("en-US", SortKey | IgnoreNonSpace),
        ("en-US", SortKey | IgnoreSymbols),
        ("en-US", SortKey | LinguisticIgnoreCase),
        ("en-US", SortKey | LinguisticIgnoreDiacritic),
        ("en-US", SortKey | LinguisticIgnoreCase | LinguisticIgnoreDiacritic),
        ("en-US", EseDefault | IgnoreNonSpace),
        ("en-US", EseDefault | IgnoreSymbols),
        ("en-US", EseDefault | LinguisticCasing),
        ("fr-FR", EseDefault),
        ("fr-FR", SortKey),
        ("fr-FR", SortKey | IgnoreNonSpace),
        ("hu-HU", EseDefault),
        ("hu-HU", SortKey),
        ("hu-HU", SortKey | StringSort | IgnoreNonSpace),
        ("tr-TR", EseDefault),
        ("tr-TR", EseDefault | LinguisticCasing),
        ("tr-TR", SortKey | IgnoreKanaType | LinguisticIgnoreDiacritic | LinguisticCasing),
        ("az-Latn-AZ", SortKey | LinguisticCasing),
        ("lt-LT", SortKey | LinguisticCasing),
        ("lv-LV", EseDefault),
        ("hr-HR", EseDefault),
        ("es-ES_tradnl", EseDefault),
        ("de-DE_phoneb", EseDefault),
        ("cs-CZ", EseDefault),
        ("da-DK", EseDefault),
        ("sv-SE", EseDefault),
        ("ja-JP", EseDefault),
        ("ja-JP", SortKey),
        ("ja-JP", SortKey | IgnoreKanaType),
        ("ja-JP", SortKey | IgnoreWidth),
        ("ja-JP_radstr", EseDefault),
        ("ko-KR", EseDefault),
        ("ko-KR", SortKey),
        ("zh-CN", EseDefault),
        ("zh-CN_stroke", EseDefault),
        ("zh-TW", EseDefault),
        ("zh-TW_pronun", EseDefault),
        ("zh-HK", EseDefault),
        ("zh-TW_radstr", EseDefault),
        ("ka-GE_modern", EseDefault),
        ("th-TH", EseDefault),
        ("ar-SA", EseDefault),
        ("hi-IN", EseDefault),
        ("ru-RU", EseDefault),
    ];

    public static void Write(string path)
    {
        uint nlsVersion = WindowsSortKeys.GetVersion(Cases[0].Locale).Version;
        var cases = new JsonArray();
        byte[] key = new byte[4096];
        foreach ((string locale, SortKeyFlags flags) in Cases)
        {
            (uint version, Guid sortId) = WindowsSortKeys.GetVersion(locale);
            if (version != nlsVersion)
            {
                throw new InvalidOperationException($"{locale} has NLS version 0x{version:X8}, {Cases[0].Locale} 0x{nlsVersion:X8}");
            }

            var rows = new JsonArray();
            foreach (string text in Strings(new Random(Seed(locale) ^ unchecked((int)flags))))
            {
                // LCMapStringEx refuses an empty string; its key is the separators and the terminator alone.
                ReadOnlySpan<byte> sortKey = text.Length == 0 ? [1, 1, 1, 1, 0] : key.AsSpan(0, WindowsSortKeys.GetSortKey(locale, text, key, flags));
                if (!sortKey.IsEmpty)
                {
                    rows.Add(new JsonObject { ["s"] = Convert.ToHexString(MemoryMarshal.AsBytes(text.AsSpan())), ["k"] = Convert.ToHexString(sortKey) });
                }
            }

            cases.Add(new JsonObject { ["locale"] = locale, ["flags"] = (uint)flags, ["sortId"] = sortId.ToString(), ["rows"] = rows });
        }

        File.WriteAllText(path, new JsonObject { ["nlsVersion"] = nlsVersion, ["cases"] = cases }.ToJsonString());
        Console.WriteLine($"{cases.Count} locale and flag sets in {path}");
    }

    private static List<string> Strings(Random random)
    {
        var texts = new List<string> { "" };
        foreach (string alphabet in Alphabets)
        {
            texts.Add(alphabet);
            for (int i = 0; i + 1 < alphabet.Length; i += 2)
            {
                texts.Add(alphabet.Substring(i, 2));
            }
        }

        // Mostly one alphabet per string, so that contractions and jamo sequences form; every twentieth string may be long.
        for (int n = 0; n < RandomStrings; n++)
        {
            string home = Alphabets[random.Next(Alphabets.Length)];
            char[] text = new char[random.Next(1, n % 20 == 0 ? 90 : 12)];
            foreach (ref char c in text.AsSpan())
            {
                string alphabet = random.Next(5) == 0 ? Alphabets[random.Next(Alphabets.Length)] : home;
                c = alphabet[random.Next(alphabet.Length)];
            }

            texts.Add(new string(text));
        }

        return texts;
    }

    private static int Seed(string locale) => locale.Aggregate(17, (hash, c) => unchecked((hash * 31) + c));
}
