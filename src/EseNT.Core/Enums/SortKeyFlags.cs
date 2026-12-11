namespace EseNT.Core.Enums;

/// <summary>
/// The dwMapFlags of LCMapStringEx (winnls.h), every value. An index stores its flags in the catalog (LCMapFlags); only
/// the ones that take part in a sort key can occur there together with <see cref="SortKey"/>.
/// </summary>
[Flags]
public enum SortKeyFlags : uint
{
    /// <summary>No option.</summary>
    None = 0,

    /// <summary>NORM_IGNORECASE.</summary>
    IgnoreCase = 0x00000001,

    /// <summary>NORM_IGNORENONSPACE: diacritic weights are left out.</summary>
    IgnoreNonSpace = 0x00000002,

    /// <summary>NORM_IGNORESYMBOLS: symbols and punctuation are left out.</summary>
    IgnoreSymbols = 0x00000004,

    /// <summary>SORT_DIGITSASNUMBERS (not supported by this implementation).</summary>
    DigitsAsNumbers = 0x00000008,

    /// <summary>LINGUISTIC_IGNORECASE.</summary>
    LinguisticIgnoreCase = 0x00000010,

    /// <summary>LINGUISTIC_IGNOREDIACRITIC.</summary>
    LinguisticIgnoreDiacritic = 0x00000020,

    /// <summary>LCMAP_LOWERCASE (a case mapping, not a sort key).</summary>
    LowerCase = 0x00000100,

    /// <summary>LCMAP_UPPERCASE (a case mapping; with <see cref="SortKey"/> not supported by this implementation).</summary>
    UpperCase = 0x00000200,

    /// <summary>LCMAP_TITLECASE (LowerCase | UpperCase; a case mapping, not a sort key).</summary>
    TitleCase = LowerCase | UpperCase,

    /// <summary>LCMAP_SORTKEY: always present on an index.</summary>
    SortKey = 0x00000400,

    /// <summary>LCMAP_BYTEREV: byte reversal of the result.</summary>
    ByteReversal = 0x00000800,

    /// <summary>SORT_STRINGSORT: punctuation sorts as symbols instead of getting a special weight.</summary>
    StringSort = 0x00001000,

    /// <summary>NORM_IGNOREKANATYPE.</summary>
    IgnoreKanaType = 0x00010000,

    /// <summary>NORM_IGNOREWIDTH.</summary>
    IgnoreWidth = 0x00020000,

    /// <summary>LCMAP_HIRAGANA (a character mapping, not a sort key).</summary>
    Hiragana = 0x00100000,

    /// <summary>LCMAP_KATAKANA (a character mapping, not a sort key).</summary>
    Katakana = 0x00200000,

    /// <summary>LCMAP_HALFWIDTH (a character mapping, not a sort key).</summary>
    HalfWidth = 0x00400000,

    /// <summary>LCMAP_FULLWIDTH (a character mapping, not a sort key).</summary>
    FullWidth = 0x00800000,

    /// <summary>LCMAP_LINGUISTIC_CASING (for the case mappings).</summary>
    MapLinguisticCasing = 0x01000000,

    /// <summary>LCMAP_SIMPLIFIED_CHINESE (a character mapping, not a sort key).</summary>
    SimplifiedChinese = 0x02000000,

    /// <summary>LCMAP_TRADITIONAL_CHINESE (a character mapping, not a sort key).</summary>
    TraditionalChinese = 0x04000000,

    /// <summary>NORM_LINGUISTIC_CASING.</summary>
    LinguisticCasing = 0x08000000,

    /// <summary>LCMAP_SORTHANDLE: the result is a sort handle.</summary>
    SortHandle = 0x20000000,

    /// <summary>LCMAP_HASH: the result is a hash of the sort key.</summary>
    Hash = 0x40000000,

    /// <summary>The engine's default for a Unicode index: SortKey | IgnoreCase | IgnoreKanaType | IgnoreWidth (0x30401, norm.cxx:24).</summary>
    EseDefault = SortKey | IgnoreCase | IgnoreKanaType | IgnoreWidth,
}
