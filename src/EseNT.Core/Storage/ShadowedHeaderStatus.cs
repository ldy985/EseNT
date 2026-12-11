namespace EseNT.Core.Storage;

/// <summary>ShadowedHeaderStatus (_osu\fileu.hxx:12-18): which of the two header copies were valid when the header was read.</summary>
public enum ShadowedHeaderStatus
{
    /// <summary>shadowedHeaderOK: both copies are valid; the primary is used.</summary>
    Ok = 0,

    /// <summary>shadowedHeaderPrimaryBad: only the shadow copy is valid; it is used.</summary>
    PrimaryBad = 1,

    /// <summary>shadowedHeaderSecondaryBad: only the primary copy is valid; it is used.</summary>
    SecondaryBad = 2,

    /// <summary>shadowedHeaderCorrupt: neither copy is valid. The reader throws instead of returning this.</summary>
    Corrupt = 3,
}