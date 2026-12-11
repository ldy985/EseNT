# ESE database file header (DBFILEHDR) and checkpoint (CHECKPOINT): findings

Source: public source `ref/ese-src/dev/ese` (format 1568.290.600). Binary: esent.dll 10.0.26100 (format 1568.300.620, EFV 9620). Verified against the 8 sample databases and 8 `tst.chk` files with `verify/dbheader_verify.py` (see section 9). Evidence tags: `BIN-OK` = the binary's code uses the same offset/constant (function address given); `SRC` = source only; `SAMPLE` = value confirmed on sample bytes against `mh.txt`.

> **Corrections (2026-12-07, Phase-1 gap pass):** No normative change. Added section 8b (verification status with the dbheader_verify.py result: 432 passed, 0 failed) so that the "not verified by samples" list in section 10 is backed by a per-feature table. Efv samples (1568.200.440, 1568.20.0) now cover older header versions; the 2048-byte and non-empty attach-list gaps remain.
>
> **Corrections (2026-12-07, review fix pass):** (1) 4.3 / 4.3a / section 8: ONE consistent, engine-measured version acceptance rule: ulVersion == 1568 and ulDaeUpdateMajor <= 300 (any minor, NO lower bound on the update major, NO table-row match for a read-only attach); large pages need update major >= 17. The earlier "must equal a g_rgfmtversEngine row" claim (rejects 1568.220 etc.) was wrong: the real engine attaches 1568.0, .1, .2, .19, .20, .220 and .300. Evidence: sample\out\review_ver_*. delta9620.md 4.1 is aligned to this.

## 1. Summary

- The database header is the first `cbPage` bytes of the file (`DBFILEHDR`, 748 bytes of data, the rest of the header page is zero). A second identical copy ("shadow") starts at file offset `cbPage`. Both copies carry an old-format 32-bit checksum in their first dword.
- A reader must: (1) find the page size, (2) pick a valid copy, (3) verify the checksum over the whole `cbPage` bytes, (4) check magic, version and filetype, (5) read the dbstate and the log generations (`lGenMinRequired`..`lGenMaxRequired`, `lGenMaxCommitted`, `lGenMinConsistent`) to decide which log files are needed.
- Page size is not known before reading the header. The engine tries sizes 2K..32K and accepts the first size where a copy's checksum is valid and its `cbPageSize` field (offset 0xEC) agrees (0 means 4096).
- Format rules (MEASURED on esent.dll 10.0.26100, read-only attach of header-patched copies, section 4.3a): magic `0x89abcdef`; `ulVersion` must be exactly 1568 (below 0x620 is rejected by db.cxx:2730, above 1568 by ErrDBICheckVersions); with `ulVersion` = 1568 any `ulDaeUpdateMajor` 0..300 is accepted (there is NO lower bound and NO match against the `g_rgfmtversEngine` rows) and 301 or more is rejected. `ulDaeUpdateMinor` is forward-compatible and is ignored for the attach check.
- The same header format (same 748-byte prefix, same `le_filetype` at 0x29B) is used by the log file header and the checkpoint file. The checkpoint is `CHECKPOINT` (`tst.chk`): two 4096-byte shadowed copies, with the database attachment list (`ATTACHINFO`) at offset 679. The log header (`LGFILEHDR`) is another worker's area; only its `rgbAttach` list is used here (section 2.5).
- Binary vs source: the binary's `DBFILEHDR::Dump` prints exactly the same 90 field names as the source `DBFILEHDR::Dump` (daedef.hxx:3477-3600). Neither prints `logtimeGenMaxRequired`; `esentutl /mh` (dbdump.cxx, the printer the samples use) does. All 184 offsets the binary Dump accesses fall on field starts or at legal positions inside LOGTIME/LE_LGPOS fields (strict check, section 2.1), so the layout matches. The differences that matter are the engine max format (binary 9620 = 1568.300.620, source 9600 = 1568.290.600) and an extra filetype check in the binary's shadow-header reader that returns `JET_errFileInvalidType` (-1812) (section 4.4).

## 2. Structures

### 2.0 Nested on-disk types

| Type | Size | Layout | Evidence |
|---|---|---|---|
| `LittleEndian<T>` / `UnalignedLittleEndian<T>` | sizeof(T) | Plain little-endian scalar. The "Unaligned" variant has no alignment padding; all DBFILEHDR fields are packed (`PERSISTED`, pshpack1) | daedef.hxx:2787 (`LittleEndian<ULONG>`), 2997 (`UnalignedLittleEndian<ULONG> le_filetype`) |
| `LOGTIME` | 8 | `BYTE bSeconds; BYTE bMinutes; BYTE bHours; BYTE bDay; BYTE bMonth; BYTE bYear;` then byte 6: bit0 `fTimeIsUTC`, bits1-7 `bMillisecondsLow`; byte 7: bit0 `fReserved` (fOSSnapshot), bits1-3 `bMillisecondsHigh`, bits4-7 unused. `Milliseconds = low | (high << 7)`. `bYear` = year - 1900. `bMonth` is stored **1-based** (1 = January); the source comment says 0-11 but the printer `DUMPPrintLogTime` prints it raw (dbdump.cxx:65-70) and mh shows `12/07/2026` for 7 December (SAMPLE) | daedef.hxx:2209-2230; dbdump.cxx:65 |
| `SIGNATURE` | 28 | `UnalignedLittleEndian<ULONG> le_ulRandom` (4), `LOGTIME logtimeCreate` (8), `CHAR szComputerName[16]` (NUL-terminated ASCII, empty on samples). Printed by `SigToSz` as `Create time:MM/DD/YYYY HH:MM:SS.mmm Rand:N Computer:NAME` (no UTC/LOC suffix) | daedef.hxx:2298-2303; SAMPLE (mh `DB Signature`, `Log Signature`) |
| `LGPOS` / `LE_LGPOS` | 8 | `USHORT ib` (+0), `USHORT isec` (+2), `LONG lGeneration` (+4). Printed by mh as `(0x<gen>,<isec>,<ib>)` in hex | daedef.hxx:874-895; dbdump.cxx:200-260 |
| `BKINFO` | 24 | `LE_LGPOS le_lgposMark` (+0), `LOGTIME logtimeMark` (+8), `ULONG le_genLow` (+16), `ULONG le_genHigh` (+20). BKINFOTYPE (enum, DWORD) is stored in separate fields | daedef.hxx:2306-2312, 2895-2896 |
| `BKINFOTYPE` | 4 | 0 backupNormal, 1 backupOSSnapshot, 2 backupSnapshot, 3 backupSurrogate (not persisted in a header) | daedef.hxx:2889-2894 (enum in DBFILEHDR) |
| `DbVersion` | 12 | `ULONG ulDbMajorVersion; ULONG ulDbUpdateMajor; ULONG ulDbUpdateMinor;` = (le_ulVersion, le_ulDaeUpdateMajor, le_ulDaeUpdateMinor) via `DBFILEHDR::Dbv()` | daedef.hxx:2337-2342, 3252-3255 |

### 2.1 DBFILEHDR (database header, fields in file order)

Size: 748 bytes (`C_ASSERT(sizeof(DBFILEHDR)==748)`, daedef.hxx:3056). Offset 0x29B = 667 = `le_filetype` (C_ASSERT, daedef.hxx:3058). Source names and line numbers are for `src/inc/daedef.hxx`. "Dump" = `DBFILEHDR::Dump @ 0x18027186C` (binary, offsets from its decompiled accesses). "nz/8" = number of the 8 samples where the field is nonzero (SAMPLE: bytes equal the mh values where mh prints them).

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x000 | 4 | u32 LE | le_ulChecksum | Checksum of the whole header page (cbPage bytes), old format (section 3.1). Covers the padding too. nz/8=8 | daedef.hxx:2787; checksum.cxx:165-200; checksumu.cxx:334 (ComputePageChecksum returns `ChecksumOldFormat(pv,cb)` for pagetype 23); BIN-OK: ErrUtilReadSpecificShadowedHeader @ 0x1800251EC calls `ComputePageChecksum(page, cb, 23, 0, 0)` (decomp line 243); SAMPLE 8/8 |
| 0x004 | 4 | u32 LE | le_ulMagic | Must be `ulDAEMagic` = 0x89ABCDEF. nz/8=8 | daedef.hxx:2788, 2316; db.cxx:2719; BIN-OK Dump offset 4; SAMPLE mh "Format ulMagic: 0x89abcdef" |
| 0x008 | 4 | u32 LE | le_ulVersion | DB major version: 1568 (0x620) on every format since ESE97. nz/8=8 | daedef.hxx:2789; BIN-OK ErrDBICheckVersions @ 0x1800F6660 (`v8 = *(a4+8)` compared with 0x620); SAMPLE |
| 0x00C | 4 | i32 LE | le_attrib | `attribDb` = 0 ("Database"). Always 0 in samples. nz/8=0 | daedef.hxx:2790, 2762 (`#define attribDb 0`); dbdump.cxx:124 (SAMPLE: File Type Database) |
| 0x010 | 8 | u64 LE (DBTIME) | le_dbtimeDirtied | DBTIME of this header flush. nz/8=8 | daedef.hxx:2793; BIN-OK Dump offset 16; SAMPLE `dbtime:` |
| 0x018 | 28 | SIGNATURE | signDb | Database signature (random + creation LOGTIME + computer). Identifies the database; the log attach record stores the same value. nz/8=8 | daedef.hxx:2796; SAMPLE mh `DB Signature`; attach record check (section 2.5) |
| 0x034 | 4 | u32 LE | le_dbstate | Database state (section 3.2). nz/8=8 | daedef.hxx:2799; jethdr.w:5406-5419; BIN-OK SetDbstate @ 0x1800F8D9C (`*(this+13)` = 0x34); Dump offset 52; SAMPLE 3 (clean) and 2 (dirty) |
| 0x038 | 8 | LE_LGPOS | le_lgposConsistent | Position at the last consistent state; null when inconsistent (dirty). nz/8=4 (clean only) | daedef.hxx:2802; BIN-OK Dump offsets 56/58/60 |
| 0x040 | 8 | LOGTIME | logtimeConsistent | Time of le_lgposConsistent. nz/8=4 | daedef.hxx:2803; SAMPLE mh `Last Consistent` time |
| 0x048 | 8 | LOGTIME | logtimeAttach | Time of the last attach. nz/8=8 | daedef.hxx:2806; BIN-OK Dump offsets 72-77 (sec, min, hour, day, month, year) |
| 0x050 | 8 | LE_LGPOS | le_lgposAttach | Log position of the last attach. Sample: (gen 1, isec 1, ib 0x268) | daedef.hxx:2807; BIN-OK Dump offsets 80/82/84; SAMPLE mh `Last Attach` (0x1,1,268) |
| 0x058 | 8 | LOGTIME | logtimeDetach | Time of the last clean detach (zero in dirty files). nz/8=4 | daedef.hxx:2810; BIN-OK Dump offsets 88-95 |
| 0x060 | 8 | LE_LGPOS | le_lgposDetach | Log position of the last clean detach. nz/8=4 | daedef.hxx:2811; BIN-OK Dump offsets 96/98/100 |
| 0x068 | 4 | u32 LE | le_dbid | Current DBID (1..6 for user databases, daeconst.hxx:241-243). Printed as SHORT by mh. nz/8=8 | daedef.hxx:2814; BIN-OK Dump offset 104; SAMPLE `Dbid: 1` |
| 0x06C | 28 | SIGNATURE | signLog | Signature of the log set this database is attached to. Must match the log signature (`JET_errBadCheckpointSignature` otherwise, log.cxx:2590). nz/8=8 | daedef.hxx:2817; SAMPLE mh `Log Signature`; checkpoint signLog = DB signLog (section 2.4) |
| 0x088 | 24 | BKINFO | bkinfoFullPrev | Last successful full backup. Zero in all samples. nz/8=0 | daedef.hxx:2820 (SRC); dbdump.cxx:~90 |
| 0x0A0 | 24 | BKINFO | bkinfoIncPrev | Last incremental backup. Zero in samples. nz/8=0 | daedef.hxx:2823 (SRC) |
| 0x0B8 | 24 | BKINFO | bkinfoFullCur | Current full backup in progress. Zero in samples. nz/8=0 | daedef.hxx:2826 (SRC) |
| 0x0D0 | 4 | u32 LE | m_ulDbFlags | Bytes: [0] bit0 `fDbShadowingDisabled` (0x01), bit1 `fDbUpgradeDb` (0x02); [1],[2] unused; [3] build flags: 0x01 esent attached, 0x02 ese attached, 0x04 private, 0x08 external extent cache. Zero in samples (shadowing enabled, no upgrade pending). nz/8=0 | daedef.hxx:2767-2777, 2831; BIN-OK Dump offset 208 |
| 0x0D4 | 4 | u32 LE | le_objidLast | Last object id used. Samples: 14 in clean files; 5 in dirty files (stale header, see section 7). nz/8=8 | daedef.hxx:2835; BIN-OK Dump offset 212; SAMPLE `Last Objid` |
| 0x0D8 | 4 | u32 LE | le_dwMajorVersion | OS major version of the creating/attaching host (6 in samples). Used to decide index re-creation | daedef.hxx:2840; BIN-OK Dump offset 216; SAMPLE `OS Version: (6.2.9200 ...)` |
| 0x0DC | 4 | u32 LE | le_dwMinorVersion | OS minor version (2) | daedef.hxx:2841; BIN-OK Dump offset 220 |
| 0x0E0 | 4 | u32 LE | le_dwBuildNumber | OS build (9200) | daedef.hxx:2844; BIN-OK Dump offset 224 |
| 0x0E4 | 4 | i32 LE | le_lSPNumber | OS service pack (0). "use 31 bit only" | daedef.hxx:2845; BIN-OK Dump offset 228 |
| 0x0E8 | 4 | u32 LE | le_ulDaeUpdateMajor | Backward-incompatible format update number within major 1568. 300 in the binary-written samples (290 in the source table top row). Checked at attach | daedef.hxx:2847, 2848; BIN-OK ErrDBICheckVersions (`*(a4+232)` = 0xE8); SAMPLE mh `0x620,300,620` |
| 0x0EC | 4 | u32 LE | le_cbPageSize | Database page size; **0 means 4096**. Used to auto-detect the page size (section 3.2). nz/8=8 | daedef.hxx:2850 ("0 = 4k pages"); BIN-OK ErrUtilReadSpecificShadowedHeader (ibPageSize compare, decomp lines 212-295); BIN-OK Dump offset 236; db.cxx:2744-2748 (page size mismatch check); SAMPLE cbDbPage |
| 0x0F0 | 4 | u32 LE | le_ulRepairCount | Times ErrREPAIRAttachForRepair was run. Zero in samples | daedef.hxx:2853; BIN-OK Dump offset 240 |
| 0x0F4 | 8 | LOGTIME | logtimeRepair | Time of the last repair. Zero in samples | daedef.hxx:2854; BIN-OK Dump offsets 244-251 |
| 0x0FC | 28 | BYTE[28] | rgbReservedSignSLV | Obsolete (SLV signature). Zero in samples | daedef.hxx:2857 |
| 0x118 | 8 | u64 LE | le_dbtimeLastScrub | DBTIME when the database was last zeroed out (scrub). Zero in samples | daedef.hxx:2860; BIN-OK Dump offset 280 |
| 0x120 | 8 | LOGTIME | logtimeScrub | Time of the last scrub. Zero in samples | daedef.hxx:2863; BIN-OK Dump offsets 288-295 |
| 0x128 | 4 | i32 LE | le_lGenMinRequired | Lowest log generation needed to replay (typically the checkpoint generation). Dirty sample: 1; clean: 0 | daedef.hxx:2866; BIN-OK SetDbstate @ 0x1800F8D9C (`*(this+74)` = 0x128); BIN-OK Dump offset 296; SAMPLE `Log Required` |
| 0x12C | 4 | i32 LE | le_lGenMaxRequired | Highest log generation needed (the waypoint). Dirty sample: 20 (p4096), 18 (others) | daedef.hxx:2869; BIN-OK SetDbstate (`*(this+75)`); SAMPLE `Log Required` |
| 0x130 | 4 | i32 LE | le_cpgUpgrade55Format | Pages converted by the 5.5 upgrade. Zero in samples | daedef.hxx:2872; BIN-OK Dump offset 304 |
| 0x134 | 4 | i32 LE | le_cpgUpgradeFreePages | Free pages after the 5.5 upgrade. Zero in samples | daedef.hxx:2873; BIN-OK Dump offset 308 |
| 0x138 | 4 | i32 LE | le_cpgUpgradeSpaceMapPages | Space-map pages after the 5.5 upgrade. Zero in samples | daedef.hxx:2874; BIN-OK Dump offset 312 |
| 0x13C | 24 | BKINFO | bkinfoSnapshotCur | Current shadow-copy backup. Zero in samples | daedef.hxx:2877 (SRC) |
| 0x154 | 4 | u32 LE | le_ulCreateVersion | Engine major version that created the database (0x620 in samples). Debug only | daedef.hxx:2880; BIN-OK Dump offset 340; SAMPLE `Created ulVersion: 0x620,20` |
| 0x158 | 4 | u32 LE | le_ulCreateUpdate | Engine update major that created the database (20 in samples). Printed as SHORT | daedef.hxx:2881; BIN-OK Dump offset 344; SAMPLE |
| 0x15C | 8 | LOGTIME | logtimeGenMaxCreate | Creation time of the log generation named by le_lGenMaxRequired. Written by SetDbstate (`*(this+348)`), dirty sample 12/07/2026 18:32:07.181 UTC | daedef.hxx:2884; BIN-OK SetDbstate (offset 348); BIN-OK Dump offsets 348-355; SAMPLE `Gen. Max. Com. Creation Time` |
| 0x164 | 4 | BKINFOTYPE | bkinfoTypeFullPrev | Type of bkinfoFullPrev | daedef.hxx:2895; BIN-OK Dump offset 356 |
| 0x168 | 4 | BKINFOTYPE | bkinfoTypeIncPrev | Type of bkinfoIncPrev | daedef.hxx:2896; BIN-OK Dump offset 360 |
| 0x16C | 4 | u32 LE | le_ulRepairCountOld | Repair count before the last defrag | daedef.hxx:2899; BIN-OK Dump offset 364 |
| 0x170 | 4 | u32 LE | le_ulECCFixSuccess | Single-bit ECC corrections that gave a good page | daedef.hxx:2901; BIN-OK Dump offset 368 |
| 0x174 | 8 | LOGTIME | logtimeECCFixSuccess | Time of the last such correction | daedef.hxx:2902; BIN-OK Dump offsets 372-379 |
| 0x17C | 4 | u32 LE | le_ulECCFixSuccessOld | Count before last repair | daedef.hxx:2903; BIN-OK Dump offset 380 |
| 0x180 | 4 | u32 LE | le_ulECCFixFail | ECC corrections that gave a still-bad page | daedef.hxx:2905; BIN-OK Dump offset 384 |
| 0x184 | 8 | LOGTIME | logtimeECCFixFail | Time of the last such failure | daedef.hxx:2906; BIN-OK Dump offsets 388-395 |
| 0x18C | 4 | u32 LE | le_ulECCFixFailOld | Count before last repair | daedef.hxx:2907; BIN-OK Dump offset 396 |
| 0x190 | 4 | u32 LE | le_ulBadChecksum | Uncorrectable checksum errors seen | daedef.hxx:2909; BIN-OK Dump offset 400 |
| 0x194 | 8 | LOGTIME | logtimeBadChecksum | Time of the last such error | daedef.hxx:2910; BIN-OK Dump offsets 404-411 |
| 0x19C | 4 | u32 LE | le_ulBadChecksumOld | Count before last repair | daedef.hxx:2911; BIN-OK Dump offset 412 |
| 0x1A0 | 4 | i32 LE | le_lGenMaxCommitted | Last log generation that holds active records for this database. Dirty sample: 20 / 18; clean: 0 | daedef.hxx:2915; BIN-OK SetDbstate (`*(this+104)` = 0x1A0); BIN-OK Dump offset 416; SAMPLE `Log Committed: 0-N` |
| 0x1A4 | 24 | BKINFO | bkinfoCopyPrev | Last copy backup. Zero in samples | daedef.hxx:2918 (SRC) |
| 0x1BC | 24 | BKINFO | bkinfoDiffPrev | Last differential backup. Zero in samples | daedef.hxx:2919 (SRC) |
| 0x1D4 | 4 | BKINFOTYPE | bkinfoTypeCopyPrev | Type of bkinfoCopyPrev | daedef.hxx:2922; BIN-OK Dump offset 468 |
| 0x1D8 | 4 | BKINFOTYPE | bkinfoTypeDiffPrev | Type of bkinfoDiffPrev | daedef.hxx:2923; BIN-OK Dump offset 472 |
| 0x1DC | 4 | u32 LE | le_ulIncrementalReseedCount | Incremental reseeds initiated. Zero in samples | daedef.hxx:2926; BIN-OK Dump offset 476 |
| 0x1E0 | 8 | LOGTIME | logtimeIncrementalReseed | Time of last reseed. Zero in samples | daedef.hxx:2927; BIN-OK Dump offsets 480-487 |
| 0x1E8 | 4 | u32 LE | le_ulIncrementalReseedCountOld | Before last defrag. Zero | daedef.hxx:2928; BIN-OK Dump offset 488 |
| 0x1EC | 4 | u32 LE | le_ulPagePatchCount | Pages patched by incremental reseed. Zero in samples | daedef.hxx:2930; BIN-OK Dump offset 492 |
| 0x1F0 | 8 | LOGTIME | logtimePagePatch | Time of last page patch. Zero | daedef.hxx:2931; BIN-OK Dump offsets 496-503 |
| 0x1F8 | 4 | u32 LE | le_ulPagePatchCountOld | Before last defrag. Zero | daedef.hxx:2932; BIN-OK Dump offset 504 |
| 0x1FC | 8 | u64 LE (unaligned) | le_qwSortVersion | Deprecated. Printed as the NLS version (high dword) and defined version (low dword). Samples: 0xFFFFFFFFFFFFFFFF | daedef.hxx:2935; BIN-OK Dump offset 508; SAMPLE `NLS ffffffff.ffffffff` |
| 0x204 | 8 | LOGTIME | logtimeDbscanPrev | Time the last checksum scan (dbscan) finished. Zero in samples | daedef.hxx:2938 (SRC); Dump string present, no direct decompiled access |
| 0x20C | 8 | LOGTIME | logtimeDbscanStart | Time the current scan started. Zero | daedef.hxx:2939 (SRC); Dump string present |
| 0x214 | 4 | u32 LE | le_pgnoDbscanHighestContinuous | Highest pgno of the scan that is contiguous. Zero in samples | daedef.hxx:2940; BIN-OK Dump offset 532 |
| 0x218 | 4 | i32 LE | le_lGenRecovering | Log generation currently being redone. Zero in clean and dirty samples (dirty file is not mid-redo) | daedef.hxx:2943; BIN-OK Dump offset 536 |
| 0x21C | 4 | u32 LE | le_ulExtendCount | Times the file was extended. Sample 17 (clean) | daedef.hxx:2947; BIN-OK Dump offset 540; SAMPLE `Extend Count: 17` |
| 0x220 | 8 | LOGTIME | logtimeLastExtend | Time of the last extend | daedef.hxx:2948; Dump string present; SAMPLE `Extend Date` (nonzero 8/8) |
| 0x228 | 4 | u32 LE | le_ulShrinkCount | Times the file was shrunk. Zero | daedef.hxx:2949; BIN-OK Dump offset 552 |
| 0x22C | 8 | LOGTIME | logtimeLastShrink | Time of last shrink. Zero | daedef.hxx:2950; BIN-OK Dump offsets 556-563 |
| 0x234 | 8 | LOGTIME | logtimeLastReAttach | Time of the last re-attach. Zero | daedef.hxx:2954; BIN-OK Dump offsets 564-571 |
| 0x23C | 8 | LE_LGPOS | le_lgposLastReAttach | Log position of last re-attach. Zero | daedef.hxx:2955; BIN-OK Dump offsets 572/574/576 |
| 0x244 | 4 | u32 LE | le_ulTrimCount | Times the file was trimmed. Zero | daedef.hxx:2958; BIN-OK Dump offset 580 |
| 0x248 | 28 | SIGNATURE | signDbHdrFlush | Random signature written at the last database header flush. Compare with the copy in the newest log's header. Nonzero 8/8 | daedef.hxx:2961; SAMPLE `Database Header Flush Signature` |
| 0x264 | 28 | SIGNATURE | signFlushMapHdrFlush | Signature of the last flush-map header flush. Nonzero 8/8 | daedef.hxx:2962; SAMPLE `Flush Map Header Flush Signature` |
| 0x280 | 4 | i32 LE | le_lGenMinConsistent | Minimum log generation needed to reach a clean state (may be higher than lGenMinRequired because of the flush map). Dirty: 1; clean: 0 | daedef.hxx:2965; BIN-OK SetDbstate (`*(this+160)` = 0x280); SAMPLE `Log Consistent` |
| 0x284 | 4 | u32 LE | le_ulDaeUpdateMinor | Forward-compatible format update (620 in samples). Not checked by ErrDBICheckVersions | daedef.hxx:2969; SAMPLE `0x620,300,620` |
| 0x288 | 4 | u32 LE | le_efvMaxBinAttachDiagnostic | Highest engine format version (EFV, e.g. 9620) that attached this file. Diagnostic only | daedef.hxx:2971; BIN-OK Dump offset 648; SAMPLE `(attached by 9620)` |
| 0x28C | 4 | u32 LE | le_pgnoDbscanHighest | Highest pgno ever scanned. Zero in samples | daedef.hxx:2976; BIN-OK Dump offset 652 |
| 0x290 | 8 | LE_LGPOS | le_lgposLastResize | Position of the last extend/shrink. Equals lgposAttach or lgposConsistent when no resize since | daedef.hxx:2979; BIN-OK Dump offsets 656/658/660; SAMPLE `Last Resize` |
| 0x298 | 3 | BYTE[3] | rgbReserved | Reserved, zero; kept so le_filetype sits at the same offset in all headers | daedef.hxx:2988 |
| 0x29B | 4 | u32 LE (unaligned) | le_filetype | File type (section 3.3): 1 = JET_filetypeDatabase, 2 = streaming file, 5 = temp database. Attach requires 1 (io.cxx:4434, to JET_errDatabaseCorrupted). Shadow reader check: section 4.4 | daedef.hxx:2997, 3058; BIN-OK ErrUtilReadSpecificShadowedHeader (value read at +667, decomp ~line 236) and Dump offset 667; SAMPLE 1 |
| 0x29F | 1 | BYTE | rgbReserved2 | Alignment, zero | daedef.hxx:3000 |
| 0x2A0 | 8 | LOGTIME | logtimeGenMaxRequired | Creation time of the generation named by le_lGenMaxRequired. Written only when the format is at least efv 9260 (JET_efvLogtimeGenMaxRequired, checked with ErrGetDesiredVersion(0x242C) in SetDbstate). Dirty samples: 12/07/2026 18:32:07.181 UTC; clean: all zero | daedef.hxx:3003, 3226-3235; BIN-OK SetDbstate (`*(QWORD*)(this+672)`, decomp line for `this+84`); NOT printed by DBFILEHDR::Dump in source or binary (see 7); SAMPLE `Gen. Max. Req. Creation Time` (mh printer dbdump.cxx) |
| 0x2A8 | 4 | i32 LE | le_lGenPreRedoMinConsistent | Min consistent generation saved at redo start (0 if not overridden). Zero in samples | daedef.hxx:3006; BIN-OK SetDbstate (`*(this+170)` = 0x2A8, zeroed when dbstate != DirtyShutdown) |
| 0x2AC | 4 | i32 LE | le_lGenPreRedoMinRequired | Min required generation saved at redo start (0 if not overridden). Zero in samples | daedef.hxx:3007; BIN-OK SetDbstate (`*(this+171)` = 0x2AC, zeroed) |
| 0x2B0 | 28 | SIGNATURE | signRBSHdrFlush | Signature of the last revert-snapshot (RBS) header flush. Zero in samples | daedef.hxx:3010 (SRC); mh prints it |
| 0x2CC | 4 | u32 LE | le_ulRevertCount | Times revert was started from revert snapshots | daedef.hxx:3013; BIN-OK Dump offset 716 |
| 0x2D0 | 8 | LOGTIME | logtimeRevertFrom | Time revert started. Zero in samples | daedef.hxx:3014 (SRC); Dump string present |
| 0x2D8 | 8 | LOGTIME | logtimeRevertTo | Time reverted to. Zero | daedef.hxx:3015; BIN-OK Dump offsets 728-735 |
| 0x2E0 | 4 | u32 LE | le_ulRevertPageCount | Pages reverted by last revert. Zero | daedef.hxx:3016; BIN-OK Dump offset 736 |
| 0x2E4 | 8 | LE_LGPOS | le_lgposCommitBeforeRevert | Last commit before revert (requires efv JET_efvApplyRevertSnapshot). Zero | daedef.hxx:3017; BIN-OK Dump offsets 740/742/744 |
| 0x2EC | - | - | (end of data) | sizeof = 748. Bytes [748, cbPage) are zero (CZeroInit ctor, daedef.hxx:2785-2790 comment). Verified zero in all 8 samples | daedef.hxx:3056; SAMPLE (tail check) |

Note on "BIN-OK" offsets (strict check, run on all 184 accessed offsets: each is a field start, a LOGTIME byte 0-7, or an LE_LGPOS byte 0/2/4; 0 non-conforming. 20 fields have no accessed offset inside them: the SIGNATURE and BKINFO fields printed through helpers, the logtime fields printed through helpers, and the reserved bytes): they are the byte offsets of the first access in the decompiled `DBFILEHDR::Dump` (`/n/refs/esent/decomp/18027186C.c`, 184 distinct accessed offsets). The Dump routine proves the offset, not the full type/size; the sample proves the value. Offsets not in the Dump accesses (for example 0x204, 0x220 in the list) were checked by name only, not by offset.

### 2.2 Fixed-field checks (summary)

- Fields with a non-zero value in the samples and matched to mh: checksum, magic, version, dbtimeDirtied, signDb, dbstate, lgposAttach, logtimeAttach, dbid, signLog, objidLast, OS version, le_cbPageSize, create version, le_ulDaeUpdateMajor/Minor, efvMaxBinAttach, lgposLastResize, filetype, flush signatures, lGenMin/MaxRequired, lGenMaxCommitted, lGenMinConsistent, logtimeGenMaxRequired (dirty), logtimeGenMaxCreate, extend count, and the consistent/detach positions (clean only).
- Fields that are zero in all 8 samples (so the value check says nothing about the offset): every BKINFO, rgbReservedSignSLV, cpgUpgrade*, shrink/trim, repair, scrub, ECC, bad checksum, incremental reseed, page patch, reattach, dbscan, revert, RBS signature, and the PreRedo fields. Their offsets come from the source struct and, where listed, the Dump accesses. They are `SRC` (or `BIN-OK` only as an access offset), not sample-proven.

### 2.3 Page-size encoding (the cbPageSize field)

- `le_cbPageSize` (0xEC): 0 = 4096 (legacy), otherwise the page size. Valid values accepted by the reader: 2048, 4096, 8192, 16384, 32768 (`FValidCbPage` in fileu.cxx:23-31 and the binary's check at decomp lines 277-282 accept {4096, 0x4000, 0x8000, 0x800, 0x2000} plus 0 mapped to 4096).
- 2048 pages: the sample build for 2048 failed with `EsentInvalidParameterException` on `JET_paramDatabasePageSize` (sample/out/p2048/build_error.txt), and fileu.cxx:~140 notes 2KB pages were removed after Win 8.1. The reader still tries 2048 for old files. No 2048 sample was produced (NOT verified).

### 2.4 CHECKPOINT (tst.chk) and CHECKPOINT_FIXED

File: `tst.chk` = 8192 bytes on all 8 samples = two 4096-byte shadowed copies (`cbCheckpoint` = 4096, log.hxx:131). Copy 1 at offset 0, copy 2 at offset 4096; both written by `ErrUtilWriteShadowedHeaderInternal` with ibPageSize = -1 (no page-size field). Read with `ErrUtilReadShadowedHeader(..., sizeof(CHECKPOINT)=4096, -1, urhfNoAutoDetectPageSize)` (log.cxx:2553-2575, fileu.cxx:1118). Size of each checkpoint copy = 4096 bytes (`C_ASSERT(679 == offsetof(CHECKPOINT, rgbAttach))`, log.hxx:~300).

CHECKPOINT_FIXED (log.hxx:234-268):

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x000 | 4 | u32 LE | le_ulChecksum | Old-format checksum over the 4096-byte copy (section 3.1, pagetype 23) | log.hxx:234-238; SAMPLE 16/16 copies verified |
| 0x004 | 8 | LE_LGPOS | le_lgposLastFullBackupCheckpoint | Checkpoint of the last full backup. Zero in samples | log.hxx:236 (SRC) |
| 0x00C | 8 | LE_LGPOS | le_lgposCheckpoint | Checkpoint position: redo starts here. Dirty sample: (0x1,1,0); clean: (0x14,0x21,0) on p4096 | log.hxx:237-239; SAMPLE (internal consistency only; no mh for chk) |
| 0x014 | 28 | SIGNATURE | signLog | Log signature. Equals the DB header signLog in all 8 samples | log.hxx:241-243; SAMPLE (checked: equal to DB signLog 8/8) |
| 0x030 | 567 | DBMS_PARAM | dbms_param | Engine parameters copy (size inferred from the next field offset, 615 - 48; DBMS_PARAM not decoded) | log.hxx:245-247 (SRC); size UNKNOWN beyond offset arithmetic |
| 0x267 (615) | 8 | LE_LGPOS | le_lgposFullBackup | Position of last full backup checkpoint. Zero in samples | log.hxx:249-250 (SRC) |
| 0x26F (623) | 8 | LOGTIME | logtimeFullBackup | Time of full backup. Zero | log.hxx:251 (SRC) |
| 0x277 (631) | 8 | LE_LGPOS | le_lgposIncBackup | Position of last incremental backup. Zero | log.hxx:252 (SRC) |
| 0x27F (639) | 8 | LOGTIME | logtimeIncBackup | Time of incremental backup. Zero | log.hxx:253 (SRC) |
| 0x287 (647) | 1 | BYTE | fVersion | bit0 `fCheckpointAttachInfoPresent` (0x1): the attach list at 679 was written. Clear in clean-shutdown copies (0 on clean samples, 1 on dirty samples) | log.hxx:254, 291; log.cxx:2685-2686 (cleared on clean termination), log.cxx:3123-3124 (set after LGLoadAttachmentsFromFMP); SAMPLE |
| 0x288 (648) | 8 | LE_LGPOS | le_lgposDbConsistency | Last lgpos at which all databases were consistent. Equals le_lgposCheckpoint in all samples | log.hxx:256; SAMPLE |
| 0x290 (656) | 11 | BYTE[11] | rgbReserved1 | Reserved | log.hxx:258 |
| 0x29B (667) | 4 | u32 LE | le_filetype | = JET_filetypeCheckpoint (4). All 8 samples = 4 | log.hxx:261-262 (C_ASSERT 667); SAMPLE |
| 0x29F (671) | 8 | BYTE[8] | rgbReserved2 | Reserved | log.hxx:264 |
| 0x2A7 (679) | 2048 | ATTACHINFO[] | rgbAttach | Attachment list (section 2.5). Terminated by a zero DBID byte | log.hxx:277-283; log.cxx:3123 |
| 0x2A7+2048 (2727) | 1369 | BYTE[] | rgbPadding | Zero padding to 4096 | log.hxx:284 |

The checkpoint `rgbAttach` list was empty in all 8 samples (first byte 0). The dirty copies have fVersion=1 but still an empty list. The inclusion rule in `LGLoadAttachmentsFromFMP` (log.cxx:2276-2310) explains it: a database is written only when the checkpoint being written is after its attach (`CmpLgpos(lgposNext, LgposAttach) > 0`) and it was not detached before that point. In the samples lgposCheckpoint (e.g. (0x1,1,0)) is before lgposAttach (0x1,1,0x268), and on clean files lgposCheckpoint is after lgposDetach. So the checkpoint list is empty by design in these samples (SAMPLE: explained by the rule, not by a bug).

### 2.5 ATTACHINFO (attachment list entry, used in tst.chk rgbAttach and in LGFILEHDR.rgbAttach)

Fixed part: 64 bytes (`sizeof(ATTACHINFO)`, packed; log.hxx:86-115, approximate). Entry size = 64 + cbNames. The list ends at the first entry whose first byte (DBID) is 0 (logdump.cxx:920). The list has at most `cbAttach` = 2048 bytes (log.hxx:~137).

| Offset in entry | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| +0 | 1 | BYTE (DBID) | m_dbid | Database id 1..6 (dbidMax = 7, daeconst.hxx:241-243). 0 = end of list | log.hxx:88; daeconst.hxx:241-243; logdump.cxx:920 |
| +1 | 1 | BYTE | m_fATCHINFOFlags | 0x20 `fATCHINFOUnicodeNames` (names are UTF-16LE), 0x40 `fATCHINFOSparseEnabledFile`. Sample: 0x20 | log.hxx:82-83; SAMPLE |
| +2 | 2 | u16 LE | mle_cbNames | Byte length of szNames, **including the NUL terminator**. Sample: 80 for a 39-char path | log.hxx:89; SAMPLE (decoded: `N:\refs\esent\sample\out\p4096\test.edb` + NUL = 80 bytes) |
| +4 | 8 | u64 LE (DBTIME) | mle_dbtime | Database dbtime at the time of the record (DbtimeLast). Differs from the header dbtime (header is stale in dirty files) | log.hxx:90; log.cxx:2320; SAMPLE (log header 47734 vs 1779 etc.; not compared to mh) |
| +12 | 4 | u32 LE | mle_objidLast | Last objid at the time of the record. Sample: 14 | log.hxx:91; SAMPLE |
| +16 | 4 | i32 LE (CPG) | mle_cpgDatabaseSizeMax | Database size limit in pages (0 = default) | log.hxx:92 |
| +20 | 8 | LE_LGPOS | le_lgposAttach | Attach position of the database. Sample (0x1,1,0x268) = header lgposAttach | log.hxx:94; SAMPLE (matches DB header lgposAttach in 16/16 log headers checked) |
| +28 | 8 | LE_LGPOS | le_lgposConsistent | Consistent position (0 in samples) | log.hxx:95; SAMPLE |
| +36 | 28 | SIGNATURE | signDb | Database signature. Sample: equals DB header signDb (16/16) | log.hxx:96; SAMPLE |
| +64 | cbNames | UTF-16LE (if flag 0x20) | szNames | Full database path, NUL-terminated. Sample: `N:\refs\esent\sample\out\p4096\test.edb` | log.hxx:97; SAMPLE (decoded) |

SAMPLE: `tst.log` (current log header, offset 671) and `tst00002.log` contain one entry (dbid 1) for every sample database, with lgposAttach and signDb equal to the DB header. `tst00001.log` has none. The checkpoint `tst.chk` has none (rule above). Verified in `dbheader_verify.py` (`verify_log_attach`).

## 3. Constants, flags, enums

### 3.1 Checksum constants

| Value | Name | Meaning | Evidence |
|---|---|---|---|
| 0x89ABCDEF | ulDAEMagic / checksum seed | Header magic and XOR seed of the old-format header checksum | daedef.hxx:2316; checksum.cxx:165-200 (`0x89abcdef ^ pdw[0]`) and 204-230 (qword variant `^ 0x89abcdef`); BIN-OK symbol ChecksumOldFormat64Bit @ 0x18030EF10 (seed constant not re-decoded) |
| 23 | PAGETYPE databaseHeader | Pagetype used for DB and checkpoint headers: 32-bit checksum only, no pgno | checksumu.hxx:44-48; BIN-OK ErrUtilReadSpecificShadowedHeader @ 0x1800251EC passes 23 |
| 19 | PAGETYPE databasePage | Normal pages (long 64-bit checksum); not used for headers | checksumu.hxx:46 |

### 3.2 dbstate (le_dbstate at 0x34)

| Value | Name (JET_dbstate*) | Meaning for a reader | Evidence |
|---|---|---|---|
| 1 | JustCreated | Created, never attached/detached. Header has no consistency info | jethdr.w:5406; daedef.hxx:3086-3092 (assert chain) |
| 2 | DirtyShutdown | Not cleanly closed: logs from lgenMinRequired..lgenMaxRequired must be replayed | jethdr.w:5407; SAMPLE (dirty copies) |
| 3 | CleanShutdown | Cleanly closed. lgen fields are 0 on samples | jethdr.w:5408; SAMPLE (clean copies) |
| 4 | BeingConverted | Upgrade in progress | jethdr.w:5409; daedef.hxx:3100-3101 |
| 5 | ForceDetach | Force detach. Logs/state not clean | jethdr.w:5411 |
| 6 | IncrementalReseedInProgress | Incremental reseed (page patching). Do not treat as normal | jethdr.w:5415; daedef.hxx:3103-3105 |
| 7 | DirtyAndPatchedShutdown | Dirty with page patches; needs extensive multi-log recovery | jethdr.w:5416; daedef.hxx:3107-3110 |
| 8 | RevertInProgress | Revert from revert snapshots in progress | jethdr.w:5419; daedef.hxx:3114-3118 |

0 is not defined in jethdr.w. SetDbstate @ 0x1800F8D9C (BIN-OK): when `dbstate != 2` (not DirtyShutdown) it zeroes le_lGenPreRedoMinConsistent and le_lGenPreRedoMinRequired (decomp `this+170/171`); `lGenMin` is stored to le_lGenMinRequired and le_lGenMinConsistent; `lGenMax` to le_lGenMaxRequired and le_lGenMaxCommitted; logtimeGenMaxRequired is copied only when the desired format is at least efv 9260 (0x242C), otherwise zeroed (decomp `this+84`).

### 3.3 Filetype (le_filetype at 0x29B; also at checkpoint 0x29B and log header)

| Value | Name | Evidence |
|---|---|---|
| 0 | JET_filetypeUnknown (old headers before the field was written) | jethdr.w:5427; dbdump.cxx:705 accepts 0 as "old format" |
| 1 | JET_filetypeDatabase | jethdr.w:5428; io.cxx:4434 (attach requires 1) |
| 2 | JET_filetypeStreamingFile | jethdr.w:5430 |
| 3 | JET_filetypeLog | jethdr.w:5432 |
| 4 | JET_filetypeCheckpoint | jethdr.w:5433; checkpoint sample 4/4 |
| 5 | JET_filetypeTempDatabase | jethdr.w:5434; binary accepts 5 where 1 is expected (4.4) |
| 6 | JET_filetypeFTL | jethdr.w:5436 |
| 7 | JET_filetypeFlushMap | jethdr.w:5438 |
| 8-11 | CachedFile, CachingFile, Snapshot, RBSRevertCheckpoint | jethdr.w:5440-5443 |
| 12 | JET_filetypeMax | jethdr.w:5444 |

### 3.4 Attribute and flags

| Name | Value | Where | Evidence |
|---|---|---|---|
| attribDb | 0 | le_attrib (0x0C) | daedef.hxx:2762 |
| fDbShadowingDisabled | 0x01 | m_rgbDbFlags[0] (0xD0) | daedef.hxx:2767 |
| fDbUpgradeDb | 0x02 | m_rgbDbFlags[0] | daedef.hxx:2768 |
| fDbBuildEsentAttached / fDbBuildEseAttached / fDbBuildPrivate / fDbExternalExtentCacheBuildOption | 0x01 / 0x02 / 0x04 / 0x08 | m_rgbDbFlags[3] | daedef.hxx:2774-2777 |
| fCheckpointAttachInfoPresent | 0x1 | checkpoint fVersion (0x287) | log.hxx:291 |
| fATCHINFOUnicodeNames | 0x20 | ATTACHINFO flags | log.hxx:82 |
| fATCHINFOSparseEnabledFile | 0x40 | ATTACHINFO flags | log.hxx:83 |
| dbidUserLeast / dbidMax | 1 / 7 | DBIDs 1..6 | daeconst.hxx:241, 243 |

### 3.5 Format versions (engine table)

Source table: `ref/ese-src/dev/ese/src/ese/sysver.cxx:20-100` (`g_rgfmtversEngine`), rows `{EFV, {DB major, DB update major, DB update minor}, {LOG major, LOG update major, LOG update minor}, {FM major, FM update major, FM update minor}}`.

- Source max row: `JET_efvOptionallyUniqueIndices /* 9600 */ { 1568,290,600 }, { 8,130,280 }, { 3,0,0 }` (sysver.cxx:99).
- Binary max (BIN-OK, bytes at `g_fmtversEngineMax` = 0x1803FF9C0, 40 bytes): EFV = 9620 (0x2594), DB = {1568, 300, 620}, LOG = {8, 130, 280}, FM = {3, 0, 0}.
- The oldest row used in the table is `JET_efvExtHdrRootFieldAutoIncStorageStagedToDebug` / `Windows10Rtm /* 8020 */ { 1568,20,0 }` (sysver.cxx:33-35). Rows before 8020 are commented out or marked historic (sysver.cxx:20-33).
- Other "0x620" constants: `ulDAEVersionESE97 = 0x620`, `ulDAEUpdateMajorESE97 = 2`; `ulDAEVersionNewLVChunk = 0x620`, `ulDAEUpdateMajorNewLVChunk = 0x11` (17) (daedef.hxx:2526-2530). Older engines: `ulDAEVersion200 = 1`, `ulDAEVersion400 = 0x400`, `ulDAEVersion500 = 0x500`, `ulDAEVersion550 = 0x550` (daedef.hxx:2521-2524).
- Log header versions are not covered here.

## 4. Algorithms

### 4.1 Old-format header checksum (all DB and checkpoint headers)

```
// buf = the whole header copy: cbPage bytes for DBFILEHDR, 4096 bytes for CHECKPOINT.
// Checksum is stored in the first dword (LE); pgno is NOT included (pagetype 23).
function OldChecksum(buf):
    x = 0x89ABCDEF
    for i = 4; i + 4 <= len(buf); i += 4:        // skip dword 0 (it is the stored value)
        x ^= LE32(buf, i)
    return x                                      // 32-bit
valid(copy) = LE32(copy, 0) == OldChecksum(copy)
```
Evidence: checksum.cxx:165-200 (ChecksumOldFormatSlowly: `dwChecksum = 0x89abcdef ^ pdw[0]`, then XOR of all dwords including pdw[0] again, which cancels) and checksumu.cxx:334 (`ComputePageChecksum` returns `ChecksumOldFormat(pv, cb)` for pagetype 23; `ChecksumFromPage` reads dword 0). The 64-bit variant (checksum.cxx:204-230) folds the qwords to the same value. SAMPLE: 16/16 DB copies and 16/16 checkpoint copies match (primary and shadow). `JET_paramDisableBlockVerification` skips the check in the engine; a reader should not.

### 4.2 Locating the header copies and the page size (ErrUtilReadShadowedHeader, auto-detect)

Source: `ErrUtilReadSpecificShadowedHeader` (fileu.cxx:114-420); binary `ErrUtilReadSpecificShadowedHeader @ 0x1800251EC` (decomp shows the same loop, `cbPageMin = max(sectorSize, 2048)` at line 146-147, `cbPageMax = 32768` (`g_cbPageMax`)).

```
// File reads: primary = bytes [0, cb), secondary = bytes [cb, 2*cb)
cbMin = max(sectorSize, 2048); cbMax = 32768          // (fixed = cbHeader for CHECKPOINT: cbMin = cbMax = 4096)
for cb in {cbMin, 2*cbMin, ..., cbMax}:              // 2048, 4096, 8192, 16384, 32768
    primaryOK[cb]   = valid(bytes[0,cb))   and  pageSizeField(bytes[0,cb)) == cb
    secondaryOK[cb] = valid(bytes[cb,2cb)) and  pageSizeField(bytes[cb,2cb)) == cb
    where pageSizeField(x) = LE32(x, 0xEC) with 0 -> 4096     // ibPageSize = offsetof(le_cbPageSize)
// For checkpoints (ibPageSize = -1): no pageSizeField test; cb is fixed to 4096.
// Election:
if primaryOK && secondaryOK && (bytes differ):  use primary, status = SecondaryBad
elif primaryOK && !secondaryOK:                 use primary, status = SecondaryBad
elif !primaryOK && secondaryOK:                 use secondary, status = PrimaryBad
elif both OK and identical:                     use primary, status = OK
else:                                           error JET_errReadVerifyFailure (-1018)
```
Notes:
- The page size is therefore found from the header itself, the first candidate whose checksum over `cb` bytes and whose cbPageSize field both agree. Because the checksum covers `cb` bytes, a wrong candidate almost never passes.
- The engine reads `2*cb` bytes at offset 0 (capped by file size). Only one candidate can pass the page-size field test, so no tie-break is needed in practice.
- The shadow copy is at offset `cb`, which is also `pgno 0` (page.md section 4.1: pgno -1 = offset 0, pgno 0 = offset cbPage).
- Binary: the candidate loop, the `cbPageSize` compare against candidate (`v28 == v13`, decomp lines 277-296) and the election are as above. Source line for the mismatch between copies: fileu.cxx:~330 ("if both headers are valid but don't match then return that the secondary is corrupt").
- Sample check: each of the 8 files gives exactly one candidate (4096, 8192, 16384 or 32768) with both copies valid and identical (`verify` output).
- Checkpoint errors: `JET_errCheckpointCorrupt` (-533) if both copies bad (log.cxx:2570-2580); `JET_errCheckpointFileNotFound` when the file is missing.

### 4.3 Version and attach checks (reader must enforce)

Let `F` = header fields (`ulVersion`, `ulDaeUpdateMajor`, `ulDaeUpdateMinor`), `E` = engine max = (1568, 300, 620) (binary; source 1568.290.600).

1. Magic: `le_ulMagic == 0x89ABCDEF`, else `JET_errInvalidDatabaseVersion` (-1209) (db.cxx:2719-2721; io.cxx:4439-4441).
2. Too new: fail if `F.ulVersion > E.ulVersion`, or `F.ulVersion == E.ulVersion && F.ulDaeUpdateMajor > E.ulDaeUpdateMajor`. Binary: `if (v8 > 0x620 || v8 == 1568 && *v11 > 0x12C)` (ErrDBICheckVersions @ 0x1800F6660, decomp line 27). Source: db.cxx:645-655 (same rule, source max 290). `F.ulDaeUpdateMinor` is **not** compared: "a too high le_ulDaeUpdateMinor is ok, as these are forward compatible changes" (db.cxx:653).
3. Too old: `F.ulVersion < 0x620` is rejected with `JET_errInvalidDatabaseVersion` (db.cxx:2730-2739; io.cxx:4443-4455), except the legacy versions: ulVersion 1 -> `JET_errDatabase200Format` (-1210), 0x400 -> `JET_errDatabase400Format` (-1211), 0x500 (with the 500 magic) -> `JET_errDatabase500Format` (-1212) (db.cxx:150-170, 2695-2703). Any other failure with magic mismatch -> `JET_errDatabaseCorrupted` (-1206).
4. Large-page LV chunk rule: if `cbPage > 0x2000` and `F.ulVersion == 1568` and `F.ulDaeUpdateMajor < 17` the file is rejected with `JET_errInvalidDatabaseVersion` (db.cxx:226-230; io.cxx:4455). Binary FDBIsLVChunkSizeCompatible @ 0x18014EEA8: `return a2 != 1568 || a1 <= 0x2000 || a3 >= 0x11`. BIN-OK.
5. Page size: `le_cbPageSize == 0` requires cbPage == 4096; nonzero must equal cbPage, else `JET_errPageSizeMismatch` (-1213) (db.cxx:2744-2749).
6. Filetype: must be 1 (`io.cxx:4434` -> `JET_errDatabaseCorrupted`). In the binary's shadow reader, if the caller's expected filetype is nonzero and differs from `le_filetype` (accepting 5 when 1 is expected), the reader returns `JET_errFileInvalidType` (-1812) (decomp of ErrUtilReadSpecificShadowedHeader near 0x180025433; see 7 for the source comparison).
7. Dirty attach needs recovery; do not treat a dirty file as a consistent snapshot. The attach path for `dbstate != CleanShutdown` (io.cxx, db.cxx:2700+) goes to recovery. A reader should use the log generations (section 4.5).

ErrDBICheckVersions also applies `JET_paramEngineFormatVersion` limits (too high for the caller's desired version, db.cxx:665-690). Those depend on engine parameters and are not reader rules.

Format-version matching in the engine: `ErrDBFindHighestMatchingDbMajors` (sysver.cxx:218-248) requires the file's (ulVersion, ulDaeUpdateMajor) to equal a table row, but it is called from `ErrDBGetDesiredVersion` (db.cxx:596-606) and `FMP::ErrDBFormatFeatureEnabled` (fmp.cxx:702) and was NOT applied in the measured read-only attach (1568.220, which has no row, attaches, see 4.3a); the call path from the attach was not traced. `EfvBeBestMapping` (sysver.cxx:380-470) is used for EFV selection and is not needed by a reader. Rows exist from 1568.20.0 (8020) to 1568.290.600 (source, 9600). Binary: 9620 = 1568.300.620.

#### 4.3a Measured acceptance rule (the rule the reader implements)

Method (review\Gen2 `patchver` + `dump`): a clean 4 KiB database written by the engine had both header copies patched (ulVersion, ulDaeUpdateMajor; old XOR checksum recomputed) and was attached read-only with `JetAttachDatabase(JET_bitDbReadOnly)` with recovery off, then every table was read. Results (engine, this binary):

| ulVersion.ulDaeUpdateMajor | page size | engine result |
|---|---|---|
| 1568.0, .1, .2, .19, .20, .220, .300 | 4096 | attached; full dump byte-identical to the unpatched file |
| 1568.301, 1568.400 | 4096 | `JET_errInvalidDatabaseVersion` (-1209) |
| 1567.x (major 1567), 1569.0 | 4096 | -1209 |
| 1568.17 | 16384 | attached |
| 1568.16 | 16384 | -1209 (item 4 above) |

Reader rule: `ulVersion == 1568 && ulDaeUpdateMajor <= 300`, else `EseUnsupportedException`; large pages additionally need `ulDaeUpdateMajor >= 17`. Regression cases: `sample\out\review_ver_*` (accepted files carry engine expected.json; refused files carry `engine_result.txt` and `regress.json` with `expectError`). Earlier text that implied a lower bound by table row (and the delta9620.md statement "accept if major < 1568") was wrong: db.cxx:2730 rejects every `ulVersion` below 0x620.

### 4.4 Binary-only filetype check (shadow reader)

In `ErrUtilReadSpecificShadowedHeader @ 0x1800251EC`, for each candidate copy that passes the checksum: `if (expected != 0) { if (LE32(copy,667) != expected && !(LE32(copy,667) == 5 && expected == 1) && !DisableBlockVerification) -> copy rejected, error -1812 }`. In the decompiled code `expected` is the DWORD at +16 of the caller's reader structure (`v24 = *((DWORD*)v8 + 4)`, decomp line ~249, with `v8 = a2`). INFERRED: the source `DB_HEADER_READER` (inc/_osu/fileu.hxx:27-38) has no DWORD at +16 (its +16 is `pbHeader`), and the binary's `pbHeader` is at +24 (decomp `*(v8+3)`), so the binary's struct carries one extra DWORD that the source lacks. Its meaning as an expected filetype is inferred from the comparison; the callers that set it were not traced. The source `ErrUtilReadSpecificShadowedHeader` (fileu.cxx:114-420) has no such check. The source does have a set-based check in `dbdump.cxx:705-711`: accepts filetype 0, 1, 2 and 5, otherwise `JET_errFileInvalidType`. Reader rule: a copy whose filetype is not the one you expect (1 for databases, 4 for checkpoints) is not a usable header for that file kind.

### 4.5 Using the header for dirty recovery (what the state fields mean)

- Attach/redo needs the logs in the interval `[le_lGenMinRequired, le_lGenMaxRequired]`. The checkpoint position used by redo is `CHECKPOINT.le_lgposCheckpoint` (not the DB header) (SAMPLE: dirty checkpoint gen 1, header lGenMin 1).
- `le_lGenMinConsistent` (0x280): the generation needed to reach a clean state (the flush map may need more than lGenMinRequired). `le_lGenMaxCommitted` (0x1A0): last generation with active records for this DB (daedef.hxx:2912-2914). `le_lGenMaxRequired` (0x12C): highest generation that must be replayed; `logtimeGenMaxRequired` gives its creation time.
- `le_lGenPreRedoMin*` (0x2A8/0x2AC): saved when redo starts; 0 when not overridden.
- `le_lGenRecovering` (0x218): generation being redone (0 when not recovering).
- `le_lgposConsistent` and `logtimeConsistent` are null in a dirty file (sample: zero) and the last consistent point of a clean file (sample: clean = (0x14,0x1D,0xBF) = detach point).

## 5. C# notes

Read with `BinaryPrimitives` on a `ReadOnlySpan<byte>` (no `StructLayout` needed; several fields are unaligned and the struct is large). Suggested helpers:

```csharp
// Offsets from section 2.1. All integers little-endian.
static uint U32(ReadOnlySpan<byte> h, int o) => BinaryPrimitives.ReadUInt32LittleEndian(h[o..]);
static int  I32(ReadOnlySpan<byte> h, int o) => BinaryPrimitives.ReadInt32LittleEndian(h[o..]);
static ulong U64(ReadOnlySpan<byte> h, int o) => BinaryPrimitives.ReadUInt64LittleEndian(h[o..]);

readonly record struct LgPos(ushort Ib, ushort Isec, int Gen)
{
    public static LgPos Read(ReadOnlySpan<byte> h, int o) =>
        new(BinaryPrimitives.ReadUInt16LittleEndian(h[o..]),
            BinaryPrimitives.ReadUInt16LittleEndian(h[(o + 2)..]),
            I32(h, o + 4));
}

static uint OldChecksum(ReadOnlySpan<byte> page)
{
    uint x = 0x89ABCDEF;
    for (int i = 4; i + 4 <= page.Length; i += 4) x ^= U32(page, i);
    return x;
}

// DateTime from LOGTIME (8 bytes); month is 1-based; null when all zero.
static DateTime? LogTime(ReadOnlySpan<byte> b, int o)
{
    if (b.Slice(o, 8).IndexOfAnyExcept((byte)0) < 0) return null;
    int ms = ((b[o + 6] >> 1) & 0x7F) | (((b[o + 7] >> 1) & 0x7) << 7);
    bool utc = (b[o + 6] & 1) != 0;
    var dt = new DateTime(b[o + 5] + 1900, b[o + 4], b[o + 3], b[o + 2], b[o + 1], b[o + 0]).AddMilliseconds(ms);
    return utc ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt;
}
```

Parsing order: read the first 4096 bytes; try candidate sizes per 4.2; then parse fields from the chosen primary copy (or secondary). Verify with `OldChecksum` over the full `cbPage` bytes. Read `tst.chk` as two 4096-byte copies.

## 6. Reader-relevant vs ignorable

Reader-relevant: magic, ulVersion/ulDaeUpdateMajor, le_attrib (must be 0), le_filetype, cbPageSize, checksum, dbstate, signDb, signLog, lgposAttach/Detach/Consistent, le_dbid (for attach-list matching), lGenMinRequired/MaxRequired/MaxCommitted/MinConsistent, lGenRecovering, lGenPreRedo*, logtimeGenMaxRequired, objidLast (only if you rebuild catalogs), signDbHdrFlush (matching against log headers), le_lgposLastResize, shadow status, checkpoint lgposCheckpoint/lgposDbConsistency/signLog/fVersion/rgbAttach.

Ignorable for a read-only driver: all BKINFO and backup fields, cpgUpgrade*, ECC/bad-checksum counters and times, incremental reseed and page patch counters, shrink/trim/extend counters (except that extend/shrink affect file length, not parsing), revert fields, rgbReserved*, RBS signature, OS version fields (unless you need NLS/sort compatibility), le_efvMaxBinAttachDiagnostic, le_qwSortVersion (deprecated), dbms_param of the checkpoint, the scrub/repair fields.

## 7. Binary vs source (9620 vs 9600) and open differences

- Field set: the binary `DBFILEHDR::Dump` (`0x18027186C`) prints the same 90 names as source `DBFILEHDR::Dump` (daedef.hxx:3477-3600); the two lists were diffed and match (the one apparent mismatch was a regex artefact on `le_cpgUpgrade55Format`). `logtimeGenMaxRequired` is printed by neither. The binary `SetDbstate` (`0x1800F8D9C`) still writes it at 0x2A0 (BIN-OK), and the esentutl printer (dbdump.cxx, `Gen. Max. Req. Creation Time`) prints it (SAMPLE). **No field name exists in the binary Dump that the source Dump lacks.** Print order differs in places (e.g. `le_lgposLastResize`); cosmetic. Not checked: whether the binary's `ErrDUMPHeaderStandard` (esentutl) prints the same set as dbdump.cxx.
- Struct size: the binary's Dump reads up to offset 744 (DWORD = `le_lgposCommitBeforeRevert.lGeneration`), so the struct extends to 748 as in the source. No `748`/`0x2EC` constant was found in the cached decompilations. Size is SRC (C_ASSERT) plus this offset evidence.
- Engine max: binary 1568.300.620 / EFV 9620 (source 1568.290.600 / 9600). The binary's ErrDBICheckVersions compares against 0x620 / 300 (BIN-OK). Newer minor 620 is forward-compatible and not checked.
- Shadow reader: binary adds a filetype check returning -1812 (section 4.4). Source has no such check in the read routine (it is in dbdump.cxx). Reader rule either way: check filetype.
- Page-size constants: binary shadow reader accepts {4096, 0x2000, 0x4000, 0x8000, 0x800} (decomp 277-282), the same as source FValidCbPage. Same.
- Checkpoint `fVersion` bit and attach rule: same in source (log.cxx). Binary not decoded for that function (open).

## 8. Open questions

- Lower bound: RESOLVED (2026-12-07) by experiment, section 4.3a. The read-only attach of the real engine accepts 1568.0 through 1568.300 (including 220, which has no row in the source table, and 2, the ESE97 marker); the table match of `ErrDBFindHighestMatchingDbMajors` was not applied (its callers: db.cxx:596-606, fmp.cxx:702; path not traced). The earlier source-only prediction (-1209 for update majors below 20 and for 220/240) was wrong for read-only attach.
- Dbstate 0 and values > 8 are invalid; their handling in the binary was not checked.
- DBMS_PARAM size and layout (inside CHECKPOINT, 567 bytes inferred from offsets); not decoded.
- Shadowing-disabled (m_rgbDbFlags[0] bit 0) behaviour: the reader would only read the primary; not sample-verified (all samples have it clear).
- The checkpoint attach list has no sample with a non-empty list; its encoding is verified only through the log headers (`tst.log`, `tst00002.log`), which is the same `ATTACHINFO` type.
- 2048-byte pages: no sample (build failed). The reader formulas include 2048; not verified.
- Sample header objidLast (5) and dbtimeDirtied (307-319) in dirty files are older than the log attach records (objidLast 14, dbtime ~1779-47769). The header is only flushed at certain points; a reader should not use it as the current state when logs exist. Behaviour inferred from data, not from code.
- The engine's header write path (ErrUtilWriteShadowedHeaderInternal) writes identical copies in the samples; write-side rules were not traced.
- Not verified in the binary: lower-bound version checks (io.cxx:4441-4455, db.cxx:2730-2739), ErrDBCheckDBHeaderAndTrailer @ 0x1801AB19C, DBISetHeaderAfterAttach @ 0x1800F75D0, esentutl /mh printer ErrDUMPHeaderStandard @ 0x1801ACEE8 (its strings were found, its body was not decoded).

## 8b. Verification status (added 2026-12-07)

Basis: `verify\dbheader_verify.py` (run 2026-12-07: 432 checks passed, 0 failed, over the sample sets incl. dirty and efv).

| Feature | Status | Sample sets / basis |
|---|---|---|
| DBFILEHDR fixed fields used by a reader: page size, dbstate, format versions, filetype (2.1, 2.2, 3.2, 3.3) | SAMPLE-VERIFIED | all sets (dbheader_verify.py) |
| Format version 1568.300.620 (3.5, 4.3) | SAMPLE-VERIFIED (dbheader_verify.py, 8 main and dirty files) | p*, dirty |
| Format versions 1568.200.440 and 1568.20.0 (3.5) | Attach and read verified by the reader (RESULTS.md section 1, 53211 values each); header fields not run through dbheader_verify.py | efvold_*, efv7060/8020 |
| Lower-bound version rule (4.3, 4.3a) | ENGINE-MEASURED (review\Gen2): 1568.0 .. 1568.300 attach; 301+, major 1567 and 1569 refused (-1209) | sample\out\review_ver_* |
| Page-size encoding (2.3) for 4K..32K | SAMPLE-VERIFIED | p4096..p32768 |
| 2048-byte pages | UNKNOWN (engine rejects the size) | none |
| CHECKPOINT (tst.chk) fixed part and empty attach list (2.4) | SAMPLE-VERIFIED | p*, dirty/* |
| Non-empty checkpoint attach list (2.4, 2.5) | UNKNOWN; ATTACHINFO decoded from log headers only | tst.log headers |
| Old-format XOR checksum of DB header copies and checkpoint copies (4.1) | SAMPLE-VERIFIED (dbheader_verify.py old_checksum, line 149: all DB header copies and checkpoint copies pass, 8 files). The page-level XOR checksum is a different function (page.md 4.4) and is UNKNOWN | p4096..p32768, dirty, efv via dbheader_verify.py |
| Primary and secondary (shadow) header copies, page-size detection (4.2) | SAMPLE-VERIFIED: dbheader_verify.py (candidate size valid if primary or secondary copy checksums); fallback after a damaged primary was tested only on scratch copies | p*, dirty, scratch |
| dbstate meanings for dirty recovery (4.5) | SAMPLE-VERIFIED (Clean Shutdown / Dirty Shutdown, mh.txt) | p*/dirty |
| bkinfo, ECC and repair counters, revert fields | UNKNOWN (zero or unused in all samples) | none |
| Binary-vs-source differences for the header (7) | BINARY-CHECKED (delta9620.md 2.2) | esent.dll 10.0.26100 |

## 9. Functions analysed

| Address | Name | Role |
|---|---|---|
| 0x18027186C | DBFILEHDR::Dump | Field list and first-access offsets used for BIN-OK rows (184 offsets) |
| 0x1801D9F84 | DBFILEHDR::DumpLite | Lite dump (strings only checked) |
| 0x1800F8D9C | DBFILEHDR::SetDbstate | Writes dbstate, lGen*, logtimeGenMaxRequired, logtimeGenMaxCreate; BIN-OK offsets 52, 296, 300, 416, 640, 672, 348, 680, 684 |
| 0x1800F6660 | ErrDBICheckVersions | Too-new check: ulVersion 0x620 and ulDaeUpdateMajor 300 (BIN-OK offsets 8 and 232) |
| 0x18014EEA8 | FDBIsLVChunkSizeCompatible | Large-page LV chunk rule (1568, 17) |
| 0x1800251EC | ErrUtilReadSpecificShadowedHeader | Candidate page-size loop, checksum with pagetype 23, cbPageSize compare, filetype check (-1812), election |
| 0x1800EF960 | ErrUtilReadShadowedHeader | Wrapper (symbol only, not decoded) |
| 0x180067E00 | ComputePageChecksum | Called with pagetype 23 for header checksum (BIN-OK call) |
| 0x18030EF10 | ChecksumOldFormat64Bit | Symbol only; algorithm taken from source and confirmed by samples |
| 0x1803FF9C0 | g_fmtversEngineMax | Engine max format bytes (decoded: 9620, 1568.300.620, log 8.130.280, FM 3.0.0) |
| 0x1801AB19C | ErrDBCheckDBHeaderAndTrailer | Symbol only |
| 0x1801AC950 / 0x1801ACEE8 | ErrDUMPHeader / ErrDUMPHeaderStandard | esentutl /mh printer (symbols and strings only) |

## 10. Verification (dbheader_verify.py)

Script: `N:\refs\esent\verify\dbheader_verify.py` (python -I, stdlib only, read-only). It finds the page size per section 4.2 for each `test.edb` (8 files: p4096, p8192, p16384, p32768, clean and dirty), parses the DBFILEHDR with the offsets in section 2.1, and compares 40 mh.txt lines per database (39 `esentutl /mh` label lines printed as in dbdump.cxx:124-270, plus `Last Resize`). Per database it also checks: old-format checksum of the primary and of the shadow; shadow byte-identical to primary; bytes [748, cbPage) zero. Per checkpoint file: size 8192, both copies' checksums, shadow equal to primary, filetype 4, signLog equal to DB signLog. Per sample: the log-header attach entry in `tst.log` and `tst00002.log` (dbid 1; lgposAttach and signDb equal to DB header).

Result: **432 checks passed, 0 failed.** That is 320 mh.txt line comparisons (40 x 8), 32 per-database header checks, 48 checkpoint checks and 32 log-attach checks.

Not verified by samples: 2048-byte pages (no sample); any field that is zero in all 8 samples (offsets only); bkinfo fields; ECC/repair counters; revert fields; the lower-bound version rule; the binary's version table.

Earlier run (superseded by the 432 result above; same checks, fewer counted lines): 424 checks passed, 0 failed. Breakdown by file: all 8 DB files match all mh.txt lines the script compares (including dirty-only lines such as `Log Required: 1-20`, `Log Consistent: 1`, `Gen. Max. Req. Creation Time`, `Last Consistent: (0x0,0,0)`), all 8 checkpoint copies pass the checksum, and all 8 log-header attach entries match.

Not verified by samples: 2048-byte pages (no sample); any field that is zero in all 8 samples (offsets only); checkpoint `le_lgposFullBackup`, DBMS_PARAM and fVersion-based attach encoding beyond the log headers; bkinfo fields; ECC/repair counters; revert fields; the lower-bound version rule.

## 11. Source references

- `ref/ese-src/dev/ese/src/inc/daedef.hxx`: LOGTIME 2209, SIGNATURE 2298, BKINFO 2306, LE_LGPOS 874, DbVersion 2337, version constants 2316-2530, DBFILEHDR 2785-3054 (fields and running offsets in comments), SetDbstate 3076-3245, Dump 3477-3600.
- `ref/ese-src/dev/ese/src/inc/log.hxx`: ATTACHINFO 86-103, CHECKPOINT_FIXED 234-268, CHECKPOINT 277, fCheckpointAttachInfoPresent 291.
- `ref/ese-src/dev/ese/published/inc/jethdr.w`: dbstate 5406-5419, filetype 5427-5444, error codes (-533, -1206, -1209..-1213, -1018/-1019, -1812).
- `ref/ese-src/dev/ese/src/ese/_osu/fileu.cxx`: ErrUtilReadSpecificShadowedHeader 114-420, ErrUtilReadShadowedHeader 583.
- `ref/ese-src/dev/ese/src/ese/_osu/checksumu.cxx`: ComputePageChecksum 270-334, ChecksumPage 459; `src/checksum/checksum.cxx` 165-230 (old-format checksum variants).
- `ref/ese-src/dev/ese/src/ese/db.cxx` 150-170, 226-248, 645-690, 2695-2790; `src/ese/io.cxx` 4430-4460; `src/ese/dbdump.cxx` 65-275, 700-712; `src/ese/_log/log.cxx` 2276-2310, 2553-2600, 2676-2690, 3112-3125; `src/ese/_log/logdump.cxx` 870-930; `src/ese/sysver.cxx` 20-160, 380-470.
