using EseNT.Core.Enums;

namespace EseNT.Core.Sorting.Internal;

/// <summary>
/// A weight entry of SortDefault.nls (sortkeys.md 1): 4 bytes.
/// <code>
/// +0 1 AW alphanumeric weight
/// +1 1 SM script member
/// +2 1 DW diacritic weight
/// +3 1 CW case weight
/// </code>
/// In the entry of an expansion bytes 2..3 are the index of its pair of characters.
/// </summary>
internal readonly struct SortWeight
{
    /// <summary>The size of an entry.</summary>
    public const int Size = 4;

    /// <summary>Decodes an entry.</summary>
    public SortWeight(ReadOnlySpan<byte> entry)
    {
        Alphanumeric = entry[0];
        Script = (ScriptMember)entry[1];
        Diacritic = entry[2];
        Case = (CaseWeights)entry[3];
    }

    /// <summary>AW: the weight within the script.</summary>
    public byte Alphanumeric { get; }

    /// <summary>SM: the script, or a special case.</summary>
    public ScriptMember Script { get; }

    /// <summary>DW: the diacritic weight.</summary>
    public byte Diacritic { get; }

    /// <summary>CW: the case weight and the contraction class.</summary>
    public CaseWeights Case { get; }

    /// <summary>The two-byte unicode weight: script member, then alphanumeric weight.</summary>
    public ushort Unicode => (ushort)(((byte)Script << 8) | Alphanumeric);

    /// <summary>Of an expansion: the index of its pair of characters.</summary>
    public ushort ExpansionIndex => (ushort)(((byte)Case << 8) | Diacritic);

    /// <summary>True when the entries differ in nothing but the case pair.</summary>
    public bool EqualsIgnoringCase(SortWeight other) =>
        Unicode == other.Unicode && Diacritic == other.Diacritic && (Case & ~CaseWeights.Case) == (other.Case & ~CaseWeights.Case);
}
