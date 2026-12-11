namespace EseNT.Core.Storage;

// Enumerations and flag sets of the on-disk format. Every name and value comes from the engine source under
// ref\ese-src\dev\ese (src\inc = headers, published\inc = public headers); the file:line of each set is in its summary and the native
// name of each member in the member's summary. Values read from a file may be undefined for the enum: the reader keeps accepting or
// rejecting exactly what it did before the enums existed (no Enum.IsDefined checks).

/// <summary>Database state, the le_dbstate field of the database header (JET_dbstate*, published\inc\jethdr.w:5406-5419).</summary>
public enum JetDbState : uint
{
    /// <summary>JET_dbstateJustCreated.</summary>
    JustCreated = 1,
    /// <summary>JET_dbstateDirtyShutdown.</summary>
    DirtyShutdown = 2,
    /// <summary>JET_dbstateCleanShutdown.</summary>
    CleanShutdown = 3,
    /// <summary>JET_dbstateBeingConverted.</summary>
    BeingConverted = 4,
    /// <summary>JET_dbstateForceDetach.</summary>
    ForceDetach = 5,
    /// <summary>JET_dbstateIncrementalReseedInProgress.</summary>
    IncrementalReseedInProgress = 6,
    /// <summary>JET_dbstateDirtyAndPatchedShutdown.</summary>
    DirtyAndPatchedShutdown = 7,
    /// <summary>JET_dbstateRevertInProgress.</summary>
    RevertInProgress = 8,
}