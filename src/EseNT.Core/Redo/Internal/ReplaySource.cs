using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Exceptions;
using EseNT.Core.Headers;
using EseNT.Core.Log;
using EseNT.Core.Storage;
using Microsoft.Extensions.Logging;

namespace EseNT.Core.Redo.Internal;

/// <summary>
/// Chooses the checkpoint and the log set of a dirty database among the parts of an <see cref="EseContext"/>, with the
/// engine's rules, and gives the position replay starts at.
/// </summary>
internal static class ReplaySource
{
    /// <summary>
    /// Checkpoint: the candidates whose signLog equals the database's (JET_errBadCheckpointSignature otherwise, log.cxx 2590)
    /// and whose checksum is valid. Exactly one names the log set (by its base name) and the start position. Without a usable
    /// one the engine starts at the lowest generation present with a checkpoint at its first record (logredo.cxx 15170-15215,
    /// LGFakeCheckpointToLogFile); then exactly one log set must carry the database's log signature.
    /// </summary>
    public static (LogStream Log, LgPos Start) Resolve(EseContext context, DatabaseHeader header, ILoggerFactory loggerFactory)
    {
        ILogger<RedoEngine> log = loggerFactory.CreateLogger<RedoEngine>();
        Signature signLog = header.SignLog;
        int gmin = header.LGenMinRequired;
        string dir = context.Location;

        var usable = new List<(EseFile Chk, Checkpoint Cp)>();
        foreach (EseFile chk in context.Checkpoints)
        {
            try
            {
                var c = ReplayHeader.ReadCheckpoint(chk, log);
                if (c.SignLog == signLog)
                {
                    usable.Add((chk, c));
                }
                else
                {
                    EseLog.ReplayCheckpointOtherSet(log);
                }
            }
            catch (EseCorruptException)
            {
                EseLog.ReplayCheckpointUnusable(log);
            }
        }

        string baseName;
        LgPos start;
        if (usable.Count > 1)
        {
            throw new EseUnsupportedException($"dirty database: {usable.Count} checkpoint files match this database's log signature in {dir}; cannot tell which log set to use");
        }
        else if (usable.Count == 1)
        {
            baseName = LogStream.BaseNameOfCheckpoint(usable[0].Chk);
            start = usable[0].Cp.LgposCheckpoint;
        }
        else
        {
            var sets = new List<(string Base, LogStream Log)>();
            foreach (string b in LogStream.FindBaseNames(context.Logs))
            {
                var l = LogStream.Open(context.Logs, b, signLog);
                if (l.Generations.Count > 0)
                {
                    sets.Add((b, l));
                }
            }

            if (sets.Count != 1)
            {
                throw new EseUnsupportedException(sets.Count == 0
                    ? $"dirty database: no usable checkpoint file and no log files with this database's log signature in {dir}"
                    : $"dirty database: no usable checkpoint file and {sets.Count} log sets match this database in {dir}");
            }

            baseName = sets[0].Base;
            start = new LgPos(sets[0].Log.Generations.Keys.Min(), 1, 0);
            EseLog.ReplayCheckpointMissing(log);
            if (start.Gen > gmin)
            {
                throw new EseCorruptException(
                    $"no usable checkpoint and the lowest log generation present is {start.Gen}, above the database's lGenMinRequired {gmin} (JET_errRequiredLogFilesMissing)");
            }
        }

        return (LogStream.Open(context.Logs, baseName, signLog, loggerFactory.CreateLogger<LogStream>()), start);
    }
}