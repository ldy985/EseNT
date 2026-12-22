using EseNT.SampleGenerator.Databases;

namespace EseNT.SampleGenerator;

/// <summary>How a build ends.</summary>
internal enum Shutdown
{
    /// <summary>The engine shuts down.</summary>
    Clean,

    /// <summary>The process kills itself: the database is dirty and its logs belong to it.</summary>
    Killed,

    /// <summary>Killed, then recovered and shut down by another process, because the engine refuses to shut down with a transaction open.</summary>
    KilledThenRecovered,
}

/// <summary>What a build is given: its folder and its page size. A build runs in a process of its own.</summary>
/// <param name="Folder">The folder of the database.</param>
/// <param name="PageSize">The page size in bytes.</param>
/// <param name="FormatVersion">The engine format version; 0 for the newest.</param>
internal sealed record BuildContext(string Folder, int PageSize, int FormatVersion)
{
    /// <summary>The second database of the builds that make two.</summary>
    public const string SecondDatabaseFile = "second.edb";

    public Engine Start(int checkpointDepth = 0) => Engine.Start(Folder, PageSize, FormatVersion, checkpointDepth);
}

/// <summary>One database of the sample set.</summary>
/// <param name="Name">The folder below the output folder.</param>
/// <param name="PageSize">The page size in bytes.</param>
/// <param name="Shutdown">How the build ends.</param>
/// <param name="Build">Makes the database.</param>
internal sealed record SampleCase(string Name, int PageSize, Shutdown Shutdown, Action<BuildContext> Build)
{
    public int FormatVersion { get; init; }

    /// <summary>The database the case is about, for builds that make two.</summary>
    public string DatabaseFile { get; init; } = Engine.DatabaseFile;

    /// <summary>Every case. The names of older ones say what they were first made for, and the tests use some of them.</summary>
    public static IReadOnlyList<SampleCase> All { get; } =
    [
        .. new[] { 4096, 8192, 16384, 32768 }.SelectMany(size => new[]
        {
            new SampleCase($"p{size}", size, Shutdown.Clean, StandardDatabase.Clean),
            new SampleCase($"p{size}/dirty", size, Shutdown.Killed, StandardDatabase.Dirty),
            new SampleCase($"edge_p{size}", size, Shutdown.Clean, EdgeDatabase.Clean),
        }),
        new("p4096/dirty2", 4096, Shutdown.Killed, StandardDatabase.DirtyWithOpenTransaction),
        new("p4096/dirty3", 4096, Shutdown.Killed, RestartDatabase.Dirty),
        new("p32768/dirty3", 32768, Shutdown.Killed, RestartDatabase.Dirty),

        // Older formats: the last before LZ4 compression (9420), and the two oldest the engine still creates.
        new("efvold_p4096", 4096, Shutdown.Clean, StandardDatabase.Clean) { FormatVersion = 9400 },
        new("efvold_p32768", 32768, Shutdown.Clean, StandardDatabase.Clean) { FormatVersion = 9400 },
        new("efv8020_p8192", 8192, Shutdown.Clean, StandardDatabase.Clean) { FormatVersion = 8020 },
        new("efv7060_p8192", 8192, Shutdown.Clean, StandardDatabase.Clean) { FormatVersion = 7060 },

        new("bigtag_p16384", 16384, Shutdown.KilledThenRecovered, TaggedAreaDatabase.Dirty),
        new("bigtag_p32768", 32768, Shutdown.KilledThenRecovered, TaggedAreaDatabase.Dirty),
        new("review_values_p4096", 4096, Shutdown.Clean, ValueDatabases.Values),
        new("review_values_p16384", 16384, Shutdown.Clean, ValueDatabases.Values),
        new("review_nopk_p4096", 4096, Shutdown.Clean, ValueDatabases.NoPrimaryIndex),
        new("review_delcols_p4096", 4096, Shutdown.Clean, ValueDatabases.DeletedColumns),
        new("review_delcols_purged_p4096", 4096, Shutdown.Clean, ValueDatabases.PurgedColumns),
        new("enginekeys", 8192, Shutdown.Clean, KeyDatabase.Clean),

        Replay("newtable_p8192", 8192, ReplayDatabase.NewTable(seed: 1, rows: 5, padding: 0)),
        Replay("newtable_big_p4096", 4096, ReplayDatabase.NewTable(seed: 1, rows: 700, padding: 100)),
        Replay("pagereuse_p4096", 4096, ReplayDatabase.DeletedTable(seed: 3, rows: 0)),
        Replay("pagereuse_p16384", 16384, ReplayDatabase.DeletedTable(seed: 3, rows: 0)),
        Replay("pagereuse_filled_p4096", 4096, ReplayDatabase.DeletedTable(seed: 3, rows: 3500)),
        Replay("pagereuse_filled_p16384", 16384, ReplayDatabase.DeletedTable(seed: 3, rows: 3500)),
        Replay("merge6_p4096", 4096, ReplayDatabase.Merges(2, 40)),
        Replay("merge6_p16384", 16384, ReplayDatabase.Merges(3, 40)),
        Replay("mergeall_p4096", 4096, ReplayDatabase.Merges(1, 100)),
        Replay("mergewaves_p4096", 4096, ReplayDatabase.Merges(2, 40, 30, 20, 60)),
        Replay("mergewaves_p16384", 16384, ReplayDatabase.Merges(3, 40, 30, 20, 60)),
        Replay("emptytree_p4096", 4096, ReplayDatabase.EmptiedTrees(seed: 1)),
        Replay("flaginsert_p4096", 4096, ReplayDatabase.InsertOverDeleted(seed: 1)),
        Replay("flaginsert_p32768", 32768, ReplayDatabase.InsertOverDeleted(seed: 2)),
        Replay("rand1_p4096", 4096, ReplayDatabase.RandomOperations(seed: 1)),
        Replay("rand1_p32768", 32768, ReplayDatabase.RandomOperations(seed: 1)),
        Replay("rand2_p16384", 16384, ReplayDatabase.RandomOperations(seed: 2)),
        Replay("rand3_p8192", 8192, ReplayDatabase.RandomOperations(seed: 3)),
        Replay("rand4_dupundo_p4096", 4096, ReplayDatabase.RandomOperations(seed: 4)),
        Replay("multidb_first_p4096", 4096, ReplayDatabase.TwoDatabases(seed: 1)),
        Replay("multidb_second_p4096", 4096, ReplayDatabase.TwoDatabases(seed: 1)) with { DatabaseFile = BuildContext.SecondDatabaseFile },
    ];

    private static SampleCase Replay(string name, int pageSize, Action<BuildContext> build) => new($"review_replay_{name}", pageSize, Shutdown.Killed, build);
}
