namespace EseNT.Core.Enums;

/// <summary>Merge type (MERGETYPE, stored in the byte mergetype of LRMERGE; src\inc\btsplit.hxx:16-26).</summary>
public enum MergeType : byte
{
    /// <summary>mergetypeNone (btsplit.hxx:18).</summary>
    None = 0,
    /// <summary>mergetypeEmptyPage (btsplit.hxx:19).</summary>
    EmptyPage = 1,
    /// <summary>mergetypeFullRight (btsplit.hxx:20).</summary>
    FullRight = 2,
    /// <summary>mergetypePartialRight (btsplit.hxx:21).</summary>
    PartialRight = 3,
    /// <summary>mergetypeEmptyTree (btsplit.hxx:22).</summary>
    EmptyTree = 4,
    /// <summary>mergetypeFullLeft (btsplit.hxx:23).</summary>
    FullLeft = 5,
    /// <summary>mergetypePartialLeft (btsplit.hxx:24).</summary>
    PartialLeft = 6,
    /// <summary>mergetypePageMove (btsplit.hxx:25).</summary>
    PageMove = 7,
}