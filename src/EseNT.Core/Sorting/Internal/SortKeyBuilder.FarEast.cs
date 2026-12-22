using EseNT.Core.Enums;

namespace EseNT.Core.Sorting.Internal;

/// <content>Far East special characters and conjoining jamo.</content>
internal ref partial struct SortKeyBuilder
{
    private const int ExtraRuns = 4;

    private const ushort NoWeight = 0xFFFF; // a repeat mark with nothing before it

    private const ushort KanaVowelMask = 0xFF87;  // leaves the vowel of a kana weight, which a prolonged-sound mark repeats

    private const byte JamoMarker = 0xFF;         // before each of the three extra weights of a jamo sequence
    private const byte FillerWeight = 0x80;       // added to the first of them when a filler took part
    private const char LeadingFiller = '\u115F';
    private const char VowelFiller = '\u1160';
    private const char FirstSyllable = '\uAC00';
    private const char BeforeFirstSyllable = '\u3260'; // sorts before every syllable
    private const int VowelCount = 21;
    private const int TrailingCount = 28;

    /// <summary>kernel32 pXWDrop: the value of each extra run that is left out at its end.</summary>
    private static ReadOnlySpan<byte> ExtraFillers =>
    [
        (byte)(CaseWeights.ExtraBase | CaseWeights.Small),
        (byte)ExtraSelector.Itself,
        (byte)(CaseWeights.ExtraBase | CaseWeights.Kana),
        (byte)(CaseWeights.ExtraBase | CaseWeights.Width),
    ];

    /// <summary>kernel32 pXWSeparator: the byte after each extra run.</summary>
    private static ReadOnlySpan<byte> ExtraSeparators => [0xFF, 0x02, 0xFF, 0xFF];

    /// <summary>What a Far East special character stands for: the second extra weight.</summary>
    private enum ExtraSelector : byte
    {
        /// <summary>A kana with a weight of its own.</summary>
        Itself = 3,

        /// <summary>A repeat mark (alphanumeric weight 0).</summary>
        Repeat = 4,

        /// <summary>A prolonged-sound mark (alphanumeric weight 1).</summary>
        Prolonged = 5,
    }

    private static bool IsLeadingJamo(char unit) => unit is >= '\u1100' and <= '\u115F' or >= '\uA960' and <= '\uA97C';

    private static bool IsVowelJamo(char unit) => unit is >= '\u1160' and <= '\u11A7' or >= '\uD7B0' and <= '\uD7C6';

    private static bool IsTrailingJamo(char unit) => unit is >= '\u11A8' and <= '\u11FF' or >= '\uD7CB' and <= '\uD7FB';

    /// <summary>A kana, or a mark that takes the weight of the character before it.</summary>
    private void AppendFarEastSpecial(SortWeight weight)
    {
        CaseWeights ownCase = (_caseMask & weight.Case) | CaseWeights.ExtraBase;
        ushort unicode;
        if (weight.Alphanumeric > 1)
        {
            unicode = GetKanaWeight(weight);
            AppendExtraWeights(ownCase, ExtraSelector.Itself, ownCase);
        }
        else if (!TryGetPreceding(out SortWeight preceding))
        {
            unicode = NoWeight;
        }
        else if (preceding.Script != ScriptMember.FarEastSpecial)
        {
            unicode = preceding.Unicode;
        }
        else
        {
            unicode = GetKanaWeight(preceding);
            CaseWeights precedingCase = (_caseMask & preceding.Case) | CaseWeights.ExtraBase;
            if (weight.Alphanumeric == 0)
            {
                AppendExtraWeights(precedingCase, ExtraSelector.Repeat, precedingCase);
            }
            else
            {
                unicode &= KanaVowelMask;
                AppendExtraWeights(precedingCase, ExtraSelector.Prolonged, ownCase);
            }
        }

        _unicodeWeights.Add((byte)(unicode >> 8));
        _unicodeWeights.Add((byte)(unicode & 0xFF));
        if (HasThreeByteWeight((ScriptMember)(unicode >> 8)))
        {
            _unicodeWeights.Add(_position == 0 ? (byte)0 : GetWeight(_source[_position - 1]).Diacritic);
        }

        if (unicode != NoWeight)
        {
            _diacriticWeights.Add(GetDiacriticWeight(weight));
            _caseWeights.Add(MinimalWeight);
        }
    }

    private static ushort GetKanaWeight(SortWeight weight) => (ushort)(((byte)ScriptMember.Kana << 8) | weight.Alphanumeric);

    /// <summary>The character a mark at the current position belongs to: the one before it that has a weight and is no mark itself.</summary>
    private readonly bool TryGetPreceding(out SortWeight preceding)
    {
        for (int i = _position - 1; i >= 0; i--)
        {
            preceding = GetWeight(_source[i]);
            switch (preceding.Script)
            {
                case ScriptMember.Unsortable or ScriptMember.NonspacingMark:
                case ScriptMember.FarEastSpecial when preceding.Alphanumeric <= 1:
                    continue;
                default:
                    return preceding.Script != ScriptMember.Expansion;
            }
        }

        preceding = default;
        return false;
    }

    private void AppendExtraWeights(CaseWeights weight, ExtraSelector selector, CaseWeights width) => _extraWeights.Add(
    [
        (byte)(weight & (CaseWeights.ExtraBase | CaseWeights.Small)),
        (byte)selector,
        (byte)(weight & (CaseWeights.ExtraBase | CaseWeights.Kana)),
        (byte)(width & (CaseWeights.ExtraBase | CaseWeights.Width)),
    ]);

    /// <summary>The four extra runs, each without its filler at the end. NORM_IGNORENONSPACE leaves out the first two.</summary>
    private void AppendExtraSection()
    {
        int firstRun = 0;
        if (_flags.HasFlag(SortKeyFlags.IgnoreNonSpace))
        {
            _unicodeWeights.Add(ExtraSeparators[..2]);
            firstRun = 2;
        }

        ReadOnlySpan<byte> weights = _extraWeights.Written;
        for (int run = firstRun; run < ExtraRuns; run++)
        {
            int end = weights.Length;
            while (end > 0 && weights[end - ExtraRuns + run] == ExtraFillers[run])
            {
                end -= ExtraRuns;
            }

            for (int i = run; i < end; i += ExtraRuns)
            {
                _unicodeWeights.Add(weights[i]);
            }

            _unicodeWeights.Add(ExtraSeparators[run]);
        }
    }

    /// <summary>
    /// Conjoining jamo (kernel32 MapOldHangulSortKey; sortkeys.md 5): a leading consonant, a vowel and a trailing consonant
    /// sort next to a modern syllable, with three extra weights. Returns the number of code units taken.
    /// </summary>
    private int AppendJamo(SortWeight weight)
    {
        char unit = _source[_position];
        bool isLeading = IsLeadingJamo(unit);
        if (!isLeading && !IsVowelJamo(unit) && !IsTrailingJamo(unit))
        {
            _unicodeWeights.Add(weight.Alphanumeric);
            _unicodeWeights.Add(weight.Diacritic);
            _diacriticWeights.Add(MinimalWeight);
            _caseWeights.Add((byte)(weight.Case & CaseWeights.Weight));
            return 1;
        }

        // A filler stands in for a missing leading consonant or vowel and takes no code unit.
        ReadOnlySpan<char> rest = _source[_position..];
        int length = isLeading ? 1 : 0;
        char leadingUnit = isLeading ? unit : LeadingFiller;
        char vowelUnit = length < rest.Length && IsVowelJamo(rest[length]) ? rest[length++] : VowelFiller;
        JamoWeight leading = _sort.Table.GetJamo(leadingUnit);
        JamoWeight vowel = _sort.Table.GetJamo(vowelUnit);
        JamoWeight trailing = length < rest.Length && IsTrailingJamo(rest[length]) ? _sort.Table.GetJamo(rest[length++]) : default;
        bool hasFiller = leadingUnit == LeadingFiller || vowelUnit == VowelFiller;
        if ((leading.Composes | vowel.Composes | trailing.Composes) == 0)
        {
            // Only the first jamo, with a vowel filler.
            leading = _sort.Table.GetJamo(unit);
            vowel = _sort.Table.GetJamo(VowelFiller);
            trailing = default;
            length = 1;
            hasFiller = true;
        }

        byte leadingExtra = leading.ExtraWeight;
        char syllable = ComposeSyllable(leading, vowel, trailing);
        if (hasFiller)
        {
            // Before the syllable instead of after it.
            syllable = syllable > FirstSyllable ? (char)(syllable - 1) : BeforeFirstSyllable;
            leadingExtra = unchecked((byte)(leadingExtra + FillerWeight));
        }

        SortWeight syllableWeight = GetWeight(syllable);
        _unicodeWeights.Add(
        [
            (byte)syllableWeight.Script, syllableWeight.Alphanumeric,
            JamoMarker, Math.Max(leadingExtra, MinimalWeight),
            JamoMarker, Math.Max(vowel.ExtraWeight, MinimalWeight),
            JamoMarker, Math.Max(trailing.ExtraWeight, MinimalWeight),
        ]);
        _diacriticWeights.Add(MinimalWeight);
        _caseWeights.Add(MinimalWeight);
        return length;
    }

    /// <summary>The modern syllable of the greatest L, V and T among the three.</summary>
    private static char ComposeSyllable(JamoWeight leading, JamoWeight vowel, JamoWeight trailing)
    {
        int l = Greatest(leading.LeadingIndex, vowel.LeadingIndex, trailing.LeadingIndex);
        int v = Greatest(leading.VowelIndex, vowel.VowelIndex, trailing.VowelIndex);
        int t = Greatest(leading.TrailingIndex, vowel.TrailingIndex, trailing.TrailingIndex);
        return unchecked((char)(FirstSyllable + (((l * VowelCount) + v) * TrailingCount) + t));

        static int Greatest(int a, int b, int c) => Math.Max(Math.Max(0, a), Math.Max(b, c));
    }
}
