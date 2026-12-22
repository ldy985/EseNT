namespace EseNT.Core.Sorting.Internal;

/// <summary>
/// An entry of the conjoining jamo table of SortDefault.nls (kernel32 UpdateJamoState; sortkeys.md 5): 8 bytes.
/// <code>
/// +0 1 BYTE  not 0: a sequence with this jamo is composed
/// +1 1 CHAR  index of the leading consonant (L)
/// +2 1 CHAR  index of the vowel (V)
/// +3 1 CHAR  index of the trailing consonant (T; kernel32 compares it signed or unsigned, the values are 0..27)
/// +4 1 BYTE  extra weight
/// +5 3       0 in every entry of NLS version 6.5.2, not read by kernel32
/// </code>
/// </summary>
internal readonly struct JamoWeight
{
    /// <summary>The size of an entry.</summary>
    public const int Size = 8;

    /// <summary>Decodes an entry.</summary>
    public JamoWeight(ReadOnlySpan<byte> entry)
    {
        Composes = entry[0];
        LeadingIndex = unchecked((sbyte)entry[1]);
        VowelIndex = unchecked((sbyte)entry[2]);
        TrailingIndex = unchecked((sbyte)entry[3]);
        ExtraWeight = entry[4];
    }

    /// <summary>Not 0 when a sequence with this jamo is composed; a sequence of entries with 0 is not.</summary>
    public byte Composes { get; }

    /// <summary>L of the modern syllable this jamo sorts next to.</summary>
    public sbyte LeadingIndex { get; }

    /// <summary>V of the modern syllable this jamo sorts next to.</summary>
    public sbyte VowelIndex { get; }

    /// <summary>T of the modern syllable this jamo sorts next to.</summary>
    public sbyte TrailingIndex { get; }

    /// <summary>The weight that tells old jamo with the same syllable apart.</summary>
    public byte ExtraWeight { get; }
}
