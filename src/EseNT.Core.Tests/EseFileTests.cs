using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Headers;
using EseNT.Core.Storage;

namespace EseNT.Core.Tests;

/// <summary><see cref="EseFile"/> (one read-only part) and <see cref="DatabaseHeader.Read"/>.</summary>
public class EseFileTests
{
    private static readonly byte[] Bytes = [.. Enumerable.Range(0, 5000).Select(i => (byte)((i * 7) & 0xFF))];

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(0, 5000)]
    [InlineData(999, 1002)]
    [InlineData(4999, 1)]
    public void ReadExactly_FromAStreamWithShortReads_FillsTheBuffer(int offset, int count)
    {
        using EseFile file = EseFile.FromStream(new ShortReadStream(Bytes), "part.bin");
        Assert.Equal("part.bin", file.Name);
        Assert.Equal(Bytes.Length, file.Length);
        byte[] buffer = new byte[count];
        file.ReadExactly(offset, buffer);
        Assert.True(Bytes.AsSpan(offset, count).SequenceEqual(buffer));
    }

    [Theory]
    [InlineData(0, 5001)]
    [InlineData(4999, 2)]
    [InlineData(5000, 1)]
    [InlineData(9000, 1)]
    public void ReadExactly_PastTheEnd_IsCorrupt(int offset, int count)
    {
        using EseFile file = EseFile.FromStream(new MemoryStream(Bytes));
        Assert.Throws<EseCorruptException>(() => file.ReadExactly(offset, new byte[count]));
    }

    [Fact]
    public void Read_AtTheEnd_ReturnsZero()
    {
        using EseFile file = EseFile.FromStream(new MemoryStream(Bytes));
        Assert.Equal(0, file.Read(Bytes.Length, new byte[16]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FromPath_ReadAll_GivesTheFile(bool keepOpen)
    {
        string path = TestData.Database("review_nopk_p4096");
        using EseFile file = EseFile.FromPath(path, keepOpen);
        Assert.Equal("test.edb", file.Name);
        Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(file.ReadAll()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FromStream_Dispose_ClosesTheStreamUnlessLeftOpen(bool leaveOpen)
    {
        var stream = new MemoryStream(Bytes);
        EseFile.FromStream(stream, leaveOpen: leaveOpen).Dispose();
        Assert.Equal(leaveOpen, stream.CanRead);
    }

    [Theory]
    [InlineData("review_values_p4096", 4096u, JetDbState.CleanShutdown)]
    [InlineData("review_values_p16384", 16384u, JetDbState.CleanShutdown)]
    [InlineData("review_replay_rand3_p8192", 8192u, JetDbState.DirtyShutdown)]
    public void DatabaseHeader_Read_ReportsTheStoredFields(string database, uint pageSize, JetDbState state)
    {
        using EseFile file = EseFile.FromPath(TestData.Database(database));
        DatabaseHeader header = DatabaseHeader.Read(file, allowDirty: true, out ShadowedHeaderStatus status, out bool copiesDiffer);
        Assert.Equal(pageSize, header.PageSize);
        Assert.Equal(state, header.DbState);
        Assert.Equal(JetFileType.Database, header.FileType);
        Assert.Equal(ShadowedHeaderStatus.Ok, status);
        Assert.False(copiesDiffer);
        Assert.True(header.LGenMinRequired <= header.LGenMaxRequired);
        Assert.True(header.ObjidLast > 0);

        // Fields the engine always writes (dbheader.md 2.1, 2.2): fixed values, and times that must be real dates.
        Assert.Equal(DatabaseHeader.DaeMagic, header.Magic);
        Assert.Equal(DatabaseHeader.EngineMajor, header.Version);
        Assert.Equal(0, header.Attrib);
        Assert.Equal(1u, header.DbId);
        Assert.Equal(DatabaseHeader.EngineMajor, header.CreateVersion);
        Assert.True(header.DbtimeDirtied > 0);
        Assert.True(header.SignDb.Create.TryGetDateTime(out _), "signDb creation time is not a date");
        Assert.True(header.SignLog.Create.TryGetDateTime(out _), "signLog creation time is not a date");
        Assert.True(header.LogtimeAttach.TryGetDateTime(out _), "logtimeAttach is not a date");
        Assert.True(header.LgposAttach.Gen >= 1);
        Assert.NotEqual(default, header.SignDbHdrFlush);
        Assert.NotEqual(default, header.SignFlushMapHdrFlush);
        Assert.Equal(0u, header.Reserved);
        Assert.Equal(0, header.Reserved2);

        // A clean database names its consistent and detach positions and needs no log; a dirty one names the logs it needs.
        bool dirty = state == JetDbState.DirtyShutdown;
        if (!dirty)
        {
            Assert.NotEqual(default, header.LgposConsistent);
            Assert.NotEqual(default, header.LgposDetach);
        }

        Assert.Equal(dirty, header.LGenMaxRequired > 0);
        Assert.Equal(dirty, header.LogtimeGenMaxRequired.TryGetDateTime(out _));
    }

    /// <summary>
    /// The log set of a dirty database names the database: the log signature of the header, of every generation file and of
    /// the checkpoint are equal, and a generation's attachment list holds the database's signature and attach position
    /// (dbheader.md 2.4, 2.5).
    /// </summary>
    [Theory]
    [InlineData("review_replay_rand3_p8192")]
    [InlineData("review_replay_merge6_p4096")]
    public void LogSet_OfADirtyDatabase_NamesTheDatabase(string database)
    {
        string edb = TestData.Database(database);
        string folder = Path.GetDirectoryName(edb)!;
        using EseFile file = EseFile.FromPath(edb);
        DatabaseHeader header = DatabaseHeader.Read(file, allowDirty: true);

        string chk = Directory.GetFiles(folder, "*.chk").Single();
        Log.Checkpoint checkpoint = Log.ReplayHeader.ReadCheckpoint(chk, out int copy);
        Assert.Equal(1, copy);
        Assert.Equal(JetFileType.Checkpoint, checkpoint.FileType);
        Assert.Equal(header.SignLog, checkpoint.SignLog);
        Assert.True(checkpoint.LgposCheckpoint.Gen >= 1);
        Assert.Equal((UInt128)0, checkpoint.Reserved1);

        Log.LogStream log = Log.LogStream.Open(folder, Path.GetFileNameWithoutExtension(chk), header.SignLog);
        Assert.NotEmpty(log.Generations);
        int attachments = 0;
        Log.LogFileHeader? previous = null;
        foreach (int generation in log.Generations.Keys)
        {
            Assert.True(log.TryGetHeader(generation, out Log.LogFileHeader? h));
            Assert.Equal(generation, h.Generation);
            Assert.Equal(JetFileType.Log, h.FileType);
            Assert.Equal(header.SignLog, h.SignLog);
            Assert.Equal(header.PageSize, h.CbPageSize == 0 ? 4096u : h.CbPageSize);
            Assert.Equal((8u, 4000u), (h.Major, h.Minor));
            Assert.True(h.TmCreate.TryGetDateTime(out _), "tmCreate is not a date");
            if (previous is not null && previous.Generation == generation - 1)
            {
                Assert.True(h.TmPrevGen.SameSecond(previous.TmCreate));
            }

            foreach (Log.AttachInfo attach in h.Attach)
            {
                attachments++;
                Assert.Equal(header.SignDb, attach.SignDb);
                Assert.True(attach.LgposAttach <= header.LgposAttach, "a generation lists an attach later than the header's last attach");
                Assert.True(attach.Flags.HasFlag(AttachInfoFlags.UnicodeNames));
                Assert.EndsWith(".edb", attach.Names, StringComparison.OrdinalIgnoreCase);
            }

            previous = h;
        }

        Assert.True(attachments > 0, "no generation lists the database as attached");
    }

    [Fact]
    public void DatabaseHeader_Read_DirtyDatabaseNotAllowed_IsRefused()
    {
        using EseFile file = EseFile.FromPath(TestData.Database("review_replay_rand3_p8192"));
        Assert.Throws<EseDirtyDatabaseException>(() => DatabaseHeader.Read(file));
    }

    /// <summary>The header is stored twice (pages 0 and 1): with the first copy damaged the second is used.</summary>
    [Fact]
    public void DatabaseHeader_Read_FirstCopyDamaged_UsesTheShadowCopy()
    {
        byte[] data = File.ReadAllBytes(TestData.Database("review_values_p4096"));
        data[0x100] ^= 0x55;
        using EseFile file = EseFile.FromStream(new MemoryStream(data));
        DatabaseHeader header = DatabaseHeader.Read(file, allowDirty: false, out ShadowedHeaderStatus status, out _);
        Assert.Equal(ShadowedHeaderStatus.PrimaryBad, status);
        Assert.Equal(4096u, header.PageSize);
    }

    /// <summary>Log file names (log.cxx:43-44): the base name is the first three characters, also when they are hex digits.</summary>
    [Theory]
    [InlineData("edb.log", "edb")]
    [InlineData("edb0001A.log", "edb")]
    [InlineData("edb0010001A.log", "edb")]
    [InlineData("EDB00001.LOG", "EDB")]
    [InlineData("abc00001.jtx", "abc")]
    [InlineData("tst00000001.log", "tst")]
    [InlineData("", "")]
    [InlineData("edbtmp.log", null)]
    [InlineData("edb0001.log", null)]
    [InlineData("edbres00001.jrs", null)]
    [InlineData("edb.chk", null)]
    [InlineData("db.log", null)]
    public void LogStream_BaseNameOf_IsTheFirstThreeCharacters(string name, string? expected)
    {
        using EseFile file = EseFile.FromStream(new MemoryStream(), name);
        Assert.Equal(expected, Log.LogStream.BaseNameOf(file));
        if (expected is not null)
        {
            Assert.True(Log.LogStream.BelongsTo(file, expected));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x13F)]
    public void ReadDbHeaderGenerations_FileTooShort_IsCorrupt(int length)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, new byte[length]);
            Assert.Throws<EseCorruptException>(() => Log.ReplayHeader.ReadDbHeaderGenerations(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Running out of memory says something about the process, not about the file.</summary>
    [Fact]
    public void EseGuard_OnlyUncheckedOperations_CountAsMalformedData()
    {
        Assert.True(Diagnostics.Internal.EseGuard.IsBackstop(new ArgumentOutOfRangeException()));
        Assert.True(Diagnostics.Internal.EseGuard.IsBackstop(new OverflowException()));
        Assert.False(Diagnostics.Internal.EseGuard.IsBackstop(new InsufficientMemoryException()));
        Assert.False(Diagnostics.Internal.EseGuard.IsBackstop(new EseCorruptException("x")));
        Assert.False(Diagnostics.Internal.EseGuard.IsBackstop(new ObjectDisposedException("x")));
    }

    /// <summary>Not a file, and at most 333 bytes per read.</summary>
    private sealed class ShortReadStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 333)]);

        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 333));
    }
}