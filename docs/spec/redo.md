# ESE recovery: replay of dirty-shutdown logs and undo (area `redo`, final specification of 2026-12-08)

Version 3. This text states the rules of the final reader (`N:\refs\esent\reader\src\EseReader`, `Redo\` and `Log\`) as they were proven
by the final regression suite (section 8): the five original dirty samples, one dirty3 set per page size, and 16 engine-written
review cases, each compared with the database the real engine recovered from the same files. Earlier versions of this file
(version 1 `redo_v1_superseded.md`, version 2 of 2026-12-07) were corrected where the review of 2026-12-08 found them wrong; a short change
log is at the end (section 13). Evidence and tools: `reader\RESULTS.md` (section 10 and the "Current status" block at its top),
`review\REVIEW_replay.md`, `reader\SPEC_GAPS.md` (section F).

Purpose: an engineer must be able to implement replay of a dirty database, read-only and in memory, from this file alone, without
reading the engine source or the reader. Where this file cites the source it does so to explain a rule; the reader is the proven
behaviour. What the reader does not do is stated in sections 7.2, 8.6 and 12; those paths fail closed (the reader raises an error,
never a silent wrong answer).

Goal of the replay: the logical content of every tree (rows, indexes, long values, catalog) after replay equals the content of the
database that the engine's own recovery produces. Physical identity (byte layout, free space, space-tree content) is NOT a goal.

## Evidence conventions

- `reader: File.cs:Method` = implemented behaviour, read from the reader.
- `source: file:function (line)` = engine rule, from `N:\refs\esent\ref\ese-src\dev\ese\src` (Aug 2022, format 9600). Line numbers are a
  locator, not a proof.
- `verify: name` = a script in `N:\refs\esent\verify` that checks the claim on the samples.
- `RESULTS` = `reader\RESULTS.md`. `SMP` = measured on the regression suite (section 8).
- Suite: 7 dirty sample sets (`p4096/dirty`, `p4096/dirty2`, `p4096/dirty3`, `p8192/dirty`, `p16384/dirty`, `p32768/dirty`,
  `p32768/dirty3`) and 16 `review_replay_*` cases written by the real engine (random workloads at four page sizes, delete then
  insert of the same key, page reuse, new tables, merges, two databases in one log set). 23 dirty cases in all; every one has a
  sibling `_recovered` copy produced by `esentutl -r`. Clean samples are read without replay.
- Byte offsets are from the start of the log record unless stated. Little-endian.

## 1. Status table (generated from `LogRecordTable.cs`; `EseDump lrtyp` regenerates the same text)

Classes: **Implemented** (the reader applies the record). **Ignored** (the record has no effect on page content or transaction
state that a reader can observe; the reason cites the source). **NotImplemented** (the reader raises `EseUnsupportedLogRecordException`
with the reason; no silent skip). Evidence column: **S** = produced by the engine in the suite and the replayed result matches the
recovered database (counts over the 23 dirty cases in parentheses: records seen / applied / skipped by dbtime); **U** = implemented
from the source, the engine never produced the record in any test workload (unverified code); **-** = not applicable.

| lrtyp | Name | Class | Evidence | Rule (section) |
|---|---|---|---|---|
| 0 | NOP | Ignored | - | padding; the rest of the sector is skipped (2.3) |
| 1, 2, 49, 50 | Init, Term, Init2, Term2 | Implemented | S (49: 23, 50: 18); 1, 2: U | end all sessions: undo every open session, clear session state (2.5, 6.4) |
| 3, 4 | lrtypMS, lrtypEnd | NotImplemented | - | not in the redo switch; refused |
| 5, 8, 53 | Begin, Begin0, BeginDT | Implemented | S (155885 / 23989); 53: U | session level = from + clevels; gated on the first Begin (6.2) |
| 6, 9 | Commit, Commit0 | Implemented | S | level lowered to levelCommitTo (6.3) |
| 7 | Rollback | Implemented | S (167) | levelRollback is a COUNT of levels (6.4) |
| 10 | Refresh | Implemented | U | level 1 once past the first Begin |
| 11, 12 | MacroBegin, MacroCommit | Implemented | S (18741 / 18740) | macro keyed by dbtime; commit applies the buffer (6.6) |
| 13 | MacroAbort | Implemented | U | discards the buffer of the macro with that dbtime (6.6) |
| 14, 15 | CreateDB, AttachDB | Implemented | S (7 / 18) | attach: sets dbid and attach position from signDb (2.7); counted as Ignored in the statistics (no page effect) |
| 16 | DetachDB | Implemented | U | closes the database until the next attach (2.7) |
| 17, 51 | RecoveryUndo, RecoveryUndo2 | Ignored | - | only records the position for online backup (logredo.cxx 12495-12500) |
| 18, 52, 80 | RecoveryQuit, RecoveryQuit2, RecoveryQuitKeepAttachments | Implemented | U | end all sessions |
| 19, 20, 21, 42, 57, 61 | FullBackup/IncBackup, JetOp, Checksum, ForceWriteLog, ForceLogRollover | Ignored | - | redo switch `break` |
| 22, 23 | Trace, ShutDownMark | Ignored | S (48 / 0) | debug text; consistency marker |
| 24 | CreateMultipleExtentFDP | Implemented | S (35: 30 applied) | root page initialised, OE/AE pages cleared and opaque (5.6, 5.10) |
| 25 | CreateSingleExtentFDP | Implemented | S (67: 9 / 52) | root page initialised (5.6) |
| 26, 27, 28 | ConvertFDP (old), Split (old), Merge (old) | NotImplemented | - | the engine refuses them (JET_errBadLogVersion, logredo.cxx 7193, 7394) |
| 29 | Insert | Implemented | S (188356 / 23233 / 146468) | 5.2 |
| 30 | FlagInsert | Implemented | S (13 / 12 / 1) | 5.2 |
| 31 | FlagInsertAndReplaceData | Implemented | S (312 / 206 / 102) | 5.2; inside a split: splitoper 3 (5.7) |
| 32 | FlagDelete | Implemented | S (57122) | 5.2 |
| 33, 34 | Replace, ReplaceD | Implemented | S (21726 / 2189) | 5.2, 5.3 |
| 35 | Delete | Implemented | S (55968) | 5.2; no undo entry |
| 36 | UndoInfo | Ignored (page) | S (39967) | no page effect; supplies the key, bookmark data and before image of an operation whose page effect was skipped (6.5) |
| 37, 93 | Delta, Delta64 | Implemented | S (2231 / 702) | 5.2 |
| 38 | SetExternalHeader | Implemented | S (366) | 5.2 |
| 39 | Undo | Implemented | S (13491 / 11189 / 2302) | physical undo of one RCE, dbtime-gated (6.4a) |
| 40, 41, 43, 44 | SLV, ForceDetachDB (obsolete) | NotImplemented | - | refused |
| 45, 59 | ExtRestore, ExtRestore2 | Ignored | - | tracing only (logredo.cxx 13210) |
| 46, 60 | Backup (old), Backup2 | Ignored | - | backup bookkeeping (logredo.cxx 12512-12557) |
| 47 | (not in the enum) | NotImplemented | - | refused |
| 48 | EmptyTree | Implemented | S | listed pages emptied, root's single node deleted and the root made a leaf (5.8a) |
| 54, 55 | PrepCommit, PrepRollback | NotImplemented | - | two-phase commit; refused |
| 56 | (lrtypDbList, commented out of the enum) | NotImplemented | - | not a record; refused |
| 58 | ConvertFDP2 | Implemented | S (35: 31 / 6) | 5.6 |
| 62 | Split2 | Implemented | S (32107 / 23758 / 23334) | 5.7 |
| 63 | Merge2 | Implemented | S (5378); types 1, 2, 5, 6: S; type 3: U | 5.8; types 4 and 7 refused |
| 64 | Scrub | NotImplemented | - | zeroes deleted-node data and unused pages; refused (12) |
| 65 | PageMove | NotImplemented | - | online shrink/defragmentation; refused (12) |
| 66, 69, 70, 72, 97, 98 | PagePatchRequest, CommitCtx, ScanCheck, ReAttach, SignalAttachDb, ScanCheck2 | Ignored | - | callbacks, header fields or reads only (logredo.cxx 7517-7650) |
| 67, 73 | MacroInfo, MacroInfo2 | Ignored | S (18552 / 188) | page list of the macro; informational |
| 68 | ExtendDB | Ignored | S (63) | file grows; pages beyond the end read as empty |
| 71, 75, 82-91 | NOP2, Ignored9..Ignored19 | Ignored | S (71: 1652) | padding / reserved |
| 74 | FreeFDP | Ignored | S (2) | purges in-memory FCBs; the freed extents are space-tree effects (5.10) |
| 76, 77 | FragmentBegin, Fragment | NotImplemented here | S | consumed by `LogStream` reassembly before the engine sees a record (2.3); one reaching the engine is a malformed stream |
| 78, 94, 99 | ShrinkDB, ShrinkDB2, ShrinkDB3 | Ignored | - | file size only; pages beyond the new end are free and read as empty; reuse starts with NewPage |
| 79 | CreateDBFinish | Ignored | S (7) | marker |
| 81 | TrimDB | Ignored | - | zeroes free pages; unreachable |
| 92 | SetDbVersion | Ignored | S (25) | no page effect |
| 95 | NewPage | Implemented | S (16233 / 605 / 15433) | 5.5 |
| 96 | RootPageMove | NotImplemented | - | moves a tree root; refused (12) |
| 100, 101 | ExtentFreed, ExtentFreed2 | Ignored | S (2) | free-page counters and RBS only |
| 102 and above | unknown | NotImplemented | - | refused |

Totals: 38 Implemented, 46 Ignored, 19 NotImplemented (counting each lrtyp value 0..101 plus "102 and above"). Every lrtyp from 0 to 101 appears in a row
above. The reader never skips an unknown or unimplemented type: `RedoEngine.Process` default branch classifies it and either counts it
Ignored or raises `EseUnsupportedLogRecordException` carrying the reason (the dirty database then does not open).

## 2. Overall algorithm

### 2.1 Dirty-state detection and inputs

1. Read the database header (`dbheader.md`). `le_dbstate` (0x34): 3 = clean, no replay; 2 = dirty shutdown, replay as below; any other value is
   refused. The replay reads the elected header copy (copy 2 at offset pageSize when it is the valid one: `EseDatabase.ReadHeaderCopyForReplay`)
   for `signDb` (0x18, 28 bytes), `signLog` (0x6C, 28 bytes), `lGenMinRequired` (0x128) and `lGenMaxRequired` (0x12C).
2. Checkpoint (`reader: RedoEngine.Run`, `ReplayHeader.ReadCheckpoint`). Candidates are the `*.chk` files of the directory. A file counts only when
   (a) one of its two copies is valid (copy 1 at offset 0, copy 2 at 4096, each 4096 bytes; u32 at 0 equals the legacy checksum of the sector, u32 at 0x29B = 4) and
   (b) its `signLog` (0x14, 28 bytes) equals the database header's signLog (otherwise `JET_errBadCheckpointSignature`: the file belongs to another log set and is ignored).
   - Exactly one usable checkpoint: redo starts at `le_lgposCheckpoint` (LGPOS at 0x0C: ib u16, isec u16, lGeneration i32; `source: logredo.cxx 14080`). The log base name is the `.chk` file name without extension.
   - More than one usable checkpoint: refused (the engine has one configured log path; which set to use cannot be told).
   - None usable (missing, corrupt, foreign): redo starts at the first record of the lowest generation present (checkpoint at its first record,
     `source: logredo.cxx 15170-15215, LGFakeCheckpointToLogFile`), using the single log set whose files carry this database's signLog. Refused when no
     set or more than one set matches, and refused when that lowest generation is above `lGenMinRequired` (`JET_errRequiredLogFilesMissing`).
     Replaying from generation 1 of a database whose pages are far newer is correct because every page effect is gated by dbtime (2.6); it
     requires that page images that are already newer are kept as real pages (5.10 rule 1).
3. Log files are `<base>*.log` in the directory (`LogStream.Open`). Each candidate header is validated (2.3a). Files of another log set (different signLog) are
   ignored and never mixed into the stream; two files with the same generation inside this set are refused.

### 2.2 Which generations are read

- Start at generation `cp.Gen`. Read g, g+1, ... while the file exists (`LogStream.ReadFrom(from, lastRequiredGen)`).
- A missing generation g with `g <= lGenMaxRequired` is `JET_errRequiredLogFilesMissing`; the message names files of another log set or with unusable headers
  that carry that generation. A missing generation above it ends the replay.
- Chain (`source: logredo.cxx 4417-4465`): each generation read after the first must have `tmPrevGen` (header 0x18, first 6 bytes) equal to the predecessor's
  `tmCreate` (0x10, first 6 bytes) (`JET_errInvalidLogSequence`), and, when the header's `ulUpdateMinor` (0x288) >= 13, `checksumPrevLogAllSegments` (0x28D, u64)
  equal to the accumulated segment checksum of the predecessor (`JET_errLogSequenceChecksumMismatch`).
- A predecessor whose file size is not the size its header declares (`csec` sectors of 4096) ended abruptly; if another generation follows, that is
  `JET_errRedoAbruptEnded` (`source: logredo.cxx 4345, 4530`). The same condition in the LAST generation is the normal torn tail (2.3).
- Records with a position before the start position are dropped.

### 2.3 Record framing and iteration (per generation); validity of a generation

`reader: LogStream.ReadHeader, ReadGeneration`, `LogRecordSize.Size`.

**2.3a Header validation.** The 4096-byte header must satisfy: u32 at 0 = legacy checksum (`LogChecksum.Legacy`, pgno 0); u16 at 8 = 4096, u16 at 10 = 1, u16 at 12 = csec (sectors per file, from the
header, at least 4; do not assume 256); u32 at 0x29B = 3 (filetype log); generation = i32 at 4 (never taken from the file name). Version
(`source: log.cxx ErrLGICheckVersionCompatibility 1019-1070`): `ulMajor` (0x20) = 8, `ulMinor` (0x24) = 4000, `ulUpdateMajor` (0x28) <= 130. A header with major 7 and minor 3704
(Exchange 2000/2003 era) needs a legacy record format that this reader does not implement: refused with a precise message, as are all other versions
(`JET_errBadLogVersion`); the error surfaces when that generation is read, not when it is only listed. The attach list at 0x29F is parsed for the multi-database mapping (2.7).

**2.3b Sector scan** (`source: logredo.cxx, ErrLGCheckReadLastLogRecordFF` rules). Sectors are isec 1 .. csec-1 (isec 0 is the header). A sector is VALID when
u64 at 0 equals `LogChecksum.Compute(sector, isec)` (ECC form when byte 37 has 0x20, else the legacy form), u16 at 8 = 0, u16 at 10 = isec and i32 at 12 = generation.
The sector after a valid sector is its SHADOW (a copy written for torn-write protection). Rules, in order, for sector i:
1. A sector of all zero bytes, or one that carries an older log position than expected (stale data of an earlier lifetime of the file), is EMPTY: the data ends there.
2. A valid sector is read.
3. An invalid sector whose shadow (sector i+1) is valid for position i is REPAIRED from the shadow and read.
4. An invalid sector with no valid shadow is `JET_errLogFileCorrupt` ("fails its checksum and has no valid shadow"). This applies both in the middle of a log and to the last
   written sector: the reader never silently drops a damaged sector. The torn tail that is NOT an error is: the data simply ends (rule 1) after the last valid sector, or the last generation is shorter than its header says.
5. After the first empty sector, an invalid (non-empty, non-stale) sector is `JET_errLogFileCorrupt` ("invalid sector after an empty sector"); a sector that carries a LATER
   log position than the generation being read is `JET_errLogFileCorrupt`.
Only the records of the good sectors are decoded. The accumulated segment checksum (chain, 2.2) is computed over the sectors that were read.

**2.3c Records.** Records start at byte 40 of each sector and do not cross the sector end, except through fragments. The record length comes from the per-type size
rule (`LogRecordSize`, logrecords.md 3.1 / 7; it has an entry for every lrtyp 0..101; a type without a rule is `EseCorruptException`). lrtyp 0 is padding: the rest of the
sector is skipped. Fragments are handled entirely at stream level (logrecords.md 6.3): lrtyp 76 (FragmentBegin: u32 total length at 1, u16 chunk length at 5, data at 7)
starts a record that continues in records of type 77 (Fragment: u16 length at 1, data at 3), possibly in later sectors of the same generation; the reassembled record is
passed on with the position of its FragmentBegin. A fragment still open at the end of the valid data is dropped. The engine never sees types 76 and 77.

### 2.4 Dispatch

`reader: RedoEngine.Process`. The record type is byte 0. The session is `procid` (u16 at 1) for transaction and node records; `dbid` is byte 3 of the
page-level records (2.7). Order of the checks for a node operation (29-35, 37, 38, 48, 93) (`source: logredo.cxx ErrLGRICheckRedoCondition 2896-2905`):

1. the record's dbid is this database and the database is not detached (2.7), else skipped (counted as ignored/foreign);
2. the session has seen its first Begin (6.2), else skipped; records at or before the attach position of this database are skipped;
3. an open macro of the session with the same dbtimeAfter buffers the record (6.6); otherwise it is applied at once (`ApplyNodeOp`, 5.1).

Split2 (62) and Merge2 (63) are always buffered in the macro whose dbtime equals their dbtimeAfter; one with no such macro is refused ("outside a macro", never produced by the
engine). NewPage (95), CreateSEFDP (25), CreateMEFDP (24), ConvertFDP2 (58): applied at once after the dbid check (5.5, 5.6). Undo (39): 6.4a. UndoInfo (36): 6.5.
Transaction and session records: section 6. Every other type follows the classification of section 1 (Ignored: counted; NotImplemented: error).

### 2.5 End of log

1. Any macro still open is dropped (its records are not applied).
2. Every session still at level > 0 is rolled back, ascending procid, newest operation first (6.4). This is the engine's behaviour at the end of recovery
   (`source: tm.cxx ErrIsamEndSession 117-122`; `logredo.cxx ErrLGRIEndEverySession 2329`). The same happens at Init, Term, RecoveryQuit records inside the log (they end a run).
3. The overlay (changed pages) is the result. Unchanged pages are read from the file.

### 2.6 The dbtime rule (per page, per record), and "page newer than the log"

Notation: `A` = record dbtimeAfter (u64 at 8), `B` = record dbtimeBefore (u64 at 16), `P` = page dbtime (page header 0x08). Source: `logredo.cxx FLGNeedRedoCheckDbtimeBefore (336)`.

```
if A <= P:  skip. Count skippedDbtime. For a versioned record an undo entry is still recorded (6.5).
            If the record's generation is above the database header's lGenMaxRequired the page is NEWER THAN THE LOG: error
            (FContainsDataFromFutureLogs, logredo.cxx 336-440, 6345; JET_errDbTimeCorrupted). The reader raises EseCorruptException.
else:
    if P != B: error "dbtime mismatch" (the engine would consult a redo map; none is modelled)
    apply the page effect; P := A
```

Multi-page records (Split2, Merge2, EmptyTree, ConvertFDP2) test each page separately against the record's `A` and that page's own before-value (5.7, 5.8). NewPage, CreateSEFDP and CreateMEFDP test
`A <= P` only (no before-value). Pages beyond the end of the file, all-zero pages and pages not on disk are empty: `P = 0`, no nodes (`EseDatabase.LoadPageForReplay`). Any non-zero page is
checksum-verified when loaded (honouring the ECC option); a failure is an error (no fallback to an older copy).

Proof of the rule: `verify: redo_survey.py` (0 violations in the four original dirty sets), and the final regression (section 8): no dbtime mismatch error in any of the 23 dirty cases.

### 2.7 Databases in the log (dbid, signDb, attach, detach)

A log set can carry several databases (one dbid each). The reader replays ONE database, identified by the `signDb` of its header (0x18).
- The dbid is learned from the log header attach list (0x29F; entry 64 bytes + cbNames: dbid u8 @0, cbNames u16 @2, lgposAttach @20, signDb @36, 28 bytes) of the start generation
  and of each later generation read, and from CreateDB (14: dbid @3, signDb @0xC) and AttachDB (15: dbid @3, signDb @0x10) records. An attach/create record whose signDb equals ours sets
  our dbid, the attach position (records at or before it are not redone: the database file already has them) and clears "detached"; a different signDb marks that dbid as another database.
- A page-level record whose dbid is another known database is skipped and counted. A record whose dbid is neither ours nor known to be another is refused, except that the first dbid
  seen is assumed to be ours while nothing at all is known about other databases (a single-database log with no attach information).
- DetachDB (16: dbid @3) of our dbid closes the database: its records are not redone until the next AttachDB.
Tests: `review_replay_multidb_first_p4096` and `_second_p4096` (the same logs replay either database; 1457 and 1456 foreign records skipped).

## 3. Page model

### 3.1 In-memory image (`reader: PageImage`, `PageNode`)

A page is an ordered list of nodes plus header fields. It is not a byte image while it is being replayed.

| Field | Source of truth | Notes |
|---|---|---|
| `Dbtime` | page header 0x08 (u64) | set to `A` after each applied change |
| `Flags` | page header 0x24 (u32) | fPageRoot 0x1, fPageLeaf 0x2, fPageEmpty 0x8, fPageSpaceTree 0x20, fPageNonUniqueKeys 0x400, fPageNewRecordFormat 0x800, fPageNewChecksumFormat 0x2000, fPagePreInit 0x20000 (page.md 3.1) |
| `ObjidFdp` | header 0x18 (u32) | |
| `PgnoPrev`, `PgnoNext` | header 0x10, 0x14 (i32) | sibling links, leaf level only |
| `CtagReserved` | high 4 bits of itagState 0x22 (u16 >> 12), min 1 | 1 for all pages the reader creates |
| `ExternalHeader` | tag 0 bytes | root pages: the SPACE_HEADER (5.6); non-root pages: the key prefix (3.2) |
| `Nodes` | tags 1..itagMicFree-1 | `PageNode { Key (full key), Data, Flags }`; index = iline |
| `Opaque` | not on disk | the page is a space-tree page whose content this replay does not reproduce (5.10) |

Node flags: 0x1 fNDVersion, 0x2 fNDDeleted, 0x4 fNDCompressed (btree.md 2.2). The reader keeps 0x1 and 0x2 and recomputes 0x4 when writing.
Read-path load (`PageImage.FromBytes`): header, tag-0 external header, each node with its common prefix applied. A page of all-zero bytes is empty.

### 3.2 Write-back for the read path (`reader: PageImage.ToBytes`)

The overlay is serialised on demand (`PageOverlay.BytesFor`) so that the ordinary cursor reads replayed pages unchanged.
- Header: dbtime 0x08, prev 0x10, next 0x14, objid 0x18, ibMicFree 0x20, itagState 0x22 (itagMicFree low 12 bits, ctagReserved high 4 bits), fFlags 0x24, pgno at 0x40 for large pages. Header size 40 bytes (page <= 8 KB) or 80 bytes (page > 8 KB).
- Tags: tag i at `pageSize - 4*(i+1)`: word 0 = cb (mask 0x1FFF small, 0x7FFF large); word 1 = ib. Small pages keep node flags in word 1 bits 13-15; large pages in the first word of the node.
- Tag 0 (the external header): a root page keeps its stored external header (the SPACE_HEADER); a non-root page uses the stored one unless a smaller one exists. The key prefix choice
  (`ChooseTag0`): the longest prefix of the first key that is shared with at least one other key, UNCAPPED (the engine's tag 0 can be a prefix of any key; an earlier cap of 64 bytes made pages with long keys
  unserialisable); if the page still does not fit, `ChooseTag0Thorough` tries every shared prefix of two keys.
- Node entry: a 2-byte word (prefix length when compressed, else suffix length); when compressed a second word with the suffix length; then suffix, then data. A node is stored compressed against tag 0 ONLY when the
  shared prefix is longer than 2 bytes (shorter prefixes cost as much as they save). Root pages are never compressed.
- Not written: cbFree (0x1C) and cbUncommittedFree (0x1E) are 0. The read path does not use them. If nodes and tag array do not fit, serialisation raises `EseCorruptException`.
The choice only changes byte layout; keys are returned in full, so logical content is unchanged. Strict test: every overlay page is serialised and read back (section 8.3).

### 3.3 Free space and the engine's CPAGE primitives (not needed for reading)

The engine keeps `cbFree`, `cbUncommittedFree`, `ibMicFree` and the tag array in the page and moves bytes with `Insert_`, `Replace_`, `Delete_`, `ReorganizeData_` (`source: cpage.cxx 5333, 5211, 5465, 5518`;
free-space arithmetic `1692, 1738, 1931`). The reader edits the node list and serialises. The node-list model depends only on node order (iline), node flags and the deletion rule (a deleted node stays in place until a Delete record removes it).

### 3.4 Page overlay (`reader: PageOverlay`)

A dictionary from pgno to `PageImage`. `Get(pgno)` loads the page from the file on first use. Every change goes to the overlay; the file is never written. `BytesFor(pgno)` supplies the cursor with the serialised
image of changed pages (`EseDatabase.ReadPage` checks the overlay first).

## 4. Mutation primitives (what the replay does to a page image)

| Primitive | Effect on the node list | Used by |
|---|---|---|
| Insert at iline | list insert at index iline (iline <= count) | 29; split leaf and non-leaf operation |
| Replace data | `Nodes[iline].Data = bytes` (key and flags unchanged) | 33, 34, splitoper 2 |
| Set flags | `Flags |= 0x2` / `&= ~0x2`; `|= 0x1` when versioned | 30, 31, 32, undo |
| Delete at iline | list removal | 35; merge (parent DeleteNode); split moves |
| Move range | `GetRange`, `InsertRange`, `AddRange`, `RemoveRange` | split halves, merge moves |
| Set header | dbtime, flags, objid, prev, next, ctagReserved, external header | all apply functions |
| Clear | `Nodes.Clear()` then set header | NewPage, Create/Convert FDP, EmptyTree, page restore from a before image |

Every change calls `Touch()`, which drops the cached serialised bytes.

## 5. Record effects

### 5.1 Common node-operation path (`reader: ApplyNodeOp`)

Common header (all LRPAGE_-based records): pgno u32 at 4; A u64 at 8; B u64 at 16; level u8 at 28; iline u16 at 29; flags u8 at 31 (0x01 versioned, 0x02 deleted, 0x04 unique, 0x08 space operation, 0x10 concurrent CI, 0x20 system task;
logapi.hxx:369-374). Session procid u16 at 1, dbid u8 at 3.

1. Read pgno, A, B, iline; versioned = flags & 0x01. `pg = overlay(pgno)`.
2. Dbtime rule (2.6). If `A <= P`: skipped (error if beyond lGenMaxRequired). If versioned, record an undo entry from what the record itself carries (6.5): Insert (key, and bookmark data on a non-unique tree), FlagInsert (key, bookmark data), Delta and Delta64 (key, inverse delta);
   others (Replace family, FlagDelete, FlagInsertAndReplaceData) are recorded as UNKNOWN and completed by the UndoInfo record that follows (6.5). Stop.
3. If `P != B`: error.
4. If the page is Opaque (5.10): accept only when the record has flag 0x08 (space operation): `P := A`, counted spaceOnly. Otherwise error.
5. Apply the record (5.2-5.3). A node index out of range is an error.
6. If versioned, record an undo entry (6.5) for 29, 30, 31, 32, 33, 34, 37, 93; Delete (35) records none.
7. `P := A`.

### 5.2 Record-by-record effects

| lrtyp | Fields (offset: type) | Effect |
|---|---|---|
| 29 Insert | cbSuffix u16 @0x2C; cbPrefix u16 @0x2E; cbData u16 @0x30; prefix @0x32; suffix; data | key := prefix ++ suffix; insert node at iline; flags := versioned ? 0x1 : 0 |
| 30 FlagInsert | cbKey u16 @0x2C; cbData u16 @0x2E; key @0x30; data after the key | the node at iline must be deleted and have that key; clear fNDDeleted; set fNDVersion when versioned. Data is not changed (`source: node.cxx ErrNDFlagInsert 1792`) |
| 31 FlagInsertAndReplaceData | cbKey u16 @0x2C; cbData u16 @0x2E; rceidReplace u32 @0x30; key @0x34; data after the key | the node at iline must be deleted and have that key; data := new data; clear fNDDeleted; set fNDVersion when versioned |
| 32 FlagDelete | none | `Flags |= 0x2`; `|= 0x1` when versioned. No bytes move |
| 33 Replace | cb u16 @0x2C (low 15 bits = after-image length); cbOldData @0x2E; cbNewData @0x30; after image @0x32 | data := after image |
| 34 ReplaceD | cbField u16 @0x2C (low 15 bits = diff length; bit 15 = DIFFHDR2); cbNewData u16 @0x30; diff @0x32 | data := ReplayDiff.Apply(old, diff, DIFFHDR2, cbNewData) (5.3) |
| 35 Delete | none | remove the node at iline. No undo entry |
| 37 Delta (LONG) | cbKey u16 @0x2C; delta i32 @0x30; cbOffset u16 @0x34; key @0x36 | int32 at data[cbOffset] += delta (wraps); error if cbOffset + 4 > data length |
| 93 Delta64 (LONGLONG) | cbKey u16 @0x2C; delta i64 @0x30; cbOffset u16 @0x38; key @0x3A | int64 at data[cbOffset] += delta; error if cbOffset + 8 > data length |
| 38 SetExternalHeader | cbData u16 @0x2C; data @0x2E | `ExternalHeader := data` (tag 0); the node list is unchanged |

The key of a Delta / Delta64 record is in the record, so an undo entry for a skipped Delta needs no UndoInfo. Layouts verified on all records of the samples (logrecords.md 4.3).

### 5.3 ReplaceD: diff application (`reader: ReplayDiff.Apply`; `source: logdiff.cxx ErrLGGetAfterImage (1150)`)

Header forms (the record's cb bit 15 selects the form): DIFFHDR (2 bytes, LE): ib = bits 0-12; 0x2000 same length; 0x4000 insert; 0x8000 two-byte lengths. DIFFHDR2 (3 bytes): ib = u16; flags byte: 0x20 same length; 0x40 insert; 0x80 two-byte lengths.

```
old = node data, new = empty, oldPos = 0
while diff bytes remain:
    require 3 (or 2) header bytes remain; read ib, sameLen, insert, twoBytes
    require oldPos <= ib <= len(old); copy old[oldPos .. ib) to new; oldPos = ib
    cbNew = read 1 byte (2 if twoBytes)
    if insert: cbOld = 0
    else:      cbOld = sameLen ? cbNew : read 1 byte (2 if twoBytes)
    require cbNew bytes remain; copy them to new
    oldPos += cbOld; require oldPos <= len(old)
copy old[oldPos ..] to new; require len(new) == cbNewData
```

Every read is bounds-checked; a violation is `EseCorruptException` (the log fuzz relies on it).

### 5.4 Delete-by-key helpers used by undo

Keys are byte strings compared with memcmp and then length (`RedoEngine.CompareKeys`, btree.md key comparison). Section 6.5.

### 5.5 NewPage (95) (`reader: ApplyNewPage`)

Layout (not LRPAGE_-based): procid u16 @1, dbid u8 @3, pgno u32 @4, objid u32 @8, dbtimeAfter u64 @12 (20 bytes).
1. dbid check (2.7). Load the page. If `A <= P`: skip (error if beyond lGenMaxRequired). The engine's test depends on FContainsDataFromFutureLogs, which is set at redo start when the start generation is 0 or <= lGenMaxRequired (`logredo.cxx 6348`);
   every database this reader accepts meets that, so the test is always `A <= P`.
2. Otherwise: nodes := empty; ExternalHeader := empty; ctagReserved := 1; objid := record objid; flags := 0x20000 (fPagePreInit); prev := next := 0; **Opaque := false** (a reused space-tree page is fully known again); `P := A`.
The page has no nodes; later records of the same split or insert set its content and flags.

### 5.6 FDP creation and conversion (`reader: ApplyCreateSEFDP, ApplyCreateMEFDP, ApplyConvertFDP2`)

A new root page is initialised the way the engine's `ConsumePreInitPage` leaves it (`source: logredo.cxx 6624`): flags = `fPageFlags | fPageRoot (1) | fPageLeaf (2) | fPageNewRecordFormat (0x800)` with PreInit cleared (`cpage.cxx 2215`), and its tag 0 is a 16-byte
SPACE_HEADER (`SPACE_HEADER`: cpgPrimary, pgnoFDPParent, pgnoOE, flags: multiple extent / unique). A reader that leaves the flags at `fPageFlags` alone produces a root that is not marked root or leaf and a whole table that cannot be read when its root is not on disk; a root with no
SPACE_HEADER differs from the engine's.

- CreateSEFDP (25, 48 bytes): pgno @4; A @8; objidFDP @0x20; pgnoFDPParent @0x24 (NOT written: the parent is not changed); cpgPrimary @0x28; fPageFlags @0x2C. If `A > P`: nodes := empty; objid; flags as above; external header := SPACE_HEADER(cpg = cpgPrimary, parent = pgnoFDPParent, single extent, avail bits); prev := next := 0; Opaque := false; `P := A`.
- CreateMEFDP (24, 56 bytes): objidFDP @0x20; pgnoOE @0x24; pgnoAE @0x28; pgnoFDPParent @0x2C; cpgPrimary @0x30; fPageFlags @0x34. Root as above with SPACE_HEADER(cpg @0x30, parent @0x2C, pgnoOE @0x24, multiple extent). The OE and AE pages are cleared (empty, objid, `P := A`) and set Opaque, **only when `A > P` for that page**.
- ConvertFDP2 (58, 68 bytes): pgnoFDP @4; A @8; B @16; objidFDP @0x20; pgnoOE @0x24; pgnoAE @0x28; pgnoParent @0x2C; pgnoSecondaryFirst @0x30; cpgPrimary @0x34; fCpageFlags @0x40. Root: if `A > P`, require `P == B`; the root's page flags are UNCHANGED; its external header becomes the multiple-extent SPACE_HEADER (cpg @0x34, parent @0x2C, pgnoOE @0x30; unique per the LR flag 0x04 of byte 0x1F)
  (`source: space.cxx SPIConvertUpdateFDP 3736; logredo.cxx 6800-6835`); `P := A`. OE and AE: as for CreateMEFDP.

Verified: the strict comparison fails on any root external-header difference; `review_replay_newtable_*` (new table whose root is never flushed). Records the dbid check (2.7) rejects are skipped.

### 5.7 Split2 (62), macro level redo (`reader: ApplyMacro, RedoLevel, RedoParentPointer, MakeLevel`)

A split is a macro: one Split2 record per level of the split path, plus the leaf operation (the node insert, replace or flag-insert-and-replace that caused the split) as a node record whose dbtimeBefore field is -1 (`0xFFFFFFFFFFFFFFFF`). Levels are logged top-down (root first).

Split2 fields (LRSPLITNEW, logrecords.md 4.2):

| Off | Field | Off | Field |
|---|---|---|---|
| 0x04 | pgno (split page) | 0x44 | splittype u8 (0 Vertical, 1 Right, 2 Append) |
| 0x08 | A (dbtime) | 0x45 | splitoper u8 (0 None, 1 Insert, 2 Replace, 3 FlagInsertAndReplaceData) |
| 0x10 | B (dbtime before, split page) | 0x46 | ilineOper u16 |
| 0x20 | pgnoNew | 0x48 | ilineSplit u16 |
| 0x24 | pgnoRight (0 if none) | 0x4A | clines u16 |
| 0x28 | dbtimeRightBefore | 0x4C | fNewPageFlags u32 |
| 0x30 | pgnoParent | 0x50 | fSplitPageFlags u32 |
| 0x34 | dbtimeParentBefore | 0x60 / 0x62 | cbPrefixSplitOld / cbPrefixSplitNew u16 |
| 0x3C | pgnoFDP | 0x64 | cbKeyParent u16 |
| 0x40 | objidFDP u32 | 0x66 | le_flags u32 (0x1 dehydrated, 0x2 Xpress) |
| | | 0x6A / 0x6E | cbPageBeforeImage u32 / keyParent bytes, then prefixes, then the before image |

The before image starts at `0x6E + cbKeyParent + cbPrefixSplitOld + cbPrefixSplitNew`. The logged prefix fields only locate it; keys are full keys in memory.

ApplyMacro order at MacroCommit:
1. Node records of the macro that are not the leaf operation are applied first, in log order, by the normal path (5.1).
2. Merge2 records present: merge path (5.8). A macro with both Split2 and Merge2 is an error.
3. Otherwise the levels: a level's Child is the later level whose pgnoParent is this level's pgno. `RedoLevel(i)` top-down.
4. The leaf operation's undo entry (when versioned) is recorded on the leaf page (6.5).

`RedoLevel` (one level):

```
if L.pgnoNew == 0:  RedoParentPointer; return
src = overlay(L.pgno); dest = overlay(L.pgnoNew)
needSrc  = L.A > src.P;  needDest = L.A > dest.P
if needSrc and src.Opaque: error (a tree split of a space-tree page whose content is not reproduced; 5.10 rule 2)
if !needSrc && needDest && preimage present:
    restore src from the page before image (5.9): nodes, flags, objid, prev, next, external header, ctagReserved; src.P := L.B; needSrc = true
if needSrc:
    require src.P == L.B
    oper = none
    splitoper 1: leaf -> the leaf Insert node (record iline must equal ilineOper);
                 non-leaf -> node (key = child.keyParent, data = child.pgno)
    splitoper 2: leaf Replace only: oper = node at ilineOper with its key kept, data = the Replace after image; undo entry recorded
    splitoper 3: leaf FlagInsertAndReplaceData only: the node at ilineOper must be deleted and carry the record's key;
                 oper = that node with data = the record's data, fNDDeleted cleared, fNDVersion set when versioned; undo entry (before data) when versioned
    splitoper 0: none.   any other value: error
    combined = src.nodes with oper inserted at ilineOper (splitoper 2 and 3: replacing node ilineOper; the count does not change)
    require count(combined) == clines
    if a child split exists and ilineOper+1 < count: combined[ilineOper+1].data := child.pgnoNew
    if splittype == 0 (Vertical):  require ilineSplit == 0; left = [ node(key = empty, data = pgnoNew) ]; right = combined
    else: require 0 < ilineSplit <= count; left = combined[0 .. ilineSplit); right = combined[ilineSplit ..)
    if needDest: dest.nodes = right; dest.flags = fNewPageFlags; dest.objid = objidFDP; external header empty; ctagReserved = 1;
                 dest.Opaque := false; leaf && not Vertical: dest.prev = L.pgno, dest.next = L.pgnoRight; else prev = next = 0; dest.P := L.A
    src.nodes = left; src.flags = fSplitPageFlags; leaf && not Vertical: src.next = L.pgnoNew; src.P := L.A
else if needDest:   (split page already past the record, new page behind)
    require the before image is not required (below), splitoper 1, ilineSplit == ilineOper, clines - 1 == ilineOper
    dest.nodes = [oper] only; dest.flags = fNewPageFlags; objid; prev/next for a leaf as above; dest.Opaque := false; dest.P := L.A
else: skipped (both pages already past)
if leaf && L.pgnoRight != 0 && L.A > right.P:  require right.P == L.rightBefore; right.prev = L.pgnoNew; right.P := L.A
```

If the split page is already past the record and the leaf operation was versioned, an UNKNOWN undo entry of the leaf operation's kind is recorded (completed by UndoInfo, 6.5).
`PreimageRequired` (`btsplit.hxx FBTISplitPageBeforeImageRequired 250-290`): Vertical always; Right unless the only moved node is the inserted one (splitoper 1, ilineSplit == ilineOper == clines-1); Append never.

`RedoParentPointer` (a level whose pgnoNew = 0; its child split has a new page):

```
p = overlay(L.pgno); if L.A <= p.P: skip;  require p.P == L.B
j = first node index with (key empty) or (key > child.keyParent)      // empty key = rightmost pointer
require node[j].data == child.pgno
insert node(key = child.keyParent, data = child.pgno) at j;  node[j+1].data := child.pgnoNew;  p.P := L.A
```

(`source: bt.cxx BTIInsertPgnoNewAndSetPgnoSplit 11991`: the separator is inserted BEFORE the pointer that named the split page, and that pointer is repointed to the new page.)

Rules established by the samples:
- clines = number of nodes of the split page AFTER the logged operation (count + 1 for splitoper 1, count for splitoper 0, 2, 3).
- `combined` is the source list with the operation at ilineOper; the source keeps `[0, ilineSplit)` and the new page takes the rest (`source: bt.cxx BTISplitMoveNodes 12191`).
- Sibling fix-up (`BTISplitFixSiblings`): leaf levels only, never for a vertical split; the right sibling's prev changes only if its dbtime is behind the record.
- Root split: a Vertical split at the root. The root keeps one node (empty key, pointing to pgnoNew); the new page takes all nodes; the root's flags become fSplitPageFlags (`bt.cxx BTIPerformSplit 11812`).
- Enums (`btsplit.hxx`): Vertical 0, Right 1, Append 2; splitoper 0 None, 1 Insert, 2 Replace, 3 FlagInsertAndReplaceData.
- Splitoper 3 is produced by the engine when a key is deleted and inserted again in the same transaction and the page splits (`review_replay_flaginsert_*`).

### 5.8 Merge2 (63) (`reader: MakeMergeLevel, ApplyMerge`)

Merge2 fields (LRMERGENEW, logrecords.md 4.2): pgnoRight u32 @0x20; dbtimeRightBefore @0x24; pgnoLeft @0x2C; dbtimeLeftBefore @0x30; pgnoParent @0x38; dbtimeParentBefore @0x3C; pgnoFDP @0x44; objidFDP @0x48; ilineMerge u16 @0x52; flags u8 @0x54 (0x1 KeyChange, 0x2 DeleteNode, 0x4 EmptyPage);
mergetype u8 @0x55; cbKeyParentSep u16 @0x56; le_flags u32 @0x58; cbPageBeforeImage u32 @0x5C; separator key @0x60, then the before image. Record length = 0x60 + cbKeyParentSep + cbPageBeforeImage. The iline of the parent pointer is the u16 at 29.
Merge types (`btsplit.hxx MERGETYPE`): 0 None, 1 EmptyPage, 2 FullRight, 3 PartialRight, 4 EmptyTree, 5 FullLeft, 6 PartialLeft, 7 PageMove. One record per level, top-down; the leaf is the last; parent records have mergetype 0.

`ApplyMerge`:
1. Leaf types accepted: 1, 2, 3, 5, 6. Types 4 and 7 are refused. Leaf flags must be 0x4 (EmptyPage) for types 1, 2, 5 and 0x0 for the partial types 3, 6 (the key change is in the parent).
2. Parent levels (each `P`, with the child `C` below it): require `P.A == leaf.A` and `P.pgno == C.pgnoParent`; the page must not be Opaque. Parent flags accepted: 0x2 (DeleteNode); 0x3 (KeyChange + DeleteNode, FullLeft only); 0x1 (KeyChange only, types 1, 2, 3, 6); 0x4 (EmptyPage parent, type 1: the page is emptied, its pointer is removed one level up).
   Per parent page, if `leaf.A > page.P`: require `page.P == C.parentBefore`; require node[iline].data == C.pgno;
   - 0x3: node[iline].data := pgnoLeft; remove node[iline-1] (iline > 0).
   - 0x1: replace the pointer node's key by the separator (key + same child pointer, same position; PartialLeft: the node before the pointer).
   - 0x2: remove node[iline]; if it had an empty key and was the last node, the new last node gets an empty key (EmptyPage merges only, else error).
   - 0x4: nodes cleared. Then `page.P := leaf.A`.
3. Leaf: the source page S must not be Opaque; needS = leaf.A > S.P. Destination: type 2 and 3 = right sibling; 5 and 6 = left sibling; type 1 = none; it needs redo when `leaf.A > dest.P`, and then its before-value must equal RightBefore or LeftBefore.
   If `!needS && needDest`: restore S from the before image (5.9), S.P := leaf.B, needS = true.
   Moves (only if needDest): types 2, 3: dest.nodes = S.nodes[ilineMerge ..] (without flag-deleted nodes) followed by dest.nodes; types 5, 6: dest.nodes followed by S.nodes[0 .. ilineMerge] inclusive (without flag-deleted nodes). dest.P := leaf.A.
   Sibling fix-up (types 1, 2, 5 only): left.next := pgnoRight and right.prev := pgnoLeft, for siblings that need redo; their P := leaf.A. Partial merges: no fix-up; the sibling that is not the destination only takes dbtime leaf.A.
   S (if needS): full merge: nodes cleared, flags |= 0x8 (fPageEmpty), S.P := leaf.A; partial: the moved range is removed (type 3: from ilineMerge to the end; type 6: 0 .. ilineMerge inclusive), S.P := leaf.A.
Flag-deleted nodes are not moved (no active version in recovery). Evidence: types 1, 2, 5, 6 in the suite (type 6: `review_replay_merge6_*`); type 3: U (the engine did not produce it in about 60 delete workloads); types 4, 7: refused.

### 5.8a EmptyTree (48) (`reader: ApplyEmptyTree`)

Layout: pgnoRoot @4; A @8; B @16; cb u16 @0x2C; page list at 0x2E, 16 bytes per entry (dbtimeBefore u64, pgno u32, pad). Each listed page, if `A > P` (require `P == its dbtimeBefore`): nodes cleared, flags |= 0x8 (fPageEmpty), `P := A`. The root, if `A > P` (require `P == B` and exactly one node): nodes cleared, flags := (flags & ~0x4) | 0x2 (no longer fPageParentOfLeaf, now fPageLeaf), `P := A`.
Opaque pages in the list or as root are refused. (`source: logredo.cxx 2943-3015, 3785-3796; node.hxx 590-626`.) Evidence: `review_replay_emptytree_p4096`, page by page against the engine's recovered copy.

### 5.9 Page before-image decode (`reader: DecodePreimageBytes`; `source: logredo.cxx ErrLGIDecompressPreimage 7868`)

Used by Split2 and Merge2 (flags are the record's le_flags). 1. flags & 0x2 (Xpress): decompress with `EseCompression.Decompress` (compression.md 2.1; verified by evidence: decoded length equals the page size and the replay matches). 2. flags & 0x1 (dehydrated), after step 1: `tagBytes = 4 * (u16 at 0x22 & 0x0FFF)`;
the first `len - tagBytes` bytes go to the start of a full page, the last `tagBytes` bytes (tag array) to its end, the rest zero (`source: cpage.cxx RehydratePage 5934-5990`). 3. The result length must equal the page size.
Seen: flags 0x2 and 0x3; flags 0x1 alone: never.

### 5.10 Space trees and the opaque simplification (`reader: ApplyNodeOp, ApplyConvertFDP2, ApplyCreateMEFDP`)

The OE (owned-extent) and AE (available-extent) trees of a multi-extent FDP are space-tree pages (page flag 0x20). Their content is the space map, which the engine builds with `SPIConvertCalcExtents` / `SPIPerformConvert` / `SPICreateExtentTree` (`space.cxx 2894, 3493, 3760`; one node per extent, key SPEXTKEY, data CSPExtentNodeKDF; split buffer in tag 0).
**Real redo of space trees is not implemented**: it needs those functions and the extent key and data formats, and no value read depends on it. A page that this replay clears is marked Opaque, and the shortcut is made safe by four rules, each enforced in code and checked by the strict comparison:

1. **Opaque only when this replay cleared the page.** A Create/Convert record marks its OE/AE pages Opaque only if it applies (`A > P`). A page whose disk image is already newer is complete: it stays an ordinary page and later records are redone on it by the normal rules. (Replaying from generation 1 of a database whose space pages are newer depends on this.)
2. **Only space operations touch an opaque page.** A node operation on an Opaque page is accepted only when its record has flag 0x08 (space operation) and then only advances dbtime (`spaceOnly`). Any tree operation, split (`RedoLevel`), merge, undo, EmptyTree or FreeFDP touching it raises `EseCorruptException` or `EseUnsupportedLogRecordException`.
3. **Reuse resets it.** NewPage, the CreateSEFDP/CreateMEFDP root, ConvertFDP2 root and a split destination set Opaque := false when they initialise a page.
4. **Identity is checked.** The strict comparison checks the objid of every opaque page against the engine (17 opaque pages over the 23 cases); every other page is compared node by node.

A record with the space flag (0x08) on a page that is NOT opaque is applied as an ordinary node operation (real redo of that space page). Consequences: row, index, long-value and catalog content is unaffected (0 mismatches); the replayed space trees of opaque pages are not the engine's, and a tool that allocates pages or reports free space must not trust them.
Engine fact for whoever implements real space redo (`logredo.cxx ErrLGRIRedoSpaceRootPage 6463`): the OE root (AE root when fAvail) is initialised with `ConsumePreInitPage(fPageFlags | fPageRoot | fPageLeaf | fPageSpaceTree)`; `SPICreateExtentTree` writes the split buffer and, when the extent count is non-zero, one node: key = SPEXTKEY(type, pgnoLast), data = CSPExtentNodeKDF(cpgExtent), pgnoLast = pgnoFDP + cpgPrimary - 1, cpgExtent = cpgPrimary (OE) or cpgPrimary - 3 (AE).

### 5.11 Records that change nothing on the page but matter to the transaction state

UndoInfo (36): no page effect, but it completes the undo entry of the operation it belongs to (6.5).

## 6. Transactions, macros and undo

### 6.1 Session state (`reader: Session`, Process)

Per procid: `Level`, `AfterFirstBT` (bool), `Macros` (list of open macros, each with its dbtime and its buffered records). Sessions are created on first use and cleared by EndAllSessions.

### 6.2 Begin (5, 8, 53) and Refresh (10)

`from = d[3] & 0xF`, `clevels = d[3] >> 4`. The first Begin of a session is honoured only when `from == 0` (`source: logredo.cxx 7014`); node records of a session before its first Begin are skipped (they belong to a transaction begun before the checkpoint whose effects are already in the pages). Once past the first Begin: `Level = from + clevels`. Refresh sets level 1 when past the first Begin.

### 6.3 Commit (6) and Commit0 (9)

Ignored before the first Begin. Otherwise, when `levelCommitTo` (d[3]) < Level: CommitTo(level): if the level is 0, every undo entry of the session is dropped; otherwise entries above the new level are lowered to it; `Level := levelCommitTo`.

### 6.4 Rollback (7) and end-of-log rollback

`levelRollback` (d[3]) is a COUNT of levels (`source: logapi.cxx ErrLGRollback 2591-2619`; `dir.cxx 2339`; `logredo.cxx 7152-7180`: `while (level-- && Level > 0) ErrVERRollback`). Repeat `levelRollback` times while Level > 0: undo the session's entries whose level is the current top level (and above), newest first; remove them; Level--
(`ver.cxx ErrVERRollback 8237-8360`). Ignored before the first Begin. Rollback records occur in the suite (167).

End of log (`UndoOpenSessions`) and Init/Term/RecoveryQuit (`EndAllSessions`): sessions with Level > 0 are rolled back in ascending procid order, newest operation first (`logredo.cxx ErrLGRIEndEverySession 2329`: the pib list is in monotonically increasing procid order; `ErrLGRIEndAllSessions 2379`; `tm.cxx 117-122`).
The undo is the reader's own logical undo (6.5); the engine's recovery logs the rollback as Undo records during its own recovery (6.4a), which is why the engine's pages may be dbtime-ahead (8.7).

### 6.4a Undo (39) (`reader: ApplyRedoUndo`; `source: logredo.cxx 3267, ver.cxx VERRedoPhysicalUndo 7076`)

Written by the engine while it rolls a transaction back at run time. Fields: procid @1, dbid @3, pgno @4, A @8, B @16, rceid u32 @0x20, cbKey u16 @0x2C, oper u16 @0x30 (1 insert, 2 replace, 3 flag-delete, 4 delta, 9 delta64), level u8 @0x32, bookmark key @0x33.
1. dbid check; a session at level 0 ignores the record (`logredo.cxx 3276`).
2. Find the undo entry of that session with the same rceid and level.
3. If `A <= P`: the inverse is already on the page; remove the entry; count skipped (error if beyond lGenMaxRequired).
4. Else require `P == B` and the entry to exist; if the entry is unknown (insert family, FlagDelete) its key is taken from the record's bookmark; `oper` must match the entry kind; the key length must match.
5. Remove the entry; apply the inverse (6.5) to the page, which must be `pgno`; `P := A`.

### 6.5 Undo entries and inverses (`reader: RecordUndo, AdoptUndoInfoKey, ApplyUndo`, `source: ver.cxx`)

Only versioned records (flags & 0x01) create entries: session procid, level (record byte 28), sequence number, rceid (record u32 @0x20 of the UndoInfo / Undo family; the entry is matched through procid + rceid + level), kind, page, objid, **key, bookmark data (BmData)**, before image (Replace family) or inverse delta, and an UNKNOWN flag.

| Kind | Inverse | Source |
|---|---|---|
| 29 Insert | find the node (key, bookmark data, visible); set fNDDeleted | ErrVERIUndoInsertPhysical 6911 |
| 30 FlagInsert | as Insert | same |
| 31 FlagInsertAndReplaceData | restore the before data, then set fNDDeleted | replace undo, then insert undo |
| 32 FlagDelete | find the deleted node; clear fNDDeleted | ErrVERIUndoFlagDeletePhysical 6976 |
| 33 Replace, 34 ReplaceD | restore the before image | ErrVERIUndoReplacePhysical 6836 |
| 37 Delta / 93 Delta64 | add -delta at cbOffset (4 / 8 bytes) | ErrVERIUndoDeltaPhysical 7006 |
| 35 Delete, 36, 39, Split, Merge, NewPage, FDP create/convert | no entry (structural, or no version record) | ver.cxx |

**Where key and before image come from.** (a) When the operation's page effect is applied here: the key from the node (Insert: the record; Replace family: the node's key), the before image from the node's data before the change, and for Insert, FlagInsert and FlagDelete on a NON-UNIQUE tree (page flag 0x400, where bookmark = key + data) the bookmark data too.
(b) When the page effect was skipped by dbtime (the page already holds the operation): Insert, FlagInsert, Delta, Delta64 take everything from their own record; the others are UNKNOWN until the UndoInfo record (36) that follows them is read (`AdoptUndoInfoKey`, matched by procid, rceid, level):
LRUNDOINFO: cbBookmarkKey u16 @0x2C, cbBookmarkData u16 @0x2E, oper u16 @0x30, cbData u16 @0x36, key @0x38, bookmark data after the key, before image after that. For Replace/ReplaceD (oper 2) the key, bookmark data and the before image are adopted; for Insert/FlagInsert (oper 1) and FlagDelete (oper 3) the key and bookmark data; a mismatch between oper and kind is an error.
FlagInsertAndReplaceData with a skipped page effect needs two rceids and is NOT supported: its entry stays unknown and an undo of it raises `EseUnsupportedLogRecordException` ("undo needs the UndoInfo record").

**Locating the node** (`ApplyUndo`): the entry's page first (leaf, same objid, a node with the key AND the bookmark data when known AND in the wanted state: Insert family and Replace family act on a visible node, FlagDelete on a deleted one). If not found there (the page was split or merged since), the non-opaque leaf pages of the same objid in the overlay are searched in enumeration order
and the first node that matches key, bookmark data and state is used; then any node with the key (debug-reported). Not found is an error. With bookmark data the match is unambiguous in a non-unique tree; the enumeration order is only a fallback and was not shown to matter.
Undone entries: `undone` counter in RESULTS (8169 inserts, 7128 flag-deletes, 1578 replace-diffs, 695 delta64 in the suite).

### 6.6 Macros (MacroBegin 11, MacroCommit 12, MacroAbort 13)

- MacroBegin: opens a macro for the session with `Dbtime = u64 at 3`. Macros nest as a list; lookup is the newest open macro with that dbtime.
- Buffering (`source: logredo.cxx ErrLGRICheckRedoConditionInTrx 2878; inc/pib.hxx 623-630 FMacroGoing`): a node record (and Split2 / Merge2) is stored in the session's macro only when a macro with the SAME dbtimeAfter is open; otherwise it is applied at once. (An earlier version buffered every record while a macro was open; that was wrong and is gone.)
- MacroCommit: `ApplyMacro` (5.7, 5.8) when the session is past its first Begin; then the buffer is dropped (`logredo.cxx ErrLGRIRedoMacroOperation 10980`). MacroAbort: the buffer is discarded (never produced by the engine in the suite: U).
- A macro still open at the end of the log is dropped.

### 6.7 What is not undone, and why

Splits and merges are physical and committed with their macro; NewPage, FDP create/convert, EmptyTree are structural: kept. Delete (35) writes no version record: not undone (an inference confirmed by the suite: 55,968 Deletes, 0 mismatches). Undo (39) records are applied by 6.4a.

### 6.8 Transaction without a commit record

A session still at level > 0 at the end of the log is rolled back (2.5, 6.4). Evidence: with undo on, all 23 dirty cases match; replay without undo (`--noundo`) leaves 12 of the 68 cases with mismatches (RESULTS "Current status").

### 6.9 Negative controls

`--raw` (no replay) and `--noundo` (replay without undo) must FAIL where the replay or the undo matters: see RESULTS "Current status" for the exact output of the final build (raw: 23 dirty cases not OK; noundo: 12 not OK). They prove the replay and the undo are exercised.

## 7. Records ignored by design, and records the reader refuses

### 7.1 Ignored (no effect on page content or transaction state)

Section 1 lists every class with its reason. In words: padding and reserved types (0, 71, 75, 82-91); debug, trace, backup and restore bookkeeping (19-23, 42, 45, 46, 57, 59-61); file-size and free-page records (68 ExtendDB: pages beyond the end read as empty; 78/94/99 ShrinkDB: pages above the new end are free and
unreachable, a later reuse starts with NewPage; 81 TrimDB; 100/101 ExtentFreed: counters and RBS only); markers and callbacks (17/51 RecoveryUndo: position for online backup; 66 PagePatchRequest; 67/73 MacroInfo; 69 CommitCtx; 70/98 ScanCheck; 72 ReAttach; 74 FreeFDP; 79 CreateDBFinish; 92 SetDbVersion; 97 SignalAttachDb).
Each was checked against the redo switch in `logredo.cxx` (cited in `LogRecordTable.cs`). A type is Ignored only when the source shows no page write; "not fully read" types were not downgraded to Ignored.

### 7.2 Refused (NotImplemented: `EseUnsupportedLogRecordException`, the dirty database does not open)

- Records with a page or structure effect that this reader does not model: 64 Scrub, 65 PageMove, 96 RootPageMove, 54/55 PrepCommit/PrepRollback, Merge2 types 4 (EmptyTree merge) and 7 (PageMove), splitoper values other than 0-3, Merge2 flag combinations not listed in 5.8, FlagInsertAndReplaceData undo with a skipped page effect (6.5), log format 7.3704 (2.3a).
- Records the engine itself refuses or that are not records: 26-28 (old formats, JET_errBadLogVersion), 40/41/43/44 (obsolete SLV/ForceDetach), 3, 4, 47, 56, and 102 and above.
- Streams the reader cannot interpret: more than one usable checkpoint or log set (2.1), a record of an unknown dbid (2.7), a Split2/Merge2 outside a macro (2.4).
Every refusal carries the lrtyp, the log position and the reason. Corruption (`EseCorruptException`) is a separate error class: bad checksums, chain breaks, dbtime mismatch, impossible field values.

## 8. Evidence: final suite, strict comparison, residual differences, untested paths

### 8.1 Proof of the dbtime rule (`verify: redo_survey.py`)

The survey models the rule per page: the current dbtime starts at the disk dbtime (0 if zero or beyond the file); a reference is redone iff its dbtimeAfter > current; a redone test reference must have dbtimeBefore == current; new references (NewPage, CreateSEFDP) are always redone. Result on p4096/dirty (records after
the checkpoint): Insert 34103 records / 29847 redone, FlagDelete 213 / 211, Replace 4699 / 4668, ReplaceD 13 / 13, Delete 514 / 514, Delta 23 / 23, SetExternalHeader 37 / 36, CreateSEFDP 9, ConvertFDP2 5, Split2 8133, Merge2 4, NewPage 4097: 0 violations (the same in p8192, p16384, p32768).
A CreateSEFDP names its FDP parent page but does not change it (version 1 of the survey failed on that parent: the parent reference is not written).
The reader itself is checked by the regression below, which raises an error on any dbtime mismatch; none is raised.

### 8.2 The final suite

| Check | Result (final build) |
|---|---|
| `regress` over `sample\out` | 68 of 68 OK, 0 mismatches: 45 clean-read cases (the other engineer's clean and refusal cases included) and 23 dirty cases |
| Dirty cases (23) | `p4096/dirty`, `dirty2`, `dirty3`; `p8192/dirty`; `p16384/dirty`; `p32768/dirty`, `dirty3`; 16 `review_replay_*` (rand x4 page sizes incl. the duplicate-undo case, flaginsert at 4 and 32 KB, new table, new table with 700 rows, page reuse at 4 and 16 KB, merge type 6 at 4 and 16 KB, delete-all, two databases in one log set: each database replayed from the same logs) |
| Oracle | every dirty case has a sibling `_recovered\test.edb` from `esentutl -r`; `expected.json` is dumped from the recovered copy by the reader's clean path, never from the replay |
| Strict comparison (`ReplayStrict`, EseDump `strictcmp`, wired into `regress`) | 23 cases, 22,720 pages compared node by node, 0 non-benign differences; a non-benign difference makes `regress` report the case as not OK |
| Random workloads (DirtyLab: `rand` seeds 1-12, `newtable`, `flaginsert`, `reuse`, `merge`) at 4096, 8192, 16384, 32768 | 0 mismatches, 0 non-benign strict differences (`review\replay\batch3.txt`, `batch4.txt`) |
| Log corruption suite (ReplayLab `logtest`, 27 cases, 3 samples) | all pass: version/signLog/chain/foreign-file/abrupt-end/mid-log flip/torn tail with and without shadow/garbage after the tail/later position/stale sector/no checkpoint/two checkpoints |
| Log fuzz (ReplayLab `logfuzz`, 150 iterations each of byte, zero, trunc, hdr; dirty3 copy) | 0 hangs, 0 exceptions other than `EseCorruptException` / `EseUnsupportedException` / `EseUnsupportedLogRecordException` |
| Database fuzz (`EseDump fuzz`, 40 s, seed 7) | 4583 cases, 0 failures, 0 hangs, 0 failures outside the library |
| Negative controls | `--raw`: 45 of 68 OK, 23 not OK, 58,484 mismatches (every dirty case fails: replay matters everywhere); `--noundo`: 56 of 68 OK, 12 not OK, 50,455 mismatches (undo matters in 12 cases) |

Exact outputs are pasted in `reader\RESULTS.md` "Current status". Tools: `EseDump regress | strictcmp | fuzz`, `review\DirtyLab` (workload generator, process kill), `review\ReplayLab` (`logtest`, `logfuzz`, `ovldiff`, `loggen`).

### 8.3 Strict comparison method

For every page of the recovered file (pages 1 ..), the replayed page (overlay, else the file page) is compared field by field: dbtime, flags (bits 0x18000 masked), objid, prev/next, external header, node count, and per node key, data, deleted bit and version bit.
Every overlay page is also serialised and read back (3.2) and must give the same nodes and flags. A page that is empty on both sides is skipped; an opaque page is compared by objid only (5.10). A difference is failed unless it falls in a benign category (8.7).

### 8.4 Per-record statistics

`regress` writes `<case>.json.replay.txt` with one row per lrtyp: seen, applied, skippedDbtime, consumedByMacro, spaceOnly, preimage, newPageOnly, ignored, unimplemented, undone. Totals over the 23 dirty cases are in the evidence column of section 1 (`unimplemented` is 0 in every case).
Split2 types seen: Vertical, Right, Append with splitoper 0, 1, 2, 3; Merge2 types 1, 2, 5, 6; the before-image path (Xpress flags 0x2, Xpress + dehydrated 0x3) is used in the original sets.

### 8.5 Page-level residuals

Replaced by 8.7 (the strict comparison replaces the old `pagediff` of five sets and its seven differing pages).

### 8.6 Untested paths (the code exists; the engine did not produce the record in any test)

Merge2 type 3 (PartialRight); MacroAbort (13); BeginDT (53), Refresh (10), Init/Term (1, 2), RecoveryQuit (18, 52, 80), DetachDB (16); a dehydrated-only before image (flags 0x1); the "page newer than the log" error (positive case); the torn tail of a real power-loss crash (the rules are tested by mutating engine-written logs);
page size 2048 (the generator could not create one); undo of an unknown entry. Paths that REFUSE: section 7.2.

### 8.7 Residual differences versus real recovery (all proven benign, counted in every strict run)

| Category | Count over 23 cases | Explanation |
|---|---|---|
| Non-root tag 0 prefix choice | 1394 pages | The engine's choice of the key prefix stored in tag 0 differs from `ChooseTag0`; the keys and data of every node are identical (compared in full). A ROOT page's external header must match exactly: a difference is a failure |
| Engine dbtime ahead of the replay's | 616 | The engine's recovery does work the logical replay does not repeat (version-store cleanup and the page writes of its own rollback at the end of recovery bump the page dbtime). The reader's dbtime ahead of the engine's is a failure |
| Node version bit (fNDVersion, 0x1) | 343 nodes | The bit records that the engine's version store still holds a version for the node at the end of recovery; it is state of the version store, not logical content (the engine's Replace never clears it, `node.cxx ErrNDReplace 1659-1748`). The deleted bit is compared strictly |
| Page flag 0x2000 (fPageNewChecksumFormat) | 22 pages | Set by the engine when it flushes a page in the ECC format (`cpage.hxx 703`); no log record carries it. It selects the checksum format only for pages read from the file; overlay pages are not verified, so it has no read effect |
| Space trees (opaque pages) | 17 pages | Not reproduced (5.10); identity checked |
| Layout, cbFree, cbUncommittedFree | all replayed pages | Pages are re-serialised from the node list (3.2): compacted layout, no free-space accounting |

Anything else is a failure and fails `regress`.

## 9. C# design (the real reader)

Assembly `EseReader`. Flow for a dirty database:

```
EseDatabase.OpenWithReplay(path, undo)                      // EseDatabase.cs (partial class; replay hooks in Redo\EseDatabase.Replay.cs)
  DatabaseHeader.Read(handle, allowDirty: true)              // dbstate 2 or 3
  if DbState == 2: RedoEngine.Run(db, dir, overlay, undo)    // Redo\RedoEngine.cs
      db.ReadHeaderCopyForReplay()                           // signDb, signLog
      checkpoint election (ReplayHeader.ReadCheckpoint)      // Log\Checkpoint.cs      (2.1)
      LogStream.Open(dir, base, signLog)                     // Log\LogStream.cs: header validation, foreign files (2.3a)
      foreach LogStream.ReadFrom(start, LGenMaxRequired)     // chain, sector scan, fragments (2.2, 2.3)
        RedoEngine.Process(rec)                              // dispatch (2.4)
          ApplyNodeOp / ApplyMacro -> RedoLevel, RedoParentPointer, ApplyMerge
          ApplyNewPage, ApplyCreateSEFDP, ApplyCreateMEFDP, ApplyConvertFDP2, ApplyEmptyTree, ApplyRedoUndo
          ReplayDiff.Apply; DecodePreimageBytes -> EseCompression.Decompress
      RedoEngine.Finish -> UndoOpenSessions -> ApplyUndo
  EseCatalog.Load(db)                                        // reads the catalog through the overlay
```

| Class | File | Role |
|---|---|---|
| `EseDatabase` | EseDatabase.cs, Redo\EseDatabase.Replay.cs | open with replay; `ReadPage` consults the overlay; `LoadPageForReplay`; `ReadHeaderCopyForReplay` |
| `ReplayHeader`, `CheckpointInfo` | Log\Checkpoint.cs | checkpoint read, with SignLog |
| `LogStream`, `LogHeader`, `LogAttach`, `LgPos`, `LogRecord` | Log\LogStream.cs | generation files, header validation, chain, sector scan, fragments |
| `LogRecordSize`, `LogChecksum` | Log\ | record length rule; legacy and ECC checksums |
| `RedoEngine` (+ `Session`, `Macro`, `SplitLevel`, `MergeLevel`, `UndoEntry`) | Redo\RedoEngine.cs | dispatch, macros, split/merge, undo, databases, end of log |
| `LogRecordTable` | Redo\LogRecordTable.cs | classification of every lrtyp (section 1) |
| `PageOverlay`, `PageImage`, `PageNode` | Redo\PageImage.cs | node-list model; `FromBytes`, `ToBytes`, `ChooseTag0`, `ChooseTag0Thorough` |
| `ReplayDiff` | Redo\ReplayDiff.cs | ReplaceD diffs |
| `ReplayStrict` | EseDump\ReplayStrict.cs | strict comparison (tool, not part of the library) |

Invariants: pages are read from the file once; every change goes to the overlay; the file is opened read-only (FileShare.ReadWrite); no output file is written; errors stop the replay (`EseCorruptException`, `EseUnsupportedException`, `EseUnsupportedLogRecordException`), except the pagediff debug mode (`RedoEngine.AllowPartial`, a static flag).

## 10. Open questions and statements not confirmed

1. Delete (35): no undo entry is made (inference from the redo code; no version record). Confirmed by outcome only (55,968 Deletes, 0 mismatches).
2. Redo maps (`ErrLGIVerifyRedoMapForIfmp 13480`, `ErrLGRIClearRedoMapDbtimeRevert 2209`): not modelled; the cases `P < B` (page behind: the engine marks the page bad and skips) and `P > B` are one error here.
3. Merge rules for flag-deleted nodes (`BTIMergeDeleteFlagDeletedNodes`): the reader does not move them; consistent with all merges in the suite (types 1, 2, 5, 6).
4. ErrNDDelta overflow and clamping: the reader wraps (unchecked). The source body was not read.
5. ErrNDSetExternalHeader validation against node prefixes (`node.cxx 2573`): not read; bytes are copied.
6. Space maps (SPI, extent lists, space header bytes beyond the 16-byte root SPACE_HEADER): not reproduced (5.10).
7. Scrub bodies (`ErrNDScrubOneUsedPage`, `ErrNDScrubOneUnusedPage`): the SCRUBOPER list and fill bytes are in `node.cxx 2793-2870`; not verified by any sample.
8. PageMove, RootPageMove, EmptyTree merge: the steps were read in the redo driver only (12).
9. `lGenMinRequired` is used only as the bound for a checkpoint-less start (2.1); whether a missing generation below it is harmless is not checked otherwise.
10. Begin levels for clevels > 0 (`from + clevels`) follow the engine source; the suite has Begin/Commit at several levels.
11. The undo lookup fallback order (6.5) is the overlay enumeration order; shown not to matter in the suite.
12. fPageNewChecksumFormat for a replayed page (8.7): no read effect, not investigated further.
13. A catalog discrepancy observed once during the review (finding 16 / F11 of REVIEW_replay.md) could not be reproduced with an engine-written database and is not explained.

## 11. Source functions cited

| Source (N:\refs\esent\ref\ese-src\dev\ese\src) | Function or enum | Used for |
|---|---|---|
| _log\logredo.cxx 14031, 14080, 15170-15215 | ErrLGRRedo, LGFakeCheckpointToLogFile | redo start; checkpoint-less start (2.1) |
| _log\log.cxx 1019-1070, 2570-2590 | ErrLGICheckVersionCompatibility, checkpoint read and signature | log version (2.3a), checkpoint (2.1) |
| _log\logredo.cxx 4345, 4417-4465, 4530 | log chain, abrupt end | 2.2 |
| _log\logredo.cxx 336-440, 6345-6348 | FLGNeedRedoCheckDbtimeBefore, FContainsDataFromFutureLogs | dbtime rule, page newer than log (2.6) |
| _log\logredo.cxx 2896-2905, 2878 | ErrLGRICheckRedoCondition(InTrx) | gating and macro buffering (2.4, 6.6) |
| _log\logredo.cxx 3027, 3112, 3267, ver.cxx 7076 | ErrLGRIRedoNodeOperation, Undo case, VERRedoPhysicalUndo | node ops (5.1), Undo (6.4a) |
| _log\logredo.cxx 2329-2379, tm.cxx 117-122 | ErrLGRIEndEverySession, ErrLGRIEndAllSessions, ErrIsamEndSession | end of log (2.5, 6.4) |
| _log\logredo.cxx 7014, 7087, 7152-7180 | Begin, Commit, Rollback cases | 6.2-6.4 |
| _log\logredo.cxx 12727, 12987, 13097 | CreateDB, AttachDB, DetachDB | 2.7 |
| _log\logredo.cxx 10980 | ErrLGRIRedoMacroOperation | 6.6 |
| _log\logredo.cxx 10279, 8670, 7918; 10141, 8617, 8214 | Split and Merge redo | 5.7, 5.8 |
| _log\logredo.cxx 7868 | ErrLGIDecompressPreimage | 5.9 |
| _log\logredo.cxx 881, 9083, 6546, 6463, 6624, 6720, 6800-6835 | NewPage, FDP pages, ConsumePreInitPage, ConvertFDP | 5.5, 5.6 |
| _log\logredo.cxx 2943-3015, 3785-3796 | FreeEmptyPages, NDSetEmptyTree | 5.8a |
| _log\logredo.cxx 7193, 7394-7397 | old record refusal | 7.2 |
| _log\logredo.cxx 3882, 7215, 9141-9310, 10900, 11108, 11412, 11497, 7517-7650, 12495-12557, 13210-13275 | Scrub, RootPageMove, PageMove, ShrinkDB, TrimDB, ExtentFreed, callbacks, backup records | classification (7) |
| ver.cxx 6836, 6911, 6976, 7006, 8237-8360 | ErrVERIUndo*Physical, ErrVERRollback | undo (6.4, 6.5) |
| bt.cxx 11812, 11991, 12191, BTISplitFixSiblings | BTIPerformSplit, BTIInsertPgnoNewAndSetPgnoSplit, BTISplitMoveNodes | 5.7 |
| bt.cxx 16203, 16250-16420, 16461, 17033 | BTIPerformMerge, BTIPerformOneMerge, BTIChangeKeyOfPagePointer, BTIMergeFixSiblings | 5.8 |
| btsplit.hxx (SPLITTYPE, SPLITOPER, MERGETYPE, 250-290) | enums; FBTISplitPageBeforeImageRequired | 5.7, 5.8 |
| logapi.hxx 369-374, 829, 873, 926, 954, 1012, 1286, 1320 | LRPAGE_ flags, LRUNDOINFO, LRSPLIT(NEW), LRMERGE(NEW), LRCREATESEFDP, LRCONVERTFDP | layouts |
| logdiff.cxx 1150 | ErrLGGetAfterImage | 5.3 |
| node.cxx 1659-1748, 1792, 2793-2870 | ErrNDReplace, ErrNDFlagInsert, scrub | 5.2, 8.7, 12 |
| cpage.cxx 5934-5990, 2667, 2215; cpage.hxx 696, 703 | RehydratePage, LoadDehydratedPage, ConsumePreInitPage flags; flag bits | 5.9, 5.6, 8.7 |
| compression.cxx 3090, 3117 | ErrPKDecompressData | Xpress decode (not ported; 5.9) |
| space.cxx 2894, 3493, 3736, 3760 | SPICreateExtentTree, SPIConvertCalcExtents, SPIConvertUpdateFDP, SPIPerformConvert | space trees (5.6, 5.10) |

## 12. What a driver author must still implement for real-world databases (ranked by likelihood)

The reader above is complete for databases produced by ordinary use of the engine at the four supported page sizes with the current log format. A driver (or a rewrite) meant for arbitrary real-world dirty databases must still handle, most likely first:

1. **Space-tree redo** (needed by any consumer that allocates pages or reports free space; not by a row reader). Implement `SPIConvertCalcExtents`, `SPIPerformConvert`, `SPICreateExtentTree`, the split buffer and the CSPExtentNodeKDF key and data formats (5.10), so that OE/AE pages are real and rule 2 of 5.10 can be dropped.
2. **Online defragmentation and shrink records: PageMove (65) and RootPageMove (96)**, and Merge2 types 4 (EmptyTree) and 7 (PageMove). Produced by online defragmentation / DB shrink (Exchange, AD, newer Windows components). Steps: `logredo.cxx 7215, 9141-9310, 10900`; parent pointer update and sibling links must follow.
3. **Scrub (64)** (Exchange and any instance with unused-space zeroing): per node, deleted-node data is overwritten and the version bit cleared (`SCRUBOPER` list, `node.cxx 2793-2870`); unused pages are emptied. Needed to keep the dbtime chain of scrubbed pages (later records on them check dbtimeBefore).
4. **UndoInfo adoption for FlagInsertAndReplaceData (31)** with two rceids when the page effect was skipped (6.5), and a second look at any versioned operation kind the engine adds.
5. **Older log formats**: 7.3704 logs (Exchange 2000/2003 era, `ENABLE_LOG_V7_RECOVERY_COMPAT`), PrepCommit/PrepRollback (54, 55), old Split/Merge/ConvertFDP records are refused by the engine itself (26-28).
6. **Merge2 type 3 (PartialRight) and MacroAbort (13)**: implemented but never exercised by an engine-written log; a test needs a workload that produces them.
7. **Redo maps** (`P < B` with a bad-dbtime page, `P > B`): the reader fails; a driver that wants to continue past a damaged log tail must model the redo map.
8. **Multiple log sets / instances in one directory**: more than one usable checkpoint or matching log set is refused; a driver needs an explicit set selection.
9. **Per-database diagnostics instead of the legacy static counters** (`EseStats`, `RedoEngine.AllowPartial`): an API cleanup, not a correctness item.
10. **A power-loss tail test**: the torn-tail and shadow rules (2.3b) were tested by mutation of engine-written logs; confirm on a real torn write.
11. **Page size 2048**, encrypted or externally compressed pages in logs: no sample.

## 13. Change log

- 2026-12-08 (this version, replay review fix pass): body rewritten to the final rules. Corrected: root flags and SPACE_HEADER of Create/Convert FDP (5.6); bookmark-data undo matching, UndoInfo adoption, Delta key from the record (5.2, 6.5); uncapped tag-0 prefix and compression only for prefixes > 2 (3.2); split operation 3 (5.7);
  opaque rules (5.10); log header validation, chain, sector scan and torn tail (2.2, 2.3); checkpoint fallback (2.1); page newer than the log (2.6); multi-database logs (2.7); macro buffering by dbtime (6.6); Rollback as a count (6.4); Undo (39) and EmptyTree (48) (6.4a, 5.8a); Merge types 3 and 6 (5.8);
  record table regenerated (section 1); evidence replaced by the final suite and the strict comparison (section 8); sections 12 (driver author list) and 13 added. The five-sample statistics of version 2 were removed.
- 2026-12-07 (version 2): rewrite from the working reader; reader reproduced the five dirty samples with 0 mismatches.
- Version 1: `redo_v1_superseded.md`.
