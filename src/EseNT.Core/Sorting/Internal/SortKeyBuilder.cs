using EseNT.Core.Enums;

namespace EseNT.Core.Sorting.Internal;

/// <summary>
/// Builds one sort key (kernel32 SortGetSortKey; sortkeys.md 4). A key has five sections: unicode, diacritic, case, extra
/// (Far East special characters) and special (punctuation) weights. The unicode weights come first, so the key is finished
/// in their run.
/// </summary>
/// <remarks>
/// kernel32 carries newer variants of four details behind feature switches that are off (Feature_FixBug32498229: expansions
/// whose parts are special characters; 32772476: saturating sums of nonspacing marks; 32772516 and 32793759: diacritics of
/// Far East special characters). The keys LCMapStringEx returns (Windows 10.0.26200, NLS 6.5.2) follow the older variants, and
/// only those are implemented. A build with a switch on would give other keys.
/// </remarks>
internal ref partial struct SortKeyBuilder
{
    /// <summary>The size of the buffer the constructor takes. Longer keys move to pooled arrays.</summary>
    public const int BufferSize = UnicodeBufferSize + (4 * SectionBufferSize);

    private const int UnicodeBufferSize = 512;
    private const int SectionBufferSize = 128;

    private const byte Terminator = 0;
    private const byte Separator = 1;
    private const byte MinimalWeight = 2; // weights up to this say nothing and are left out at the end of a section

    // The unicode weight of an extension character starts with these.
    private const byte ExtensionScript = 0xFD;
    private const byte ExtensionWeight = 0xFF;

    private const int MostExpansionLinks = 64; // a chain in a sound table has a few

    private readonly NlsSort _sort;
    private readonly ReadOnlySpan<char> _source;
    private readonly SortKeyFlags _flags;
    private readonly uint _pageTable;
    private readonly CaseWeights _caseMask; // the case weight bits the flags keep
    private int _position;
    private ByteRun _unicodeWeights;
    private ByteRun _diacriticWeights;
    private ByteRun _caseWeights;
    private ByteRun _extraWeights; // ExtraRuns bytes per character
    private ByteRun _specialWeights;

    /// <summary>Prepares a key. <paramref name="buffer"/> has <see cref="BufferSize"/> bytes and is used until <see cref="Dispose"/>.</summary>
    public SortKeyBuilder(NlsSort sort, ReadOnlySpan<char> source, SortKeyFlags flags, Span<byte> buffer)
    {
        _sort = sort;
        _source = source;
        _flags = flags;
        _pageTable = sort.GetPageTable(flags);

        // kernel32 InitializeSortInfo: each of the three flags clears its bits of the case weight.
        _caseMask = CaseWeights.All
            & (flags.HasFlag(SortKeyFlags.IgnoreCase) ? ~CaseWeights.Case : CaseWeights.All)
            & (flags.HasFlag(SortKeyFlags.IgnoreKanaType) ? ~CaseWeights.Kana : CaseWeights.All)
            & (flags.HasFlag(SortKeyFlags.IgnoreWidth) ? ~CaseWeights.Width : CaseWeights.All);

        _unicodeWeights = new ByteRun(buffer[..UnicodeBufferSize]);
        Span<byte> sections = buffer[UnicodeBufferSize..];
        _diacriticWeights = new ByteRun(sections.Slice(0, SectionBufferSize));
        _caseWeights = new ByteRun(sections.Slice(SectionBufferSize, SectionBufferSize));
        _extraWeights = new ByteRun(sections.Slice(2 * SectionBufferSize, SectionBufferSize));
        _specialWeights = new ByteRun(sections.Slice(3 * SectionBufferSize, SectionBufferSize));
    }

    /// <summary>Builds the key. Call it once; the span is valid until <see cref="Dispose"/>.</summary>
    public ReadOnlySpan<byte> Build()
    {
        while (_position < _source.Length)
        {
            _position += AppendCharacter();
        }

        AppendSections();
        return _unicodeWeights.Written;
    }

    /// <summary>Returns the pooled arrays.</summary>
    public void Dispose()
    {
        _unicodeWeights.Dispose();
        _diacriticWeights.Dispose();
        _caseWeights.Dispose();
        _extraWeights.Dispose();
        _specialWeights.Dispose();
    }

    /// <summary>The scripts LINGUISTIC_IGNORECASE and LINGUISTIC_IGNOREDIACRITIC apply to (SpecialCaseHandler2).</summary>
    private static bool IsLinguistic(ScriptMember script) => (byte)script is <= 0x14 or 0x29;

    /// <summary>The scripts whose diacritic weight is a third unicode byte; the second range only in the Chinese sorts.</summary>
    private readonly bool HasThreeByteWeight(ScriptMember script) =>
        (byte)script is >= 0xA9 and <= 0xAF || (_sort.Flags.HasFlag(SortIdFlags.ThreeByteWeights) && (byte)script is >= 0xC0 and <= 0xF9);

    private readonly SortWeight GetWeight(char unit) => _sort.Table.GetWeight(unit, _pageTable);

    private readonly byte GetDiacriticWeight(SortWeight weight) =>
        _flags.HasFlag(SortKeyFlags.LinguisticIgnoreDiacritic) && IsLinguistic(weight.Script) ? MinimalWeight : weight.Diacritic;

    private readonly byte GetCaseWeight(SortWeight weight) =>
        _flags.HasFlag(SortKeyFlags.LinguisticIgnoreCase) && IsLinguistic(weight.Script)
            ? MinimalWeight
            : (byte)(_caseMask & weight.Case & CaseWeights.Weight);

    /// <summary>Appends the weights of the character at the current position; returns the number of code units it takes.</summary>
    private int AppendCharacter()
    {
        SortWeight weight = GetWeight(_source[_position]);
        switch (weight.Script)
        {
            case ScriptMember.Unsortable:
                // A supplementary variation selector (DB40 DD00..DDEF) is skipped whole.
                return _source[_position..] is ['\uDB40', >= '\uDD00' and <= '\uDDEF', ..] ? 2 : 1;
            case ScriptMember.NonspacingMark:
                AppendNonspacingMark(weight);
                return 1;
            case ScriptMember.Expansion:
                AppendExpansion(weight);
                return 1;
            case ScriptMember.FarEastSpecial:
                AppendFarEastSpecial(weight);
                return 1;
            case ScriptMember.Jamo:
                return AppendJamo(weight);
            case ScriptMember.Extension:
                _unicodeWeights.Add([ExtensionScript, ExtensionWeight, weight.Alphanumeric, weight.Diacritic]);
                _diacriticWeights.Add(MinimalWeight);
                _caseWeights.Add(MinimalWeight);
                return 1;
            case ScriptMember.Punctuation when !_flags.HasFlag(SortKeyFlags.StringSort):
                AppendPunctuation(weight);
                return 1;
            case <= ScriptMember.Symbol6:
                AppendSymbol(weight);
                return 1;
            default:
                return AppendOrdinary(weight);
        }
    }

    /// <summary>An ordinary character, or the contraction that starts with it.</summary>
    private int AppendOrdinary(SortWeight weight)
    {
        int length = 1;
        bool doubled = false;
        if (TryGetContraction(weight, out SortWeight contraction, out int contractionLength, out doubled))
        {
            weight = contraction;
            length = contractionLength;
        }

        if (HasThreeByteWeight(weight.Script))
        {
            _unicodeWeights.Add([(byte)weight.Script, weight.Alphanumeric, weight.Diacritic]);
            _caseWeights.Add(GetCaseWeight(weight));
        }
        else
        {
            AppendTwoByteWeight(weight);
        }

        if (doubled)
        {
            AppendTwoByteWeight(weight);
        }

        return length;
    }

    private void AppendTwoByteWeight(SortWeight weight)
    {
        _unicodeWeights.Add((byte)weight.Script);
        _unicodeWeights.Add(weight.Alphanumeric);
        _diacriticWeights.Add(GetDiacriticWeight(weight));
        _caseWeights.Add(GetCaseWeight(weight));
    }

    /// <summary>
    /// The longest contraction at the current position. The contraction class of the first character says how long it may be.
    /// With double compression a doubled first character ("ddz" for "dz" + "dz") matches from the second one on, and the weight
    /// is written twice.
    /// </summary>
    private readonly bool TryGetContraction(SortWeight first, out SortWeight weight, out int length, out bool doubled)
    {
        weight = default;
        length = 0;
        doubled = false;
        int longest = (first.Case & CaseWeights.ContractionClass) switch
        {
            CaseWeights.None => 0,
            CaseWeights.Contraction3 => 3,
            CaseWeights.Contraction5 => 5,
            _ => SortCompressionHeader.MaxLength,
        };
        if (longest == 0 || _sort.Compression is not { } compression)
        {
            return false;
        }

        ReadOnlySpan<char> rest = _source[_position..];
        int outside = rest.IndexOfAnyExceptInRange(compression.MinUnit, compression.MaxUnit);
        longest = Math.Min(longest, outside < 0 ? rest.Length : outside);
        for (int units = longest; units >= SortCompressionHeader.MinLength; units--)
        {
            if (compression.GetCount(units) == 0)
            {
                continue;
            }

            bool isDoubled = _sort.Flags.HasFlag(SortIdFlags.DoubleCompression) && units < rest.Length && first.EqualsIgnoringCase(GetWeight(rest[1]));
            int skipped = isDoubled ? 1 : 0;
            if (_sort.Table.TryGetContraction(compression, rest.Slice(skipped, units), out weight))
            {
                length = skipped + units;
                doubled = isDoubled;
                return true;
            }
        }

        return false;
    }

    private void AppendNonspacingMark(SortWeight weight)
    {
        byte diacritic = GetDiacriticWeight(weight);
        if (_diacriticWeights.Count == 0)
        {
            _diacriticWeights.Add(diacritic);
        }
        else
        {
            ref byte last = ref _diacriticWeights.Last;
            last = unchecked((byte)(last + diacritic)); // the sum wraps
        }
    }

    /// <summary>Two characters; the second may be an expansion again.</summary>
    private void AppendExpansion(SortWeight weight)
    {
        for (int links = 0; weight.Script == ScriptMember.Expansion; links++)
        {
            if (links == MostExpansionLinks)
            {
                throw NlsSortTable.Malformed();
            }

            SortExpansion expansion = _sort.Table.GetExpansion(weight.ExpansionIndex);
            AppendTwoByteWeight(GetWeight(expansion.First));
            weight = GetWeight(expansion.Second);
        }

        AppendTwoByteWeight(weight);
    }

    /// <summary>The position in the unicode weights and the weight itself go to the last section.</summary>
    private void AppendPunctuation(SortWeight weight)
    {
        ushort position = Math.Max(unchecked((ushort)~(_unicodeWeights.Count / 2)), (ushort)2);
        int special = unchecked((ushort)((weight.Alphanumeric << 8) + ((GetDiacriticWeight(weight) << 3) | GetCaseWeight(weight))));
        _specialWeights.Add([(byte)(position >> 8), (byte)(position & 0xFF), (byte)(special >> 8), (byte)(special & 0xFF)]);
    }

    /// <summary>A symbol. The linguistic flags do not apply to it.</summary>
    private void AppendSymbol(SortWeight weight)
    {
        if (_flags.HasFlag(SortKeyFlags.IgnoreSymbols))
        {
            return;
        }

        _unicodeWeights.Add((byte)weight.Script);
        _unicodeWeights.Add(weight.Alphanumeric);
        _diacriticWeights.Add(weight.Diacritic);
        _caseWeights.Add((byte)(_caseMask & weight.Case & CaseWeights.Weight));
    }

    /// <summary>Appends the other sections to the unicode weights.</summary>
    private void AppendSections()
    {
        _unicodeWeights.Add(Separator);
        if (!_flags.HasFlag(SortKeyFlags.IgnoreNonSpace))
        {
            AppendDiacriticSection();
        }

        _unicodeWeights.Add(Separator);
        if (!_flags.HasFlag(SortKeyFlags.IgnoreCase | SortKeyFlags.IgnoreWidth))
        {
            _unicodeWeights.Add(TrimEnd(_caseWeights.Written));
        }

        _unicodeWeights.Add(Separator);
        if (_extraWeights.Count > 0)
        {
            AppendExtraSection();
        }

        _unicodeWeights.Add(Separator);
        if (!_flags.HasFlag(SortKeyFlags.IgnoreSymbols))
        {
            _unicodeWeights.Add(_specialWeights.Written);
        }

        _unicodeWeights.Add(Terminator);
    }

    private void AppendDiacriticSection()
    {
        ReadOnlySpan<byte> weights = _diacriticWeights.Written;
        if (!_sort.Flags.HasFlag(SortIdFlags.ReverseDiacritics))
        {
            _unicodeWeights.Add(TrimEnd(weights));
            return;
        }

        // French: from the last weight back to the first one that says something.
        int first = weights.IndexOfAnyExceptInRange((byte)0, MinimalWeight);
        for (int i = weights.Length - 1; first >= 0 && i >= first; i--)
        {
            _unicodeWeights.Add(weights[i]);
        }
    }

    private static ReadOnlySpan<byte> TrimEnd(ReadOnlySpan<byte> weights) => weights[..(weights.LastIndexOfAnyExceptInRange((byte)0, MinimalWeight) + 1)];
}
