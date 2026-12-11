namespace EseNT.Core.Enums;

/// <summary>
/// The case weight (CW), byte 3 of a 4-byte weight entry in SortDefault.nls (AW, SM, DW, CW). Bit meanings from kernel32
/// 10.0.26100 SortGetSortKey, LongCompareString and InitializeSortInfo.
/// </summary>
[Flags]
public enum CaseWeights : byte
{
    /// <summary>No bit.</summary>
    None = 0,

    /// <summary>Width (half or full). NORM_IGNOREWIDTH clears it; a Far East special character keeps it in extra weight 3.</summary>
    Width = 0x01,

    /// <summary>Small form. No caller flag clears it; a Far East special character keeps it in extra weight 0.</summary>
    Small = 0x02,

    /// <summary>Present in table data and always set in an extra weight; no code tests it on its own.</summary>
    Untested04 = 0x04,

    /// <summary>Low bit of the case pair; the code only ever uses the pair (<see cref="Case"/>).</summary>
    CaseLow = 0x08,

    /// <summary>High bit of the case pair; the code only ever uses the pair (<see cref="Case"/>).</summary>
    CaseHigh = 0x10,

    /// <summary>Kana type. NORM_IGNOREKANATYPE clears it; a Far East special character keeps it in extra weight 2.</summary>
    Kana = 0x20,

    /// <summary>Contraction class bit: with <see cref="Contraction5"/> clear, a contraction of up to 3 units may start here.</summary>
    Contraction3 = 0x40,

    /// <summary>Contraction class bit: alone up to 5 units, with <see cref="Contraction3"/> up to 8.</summary>
    Contraction5 = 0x80,

    /// <summary>The case pair. NORM_IGNORECASE clears it; double compression ignores it when it compares two weights.</summary>
    Case = CaseLow | CaseHigh,

    /// <summary>The contraction class (not part of the weight written to a key).</summary>
    ContractionClass = Contraction3 | Contraction5,

    /// <summary>The bits written to a key's case run.</summary>
    Weight = Width | Small | Untested04 | Case | Kana,

    /// <summary>The bits every extra weight has set (kernel32 ORs 0xC4 into it).</summary>
    ExtraBase = ContractionClass | Untested04,

    /// <summary>Every bit.</summary>
    All = Weight | ContractionClass,
}
