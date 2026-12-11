namespace EseNT.Core.Pages;

/// <summary>SPACE_HEADER flag byte (src\inc\space.hxx:26-28).</summary>
[Flags]
public enum SpaceHeaderFlags : byte
{
    /// <summary>fSPHMultipleExtent (space.hxx:26).</summary>
    MultipleExtent = 0x01,
    /// <summary>fSPHNonUnique (space.hxx:27).</summary>
    NonUnique = 0x02,
    /// <summary>fSPHv2 (space.hxx:28).</summary>
    V2 = 0x04,
}