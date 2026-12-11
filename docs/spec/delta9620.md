# Delta: esent.dll 10.0.26100 (engine format 9620) vs public source (format 9600)

Scope: what the binary changed relative to the public source tree (`ref\ese-src\dev\ese`, Aug 2022), so that a
read-only C# driver written from the source does not get surprised. Binary = esent.dll 10.0.26100.1 on disk
(SHA256 B290871C...FD43FDA, same build as the IDA database). Addresses are image VAs (base 0x180000000).
Evidence tags: BIN-OK = binary function checked; SMP = checked against the ground-truth samples; SRC = source only.

> **Corrections (2026-12-07, Phase-1 gap pass):** (1) Section 5 / 4.x itagState rule confirmed as the binary rule; the page.md 4.1 text was aligned to it (no value change). (2) Section 11b verification status added (LID width by format and efv samples now covered).
>
> **Corrections (2026-12-07, review fix pass):** (1) 4.1 reader rule corrected: `major == 1568 && updMajor <= 300` (NOT "major < 1568 or ...": db.cxx:2730 rejects every ulVersion below 0x620) with no lower bound on updMajor; engine-measured (dbheader.md 4.3a, sample\out\review_ver_*). Consistent with dbheader.md.

## 1. Summary

- The engine format version table gained exactly one record: efv 9620 = DB 1568.300.620, log 8.130.280 (unchanged), flush map 3.0.0 (unchanged). The other 42 records match the source (retail build).
- efv 9620 gates one new feature, "shrink priming" (`CShrinkDbPriming`, `ShrinkPrimingStats`, `MSysDatabaseShrinkState`, `CShrinkDbAtAttach`). These classes are absent from the source tree. The feature persists its progress in a new catalog table `MSysDatabaseShrink` (one column `PgnoPrimingDone`). Every other 9620 immediate in the binary is version plumbing or a trace (section 6).
- Attach check (BIN-OK, `ErrDBICheckVersions @ 0x1800F6660`): a DB is rejected only when its major > 1568, or major = 1568 and ulDaeUpdateMajor > 300. The update minor (620) is not compared. The source has the same rule with 290 (`db.cxx:647-652`). A reader must accept DB update major 300 and any update minor.
- Two header fields now hold 9620 (DB header "engine that last attached", log header "engine that wrote"). Informational only.
- Log format: no new log record type (lrtyp domain 0..101 in both; 47 unused in both; all `lrtypIgnored*` slots have the same placeholder size 5). Log version unchanged.
- Page format: header sizes 40/80, itagState split (itagMicFree = itagState & 0xFFF; ctagReserved = max(1, itagState >> 12), no 0x7000 mask), and the page flag set match the source. No new page flag bit is tested by the binary's page dump. Whether shrink priming rewrites ordinary page bytes is UNKNOWN (section 11).
- Samples (4 page sizes, SMP): DB header ulVersion = 1568, ulDaeUpdateMajor = 300, cbPageSize = page size, ulDaeUpdateMinor = 620, le_efvMaxBinAttachDiagnostic = 9620. Log header efv = 9620. The catalog contains no `MSysDatabaseShrink` (no priming run in the samples).

## 2. Structures

### 2.1 FormatVersions table (engine table, not on disk)

Layout (40 bytes, all u32): efv, db major, db updateMajor, db updateMinor, log major, log updateMajor, log updateMinor, fm major, fm updateMajor, fm updateMinor.

- Table: `g_rgfmtversEngine`, 43 records at VA 0x18035DD30 (.rdata); record 0 = efv 7060, record 42 = efv 9620. `g_fmtversEngineDefault` @ 0x1803FF998 and `g_fmtversEngineMax` @ 0x1803FF9C0 (.data copies) both equal record 42 (BIN-OK). Read by `verify\delta9620_table.py`.
- Diff against source (`src\ese\sysver.cxx` lines 27-101 with `published\inc\jethdr.w` values; `verify\delta9620_srcdiff.py`):

| Records | Result |
|---|---|
| 42 records efv 7060 .. 9600 | Identical to the source retail build (efv, db, log, fm). Includes efv 8020 retail variant `{1568,20,0},{8,4,3}`. |
| efv 9620 | Not in source. Binary `{9620, 1568,300,620, 8,130,280, 3,0,0}`. |
| JET_efvWindows10Rtm 8020 | Source has a DEBUG variant `{8,5,11}` and a retail variant `{8,4,3}`. Binary uses the retail one. Not a difference. |
| efv 9440 | Commented out in source (reverted). Absent in binary. |

Order is the same as the source. `PfmtversEngineMax()` (source) = last record = 9620 in the binary.

### 2.2 DBFILEHDR fields (DB header, page 0)

Offsets from the source struct (`src\inc\daedef.hxx` lines 2789-2971, which carry byte-count comments) and checked in the binary and in the samples.

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x08 | 4 | u32 | le_ulVersion | 1568 (DB major) | daedef.hxx:2789 (third field after checksum and magic); `ErrDBICheckVersions @ 0x1800F6660` reads `a4+8`; SMP 4/4 samples = 1568 |
| 0xE8 (232) | 4 | u32 | le_ulDaeUpdateMajor | 300 in 9620 DBs (290 in 9600). Attach rejects a value > 300 when major = 1568. | daedef.hxx:2847 (after "224 bytes" comment: le_dwBuildNumber @224, le_lSPNumber @228, this @232); BIN-OK `ErrDBICheckVersions` reads `a4+232` (decompile `v11 = a4+232`, `> 0x12C`); SMP 4/4 = 300 |
| 0xEC (236) | 4 | u32 | le_cbPageSize | page size (0 = 4 KB legacy) | daedef.hxx:2850; SMP 4/4 = 4096, 8192, 16384, 32768 |
| 0x284 (644) | 4 | u32 | le_ulDaeUpdateMinor | 620 in 9620 DBs (600 in 9600). NOT compared at attach (forwards-compatible). | daedef.hxx:2969 ("644 bytes"); BIN-OK `ErrDBICheckVersions` reads `a4+161*4` into the version but never rejects on it; SMP 4/4 = 620 |
| 0x288 (648) | 4 | u32 | le_efvMaxBinAttachDiagnostic | 9620 in all samples: max engine efv that attached this DB. Informational. | daedef.hxx:2971; BIN-OK `DBISetVersion @ 0x1801AACA4` writes 9620 (`a5[162]`) when value < 9620 and `ErrDBFormatFeatureEnabled_(8940)` passes; SMP 4/4 = 9620; `esentutl /mh` (p4096 mh.txt): "attached by 9620" |

Also seen in the samples: `0x154` holds 0x620 with 20 nearby (the "Created ulVersion: 0x620,20" line of mh.txt). Not analysed further.

### 2.3 LGFILEHDR field (log header)

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x295 (661) | 4 | u32 | le_efvEngineCurrentDiagnostic | 9620: engine efv that wrote the log. Informational. Unaligned field, stored in LGFILEHDR_FIXED; the source layout ends at 667 bytes with le_filetype at 667. | `src\inc\log.hxx:186`; BIN-OK `LOG_STREAM::InitLgfilehdrT @ 0x1800C17A4` stores 9620 at `lgfilehdr+661` (decompile line 55); SMP `tst00001.log` (p4096, p16384) = 9620 |

### 2.4 Shrink priming catalog table (new in binary)

| Item | Value | Evidence |
|---|---|---|
| Table name | `MSysDatabaseShrink` (ASCII string at VA 0x18036AE58) | `MSysDatabaseShrinkState::ErrCreateOrOpenMSysDatabaseShrink @ 0x1801B669C` (`TableDataStoreFactory::ErrOpen_(..., "MSysDatabaseShrink", ...)`); `FSHKDatabaseShrinkStateTable @ 0x180162D1C` (`_stricmp` against this name). Not in source (`grep` of src: no match). |
| Column / binding | One binding `"PgnoPrimingDone"` (string at VA 0x180376F08), type `DataBindingOf<unsigned int>` (u32) | `MSysDatabaseShrinkState::MSysDatabaseShrinkState @ 0x1801B5BE0` |
| Stored value | u32 progress pgno; `CShrinkDbPriming::PgnoPrimingNone` is the "not started" sentinel | `LoadProgressFromDb @ 0x1801BC9B8`, `SaveProgressToDb @ 0x1801BD770` |
| Serialised layout | Bindings are written by `DataSerializer::ErrSaveBindings` / `ErrLoadBindings`; the serialiser was NOT read. The record layout beyond "one u32 binding" is UNKNOWN. Source has `DataSerializer`/`IDataStore` (the decompile names them); layout not compared. |
| Gate | `FMP::FEfvSupported(0x2594)` stored at object +0x0C | ctor @ 0x1801B5BE0 (`FEfvSupported(v4, 0x2594u)`). `ErrCreateOrOpenMSysDatabaseShrink` returns -620 when the flag is 0. |
| In samples | NOT present in the 4 `test.edb` samples | `verify\delta9620_samplechk.py` (ASCII and UTF-16 search) |

It is an ordinary catalog table: a reader that enumerates MSysObjects will see it. Nothing in the samples shows its record layout.

## 3. Constants / flags / enums

| Value | Name | Meaning | Evidence |
|---|---|---|---|
| 9620 (0x2594) | (no JET_efv define in source) | Engine format 9620: shrink priming feature plus version plumbing. Source's newest is `JET_efvOptionallyUniqueIndices` = 9600. | `sysver.cxx:99`; `jethdr.w` has no 9620 define; binary record 42 |
| 1568.300.620 | DB version (major, updMajor, updMinor) | source 1568.290.600 | binary record 42; attach check (section 4.1) |
| 8.130.280 | Log version | unchanged | binary record 42 |
| 3.0.0 | Flush map version | unchanged | binary record 42 |
| 8940 (0x22EC) | JET_efvSetDbVersion | gate for updating le_efvMaxBinAttachDiagnostic (logic unchanged) | `DBISetVersion @ 0x1801AACA4`, `ErrDBICheckVersions` |
| 9560 (0x2558) | JET_efvReservedTags | gates the multi-reserved-tag CPAGE format (`CPAGE::FResvTagFormatEnabled @ 0x1800403E0`). Not 9620. | `cpage.cxx:3393-3399` (source) |
| -1209 / -623 / -620 / -619 | errors | -1209: DB newer than engine (attach); -623: desired version below DB; -620 / -619: efv not in table (`ErrGetDesiredVersion @ 0x1800C1DCC`) | `ErrDBICheckVersions`, `ErrGetDesiredVersion` (BIN-OK) |

## 4. Algorithms

### 4.1 Attach-time version acceptance (what a reader must accept)

Binary, BIN-OK `ErrDBICheckVersions @ 0x1800F6660` (the engine max DbVersion it compares with is the 9620 record, `0x18035E3C4` = {1568, 300, 620}; called from `ErrIsamAttachDatabase @ 0x1800F3090`):

```
ulVersion    = u32 @ 0x08          // le_ulVersion
updMajor     = u32 @ 0xE8          // le_ulDaeUpdateMajor
if ulVersion > 1568  or  (ulVersion == 1568 and updMajor > 300):
    reject: event 332, error -1209                      // DB too new for this engine
// update minor (u32 @ 0x284) is NOT compared here.
// Desired-version check (JET_paramEngineFormatVersion) is engine policy, not a reader rule: error -623.
```

Source (SRC, `src\ese\db.cxx:647-652`): same test against `PfmtversEngineMax()->dbv` (updMajor 290 in 9600). So the only change for a reader is the upper bound on updMajor (290 -> 300). A reader written from the source would reject a 9620 DB whose updMajor is 300. This is the one change a source-based reader would get wrong.

Reader rule to implement:

```
accept if  major == 1568 and updMajor <= 300     // any updMinor, no lower bound on updMajor
```

CORRECTED 2026-12-07: the earlier rule "accept if major < 1568, or ..." was wrong. The attach path also requires the magic to match and `le_ulVersion >= ulDAEVersionESE97` (0x620) (db.cxx:2719-2738; source), so every major below 1568 is rejected; together with the too-new test that leaves exactly 1568. Measured on this binary (read-only attach of header-patched copies, review\Gen2; dbheader.md 4.3a): 1568.0, .1, .2, .19, .20, .220, .300 attach and read identically; 1568.301, 1568.400, 1567.0 and 1569.0 fail with -1209. Regression cases: sample\out\review_ver_*.

### 4.2 Shrink priming (what it does on disk)

1. Attach: `FMP::ErrShrinkDbAtAttach @ 0x1801D6A8C` runs the attach-time shrink (`CShrinkDbAtAttach::ErrShrinkDbAtAttach @ 0x1801BA548`, page moves inside `ErrMoveLastExtent @ 0x1801B67E4`) and can start priming (`FMP::ErrStartShrinkPriming @ 0x1801D6ECC` -> `CShrinkDbPriming::ErrStartShrinkPriming @ 0x1801BB6B4` -> `ExecuteShrinkPriming @ 0x1801BB96C`). The `MSysDatabaseShrinkState` ctor (0x1801B5BE0) is called from `ExecuteShrinkPriming` and from `FMP::ErrShrinkDbAtAttach` (xrefs).
2. Progress: `LoadProgressFromDb` reads `PgnoPrimingDone` from `MSysDatabaseShrink`; `SaveProgressToDb(pgno)` writes it.
3. Reset: `FMP::ResetShrinkPrimingProgressState @ 0x180168E00` clears the saved progress by deleting the `MSysDatabaseShrink` table, only when `FEfvSupported(0x2594)` is true.

What priming writes to ordinary pages (page supercolding: `AddSrcPagesForSupercolding @ 0x1801B6334`, `AddDstPageForSupercolding @ 0x1801B628C`) was NOT analysed. Whether ordinary data/index page bytes change is UNKNOWN.

## 5. Page-level checks (requested item 4)

| Check | Result | Evidence |
|---|---|---|
| (a) itagState split | BIN-OK. No 0x7000 mask. `itagMicFree = itagState & 0x0FFF`; `ctagReserved = max(1, itagState >> 12)`. Source masks `CTAG_RESERVED_MASK = 0x7000` (`cpage.hxx:1007`, 3 bits, bit 15 reserved). | `CPAGE::InitItagState @ 0x1800E5700` (writes this+56 = `a2->itagState & 0xFFF`; this+58 = `max(1, itagState >> 12)`). `CPAGE::SetITagState_ @ 0x18003F950` writes `itagMicFree | (ctagReserved << 12)` when `FResvTagFormatEnabled()` (efv 9560) or bits 12-15 already set. |
| (b) sizeof PGHDR / PGHDR2 | BIN-OK: 40 and 80. Data base offset = header + ib: small page 40, large page 80. | `CPAGE::ErrCheckPage @ 0x180042BD0`: `v21 = 40`, set to 80 on the large branch (lines 213-215). `CPAGE::ResetReservedTag @ 0x1801A91C8` memsets at `base + ib + 80` for large pages and `base + ib + 40` for small pages (the `-40` term when the page flag is set). |
| (c) page flag bits | BIN-OK: no bit beyond the source's set. Bits tested by `CPAGE::DumpHeader @ 0x1801A5920`: 0x10, 0x20, 0x40, 0x100, 0x200, 0x400, 0x800, 0x2000, 0x4000, 0x20000, 0x40000, 0x20040, 0x21, 0x20002. Source flags (`cpage.hxx:676-724`): 0x1 root, 0x2 leaf, 0x4 parent-of-leaf, 0x8 empty, 0x10 repair, 0x20 space tree, 0x40 index, 0x80 long value, 0x100/0x200 obsolete SLV, 0x400 non-unique, 0x800 new record format, 0x2000 new checksum, 0x4000 scrubbed, 0x20000 pre-init, 0x40000 FDP delete. | `DumpHeader` mask list; `ErrCheckPage` pre-init test `(fFlags & 0xFFFC5FFF) != 0x800` (same as page.md). |

Node flag bits 13-15 of the tag word: `DumpTag` masks 0x1FFF/0x7FFF, as in page.md 4.2 (unchanged).

## 6. Every 9620 immediate in .text (and what it does)

Scan: `verify\delta9620_scan.py` (PE file on disk, bytes `94 25 00 00` in .text): 17 hits. The hits in the wil destructor from the first pass are resolved below (they are cold chunks of other functions, not wil code).

| Site | Owner (BIN-OK) | Use |
|---|---|---|
| 0x1800C03AB | ErrSetEngineFormatVersionParameter @ 0x1800C0350 | rejects a requested efv > 9620 (`if (v11 > 0x2594)`) |
| 0x1800C15FE | ErrLGICheckVersionCompatibility @ 0x1800C1478 | default efv when no parameter |
| 0x18032D368, 0x18032D3F4 | ErrLGICheckVersionCompatibility cold chunk (same function) | default efv (`ErrGetDesiredVersion(..., 0x2594)`) |
| 0x1800C1851 | LOG_STREAM::InitLgfilehdrT @ 0x1800C17A4 | writes 9620 into LGFILEHDR +661 |
| 0x1800C1C0C | LOG_STREAM::ErrLGIFormatFeatureEnabled @ 0x1800C1BF0 | trace text only (fast-path log message) |
| 0x1800C1E50 | ErrGetDesiredVersion @ 0x1800C1DCC | table bound (`efv < 0x2594`) |
| 0x1800C2CA4 | ErrDBFormatFeatureEnabled_(efv, DbVersion) @ 0x1800C2C8C | fast-path bound: efv > 9620 goes to the table lookup |
| 0x1800F64AD, 0x1800F65B0 | ErrDBIValidateUserVersions @ 0x1800F63F0 | validates a user-requested efv against 9620 |
| 0x180168E84 | FMP::ResetShrinkPrimingProgressState @ 0x180168E00 | `FEfvSupported(9620)` gate (shrink priming) |
| 0x1801AACDD | DBISetVersion @ 0x1801AACA4 | writes 9620 into DBFILEHDR +0x288 |
| 0x1801ACFB7 | ErrDUMPHeaderStandard @ 0x1801ACEE8 | dump text (efv) |
| 0x1801B5C00 | MSysDatabaseShrinkState ctor @ 0x1801B5BE0 | `FEfvSupported(9620)` gate (shrink priming) |
| 0x1801E3156 | ErrGetEngineFormatVersionParameter @ 0x1801E30D0 | returns 9620 for the default/max efv |
| 0x18029B846 | EDBGVersion @ 0x18029B7A0 | debugger extension text |
| 0x18032D369, 0x18032DB37, 0x18032DBD7 | cold chunks: 0x18032D369 is inside ErrLGICheckVersionCompatibility (decompile 18032D368: `v8 = 9620`); 0x18032DB37 and 0x18032DBD7 are inside ErrFMFormatFeatureEnabled @ 0x1800C2EF8 (trace "FM Feature requested EFV %d success ... { %d ... %d.%d.%d == %d.%d.%d }") | trace text and the default-efv path; the FM check itself compares GenVersion `unk_18035E3DC` (no efv 9620 gate) |

Xrefs to the version table (`xrefs` filtered by to_addr, BIN-OK): record 42 (0x18035E3C0) is read by ErrGetDesiredVersion and EfvBeBestMapping (0x1800C1EE0). The max DbVersion (0x18035E3C4) is read by ErrDBFormatFeatureEnabled_, ErrIsamAttachDatabase and ErrDBICheckVersions. The max LogVersion (0x18035E3D0) is read by ErrLGICheckVersionCompatibility, ErrLGIFormatFeatureEnabled and FormatDbvEfvMapping. No gate references 9620 by address other than the ones above.

Other callers of `FMP::FEfvSupported @ 0x1800D91DC` (for example `ErrCATInitMSDeferredPopulateKeys`, `ErrKVPIInitIUpgradeTable`, `ErrLGExtentFreed`, `ErrLGShrinkDatabase`) are not in the 9620 immediate list, so they do not test 9620. Their own efv constants were not read.

## 7. Drift check (requested item 3)

Two passes (raw outputs in `verify\`):

- Class-scope pass (`delta9620_drift.py`, `delta9620_drift_out.txt`): 386 scope tokens from mangled names, 148 not in source. Most are MSVC encoding noise (V/U/P/W prefixes, `std`, `wil`). Real candidates are listed below.
- Function base-name pass (`delta9620_basenames.py`, `delta9620_basenames_out.txt`): 3181 binary names for the on-disk families (CPAGE, NDI, ND, SP, CAT, REC/TAGFIELDS, LV, FMP/flush map, DBFILEHDR/header, LR, checksum, ErrDB, BT), 369 base names not found as identifiers in the source. Artifacts of the filter: `0CFlushMap`, `0TAGFIELDS_ITERATOR`, `0BBTNEWPAGEINFO` (leading digit from `??0` constructors; the classes exist in source), `ETW_*`, `WilApi*`, `LZ4_compress_fast*` (the LZ4 library is in source under a different spelling).

Format-relevant result per family:

| Family | Binary vs source | Reader must care? |
|---|---|---|
| CPAGE::* | All CPAGE methods match source names except `CPAGE::ResetReservedTag @ 0x1801A91C8` (binary-only name; source has `ReplaceReservedTag` and `IAddReservedTag`, cpage.cxx:3332-3373). It rewrites the reserved tag 0 (external header) data in place, with the 40/80 header offsets (section 5). | Same CPAGE layout. Ignore for reading. |
| NDI* / ND* (node access) | Present in source (no unmatched base names). | No change found. |
| ErrSP* (space) | `ErrSPIOpen` and `ErrSPIIGetExt` do not match source identifiers; source has `ErrSPIOpenOwnExt`, `ErrSPIOpenAvailExt`, `ErrSPIGetExtentInfo` and others. Looks like a variant or renamed symbol. | UNKNOWN. Space tree on-disk format not re-checked. |
| ErrCAT* / ErrREC* / ErrLV* / TAGFIELDS | No unmatched base names (TAGFIELDS_ITERATOR is in source at dbutil.cxx:276). | No change found. |
| Flush map (CFlushMap, FMP) | Present in source. Flush map version unchanged (3.0.0). | No change found. |
| BT / BBT (B-tree) | Binary has a second B-tree implementation layer: `BTNew`, `BTLegacy`, `BTImplNew`, `BTImplLegacy` (class-scope check) and `BBT*` functions (`ErrBBTISplitComputeNodeLayout`, `ErrBBTDoSplit`, `ErrBBTISelectSplit`, `BBTMergeExpandingNodesIntoLeaf`, `CopyMergeCandidates`, `CopyDelNodes`, `BBTCalcCbFreeExpected`, `IbPageDataBegin/End` in `BBTBuff`). Skip-list based node staging (`SkipListNode`) and eviction (`ErrBuildEvictList`, `ErrBBTIEvictInternal`). | These are the write-side page builders. They still produce CPAGE pages. Whether a node byte changes was NOT confirmed (UNKNOWN); no read-side function changed. Ignore for reading. |
| Shrink | `CShrinkDbAtAttach`, `CShrinkDbPriming`, `MSysDatabaseShrinkState`, `ErrMakeSuperPage` (name only, UNKNOWN purpose; likely priming). Source has `ErrSHKShrinkDbFromEof` (dbshrink.cxx:860) and `ErrSHKRootPageMove`. | Catalog table `MSysDatabaseShrink` (section 2.4). Page moves are write path. |
| Cache / journal / write-back | `THashedLRUKCache<ICache>`, `CJournalFileWrapper`, `CJournalWrite`, `CClusterSwap`, `CWriteBackReference`, `ErrPrepareWriteBacks`, `WriteBackComplete`, `CBFWriteAccumulator`, `CLatchManager`, `CNftFormatBuffer` (formatting). Not in source. | Runtime I/O and memory structures. No new persisted file type found in samples (the only side files are `.jrs`, `.jfm`, `tst*.log`, `tst.chk`). Ignore. |
| RBS / cleanup | `RBSCleaner` config and `CPageFDPDeleteState` (source has RBS and `PageFDPDelete`) | Ignore for reading. |
| Compression | `CDataCompressor` present in source. Xpress / LZ4 names not individually matched (not flagged by the filter). | No new compression family surfaced. |
| WIL feature flags | `FeatureStateManager`, `EnabledStateManager`, `wil::*` | Runtime only. Ignore. |

Class-level candidates flagged by the first pass and resolved: `VICache*`, `VIFileFilter`, `VIFileSystemFilter`, `VIBlockCacheFactory`, `VCClusterSwap`, `CLatchManager` all belong to the cache/IO layer (above). `UtagJET_INDEXCREATE*`, `UtagJET_TABLECREATE*` and `UJET_LOGINFOMISC*` are MSVC type encodings of structs that exist in source.

## 8. Log record types (requested item 3)

- Source: `src\inc\logapi.hxx:111-275` defines lrtyp 0..101 (`lrtypMax = 102`, `lrtypMaxMax = 128`). Value 47 is not defined in source (`lrtypSLVPageMove...` and `lrtypBackup` surround it).
- Binary: `CbLGFixedSizeOfRec @ 0x1800034B8` (`if (type >= 0x66) return 0; return word_18035AC40[type];`) gives lrtypMax = 102. Tables `word_18035AC40` (fixed size, 102 u16) and `word_1803C87F0` (variable-size part, 102 u16) read by `verify\delta9620_lrtab.py`; output in `verify\delta9620_lrtab_out.txt`.
- Result: no lrtyp in the binary that the source lacks. Value 47 is zero in both. The `lrtypIgnored*` slots (67-75, 82-91) all carry the same placeholder fixed size 5 in the binary, so none was repurposed.
- Fixed sizes example (binary): lrtyp 0 NOP = 1, 1 Init = 568, 2 Term = 18, 49 Init2 = 576, 92 SetDbVersion = 14, 98 ScanCheck2 = 27, 99 ShrinkDB3 = 18, 101 ExtentFreed2 = 19. Compared with `sizeof()` in the source: NOT done (needs compile).
- `SzLrtyp @ 0x180140670` and `LrToSz @ 0x180210D4C` are not decoded (names only).

## 9. C# notes

```csharp
// DB header (page 0). Offsets verified in the binary (ErrDBICheckVersions) and in the 4 page-size samples.
const uint DbMajor = 1568;
uint  LeUlVersion        = ReadU32(hdr, 0x08);    // 1568
uint  LeDaeUpdateMajor   = ReadU32(hdr, 0xE8);    // 300 (9620) / 290 (9600)
uint  LeCbPageSize       = ReadU32(hdr, 0xEC);    // 0 = 4 KB legacy, else page size
uint  LeDaeUpdateMinor   = ReadU32(hdr, 0x284);   // 620 (9620) / 600 (9600); NOT checked at attach
uint  LeEfvMaxAttach     = ReadU32(hdr, 0x288);   // informational (9620)

bool  DbAcceptable(uint major, uint updMajor) =>
    major == DbMajor && updMajor <= 300;   // do not use 290; ignore minor; no lower bound on updMajor
// Log header (LGFILEHDR at file offset 0): le_efvEngineCurrentDiagnostic = ReadU32(log, 0x295), informational.
```

## 10. Reader-relevant vs ignorable

Reader-relevant:
- Attach acceptance: DB update major up to 300, any update minor (section 4.1). The one change a source-based reader would get wrong.
- Tolerate the catalog table `MSysDatabaseShrink` (single u32 column `PgnoPrimingDone`); skip it unless you enumerate all tables.

Ignorable for a read-only driver:
- le_efvMaxBinAttachDiagnostic (0x288) and log le_efvEngineCurrentDiagnostic (0x295): informational.
- BT/BBT write-side builders, cache/journal/write-back layers, latches, RBS cleaner, WIL flags, shrink page moves.
- `CPAGE::ResetReservedTag`: same on-disk layout; write side.

## 11. Open questions (not determined)

- Whether shrink priming (`ExecuteShrinkPriming`, page supercolding) changes the bytes of ordinary data/index pages or any node encoding. Not analysed. Checked only: page header, tag, flag definitions (unchanged).
- On-disk record layout of `MSysDatabaseShrink` (DataSerializer binding format). Not read; no sample contains the table.
- Whether any of the BBT node-layout functions produce a node byte layout different from the source's `ErrBTDelta`/split code. Not confirmed; no reader-side function changed.
- `ErrSPIOpen` / `ErrSPIIGetExt` (binary names with no exact source match): UNKNOWN whether they are renamed or new; space-tree format not re-checked.
- `ErrMakeSuperPage` and `CNftFormatBuffer`: purpose not determined.
- (RESOLVED 2026-12-07) Where the version rule in section 4.1 begins for DBs older than 9600: measured, the real engine rejects every major other than 1568 and accepts update majors 0..300 on a read-only attach (dbheader.md 4.3a).
- Whether the log header's 0x295 value is read by any reader decision in the binary (only the writer was checked).
- No IDA comments, types or renames were written in this pass.

Verification scripts (read-only, `python -I`): `verify\delta9620_pe.py` (PE reader used by the others), `delta9620_table.py`, `delta9620_srcdiff.py`, `delta9620_scan.py`, `delta9620_dbhdr.py`, `delta9620_samplechk.py`, `delta9620_lrtab.py`, `delta9620_drift.py`, `delta9620_basenames.py`.

## 11b. Verification status (added 2026-12-07)

| Feature | Status | Sample sets / basis |
|---|---|---|
| Format 1568.300.620 for 9620 samples (2.2, 4.1) | SAMPLE-VERIFIED (mh.txt; dbheader_verify.py) | p*, edge_*, bigtag_* |
| Attach acceptance of 9400/9620 vs older versions (4.1) | SAMPLE-VERIFIED for 1568.200.440, 1568.20.0, 1568.300.620 (efv*, efvold_*) | efv*, efvold_* |
| Page-level checks of section 5 (flags, checksum, tag layout) | BINARY-CHECKED (delta9620 section 5); sample pages pass the new checksum and the tag rule (verify_page.py, 2026-12-07) | p4096, p8192, p32768, bigtag_p16384, bigtag_p32768, efvold_p4096, efv7060_p8192 |
| itagState split, ctagReserved = max(1, itagState >> 12) (5, 4.2) | BINARY-CHECKED (InitItagState); SAMPLE: effective ctagReserved 1 on every walked page (raw field 0 on 580 pages, page.md 4.2) | p4096, bigtag_p16384, efv7060_p8192 |
| LID32 and LID64 width by format (longvalue.md 8b) | SAMPLE-VERIFIED (efv7060/8020 LID32, efvold/9620 LID64) | efv*, efvold_*, p* |
| Shrink priming catalog table MSysDatabaseShrink (2.4) | BINARY-CHECKED for existence; record layout UNKNOWN | none (no sample holds the table) |
| 9620 log record types (8) | SOURCE-ONLY for the new types; see logrecords.md (Phase 2) | dirty logs |

## 12. Functions analysed

| Address | Name | Role |
|---|---|---|
| 0x18035DD30 | g_rgfmtversEngine (table) | 43 FormatVersions records; record 42 = 9620 |
| 0x1803FF998 / 0x1803FF9C0 | g_fmtversEngineDefault / Max | both = record 9620 |
| 0x1800C1DCC | ErrGetDesiredVersion | efv -> FormatVersions lookup |
| 0x1800C1EE0 | EfvBeBestMapping | DbVersion/LogVersion -> efv mapping (reads record 42) |
| 0x1800C2C8C | ErrDBFormatFeatureEnabled_(efv, DbVersion) | DB feature gate; fast-path bound 9620 |
| 0x1800C3028 | ErrDBFormatFeatureEnabled_(FormatVersions*, DbVersion) | DB feature gate, slow path |
| 0x1800C2EF8 | ErrFMFormatFeatureEnabled | flush-map feature gate (trace mentions 9620) |
| 0x1800C1BF0 | LOG_STREAM::ErrLGIFormatFeatureEnabled | log feature gate |
| 0x1800C1478 | ErrLGICheckVersionCompatibility | log compatibility at attach |
| 0x1800C0350 | ErrSetEngineFormatVersionParameter | rejects efv > 9620 |
| 0x1801E30D0 | ErrGetEngineFormatVersionParameter | default efv parameter |
| 0x1800F63F0 | ErrDBIValidateUserVersions | user version validation |
| 0x1800F6660 | ErrDBICheckVersions | attach-time DB version acceptance (rule in 4.1) |
| 0x1800F3090 | ErrIsamAttachDatabase | calls ErrDBICheckVersions |
| 0x1801AACA4 | DBISetVersion | writes DBFILEHDR le_efvMaxBinAttachDiagnostic = 9620 |
| 0x1800C17A4 | LOG_STREAM::InitLgfilehdrT | writes LGFILEHDR le_efvEngineCurrentDiagnostic = 9620 |
| 0x1800D91DC | FMP::FEfvSupported | efv gate helper |
| 0x180168E00 | FMP::ResetShrinkPrimingProgressState | deletes MSysDatabaseShrink when efv 9620 |
| 0x1801B5BE0 | MSysDatabaseShrinkState ctor | sets efv-9620 flag, PgnoPrimingDone binding |
| 0x1801B669C | MSysDatabaseShrinkState::ErrCreateOrOpenMSysDatabaseShrink | open/create table "MSysDatabaseShrink" |
| 0x1801BC9B8 | MSysDatabaseShrinkState::LoadProgressFromDb | reads PgnoPrimingDone |
| 0x1801BD770 | MSysDatabaseShrinkState::SaveProgressToDb | writes PgnoPrimingDone |
| 0x180162D1C | FSHKDatabaseShrinkStateTable | name test |
| 0x1801D6A8C | FMP::ErrShrinkDbAtAttach | attach-time shrink entry |
| 0x1801D6ECC | FMP::ErrStartShrinkPriming | starts priming |
| 0x1801BA548 | CShrinkDbAtAttach::ErrShrinkDbAtAttach | shrink at attach (new class) |
| 0x1801B67E4 | CShrinkDbAtAttach::ErrMoveLastExtent | extent move (write path) |
| 0x1801BB6B4 | CShrinkDbPriming::ErrStartShrinkPriming | priming start |
| 0x1801BB96C | CShrinkDbPriming::ExecuteShrinkPriming | priming body (not fully analysed) |
| 0x1800E5700 | CPAGE::InitItagState | itagMicFree / ctagReserved, no 0x7000 mask |
| 0x18003F950 | CPAGE::SetITagState_ | writes itagState with ctagReserved << 12 |
| 0x1800403E0 | CPAGE::FResvTagFormatEnabled | gate efv 9560 |
| 0x1801A91C8 | CPAGE::ResetReservedTag | reserved tag 0 data reset; 40/80 offsets |
| 0x180042BD0 | CPAGE::ErrCheckPage | header size 40 / 80 |
| 0x1801A5920 | CPAGE::DumpHeader | page flag names and bits |
| 0x1801ACEE8 | ErrDUMPHeaderStandard | DB header dump |
| 0x18029B7A0 | EDBGVersion | debugger extension, prints 9620 |
| 0x1800034B8 | CbLGFixedSizeOfRec | lrtyp fixed size lookup (max 102) |
| 0x180006420 | CbLGSizeOfRec | lrtyp size |
| 0x180140670 | SzLrtyp | lrtyp names (not decoded) |
| 0x180210D4C | LrToSz | log record printing (not decoded) |
