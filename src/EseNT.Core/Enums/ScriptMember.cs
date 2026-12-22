namespace EseNT.Core.Enums;

/// <summary>
/// The script member (SM), byte 1 of a 4-byte weight entry in SortDefault.nls (AW, SM, DW, CW). The values up to
/// <see cref="Symbol6"/> select a special case (kernel32 SpecialCaseHandler2); a greater value is the script of an ordinary
/// character and the first byte of its unicode weight. Only the scripts the algorithm names are listed.
/// </summary>
public enum ScriptMember : byte
{
    /// <summary>No weight: the character is left out of the key.</summary>
    Unsortable = 0,

    /// <summary>A nonspacing mark: its diacritic weight is added to that of the character before it.</summary>
    NonspacingMark = 1,

    /// <summary>Sorts as two other characters; bytes 2..3 of the entry are the index of the pair.</summary>
    Expansion = 2,

    /// <summary>A Far East repeat or prolonged-sound mark: takes the weight of the character before it.</summary>
    FarEastSpecial = 3,

    /// <summary>A conjoining jamo: composed with the ones after it into a syllable.</summary>
    Jamo = 4,

    /// <summary>A character with a four-byte unicode weight that starts with FD FF.</summary>
    Extension = 5,

    /// <summary>Punctuation: its position and weight go to the last section of the key (unless SORT_STRINGSORT is given).</summary>
    Punctuation = 6,

    /// <summary>Symbols, left out with NORM_IGNORESYMBOLS.</summary>
    Symbol1 = 7,

    /// <summary>Symbols, left out with NORM_IGNORESYMBOLS.</summary>
    Symbol2 = 8,

    /// <summary>Symbols, left out with NORM_IGNORESYMBOLS.</summary>
    Symbol3 = 9,

    /// <summary>Symbols, left out with NORM_IGNORESYMBOLS.</summary>
    Symbol4 = 10,

    /// <summary>Symbols, left out with NORM_IGNORESYMBOLS.</summary>
    Symbol5 = 11,

    /// <summary>Symbols, left out with NORM_IGNORESYMBOLS. The last special value.</summary>
    Symbol6 = 12,

    /// <summary>Kana: the script a Far East special character is written with.</summary>
    Kana = 0x22,
}
