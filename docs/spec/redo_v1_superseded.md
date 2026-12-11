# ESE recovery: redo and undo (area `redo`)

Scope: the algorithm a read-only reader must reproduce to present the logical contents of a DIRTY-shutdown
database: start position, record order, the dbtime redo rule, the page effect of each page-oriented record,
transactions and undo, and what can be skipped. Source: `N:\refs\esent\ref\ese-src\dev\ese\src` (Aug 2022,
format 9600). Binary: esent.dll 10.0.26100 (format 9620, same log format; see `delta9620.md`).
Layouts of records are owned by the record worker (`logrecords.md`, not yet written when this was written):
fields are cited by their source names (`logapi.hxx`) and the esentutl short names used in the dumps.

Evidence tags: **BIN-OK** = decompiled/checked in the 10.0.26100 binary (address given). **SMP** = checked on
the dirty ground-truth samples (`verify\redo_survey.py`). **SRC** = source only. **SKETCH** = the flow is
read but the page-level body of that function was not read line by line (listed in section 11).
Where the file does not say, the status is UNKNOWN.

Note on file layout: the brief names `split.cxx` / `merge.cxx`; they do not exist in this tree. Split and
merge are implemented in `_log\logredo.cxx` (redo driver) and `bt.cxx` (page effect: `BTIPerformSplit`,
`BTISplitMoveNodes`, ...).

## 1. Summary

- Redo starts at the checkpoint position `CHECKPOINT.le_lgposCheckpoint` (`ErrLGRRedo`, logredo.cxx:14031 +30),
  not at the database header. It reads every record from there to the end of the valid log in file order.
  A record is applied to a page only when the page's dbtime shows that the record is the next change to it
  (section 3). Everything else is skipped.
- The dbtime rule is confirmed in the binary (`FLGNeedRedoCheckDbtimeBefore` @ 0x18000ACE4, BIN-OK):
  redo if `dbtimeAfter > page.dbtimeDirtied`; if the page is not at `dbtimeBefore` either it is recorded as
  "too old" (only when a redo map is in use) or the redo fails. Pages past EOF, all-zero pages and pages from
  a revert/shrink are handled by the redo maps (section 3.3).
- Split, merge and root-page-move are logged inside a MACRO (MacroBegin ... MacroCommit). The records of a
  macro are buffered per session and applied only at MacroCommit; an unfinished macro is dropped. Splits and
  merges are never undone; they are physical and final once their macro commits.
- Node operations (Insert, FlagInsert, FlagInsertAndReplaceData, Replace, ReplaceD, FlagDelete, Delete, Delta,
  SetExternalHeader, EmptyTree) change a single node on one page; the page primitives are in section 5.
- Uncommitted work at end of log is rolled back by the engine through the version store (RCE chain rebuilt
  during redo). A reader must reverse those operations itself (section 6). Samples: p4096, p8192 and p16384 end
  with open level-1 sessions (section 9, section 15); p32768 has none. Round 2 result: the dbtime rule has
  0 violations on all four dirty sets (section 9).
- Binary (round 2): every ErrLGRIRedo* handler symbol in esent.dll 10.0.26100 that the dispatch calls has a source
  definition in logredo.cxx (section 16). The lrtyp-to-handler jump table was NOT decoded, so the claim that
  the binary dispatches the same lrtyp set is not verified here.

## 2. Coverage of the brief (status table, round 2)

Status: **FULLY SPECIFIED** = every page effect is stated from source (and BIN-OK where marked) and, where the
samples contain the type, the dbtime rule holds with 0 violations (section 9). **SKETCHED** = flow and page steps
known, at least one helper body not read (listed in section 11). **MISSING** = not specified.

| Item | Status | Where |
|---|---|---|
| Redo start, checkpoint, generations | FULLY SPECIFIED | 3.1 |
| Record loop, macro buffering, lrtyp dispatch | FULLY SPECIFIED (source); binary: handler names BIN-OK, jump table not decoded | 4, 16 |
| dbtime rule | FULLY SPECIFIED; BIN-OK (`FLGNeedRedoCheckDbtimeBefore` @ 0x18000ACE4); SMP 0 violations | 3.3, 9 |
| Page access outcomes (trimmed, beyond EOF, uninitialised, revert) | FULLY SPECIFIED | 3.4 |
| NewPage | FULLY SPECIFIED; SMP 0 violations (4097 records in p4096) | 3.5, 14.2 |
| Node ops Insert, FlagInsert, FlagInsertAndReplaceData, Replace, ReplaceD, FlagDelete, Delete | FULLY SPECIFIED; SMP 0 violations | 5 |
| UndoInfo (36) | FULLY SPECIFIED: no page effect, no dbtime test (logredo.cxx:3112) | 5.1, 6.2 |
| Undo (39) | SKETCHED: dbtime-tested like a node op (logredo.cxx:3112); not in samples | 6.5 |
| Delta / Delta64 | SKETCHED: page test and counter contract; ErrNDDelta body not read; SMP 23 per set, 0 violations | 14.4 |
| SetExternalHeader | SKETCHED: page test read; ErrNDSetExternalHeader body not read; SMP 0 violations | 14.4 |
| Split / Split2 (all splittypes, preimage, parent, sibling) | FULLY SPECIFIED; SMP 0 violations (8133 records in p4096) | 7.1 |
| Merge / Merge2, mergetype 0 and 2 (FullRight) | FULLY SPECIFIED for the page steps (BTIPerformMerge read); SMP 4 records per set, 0 violations | 7.2 |
| Merge mergetype 1, 3, 4, 5, 6 | SKETCHED: same steps; BTIMergeDeleteFlagDeletedNodes and ErrLGRIRedoInitializeMerge bodies not read; not in samples | 7.2 |
| PageMove (65) | SKETCHED: redo driver read; BTPerformPageMove parent-pointer step not read; not in samples | 7.2, 14.3 |
| RootPageMove (96) | SKETCHED: dispatch and steps listed; ErrLGIRedoRootMoveStructures and SHKPerformRootMove not read; not in samples | 7.3 |
| CreateSEFDP (25) / CreateMEFDP (24) / ConvertFDP2 (58): root, OE, AE, parent | FULLY SPECIFIED for which pages are read, tested and created; SMP 0 violations (parent is NOT written) | 14.1 |
| FDP space header content (rgext, SPACE_HEADER) | MISSING (not read) | 14.1 |
| EmptyTree (48) | SKETCHED: per-page test and NDSetEmptyTree read; EMPTYPAGE entry layout not read; not in samples | 14.4 |
| Scrub (64) | SKETCHED: test and dbtime set read; ErrNDScrubOne* bodies not read; not in samples | 14.4 |
| PagePatchRequest (66) | SKETCHED: reader cannot apply (content comes from another copy); not in samples | 14.4 |
| ExtendDB (68) / ShrinkDB (78, 94, 99) / TrimDB (81) | SKETCHED: file-size effect; DB header update bodies not read; ExtendDB in samples | 14.5 |
| ExtentFreed (100, 101) | SPECIFIED as no page effect when RBS is off (redo map clear only); not in samples | 14.5 |
| Transactions Begin/Commit/Rollback/Macro | FULLY SPECIFIED; SMP (level bookkeeping consistent) | 6.1, 6.3 |
| Undo of open sessions at end of log | FULLY SPECIFIED per operation (15.1-15.2); UNRESOLVED on samples (15.3 contradiction) | 15 |
| End-of-log rollback mechanism | SKETCHED: ErrVERRollback / ErrVERIUndo*Physical read; RCE rebuild during redo not read | 6.4, 15 |
| Redo-map verification at end | SKETCHED (outline) | 11 |
| Attach / CreateDB signature matching | PARTIAL | 11 |

MISSING (not specified at all): FDP space-header bytes, the EMPTYPAGE struct, ErrNDSetExternalHeader and
ErrNDScrubOne* bodies, the binary jump table of ErrLGRIRedoOperation (which lrtyp values map to which handler in the
binary; only the names and a few cases are checked, section 16).

## 3. Overall algorithm

### 3.1 Start position and generations

Source: `ErrLGRRedo` (logredo.cxx:14031), `ErrLGSoftStart` (14809), `LGFakeCheckpointToLogFile` (14742).

```
checkpoint = read tst.chk (CHECKPOINT, 2 copies; dbheader.md 2.4)
lgposRedoFrom = checkpoint.le_lgposCheckpoint        (logredo.cxx:14065 +30 comment: based on the checkpoint)
open generation lgposRedoFrom.lGeneration             (ErrLGRIOpenRedoLogFile; missing -> JET_errMissingPreviousLogFile)
position at first record >= lgposRedoFrom             (ErrLGLocateFirstRedoLogRecFF, logread.cxx:1927; SRC)
ErrLGRIRedoOperations: redo every record to end of valid log (section 4)
```

Missing `tst.chk` (ErrLGSoftStart, logredo.cxx:15120-15230; SRC):
1. Delete the stale .chk if the checkpoint is not used.
2. If `fInferCheckpointFromRstmapDbs` (restore only): use the generation of the restore map.
3. Else take the lowest generation present in the log directory (`ErrLGGetGenerationRange`). If there is none,
   use the current log generation (`GetCurrentFileGen`).
4. `LGFakeCheckpointToLogFile` sets the checkpoint to `(gen, isec = csecHeader, ib = 0)` and copies the
   attach list from the generation's header (rgbAttach). A reader without .chk should therefore start at the
   lowest present generation, and must still read the attach list from that generation header (logfile.md 3).

Required generations (dirty database; SRC `ErrLGCheckDatabaseGens` logredo.cxx:13614 and
`ErrLGCheckDBGensRequired` 13640; header fields dbheader.md 3.2):
- Every generation in `[le_lGenMinRequired .. le_lGenMaxRequired]` must exist; a missing one below the
  highest is JET_errRequiredLogFilesMissing / missing-high-log report.
- `le_lGenMaxCommitted` must also exist (JET_errCommittedLogFilesMissing, logredo.cxx:13614-13650).
- A reader must fail (not guess) when any required generation is absent. The open generation after the
  last present one ends the replay (logfile.md section 9 rule 3).

Samples (SMP, section 9): all four dirty sets have dbstate 2, lGenMinRequired 1, checkpoint (gen 1, isec 1,
ib 0), and every required generation present.

### 3.2 Record order and end of log

- Records are applied strictly in log order (`LGPOS`). A record that cannot be read ends the replay:
  `errLGNoMoreRecords` at the end of the valid run (logfile.md section 8); a gap in the generations gives
  JET_errLogFileCorrupt (`ErrLGRIRedoOperations` 11870+; SRC).
- The valid end of the log is the first non-VALID sector (logfile.md 8). A record that starts in a sector and
  whose fragments are incomplete at the end is dropped (logfile.md 8, item 4).
- `lrtypRecoveryQuit` / `lrtypTerm` / `lrtypTerm2` / `lrtypRecoveryQuitKeepAttachments` end the replay: the
  end-of-redo processing runs (`ErrLGRIEndAllSessions`, section 6.5). `lrtypShutDownMark` only records the
  position (`m_lgposRedoShutDownMarkGlobal`, `m_fLastLRIsShutdown`).

### 3.3 Redo condition (the dbtime rule)

Source: `FLGINeedRedo` (logredo.cxx:253), `FLGNeedRedoCheckDbtimeBefore` (336), `FLGNeedRedoPage` (446).
Binary: `FLGNeedRedoCheckDbtimeBefore` @ 0x18000ACE4 (518 bytes), decompiled and read (BIN-OK, see the
`decomp\18000ACE4.c` file).

Definitions: `P` = page's `dbtimeDirtied` (PGHDR+0x08, page.md 2.1). `B` = record `le_dbtimeBefore`. `A` = record
`le_dbtime` (dbtimeAfter). "Trimmed" = the CSR was marked trimmed by an earlier access (see 3.4).

```
// FLGNeedRedoCheckDbtimeBefore(ifmp, csr, A, B)
redo = (csr.state != trimmed) && (A > P)                      // BIN-OK: byte csr+15 != 1, and a3 > *csr
if redo and P == B:                       -> apply the record
if redo and P != B:
    if P < B and FRedoMapNeeded(ifmp):    // page is missing earlier changes
        set redo-map BadDbTime(pgno, err = JET_errDbTimeTooOld (-566)); flag pending redo-map entries (BIN-OK |=2 at +304)
        redo = false                      // record skipped, page kept out of the redo
    else:                                 // P > B (too new) or P < B without a redo map
        ErrLGRIReportDbtimeMismatch -> err (JET_errDbTimeTooOld / TooNew / BeyondMaxRequired)  -> redo FAILS
if not redo and not trimmed and no future-log data and err ok:
    ErrLGRIReportDbtimeMismatch -> redo FAILS              // page already at or past A, but the record is not
                                                            // consistent with P (source 336-445; binary 0x18000AD... LABEL_5)
```

So for a record with `A > P`, only `P == B` is applied. `P >= A` is "already on disk" (skip). `P < B` is "too
old": skipped and reconciled later through the redo map, or a fatal error without a redo map. `B < P < A` is
"too new": fatal. A reader must implement exactly these four cases.

Note on the last rule (`redo == false`): the engine checks `P >= A` as consistent. Given `A > P` is false,
the check reduces to: the record's `B` must not exceed `P` unless the database has data from future logs.
Source `ErrLGRIReportDbtimeMismatch` (269) is an event report plus an error; the binary has the same
structure (`ErrLGRIReportDbtimeMismatch(... , 1)` at LABEL_25/28). BIN-OK for the call structure.

### 3.4 Page access and the redo map (ErrLGIAccessPage, logredo.cxx:599)

Applies to every page-oriented record before 3.3 is evaluated (SRC; the binary function is @ 0x18000A70C,
1267 bytes, not decompiled here: SKETCH for the binary side).

1. If the pgno is already in the zeroed/reverted maps of the database (`FPgnoInZeroedOrRevertedMaps`): mark the
   CSR trimmed and skip the record (`errSkipLogRedoOperation`).
2. Read the page. Outcomes:
   - `JET_errFileIOBeyondEOF` (pgno past the end of the file): unless `fUninitPageOk` and the DB has
     `FOlderDemandExtendDb`, add the pgno to the **Zeroed** redo map, mark trimmed, skip.
   - `JET_errPageNotInitialized` (all-zero page, error -1019): same, unless `fUninitPageOk` (NewPage path).
   - Page `FShrunkPage()` (shrink marker) or `FRevertedNewPage()` (dbtimeRevert): add to the **DbtimeRevert**
     (or DbtimeRevertIgnore if `FPageFDPDelete`) map and skip; scrub records skip without a map entry.
   - Any other read error: reported and returned.
3. Otherwise the page is latched and the dbtime rule (3.3) decides.

Redo maps must be empty at the end of recovery, or the redo fails (`ErrLGIVerifyRedoMapForIfmp`, logredo.cxx
13480): `Zeroed` entries must be reconciled (their pages must have been initialised by a later record), `BadDbTime`
entries are a fatal JET_errDbTimeTooOld, `DbtimeRevert` entries are JET_errRecoveryVerifyFailure. SRC; the
reconcile step (`ErrLGRIClearRedoMapDbtimeRevert`, logredo.cxx:2209; `ErrLGRIMacroClearRedoMapDbtimeRevert`
2295) clears an entry when a later record for the page applies. A reader that cannot reproduce the redo maps
must treat any page touched while in a map as unknown and fail the open instead of guessing.

### 3.5 New pages (ErrLGRIAccessNewPage logredo.cxx:881, ErrLGRIRedoNewPage 9083)

- If the database does NOT contain data from future logs (`!FContainsDataFromFutureLogs`), a NewPage record is
  always redone (no dbtime test). SRC.
- If it does, `ErrLGIAccessPage(..., fUninitPageOk = TRUE)` is used and the dbtime rule decides.
- The redone page is a pre-init page (CPAGE::PreInitializeNewPage_, cpage.cxx:1999): zeroed, `fFlags = fPagePreInit
  (0x20000)`, `objidFDP = objid`, `cbFree = CbPageData()`, `ibMicFree = 0`, `itagState = 0`, `pgnoNext = pgnoPrev =
  0`, `dbtimeDirtied = dbtime`, and `fPageNewRecordFormat (0x800)` set. The record's dbtime is then written
  (`csr.SetDbtime`) and `FinalizePreInitPage` runs (cpage.cxx:2221; it does not change fFlags). SRC; the flags
  of a NewPage-only page stay fPagePreInit until a later op sets them. Split and merge set the flags from the
  record (`ConsumePreInitPage(fNewPageFlags)`, logredo.cxx:8040 region; section 7).

### 3.6 Session and PIB state during redo

- `ErrLGRIPpibFromProcid(procid)` maps the record's `le_procid` to a PIB (a session), creating it as needed.
  Sessions carry the transaction level and `trxBegin0`. SRC.
- `ErrLGRICheckRedoConditionInTrx` (logredo.cxx:2878): if the session has not yet done its first BT
  (`!FAfterFirstBT`), the record only updates counters (`fUpdateCountersOnly`): dbtimeCurrent, objidLast. The
  page is not touched. SRC.
- `ErrLGRICheckRedoCondition` (2806): records for a database with `LGPOS <= le_lgposAttach` of that database
  are counter-only (`FLGRICheckRedoConditionForAttachedDb`, 2747): this is the rule "replay only after the
  database was attached". With `m_fReplayIgnoreLogRecordsBeforeMinRequiredLog` also records before
  `le_lGenMinRequired` are counter-only.
- Records whose dbid is not mapped (`ifmp >= g_ifmpMax`) are skipped (counters not updated).
- The attach/create records (`lrtypCreateDB`, `lrtypAttachDB`, `lrtypCreateDBFinish`, `lrtypDetachDB`,
  `lrtypSignalAttachDb`, `lrtypReAttach`) open or check the database; `ErrLGRICheckRedoAttachDb` (logredo.cxx:5205)
  compares the database header `signDb` with the record's `signDb` (`fMatchingSignDb` at 5348) and
  `signLog` with the log header's `signLog` (`fMatchingSignLog`); a mismatch raises
  JET_errAttachedDatabaseMismatch (ErrLGIAttachedDatabaseMismatch, logredo.cxx:2139). SRC; the rules around a
  dirty-and-patched header (`JET_dbstateDirtyAndPatchedShutdown`, 5340-5390) were read and are not needed for
  the 4 sample sets (their dbstate is 2 = DirtyShutdown).

Reader rule for dbid -> database: take the attach list from the checkpoint (or the generation header when no
checkpoint); an `lrtypAttachDB` record with a matching `signDb` binds the dbid; any dbid not bound by then
is ignored for redo. The samples have one database, dbid 1 (dbheader.md 2.5, SMP).

### 3.7 Redo of the file size

`lrtypExtendDB` (`ErrLGRIRedoExtendDB`, logredo.cxx:11024), `lrtypShrinkDB*` (11108), `lrtypTrimDB` (11412),
`lrtypExtentFreed*` (11497) change the database file size and the space map. They are SKETCH (section 11).
For a read-only reader: the page content of pages in an extended range is zero until a record writes it
(section 3.4); pages in a shrunk range are unreadable (BEYOND EOF) and go into the redo map.

## 4. Record dispatch (ErrLGRIRedoOperations, ErrLGRIRedoOperation)

`ErrLGRIRedoOperations` (logredo.cxx:11870, binary @ 0x180006AD4) reads records and dispatches on `lrtyp`.
The per-type handling below is from the switch at logredo.cxx:12130-12700 (main loop) and
`ErrLGRIRedoOperation` (6898-7709). Table columns: record type, action, the page effect section.

| lrtyp (esentutl short name) | Action in redo | Section |
|---|---|---|
| NOP, NOP2 (71), Trace, JetOp, Checksum, ForceWriteLog, ForceLogRollover, Backup/IncBackup/FullBackup (debug/backup only), ShutDownMark | ignored (position noted) | 10 |
| Init, Init2 (49), Term, Term2, RecoveryQuit*, RecoveryUndo | Init: end all sessions then re-init; Term/RecoveryQuit: end-of-redo (6.5) | 6.5 |
| Begin, Begin0, Commit, Commit0, Rollback, Refresh | session level / trx state (6.1-6.3) | 6 |
| MacroBegin, MacroCommit, MacroAbort, MacroInfo/MacroInfo2 (ignored) | macro bracketing (5.4) | 5.4 |
| CreateDB, CreateDBFinish, AttachDB, DetachDB, SignalAttachDb, ReAttach | database attach/create checks (3.6) | 3.6 |
| CreateMultipleExtentFDP (24), CreateSingleExtentFDP (25), ConvertFDP2 (503 path), FreeFDP | FDP creation/conversion (7.6) | 7.6 |
| Split2 (27 is deprecated: `lrtypSplit`/`lrtypMerge` = BadLogVersion), Merge2, RootPageMove | macro-buffered, applied at MacroCommit (5.4, 7.2-7.4) | 7 |
| Insert, FlagInsert, FlagInsertAndReplaceData, Replace, ReplaceD, FlagDelete, Delete, Delta, Delta64, Undo, UndoInfo, SetExternalHeader, EmptyTree | node operation (`ErrLGRIRedoNodeOperation`, 6.4 / 5.1-5.3) | 5, 6 |
| NewPage | 3.5 | 3.5 |
| Scrub | `ErrLGRIRedoScrub` (3882) | SKETCH |
| PageMove, PagePatchRequest | `ErrLGRIRedoPageMove` (9310), `ErrLGRIRedoPagePatch` (9346) | SKETCH |
| ScanCheck, ScanCheck2 | `ErrLGRIRedoScanCheck` (9521): checks only (reader ignores) | 9 |
| ExtendDB, ShrinkDB/2/3, TrimDB, ExtentFreed/2, SetDbVersion | database-size/space records (3.7) | SKETCH |
| SLVPageAppend, SLVSpace (OBSOLETE) | `JET_wrnNyi` | 9 |
| CommitCtx, Ignored1..19 (placeholders) | ignored / client callback only | 9 |
| Split (1 type 27), Merge (28) | JET_errBadLogVersion (deprecated) | 7 |

Binary: the same set of lrtyp values is dispatched (delta9620.md section 1 and `verify\delta9620_lrtab_out.txt`:
102 entries, no new type; lrtyp 47 is unused in both). BIN-OK for the size table only. The switch body in the
binary was not decompiled; the dispatch set is the source set.

## 5. Node operations: page effect

### 5.1 Common path (ErrLGRIRedoNodeOperation, logredo.cxx:3027; binary @ 0x1800093E8, 4912 bytes)

```
ppib = session(le_procid); fSkip = ErrLGRICheckRedoConditionInTrx(...)        // 3.6
if fSkip: return
pfucb = ErrLGRIGetFucb(pgnoFDP, objidFDP, fUnique, fSpace)                    // table handle (reader: objid + pgnoFDP only)
err = ErrLGIAccessPage(ppib, csr, ifmp, le_pgno, objidFDP, fUninitPageOk=FALSE)   // 3.4
fRedoNeeded = (lrtyp == UndoInfo) ? FALSE : FLGNeedRedoCheckDbtimeBefore(csr, le_dbtime, le_dbtimeBefore)   // 3.3
csr.SetILine(ILine)                 // ILine = mle_iline of the record: the node index (not a tag index)
if fRedoNeeded: csr.UpgradeFromRIWLatch()
switch lrtyp: ... (5.2 - 5.3)
if fRedoNeeded: csr.SetDbtime(le_dbtime)       // page dbtimeDirtied := A
```

Key facts (SRC, verified by reading the switch):
- The record's `ILine` is the node index inside the page (line number). The page's tag for line `i` is
  `itag = i + ctagReserved` (page.md 4.2). Insert/Delete/Replace operate on that index.
- `fDIRRedo` and `dirflag` come from the record: `dirflag = FVersioned ? fDIRNull : fDIRNoVersion`. The
  version bit (`fNDVersion`) is set iff the record was versioned; the reader may ignore version bits (they
  affect only the version store), but must not change deletion state (fNDDeleted) incorrectly.
- Every node op sets the page dbtime to A (last line). Dirtying/logging flags do not change the page bytes.

### 5.2 Primitive page effects (node.cxx; CPAGE in cpage.cxx)

Notation: node = one tag's bytes. `Insert_`, `Replace_`, `Delete_` are the CPAGE primitives (section 8).
`NDInsert(cbPrefix)` builds the node bytes from `KEYDATAFLAGS` (`CdataNDIPrefixAndKeydataflagsToDataflags`):
[prefix-length word iff compressed (fNDCompressed)], [suffix-length word], [suffix bytes], [data bytes]; the
flags go into the tag's ib word (small pages: tag bits 13-15; large pages: first word of the node, bits 13-15).

| lrtyp | Redo effect on the page (fRedoNeeded TRUE) | Source |
|---|---|---|
| Insert | `NDInsert(pkdf)` at ILine (`Insert_` a new tag at itag = ILine + ctagReserved; the node is live). If versioned: RCE created, no page flag change | logredo.cxx:3318-3340; node.cxx:1153 |
| FlagInsert | `ErrNDGet` (node must be deleted), then `ErrNDFlagInsert`: clear fNDDeleted; set fNDVersion iff `!fDIRNoVersion && !FVersioningOff` | logredo.cxx:3350-3375; node.cxx:1792 (BIN-OK not checked) |
| FlagInsertAndReplaceData | Creates the deleted node's key with the new data (`ErrNDFlagInsertAndReplaceData`: data replaced and fNDDeleted cleared in one step) | logredo.cxx:3382-3440; node.cxx:1858 |
| Replace, ReplaceD | `ErrNDGet` gives the old data; for ReplaceD the new data is built by `ErrLGGetAfterImage` (section 5.4); then `ErrNDReplace` = `NDReplace(data)`: keep the key and flags, replace the data part (`Replace_`) | logredo.cxx:3443-3520; node.cxx:1285, 1659 |
| FlagDelete | `ErrNDFlagDelete`: set fNDDeleted (and fNDVersion iff versioned); no bytes move | logredo.cxx:3524-3545; node.cxx:2057 |
| Delete | `ErrNDDelete` (fDIRNull): physically remove the node (`NDDelete` = `Delete_`). Versioned readers may force a wait (`FVERActive`); a reader ignores that | logredo.cxx:3552-3589; node.cxx:2209, 1323 |
| Delta / Delta64 | `ErrLGRIRedoDelta` (3831): fRedoNeeded -> `ErrNDDelta<TDelta>(cbOffset, tDelta)`: add a signed TDelta (32/64-bit) to the integer stored at data offset cbOffset of the node (escrow counter) | logredo.cxx:3831; node.cxx:1982 SKETCH |
| SetExternalHeader | `ErrNDSetExternalHeader(data)` (node.cxx:2573): replaces the external header tag (itag 0) data; validates against existing node prefixes | logredo.cxx:3593-3625; node.cxx:2573 SKETCH |
| UndoInfo | no page change (`fRedoNeeded = FALSE` by construction). It rebuilds the RCE of an op already on disk. See 6.2 | logredo.cxx:3340-3390 (`lrtypUndoInfo` block) |
| Undo | `VERRedoPhysicalUndo` (`ver.cxx`, binary @ 0x180146DD0): applies the logged inverse operation to the page when fRedoNeeded | logredo.cxx:3390-3420 |
| EmptyTree | `ErrLGRIRedoFreeEmptyPages` (2943; binary 0x1803028B8) frees the pages of the emptied tree, then `NDSetEmptyTree(csr)` on the root | logredo.cxx:2943, 3625-3645 SKETCH |

The page dbtime is set to A after the node op, as in 5.1.

### 5.3 Versioned records (for the reader: what to ignore)

For a versioned record the engine also creates an RCE (ErrVERModify) in the version store, for Insert,
FlagInsert, FlagInsertAndReplaceData, Replace/ReplaceD, FlagDelete and Delta; the RCE is created even when the
page redo is not needed (Insert: logredo.cxx:3323-3328; FlagInsert: 3360-3366; Replace: 3488-3500 only when
redo is needed, otherwise `ErrRegisterDeferredRceid`). The RCE carries the old value for rollback. A reader
does not need the RCE, but it needs the same old values to undo (section 6.2).

### 5.4 ReplaceD: the diff format (logdiff.cxx:1150 ErrLGGetAfterImage; logapi.hxx DIFFHDR / DIFFHDR2)

`LRREPLACE` (ReplaceD) stores a diff of the old data against the new data. `mle_cb & 0x7FFF`... (`Cb()`) is the diff
size; the high bit `fDiff2` (`FDiff2()`) selects the header form. Decoded by `ErrLGGetAfterImage` (BIN-OK
@ 0x1801374FC, function exists; the diff loop was read in source):

```
DIFFHDR  (2 bytes, LE):  ib = bits 0-12 (offset in OLD data), 0x2000 fReplaceWithSameLength, 0x4000 fInsert, 0x8000 fUseTwoBytesForDataLength
DIFFHDR2 (3 bytes):      ib (u16), flags byte: 0x20 fReplaceWithSameLength, 0x40 fInsert, 0x80 fUseTwoBytesForDataLength
                         (DIFFHDR2 used when the record's fDiff2 is set; DIFFHDR otherwise)

old = node data (ErrNDGet: pfucb->kdfCurr.data); new = empty output
repeat while diff bytes remain:
    h = read DIFFHDR or DIFFHDR2
    copy old[ oldPos .. h.ib ) to new                         // unchanged run; oldPos advances
    n = read 1 byte, or 2 bytes if fUseTwoBytesForDataLength  // length of new data
    if fInsert:  copy n bytes of diff to new                  // pure insertion; old not consumed
    else:
        m = (fReplaceWithSameLength) ? n : read 1 or 2 bytes  // length of old data replaced
        copy n bytes of diff to new; oldPos += m
copy old[oldPos .. end) to new                                // tail (logdiff.cxx, after the loop; verified only
                                                              //  by the bounds checks, see open questions)
check: len(new) == lrtypReplaceD.cbNewData (mle_cbNewData); new < cbPage (else JET_errLogCorrupted)
```

Bounds: every `ib` must be >= the running old position and within the old data; the new length must stay
below the page size; any violation is JET_errLogFileCorrupt (logdiff.cxx:1150-1260, read).

### 5.5 Sample evidence for node ops (SMP)

Per-type counts from the dirty dumps (section 9): Insert, Replace, FDelete (FlagDelete), Delete, Delta, ReplaceD,
FInsertRD (FlagInsertAndReplaceData) and SetExtHdr all occur. Every sample has versioned Inserts (`U:V:`) and
non-versioned Replaces (`U:NV:`), so the reader must handle both.

## 6. Transactions, versions and undo

### 6.1 Begin / Commit / Rollback

- `lrtypBegin`, `lrtypBegin0`: set the session level (`to:` in the dump) and `trxBegin0`. Begin0 starts a level 0
  transaction (level 0 -> 1 or 2 in the samples: "Begin0 (5,from:0,to:2)"); Begin raises the level by one.
- `lrtypCommit0` (level to 0): sets `trxCommit0`, runs the commit callbacks, `VERCommitTransaction`, then
  `LGICleanupTransactionToLevel0` (logredo.cxx:7118-7150; SRC).
- `lrtypCommit` (to level n > 0): `VERCommitTransaction(ppib)` only (level change), SRC.
- `lrtypRollback(levelRollback)`: `ErrVERRollback(ppib)` once per level (logredo.cxx:7152-7180, SRC). Rollback
  records are replayed, not re-decided: the undo operations they contain are already in the log as
  lrtypUndo records and are applied by 5.2 (`VERRedoPhysicalUndo`).
- Levels: the dump prints `to:` for Begin/Commit lines; a session at level > 0 at end of log is uncommitted (6.5).

### 6.2 Before images and why UndoInfo exists

Versioned operations are undone at rollback by logical inverses. What the engine needs at rollback:

| Op | Undo (inverse) | Needs before-image? | Source |
|---|---|---|---|
| Insert (versioned) | FlagDelete of the bookmark (operInsert RCE) | no (key only) | ver.cxx; FVERIAddUndoInfo (ver.cxx:1610) returns FALSE for operInsert |
| FlagInsert, FlagInsertAndReplaceData | FlagDelete of the bookmark | no | same |
| FlagDelete | restore fNDDeleted = 0 (operFlagDelete RCE) | yes: UndoInfo record (FVERIAddUndoInfo returns TRUE) | ver.cxx:1636-1641 |
| Replace / ReplaceD (non-empty diff) | restore old data (operReplace RCE, cbDelta) | yes: UndoInfo record (returns !FEmptyDiff) | ver.cxx:1630-1636 |
| Delta / Delta64 | negative delta (`_VERDELTA`) | no (delta is logged) | ver.cxx; FVERIAddUndoInfo else-branch |
| Physical Undo (lrtypUndo) | replayed from log (already the inverse) | payload in the record | logredo.cxx Undo case |

`FVERIAddUndoInfo` (ver.cxx:1610-1658, SRC) decides when BF writes an UndoInfo record before flushing a page
that holds uncommitted RCEs (`ErrLGUndoInfo`, bf.cxx:3706, logapi.cxx:1908). So:

- An UndoInfo record appears in the log BEFORE the page write it protects. It carries the bookmark, the old data
  (`rgbData`: key, data, `le_cbData`), `le_oper`, `le_cbMaxSize`, `le_rceid`, `le_trxBegin0` and the level
  (logapi.cxx:1832 writes `lrtypUndoInfo`; field list in logapi.hxx `LRUNDOINFO`).
- During redo, an UndoInfo record re-creates the RCE of an op whose page is already on disk
  (`ErrLGRIRedoNodeOperation` lrtypUndoInfo block: `ErrVERModify(oper)` with the bookmark and the old data, then
  `VERInsertRCEIntoLists`). It never changes the page (`fRedoNeeded = FALSE`).

Consequence for the reader: when a page on disk holds an uncommitted Replace or FlagDelete, its before-image is
in the log as an UndoInfo record placed before the flush. The reader must collect UndoInfo records by
(procid/level, rceid) and use them to undo the on-disk change.

### 6.3 Macros (MacroBegin / MacroCommit / MacroAbort)

- `MacroBegin(le_dbtime)`: `ppib->ErrSetMacroGoing(dbtime)` (logredo.cxx:12574; pib.hxx:640). A macro is keyed by
  the dbtime of the MacroBegin record. Esentutl prints it as `McroBegin (procid) dbtime`.
- While a macro is open, every record of the same session whose dbtime equals the macro dbtime is stored in the
  session's macro buffer (`ErrLGRICheckRedoConditionInTrx` -> `ErrLGIStoreLogRec`, logredo.cxx:2878-2900;
  `PIB::MACRO::ErrInsertLogrec`, pib.hxx:755). UndoInfo records are not stored (they are applied directly).
- `MacroCommit`: if the session did its first BT, `ErrLGRIRedoMacroOperation` (10980) replays the buffered
  records: Split2/Split (7.1), Merge2 (7.3), RootPageMove (7.4), keyed by the macro dbtime. Then
  `ErrLGRIMacroClearRedoMapDbtimeRevert`. Then the macro is reset.
- `MacroAbort`: the buffer is discarded (`ResetMacroGoing`, logredo.cxx:12590).
- A macro still open at end of log is never applied: its records are dropped (no undo is needed because nothing
  was applied). The samples have no open macros (section 9, SMP).

### 6.4 Undo of uncommitted work at end of log (the engine's behaviour)

1. `ErrLGRIEndAllSessions` (logredo.cxx:2379) ends the macro state (`ErrLGEndAllSessionsMacro`, 1899), then
   ends every session (`ErrLGRIEndEverySession`, 2329, which calls `ErrIsamEndSession` for each PIB in the
   procid hash).
2. `ErrIsamEndSession` (tm.cxx:97-130, SRC): if `ppib->Level() > 0`, it calls `ErrIsamRollback(JET_bitRollbackAll)`,
   which runs `ErrVERRollback(ppib)` for each level (ver.cxx:8237).
3. `ErrVERRollback` walks the session's RCE chain (`prceNewest`, `PrcePrevOfSession`) for the current level and
   applies each undoable RCE (`ErrVERIUndoLoggedOper`, ver.cxx:7304) in reverse order, using the RCE's bookmark
   (not its page or iline).

So the engine undoes an uncommitted transaction by logical inverse operations found through the version store.
The RCEs exist because redo rebuilt them (5.3, 6.2).

### 6.5 What a reader must do (design)

A reader keeps, per session (procid), an undo list of the versioned operations it has seen in order. For each
versioned node op it records: operation kind, dbid/objid/key bookmark (the node key, not the iline), and the
old value (for Replace: the value the reader had before applying; for FlagDelete: the delete state). At the
end of the log, for each session with level > 0 (uncommitted, printed `to:` > 0 and no matching Commit0):
undo its list in reverse order:

- Insert / FlagInsert / FlagInsertAndReplaceData -> set the node to fNDDeleted (logical delete by bookmark).
- FlagDelete -> clear fNDDeleted (the before state).
- Replace / ReplaceD -> put the old data back (old value from the page at redo time, or from the matching
  UndoInfo record when the reader did not redo the op because the page was already newer).
- Delta / Delta64 -> add the negated delta.
- Undo (physical) records of a rollback already in the log were applied in order (5.2); do not undo them again.

Pitfalls:
- **Locate by bookmark.** Splits and merges move nodes between pages after the op was logged; an undo that uses
  the logged page/iline will hit the wrong node. Find the key by a B-tree search in the current page image.
- **Splits and merges are not undone.** They are physical, committed with their macro, and remain even if the
  session that triggered them rolls back. Only the node operations are reversed.
- **Concurrent CreateIndex** records can carry a level lower than the session's current level (`FConcCI`, the
  Assert in 5.1; logredo.cxx:3093-3100). Undo by the record's own level.
- **Simpler alternative (viable only if the reader never needs the on-disk page):** keep the uncommitted changes
  as an overlay that is hidden from readers: a node flagged by an uncommitted op is treated as absent. This is
  equivalent to undo for visibility, but breaks if the page image must later be written back or if an
  uncommitted Replace's old value is needed by a later committed op. The reverse-apply design is safer.

## 7. Macro records: split, merge, root page move

Split redo is fully read; merge and root-page-move are SKETCH.

### 7.1 Split (ErrLGRIRedoSplit, logredo.cxx:10279; ErrLGIRedoSplitStructures 8670; ErrLGRIRedoInitializeSplit 7918)

The LRSPLIT_ record carries (field names from logapi.hxx `LRSPLIT_`, layout by the record worker):
`le_dbtime`, `le_objidFDP`, `le_procid`, `level`, `le_fNewPageFlags`, `le_fSplitPageFlags`, `le_clines`,
`le_ilineSplit`, `le_ilineOper`, `splitoper`, `splittype`, `le_pgnoNew`, `le_pgnoSplit`, the parent key
(`kdfParent`), the new/right/parent page dbtimeBefore values, the prefix info, and (when the page needs a
before-image) a compressed page image (`ErrLGIDecompressPreimage`, logredo.cxx:7868).

Procedure (SRC, read):
```
// macro commit -> ErrLGRIRedoSplit(ppib, dbtime)
1. ErrLGRICheckRedoCondition(dbid, dbtime, objidFDP)                   // 3.6; counters-only -> return
2. ErrLGIRedoSplitStructures: build SPLITPATH for the leaf and each parent level
     - csrNew = ErrGetNewPreInitPageForRedo(pgnoNew, objid, dbtime)    // 3.5
     - psplit->ConsumePreInitPage(fNewPageFlags)                       // flags from the record
     - for each level: rglineinfo[clines] from the record's line data (ErrLGIRedoSplitLineinfo, 7709):
         lines below ilineSplit come from the source page (ErrNDGet), lines at/after ilineSplit
         come from the same source page or from the before-image when the page is not up to date
         (FLGNeedRedoCheckDbtimeBefore on the source page, 7709+).
     - prefixes recalculated (cbPrefix = common prefix with the prefix key; cbPrefix > cbPrefixOverhead only).
3. ErrLGIRedoSplitUpgradeLatches -> write latches on pages that need redo; dbtime of each set to `dbtime`
   (LGRIRedoDirtyAndSetDbtime, 2932; LGIRedoSplitUpdateDbtime 8887)
4. fVersion: ErrLGIRedoSplitCreateVersion (8910) re-creates RCEs for the moved nodes (versioned only)
5. BTIPerformSplit(pfucb, psplitPathLeaf, kdf, dirflag)   (bt.cxx:11812)
```

BTIPerformSplit (bt.cxx:11812-12100, read):
```
for each SPLITPATH from the top (root) down to the leaf:
    if psplit == NULL:                     // a level that only needs a child pointer
        BTIInsertPgnoNewAndSetPgnoSplit(path)  // find the parent node of pgnoSplit, NDReplace its data with pgnoNew
        continue
    FinalizePreInitPage(csrNew)
    pkdfOper = leaf ? kdf (the inserted key) : psplit->kdfParent
    if splittype == Vertical:              // whole page moves down; root keeps only one child pointer
        BTISplitMoveNodes(psplit, pkdfOper)     // see below
        root: SetFlags(fSplitPageFlags); NDInsert(pgnoNew) as the only node   (root page keeps fPageRoot)
        if child split: BTIInsertPgnoNew(path)
    else:                                  // Right (hot-point) or Append split
        BTISplitMoveNodes(psplit, pkdfOper)
        if leaf: BTISplitFixSiblings(psplit)    // pgnoPrev/pgnoNext
        else:    BTIInsertPgnoNew(path)         // add pgnoNew into parent after pgnoSplit
```

BTISplitMoveNodes (bt.cxx:12191-12360, read): with `ilineSplit`, `ilineOper`, `splitoper`, `clines`:
```
src = path csr (the page being split), dst = csrNew
if ilineOper >= ilineSplit (the operation is in the moved half):
    1. dst: copy lines [ilineSplit .. ilineOper)     via BTISplitBulkCopy (NDInsert each line's kdf, cbPrefix)
    2. dst: perform the operation at ilineOper:
         splitoperInsert:  NDInsert(pkdf, cbPrefix); ErrNDFlagVersion(dst) if leaf and versioned
         Replace / FlagInsertAndReplaceData:  NDInsert(kdfOper); NDResetFlagDelete(dst) (except Replace)
    3. dst: copy lines (ilineOper .. clines-ilineOper-1]  (BulkCopy of the remainder)
    4. src: BTISplitBulkDelete(src, clines - ilineSplit - cLineInsert)   // remove the moved lines from src
    5. if not Append: BTISplitSetPrefixInSrcPage(src)   // recompute prefix of the remaining src nodes
else (operation in the left half):
    1. dst: copy lines [ilineSplit .. clines) (BulkCopy)
    2. src: BulkDelete(clines - ilineSplit) lines from the end (ilineSplit - cLineInsert remain)
    3. src: set prefix (not Append)
    4. src: perform the operation at ilineOper (Insert: NDInsert; FlagInsertAndReplaceData: ...)
```
BTISplitBulkCopy (bt.cxx:12574): for each line in range, `NDInsert(dst, &rglineinfo[i].kdf, rglineinfo[i].cbPrefix)`.
BTISplitBulkDelete: remove the tail lines of the source page (`Delete_` repeated).
BTISplitSetPrefixInSrcPage (12642): the source page's shared prefix is removed and recomputed from the lines'
`cbPrefix` (NDShrinkCbPrefix / NDGrowCbPrefix / NDSetPrefix).

Consequence for a reader: the split result is a deterministic function of the record's line table (`rglineinfo`),
the operation, and the prefix info. A reader can implement a split by: (a) building the full line list of the
source page (the source page's nodes plus the operation), (b) splitting at `ilineSplit`, (c) inserting into the
new page with the logged cbPrefix values, (d) setting the page flags from `fNewPageFlags` / `fSplitPageFlags`,
pgnoPrev/pgnoNext as in BTISplitFixSiblings, and the parent's child pointer. Byte-identical pages are not needed.

BTISplitFixSiblings (bt.cxx, LOCAL): csrNew.pgnoPrev = pgnoSplit; src.pgnoNext = pgnoNew; if a right sibling
exists (csrRight): csrRight.pgnoPrev = pgnoNew and csrNew.pgnoNext = csrRight.pgnoNew. (SRC from the function
body as printed in BTISplitFixSiblings, bt.cxx.)

Samples (SMP): the dirty logs contain 8133 Split2 records for p4096 (4025 p8192, 1968 p16384, 984 p32768) and a
macro per split (McroBegin/McroComit counts equal, section 9).

### 7.2 Merge (Merge 28, Merge2 63; ErrLGRIRedoMerge logredo.cxx:10141; BTIPerformMerge bt.cxx:16203)

**Record** (`logrecords.md` 4.2, LRMERGE_ 88 bytes + Merge2 trailer): LRPAGE_ header, so `pgno` @0x04 is the page of
this level, `dbtime` @0x08 and `dbtimeBefore` @0x10 are the header page's. Then pgnoRight @0x20 (dbtimeRightBefore
@0x24), pgnoLeft @0x2C (dbtimeLeftBefore @0x30), pgnoParent @0x38 (dbtimeParentBefore @0x3C), pgnoFDP @0x44,
objidFDP @0x48, cbSizeTotal @0x4C, cbSizeMaxTotal @0x4E, cbUncFreeDest @0x50, mle_ilineMerge @0x52,
m_fLRMergeFlags @0x54 (0x01 KeyChange, 0x02 DeleteNode, 0x04 EmptyPage), mergetype @0x55, cbKeyParentSep @0x56;
Merge2 adds le_flags @0x58 and cbPageBeforeImage @0x5C; separator key at 0x60, then the page preimage.
mergetype (btsplit.hxx:18-25): 0 None, 1 EmptyPage, 2 FullRight, 3 PartialRight, 4 EmptyTree, 5 FullLeft,
6 PartialLeft, 7 PageMove.

**Redo steps (one record per level; all records of one merge share the macro dbtime):**
1. `ErrLGRICheckRedoCondition(dbid, dbtime, objidFDP)`; skip if it says so (SRC, logredo.cxx:10141-10160).
2. `ErrLGRIRedoMergeStructures` (8617): for each LRMERGE_ sub-record of the macro (leaf first), `ErrLGIRedoMergePath`
   (8214) builds one MERGEPATH level. For the leaf, the sibling pages are accessed: left if pgnoLeft != 0, right if
   pgnoRight != 0 (8301, 8323); their dbtimeBefore is copied from the record (8315, 8336). The destination is chosen by
   mergetype (8342-8372): FullLeft/PartialLeft -> left; FullRight/PartialRight -> right; any other type -> none.
   `ErrLGRIRedoInitializeMerge` then builds the leaf's line information (body not read).
3. Latch upgrade (`ErrLGIRedoMergeUpgradeLatches`): a page is upgraded for writing only if
   `FLGNeedRedoCheckDbtimeBefore(page, dbtime, dbtimeBefore)` says redo (logredo.cxx:9035, 9069, and for every level
   in the loop at 9045-9080). A sibling that is not the destination is never upgraded for writing (8342-8372).
4. `LGIRedoMergeUpdateDbtime` sets dirty and dbtime = macro dbtime on the pages that will be written (7.4).
5. `BTIPerformMerge` (bt.cxx:16203) walks the MERGEPATH from the top-most parent down to the leaf, calling
   `BTIPerformOneMerge` per level (bt.cxx:16250-16420):
   - **Leaf** (no child level): if mergetype != EmptyPage, `BTIMergeMoveNodes` moves the source page's nodes into the
     destination (right for 2,3; left for 5,6; bt.cxx:17089). Then `BTIMergeDeleteFlagDeletedNodes`. Then, unless the
     type is PartialRight or PartialLeft, `BTIMergeFixSiblings` (bt.cxx:17033): left.pgnoNext := right.pgno and
     right.pgnoPrev := left.pgno, for the siblings that exist and are updatable.
   - **Interior, FullLeft with DeleteNode and KeyChange**: set the page pointer of the child to pgnoLeft
     (`BTIUpdatePagePointer`), then `NDDelete` the entry at iLine-1 (bt.cxx:16300-16320).
   - **Interior, DeleteNode (other types)**: `NDDelete` the entry of the child; if the deleted entry was the last one
     with a null key, the new last entry gets a null key (`BTIChangeKeyOfPagePointer`).
   - **Interior, KeyChange only**: replace the separator key of the child pointer with the record's separator
     (`BTIChangeKeyOfPagePointer`, separator from `kdfParentSep`, bt.cxx:16320+).
   - **EmptyPage**: the page is emptied and released (`BTIReleaseEmptyPages`, `BTIMergeShrinkPages`); its nodes are not
     moved.
6. Release latches. Every page written has dbtime = macro dbtime (7.4).

**What the record gives vs what is recomputed:** the record gives the page numbers, the before dbtimes, the type,
the flags, the separator key (for KeyChange) and the sizes. It does NOT carry a line table; which nodes move is
recomputed from the source and destination pages in `BTIMergeMoveNodes` (contrast with split, which carries
`rglineinfo`, 7.1). So a reader must implement the node move from the page contents. The bodies of
BTIMergeDeleteFlagDeletedNodes and of the partial-merge branch were not read: UNKNOWN for partial merges.

**Samples (SMP):** 4 Merge2 records per set, in pairs with mergetype 2 (FullRight) and mergetype 0 (None), with flags
0x02 and 0x04. The header page and the destination page of each record were tested with 0 violations (section 9).
No merge with type 1, 3, 4, 5, 6 or 7 is in the samples.

### 7.3 Root page move (RootPageMove 96, ErrLGRIRedoRootPageMove logredo.cxx:10900)

**Record:** LRROOTPAGEMOVE, 16 bytes: `dbtimeAfter` u64 @1, dbid u8 @9, objid u32 @10, procid u16 @14 (`logrecords.md`
4.2). It is a macro marker (`ppib->FMacroGoing(dbtime)` is asserted); the page content is in the LRPAGEMOVE records of
the same macro (fMoveFlags root bits 0x1 FDP, 0x2 OE, 0x4 AE, `logrecords.md` 4.2).

**Redo steps (SKETCH, from logredo.cxx:10900-10975):**
1. `ErrLGRICheckRedoCondition(dbid, dbtime, objid)`; skip if so.
2. `ErrLGDbDetachingCallback` (the database must not be detaching).
3. `ErrLGIRedoRootMoveStructures(ppib, dbtime, &rm)` builds the ROOTMOVE state (old root pgno, new pgno, pgnoFDP,
   pgnoFDPMSO, pgnoFDPMSOShadow, dbtimeAfter); body NOT read.
4. `ErrLGIRedoRootMoveUpgradeLatches`; `LGIRedoRootMoveUpdateDbtime(&rm)` sets dbtime = dbtimeAfter.
5. Purge the FCBs of pgnoFDP, pgnoFDPMSO and pgnoFDPMSOShadow (`ErrLGRIPurgeFcbs`), then `SHKPerformRootMove(&rm, ...)`
   (body NOT read) moves the root's content to the new page and makes the root a child-pointer page.
6. RBS capture if enabled (`ErrCaptureRootPageMove`).

Reader view: the root content moves to rm.pgnoNewFDP and the FDP, MSO and MSO-shadow references change to the new pgno.
Status SKETCHED. Samples: none.

### 7.4 Merge/split dbtime (SRC, read)

`LGRIRedoDirtyAndSetDbtime(pcsr, dbtime)` (logredo.cxx:2932) sets every page touched by a split or merge to the
macro dbtime. So a macro is a unit: all its pages end with the same dbtimeDirtied. A reader must set the dbtime of
every page it writes to the macro dbtime.

## 8. CPAGE primitives (what each does to the page bytes)

Layout facts are in page.md (PGHDR at 0x00-0x27; tags at `cbPage - 4*(itag+1)`; data from `hdr = 40 small / 80
large`). Free-space state: `cbFree` (0x1C), `cbUncommittedFree` (0x1E), `ibMicFree` (0x20), `itagState` (0x22:
itagMicFree = low 12 bits; ctagReserved = max(1, high 4 bits)). 

Derived sizes (SRC cpage.cxx; BIN-OK for the formulas that BIN-OK lines below cite):
- `CbTagArray_() = 4 * itagMicFree` (cpage.cxx:1931).
- `CbContiguousBufferFree_() = (cbBuffer - hdr) - ibMicFree - CbTagArray_()` (cpage.cxx:1692; with `CbAdjustForPage`
  = cbPage - cbBuffer, 0 for a whole page, cpage.cxx:1652).
- `FreeSpace_(cb)`: if `CbContiguousFree < cb` then `ReorganizeData_(reorgFreeSpaceRequest)`; then assert
  (cpage.cxx:1738).

### 8.1 Insert_(itag, data, cdata, fFlags)   (cpage.cxx:5333; ExpandTagArray_ right after)

```
cbTotal = sum of data sizes
FreeSpace_(cbTotal + 4)                       // may compact (8.4)
ExpandTagArray_(itag): shift tags [itag .. itagMicFree) up by one slot (tag array grows down);
                       itagMicFree += 1
tag[itag].cb = 0; tag[itag].ib = 0; tag[itag].flags = 0
tag[itag].ib = ibMicFree;  ibMicFree += cbTotal
tag[itag].cb = cbTotal
cbFree -= cbTotal + 4
tag[itag].flags = fFlags (node bits in the ib word, small pages)
copy data into [ib .. ib+cbTotal)
```

### 8.2 Replace_(itag, data, cdata, fFlags)   (cpage.cxx:5211; BIN-OK decompile not done, source read)

```
cbDiff = oldCb - newCb         // > 0 when shrinking
if newCb <= oldCb  OR  (the tag ends at ibMicFree AND contiguous free >= newCb - oldCb):
    if tag ends at ibMicFree: ibMicFree -= cbDiff             // data grows/shrinks at the top
    cbFree += cbDiff
else:                                                         // no room in place
    cbFree += oldCb; tag.ib = tag.cb = tag.flags = 0           // free the old bytes
    FreeSpace_(newCb)                                          // may compact
    tag.ib = ibMicFree; ibMicFree += newCb; cbFree -= newCb
tag.cb = newCb; tag.flags = fFlags; copy data
```

### 8.3 Delete_(itag)   (cpage.cxx:5465; BIN-OK @ 0x18003F9C0)

BIN-OK points in the decompile: `cb = ibWord & 0x1FFF` (small) or `& 0x7FFF` (large); if the tag ends at ibMicFree,
`ibMicFree -= cb`; `cbFree += cb + 4`; `itagMicFree -= 1` (written to itagState together with ctagReserved in the
high nibble when the reserved-tag format is on, `FResvTagFormatEnabled` @ CPAGE; otherwise high bits are cleared);
tags after itag are moved down one slot (`copy_backward`); if `cbFree + 4 + hdr == cbBuffer` (page empty) then
`ibMicFree = 0`.

Source/binary agreement: the cbFree and ibMicFree updates match the source (cpage.cxx:5465-5500).

### 8.4 ReorganizeData_ (compaction, cpage.cxx:5518; binary @ 0x180040D00, 933 bytes)

```
collect all tags [0, itagMicFree) into an array; sort by ib (PfnCmpPtagIb)
dest = 0
for each tag in ib order:
    if tag.cb != 0: memmove(data+dest, data+tag.ib, tag.cb)
    tag.ib = dest; dest += tag.cb
ibMicFree = dest
```
Zero-length tags keep a position (tag.ib set to the current dest). Free space becomes contiguous at the end.

### 8.5 SetFlags / ReplaceFlags_ / Set external header

- `ReplaceFlags_(itag, flags)`: writes the node bits (small: tag ib word bits 13-15; large: first word of the node)
  only (cpage.cxx:5317).
- Page flags (fFlags at 0x24) are changed with `SetFlags` (e.g. a split root gets `fSplitPageFlags`,
  bt.cxx:11829).
- External header (itag 0, reserved tag): `NDReplaceReservedTag` (node.cxx:2729) replaces the tag-0 bytes;
  `SetExternalHeader` (`ErrNDSetExternalHeader`) uses it.

### 8.6 Node-level bits (node.cxx; btree.md 2.2)

fNDVersion 0x1, fNDDeleted 0x2, fNDCompressed 0x4 (tag word bits 13-15 small; node word bits 13-15 large).
- `ErrNDFlagInsert`: clear fNDDeleted; set fNDVersion when versioned (node.cxx:1792).
- `ErrNDFlagDelete`: set fNDDeleted (and fNDVersion when versioned) (node.cxx:2057).
- `ErrNDFlagVersion`: set fNDVersion (node.cxx:2191).
- A reader may keep or drop fNDVersion (version-store bit); fNDDeleted must follow these rules exactly.

## 9. Ground-truth samples: proof of the dbtime rule (round 2)

Tool: `N:\refs\esent\verify\redo_survey.py` (version 2). Record walk and sizes come from `logrecords_verify.py`
(`walk_log`, `cb_lr`); page reference offsets come from `logrecords.md` 4.2-4.3 (LRPAGE_, LRSPLIT_, LRMERGE_,
LRNEWPAGE, LRCREATE*, LRCONVERTFDP2). Output: `verify\out\redo_survey_output.txt`.

Method (the rule of 3.3, applied per page reference, in LGPOS order from the checkpoint (gen 1, isec 1, ib 0)):
- Each record yields page references: header page (dbtimeAfter @0x08, dbtimeBefore @0x10) for node ops, Split/Split2
  (header, pgnoRight, pgnoParent tested; pgnoNew new), Merge/Merge2 (header tested; right/left tested only if they
  are the mergetype destination), Create/Convert (root tested for ConvertFDP2 only; OE/AE new; FDP parent not
  written), NewPage (new). UndoInfo has no page effect (logredo.cxx:3112).
- Current dbtime of a page starts at its dbtimeDirtied in test.edb (0 if zero or beyond EOF). A reference is redone
  iff dbtimeAfter > current. A redone TEST reference must have dbtimeBefore == current, then current := dbtimeAfter.
  NEW references are always redone and set current := dbtimeAfter. Redone CREATED references set current too.

### 9.1 Result

Total VIOLATIONS = 0 in all four dirty sets (p4096, p8192, p16384, p32768). Example per-type table, p4096 (records
after the redo start; "refs OK" = redone TEST references with dbtimeBefore == current):

| lrtyp | name | records | redone | refs redone | refs OK (before==current) | violations | new/no-before refs | no page |
|---|---|---|---|---|---|---|---|---|
| 29 | Insert | 34103 | 29847 | 29847 | 29847 | 0 | 0 | 0 |
| 31 | FlagInsertAndReplaceData | 1 | 1 | 1 | 1 | 0 | 0 | 0 |
| 32 | FlagDelete | 213 | 211 | 211 | 211 | 0 | 0 | 0 |
| 33 | Replace | 4699 | 4668 | 4668 | 4668 | 0 | 0 | 0 |
| 34 | ReplaceD | 13 | 13 | 13 | 13 | 0 | 0 | 0 |
| 35 | Delete | 514 | 514 | 514 | 514 | 0 | 0 | 0 |
| 36 | UndoInfo | 602 | 0 | 0 | 0 | 0 | 0 | 0 (no page effect) |
| 37 | Delta | 23 | 23 | 23 | 23 | 0 | 0 | 0 |
| 38 | SetExternalHeader | 37 | 36 | 36 | 36 | 0 | 0 | 0 |
| 24 | CreateMEFDP | 5 | 0 | 0 | 0 | 0 | 0 | 0 |
| 25 | CreateSEFDP | 9 | 9 | 9 | 0 | 0 | 9 (FDP root, new) | 0 |
| 58 | ConvertFDP2 | 5 | 5 | 15 | 5 | 0 | 10 (OE, AE, parent-free) | 0 |
| 62 | Split2 | 8133 | 8133 | 16272 | 8139 | 0 | 8133 (pgnoNew) | 0 |
| 63 | Merge2 | 4 | 4 | 6 | 6 | 0 | 0 | 0 |
| 95 | NewPage | 4097 | 4097 | 4097 | 0 | 0 | 4097 | 0 |

Other sets: same types, smaller counts; totals per set are in the output file. Open sessions at end of log (level,
from the esentutl `Begin0 (procid,from:0,to:1)` lines and the tracker in section 15): p4096 {8: level 1},
p8192 {7, 8, 9: level 1}, p16384 {8: level 1}, p32768 none.

### 9.2 Violations found on the way (version 1 of the survey) and what they showed

The first version of the survey reported 2 to 6 violations per set, all on one page (dbid 1, pgno 31 in p4096). Trace
(scratchpad `trace31.py`): CreateSEFDP (25) names page 31 as its FDP parent (0x24) with dbtimeAfter 459, but the next
record that writes page 31 still has dbtimeBefore 457, so the create record does NOT change the parent's dbtime. The
FDP parent (and the same field of ConvertFDP2, 0x2C) is therefore a reference-only page in the survey (no update).
The same fix removed the remaining SetExternalHeader and Split2 violations in all sets. No record in the samples needed
a different rule. This matches the redo driver: ErrLGIRedoFDPPage / ErrLGRIRedoSpaceRootPage touch only the new FDP
page and the OE/AE pages (14.1).

### 9.3 What the samples exercise, and what they do not

- Exercised (with counts above): all node ops except Scrub and EmptyTree; NewPage; Create SE/ME; ConvertFDP2; Split2
  with splittype 0 (Vertical), 1 (Right) and 2 (Append) (counts p4096: 4062 / 40 / 4031); Merge2 (4 per set); macros
  (committed in every set; no MacroAbort); Begin/Commit/Begin0/Commit0; open level-1 sessions at end of log.
- Split subtypes: source enum (btsplit.hxx:8-10) is splittypeVertical = 0, splittypeRight = 1, splittypeAppend = 2.
  `logrecords.md` 4.2 lists 1 Right, 2 Vertical, 3 Append: that mapping is WRONG (reported to the record worker); the
  sample counts above agree with the source enum.
- Split le_flags (0x66): 0x02 in 49 records (p4096), 0x03 in 1 (p8192, p32768); 0 otherwise. Consistent with the
  preimage compression flags (logapi.hxx:922-923): 0x2 XPRESS, 0x1 DEHYDRATED.
- Not exercised: Delete of a version, RootPageMove, PageMove, EmptyTree, Scrub, PagePatch, ShrinkDB, TrimDB,
  ExtentFreed, redo maps, missing .chk, 7.x logs, and merge types 1, 3-7.

### 9.4 Session level correction

Earlier text in this file said the open sessions were at level 2. The dumps print `Begin0 (8,from:0,to:1)` for the
last transaction of each open procid, and the tracker agrees: level 1 at end of log.

## 10. Reader-relevant vs skippable

Must implement (changes user data or decides visibility):
- Redo start and generation checks (3.1); record framing (logfile.md); LGPOS order.
- The dbtime rule and the page access outcomes (3.3, 3.4), incl. redo map entries (fail or skip exactly as in source).
- All node ops (5.2) and their flags; ReplaceD diff (5.4).
- Split and merge macros, buffered per macro and applied only at MacroCommit (7.1, 7.2, 6.3).
- NewPage and FDP create/convert (3.5, 7.5 SKETCH).
- Transactions: levels, Commit0, Rollback (6.1); undo of uncommitted sessions (6.5).
- Attach-check of the dbid (3.6), at least the signDb equality.

May skip safely:
- Version store contents and RCE bookkeeping (5.3), `fNDVersion` bits, `ErrVERRCEClean`, version cleanup, TLS stats.
- Space-tree-only effects IF the reader never allocates pages and reads only the user trees (note: space trees still
  hold the space map; a reader only needs the catalog/objects it presents).
- ScanCheck / ScanCheck2 (checks only), trace, backup records, JetOp, ForceWriteLog, flush map (lrtypFlushMap is
  not in this list; the flush map is a separate file, flush map 3.0.0), commit callbacks, client commit context,
  `ErrLGRIRedoBackupUpdate`, `lrtypReAttach` side effects (file rewrites).
- Redo of other databases (dbid not presented): skip their records, but keep LGPOS order.
- The `lrtypUndoInfo` record itself is NOT skippable when the reader undoes uncommitted changes (6.2).

## 11. Open questions and not covered (round 2)

- Merge: BTIMergeDeleteFlagDeletedNodes, the partial-merge node move, ErrLGRIRedoInitializeMerge body (7.2).
- RootPageMove: ErrLGIRedoRootMoveStructures, SHKPerformRootMove (7.3).
- PageMove: the parent-pointer update inside BTPerformPageMove after line 16010 (14.3).
- FDP creation: SPACE_HEADER and the rgext/extent list (ConvertFDP2), body of ErrLGRIRedoSpaceRootPage beyond the page
  init (14.1).
- Delta/Delta64 counter contract (ErrNDDelta body) and ErrNDSetExternalHeader (14.4).
- EmptyTree entry struct EMPTYPAGE (size and fields), NDSetEmptyTree body (14.4).
- Scrub: ErrNDScrubOneUnusedPage / ErrNDScrubOneUsedPage bodies (14.4).
- ExtendDB / ShrinkDB / TrimDB: the DB-header update bodies (14.5).
- Undo: the end-of-log RCE rebuild (ErrLGRIRedoUndo*, ErrVERILogUndoInfo) and the physical-Delete rule (15.2).
- UNRESOLVED CONTRADICTION (15.3): trx 9f4 (procid 8, p4096) has no commit record in any dump, but
  expected.json (dirty copy) shows Simple rows 406, 413 and 420 absent (the step-5 deletes). Which one is right is
  not decided here.
- Redo-map reconciliation (ErrLGIVerifyRedoMaps detail), attach/CreateDB signature matching body.
- Binary: the full jump table of ErrLGRIRedoOperation (16).
- 7.x (LRCHECKSUM) logs and logread_legacy.cxx: not covered.

## 12. C# notes (recommended reader design)

```csharp
// Page overlay: every page the redo touches is copied once from the .edb (or zero if beyond EOF).
Dictionary<(int dbid, uint pgno), byte[]> pages;
Dictionary<(int dbid, uint pgno), ulong> dbtimeOnPage; // = PGHDR.dbtimeDirtied of the overlay image

// Per session (procid): level, trxBegin0, macro (dbtime, buffer), undo list.
sealed class Session { int Level; ulong? MacroDbtime; List<LogRec> MacroBuf; List<UndoEntry> Undo; }

// Redo loop (file order, LGPOS >= checkpoint):
foreach (LogRec r in ReadRecords(startPos)) {
    switch (r.Type) {
        case Begin/Begin0/Commit/Commit0/Rollback: UpdateLevel(r); break;
        case MacroBegin:  s.MacroDbtime = r.Dbtime; break;
        case MacroCommit: if (s.MacroBuf has records) ApplyMacro(s); s.MacroDbtime = null; break;
        case MacroAbort:  s.MacroBuf.Clear(); s.MacroDbtime = null; break;
        case Split2/Merge2/RootPageMove: if (s.MacroDbtime == r.Dbtime) s.MacroBuf.Add(r); break;
        case NodeOp when s.MacroDbtime == r.Dbtime: s.MacroBuf.Add(r); break;   // stored, applied at commit
        case NodeOp: ApplyNodeOp(s, r); break;   // dbtime rule (3.3) then primitive (5.2)
        case NewPage: ApplyNewPage(r); break;
        case UndoInfo: s.Undo.AddBeforeImage(r); break;
        default: break;
    }
}
// End of log: for each session with Level > 0: undo its list in reverse (6.5). Fail if redo maps are non-empty.
```

Minimal primitive set (all page bytes changes):
1. `InsertTag(page, itag, byte[][] parts, flags)` (8.1, with `FreeSpace` -> `ReorganizeData`).
2. `ReplaceTag(page, itag, data, flags)` (8.2).
3. `DeleteTag(page, itag)` (8.3).
4. `ReorganizeData(page)` (8.4).
5. `SetNodeFlags(page, itag, flags)`: tag ib bits 13-15 (small) or node word (large) (8.5).
6. `SetPageFlags`, `SetDbtime`, `SetPgnoPrev/Next`, `SetObjid` (page.md 2.1 fields).
7. `NewPreInitPage(pgno, objid, dbtime)` (3.5).
8. Split and merge composed from 1-6 and the line table (7.1), with BTISplitBulkCopy/Delete semantics.
9. ReplaceD diff apply (5.4).
Plus checksums on write-out are NOT needed for a read-only overlay.

## 13. Functions analysed

| Address / source | Name | Role |
|---|---|---|
| logredo.cxx:14031 | LOG::ErrLGRRedo | redo entry: checkpoint, open redo file, run redo, end |
| logredo.cxx:14809 | LOG::ErrLGSoftStart | missing .chk handling (SRC) |
| logredo.cxx:14742 | LGFakeCheckpointToLogFile | checkpoint at generation start (SRC) |
| logredo.cxx:11870 / BIN 0x180006AD4 | LOG::ErrLGRIRedoOperations | main record loop |
| logredo.cxx:6898 / BIN 0x180008A68 | LOG::ErrLGRIRedoOperation | per-lrtyp dispatch |
| logredo.cxx:3027 / BIN 0x1800093E8 | LOG::ErrLGRIRedoNodeOperation | node ops (Insert ... EmptyTree) |
| logredo.cxx:253 / 336 / BIN 0x18000ACE4 | FLGINeedRedo / FLGNeedRedoCheckDbtimeBefore | dbtime rule (BIN-OK, decompiled) |
| logredo.cxx:599 / BIN 0x18000A70C | ErrLGIAccessPage | page access, trim, redo-map entries |
| logredo.cxx:778 | ErrLGIAccessPageCheckDbtimes | access + rule for callers |
| logredo.cxx:881 | ErrLGRIAccessNewPage | new-page access rule |
| logredo.cxx:9083 | ErrLGRIRedoNewPage | NewPage redo |
| logredo.cxx:2747 / 2806 / 2878 | FLGRICheckRedoConditionForAttachedDb / ErrLGRICheckRedoCondition / ...InTrx | attach / counters / macro buffer |
| logredo.cxx:10980 | ErrLGRIRedoMacroOperation | replay macro at commit |
| logredo.cxx:10279 / BIN 0x18012545C | ErrLGRIRedoSplit | split redo driver |
| logredo.cxx:7709 | ErrLGIRedoSplitLineinfo | rebuild split line table from page + record |
| logredo.cxx:8670 | ErrLGIRedoSplitStructures | SPLITPATH build, pre-init page |
| logredo.cxx:10141 / BIN 0x180125354 | ErrLGRIRedoMerge | merge redo driver (sketch) |
| logredo.cxx:2943 / BIN 0x1803028B8 | ErrLGRIRedoFreeEmptyPages | EmptyTree (sketch) |
| logredo.cxx:3831 | ErrLGRIRedoDelta | Delta redo (version + ErrNDDelta) |
| logredo.cxx:2209 / 2295 | ErrLGRIClearRedoMapDbtimeRevert / ...Macro... | redo-map reconcile (outline) |
| logredo.cxx:13456 / 13480 | ErrLGIVerifyRedoMaps / ...ForIfmp | end-of-redo map check |
| logredo.cxx:13614 / 13640 | ErrLGCheckDatabaseGens / ErrLGCheckDBGensRequired | required generations |
| logredo.cxx:2379 / 2329 | ErrLGRIEndAllSessions / ErrLGRIEndEverySession | end of redo: sessions ended (rollback) |
| logredo.cxx:7118-7180 | (Commit0 / Rollback cases of ErrLGRIRedoOperation) | level and rollback handling |
| logredo.cxx:5205 | ErrLGRICheckRedoAttachDb | signature check (partial) |
| logredo.cxx:7868 | ErrLGIDecompressPreimage | split before-image (SRC) |
| logdiff.cxx:1150 / BIN 0x1801374FC | ErrLGGetAfterImage | ReplaceD diff apply |
| ver.cxx:8237 | ErrVERRollback | rollback of one level |
| ver.cxx:7304 | ErrVERIUndoLoggedOper | undo of one RCE |
| ver.cxx:1610 | FVERIAddUndoInfo | when UndoInfo is needed |
| tm.cxx:97 | ErrIsamEndSession | rollback at session end (level > 0) |
| bt.cxx:11812 / BIN (not checked) | BTIPerformSplit | split page effect |
| bt.cxx:12191 | BTISplitMoveNodes | line moves for split |
| bt.cxx:12574 / 12642 / 12746 | BTISplitBulkCopy / BTISplitSetPrefixInSrcPage / BTISplitShrinkPages | split helpers |
| cpage.cxx:1999 / 2063 / 2221 | PreInitializeNewPage_ / ErrGetNewPreInitPage / FinalizePreInitPage | new page image |
| cpage.cxx:5211 / 5333 / 5465 / 5518 | Replace_ / Insert_ / Delete_ / ReorganizeData_ | page primitives (Delete_ BIN-OK @ 0x18003F9C0; ReorganizeData_ BIN @ 0x180040D00 (address only)) |
| cpage.cxx:1692 / 1738 / 1931 | CbContiguousBufferFree_ / FreeSpace_ / CbTagArray_ | free-space arithmetic |
| node.cxx:1153 / 1285 / 1323 / 1447 / 1659 / 1792 / 1858 / 1982 / 2057 / 2209 | NDInsert ... ErrNDDelete | node primitives |
| pib.hxx:606-850 | FMacroGoing / ErrSetMacroGoing / ErrInsertLogrec / PvLogrec | macro buffers |
| logapi.hxx (DIFFHDR, DIFFHDR2) | DIFFHDR, DIFFHDR2 | diff header bit layout |

Status of this report: all Items in sections 3, 4 (dispatch), 5.1-5.4, 6.1-6.5, 7.1, 8.1-8.5 are specified from the
source; BIN-OK where marked; sample evidence in section 9 is partial, as stated.

## 14. Page-level steps for the types not covered earlier (round 2)

Each step: which page is read, which test applies, what the page looks like afterwards, and the evidence.

### 14.1 FDP create and convert (CreateMEFDP 24, CreateSEFDP 25, ConvertFDP2 58)

Common: the record's LRPAGE_ header gives pgno = the FDP root page, dbtime @8; the dispatch first calls
`ErrLGRICheckRedoConditionInTrx` (skip rule), purges FCBs of the pgno (logredo.cxx:7293-7300), then:

- CreateSEFDP (25, 48 bytes; objidFDP @0x20, pgnoFDPParent @0x24, cpgPrimary @0x28, fPageFlags @0x2C):
  `ErrLGIRedoFDPPage` (logredo.cxx:6546): `ErrLGRIAccessNewPage(pgnoFDP, objid, dbtime)` (no before test; the page is
  redone unless the database has future-log data and the page is already at or past dbtime). If redone: pre-init page,
  `FinalizePreInitPage` with the flags of the record, objid = objidFDP, OE = AE = 0 (single-extent tree), unique flag from
  the record, dbtime := record dbtime. The parent (pgnoFDPParent) is NOT modified (SMP, 9.2). Samples: 9 per set, all
  redone (new page), 0 violations.
- CreateMEFDP (24, 56 bytes; objidFDP @0x20, pgnoOE @0x24, pgnoAE @0x28, pgnoFDPParent @0x2C, cpgPrimary @0x30,
  fPageFlags @0x34): `ErrLGRIRedoSpaceRootPage(ppib, rec, fTrue)` then `(..., fFalse)` (logredo.cxx:6463): the FDP root and
  the OE and AE pages are created as space-tree pages (`ErrLGRIAccessNewPage` per page with the record dbtime, then
  `ErrGetNewPreInitPageForRedo`, `ConsumePreInitPage(fPageFlags | fPageRoot | fPageLeaf | fPageSpaceTree)`,
  `SetDbtime(record dbtime)`); the FCB gets OE = pgnoOE and AE = pgnoAE. Samples: 5 per set; pages created new.
- ConvertFDP2 (58, 68 bytes; objidFDP @0x20, pgnoOE @0x24, pgnoAE @0x28, pgnoFDPParent @0x2C, pgnoSecondaryFirst
  @0x30, cpgPrimary @0x34, cpgSecondary @0x38, rgbitAvail @0x3C, fCpageFlags @0x40): `ErrLGRIRedoConvertFDP` (logredo.cxx:
  6720): `ErrLGIAccessPage(pgnoFDP)`; root redone iff `FLGNeedRedoCheckDbtimeBefore(root, dbtime, le_dbtimeBefore)`
  (the only before-tested page); OE and AE via `ErrLGRIAccessNewPage(..., dbtime)`; the FCB gets OE/AE (asserts
  pgnoOE + 1 == pgnoAE). The space header (SPACE_HEADER) and the extent list rgext[] are built from the root's state
  (body NOT read, section 11). Samples: 5 (p4096), 4 (p16384, p32768); root tested with 0 violations.
- The FDP parent is never written by these three types (SMP and source): the catalog row for the new table is written
  by ordinary node records of the catalog tree.
- ConvertFDP (26, obsolete): dispatch refuses it (`JET_errBadLogVersion`, logredo.cxx:7394-7397). Not in samples.

### 14.2 NewPage (95, 20 bytes; procid @1, dbid @3, pgno @4, objid @8, dbtimeAfter @12)

`ErrLGRIRedoNewPage` (logredo.cxx:9083): `ErrLGRICheckRedoConditionInTrx(procid, dbid, dbtime, objid)`; then
`ErrLGRIAccessNewPage(pgno, objid, dbtime)` (881): normally the page is redone unconditionally ("assume new page needs
to be redone", 881-900). Only when `FContainsDataFromFutureLogs` is set is the page read and kept if its dbtime is at or
above the record's (`FLGNeedRedoPage`). If redone: `ErrGetNewPreInitPageForRedo`, assert pre-init flag, `SetDbtime(dbtime)`,
`FinalizePreInitPage`. Reader result: an empty page of objid with dbtime = record dbtime (flags as set by
`PreInitializeNewPage_`, cpage.cxx:1999; exact flag bytes not re-checked for round 2). Samples: 4097 (p4096) all
redone, 0 violations.

### 14.3 PageMove (65) and its use in root moves

Record (LRPAGEMOVE 96 bytes + header/trailer): pgnoDest @0x20, pgnoLeft @0x24, pgnoRight @0x28, pgnoParent @0x2C,
dbtimeLeftBefore @0x30, dbtimeRightBefore @0x38, dbtimeParentBefore @0x40, pgnoFDP @0x48, objidFDP @0x4C,
ilineParent @0x50, fMoveFlags @0x54, cbPageHeader @0x58, cbPageTrailer @0x5C, header bytes then trailer bytes at 0x60.
LRPAGE_ header: pgno = source page, dbtime = dbtimeAfter, dbtimeBefore = DbtimeSourceBefore.

Steps (`ErrLGRIIRedoPageMove`, logredo.cxx:9141-9310):
1. Build a merge path of 2 levels with mergetype PageMove (7) and EmptyPage = true for the source; the parent level
   has KeyChange = true (9147-9170).
2. Parent, source, left and right: `ErrLGIAccessPageCheckDbtimes` against their before values (9180-9230). Pages in
   zeroed/reverted maps are marked trimmed instead.
3. Destination: `ErrLGRIAccessNewPage(pgnoDest, objid, dbtimeAfter)` (9236); if redone, pre-init page for redo.
4. If the destination is redone but the source is not, the source header and trailer are restored from the record
   (`ErrReplacePageImageHeaderTrailer`, 9262-9274), i.e. the source is reverted to the before-image header.
5. `LGIRedoMergeUpdateDbtime(path, dbtimeAfter)` (every written page gets dbtime = dbtimeAfter).
6. `BTPerformPageMove` (bt.cxx:15968): if the destination is writable, copy the full source page image to the destination
   (CopyPage, then FinalizePreInitPage, dbtime and pgno set); then `NDEmptyPage(source)`. The parent pointer change
   and sibling relinks are in the rest of the function (not read: UNKNOWN for the exact call sequence).
7. `ErrLGRIRedoPageMove` then clears the source from the dbtime-revert redo map (9340).

Reader result: the destination page is a byte-copy of the source page (body from the source, header/trailer from the
record where the source was reverted); the source page is empty; the parent points at the destination. Samples: none.

RootPageMove: see 7.3. Its page content comes from PageMove-style records in the same macro.

### 14.4 Single-page types not yet covered in section 5

- **Delta (37) / Delta64 (93)**: page test as any node op (`fRedoNeeded` from `FLGNeedRedoCheckDbtimeBefore`,
  logredo.cxx:3753-3770), then `ErrLGRIRedoDelta` (binary `0x1801450B8` for LONG, `0x180300F80` for LONGLONG, BIN-OK by
  name and signature). Contract: add the signed delta to the counter stored in the node data at offset cbOffset
  (LRDELTA32: delta i32 @0x30, cbOffset u16 @0x34, bkKey @0x2C, bkData @0x2E, data at 0x36; Delta64: delta i64 @0x30,
  cbOffset u16 @0x38, bkKey @0x2C, bkData @0x2E, data at 0x3A). ErrNDDelta body not read: overflow/clamp behaviour UNKNOWN.
  Samples: 23 per set, 0 violations.
- **SetExternalHeader (38)**: page test as a node op; then sets the external header (tag 0) to the cbData bytes at 0x2E
  (`ErrNDSetExternalHeader`, node.cxx:2573, body not read). Samples: 31-37 per set, 0 violations.
- **EmptyTree (48)**: `ErrLGRIRedoFreeEmptyPages` (logredo.cxx:2943, binary `0x1803028B8`): for each EMPTYPAGE entry
  (pgno and dbtimeBefore per page; entry layout NOT read): `ErrLGIAccessPage`; if the page is trimmed or in a redo map,
  clear the map entry and skip; else redo iff `FLGNeedRedoCheckDbtimeBefore(page, dbtime, entry.dbtimeBefore)`; if
  redone `NDSetEmptyTree(csr)` (the page becomes an empty tree page) and dbtime := record dbtime. Not in samples.
- **Scrub (64)**: `ErrLGRIRedoScrub` (logredo.cxx:3882): access page (flag 0x1 = unused page), redo iff
  `FLGNeedRedoCheckDbtimeBefore(le_dbtimeBefore)`; if redone: for an unused page `ErrNDScrubOneUnusedPage` (clear the
  free space), otherwise `ErrNDScrubOneUsedPage` with the SCRUBOPER list; then `SetDbtime(le_dbtime)`. Logical contents
  do not change: a reader only has to set the page dbtime when redone (it keeps the dbtime chain intact). Not in samples.
- **PagePatchRequest (66)**: `ErrLGRIRedoPagePatch` (logredo.cxx:7517 region, binary `0x180166AD4`): only with
  JET_paramEnableExternalAutoHealing; asks for a page image from another copy. The record has no content, so a reader
  cannot reproduce the page from the log: report the page as needing an external copy. Not in samples.

### 14.5 Database-level types (no node change)

- **ExtendDB (68, LRIGNORED 5 + 5; dbid @5, pgnoLast u32 @6)**: `ErrLGRIRedoExtendDB` (logredo.cxx:11024): extends the
  file to pgnoLast pages (`ErrIONewSize`), updates the header count and lgposLastResize. Reader: pages between the old
  and new end read as zero (uninitialised). Samples: 17 (p4096), 9 (p8192), 5 (p16384), 3 (p32768).
- **ShrinkDB (78, 10 bytes) / ShrinkDB2 (94) / ShrinkDB3 (99, 18 bytes with dbtime @0x0A)**: `ErrLGRIRedoShrinkDB`
  (logredo.cxx:11108): skips if not in the redo condition; sets the shrink target; truncates the file to pgnoLast
  (`ErrLGRIRedoShrinkDBFileTruncation`) and resets pages beyond it (`ErrLGRIRedoShrinkDBPageReset`). Reader: drop pages
  above pgnoLast. Not in samples.
- **TrimDB (81, dbid @1, pgnoStartZeroes @2, cpgZeroLength @6)**: `ErrLGRIRedoTrimDB` (logredo.cxx:11412): zero the file
  range (`ErrIOTrim`) and update the header; pages in the range become trimmed (uninitialised). Not in samples.
- **ExtentFreed (100, 11 bytes; ExtentFreed2 101 adds dbtime @0x0B)**: `ErrLGRIRedoExtentFreed` (logredo.cxx:11497):
  with RBS off (the reader's case) it only clears the dbtime-revert redo map for the extent's pages (ClearLogRedoMapDbtimeRevert).
  No page content or dbtime change. Not in samples.

## 15. Undo of the open sessions at end of log (round 2)

### 15.1 Which operations are open

Tracker (scratchpad `open_sessions.py`, offsets from `logrecords.md`): for each procid, the operations after its last
level-0 point (Commit0 to 0, Commit to 0, Rollback to 0). Level read from LRBEGIN bitfield @0x03 (from + clevels) and
from LRPAGE_ level @0x1C.

| set | procid | end level | operations after last level-0 point |
|---|---|---|---|
| p4096 | 8 | 1 | FlagDelete x15 (first page 2749; objid 14 in the dump) |
| p8192 | 7 | 1 | Delete x1 (first page 405) |
| p8192 | 8 | 1 | FlagDelete x14 (first page 1431) |
| p8192 | 9 | 1 | Delete x8 (first page 1329) |
| p16384 | 8 | 1 | FlagDelete x22 (first page 734) |
| p32768 | - | - | none open |

No Insert, Replace, Delta, UndoInfo or Split record belongs to these tails. Each open tail starts with
`Begin0 (procid,from:0,to:1)`.

### 15.2 Undo rule per operation (reader, in memory only)

Rollback walks the session's RCE chain newest first. The engine's undo actions (ver.cxx, read):

| logged operation | version record created on redo? | undo action (ver.cxx) | reader action |
|---|---|---|---|
| Insert (29) / FlagInsert (30) | operInsert | ErrVERIUndoInsertPhysical (6911): NDFlagDelete of the node | set the node's deleted flag |
| FlagInsertAndReplaceData (31) | operReplace + operInsert | replace undo, then insert undo | undo replace, then set deleted flag |
| Replace (33) / ReplaceD (34) | operReplace (before image in RCE) | ErrVERIUndoReplacePhysical (6836): NDReplace with the stored before image | restore the before image |
| FlagDelete (32) | operFlagDelete | ErrVERIUndoFlagDeletePhysical (6976): NDResetFlagDelete | clear the deleted bit |
| Delta (37) / Delta64 (93) | operDelta / operDelta64 | ErrVERIUndoDeltaPhysical (7006): add -tDelta at the same offset | subtract the delta |
| Delete (35) | NO version record (redo path, logredo.cxx:3657-3700: waits for FVERActive, then deletes) | none | none (see 15.2 note) |
| UndoInfo (36) | none (preimage record) | none; it only rebuilds the RCE data (logredo.cxx:3168) | none |
| Undo (39) | rollback record: dbtime-tested node op (logredo.cxx:3267) | - | apply the logged undo; not in samples |
| Split, Merge, NewPage, Create/Convert FDP, PageMove, EmptyTree, Scrub | not versioned | none | none: structural changes are kept |

Note on Delete (35): a physical delete is logged without a version record, so rollback cannot restore it. This is the
purge of a node whose flag-delete is already visible to all transactions. That reading is an INFERENCE from the
redo code (no RCE, wait for no active version), not checked on the samples.

Order: process the session's operations in reverse LGPOS order; undo of a node op is local to one node, so the
order only matters for operations on the same node.

Reader behaviour: a session at level > 0 at the end of the valid log is rolled back by the engine at the end of
recovery (`ErrIsamEndSession`, tm.cxx:97-130, Level > 0 -> `ErrIsamRollback(JET_bitRollbackAll)`). The engine logs
its undo as new records (`ErrLGUndo`, lrtypUndo 39); the reader performs the same inverse operations in memory only
and does not need to advance dbtimes for presentation.

### 15.3 What the samples show, and the unresolved contradiction

If the open tails are real uncommitted work, the reader must clear the deleted bit of each FlagDelete in the tails
(p4096 procid 8: 15 nodes; the six listed in the tracker output and in the esentutl tail are all on page 2749; the
pages of the other nodes were not listed), and similarly for p8192 and p16384. But:

- No Commit0, Commit or Rollback record for these transactions exists in any dump (`verify\out\esentutl\*-dirty`).
  The procid 8 tail of p4096 contains trx 9f4: FDelete 15, Insert 10, Replace 8, Split2 9, Delete 1, NewPage 1, all
  without a commit.
- The dirty copy's `expected.json` (recovered copy, `sample\out\p4096\dirty\expected.json`) has Simple rows 406, 413
  and 420 ABSENT. Those are the step-5 deletes of the build (`sample\README.md`: every 7th Simple row with Id > 400,
  one commit). That is what a committed delete would give, and the opposite of undoing it.
- The README also says the final batch (step 7) is a durable commit present in the recovered dump.

So either a commit record exists outside the valid log that both the walker and esentutl see, or the recovered copy is
not the state after rollback. This was NOT resolved. Until it is, the reader must not apply the undo of 15.2 to these
samples; the rule in 15.2 is the engine rule as read from source and binary names.

## 16. Binary dispatch check (round 2)

Scope checked: `ErrLGRIRedoOperation` @ 0x180008A68 (4500 bytes, decompiled to `decomp\180008A68.c`); the IDA `switch_cases`
table for this function returned 0 rows, so the lrtyp -> target table was NOT recovered from IDA.

Explicit cases visible in the decompile (BIN-OK):
- '_' (95, NewPage) -> `ErrLGRIRedoNewPage` (matches source case lrtypNewPage, logredo.cxx:7672).
- 'a' (97, SignalAttachDb) -> attach callback path (matches source lrtypSignalAttachDb, logredo.cxx:7613).
- 98 (ScanCheck2) and 100 (ExtentFreed) have explicit branches; 99 (ShrinkDB3) returns 0 on the branch the decompile shows
  (not confirmed against the source case at logredo.cxx:7694-7696, which calls ErrLGRIRedoShrinkDB). UNKNOWN; needs the
  jump target.
- All other lrtyp values go through a jump table not decoded here.

Handler symbols (name level, BIN-OK): every `ErrLGRIRedo*` symbol in the binary list (`tools\fn.sh ErrLGRIRedo`) has a
source definition in `_log\logredo.cxx`. Addresses: NodeOperation 0x1800093E8, NewPage 0x180125E80, Split 0x18012545C,
SplitPath 0x180125D94, InitializeSplit 0x180126044, Merge 0x180125354, MergeStructures 0x180125AD0,
InitializeMerge 0x18012681C, MacroOperation 0x180125708, RootPageMove 0x180302A18, PageMove 0x180166D58,
PagePatch 0x180166AD4, ScanCheck 0x180302BF4, Scrub 0x1801448F0, ExtentFreed 0x18014A364, ExtendDB 0x18015A42C,
ShrinkDB 0x180159F60, TrimDB 0x18015CB2C, FreeEmptyPages 0x1803028B8, ConvertFDP 0x1800D2D7C, SpaceRootPage 0x180304230,
CreateDb 0x180165D14, AttachDb 0x1800FACB4, BackupUpdate 0x18015E33C, Delta(LONG) 0x1801450B8, Delta(LONGLONG) 0x180300F80,
Operations 0x180006AD4.

Not verified: that no binary handler exists that the source lacks (needs the complete lrtyp table, see section 11);
the ShrinkDBFileTruncation / ShrinkDBPageReset helpers were not matched to source names.
No IDA types were created and no names or bytes were changed.
