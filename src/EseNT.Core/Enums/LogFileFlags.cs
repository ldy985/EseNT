namespace EseNT.Core.Enums;

/// <summary>LGFILEHDR fLGFlags (log.hxx:118-121).</summary>
[Flags]
public enum LogFileFlags : byte
{
    /// <summary>No flag set.</summary>
    None = 0,

    /// <summary>fLGReservedLog (0x01).</summary>
    ReservedLog = 0x01,

    /// <summary>fLGCircularLoggingCurrent (0x02).</summary>
    CircularLoggingCurrent = 0x02,

    /// <summary>fLGCircularLoggingHistory (0x04).</summary>
    CircularLoggingHistory = 0x04,
}