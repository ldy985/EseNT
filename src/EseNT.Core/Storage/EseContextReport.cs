using EseNT.Core.Headers;

namespace EseNT.Core.Storage;

/// <summary>Result of <see cref="EseContext.Validate()"/>.</summary>
/// <param name="Header">The database header, or null when it could not be read.</param>
/// <param name="NeedsReplay">True when the database was not shut down cleanly and its logs must be replayed.</param>
/// <param name="ReplayStart">Where replay would start (the checkpoint, or the first record of the lowest generation), when known.</param>
/// <param name="LogGenerations">Generations of this database's log set present in the context, ascending.</param>
/// <param name="MissingGenerations">Generations between the replay start and the last required one that are absent.</param>
/// <param name="Problems">Everything that would stop the database from being opened; empty when it can be.</param>
public sealed record EseContextReport(
    DatabaseHeader? Header,
    bool NeedsReplay,
    Log.LgPos? ReplayStart,
    IReadOnlyList<int> LogGenerations,
    IReadOnlyList<int> MissingGenerations,
    IReadOnlyList<string> Problems)
{
    /// <summary>True when no problem was found.</summary>
    public bool IsValid => Problems.Count == 0;
}