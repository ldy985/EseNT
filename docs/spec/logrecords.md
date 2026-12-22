# ESE transaction log RECORDS (logrecords area)

**Status (2026-12-08, final).** The body states the final rules; the change log is at the end of the file. Column "reader (final)" of table 3.1 is generated from the reader's `LogRecordTable` (`EseDump lrtyp`) and agrees with `redo.md` section 1: Implemented (page effect), Ignored (no page content; reasons in `redo.md` section 7), NotImplemented (the reader refuses the record). Types 76 and 77 are fragment pieces of the log framing: they are reassembled at stream level (section 6.3) before any record is interpreted, so the redo engine never sees them. Layouts the replay relies on: LRFLAGINSERT (30) cbKey @0x2C, cbData @0x2E, key @0x30; LRFLAGINSERTANDREPLACEDATA (31) key @0x34; LRDELTA (37) key @0x36; LRDELTA64 (93) key @0x3A; LRUNDOINFO (36) key @0x38, bookmark data after the key; Split2 (62) `splittype` 0 Vertical, 1 Right, 2 Append (section 4.2).

Scope: the byte layout and byte size of every log record type (lrtyp 0..101), the variable parts
(insert/replace/diff/split/merge/page-move trailers, page preimage compression flags), record
fragmentation, a complete size function (CbLGSizeOfRec), and a reader-action marking per type.
Record SEMANTICS (what redo/undo does to pages) are the `redo` worker's area; this file marks only
whether a content-building reader must act on a type.

Sources: public source `N:\refs\esent\ref\ese-src\dev\ese\src` (Aug 2022, log 8.130.280). Binary:
esent.dll 10.0.26100 (format 9620, log 8.130.280; IDA database). The log container is in
`findings\logfile.md` (LGPOS, segments, sector walk); this file starts where that one stops.

Tags: **SRC** = source only. **BIN-OK** = checked in the binary (IDA address given). **SMP** = verified on
the 148 ground-truth logs by `verify\logrecords_verify.py` (output `verify\out\logrecords_verify_output.txt`).
Anything without a tag is a read-of-source with no check; see section 9.

## 1. Summary

- Every record starts with a 1-byte `lrtyp` (LRTYP = BYTE, `logapi.hxx:107`). lrtypMax = 102; values 0..101
  are used; 40, 41, 43, 44, 47, 56 are obsolete/unused (not sizable). Record size is `CbLGSizeOfRec`
  (`logread.cxx:3192`): a fixed size from table `mplrtyplrd` if non-zero, otherwise a per-type rule that reads
  one or more length fields inside the record. **BIN-OK** (`CbLGSizeOfRec @0x180006420`, `CbLGFixedSizeOfRec @0x1800034B8`).
- Fixed tables: the source `mplrtyplrd` (cb) and `mplrtypn` (structure size) agree with the binary for all
  102 entries except lrtyp 42 (LRCHECKSUM: binary 22, source 0 because `ENABLE_LOG_V7_RECOVERY_COMPAT` is off).
  **BIN-OK, SMP** (section 4.1, verifier section A).
- The size walk, with the rules in section 4.3, reproduces every record boundary of all 148 sample logs:
  723,411 records, per-type counts equal to esentutl /v, every esentutl record start reached, and the walk
  ends at the same first non-VALID sector as esentutl "Last Lgpos" (148/148). **SMP**. In the samples the first non-VALID sector is always empty or the first BAD one at the end; the reader rule for BAD sectors, shadow repair and garbage after the tail is in logfile.md section 8 (a BAD sector without a valid shadow is an error, only an empty sector ends the data).
- Page-oriented records (node ops, NewPage, Split2, Merge2 headers, UndoInfo, SetExternalHeader, Delta,
  ReplaceD diffs) decode to the same pgno, dbtime, dbtimeBefore, trxBegin0, level, procid, dbid, iline,
  objid, rceid, flags, lengths and payload bytes that esentutl prints, with 0 mismatches. **SMP** (section 9).
- Fragmentation: a record larger than the space left in a segment is split as LRFRAGMENTBEGIN (76) at the end of
  one sector and LRFRAGMENT (77) records starting at offset 40 of the following sectors. 27,910 logical records
  were reassembled in the samples; each reassembled length equalled the declared total. **SMP** (section 6).
- Variable payloads: Replace diff (`DIFFHDR` 2 bytes for page size <= 8 KB, `DIFFHDR2` 3 bytes above), split/merge
  page preimages with the DEHYDRATED (0x1) and XPRESS (0x2) flags. Lengths are checked in the samples (196 compressed
  preimages); the reader decodes both (XPRESS with its own decoder, dehydrated pages rehydrated as CPAGE::RehydratePage does; redo.md 5.9). Section 10 lists what is still open.
- Reader rule: a content-building reader must act on page-change records (P/S in section 3.1); transaction
  control (T) decides which changes are committed; undo information (U) is applied when a transaction rolls back
  or when a macro is incomplete (redo.md section 6). The act column is the generic legend; the column "reader (final)" is what the reader does with each type.

## 2. Reader action legend (used in section 3.1)

| Code | Meaning for a reader that wants the post-recovery logical contents |
|---|---|
| P | page content change: must be applied (through the redo worker) to the page named in the record |
| S | space/tree structure change (FDP create/convert, split, merge, page move, extent free): apply via redo worker |
| U | undo information: only used to roll back an uncommitted operation; not applied to build committed content |
| T | transaction / macro control: needed to decide which P/S/U records are committed or rolled back |
| D | database or log lifecycle (attach/detach/create/shrink/version/backup/init/term): handled by the database layer |
| I | ignorable for content (padding, debug, scan check, transport fragments, diagnostics) |

## 3. Record type table (lrtyp 0..101)

### 3.1 All types

- Name = `SzLrtyp` (`ese\logapi.cxx`) as printed by esentutl; "(none)" = no `SzLrtyp` case.
- `cb` = `mplrtyplrd` (source) / binary `word_1803C87F0 & 0x7FFF` (identical except 42). 0 = variable.
- `fixed` = `mplrtypn` (sizeof of the fixed structure; binary `word_18035AC40`, identical except 42).
- `size` = total record length (section 4.3 rule). "var" = the rule reads length fields.
- `samples` = number of records of this type in the 148 sample logs (walk = esentutl count, SMP). Fragmented
  records count under their logical type.

| lrtyp | name | cb | fixed | size (total bytes) | category | samples | act | reader (final) |
|---|---|---|---|---|---|---|---|---|
| 0 | NOP | 1 | 1 | 1 | segment fill (never a record; 0x00 = fill) | 0 | I | Ignored |
| 1 | Init | 568 | 568 | 568 | log init (legacy) | 0 | D | Implemented |
| 2 | Term | 18 | 18 | 18 | termination (legacy) | 0 | D | Implemented |
| 3 | MS | 9 | 9 | 9 | multi-sector flush marker | 0 | I | NotImplemented |
| 4 | End | 1 | 1 | 1 | end of generation / fill | 0 | I | NotImplemented |
| 5 | Begin | 4 | 4 | 4 | transaction begin | 173224 | T | Implemented |
| 6 | Commit | 4 | 4 | 4 | transaction commit to level | 174608 | T | Implemented |
| 7 | Rollback | 4 | 4 | 4 | rollback to level | 0 | T | Implemented |
| 8 | Begin0 | 8 | 8 | 8 | begin with trxBegin0 | 1817 | T | Implemented |
| 9 | Commit0 | 8 | 8 | 8 | commit with trxCommit0 | 1812 | T | Implemented |
| 10 | Refresh | 7 | 7 | 7 | unused in samples | 0 | T | Implemented |
| 11 | McroBegin | 11 | 11 | 11 | macro (multi-page atomic group) begin | 15244 | T | Implemented |
| 12 | McroComit | 11 | 11 | 11 | macro commit | 15244 | T | Implemented |
| 13 | McroAbort | 11 | 11 | 11 | macro abort | 0 | T | Implemented |
| 14 | CreateDB | 0 | 43 | 43 + cbPath + (flags&4 ? 4 : 0) | database create | 8 | D | Implemented |
| 15 | AttachDB | 0 | 75 | 75 + cbPath | database attach | 0 | D | Implemented |
| 16 | DetachDB | 0 | 7 | 7 + cbPath | database detach | 4 | D | Implemented |
| 17 | RcvUndo | 1 | 1 | 1 | recovery undo marker | 0 | T | Ignored |
| 18 | RcvQuit | 18 | 18 | 18 | recovery quit (legacy) | 0 | D | Implemented |
| 19 | FullBkUp | 0 | 3 | 3 + cbPath | full backup (legacy) | 0 | D | Ignored |
| 20 | IncBkUp | 0 | 3 | 3 + cbPath | incremental backup (legacy) | 0 | D | Ignored |
| 21 | JetOp | 4 | 4 | 4 | debug op marker (fDebugOnly) | 0 | I | Ignored |
| 22 | Trace | 0 | 5 | 5 + le_cb | trace text (fDebugOnly) | 48 | I | Ignored |
| 23 | ShutDown | 1 | 1 | 1 | shutdown mark | 8 | D | Ignored |
| 24 | CreateMEFDP | 56 | 56 | 56 | create multi-extent FDP ("Create M") | 40 | S | Implemented |
| 25 | CreateSEFDP | 48 | 48 | 48 | create single-extent FDP ("Create S") | 72 | S | Implemented |
| 26 | ConvertFDP (obsolete) | 0 | 60 | 60 | convert FDP (obsolete, LRCONVERTFDP_OBSOLETE) | 0 | S | NotImplemented |
| 27 | Split (old) | 0 | 102 | 102 + cbPrefixSplitOld + cbPrefixSplitNew + cbKeyParent | page split (old form, no preimage) | 0 | S | NotImplemented |
| 28 | Merge (old) | 0 | 88 | 88 + cbKeyParentSep | page merge (old form) | 0 | S | NotImplemented |
| 29 | Insert | 0 | 50 | 50 + cbSuffix + cbPrefix + cbData | node insert | 249624 | P | Implemented |
| 30 | FlagInsert | 0 | 48 | 48 + cbKey + cbData | node insert, flagged (versioned) | 0 | P | Implemented |
| 31 | FlagInsertAndReplaceData | 0 | 52 | 52 + cbKey + cbData | insert flagged + replace data | 4 | P | Implemented |
| 32 | FlagDelete | 44 | 44 | 44 | node flag-delete (versioned) | 1933 | P | Implemented |
| 33 | Replace | 0 | 50 | 50 + (cb & 0x7FFF) | node replace, full after image | 19541 | P | Implemented |
| 34 | ReplaceD | 0 | 50 | 50 + (cb & 0x7FFF) | node replace, diff against before image | 104 | P | Implemented |
| 35 | Delete | 44 | 44 | 44 | node delete | 3119 | P | Implemented |
| 36 | UndoInfo | 0 | 56 | 56 + bkKey + bkData + cbData | deferred before-image (undo) | 3980 | U | Ignored |
| 37 | Delta | 0 | 54 | 54 + bkKey + bkData | delta on a LONG counter (LRDELTA32) | 184 | P | Implemented |
| 38 | SetExtHeader | 0 | 46 | 46 + cbData | set external header (tag 0) | 287 | P | Implemented |
| 39 | Undo | 0 | 51 | 51 + bkKey + bkData | undo operation (rollback) | 0 | U | Implemented |
| 40 | SLVPageAppend (obsolete) | 0 | 0 | not sizable | obsolete SLV | 0 | I | NotImplemented |
| 41 | SLVSpace (obsolete) | 0 | 0 | not sizable | obsolete SLV | 0 | I | NotImplemented |
| 42 | Checksum | 0 (src) / 22 (bin) | 0 (src) / 22 (bin) | 22 | v7 checksum framing; binary has it enabled | 0 | I | Ignored |
| 43 | SLVPageMove (obsolete) | 0 | 0 | not sizable | obsolete | 0 | I | NotImplemented |
| 44 | ForceDetachDB (obsolete) | 0 | 0 | not sizable | obsolete | 0 | I | NotImplemented |
| 45 | ExtRestore | 0 | 3 | 3 + cbInfo | external restore marker | 0 | D | Ignored |
| 46 | Backup (obsolete) | 0 | 5 | 5 + cbPath | backup (obsolete) | 0 | D | Ignored |
| 47 | UpgradeDB | 0 | 0 | not sizable | unused | 0 | I | NotImplemented |
| 48 | EmptyTree | 0 | 46 | 46 + cbEmptyPageList | empty tree (page list) | 0 | S | Implemented |
| 49 | Init2 | 576 | 576 | 576 | log init with logtime (first record of a new log) | 12 | D | Implemented |
| 50 | Term2 | 26 | 26 | 26 | termination with logtime | 8 | D | Implemented |
| 51 | RcvUndo2 | 9 | 9 | 9 | recovery undo marker with logtime | 0 | T | Ignored |
| 52 | RcvQuit2 | 26 | 26 | 26 | recovery quit with logtime | 0 | D | Implemented |
| 53 | BeginDT | 8 | 8 | 8 | begin (DT variant; same layout as Begin0) | 0 | T | Implemented |
| 54 | PrepCommit | 0 | 7 | 7 + le_cbData | prepare-to-commit (2PC) | 0 | T | NotImplemented |
| 55 | PrepRollback | 0 | 3 | **not sizable by CbLGSizeOfRec** (fixed structure is 3) | prepare-to-rollback | 0 | T | NotImplemented |
| 56 | DbList | 0 | 0 | not sizable | unused | 0 | I | NotImplemented |
| 57 | ForceWriteLog | 3 | 3 | 3 | force log write | 0 | I | Ignored |
| 58 | ConvertFDP2 | 68 | 68 | 68 | convert FDP (current form) | 36 | S | Implemented |
| 59 | ExtRestore2 | 0 | 3 | 3 + cbInfo | external restore marker (wide) | 0 | D | Ignored |
| 60 | Backup2 | 0 | 35 | 35 + cbPath | backup record (LRLOGBACKUP) | 0 | D | Ignored |
| 61 | ForceLogRollover | 0 | 5 | 5 + le_cb | force log rollover (LRTRACE layout) | 0 | I | Ignored |
| 62 | Split2 | 0 | 110 | 110 + cbPrefixSplitOld + cbPrefixSplitNew + cbKeyParent + cbPageBeforeImage | page split with preimage | 30220 | S | Implemented |
| 63 | Merge2 | 0 | 96 | 96 + cbKeyParentSep + cbPageBeforeImage | page merge with preimage | 260 | S | Implemented |
| 64 | Scrub | 0 | 54 | 54 + cbData | scrub (unused-space clearing / checks) | 0 | P | NotImplemented |
| 65 | PageMove | 0 | 96 | 96 + cbPageHeader + cbPageTrailer | page move (copy of a whole page) | 0 | S | NotImplemented |
| 66 | PagePatchRequest | 46 | 46 | 46 | request to patch a page (no content) | 0 | I | Ignored |
| 67 | MacroInfo | 0 | 5 | 5 + 4*n (n = Cb/4 pgnos) | macro page list (LRIGNORED) | 15244 | T | Ignored |
| 68 | ExtendDB | 0 | 5 | 10 (LRIGNORED Cb=5) | database extended to pgnoLast | 68 | D | Ignored |
| 69 | CommitCtx | 0 | 5 | 5 + Cb (LRCOMMITCTX: 3 + ctx) | commit context (LRIGNORED) | 0 | T | Ignored |
| 70 | ScanCheck (legacy) | 0 | 5 | 44 (LRIGNORED Cb=39) | page scan check (legacy) | 0 | I | Ignored |
| 71 | NOP2 | 0 | 5 | 5 + Cb | padding record with length (esentutl prints Cb) | 1344 | I | Ignored |
| 72 | ReAttach | 0 | 5 | 50 (LRIGNORED Cb=45) | re-attach database | 0 | D | Ignored |
| 73 | MacroInfo2 | 0 | 5 | 10 + 4*cpgno | macro page list with dbid (LRMACROINFO2) | 0 | T | Ignored |
| 74 | FreeFDP | 0 | 5 | 15 (LRIGNORED Cb=10) | free FDP (LRFREEFDP) | 0 | S | Ignored |
| 75 | Ignored9 | 0 | 5 | 5 + Cb | ignorable (reserved) | 0 | I | Ignored |
| 76 | FragmentBegin | 0 | 7 | 7 + le_cbFragmentSize (fragment piece) | transport: start of split record | (logical) | I | stream level (reassembled) |
| 77 | Fragment | 0 | 3 | 3 + le_cbFragmentSize (fragment piece) | transport: continuation | (logical) | I | stream level (reassembled) |
| 78 | ShrinkDB | 0 | 10 | 10 | shrink database | 0 | D | Ignored |
| 79 | CreateDBFinish | 4 | 4 | 4 | create-db finish | 8 | D | Ignored |
| 80 | RecoveryQuitKeepAttachments | 26 | 26 | 26 | recovery quit, keep attachments | 0 | D | Implemented |
| 81 | TrimDB | 0 | 10 | 10 | trim database (zero pages) | 0 | D | Ignored |
| 82..91 | Ignored10..Ignored19 | 0 | 5 | 5 + Cb (LRIGNORED) | ignorable reserved slots | 0 | I | Ignored |
| 92 | SetDbVersion | 14 | 14 | 14 | set database version | 8 | D | Ignored |
| 93 | Delta64 | 0 | 58 | 58 + bkKey + bkData | delta on a LONGLONG counter | 0 | P | Implemented |
| 94 | ShrinkDB2 | 10 | 10 | 10 | shrink database (v2) | 0 | D | Ignored |
| 95 | NewPage | 20 | 20 | 20 | new page allocated (formatted) | 15298 | P | Implemented |
| 96 | RootPageMove | 16 | 16 | 16 | root page move (no data) | 0 | S | NotImplemented |
| 97 | SignalAttachDb | 2 | 2 | 2 | attach signal | 0 | D | Ignored |
| 98 | ScanCheck2 | 27 | 27 | 27 | page scan check (no content change) | 0 | I | Ignored |
| 99 | ShrinkDB3 | 18 | 18 | 18 | shrink database (v3) | 0 | D | Ignored |
| 100 | ExtentFreed | 11 | 11 | 11 | extent freed | 0 | S | Ignored |
| 101 | ExtentFreed2 | 19 | 19 | 19 | extent freed (with dbtime) | 0 | S | Ignored |

Notes on the table:
- Samples have 723,411 records in total (section 9). Types 0-4, 7, 10, 13, 15, 17-21, 26-28, 30, 39-48, 51-57, 59-61, 64-66, 69-70, 72-75, 78, 80-91, 93-94, 96-101 are absent from the samples (census in verify\out\logrecords_verify_output.txt, section E; 76 and 77 are fragment records, counted separately). Type 23 is present (8 records). Their sizes are from source and binary tables only (verified against the binary table, not by walk).
- Types 36 (UndoInfo) and 39 (Undo): UndoInfo has no page effect (class Ignored) but supplies the key, bookmark data and before image of an operation whose page effect was skipped (redo.md 6.5); Undo (39) is the physical undo of one RCE, dbtime-gated (redo.md 6.4a).
- Type 55 has no size rule (table 0, no switch case) in source and in binary. A reader that meets it cannot size it with CbLGSizeOfRec; the fixed structure is 3 bytes (`LRPREPROLLBACK`, `logapi.hxx:1466`). Not in samples; treat as UNKNOWN until seen.
- Type 42 differs: binary enables the v7 `LRCHECKSUM` (22 bytes, layout in section 4.4). A reader of this engine's 8.x logs will not meet it (`ENABLE_LOG_V7_RECOVERY_COMPAT` off in source; no samples).

## 4. Sizes and fixed tables

### 4.1 Fixed tables: source vs binary (requested item: dump of all 102 entries)

Binary tables read from the IDA bytes table (`verify\out\logrecords_ida_bytes.txt` = `word_18035AC40`, 204 bytes;
`verify\out\logrecords_ida_bytes2.txt` = `word_1803C87F0`, 204 bytes). The source values are the `sizeof` expressions
of `mplrtypn` and `mplrtyplrd` (`logread.cxx:3057` and `:3530`), derived by hand from the field lists in `logapi.hxx`
(no compiler was run; the static_asserts at `logapi.hxx:781-783` for LRDELTA32 = 54 and LRDELTA64 = 58 agree).

| Table | Entries compared | Differences |
|---|---|---|
| mplrtypn / `CbLGFixedSizeOfRec` (binary `word_18035AC40`) | 102 | lrtyp 42: source 0, binary 22 |
| mplrtyplrd / `CbLGSizeOfRec` (binary `word_1803C87F0 & 0x7FFF`) | 102 | lrtyp 42: source 0, binary 22 |

Binary cross-check of `CbLGSizeOfRec` (`decomp\180006420.c`, BIN-OK): the table is read as 15-bit signed
(`(__int16)(2*w) >> 1`); if non-zero it is the size. Otherwise a switch on lrtyp gives the variable rules. The
binary formulas were read case by case and agree with the source formulas in section 4.3 for every case that has
a length field (cases 14, 15, 16, 19, 20, 22, 27, 28, 29, 30, 31, 33, 34, 36, 37, 38, 39, 45, 46, 48, 54, 59-61,
62, 63, 64, 65, 67-77, 82-91, 93). Lrtyp 55 is absent from the switch (returns 0), as in the source.
Source `CbLGSizeOfRec` returns 0 for 40, 41, 43, 44, 47, 55, 56 (no rule). Lrtyp >= 102 returns 0 (BIN-OK `if (type >= 0x66) return 0`).

### 4.2 Shared base layouts (all offsets from the start of the record; little-endian)

LR (`logapi.hxx:284`): `lrtyp` u8 at 0x00.

LRPAGE_ (`logapi.hxx:376`), size 32:

| Off | Size | Type | Name | Meaning | Evidence |
|---|---|---|---|---|---|
| 0x00 | 1 | u8 | lrtyp | record type | logapi.hxx:287 |
| 0x01 | 2 | u16 | le_procid | user/process id (PROCID = USHORT, daedef.hxx:89) | logapi.hxx:381; SMP (procid matches esentutl "(5," on 2.5e5 Insert) |
| 0x03 | 1 | u8 | dbid | database id (DBID = BYTE, daedef.hxx:142) | logapi.hxx:382; SMP |
| 0x04 | 4 | u32 | le_pgno | page number (PGNO = ULONG, daedef.hxx:112) | logapi.hxx:383; SMP |
| 0x08 | 8 | u64 | le_dbtime | dbtime after the operation (DBTIME = __int64, daedef.hxx:1108) | logapi.hxx:384; SMP |
| 0x10 | 8 | u64 | le_dbtimeBefore | dbtime before the operation | logapi.hxx:385; SMP |
| 0x18 | 4 | u32 | le_trxBegin0 | trxBegin0 of the transaction (TRX = ULONG, daedef.hxx:1122) | logapi.hxx:386; SMP |
| 0x1C | 1 | u8 | level | transaction level (LEVEL = BYTE, daedef.hxx:128) | logapi.hxx:387; SMP |
| 0x1D | 2 | u16 | mle_iline | node index (iline) on the page | logapi.hxx:390; SMP |
| 0x1F | 1 | u8 | m_fLRPageFlags | node flags, see 5.1 | logapi.hxx:391; SMP (names U/V/D/SP/CI/SYS match the dump) |

LRNODE_ (`logapi.hxx:425`), size 44 = LRPAGE_ + :

| Off | Size | Type | Name | Meaning | Evidence |
|---|---|---|---|---|---|
| 0x20 | 4 | u32 | le_rceid | RCEID to collate with deferred undo | logapi.hxx:429; SMP (printed as rceid) |
| 0x24 | 4 | u32 | le_pgnoFDP | pgnoFDP of the tree | logapi.hxx:430; BIN-OK (FlagDelete/Delete fixed 44) |
| 0x28 | 4 | u32 | le_objidFDP | objid of the tree | logapi.hxx:431; SMP (objid:[dbid:objid] printed) |

LRIGNORED (`logapi.hxx:352`), size 5: `lrtyp` u8 at 0, `m_cb` u32 at 0x01 (= length of the payload after the 5-byte header).
Used by the types 67-75 and 82-91 (section 4.3). Size = 5 + m_cb. BIN-OK (binary 0x43..0x5B use `dword[1] + 5`).

LRTRX_ (`logapi.hxx:1362`), size 3: `lrtyp` 0, `le_procid` u16 at 0x01.

LRSPLIT_ (`logapi.hxx:873`), size 102 = LRPAGE_ + the fields below. Used by Split (27), Split2 (62).

| Off | Size | Type | Name | Meaning | Evidence |
|---|---|---|---|---|---|
| 0x20 | 4 | u32 | le_pgnoNew | new (right) page | logapi.hxx:876; SMP (new:[dbid:pgno]) |
| 0x24 | 4 | u32 | le_pgnoRight | right sibling (0 = none) | logapi.hxx:877 |
| 0x28 | 8 | u64 | le_dbtimeRightBefore | dbtime of right sibling before | logapi.hxx:878 |
| 0x30 | 4 | u32 | le_pgnoParent | parent page (0 = none) | logapi.hxx:879; SMP (parent:...,[dbid:pgnoParent]) |
| 0x34 | 8 | u64 | le_dbtimeParentBefore | parent dbtime before | logapi.hxx:880; SMP |
| 0x3C | 4 | u32 | le_pgnoFDP | FDP of the tree | logapi.hxx:881 |
| 0x40 | 4 | u32 | le_objidFDP | objid | logapi.hxx:882 |
| 0x44 | 1 | u8 | splittype | 0 Vertical, 1 Right, 2 Append (btsplit.hxx SPLITTYPE; corrected 2026-12-07) | logapi.hxx:883; btsplit.hxx; SMP (SplitVertical/Append/SplitRight names) |
| 0x45 | 1 | u8 | splitoper | 1 Insert, 2 Replace, 3 FlagInsertAndReplaceData (sz list, logapi.cxx:7836); the leaf record of a split carries LR flag 0xFFFFFFFFFFFFFFFF in its dbtimeBefore field | logapi.hxx:884; SMP (splitoper:Insert) |
| 0x46 | 2 | u16 | le_ilineOper | iline of the operation | logapi.hxx:885 |
| 0x48 | 2 | u16 | le_ilineSplit | iline of the split point | logapi.hxx:886; SMP (split:[dbid:pgno:iline]) |
| 0x4A | 2 | u16 | le_clines | line count before split | logapi.hxx:887 |
| 0x4C | 4 | u32 | le_fNewPageFlags | CPAGE flags of new page | logapi.hxx:888 |
| 0x50 | 4 | u32 | le_fSplitPageFlags | CPAGE flags of split page | logapi.hxx:889 |
| 0x54 | 2 | i16 | le_cbUncFreeSrc | uncommitted free bytes, source | logapi.hxx:890 |
| 0x56 | 2 | i16 | le_cbUncFreeDest | uncommitted free bytes, dest | logapi.hxx:891 |
| 0x58 | 4 | i32 | le_ilinePrefixSplit | prefix iline, split page | logapi.hxx:892 |
| 0x5C | 4 | i32 | le_ilinePrefixNew | prefix iline, new page | logapi.hxx:893 |
| 0x60 | 2 | u16 | le_cbPrefixSplitOld | bytes of prefix (split page) | logapi.hxx:894 |
| 0x62 | 2 | u16 | le_cbPrefixSplitNew | bytes of prefix (new page) | logapi.hxx:895 |
| 0x64 | 2 | u16 | le_cbKeyParent | bytes of separator key inserted in parent | logapi.hxx:896 |

LRSPLITNEW (Split2, `logapi.hxx:926`), size 110 = LRSPLIT_ (102) + `le_flags` u32 at 0x66 + `le_cbPageBeforeImage` u32 at 0x6A; trailing data at 0x6E.

LRMERGE_ (`logapi.hxx:954`), size 88 = LRPAGE_ + the fields below. Used by Merge (28), Merge2 (63).

| Off | Size | Type | Name | Meaning | Evidence |
|---|---|---|---|---|---|
| 0x20 | 4 | u32 | le_pgnoRight | right page | logapi.hxx:957 |
| 0x24 | 8 | u64 | le_dbtimeRightBefore | | logapi.hxx:958 |
| 0x2C | 4 | u32 | le_pgnoLeft | left page | logapi.hxx:959 |
| 0x30 | 8 | u64 | le_dbtimeLeftBefore | | logapi.hxx:960 |
| 0x38 | 4 | u32 | le_pgnoParent | | logapi.hxx:961 |
| 0x3C | 8 | u64 | le_dbtimeParentBefore | | logapi.hxx:962 |
| 0x44 | 4 | u32 | le_pgnoFDP | | logapi.hxx:963 |
| 0x48 | 4 | u32 | le_objidFDP | | logapi.hxx:964 |
| 0x4C | 2 | u16 | le_cbSizeTotal | | logapi.hxx:965 |
| 0x4E | 2 | u16 | le_cbSizeMaxTotal | | logapi.hxx:966 |
| 0x50 | 2 | u16 | le_cbUncFreeDest | | logapi.hxx:967 |
| 0x52 | 2 | u16 | mle_ilineMerge | | logapi.hxx:969 |
| 0x54 | 1 | u8 | m_fLRMergeFlags | 0x01 KeyChange, 0x02 DeleteNode, 0x04 EmptyPage (logapi.hxx:933-935) | logapi.hxx:970 |
| 0x55 | 1 | u8 | mergetype | 0 None, 1 EmptyPage, 2 FullRight, 3 PartialRight, 4 EmptyTree, 5 FullLeft, 6 PartialLeft, 7 PageMove (logapi.cxx:7171) | logapi.hxx:972 |
| 0x56 | 2 | u16 | le_cbKeyParentSep | bytes of separator key | logapi.hxx:973 |

LRMERGENEW (Merge2, `logapi.hxx:1012`), size 96 = LRMERGE_ + `le_flags` u32 at 0x58 + `le_cbPageBeforeImage` u32 at 0x5C; trailing data at 0x60.

LRPAGEMOVE (`logapi.hxx:1098`), size 96 = LRPAGE_ + the fields below.

| Off | Size | Type | Name | Meaning | Evidence |
|---|---|---|---|---|---|
| 0x20 | 4 | u32 | m_pgnoDest | destination page | logapi.hxx:1140 (members) |
| 0x24 | 4 | u32 | m_pgnoLeft | | |
| 0x28 | 4 | u32 | m_pgnoRight | | |
| 0x2C | 4 | u32 | m_pgnoParent | | |
| 0x30 | 8 | u64 | m_dbtimeLeftBefore | | |
| 0x38 | 8 | u64 | m_dbtimeRightBefore | | |
| 0x40 | 8 | u64 | m_dbtimeParentBefore | | |
| 0x48 | 4 | u32 | m_pgnoFDP | | |
| 0x4C | 4 | u32 | m_objidFDP | | |
| 0x50 | 4 | i32 | m_ilineParent | | |
| 0x54 | 4 | u32 | m_fMoveFlags | 0x1 root FDP, 0x2 root OE, 0x4 root AE (logapi.hxx:1111-1113) | |
| 0x58 | 4 | u32 | m_cbPageHeader | bytes of the page header copied | |
| 0x5C | 4 | u32 | m_cbPageTrailer | bytes of the page trailer copied | |
| 0x60 | var | bytes | m_rgbData | page header (m_cbPageHeader bytes) then page trailer (m_cbPageTrailer bytes) | logapi.hxx:1150-1160 |

LRNEWPAGE (`logapi.hxx:1055`), size 20 (no LRPAGE_ header): `lrtyp` 0; `le_procid` u16 @1; `le_dbid` u8 @3; `le_pgno` u32 @4; `le_objid` u32 @8; `le_dbtimeAfter` u64 @12. SMP (NewPage: 15,298 records, procid/dbid/pgno/objid/dbtime match).

LRROOTPAGEMOVE (`logapi.hxx:1218`), size 16: `lrtyp` 0; `le_dbtimeAfter` u64 @1; `le_dbid` u8 @9; `le_objid` u32 @10; `le_procid` u16 @14.

### 4.3 Per-type field layouts (types with a length rule or extra fields)

Offsets are from the record start. Sizes: `u8/u16/u32/u64`, signed as noted. "+" = trailing variable bytes.
"bk" = bookmark. Evidence: `logapi.hxx:<class line>`; SMP where the dump check passed (section 9).

**Node-operation types (P)**

| lrtyp | Struct (line) | Fixed size | Extra fields (offset: type name, meaning) | Trailing data (order) | Evidence |
|---|---|---|---|---|---|
| 29 Insert | LRINSERT (637) | 50 | 0x2C u16 cbSuffix; 0x2E u16 cbPrefix; 0x30 u16 cbData | prefix (cbPrefix) , suffix (cbSuffix), data (cbData) at 0x32 | logapi.hxx:637-657; ErrLGInsert rgdata[1..3] (logapi.cxx ~360-373); SMP 249,624/249,624 headers and payload |
| 30 FlagInsert | LRFLAGINSERT (662) | 48 | 0x2C u16 cbKey; 0x2E u16 cbData | key (cbKey) then data (cbData) at 0x30 | logapi.hxx:662-680; ErrLGFlagInsert rgdata[1..3]; not in samples |
| 31 FlagInsertAndReplaceData | LRFLAGINSERTANDREPLACEDATA (684) | 52 | 0x2C u16 cbKey; 0x2E u16 cbData; 0x30 u32 le_rceidReplace | key, data at 0x34 | logapi.hxx:684-704; SMP 4/4 (FInsertRD) |
| 32 FlagDelete | LRFLAGDELETE (789) | 44 | none | none | logapi.hxx:789; SMP 1933/1933 |
| 33 Replace | LRREPLACE (708) | 50 | 0x2C u16 cb (bits 0-14 = after-image length; bit 15 = DIFFHDR2 flag, 5.2); 0x2E u16 cbOldData; 0x30 u16 cbNewData | after image (cb & 0x7FFF bytes) at 0x32 | logapi.hxx:708-748; SMP 19,541/19,541 |
| 34 ReplaceD | LRREPLACE (708) | 50 | same as Replace; cb = length of the diff stream | diff stream (5.2) at 0x32 | logapi.hxx:708, logapi.cxx:7296; SMP 104 records, 192 diff entries |
| 35 Delete | LRDELETE (797) | 44 | none | none | logapi.hxx:797; SMP 3119/3119 |
| 36 UndoInfo | LRUNDOINFO (829) | 56 | 0x2C u16 bkKey; 0x2E u16 bkData; 0x30 u16 le_oper; 0x32 i16 le_cbMaxSize; 0x34 i16 le_cbDelta; 0x36 u16 le_cbData | bkKey, bkData, data (le_cbData) at 0x38 | logapi.hxx:829-852; SMP 3980/3980 headers, payload prefix match |
| 37 Delta | LRDELTA32 (_LRDELTA<LONG>, 752) | 54 | 0x2C u16 bkKey; 0x2E u16 bkData; 0x30 i32 delta; 0x34 u16 cbOffset | bkKey, bkData at 0x36 | logapi.hxx:752-786 (static_assert 54); SMP 184/184 (delta, offset) |
| 93 Delta64 | LRDELTA64 (_LRDELTA<LONGLONG>) | 58 | 0x2C u16 bkKey; 0x2E u16 bkData; 0x30 i64 delta; 0x38 u16 cbOffset | bkKey, bkData at 0x3A | logapi.hxx:785-786 (static_assert 58); not in samples |
| 38 SetExternalHeader | LRSETEXTERNALHEADER (855) | 46 | 0x2C u16 cbData | data at 0x2E | logapi.hxx:855-870; SMP 287/287 (payload) |
| 39 Undo | LRUNDO (805) | 51 | 0x2C u16 bkKey; 0x2E u16 bkData; 0x30 u16 le_oper; 0x32 u8 level | bkKey, bkData at 0x33 | logapi.hxx:805-826; not in samples |
| 64 Scrub | LRSCRUB (442) | 54 | 0x2C u32 flags (0x1 unused page); 0x30 u32 cscrubOper; 0x34 u16 cbData | cbData bytes (SCRUBOPER array) at 0x36 | logapi.hxx:442-472; not in samples |
| 48 EmptyTree | LREMPTYTREE (1037) | 46 | 0x2C u16 le_cbEmptyPageList | page list (cbEmptyPageList bytes) at 0x2E, EMPTYPAGE (btsplit.hxx 447) of 16 bytes each | logapi.hxx:1037-1052; `review_replay_emptytree_p4096` |

**Space / tree types (S)**

| lrtyp | Struct (line) | Fixed size | Extra fields | Trailing data | Evidence |
|---|---|---|---|---|---|
| 24 CreateMEFDP | LRCREATEMEFDP (1270) | 56 | 0x20 u32 objidFDP; 0x24 u32 pgnoOE; 0x28 u32 pgnoAE; 0x2C u32 pgnoFDPParent; 0x30 i32 cpgPrimary; 0x34 u32 fPageFlags | none | logapi.hxx:1270-1283; SMP 40 (name only, fields not decoded) |
| 25 CreateSEFDP | LRCREATESEFDP (1286) | 48 | 0x20 u32 objidFDP; 0x24 u32 pgnoFDPParent; 0x28 i32 cpgPrimary; 0x2C u32 fPageFlags | none | logapi.hxx:1286-1297; SMP 72 (name only) |
| 26 ConvertFDP (obsolete) | LRCONVERTFDP_OBSOLETE (1300) | 60 | 0x20 objidFDP; 0x24 pgnoOE; 0x28 pgnoAE; 0x2C pgnoFDPParent; 0x30 pgnoSecondaryFirst; 0x34 i32 cpgPrimary; 0x38 i32 cpgSecondary | none | logapi.hxx:1300-1317 |
| 58 ConvertFDP2 | LRCONVERTFDP (1320) | 68 | as 26, plus 0x3C u32 rgbitAvail; 0x40 u32 fCpageFlags | none | logapi.hxx:1320-1330; SMP 36 (name only) |
| 27 Split (old) | LRSPLITOLD (912) | 102 (LRSPLIT_) | see LRSPLIT_ table (4.2) | [keyParent (cbKeyParent)] [prefixSplitOld] [prefixSplitNew] at 0x66 | logapi.hxx:912-919; logapi.cxx:3620-3640 |
| 62 Split2 | LRSPLITNEW (926) | 110 | 0x66 u32 le_flags (0x1 DEHYDRATED, 0x2 XPRESS); 0x6A u32 cbPageBeforeImage | [keyParent][prefixSplitOld][prefixSplitNew][page preimage] at 0x6E; preimage = cbPageBeforeImage bytes (may be compressed, 5.3) | logapi.hxx:926-950; logapi.cxx:3620-3670 (rgdata order); SMP 30,220 headers (fields incl. pgnoNew, parent, iline) |
| 28 Merge (old) | LRMERGEOLD (1001) | 88 (LRMERGE_) | see LRMERGE_ table | [sepKey (cbKeyParentSep)] at 0x58 | logapi.hxx:1001-1009; not in samples |
| 63 Merge2 | LRMERGENEW (1012) | 96 | 0x58 u32 le_flags; 0x5C u32 cbPageBeforeImage | [sepKey (cbKeyParentSep)][page preimage] at 0x60 | logapi.hxx:1012-1034; logapi.cxx:3905-3960; SMP 260 (fields not decoded; sizes aligned, 196 split/merge preimages in the set are compressed) |
| 65 PageMove | LRPAGEMOVE (1098) | 96 | see 4.2 table | page header (cbPageHeader) then page trailer (cbPageTrailer) at 0x60 | logapi.hxx:1098-1216; not in samples |
| 96 RootPageMove | LRROOTPAGEMOVE (1218) | 16 | see 4.2 | none | logapi.hxx:1218-1268; not in samples |
| 74 FreeFDP | LRFREEFDP (1339) | 15 (Cb=10) | 0x05 u16 dbid?? see note; 0x06 u32 pgnoFDP; 0x0A u32 trxCommitted; 0x0E u8 bFDPType (0 unknown, 1 table, 2 index) | none | logapi.hxx:1339-1359. Note: the struct declares `le_dbid` as a UnalignedLittleEndian<DBID> (u8) at 0x05 |
| 79 CreateDBFinish | LRCREATEDBFINISH (1679) | 4 | 0x01 u16 procid; 0x03 u8 dbid | none | logapi.hxx:1679-1693; SMP 8/8 |
| 100 ExtentFreed | LREXTENTFREED (2496) | 11 | 0x01 u8 dbid; 0x02 u32 pgnoFirst; 0x06 i32 cpgExtent; 0x0A u8 fFlags (0x1 table root page, 0x2 empty page FDP deleted) | none | logapi.hxx:2496-2545 |
| 101 ExtentFreed2 | LREXTENTFREED2 (2546) | 19 | as 100, plus 0x0B u64 le_dbtime | none | logapi.hxx:2546-2575 |
| 95 NewPage | LRNEWPAGE (1055) | 20 | see 4.2 | none | logapi.hxx:1055-1095; SMP 15,298/15,298 |

**Transaction control (T)**

| lrtyp | Struct (line) | Size | Fields | Evidence |
|---|---|---|---|---|
| 5 Begin | LRBEGIN (1376) | 4 | 0x03 u8 bitfield: bits 0-3 levelBeginFrom, bits 4-7 clevelsToBegin (to = from + clevels) | logapi.hxx:1376-1387; SMP (Begin0 "from:0,to:2" = byte 0x20 in 2 records; Begin "from:1,to:2" = 0x11) |
| 8 Begin0 | LRBEGIN0 (1389) | 8 | as Begin + 0x04 u32 le_trxBegin0 | logapi.hxx:1389-1398; SMP 1817 |
| 53 BeginDT | LRBEGINDT (1400) | 8 | no fields beyond LRBEGIN0 | logapi.hxx:1400-1405 |
| 10 Refresh | LRREFRESH (1407) | 7 | 0x03 u32 le_trxBegin0 | logapi.hxx:1407-1418 |
| 6 Commit | LRCOMMIT (1433) | 4 | 0x03 u8 levelCommitTo | logapi.hxx:1433-1441; SMP (Commit "to:1" = byte 1) |
| 9 Commit0 | LRCOMMIT0 (1444) | 8 | as Commit + 0x04 u32 le_trxCommit0 | logapi.hxx:1444-1452; SMP 1812 |
| 7 Rollback | LRROLLBACK (1455) | 4 | 0x03 u8 levelRollback | logapi.hxx:1455-1463 |
| 55 PrepRollback | LRPREPROLLBACK (1466) | 3 | none | logapi.hxx:1466-1470; not sizable (5.4) |
| 54 PrepCommit | LRPREPCOMMIT (1421) | 7 + cbData | 0x03 u32 le_cbData; data at 0x07 | logapi.hxx:1421-1430 |
| 11 McroBegin | LRMACROBEGIN (1474) | 11 | 0x03 u64 le_dbtime | logapi.hxx:1474-1482; SMP 15,244 |
| 12/13 McroComit/McroAbort | LRMACROEND (1485) | 11 | 0x03 u64 le_dbtime | logapi.hxx:1485-1492; SMP 15,244 (12) |
| 67 MacroInfo | LRMACROINFO (1509, LRIGNORED) | 5 + 4n | pgno array (u32 each) from 0x05; n = Cb/4 | logapi.hxx:1509-1545; SMP 15,244 |
| 73 MacroInfo2 | LRMACROINFO2 (1548, LRIGNORED) | 10 + 4n | 0x05 u8 le_dbid; 0x06 u32 le_cpgno; pgno array from 0x0A | logapi.hxx:1548-1591 |
| 57 ForceWriteLog | LRFORCEWRITELOG (1594) | 3 | none | logapi.hxx:1594-1605 |
| 69 CommitCtx | LRCOMMITCTX (2175, LRIGNORED) | 8 + n | 0x05 u16 procid; 0x07 u8 flags (0x1 callback needed, 0x2 contains customer data, 0x4 pre-commit callback needed); ctx from 0x08 | logapi.hxx:2175-2252. LRCOMMITCTXOLD (2127) is the older layout (7 + n, ctx at 0x07) also typed 69; which one a writer emits is UNKNOWN |

**Database lifecycle (D)**

| lrtyp | Struct (line) | Size | Fields | Evidence |
|---|---|---|---|---|
| 1 Init | LRINIT (1883) | 568 | 0x01 DBMS_PARAM (567 bytes) | logapi.hxx:1883-1891; table value (not in samples) |
| 49 Init2 | LRINIT2 (1894) | 576 | DBMS_PARAM at 0x01; 0x238 LOGTIME (8 bytes) | logapi.hxx:1894-1902; SMP 12/12 (first record of each log, Init2 at offset 40) |
| 2 Term / 18 RcvQuit / 45? | LRTERMREC (1905) | 18 | 0x01 LE_LGPOS lgpos; 0x09 LE_LGPOS lgposRedoFrom; 0x11 u8 fHard | logapi.hxx:1905-1915 |
| 50 Term2 / 52 RcvQuit2 / 80 RcvQKA | LRTERMREC2 (1918) | 26 | as Term + 0x12 LOGTIME | logapi.hxx:1918-1927; SMP Term2 8/8 |
| 17 RcvUndo | LRRECOVERYUNDO (1929) | 1 | none | logapi.hxx:1929-1936 |
| 51 RcvUndo2 | LRRECOVERYUNDO2 (1939) | 9 | 0x01 LOGTIME | logapi.hxx:1939-1950 |
| 3 MS | LRMS (1803) | 9 | 0x01 u16 le_ibForwardLink; 0x03 u32 le_ulCheckSum; 0x07 u16 le_isecForwardLink | logapi.hxx:1803-1813 |
| 23 ShutDown | LRSHUTDOWNMARK (303) | 1 | none | logapi.hxx:303-309; SMP 8/8 |
| 14 CreateDB | LRCREATEDB (1608) | 43 + cbPath (+4 if flags & 0x04) | 0x01 u16 procid; 0x03 u8 dbid; 0x04 u32 grbit; 0x08 u32 cpgDatabaseSizeMax; 0x0C SIGNATURE (28); 0x28 u16 cbPath (bytes, not chars); 0x2A u8 flags (0x04 VersionInfo present, 0x08 Unicode names, 0x10 sparse); then VersionInfo (u16 usVersion, u16 usUpdateMajor) if 0x04; then path | logapi.hxx:1608-1676; BIN-OK (`0x0E` case: `cb = u16@40 + (byte@42 & 4 | 0x2B)`); SMP 8/8 (CreateDB) |
| 79 CreateDBFinish | see above | 4 | | |
| 15 AttachDB | LRATTACHDB (1696) | 75 + cbPath | 0x01 u16 procid; 0x03 u8 dbid; 0x04 u32 cpgDatabaseSizeMax; 0x08 LE_LGPOS lgposConsistent; 0x10 SIGNATURE signDb; 0x2C SIGNATURE signLog; 0x48 u16 cbPath; 0x4A u8 flags (0x08 unicode, 0x10 sparse); path at 0x4B | logapi.hxx:1696-1736; BIN-OK (`0x0F` case: u16@72 + 75) |
| 16 DetachDB | LRDETACHDB (1767) on LRDETACHCOMMON (1739) | 7 + cbPath | 0x01 u16 procid; 0x03 u8 dbid; 0x04 u16 cbPath; 0x06 u8 flags (0x10 unicode); path at 0x07 | logapi.hxx:1739-1775; BIN-OK (`0x10`: u16@4 + 7); not in samples except 4 records (SMP 4) |
| 97 SignalAttachDb | LRSIGNALATTACHDB (1777) | 2 | 0x01 u8 dbid | logapi.hxx:1777-1787; SMP none |
| 72 ReAttach | LRREATTACHDB (2396, LRIGNORED) | 50 (Cb=45) | 0x05 u8 le_dbid; 0x06 LE_LGPOS lgposAttach; 0x0E LE_LGPOS lgposConsistent; 0x16 SIGNATURE signDb | logapi.hxx:2396-2404 |
| 68 ExtendDB | LREXTENDDB (2084, LRIGNORED) | 10 (Cb=5) | 0x05 u8 le_dbid; 0x06 u32 le_pgnoLast | logapi.hxx:2084-2125; SMP 68/68 (dbid, pgnoLast) |
| 78 ShrinkDB / 94 ShrinkDB2 | LRSHRINKDB (2254) | 10 | 0x01 u8 dbid; 0x02 u32 pgnoLast; 0x06 u32 cpgShrunk | logapi.hxx:2254-2313; BIN-OK (`0x21/0x22` use the table only; the field size is fixed 10) |
| 99 ShrinkDB3 | LRSHRINKDB3 (2315) | 18 | as ShrinkDB + 0x0A u64 le_dbtime | logapi.hxx:2315-2349 |
| 81 TrimDB | LRTRIMDB (2351) | 10 | 0x01 u8 dbid; 0x02 u32 pgnoStartZeroes; 0x06 u32 cpgZeroLength | logapi.hxx:2351-2394 |
| 92 SetDbVersion | LRSETDBVERSION (2456) | 14 | 0x01 u8 dbid; 0x02 u32 ulDbMajorVersion; 0x06 u32 ulDbUpdateMajor; 0x0A u32 ulDbUpdateMinor | logapi.hxx:2456-2493; SMP 8/8 (dbid, DB ver 1568.300.620) |
| 45 ExtRestore / 59 ExtRestore2 | LREXTRESTORE (1816) / LREXTRESTORE2 (1836) | 3 + cbInfo | 0x01 u16 cbInfo; data at 0x03 (ASCII / WCHAR) | logapi.hxx:1816-1853; BIN-OK (`0x2D`, `0x3B`: u16@1 + 3) |
| 19 FullBkUp / 20 IncBkUp | LRLOGRESTORE (1953) | 3 + cbPath | 0x01 u16 cbPath; path at 0x03 | logapi.hxx:1953-1962; BIN-OK (`0x13`, `0x14`) |
| 46 Backup (obsolete) | LRLOGBACKUP_OBSOLETE (1965) | 5 + cbPath | 0x01 u8 fBackupType; 0x02 u8 reserved; 0x03 u16 cbPath; data at 0x05 | logapi.hxx:1965-2005; BIN-OK (`0x2E`: u16@3 + 5) |
| 60 Backup2 | LRLOGBACKUP (2007) | 35 + cbPath | 0x01 u8 eBackupPhase; 0x02 BKINFOTYPE eBackupType; then u8 eBackupScope, u8 dbid, BKINFO phaseDetails, u8 reserved; u16 cbPath at 0x21 (33); data at 0x23 | logapi.hxx:2007-2044. BIN-OK: `0x3C` `u16@33 + 35`. The split of 28 bytes into BKINFOTYPE + BKINFO is UNKNOWN (BKINFO not read) |
| 22 Trace / 61 ForceLogRollover | LRTRACE (2059) | 5 + le_cb | 0x01 u16 procid; 0x03 u16 le_cb; text at 0x05 | logapi.hxx:2059-2080; BIN-OK (`0x16`, `0x3D`: u16@3 + 5); SMP 48 (Trace) |
| 21 JetOp | LRJETOP (2047) | 4 | 0x01 u16 procid; 0x03 u8 op | logapi.hxx:2047-2056 |
| 98 ScanCheck2 | LRSCANCHECK2 (535) | 27 | 0x01 u8 le_dbid; 0x02 u32 le_pgno; 0x06 u8 le_bFlagsAndScs (see 5.4); 0x07 u64 le_dbtimePage; 0x0F u64 le_dbtimeCurrent; 0x17 u32 le_ulChksum | logapi.hxx:535-630; not in samples |
| 70 ScanCheck (legacy) | LRSCANCHECK (475, LRIGNORED) | 44 (Cb=39) | 0x05 u8 dbid; 0x06 u32 pgno; 0x0A u64 dbtimePage; 0x12 u64 dbtimeCurrent; 0x1A u64 dbtimeBefore; 0x22 u64 dbtimeAfter; 0x2A u16 uschksum | logapi.hxx:475-520; not in samples |
| 66 PagePatchRequest | LRPAGEPATCHREQUEST (323) | 46 | 0x01 u8 dbid; 0x02 u32 pgno; 0x06 u64 dbtime; 0x0E reserved (32 bytes) | logapi.hxx:323-349 |
| 64 Scrub (see above) | | | | |

**Ignorable / transport (I)**

| lrtyp | Struct (line) | Size | Fields | Evidence |
|---|---|---|---|---|
| 0 NOP | (none) | 1 | — | logapi.hxx:94-102 |
| 4 End, 17 RcvUndo, 23 ShutDown | | 1 | | |
| 71 NOP2 | LRIGNORED | 5 + Cb | payload ignored; esentutl prints Cb | logapi.hxx:352; SMP 1344/1344 (printed Cb = size - 5) |
| 67-69, 72-75, 82-91 | LRIGNORED family | 5 + Cb | payload (see rows above for 67, 68, 69, 72, 74) | logapi.hxx:352; BIN-OK (`dword[1] + 5`) |
| 76 FragmentBegin | LRFRAGMENTBEGIN (2427) | 7 + n | 0x01 u32 le_cbTotalLRSize (total of the logical record, bytes); 0x05 u16 le_cbFragmentSize; data at 0x07 | logapi.hxx:2427-2440; BIN-OK (`0x4C`: u16@5 + 7) |
| 77 Fragment | LRFRAGMENT (2442) | 3 + n | 0x01 u16 le_cbFragmentSize; data at 0x03 | logapi.hxx:2442-2453; BIN-OK (`0x4D`: u16@1 + 3) |
| 66 (above), 98 (above) | | | | |
| 42 Checksum (binary only) | LRCHECKSUM (1859, v7) | 22 | 0x01 u32 cbBackwards; 0x05 u32 cbForwards; 0x09 u32 cbNext; 0x0D u32 ulChecksum; 0x11 u32 ulShortChecksum; 0x15 u8 bUseShortChecksum | logapi.hxx:1859-1880 (under ENABLE_LOG_V7_RECOVERY_COMPAT); BIN-OK table 22 |
| 57 ForceWriteLog (above) | | | | |

### 4.4 Remaining fields by name (sizes only; field positions not decoded)

- LRCREATEMEFDP etc.: done above.
- LRDETACHCOMMON flags: 0x10 unicode; `Flags()` returns the byte.
- The obsolete/unused types 40, 41, 43, 44, 47, 56 have no layout in the sample set; do not size them.

## 5. Constants, flags and bitfields

### 5.1 Node flags (LRPAGE_ byte at 0x1F, `logapi.hxx:366-372`)

| Bit | Mask | Name | Meaning | Evidence |
|---|---|---|---|---|
| 0 | 0x01 | fLRPageVersioned | node versioned (V / NV in dump) | logapi.hxx:366 ; SMP | Ignored |
| 1 | 0x02 | fLRPageDeleted | node deleted (UNDONE: no longer logged) | logapi.hxx:367; not printed | Implemented |
| 2 | 0x04 | fLRPageUnique | btree has unique keys (U / NU) | logapi.hxx:368; SMP | Implemented |
| 3 | 0x08 | fLRPageSpace | space tree (SP / NSP) | logapi.hxx:369; SMP | NotImplemented |
| 4 | 0x10 | fLRPageConcCI | concurrent create index (CI / NCI) | logapi.hxx:370; SMP | NotImplemented |
| 5 | 0x20 | fLRPageSystemTask | system task (SYS / USR) | logapi.hxx:371; SMP | Implemented |
| 6-7 | 0xC0 | — | not defined in source; the dump does not print them | — |

The mask names in the dump come from `FUnique/FVersioned/FSpace/FConcCI/FSystemTask` (logapi.cxx:7150-7170); the SMP
flag check compares every printed name with the bit above and passes 100% of records.

### 5.2 DIFFHDR (ReplaceD diff stream, `logapi.hxx:15-35`)

| Header | Size | Layout (little-endian) | Evidence |
|---|---|---|---|
| DIFFHDR (small page, page <= 8 KB) | 2 | u16 m_bitfield: bits 0-12 ib (0x1FFF offset into the old image), bit 13 0x2000 ReplaceWithSameLength, bit 14 0x4000 Insert, bit 15 0x8000 UseTwoBytesForDataLength | logapi.hxx:16-34; logdiff.cxx:150-210 |
| DIFFHDR2 (page > 8 KB) | 3 | u16 m_ib (full 16-bit offset); u8 m_flags: bit 5 0x20 ReplaceWithSameLength, bit 6 0x40 Insert, bit 7 0x80 UseTwoBytesForDataLength | logapi.hxx:36-60 |

Which one is used: writer = `FSmallPageDb()` (logdiff.cxx:189). Small page = cbPage <= 8192 (`daedef.hxx:5795` FIsSmallPage).
The record's bit 0x8000 of LRREPLACE.cb (`FDiff2`, logapi.hxx:729) tells the reader which header is in use.
SMP: p4096 and p8192 records (52) have bit 0x8000 clear and 2-byte headers; p16384 and p32768 (52) have it set and 3-byte headers.

### 5.3 Preimage compression flags (LRSPLITNEW.le_flags and LRMERGENEW.le_flags, logapi.hxx:922-923)

| Value | Name | Meaning |
|---|---|---|
| 0x1 | fPreimageDehydrated | page was dehydrated (CPAGE::DehydratePage) before logging; reader must rehydrate |
| 0x2 | fPreimageXpress | the (possibly dehydrated) image is compressed by PKCompress; decompress first |

Order of operations (writer, `LGICompressPreImage` logapi.cxx:3210-3260): dehydrate if the saving is at least 10%;
then compress with Xpress (or Xpress10 / LZ4 when the format feature `JET_efvXpress10Compression` / `JET_efvLz4Compression`
is enabled). The compressed algorithm is NOT recorded in the record (only the X bit). Replay:
the reader decodes flag 0x2 with `EseCompression.Decompress` and rehydrates flag 0x1 (`redo.md` 5.9). The engine's
decoder is `ErrPKDecompressData` (`ese\compression.cxx:3090/3117`); equivalence is shown by sample evidence only.
Samples: flags seen in split/merge dumps: `[X]` 176, `[DX]` 18, `[D]` 2 (esentutl prints them as `beforeImage:<n>[..]`).

### 5.4 ScanCheck2 flags (`le_bFlagsAndScs`, logapi.hxx:485-520 region, 0x06 in LRSCANCHECK2)

| Mask | Name | Meaning |
|---|---|---|
| 0x80 | fLRScanObjidInvalid | objid not valid for the page |
| 0x40 | fLRScanEmptyPage | page is empty |
| 0x20 | fLRScanPageFDPDelete | page belongs to an FDP being deleted |
| 0x1C | (maskLRScanUnused) | must be zero |
| 0x03 | ScanCheckSource (maskLRScanSources) | source of the scan (scsDbScan = 0 and others; enum in source) |

### 5.5 Other flag bytes

| Record | Byte (offset) | Bits | Meaning | Evidence |
|---|---|---|---|---|
| CreateDB | 0x2A | 0x04 VersionInfo present, 0x08 unicode names, 0x10 sparse file enabled | logapi.hxx:1608-1620 |
| AttachDB | 0x4A | 0x08 unicode names, 0x10 sparse | logapi.hxx:1696-1700 |
| DetachDB | 0x06 | 0x10 unicode names | logapi.hxx:1739-1745 |
| Merge / Merge2 | 0x54 | 0x01 KeyChange, 0x02 DeleteNode, 0x04 EmptyPage | logapi.hxx:933-935 |
| CommitCtx (69 new) | 0x07 | 0x1 callback needed, 0x2 contains customer data, 0x4 pre-commit callback needed | logapi.hxx:2175 region |
| ExtentFreed | 0x0A | 0x1 table root page, 0x2 empty page FDP deleted | logapi.hxx:2496-2510 |
| Scrub | 0x2C (u32) | 0x1 unused page | logapi.hxx:442-447 |
| PageMove | 0x54 (u32 m_fMoveFlags) | 0x1 root FDP, 0x2 root OE, 0x4 root AE | logapi.hxx:1111-1113 |
| Begin / Begin0 / DT | 0x03 | low nibble levelBeginFrom, high nibble clevelsToBegin | logapi.hxx:1376; SMP |
| Split2 / Merge2 le_flags | 0x66 / 0x58 | 0x1 dehydrated, 0x2 xpress | logapi.hxx:922-923 |

Bitfield ordering: MSVC allocates the first bit-field to the low bits (`LRBEGIN` nibbles). SMP: Begin0 bytes 0x20 print
`from:0,to:2` and Begin 0x11 prints `from:1,to:2`, which fixes levelBeginFrom to the low nibble.

## 6. Variable parts: diff, split/merge trailers, fragments

### 6.1 ReplaceD diff stream (the cb bytes at LRREPLACE + 50)

Diff = a sequence of entries. Entry = header (2 or 3 bytes, 5.2), then cbNew (1 byte, or 2 bytes if the
UseTwoBytes flag is set), then, unless the entry is an Insert, cbOld (1 or 2 bytes, absent when the entry is
ReplaceWithSameLength, where cbOld = cbNew), then the cbNew new bytes. For an Insert there is no cbOld and
no old bytes are consumed.

Apply algorithm (logdiff.cxx:1156-1290, ErrLGGetAfterImage; BIN-OK not checked, SRC):

```
input : old image O (length cbOldData), diff stream D (length cb), fDiff2 (from LRREPLACE.cb bit 15)
output: new image N (length cbNewData)
oldPos = 0; N = empty
p = 0
while p < len(D):
    hdr = read header (2 bytes if !fDiff2 else 3 bytes) at p; p += hdrlen
    ib = hdr.ib                              // old offset of this change
    N += O[oldPos : ib]; oldPos = ib          // copy unchanged bytes
    cbNew = read 1 or 2 bytes (UseTwoBytes); p += lw
    if hdr.Insert:
        N += D[p : p+cbNew]; p += cbNew       // insert: old not consumed
    else:
        cbOld = cbNew if hdr.SameLength else read 1 or 2 bytes; p += lw (when read)
        N += D[p : p+cbNew]; p += cbNew
        oldPos += cbOld                        // skip old bytes replaced
N += O[oldPos : cbOldData]                     // tail of the old image
assert len(N) == cbNewData
```

Source: logdiff.cxx:1170-1260 (loop and tail copy at 1268-1275). The writer (logdiff.cxx:150-225) emits: SameLength when
cbOld != 0 and cbOld == cbNew; Insert when cbOld == 0; two-byte lengths when any length > 255.
Delete of bytes = ReplaceWithNewValue with cbNew = 0.

**SMP check** (verifier section D, `ReplaceD:diff_length`): for all 104 ReplaceD records, decode the stream with the
rules above and check that (a) it ends exactly at cb, and (b) the length produced by the algorithm
(sum of unchanged gaps + new bytes + old tail) equals cbNewData, with cbOldData as the old length. 104/104 pass.
The 192 diff entries print in esentutl as `ReplDiff ... [ Offs:<ib> 1B|2B <kind> (..): <hex>]`; each entry matches
offset, width, kind, cbNew, cbOld (`old=>new`) and the first bytes of its data (192/192). The apply step itself
(producing the final bytes) needs the before image of the page, which is not in the log; see section 10.

### 6.2 Split2 / Split / Merge2 / Merge trailers

Split (27) data (after 102 bytes): `keyParent.prefix` (`rgdata` order: prefix, then suffix) with total cbKeyParent,
then prefixSplitOld (cbPrefixSplitOld), then prefixSplitNew (cbPrefixSplitNew). Split2 (62) adds the page preimage
at the end: cbPageBeforeImage bytes (page size bytes if not compressed, else the dehydrated and/or Xpress image, 5.3).
Source: logapi.cxx:3620-3670 (rgdata order).

Merge (28): separator key suffix (cbKeyParentSep). Merge2 (63): separator suffix, then page preimage (cbPageBeforeImage
bytes, compressed as in 5.3). Source: logapi.cxx:3905-3960. Merge's key prefix is asserted null (logapi.cxx:3915-3917).

PageMove (65): header (cbPageHeader bytes) then trailer (cbPageTrailer bytes) (logapi.hxx:1150-1160).

Insert (29): prefix (cbPrefix), suffix (cbSuffix), data (cbData). The key is prefix ++ suffix. (logapi.cxx ErrLGInsert rgdata[1..3]).
FlagInsert (30) / FlagInsertAndReplaceData (31): key (cbKey) then data (cbData). (source only for the split between prefix and suffix inside cbKey).

Payload order is verified for Insert (prefix/suffix/data bytes equal the dump bytes starting at 0x32 for all 249,624 records).

### 6.3 Fragmentation (the record larger than the rest of its segment)

Reader state machine (SMP: 27,910 reassembled records, 0 errors; logread.cxx:2273-2348 for the source):

```
fragment = none
for each VALID segment in order:
    pos = 40
    while pos < 4096:
        if fragment is open:                       // must start the segment at offset 40 (after the previous segment ended)
            require byte[pos] == 77                 // LRFRAGMENT
            n = u16[pos+1]; append byte[pos+3 .. pos+3+n) ; pos += 3+n
            if len(fragment) == le_cbTotalLRSize: record = fragment; check CbLGSizeOfRec(record) == total; fragment = none
            continue
        t = byte[pos]
        if t == 0: break                            // NOP fill to end of segment
        if t == 76:                                 // LRFRAGMENTBEGIN, always the last record in its segment
            total = u32[pos+1]; n = u16[pos+5]; fragment = bytes[pos+7 .. pos+7+n); pos = 4096; continue
        size = CbLGSizeOfRec(record at pos)         // must fit in the segment
        emit record; pos += size
```

Facts from the samples: FragmentBegin ends its segment (no sample violated this); the continuation begins at offset 40 of
the next VALID segment; terminal records (lrtypTerm/Term2/RecoveryQuit*) are never fragmented (logread.cxx:1686, source).
A fragment still open at the end of the valid run is an incomplete record and is dropped; one occurred (p16384 dirty tst.log,
gen 18, valid run ends at sector 226).

## 7. C# notes

```csharp
// Fixed-size prefix shared by all page records (LRPAGE_, 32 bytes). Use explicit offsets, not struct layout.
static class LogRec {
    public static byte   Type(ReadOnlySpan<byte> r)        => r[0];
    public static ushort Procid(ReadOnlySpan<byte> r)      => BinaryPrimitives.ReadUInt16LittleEndian(r[1..]);
    public static byte   Dbid(ReadOnlySpan<byte> r)        => r[3];
    public static uint   Pgno(ReadOnlySpan<byte> r)        => BinaryPrimitives.ReadUInt32LittleEndian(r[4..]);
    public static long   Dbtime(ReadOnlySpan<byte> r)      => BinaryPrimitives.ReadInt64LittleEndian(r[8..]);
    public static long   DbtimeBefore(ReadOnlySpan<byte> r)=> BinaryPrimitives.ReadInt64LittleEndian(r[16..]);
    public static uint   TrxBegin0(ReadOnlySpan<byte> r)   => BinaryPrimitives.ReadUInt32LittleEndian(r[24..]);
    public static byte   Level(ReadOnlySpan<byte> r)       => r[28];
    public static ushort ILine(ReadOnlySpan<byte> r)       => BinaryPrimitives.ReadUInt16LittleEndian(r[29..]);
    public static byte   Flags(ReadOnlySpan<byte> r)       => r[31];   // 0x01 V, 0x02 D, 0x04 U, 0x08 SP, 0x10 CI, 0x20 SYS
}
// Node records (LRNODE_, 44 bytes): rceid @32, pgnoFDP @36, objidFDP @40 (u32 each).
// Insert: cbSuffix @44, cbPrefix @46, cbData @48 (u16); key/data at 50: prefix, suffix, data.
// Replace: cb @44 (u16, & 0x7FFF; bit 15 = DIFFHDR2), cbOld @46, cbNew @48; bytes at 50.
// Other per-type offsets: section 4.3.
```

Walk and size (reader), in outline:

```csharp
static int CbLGSizeOfRec(ReadOnlySpan<byte> r) {        // r = the record bytes available (at least 1)
    byte t = r[0];
    if (t >= 102) throw new InvalidDataException("lrtyp");
    int fixedSize = FixedCb[t];                          // table of section 3.1 'cb' column (0 = variable)
    if (fixedSize != 0) return fixedSize;
    switch (t) {
        case 14: return 43 + U16(r, 40) + ((r[42] & 4) != 0 ? 4 : 0);
        case 15: return 75 + U16(r, 72);
        case 16: return 7 + U16(r, 4);
        case 19: case 20: case 45: case 59: return 3 + U16(r, 1);
        case 22: case 61: return 5 + U16(r, 3);
        case 27: return 102 + U16(r, 96) + U16(r, 98) + U16(r, 100);
        case 62: return 110 + U16(r, 96) + U16(r, 98) + U16(r, 100) + U32(r, 106);
        case 28: return 88 + U16(r, 86);
        case 63: return 96 + U16(r, 86) + U32(r, 92);
        case 29: return 50 + U16(r, 44) + U16(r, 46) + U16(r, 48);
        case 30: return 48 + U16(r, 44) + U16(r, 46);
        case 31: return 52 + U16(r, 44) + U16(r, 46);
        case 33: case 34: return 50 + (U16(r, 44) & 0x7FFF);
        case 36: return 56 + U16(r, 44) + U16(r, 46) + U16(r, 54);
        case 37: return 54 + U16(r, 44) + U16(r, 46);
        case 93: return 58 + U16(r, 44) + U16(r, 46);
        case 38: return 46 + U16(r, 44);
        case 39: return 51 + U16(r, 44) + U16(r, 46);
        case 48: return 46 + U16(r, 44);
        case 54: return 7 + U32(r, 3);
        case 60: return 35 + U16(r, 33);
        case 64: return 54 + U16(r, 52);
        case 65: return 96 + U32(r, 88) + U32(r, 92);
        case 67: case 68: case 69: case 70: case 71: case 72: case 73: case 74: case 75:
        case 82: case 83: case 84: case 85: case 86: case 87: case 88: case 89: case 90: case 91:
            return 5 + U32(r, 1);                        // LRIGNORED family; note 68/70/72/74 have fixed meaning but same rule
        case 76: return 7 + U16(r, 5);                   // LRFRAGMENTBEGIN
        case 77: return 3 + U16(r, 1);                   // LRFRAGMENT
        default: throw new InvalidDataException("no size rule for lrtyp " + t);   // 40,41,43,44,47,55,56
    }
}
```

Note: for LRIGNORED types the table values are 0 (variable) in source and binary, so the switch is used. The
types 68, 70, 72, 74 have fixed meaning (10, 44, 50, 15 bytes) and are covered by the same `5 + Cb` rule.

## 8. Reader-relevant vs ignorable

Reader-relevant (must parse): LRPAGE_ and LRNODE_ fields; Insert/Replace/ReplaceD/FlagDelete/Delete/FlagInsert*/Delta/
SetExternalHeader; NewPage; Split2/Merge2 headers and trailers; the DIFFHDR decode (section 6.1); preimage compression
flags (5.3, needs the decompressor); Begin/Commit/Rollback families for transaction state; CreateDB/AttachDB/DetachDB
for catalogue state; the fragment rule (section 6.3).

Ignorable for a read-only content reader: NOP, NOP2 (71), MS, Fill/End, Trace, JetOp, ForceWriteLog, PagePatchRequest,
ScanCheck/ScanCheck2 (no content change), Checksum (42, v7 framing), Ignored* (67-75 except where noted, 82-91), the
backup records (19, 20, 46, 60) and ExtRestore (45, 59), Init/Term/RecoveryQuit (lifecycle, see redo), and the
fragment transport records (76, 77) once reassembled.

## 9. Verification (what was checked on the samples, and what was not)

Tool: `N:\refs\esent\verify\logrecords_verify.py` (imports the unmodified `logfile_verify.py` helpers for header parse,
segment checksum and esentutl Last Lgpos; sizes come only from this file). Output: `verify\out\logrecords_verify_output.txt`.

**Section A (tables):** source-derived `mplrtypn` and `mplrtyplrd` against the IDA dumps: 102 entries each, 1 difference each (lrtyp 42).

**Section B-C (walk, 148 files: 8 sets x 16-20 generations, clean and dirty):**

| Check | Result |
|---|---|
| Records walked with own size algorithm | 723,411 (esentutl /v: 723,411) |
| Per-name counts walk vs esentutl | identical in every file (totals equal) |
| Every esentutl record start reached (after the logfile display rule) | 723,411 / 723,411; name of each record matches |
| Walk ends at the first non-VALID segment (esentutl Last Lgpos) | 148 / 148 |
| Record crossing a segment boundary, unknown lrtyp, fragment size mismatch | 0 |
| Open fragment at end of valid run | 1 (p16384 dirty tst.log, dropped as incomplete, consistent with logfile.md) |
| Fragmented logical records reassembled | 27,910 (each total equals the computed size) |

**Section D (field checks against the esentutl text):**

| Record (lrtyp) | Fields compared | Compared | Mismatch |
|---|---|---|---|
| Insert (29) | dbtime, dbtimeBefore, trxBegin0, level, procid, dbid, pgno, iline, flags, cbPrefix, cbSuffix, cbData, rceid, objid, payload bytes | 249,624 | 0 |
| FlagDelete (32) | base fields, flags, rceid, objid | 1,933 | 0 |
| Delete (35) | base fields, flags, objid | 3,119 | 0 |
| Replace (33) | base fields, flags, cb, cbNew, cbOld, rceid, objid, payload | 19,541 | 0 |
| ReplaceD (34) | base fields, flags, cb, cbNew, cbOld, rceid, objid, diff length rule | 104 | 0 |
| ReplDiff entries (34) | offset, width (1B/2B), kind, cbNew, cbOld, data prefix | 192 | 0 |
| FlagInsertAndReplaceData (31) | base, flags, cb, rceidInsert, rceidReplace, objid, payload | 4 | 0 |
| UndoInfo (36) | base (no dbtime), cbBookmarkKey, cbBookmarkData, cbData, rceid, objid, payload | 3,980 | 0 |
| NewPage (95) | dbtimeAfter, procid, dbid, pgno, objid | 15,298 | 0 |
| Split2 (62, split form) | dbtime, dbtimeBefore, trxBegin0, level, procid, pgno, iline, pgnoNew, parent dbtime (0 if no parent), pgnoParent | 15,162 | 0 |
| Split2 (62, ParentOfSplitPage form) | dbtime, dbtimeBefore, trx, level, procid, parent dbtime, pgno | 15,058 | 0 |
| Delta (37) | base, flags, delta (i32), offset (u16), rceid, objid | 184 | 0 |
| SetExternalHeader (38) | base (dbid, pgno, flags), cb, payload | 287 | 0 |
| ExtendDB (68) | dbid, pgnoLast | 68 | 0 |
| NOP2 (71) | printed Cb equals size - 5 | 1,344 | 0 |
| SetDbVersion (92) | dbid, ulDbMajorVersion, ulDbUpdateMajor, ulDbUpdateMinor | 8 | 0 |
| CreateDBFinish (79) | procid, dbid | 8 | 0 |

Flags: each printed name (U/NU, V/NV, D/ND, SP/NSP, SYS/USR, CI/NCI) was checked against the bits in 5.1 and matched.

**Not field-checked (only sizes/counts via the walk):** Merge2 (63, 260), Create (24/25), Convert (58), Begin/Commit
(5, 6, 8, 9), macro records (11, 12, 67, 73), Trace (22), Init2/Term2 (49, 50), BeginDT and Begin0 bitfield (5.5, two
records checked by hand). For these the walk proves the size because every following record start is reached.

**Not verified by the samples at all (source/binary tables only):** types listed as absent in section 3.1 (for example
Split 27, Merge 28, FlagInsert 30, Undo 39, Scrub 64, PageMove 65, RootPageMove 96, ExtentFreed 100/101, ScanCheck2 98,
ShrinkDB3 99, Delta64 93, Backup2 60, ExtRestore 45/59, all LRIGNORED types except 67, 68, 71). Their layouts are from
source field lists; their sizes agree with the binary table and the binary CbLGSizeOfRec switch formula.

**Diff apply:** the algorithm in 6.1 was checked for length (cbNewData) and for entry decode; the full byte-level output
needs the page's old bytes and was not computed.

## 10. Open questions

1. Preimage decompression: the reader decodes dehydration and the Xpress scheme (redo.md 5.9); 7 preimages were decoded and compared in the dirty sets. The reader has only the scheme of compression.md 2.1 (all 7 decoded preimages used it). The record does not say whether Xpress10 or LZ4 was used (the choice depends on log format feature flags, logapi.cxx:3228-3240); a preimage in another scheme would fail decoding or the page-size check and the replay stops with an error. 196 sample preimages are compressed ([X] 176, [DX] 18, [D] 2).
2. Diff apply output (6.1): applied by the reader against the page image (redo.md 4); verified by the strict compare.
3. LRLOGBACKUP (60): the split of its 28 bytes into BKINFOTYPE and BKINFO is unknown (BKINFO not read in source).
4. LRCOMMITCTX vs LRCOMMITCTXOLD (both lrtyp 69): which layout current writers emit is not confirmed; no samples.
5. Lrtyp 55 (PrepRollback) cannot be sized by CbLGSizeOfRec in source or binary; no sample has one. Use 3 bytes only if
   such a record is seen; otherwise treat as an error.
6. Lrtyp 42 (LRCHECKSUM): present in the binary only (v7 framing enabled). No 7.x logs were available (logfile.md 13).
7. FlagInsert (30) / FlagInsertAndReplaceData (31) key split: cbKey is prefix+suffix bytes in that order; the writer was
   read for rgdata order, not the reader's use of the prefix. Not in samples (31 has 4).
8. EMPTYPAGE element size (LREMPTYTREE trailing list): the reader does not read the list; it empties the tree from the page itself (redo.md 5.8a).
9. LRSCANCHECK2 ScanCheckSource enum values (scsDbScan and others) were not listed; only the mask 0x03 is documented.
10. LRPAGEPATCHREQUEST, LRSCRUB, LRPAGEMOVE, LRROOTPAGEMOVE, LREXTENTFREED(2) and the ShrinkDB family are layout-only
    (no sample). Field offsets come from the struct definitions and the binary formulas where a formula exists.
11. Binary functions for the diff apply (ErrLGGetAfterImage, LGDumpDiff) and for the Insert/Split writers were not
    decompiled; the diff format is from source and confirmed by the 192 esentutl ReplDiff lines.
12. The source value for lrtyp 46 (LRLOGBACKUP_OBSOLETE, 5) and 60 (35) agree with the binary, but for 60 the source
    size is derived from the binary offsets (see 10.3).

## 11. Functions analysed

| Address / source | Name | Role |
|---|---|---|
| 0x180006420 | CbLGSizeOfRec (`logread.cxx:3192`) | record size: fixed table + variable switch (BIN-OK, decompile reviewed case by case) |
| 0x1800034B8 | CbLGFixedSizeOfRec (`logread.cxx:3544`) | fixed size from mplrtypn table, 0 for lrtyp >= 102 (BIN-OK) |
| `logread.cxx:3057-3170` | mplrtyplrd | size table (source) |
| `logread.cxx:3530-3540` | mplrtypn | fixed structure sizes (source) |
| `logread.cxx:2273-2348` | fragment and segment record walk | fragment checks (source) |
| `logread.cxx:1686-1702` | terminal records not fragmented; NOP handling | source |
| `logapi.cxx:7122-8720` | LrToSz | dump format per record (used for the field checks) |
| `logapi.cxx:7150-7170` | flag names (U/NU, V/NV, ...) | dump names for node flags |
| `logapi.cxx:272-620` | ErrLGInsert, ErrLGFlagInsert*, ErrLGFlagInsertAndReplaceData | writer: record layout and rgdata order (source) |
| `logapi.cxx:3461-3780` | ErrLGSplit | writer: split trailer order (source) |
| `logapi.cxx:3781-4000` | ErrLGMerge | writer: merge trailer order (source) |
| `logapi.cxx:3210-3268` | LGICompressPreImage | preimage dehydrate and compress flags (source) |
| `logapi.cxx:3269` | ErrLGIDecompressPreimage | preimage decode entry (source, body not read) |
| `logdiff.cxx:37-135` | LGDumpDiff | ReplDiff dump format (source) |
| `logdiff.cxx:150-225` | diff writer (header, lengths) | DIFFHDR / DIFFHDR2 encoding (source) |
| `logdiff.cxx:1156-1280` | ErrLGGetAfterImage | diff apply (source) |
| `inc\logapi.hxx:15-1100` (and onward to 2575) | LR* structs | field offsets (source) |
| `inc\daedef.hxx:5795` | FIsSmallPage | small-page rule for DIFFHDR (source) |
| `verify\logrecords_verify.py` | cb_lr, walk_log, compare_fields, parse_diff | this verification |

No IDA types or comments were created or changed.

## 12. Summary of the walk rule (for implementers)

Size: section 7 `CbLGSizeOfRec`. Layouts: sections 4.2-4.3. Diff: 6.1. Fragments: 6.3. Constants: section 5. Reader action: section 3.1.


## Change log

- 2026-12-08: final sync with the replay fix pass. Added column "reader (final)" to table 3.1. Types without a page effect checked in `logredo.cxx` and ignored: 17, 51, 45, 59, 46, 60, 66, 69, 70, 72, 78, 94, 99 (file size only), 81, 97, 98, 100, 101. CreateDB (14) is an attach (dbid @3, signDb @0xC); DetachDB (16) closes the database (dbid @3). Scrub (64), PageMove (65), RootPageMove (96) and PrepCommit/PrepRollback (54, 55) are not redone and the reader refuses them; value 56 is not a record. Fragments (76, 77) are reassembled at stream level. Layouts of 30, 31, 36, 37, 93 stated. Split2 splitoper 3: the leaf record (type 31) carries LR flag 0xFFFFFFFFFFFFFFFF in its dbtimeBefore field, like the Insert and Replace leaf operations.
- 2026-12-07: `splittype` values corrected to the btsplit.hxx enum (0 Vertical, 1 Right, 2 Append). Preimage decode is `ErrLGIDecompressPreimage` at `_log\logredo.cxx:7868` (a same-named function at `ese\logapi.cxx:3269`, role not read); the replay decodes flag 0x2 with the reader's Xpress decoder and rehydrates flag 0x1 as `CPAGE::RehydratePage` does (7 preimages decoded in the dirty sets).
