using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Storage;

namespace EseNT.Core.Headers;

/// <summary>
/// Database file header, DBFILEHDR (daedef.hxx:2785-3054), 748 bytes, packed, little-endian. Each property names its field and
/// offset; the full table with evidence is dbheader.md 2.1. Two copies are stored, one in each of the first two pages
/// (dbheader.md 4.2).
/// The version rule is the one measured on the real engine (dbheader.md 4.3a, delta9620.md 4.1): ulVersion must be 1568 and
/// ulDaeUpdateMajor 0..300 (no lower bound), the update minor is ignored.
/// </summary>
public sealed class DatabaseHeader
{
    /// <summary>sizeof(DBFILEHDR) (C_ASSERT, daedef.hxx:3056).</summary>
    public const int Size = 748;

    /// <summary>ulDAEMagic, dbheader.md 2.1 offset 0x004.</summary>
    public const uint DaeMagic = 0x89ABCDEF;

    /// <summary>Major version of the engine, dbheader.md 4.3 (ulVersion must be 1568).</summary>
    public const uint EngineMajor = 1568;

    /// <summary>Largest ulDaeUpdateMajor the reader accepts for major 1568 (delta9620.md 4.1).</summary>
    public const uint EngineMaxUpdateMajor = 300;

    /// <summary>Minimum ulDaeUpdateMajor for large (16K/32K) pages (dbheader.md 4.3 item 4).</summary>
    public const uint LargePageMinUpdateMajor = 17;

    private const int MaxPageSize = 32768;

    /// <summary>Decodes every field of a DBFILEHDR. Nothing is validated here; see <see cref="Validate"/>.</summary>
    /// <param name="header">At least <see cref="Size"/> bytes of one header copy.</param>
    public DatabaseHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < Size)
        {
            throw new EseCorruptException($"database header has {header.Length} bytes; DBFILEHDR is {Size}");
        }

        Checksum = U32(header, 0x000);
        Magic = U32(header, 0x004);
        Version = U32(header, 0x008);
        Attrib = I32(header, 0x00C);
        DbtimeDirtied = I64(header, 0x010);
        SignDb = new Signature(header.Slice(0x018, Signature.Size));
        DbState = (JetDbState)U32(header, 0x034);
        LgposConsistent = new LgPos(header[0x038..]);
        LogtimeConsistent = Time(header, 0x040);
        LogtimeAttach = Time(header, 0x048);
        LgposAttach = new LgPos(header[0x050..]);
        LogtimeDetach = Time(header, 0x058);
        LgposDetach = new LgPos(header[0x060..]);
        DbId = U32(header, 0x068);
        SignLog = new Signature(header.Slice(0x06C, Signature.Size));
        BkinfoFullPrev = new BkInfo(header.Slice(0x088, BkInfo.Size));
        BkinfoIncPrev = new BkInfo(header.Slice(0x0A0, BkInfo.Size));
        BkinfoFullCur = new BkInfo(header.Slice(0x0B8, BkInfo.Size));
        DbFlags = (DbFlags)U32(header, 0x0D0);
        ObjidLast = U32(header, 0x0D4);
        MajorVersion = U32(header, 0x0D8);
        MinorVersion = U32(header, 0x0DC);
        BuildNumber = U32(header, 0x0E0);
        SPNumber = I32(header, 0x0E4);
        DaeUpdateMajor = U32(header, 0x0E8);
        CbPageSize = U32(header, 0x0EC);
        RepairCount = U32(header, 0x0F0);
        LogtimeRepair = Time(header, 0x0F4);
        ReservedSignSlv = new Signature(header.Slice(0x0FC, Signature.Size));
        DbtimeLastScrub = I64(header, 0x118);
        LogtimeScrub = Time(header, 0x120);
        LGenMinRequired = I32(header, 0x128);
        LGenMaxRequired = I32(header, 0x12C);
        CpgUpgrade55Format = I32(header, 0x130);
        CpgUpgradeFreePages = I32(header, 0x134);
        CpgUpgradeSpaceMapPages = I32(header, 0x138);
        BkinfoSnapshotCur = new BkInfo(header.Slice(0x13C, BkInfo.Size));
        CreateVersion = U32(header, 0x154);
        CreateUpdate = U32(header, 0x158);
        LogtimeGenMaxCreate = Time(header, 0x15C);
        BkinfoTypeFullPrev = (BkInfoType)U32(header, 0x164);
        BkinfoTypeIncPrev = (BkInfoType)U32(header, 0x168);
        RepairCountOld = U32(header, 0x16C);
        EccFixSuccess = U32(header, 0x170);
        LogtimeEccFixSuccess = Time(header, 0x174);
        EccFixSuccessOld = U32(header, 0x17C);
        EccFixFail = U32(header, 0x180);
        LogtimeEccFixFail = Time(header, 0x184);
        EccFixFailOld = U32(header, 0x18C);
        BadChecksum = U32(header, 0x190);
        LogtimeBadChecksum = Time(header, 0x194);
        BadChecksumOld = U32(header, 0x19C);
        LGenMaxCommitted = I32(header, 0x1A0);
        BkinfoCopyPrev = new BkInfo(header.Slice(0x1A4, BkInfo.Size));
        BkinfoDiffPrev = new BkInfo(header.Slice(0x1BC, BkInfo.Size));
        BkinfoTypeCopyPrev = (BkInfoType)U32(header, 0x1D4);
        BkinfoTypeDiffPrev = (BkInfoType)U32(header, 0x1D8);
        IncrementalReseedCount = U32(header, 0x1DC);
        LogtimeIncrementalReseed = Time(header, 0x1E0);
        IncrementalReseedCountOld = U32(header, 0x1E8);
        PagePatchCount = U32(header, 0x1EC);
        LogtimePagePatch = Time(header, 0x1F0);
        PagePatchCountOld = U32(header, 0x1F8);
        SortVersion = BinaryPrimitives.ReadUInt64LittleEndian(header[0x1FC..]);
        LogtimeDbscanPrev = Time(header, 0x204);
        LogtimeDbscanStart = Time(header, 0x20C);
        PgnoDbscanHighestContinuous = U32(header, 0x214);
        LGenRecovering = I32(header, 0x218);
        ExtendCount = U32(header, 0x21C);
        LogtimeLastExtend = Time(header, 0x220);
        ShrinkCount = U32(header, 0x228);
        LogtimeLastShrink = Time(header, 0x22C);
        LogtimeLastReAttach = Time(header, 0x234);
        LgposLastReAttach = new LgPos(header[0x23C..]);
        TrimCount = U32(header, 0x244);
        SignDbHdrFlush = new Signature(header.Slice(0x248, Signature.Size));
        SignFlushMapHdrFlush = new Signature(header.Slice(0x264, Signature.Size));
        LGenMinConsistent = I32(header, 0x280);
        DaeUpdateMinor = U32(header, 0x284);
        EfvMaxBinAttachDiagnostic = U32(header, 0x288);
        PgnoDbscanHighest = U32(header, 0x28C);
        LgposLastResize = new LgPos(header[0x290..]);
        Reserved = (uint)(header[0x298] | (header[0x299] << 8) | (header[0x29A] << 16));
        FileType = (JetFileType)U32(header, 0x29B);
        Reserved2 = header[0x29F];
        LogtimeGenMaxRequired = Time(header, 0x2A0);
        LGenPreRedoMinConsistent = I32(header, 0x2A8);
        LGenPreRedoMinRequired = I32(header, 0x2AC);
        SignRbsHdrFlush = new Signature(header.Slice(0x2B0, Signature.Size));
        RevertCount = U32(header, 0x2CC);
        LogtimeRevertFrom = Time(header, 0x2D0);
        LogtimeRevertTo = Time(header, 0x2D8);
        RevertPageCount = U32(header, 0x2E0);
        LgposCommitBeforeRevert = new LgPos(header[0x2E4..]);
    }

    /// <summary>le_ulChecksum (0x000): old-format checksum of the whole header page.</summary>
    public uint Checksum { get; }

    /// <summary>le_ulMagic (0x004): must be <see cref="DaeMagic"/>.</summary>
    public uint Magic { get; }

    /// <summary>le_ulVersion (0x008): database major version, 1568.</summary>
    public uint Version { get; }

    /// <summary>le_attrib (0x00C): attribDb = 0.</summary>
    public int Attrib { get; }

    /// <summary>le_dbtimeDirtied (0x010): DBTIME of this header flush.</summary>
    public long DbtimeDirtied { get; }

    /// <summary>signDb (0x018): identity of this database; log attach records name it.</summary>
    public Signature SignDb { get; }

    /// <summary>le_dbstate (0x034).</summary>
    public JetDbState DbState { get; }

    /// <summary>le_lgposConsistent (0x038): position at the last consistent state; null when dirty.</summary>
    public LgPos LgposConsistent { get; }

    /// <summary>logtimeConsistent (0x040).</summary>
    public LogTime LogtimeConsistent { get; }

    /// <summary>logtimeAttach (0x048): time of the last attach.</summary>
    public LogTime LogtimeAttach { get; }

    /// <summary>le_lgposAttach (0x050): log position of the last attach.</summary>
    public LgPos LgposAttach { get; }

    /// <summary>logtimeDetach (0x058): time of the last clean detach.</summary>
    public LogTime LogtimeDetach { get; }

    /// <summary>le_lgposDetach (0x060): log position of the last clean detach.</summary>
    public LgPos LgposDetach { get; }

    /// <summary>le_dbid (0x068): current DBID.</summary>
    public uint DbId { get; }

    /// <summary>signLog (0x06C): identity of the log set this database belongs to.</summary>
    public Signature SignLog { get; }

    /// <summary>bkinfoFullPrev (0x088): last successful full backup.</summary>
    public BkInfo BkinfoFullPrev { get; }

    /// <summary>bkinfoIncPrev (0x0A0): last successful incremental backup.</summary>
    public BkInfo BkinfoIncPrev { get; }

    /// <summary>bkinfoFullCur (0x0B8): full backup in progress.</summary>
    public BkInfo BkinfoFullCur { get; }

    /// <summary>m_ulDbFlags (0x0D0).</summary>
    public DbFlags DbFlags { get; }

    /// <summary>le_objidLast (0x0D4): last object id used.</summary>
    public uint ObjidLast { get; }

    /// <summary>le_dwMajorVersion (0x0D8): OS major version of the host that last attached.</summary>
    public uint MajorVersion { get; }

    /// <summary>le_dwMinorVersion (0x0DC): OS minor version.</summary>
    public uint MinorVersion { get; }

    /// <summary>le_dwBuildNumber (0x0E0): OS build number.</summary>
    public uint BuildNumber { get; }

    /// <summary>le_lSPNumber (0x0E4): OS service pack number.</summary>
    public int SPNumber { get; }

    /// <summary>le_ulDaeUpdateMajor (0x0E8): backward-incompatible format update within major 1568.</summary>
    public uint DaeUpdateMajor { get; }

    /// <summary>le_cbPageSize (0x0EC) as stored; 0 means 4096. See <see cref="PageSize"/>.</summary>
    public uint CbPageSize { get; }

    /// <summary>le_ulRepairCount (0x0F0).</summary>
    public uint RepairCount { get; }

    /// <summary>logtimeRepair (0x0F4).</summary>
    public LogTime LogtimeRepair { get; }

    /// <summary>rgbReservedSignSLV (0x0FC): obsolete streaming-file signature, 28 bytes.</summary>
    public Signature ReservedSignSlv { get; }

    /// <summary>le_dbtimeLastScrub (0x118).</summary>
    public long DbtimeLastScrub { get; }

    /// <summary>logtimeScrub (0x120).</summary>
    public LogTime LogtimeScrub { get; }

    /// <summary>le_lGenMinRequired (0x128): lowest log generation needed to replay.</summary>
    public int LGenMinRequired { get; }

    /// <summary>le_lGenMaxRequired (0x12C): highest log generation needed to replay.</summary>
    public int LGenMaxRequired { get; }

    /// <summary>le_cpgUpgrade55Format (0x130).</summary>
    public int CpgUpgrade55Format { get; }

    /// <summary>le_cpgUpgradeFreePages (0x134).</summary>
    public int CpgUpgradeFreePages { get; }

    /// <summary>le_cpgUpgradeSpaceMapPages (0x138).</summary>
    public int CpgUpgradeSpaceMapPages { get; }

    /// <summary>bkinfoSnapshotCur (0x13C): shadow-copy backup in progress.</summary>
    public BkInfo BkinfoSnapshotCur { get; }

    /// <summary>le_ulCreateVersion (0x154): engine major version that created the database.</summary>
    public uint CreateVersion { get; }

    /// <summary>le_ulCreateUpdate (0x158): engine update major that created the database.</summary>
    public uint CreateUpdate { get; }

    /// <summary>logtimeGenMaxCreate (0x15C): creation time of generation le_lGenMaxRequired.</summary>
    public LogTime LogtimeGenMaxCreate { get; }

    /// <summary>bkinfoTypeFullPrev (0x164).</summary>
    public BkInfoType BkinfoTypeFullPrev { get; }

    /// <summary>bkinfoTypeIncPrev (0x168).</summary>
    public BkInfoType BkinfoTypeIncPrev { get; }

    /// <summary>le_ulRepairCountOld (0x16C).</summary>
    public uint RepairCountOld { get; }

    /// <summary>le_ulECCFixSuccess (0x170).</summary>
    public uint EccFixSuccess { get; }

    /// <summary>logtimeECCFixSuccess (0x174).</summary>
    public LogTime LogtimeEccFixSuccess { get; }

    /// <summary>le_ulECCFixSuccessOld (0x17C).</summary>
    public uint EccFixSuccessOld { get; }

    /// <summary>le_ulECCFixFail (0x180).</summary>
    public uint EccFixFail { get; }

    /// <summary>logtimeECCFixFail (0x184).</summary>
    public LogTime LogtimeEccFixFail { get; }

    /// <summary>le_ulECCFixFailOld (0x18C).</summary>
    public uint EccFixFailOld { get; }

    /// <summary>le_ulBadChecksum (0x190).</summary>
    public uint BadChecksum { get; }

    /// <summary>logtimeBadChecksum (0x194).</summary>
    public LogTime LogtimeBadChecksum { get; }

    /// <summary>le_ulBadChecksumOld (0x19C).</summary>
    public uint BadChecksumOld { get; }

    /// <summary>le_lGenMaxCommitted (0x1A0): last generation with records for this database.</summary>
    public int LGenMaxCommitted { get; }

    /// <summary>bkinfoCopyPrev (0x1A4): last copy backup.</summary>
    public BkInfo BkinfoCopyPrev { get; }

    /// <summary>bkinfoDiffPrev (0x1BC): last differential backup.</summary>
    public BkInfo BkinfoDiffPrev { get; }

    /// <summary>bkinfoTypeCopyPrev (0x1D4).</summary>
    public BkInfoType BkinfoTypeCopyPrev { get; }

    /// <summary>bkinfoTypeDiffPrev (0x1D8).</summary>
    public BkInfoType BkinfoTypeDiffPrev { get; }

    /// <summary>le_ulIncrementalReseedCount (0x1DC).</summary>
    public uint IncrementalReseedCount { get; }

    /// <summary>logtimeIncrementalReseed (0x1E0).</summary>
    public LogTime LogtimeIncrementalReseed { get; }

    /// <summary>le_ulIncrementalReseedCountOld (0x1E8).</summary>
    public uint IncrementalReseedCountOld { get; }

    /// <summary>le_ulPagePatchCount (0x1EC).</summary>
    public uint PagePatchCount { get; }

    /// <summary>logtimePagePatch (0x1F0).</summary>
    public LogTime LogtimePagePatch { get; }

    /// <summary>le_ulPagePatchCountOld (0x1F8).</summary>
    public uint PagePatchCountOld { get; }

    /// <summary>le_qwSortVersion (0x1FC): deprecated NLS version (high dword) and defined version (low dword).</summary>
    public ulong SortVersion { get; }

    /// <summary>logtimeDbscanPrev (0x204).</summary>
    public LogTime LogtimeDbscanPrev { get; }

    /// <summary>logtimeDbscanStart (0x20C).</summary>
    public LogTime LogtimeDbscanStart { get; }

    /// <summary>le_pgnoDbscanHighestContinuous (0x214).</summary>
    public uint PgnoDbscanHighestContinuous { get; }

    /// <summary>le_lGenRecovering (0x218): generation being redone.</summary>
    public int LGenRecovering { get; }

    /// <summary>le_ulExtendCount (0x21C).</summary>
    public uint ExtendCount { get; }

    /// <summary>logtimeLastExtend (0x220).</summary>
    public LogTime LogtimeLastExtend { get; }

    /// <summary>le_ulShrinkCount (0x228).</summary>
    public uint ShrinkCount { get; }

    /// <summary>logtimeLastShrink (0x22C).</summary>
    public LogTime LogtimeLastShrink { get; }

    /// <summary>logtimeLastReAttach (0x234).</summary>
    public LogTime LogtimeLastReAttach { get; }

    /// <summary>le_lgposLastReAttach (0x23C).</summary>
    public LgPos LgposLastReAttach { get; }

    /// <summary>le_ulTrimCount (0x244).</summary>
    public uint TrimCount { get; }

    /// <summary>signDbHdrFlush (0x248): random signature of the last database header flush.</summary>
    public Signature SignDbHdrFlush { get; }

    /// <summary>signFlushMapHdrFlush (0x264): signature of the last flush-map header flush.</summary>
    public Signature SignFlushMapHdrFlush { get; }

    /// <summary>le_lGenMinConsistent (0x280): lowest generation needed to reach a clean state.</summary>
    public int LGenMinConsistent { get; }

    /// <summary>le_ulDaeUpdateMinor (0x284): forward-compatible format update.</summary>
    public uint DaeUpdateMinor { get; }

    /// <summary>le_efvMaxBinAttachDiagnostic (0x288): highest engine format version that attached the file; informational.</summary>
    public uint EfvMaxBinAttachDiagnostic { get; }

    /// <summary>le_pgnoDbscanHighest (0x28C).</summary>
    public uint PgnoDbscanHighest { get; }

    /// <summary>le_lgposLastResize (0x290): position of the last extend or shrink.</summary>
    public LgPos LgposLastResize { get; }

    /// <summary>rgbReserved (0x298, 3 bytes), as a little-endian number.</summary>
    public uint Reserved { get; }

    /// <summary>le_filetype (0x29B).</summary>
    public JetFileType FileType { get; }

    /// <summary>rgbReserved2 (0x29F, 1 byte).</summary>
    public byte Reserved2 { get; }

    /// <summary>logtimeGenMaxRequired (0x2A0): creation time of generation le_lGenMaxRequired (format 9260 and later).</summary>
    public LogTime LogtimeGenMaxRequired { get; }

    /// <summary>le_lGenPreRedoMinConsistent (0x2A8).</summary>
    public int LGenPreRedoMinConsistent { get; }

    /// <summary>le_lGenPreRedoMinRequired (0x2AC).</summary>
    public int LGenPreRedoMinRequired { get; }

    /// <summary>signRBSHdrFlush (0x2B0): signature of the last revert-snapshot header flush.</summary>
    public Signature SignRbsHdrFlush { get; }

    /// <summary>le_ulRevertCount (0x2CC).</summary>
    public uint RevertCount { get; }

    /// <summary>logtimeRevertFrom (0x2D0).</summary>
    public LogTime LogtimeRevertFrom { get; }

    /// <summary>logtimeRevertTo (0x2D8).</summary>
    public LogTime LogtimeRevertTo { get; }

    /// <summary>le_ulRevertPageCount (0x2E0).</summary>
    public uint RevertPageCount { get; }

    /// <summary>le_lgposCommitBeforeRevert (0x2E4).</summary>
    public LgPos LgposCommitBeforeRevert { get; }

    /// <summary>Database page size in bytes: le_cbPageSize, with a stored 0 read as 4096 (daedef.hxx:2850).</summary>
    public uint PageSize => CbPageSize == 0 ? 4096 : CbPageSize;

    /// <summary>Reads, validates and returns the database header of <paramref name="file"/>.</summary>
    /// <exception cref="EseDirtyDatabaseException">dbstate is not CleanShutdown.</exception>
    /// <exception cref="EseCorruptException">No valid copy, bad magic, wrong filetype or page-size mismatch.</exception>
    /// <exception cref="EseUnsupportedException">Format newer than this reader supports, or older than 1568.</exception>
    public static DatabaseHeader Read(EseFile file, bool allowDirty = false) => Read(file, allowDirty, out _, out _);

    /// <summary>Reads, validates and returns the database header of <paramref name="file"/>, and reports the state of its two copies.</summary>
    /// <param name="file">The database file.</param>
    /// <param name="allowDirty">Accept dbstate DirtyShutdown (the caller replays the logs).</param>
    /// <param name="status">Which copies were valid (dbheader.md 4.2).</param>
    /// <param name="copiesDiffer">True when both copies are valid but not identical; the primary is used.</param>
    /// <exception cref="EseDirtyDatabaseException">dbstate is not CleanShutdown.</exception>
    /// <exception cref="EseCorruptException">No valid copy, bad magic, wrong filetype or page-size mismatch.</exception>
    /// <exception cref="EseUnsupportedException">Format newer than this reader supports, or older than 1568.</exception>
    public static DatabaseHeader Read(EseFile file, bool allowDirty, out ShadowedHeaderStatus status, out bool copiesDiffer)
    {
        ArgumentNullException.ThrowIfNull(file);
        int readLen = (int)Math.Min(file.Length, 2L * MaxPageSize);
        byte[] buf = new byte[readLen];
        if (!file.TryReadExactly(0, buf))
        {
            throw new EseCorruptException("short read of database header");
        }

        ReadOnlySpan<byte> copy = Elect(buf, out status, out copiesDiffer);
        var header = new DatabaseHeader(copy);
        header.Validate(allowDirty);
        return header;
    }

    /// <summary>
    /// Page-size discovery and shadow election (dbheader.md 4.2). Each candidate size cb is valid when its copy
    /// has the right old-format checksum and its cbPageSize field (0 means 4096) equals cb.
    /// </summary>
    /// <returns>The elected copy: one page of <paramref name="buf"/>.</returns>
    internal static ReadOnlySpan<byte> Elect(ReadOnlySpan<byte> buf, out ShadowedHeaderStatus status, out bool copiesDiffer)
    {
        ReadOnlySpan<int> sizes = [2048, 4096, 8192, 16384, MaxPageSize];
        foreach (int cb in sizes)
        {
            bool primaryOk = CopyValid(buf, 0, cb);
            bool secondaryOk = CopyValid(buf, cb, cb);
            if (!primaryOk && !secondaryOk)
            {
                continue;
            }

            if (primaryOk)
            {
                status = secondaryOk ? ShadowedHeaderStatus.Ok : ShadowedHeaderStatus.SecondaryBad;
                copiesDiffer = secondaryOk && !buf[..cb].SequenceEqual(buf.Slice(cb, cb));
                return buf[..cb];
            }

            status = ShadowedHeaderStatus.PrimaryBad;
            copiesDiffer = false;
            return buf.Slice(cb, cb);
        }

        throw new EseCorruptException("no valid database header copy for any page size 2048..32768");
    }

    /// <summary>
    /// The attach checks of the engine, in its order: magic, version, attribute, file type, large-page format, state
    /// (dbheader.md 4.3, 4.3a).
    /// </summary>
    /// <param name="allowDirty">Accept dbstate DirtyShutdown (the caller replays the logs).</param>
    /// <exception cref="EseDirtyDatabaseException">dbstate is not CleanShutdown.</exception>
    /// <exception cref="EseCorruptException">Bad magic, attribute or filetype.</exception>
    /// <exception cref="EseUnsupportedException">Format the engine refuses.</exception>
    public void Validate(bool allowDirty)
    {
        if (Magic != DaeMagic)
        {
            throw new EseCorruptException($"bad header magic 0x{Magic:X8}");
        }

        // Version gate = what esent.dll 10.0.26100 accepts on attach (measured with a read-only JetAttachDatabase and a full read
        // of patched copies, review\Gen2): ulVersion must be exactly 1568 (db.cxx:2730-2738 rejects lower, ErrDBICheckVersions
        // db.cxx:647-652 rejects higher) and ulDaeUpdateMajor <= 300 with NO lower bound (1568.0, .1, .2, .19, .20, .220, .300
        // attach; .301 and above, and majors 1567 and 1569, fail with JET_errInvalidDatabaseVersion -1209). The update minor is
        // never compared. File layout is not selected by this number: ESE97-era layout differences are keyed on catalog data.
        if (Version != EngineMajor || DaeUpdateMajor > EngineMaxUpdateMajor)
        {
            throw new EseUnsupportedException(
                $"database format {Version}.{DaeUpdateMajor}.{DaeUpdateMinor} is refused by the engine (JET_errInvalidDatabaseVersion -1209): " +
                $"accepted are major {EngineMajor} with update major 0..{EngineMaxUpdateMajor}");
        }

        if (Attrib != 0)
        {
            throw new EseCorruptException("le_attrib is not attribDb (0)");
        }

        if (FileType != JetFileType.Database)
        {
            throw new EseCorruptException($"le_filetype is {(uint)FileType}; a database must have filetype {(uint)JetFileType.Database}");
        }

        if (PageSize > 0x2000 && DaeUpdateMajor < LargePageMinUpdateMajor)
        {
            throw new EseUnsupportedException("large page size with an LV chunk format older than 1568.17");
        }

        // DirtyShutdown is accepted only when the caller replays the logs (dbheader.md 3.2).
        if (DbState != JetDbState.CleanShutdown && !(allowDirty && DbState == JetDbState.DirtyShutdown))
        {
            throw new EseDirtyDatabaseException(DbState);
        }
    }

    private static bool CopyValid(ReadOnlySpan<byte> buf, int offset, int cb)
    {
        if (offset + cb > buf.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> copy = buf.Slice(offset, cb);
        if (BinaryPrimitives.ReadUInt32LittleEndian(copy) != EseChecksum.OldXor(copy))
        {
            return false;
        }

        uint sizeField = BinaryPrimitives.ReadUInt32LittleEndian(copy[0xEC..]);
        return (sizeField == 0 ? 4096u : sizeField) == (uint)cb;
    }

    private static uint U32(ReadOnlySpan<byte> header, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(header[offset..]);

    private static int I32(ReadOnlySpan<byte> header, int offset) => BinaryPrimitives.ReadInt32LittleEndian(header[offset..]);

    private static long I64(ReadOnlySpan<byte> header, int offset) => BinaryPrimitives.ReadInt64LittleEndian(header[offset..]);

    private static LogTime Time(ReadOnlySpan<byte> header, int offset) => new(header.Slice(offset, LogTime.Size));
}