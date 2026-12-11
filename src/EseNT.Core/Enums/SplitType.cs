namespace EseNT.Core.Enums;

/// <summary>Split type (SPLITTYPE, stored in the 8-bit field splittype of LRSPLIT; src\inc\btsplit.hxx:6-11, 161).</summary>
public enum SplitType : byte
{
    /// <summary>splittypeVertical (btsplit.hxx:8).</summary>
    Vertical = 0,
    /// <summary>splittypeRight (btsplit.hxx:9).</summary>
    Right = 1,
    /// <summary>splittypeAppend (btsplit.hxx:10).</summary>
    Append = 2,
}