using EseNT.Core.Exceptions;

namespace EseNT.Core.Storage;

/// <summary>How a database that was not shut down cleanly is handled when it is opened.</summary>
public enum EseRecoveryMode
{
    /// <summary>Replay the logs in memory and undo uncommitted transactions: the contents the engine would recover.</summary>
    Replay = 0,

    /// <summary>Refuse a dirty database (<see cref="EseDirtyDatabaseException"/>).</summary>
    RequireClean,

    /// <summary>Read the pages as they are on disk, with no replay. Not a consistent view of a dirty database.</summary>
    None,

    /// <summary>Replay the logs but keep uncommitted changes. Diagnostic only: not what the engine would recover.</summary>
    RedoOnly,
}