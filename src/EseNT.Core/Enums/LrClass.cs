namespace EseNT.Core.Enums;

/// <summary>How the replay treats a record type (fail-closed classification, RESULTS.md "lrtyp classification").</summary>
public enum LrClass
{
    /// <summary>Redone (or a session/macro boundary handled by the replay).</summary>
    Implemented,

    /// <summary>No effect on logical page content; counted and skipped by design (reason given).</summary>
    Ignored,

    /// <summary>Not implemented. The replay throws EseUnsupportedLogRecordException instead of skipping the record.</summary>
    NotImplemented,
}