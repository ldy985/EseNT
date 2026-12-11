using EseNT.Core.Enums;
using EseNT.Core.Storage;

namespace EseNT.Core.Exceptions;

/// <summary>The database is not in clean-shutdown state. Recovery (log replay) is not implemented.</summary>
public sealed class EseDirtyDatabaseException : EseException
{
    /// <summary>Creates the exception for a database whose dbstate is not CleanShutdown.</summary>
    public EseDirtyDatabaseException(JetDbState dbState)
        : base($"Database dbstate is {(uint)dbState} ({(Enum.IsDefined(dbState) ? dbState.ToString() : "Unknown")}); this open requires a clean-shutdown database. Use EseDatabase.Open (replays dirty databases) or OpenRaw (no replay).") { }
}