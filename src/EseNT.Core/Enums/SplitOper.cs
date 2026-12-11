namespace EseNT.Core.Enums;

/// <summary>Operation carried by a split (SPLITOPER, stored in the 8-bit field splitoper of LRSPLIT; src\inc\btsplit.hxx:32-38, 162).</summary>
public enum SplitOper : byte
{
    /// <summary>splitoperNone (btsplit.hxx:34).</summary>
    None = 0,
    /// <summary>splitoperInsert (btsplit.hxx:35).</summary>
    Insert = 1,
    /// <summary>splitoperReplace (btsplit.hxx:36).</summary>
    Replace = 2,
    /// <summary>splitoperFlagInsertAndReplaceData (btsplit.hxx:37).</summary>
    FlagInsertAndReplaceData = 3,
}