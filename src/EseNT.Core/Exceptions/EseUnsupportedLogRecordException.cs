using EseNT.Core.Enums;

namespace EseNT.Core.Exceptions;

/// <summary>
/// A log record whose redo this reader does not implement (fail closed, RESULTS.md classification table). The replay
/// stops rather than skipping the record, because skipping would produce a page image the engine would not.
/// </summary>
public sealed class EseUnsupportedLogRecordException : EseUnsupportedException
{
    /// <summary>Creates the exception for a record type (lrtyp, 0..255) at a log position.</summary>
    public EseUnsupportedLogRecordException(LrType lrtyp, string lgpos, string reason)
        : base($"log record lrtyp {(byte)lrtyp} at {lgpos} is NOT IMPLEMENTED: {reason}")
    {
        LrType = lrtyp;
        LgPos = lgpos;
    }

    /// <summary>The record type (logapi.hxx lrtyp value).</summary>
    public LrType LrType { get; }

    /// <summary>The log position of the record.</summary>
    public string LgPos { get; }
}