# ESE spec acceptance: gap report

Names and paths are those of the time of writing: `N:\refs\esent\findings\` is `docs\spec\` of this repository, and
`EseReader` / `EseDump` are `EseNT.Core` / `EseNT.Cli`.

**Status note (2026-12-08):** sections A to E are the historical record of the earlier passes and carry figures of those passes (5 dirty samples, 21 and 52 cases). Where a later pass changed a statement, section F (the last section) says so and gives the current rule; the current numbers are in RESULTS.md "Current status" (68 of 68 OK, strict compare 0 non-benign). Resolved or superseded items are not removed so the audit trail stays intact.

Scope: spec files under N:\refs\esent\findings\ only (page, dbheader, btree, catalog, record, longvalue, compression,
delta9620). logfile, logrecords and redo were not used. Samples are read-only (FileShare.ReadWrite). No engine source,
other verifiers, decompiler output, or ESE API was consulted.

Spec file timestamps at the time of this run (spec files were edited on disk during the session by others):
catalog.md 20:21, record.md 20:30 (last), longvalue.md 20:04, compression.md 20:10, btree.md 19:48, dbheader.md 19:54,
page.md 19:35, delta9620.md 19:49. The content read by the reader was the version current at each read.

Result summary: all 8 main/older-format samples and all 4 edge samples reproduce expected.json with 0 mismatches.
See RESULTS.md for the per-sample table.

## A. Spec gaps (numbered)

Each item: document and section; what the reader needed; what was done; whether samples confirm it.

1. record.md 2.8 vs 2.9 (TWOVALUES vs MULTIVALUES): the first draft gave no test order. The edge samples (header 0x18,
   TWOVALUES plus MULTIVALUES bits) failed with a misparse. Spec 2.8 now says "test 0x10 BEFORE 0x08". Done: reader tests
   TWOVALUES first. Confirmed: edge_p4096 and edge_p8192 (Tagged.MvLong 2000/2001) now match.
   Resolution: record.md 2.8 now states why TWOVALUES is limited to a non-LV value without TAGFLD_HEADER on a small page (SRC tagfld.cxx second-instance branch; large pages and LV take MULTIVALUES, `!fLargePage` assert). Sample: edge_p4096/p8192.
2. record.md 2.8 vs samples: 16K/32K edge records use header 0x08 with an array where 4K/8K use 0x18. The spec does not say
   what decides the choice. Reader follows the header bits as written. Confirmed on all four edge sizes; the cause is undetermined.
   Resolution: record.md 2.8: the page class decides through header presence. Large pages always carry a TAGFLD_HEADER, so the second instance always uses MULTIVALUES (tagfld.cxx `NULL != pheader` branch). Sample: edge 16K/32K.
3. catalog.md 4.7 (derived tables): the spec does not say the reader must add template columns to the derived table.
   Derived MSysObjects records hold only the derived table's own columns (also stated in the 9b follow-up). Done: columns
   of the TemplateTable (fid 130) are appended with columnid = fid | 0x80000000 and InheritedFromTemplate. Confirmed:
   DerivedA and DerivedB schema (32 items each, columns and index key) match expected.json with 0 mismatches.
   Resolution: Resolved. catalog.md 4.7: inheritance rule moved into the main section (columnid = fid | 0x80000000, inheritedFromTemplate).
4. record.md 4.8 and 9b (tagged fid clash): derived records store template tagged columns and own tagged columns under the
   same fid (256). The fDerived bit (ib word 0x8000) is the only difference. 4.8 and 9b say so; spec does not give the
   matching rule. Done: tagged entries keyed on (fid, fDerived); inherited columns read only fDerived entries, own columns
   only non-derived ones. Confirmed on edge sets: 50 fDerived tagged entries per edge run, DerivedA/DerivedB 0 mismatches.
   Resolution: Resolved. record.md 4.5 holds the (fid, fDerived) rule; catalog.md 4.7 now points there instead of restating. Sample: edge_*.
5. catalog.md 4.7 vs source-derived rule (ESE97 template): catalog.md 4.7 gives a tagged first-fid rule for ESE97 templates
   (FidTaggedLastOfESE97Template+1) that no sample exercises. Done: not implemented; only the ESE98 rule (fid 256) is
   sample-verified. Status: UNTESTED.
   Resolution: Open (UNVERIFIED row 9). catalog.md 4.7 keeps the ESE97 rule as SOURCE-ONLY (fileopen.cxx:112-170). No ESE97 sample exists.
6. longvalue.md 2.2 vs record.md 2.10 (lid64First): the two documents give different constants for the LID64 threshold.
   Done: LID64 keys are read as 8-byte big-endian with bit 63 set, as record.md 2.10 gives. Confirmed: 5428 LID64 references
   (aggregate over all runs, incl. the 9620 samples) decode with 0 value mismatches. The conflicting constant was not needed.
   Resolution: Resolved. record.md 2.10 corrected: lid64First = lid64Flag | (lid32Max+2) = 0x8000000080000001 (rec.hxx:111-114; the
7. longvalue.md (LVChunkMax): longvalue.md 4.2 uses the page-size formula only; the catalog field (catalog.md 2.4, fid 12)
   can override it. Done: when LVChunkMax is non-zero it is used; otherwise the page formula (<=8192: page-82; 16K: 4050;
   32K: 8150). Confirmed only as 0 (default) on the samples. A non-zero LVChunkMax was never seen, so that branch is UNTESTED.
   Resolution: Resolved. longvalue.md 4.2 and catalog.md 2.3: a present catalog LVChunkMax wins; the formula is the fallback
8. longvalue.md 2.x (key normalization) and catalog.md 2.5 (catalog key encoding): neither document describes how the
   index key bytes are normalized for descending segments (-cLong). Done: the reader takes primary-key bytes from the leaf
   node, unmodified, and does not rebuild values from them. Index segment order and descending flags are read from
   KeyFldIDs (catalog.md 2.5a). Confirmed for the index attributes and key segments in the samples.
   Resolution: Resolved (no formula added). A clean reader never decodes index keys: record values come from the record data, and the LV
9. catalog.md 2.5a vs 4.3 (KeyFldIDs): the old 2-byte form (fIDX bit 0 clear) is described, but no sample uses it.
   Done: implemented. Status: UNTESTED.
   Resolution: Open (UNVERIFIED row 11). catalog.md 12.9: old 2-byte KeyFldIDs form is implemented but no sample uses it (all sampled
10. btree.md 4.5 vs catalog.md 4.2 (deleted plus versioned nodes): the two sections give different handling when a node is
   both fNDDeleted and fNDVersion. Done: fNDDeleted nodes are skipped; fNDVersion nodes are read as committed. Confirmed
   that fNDVersion nodes occur (232994 counts across runs; all decoded to the expected rows). No deleted nodes exist on
   disk in any clean sample, so the skip path is UNTESTED on clean files (the dirty replay removes deleted nodes only as
   the log says; see Phase 2).
   Resolution: Resolved. btree.md 4.5 states one rule: skip fNDDeleted, ignore fNDVersion. catalog.md 4.2 corrected. SAMPLE: bigtag Del has 3000 fNDDeleted nodes, all also fNDVersion, and skipping them gives the 2000 expected rows. record.md 8.14 updated.
11. record.md 3.2 vs catalog.md 2.4 (fidVarLast "none" value): catalog.md uses 0 or 0x7F, record.md uses 127. Done: both
   are accepted (nVar = fidVar - 127 when fidVar >= 128). The samples do not distinguish the two values; not confirmed.
   Resolution: Resolved. catalog.md 2.1: "none" is 127 (0x7F), written by rec.hxx:457 (daedef.hxx:219); the "0" value was removed. A reader treats any value below 128 as no variable columns. record.md 3.2 already said 127.
12. record.md 4.4 (defaults): the spec says default values apply to absent columns and that explicit NULL overrides them.
   Done: absent tagged/fixed columns with ffieldDefault use the catalog DefaultValue bytes (catalog.md 2.4, fid 131).
   Confirmed on the edge Defaults table: 166 absent values resolved, 5/5 literal defaults and 5 default-bit columns match.
   Default values for variable, binary and multi-valued columns are not exercised by any sample (spec says so too).
   Resolution: Resolved, no content change needed. record.md 4.4 states it; source tagfld.cxx:1499-1519 writes an explicit NULL entry only for a column with a default (ffieldDefault). Non-default columns are NULL by absence. Sample: Defaults table.
13. catalog.md 2.4 (ffieldUserDefinedDefault 0x80): callback defaults. No sample uses it. Done: not implemented. UNTESTED.
   Resolution: Open (UNVERIFIED row 8). catalog.md 2.4 and 13: callback defaults and type-5 records are SOURCE-ONLY; no sample.
14. expected writer (not a spec gap, documented here): expected.json stores UnsignedLongLong as a decimal string and
   IEEESingle with 8 significant digits. Done: Compare treats a JSON string expected against a JSON number actual by
   comparing digits (counter "compare.ULL decimal string vs number"; 15 values on edge_p*). Note: this rule applies to any
   string-vs-number pair, not only UnsignedLongLong columns. A strict version would check coltyp first.
   Resolution: Not a spec gap; no document change (expected writer tooling).
15. catalog.md (KeyMost): some indexes have KeyMost 5, others none, in every format sampled. Writer not identified (open
   question 1 in 9b). Done: value is read and reported, not used for decoding. Status: open.
   Resolution: Resolved (origin traced, SOURCE only; not IDA-checked). catalog.md section 3 and 12.1: KeyMost is the index cbKeyMost. For a primary index with fixed-size segments, FILEIMinimizePrimaryCbKeyMost (fileopen.cxx:375-545, called at fileopen.cxx:818 from ErrFILEIGenerateIDB, which fcreate.cxx ~6836 calls on creation) sets it to 1 + field size per segment, so one Long gives 5. Text or variable-binary keys return early, KeyMost stays 255 and is not written (cat.cxx:2891-2895). record.md 3.4 uses it as K.
16. page.md 4.3 vs delta9620.md 5 (ctagReserved): the spec gives max(1, itagState>>12) with no 0x7000 mask in delta9620.
   Done: as delta9620.md says. Confirmed indirectly: all 32511 new-format pages verify and all their nodes decode.
   Resolution: Resolved, no value change. page.md 4.1 text now says the binary rule (no mask) and the source rule (0x7000) agree except for bit 15; delta9620.md section 5 unchanged. Sample: effective ctagReserved = 1 on every walked page (raw 0 on 580 pages, page.md 4.2).
17. compression.md 4.x: scheme 5 and 6 are not described in compression.md. Done: refused with EseUnsupportedException.
   Scheme 4 (scrub) was not exercised by any sample and was not checked in this run. UNTESTED.
   Resolution: Resolved. compression.md 4.1 and 3 refuse schemes 5 and 6 (error -1620); compression.md 7c states it. Scheme 4 (scrub) is UNKNOWN (UNVERIFIED row 6).

## B. Untested implemented or refused paths (clean reader) [HISTORICAL, see F]

These paths exist in the code but no sample exercises them (verified from the aggregated stats counters across out/*.stats.txt):

- Old-format page checksum (XOR32, page.md 4.3). Every checked page in the samples is new ECC format (32511 ok). UNTESTED.
- node fNDDeleted skip (btree.md 4.5). No deleted nodes on disk in clean samples. UNTESTED.
- LVROOT2 (9-byte LVROOT, fFlags). Counter absent. UNTESTED.
- Encrypted long value (LVROOT2 fLVEncrypted 0x01) and encrypted value (header 0x40): refused; never seen. UNTESTED.
- Compression scheme 4 (scrub) and schemes 5 and 6 (refused). UNTESTED.
- Compressed multi-valued instance 0 (header 0x02 with 0x08). Counter absent. UNTESTED.
- Callback catalog records (type 5): ignored, counted. Not seen on samples. UNTESTED.
- Old 2-byte KeyFldIDs form (catalog.md 2.5a). Counter absent. UNTESTED.
- Template table (ESE97-format) and its tagged first fid. Only the ESE98 template exists in the samples. UNTESTED.
- LID32 references on 16K/32K pages: counted in the aggregate (1680 LID32 references) but not broken out per page size.
- Shadow header election and catalog fallback to the shadow root (pgno 24): verified earlier on scratch copies (corrupted
  primary header and corrupted MSysObjects root), not from the samples. Not counted in out/.
- Dirty database refusal (dbstate not clean) in the clean-only mode (--clean): refused with EseDirtyDatabaseException
  on sample\out\p8192\dirty (Phase 2 check).
- Space-tree root common prefix (16-byte SPLIT_BUFFER, btree.md 4.2): code path only; no space tree was dumped.
- Page size 2048: the sample generator failed (JetSetSystemParameter rejected the size, see out/p2048/build_error.txt),
  so no 2048-byte sample exists. Reader page-size discovery is tested only on 4096..32768.

## C. Reader fixes made during Phase 1 (spec-driven, not spec gaps) [HISTORICAL, see F]

- TWOVALUES test order (see A1).
- Seek off-by-one (SetPosition vs PositionAt), fixed earlier.
- Template and derived tables: template tables hold no rows and are excluded from user tables; derived tables are read.
- CS1734 doc warning in DatabaseHeader.Read fixed; unused local removed from RecordDecoder.Separated.

## Phase 2: replay (first version; see F for the final rules)

Scope: a dirty-shutdown database (dbstate 2) is opened read-only; its logs (checkpoint *.chk and generations
lGenMinRequired..lGenMaxRequired) are replayed into an in-memory page overlay; uncommitted sessions are undone; nothing
is written to any file. First-version status: all 5 dirty samples reproduce expected.json with 0 mismatches (RESULTS.md, sections
1-2). Negative controls: raw pages mismatch in 4 sets and fail to load in 1; redo without undo mismatches in p4096/dirty2.

Sources: N:\refs\esent\ref\ese-src\dev\ese\src (paths below are relative to it). Not consulted: N:\refs\esent\verify,
N:\refs\esent\decomp, IDA, ManagedEsent, esentutl, ESE APIs, web. Spec documents used: findings\redo.md, logrecords.md,
logfile.md (log framing, see the note in D), page.md, btree.md, catalog.md, record.md, dbheader.md, compression.md.

### 1. Source lookups (every rule taken from the engine source)

S1. inc/logapi.hxx lrtyp table (lines 111-240): names of 24 CreateMEFDP, 25 CreateSEFDP, 58 ConvertFDP2, 62 Split2,
    63 Merge2 (lrtypMerge2 = 63, line 216), 67 MacroInfo, 95 NewPage. Used for the dispatch in RedoEngine.Process.
S2. inc/logapi.hxx LRCREATESEFDP (1286-1296): objidFDP @0x20, pgnoFDPParent @0x24, cpgPrimary @0x28, fPageFlags @0x2C;
    record size 48. Used by ApplyCreateSEFDP.
S3. inc/logapi.hxx LRCREATEMEFDP: objidFDP @0x20, pgnoOE @0x24, pgnoAE @0x28, pgnoFDPParent @0x2C, cpgPrimary @0x30,
    fPageFlags @0x34; size 56. Used by ApplyCreateMEFDP.
S4. inc/logapi.hxx LRCONVERTFDP (1320-1329): objidFDP @0x20, pgnoOE @0x24, pgnoAE @0x28, pgnoFDPParent @0x2C,
    pgnoSecondaryFirst @0x30, cpgPrimary @0x34, cpgSecondary @0x38, rgbitAvail @0x3C, fCpageFlags @0x40; size 68.
    Used by ApplyConvertFDP2 (only objidFDP, pgnoOE, pgnoAE, fCpageFlags are used).
S5. inc/logapi.hxx class LRSPLIT_ and LRSPLITNEW (taken in the revision 2 pass): pgnoNew @0x20, pgnoRight @0x24,
    dbtimeRightBefore @0x28, pgnoParent @0x30, dbtimeParentBefore @0x34, pgnoFDP @0x3C, objidFDP @0x40, splittype @0x44,
    splitoper @0x45, ilineOper @0x46, ilineSplit @0x48, clines @0x4A, fNewPageFlags @0x4C, fSplitPageFlags @0x50,
    cbUncFreeSrc @0x54, cbUncFreeDest @0x56, ilinePrefixSplit @0x58, ilinePrefixNew @0x5C, cbPrefixSplitOld @0x60,
    cbPrefixSplitNew @0x62, cbKeyParent @0x64; LRSPLITNEW flags @0x66, cbPageBeforeImage @0x6A, data @0x6E.
    btsplit.hxx: splittype Vertical 0, Right 1, Append 2; splitoper None 0, Insert 1, Replace 2, FlagInsertAndReplaceData 3.
S6. inc/logapi.hxx class LRMERGE_ (line 954, base LRPAGE_ header 0x00-0x1F) and LRMERGENEW (line 1012): pgnoRight @0x20,
    dbtimeRightBefore @0x24, pgnoLeft @0x2C, dbtimeLeftBefore @0x30, pgnoParent @0x38, dbtimeParentBefore @0x3C, pgnoFDP
    @0x44, objidFDP @0x48, cbSizeTotal @0x4C, cbSizeMaxTotal @0x4E, cbUncFreeDest @0x50, ilineMerge @0x52, flags @0x54
    (KeyChange 0x1, DeleteNode 0x2, EmptyPage 0x4), mergetype @0x55, cbKeyParentSep @0x56, LRMERGENEW flags @0x58,
    cbPageBeforeImage @0x5C, data (separator key, then before image) @0x60. Checked: record length = 0x60 + cbKeyParentSep +
    cbPageBeforeImage on every Merge2 in the samples.
S7. inc/logapi.hxx lines 922-923: fPreimageDehydrated = 0x1, fPreimageXpress = 0x2 (LRMERGENEW and LRSPLITNEW flags).
S8. ese/_log/logredo.cxx ErrLGRIRedoSplit (10279-10420), ErrLGIRedoSplitStructures (8670-8800),
    ErrLGRIRedoInitializeSplit (7918-8153): a macro's Split2 records form one split path, processed level by level.
    fRedoSplitPage = FLGNeedRedoCheckDbtimeBefore(split page); fRedoNewPage from ErrLGRIAccessNewPage. When the split page
    is past the record and the new page is not, the page before image from the record restores the split page (ErrReplacePageImage).
S9. ese/_log/logredo.cxx ErrLGIDecompressPreimage (7868-7917): flags 0x2 -> ErrPKDecompressData; flags 0x1 -> dehydrated
    load (CPAGE::LoadDehydratedPage, rehydrate). Our code: flag 0x2 uses EseCompression.Decompress (compression.md scheme),
    NOT ErrPKDecompressData (not read). Equivalence is checked only by evidence: the decoded image must be exactly the page
    size, and the replayed values match expected.json (7 preimages decoded in p4096/dirty and dirty2, 1 Xpress and 1
    dehydrated+Xpress in p8192/dirty).
S10. ese/cpage.cxx CPAGE::RehydratePage (5934-5990): the tag array moves to the end of the enlarged page, the data stays at
    the front, cbFree grows by the size difference. Implemented in DecodePreimageBytes (flags 0x1). ese/cpage.cxx
    CPAGE::LoadDehydratedPage (2667): loads cb bytes as a page of cbPage.
S11. ese/bt.cxx BTIPerformSplit (11812-11990): top-down over the split path; a level without a split calls
    BTIInsertPgnoNewAndSetPgnoSplit; a vertical split leaves the root with one node with an empty key holding pgnoNew.
    Implemented in RedoLevel.
S12. ese/bt.cxx BTIInsertPgnoNewAndSetPgnoSplit (11991-12020): the separator is found; the inserted pointer carries
    pgnoSplit, and the node after it takes pgnoNew. Implemented in RedoParentPointer. (Earlier rule "insert <sep,pgnoNew>" was wrong.)
S13. ese/bt.cxx BTIInsertPgnoNew (12076-): the node at ilineOper+1 takes pgnoNew; the new page holds it when
    ilineOper+1 >= ilineSplit, else the split page does.
S14. ese/bt.cxx BTISplitMoveNodes (12191-): the combined list is the source nodes with the operation inserted at
    ilineOper; ilineSplit divides the combined list (source [0, ilineSplit), destination [ilineSplit, end)).
S15. ese/bt.cxx BTISplitFixSiblings: sibling pointers are changed on leaf levels only.
S16. ese/_log/logredo.cxx ErrLGRIRedoMerge (10141), ErrLGRIRedoMergeStructures (8617), ErrLGIRedoMergePath (8214),
    ErrLGIRedoMergeUpgradeLatches (9008): merge redo per level, parent levels first; leaf flags EmptyPage 0x4 and
    DeleteNode/KeyChange on parent levels. Implemented in ApplyMerge (types 1, 2, 5; flags 0x2, 0x3, 0x4). Other merge
    types and flags throw.
S17. ese/node.cxx ErrNDReplace (1659-1748): kdf.fFlags = kdfCurr.fFlags | (fVersion ? fNDVersion : 0): the version bit is
    OR-ed in and kept, never cleared by a replace. The engine's Replace (33) and ReplaceD (34) cases do not touch node flags,
    so they do not clear it either. The residual pagediff node-flag difference (RESULTS.md section 3) is therefore a bit that
    the replay never set, not one it cleared.
S18. ese/node.cxx ErrNDFlagInsert, ErrNDFlagDelete, ErrNDFlagVersion (line numbers as cited in redo.md 5.2 and 15.2; the
    FlagDelete area was located by grep at node.cxx 2047). Rule: FlagInsert clears fNDDeleted and sets fNDVersion iff
    versioned; FlagDelete sets fNDDeleted and sets fNDVersion iff versioned. Implemented in ApplyNodeOp (31, 32).
S19. ese/node.cxx NDResetVersionInfo (around line 2160): version bits are cleared by version cleanup, not by redo. The
    replay therefore keeps them (consistent with redo.md 275).
S20. ese/_log/logredo.cxx ErrLGRIEndEverySession (2329-): at the end of the log every session is ended, in ascending procid
    order ("monotonically increasing procid order", comment in the function). ErrLGEndAllSessionsMacro (1899) ends open
    macros first. Implemented in UndoOpenSessions: open sessions in ascending procid, newest versioned operation first.
S21. ErrIsamEndSession: call sites found in ese/dataserializer.cxx (lines 209, 553). Its body was not located in this pass;
    the undo rule in S20 and section 2 is taken from redo.md 6.4 and checked against the procid ordering in S20 only.
S22. Spec: findings\redo.md 6.1-6.5 (macros, rollback, undo), 15.1-15.3 (version records and inverses). Used for the undo
    kinds and for the macro buffering; the source checks above were done where the spec was unclear.

### 2. Rules as implemented (what a rewrite of redo.md must say)

- Record header: LRPAGE_ fields pgno @4, dbtime @8 (8 bytes), dbtimeBefore @16 (8 bytes), level @28, iline @29 (2 bytes),
  flags @31 (0x01 versioned, 0x02 deleted, 0x04 unique, 0x08 space operation). Session procid @1 (2 bytes).
- Dbtime rule (redo.md 3.3, applied per page): a record changes a page only when the page dbtime is below the record
  dbtime; when the page dbtime is already at or above it, the record is skipped and counted (skippedDbtime). A page whose
  dbtime is neither before nor at dbtimeBefore is an error (node ops, merges, splits).
- Node operations: Insert (29) inserts key (prefix, suffix) and data at iline; FlagInsert (30) not implemented; FlagInsertAndReplaceData (31)
  replaces data of a deleted node with the same key; FlagDelete (32) sets fNDDeleted; Replace (33) sets the full after image;
  ReplaceD (34) applies a diff to the data; Delete (35) removes the node; Delta (37) adds a LONG at a byte offset; Delta64 (93)
  adds a LONGLONG; SetExternalHeader (38) sets tag 0. Node ops on a space page (LRPAGE flags 0x08) are the same as other node
  ops except on opaque pages (section 3).
- Macros: from MacroBegin (11) to MacroCommit (12), every record of the session is buffered, including node operations whatever
  their dbtime (SetExternalHeader at dbtime 775 inside a macro at 774 was applied out of order before this rule). MacroAbort (13)
  discards the buffer. At commit the buffer is applied in log order: node operations, then the split or merge (one per macro).
  MacroInfo (67) and UndoInfo (36) have no page effect.
- Split (62): clines is the number of nodes of the split page AFTER the logged operation (count + 1 for splitoper 1; count for
  splitoper 0). The earlier "count before the operation" was wrong (redo.md 7.1 as written is wrong here; p4096 page 14 has 49
  nodes before and clines 50). splitoper Insert uses the leaf Insert record in the macro; Replace uses the leaf Replace record
  and replaces the node at ilineOper (node count unchanged). Vertical split: the root keeps one node with an empty key (a
  zero-length key in an internal page is +infinity). Right/Append: nodes move by ilineSplit. A page before image is needed
  for Vertical always, Right unless the only moved node is the inserted one, Append never (btsplit.hxx FBTISplitPageBeforeImageRequired).
  New page only (split page past, new page behind): the new page is built from the operation and the split (no sibling fix).
- Preimage (Split and Merge): flags 0x2 Xpress decode, flags 0x1 rehydrate (S9, S10); the decoded length must equal the page size.
- Merge (63): parent levels first (DeleteNode deletes the node at the header iline after checking that its data is the child
  page; FullLeft on a KeyChange rewrites the node's data to pgnoLeft and deletes the node before it). Leaf: FullRight moves
  nodes [ilineMerge..] of the source to the front of the destination; FullLeft moves [0..ilineMerge] to the end of the
  destination; flag-deleted nodes are skipped; EmptyPage clears the source and sets fFlags |= 0x0008. Sibling links are fixed
  only where a sibling needs redo. The source is restored from the preimage when the source is past the record and the
  destination is not.
- NewPage (95): page pre-initialised with objid and dbtime, no dbtime test (redo.md 3.5).
- CreateSEFDP (25) and CreateMEFDP (24): root page gets objidFDP, page flags fPageFlags and the record dbtime (no nodes).
  The flags match the recovered copies in pagediff except the 0x2000 format bit (RESULTS.md section 3), which is evidence for S2/S3.
- ConvertFDP2 (58): root page gets fCpageFlags when its dbtime is behind; OE and AE pages are created empty and marked opaque.
  Same flags evidence as above.
- Undo (redo.md 6.4-6.5, 15.2): only versioned node operations (LRPAGE flag 0x01) are recorded, with their session procid and
  level (@28). Commit (6) and Commit0 (9) move the session's entries to the committed level; committing to level 0 clears them.
  Rollback (7) undoes the session's entries above the level, newest first, then removes them. At end of log (S20) every session
  still above level 0 is rolled back. Inverses: Insert (29), FlagInsert (30), FlagInsertAndReplaceData (31) set fNDDeleted
  (found by key, visible state preferred); FlagDelete (32) clears fNDDeleted (found by key, deleted state preferred);
  Replace (33) and ReplaceD (34) restore the before image; Delta (37) and Delta64 (93) add the negated delta. Lookup is by key in
  the objid's leaf pages only (the logged page may have been split since). Delete (35) writes no version record and is not recorded.
  An undo entry without a before image (Unknown) throws if it is ever undone; none was undone in the samples.
- Transaction without a commit record: rolled back at the end of the log (S20). Its versioned operations are undone; its
  non-versioned operations are kept (redo.md 15.2 records only versioned operations). The samples: four of five dirty sets have an
  open session at end of log; undo changes the compared output only in p4096/dirty2 (RESULTS.md section 2).
- Tag 0 when serializing a replayed page (PageImage.ToBytes, ChooseTag0): an original design, not from the source. For a
  non-root page without a stored external header, tag 0 is the prefix of the first key (length 1..64) that gives the smallest
  serialized size. Logical content is unchanged (keys are written full or prefix-compressed with the longest common prefix). The
  reader returns full keys, so the choice affects only byte layout. This was needed because a shared prefix of all keys
  overflowed pages 772 and 3311 in the first replay attempt.
- Opaque space pages (OE and AE roots from ConvertFDP2 and CreateMEFDP): dbtime and objid only. See section 3.

### 3. Declared deviation: space-tree content not reproduced

The space-tree (OE/AE) content comes from SPIConvertCalcExtents and SPIPerformConvert in space.cxx, which was not
authorised for reading. Those pages are marked Opaque. Node operations on them are accepted only with the space flag
(LRPAGE flags 0x08); any other node operation, merge, or undo on an opaque page raises EseCorruptException. The samples
trigger no such exception. About 550 to 5000 space-only node operations per dirty set are applied as dbtime-only
(RESULTS.md section 5). Not compared: pagediff skips opaque pages (18 to 20 per set). Consequence: the replayed file's space trees are not the engine's; row data is unaffected
(compare 0 mismatches).

### 4. Where logfile.md / logrecords.md / redo.md were wrong or missing

- redo.md 7.1: clines was given as "count before the operation"; the samples and the Split2 records show count after (rule above).
- redo.md (parent pointer rule, earlier revision of this report): the inserted pointer carries pgnoSplit and the next node takes
  pgnoNew (S12). redo.md needs the same correction.
- redo.md 15.3: its example (Simple rows 406, 413, 420) could not be confirmed. In the samples the undone versioned operations are
  FlagDelete and Replace on LV chunk nodes (objid 14, p4096/dirty) and Insert/Replace of other tables; the compared Simple rows are
  unchanged with or without undo in four sets.
- logrecords.md: the table gives record sizes for Split2 (62), Merge2 (63), CreateSEFDP (25), CreateMEFDP (24) and ConvertFDP2
  (58) but no field offsets. The offsets used are the ones in S2 to S6 (logapi.hxx).
- logrecords.md: fPreimageDehydrated and fPreimageXpress (S7) are not described, and the Xpress decode of S9 is not stated.
- redo.md: the macro rule (every record inside a macro buffered until MacroCommit, whatever its dbtime) is missing; it was
  found by the SetExternalHeader case.
- redo.md: FlagInsert (30) and Delta64 (93) are described, but no sample contains them; their inverses are unverified.
- logfile.md: used only for log framing (generations, checkpoint, ECC of log pages). Not audited in this pass; no claimed error.

### 5. Untested replay paths (no sample reaches them)

- Merge types 3 (PartialRight), 4 (EmptyTree, LREMPTYTREE), 6 (PartialLeft), 7 (PageMove): throw "not implemented".
  Merge flags other than 0x2, 0x3, 0x4: throw.
- Split splitoper 2 (Replace): one record in p4096/dirty2 (splittype 1); its result is not separately verified.
- Root page move, page move, scrub, shrink and trim: no record type and no code path in the samples.
- FlagInsert (30): throws if met. Delta64 (93): code only.
- Rollback (7) in the log: undo to a level is coded but no Rollback record is in the samples. MacroAbort (13), BeginDT (53):
  code only.
- Dehydrated preimage (flags 0x1 without 0x2): not seen; the one dehydrated record is 0x3 (dehydrated plus Xpress).
- Undo of unknown entries (Replace or Delta skipped by dbtime without a before image): throws if reached; not reached.
- Parent-level merges with flags other than 0x2 (DeleteNode) and 0x3 (KeyChange plus DeleteNode): throw.

### 6. Counters (Phase 2 summary, from out\regress_auto)

- Unimplemented record types in the five dirty logs: 0 (every type is handled or ignored by design; see RESULTS.md section 4).
- Open macros at end of log: 0 in every dirty set.
- Open sessions at end of log: p4096/dirty (8,1); p8192/dirty (7,1) (9,1) (8,1); p16384/dirty (8,1); p4096/dirty2 (5,1); p32768 none.
- Preimages decoded: 3 (p4096/dirty), 4 (p4096/dirty2), 1 Xpress and 1 dehydrated+Xpress (p8192/dirty).

## D. Phase 2 reader fixes (recorded for the audit) [HISTORICAL, see F]

- Macros: records inside a macro are buffered until MacroCommit (not only those at the macro dbtime).
- clines after the operation; Split Insert and Replace paths; parent pointer carries pgnoSplit.
- Opaque check: node operations on opaque pages require the space flag (section 3).
- Undo order at end of log: ascending procid, newest first (S20). The earlier global reverse-order pass changed nothing in the
  samples (identical counts before and after).
- Undo switch: --noundo disables undo (negative control only).
- ToBytes: ChooseTag0 prefix (section 2). Round trip (EseDump roundtrip, p4096 dirty pages 1..4000): 3936 non-empty pages,
  0 differ, compared on logical flags 0x1/0x2.

## E. Review pass (fail-closed, correctness): source lookups and superseded rules [HISTORICAL, see F]

Section E supersedes the Phase 2 rules in section 2 where they differ: macro buffering (lines 205-208: now only records whose
dbtime equals an open macro's dbtime are buffered), Rollback (230: count semantics), Undo (228-235: the Undo record is redone),
FlagInsert (200: redone), node operations before a session's first Begin (now not redone), Init/Term (now end all sessions),
AttachDB (now sets the attach position), and the merge and unimplemented lists (273-274, 277, 282). Every lookup below was read
in ese\ (paths under N:\refs\esent\ref\ese-src\dev\ese\src).

S23. ese/_log/logredo.cxx 6998-7050 (Begin, Begin0, BeginDT): a Begin is redone when the session is already past its first Begin
    or levelBeginFrom is 0; the session then becomes past its first Begin (SetFAfterFirstBT) and its level becomes
    levelBeginFrom + clevelsToBegin (VERBeginTransaction in a loop). Otherwise the record does nothing.
S24. ese/_log/logredo.cxx 7056-7066 (Refresh): nothing before the first Begin; otherwise the level is set to 1.
S25. ese/_log/logredo.cxx 7087-7150 (Commit, Commit0): before the first Begin only m_trxNewest is updated; otherwise the level is
    lowered to levelCommitTo (VERCommitTransaction); Commit0 at level 1 runs LGICleanupTransactionToLevel0.
S26. ese/_log/logredo.cxx 7161-7180 (Rollback): levelRollback is a count: "while ( level-- && ppib->Level() > 0 ) ErrVERRollback";
    cleanup to level 0 when the level reaches 0. Nothing before the first Begin.
S27. ese/_log/logredo.cxx 2806-2935 (ErrLGRICheckRedoCondition, ErrLGRIRedoCheck paths): a record of a session that is not past
    its first Begin is not redone (fUpdateCountersOnly). Inside a macro (pib.hxx 606-630, FMacroGoing(dbtime): any open macro of
    the session with the record's dbtime), the record is buffered (ErrLGIStoreLogRec) unless it is UndoInfo (36).
S28. ese/_log/logredo.cxx 2747-2785 (FLGRICheckRedoConditionForAttachedDb, FLGRICheckRedoConditionForDb): a record is redone for a
    database only when the database is attached and the record's lgpos is after DBFILEHDR le_lgposAttach. The header value is
    not read by this reader (assumption, see below).
S29. ese/_log/logredo.cxx 12987 onward (AttachDB) and 6098 onward (ErrLGRIRedoAttachDb, body partly read): the attach sets le_lgposAttach to the redo
    position of the record (pAttachInfo->le_lgposAttach = m_lgposRedo). No page content is changed.
S30. inc/logapi.hxx 662-680 (LRFLAGINSERT): cbKey @0x2C (LRNODE_ base 0x00-0x2B), cbData @0x2E, key then data from 0x30.
    ese/_log/logredo.cxx 3348-3391 (FlagInsert redo): a versioned record first records an operInsert version (ErrVERModify);
    redo requires the node to be deleted (ErrNDGet, assert FNDDeleted) and then runs ErrNDFlagInsert.
S31. inc/logapi.hxx ~805-830 (LRUNDO): cbBookmarkKey @0x2C, cbBookmarkData @0x2E, le_oper @0x30 (u16), level @0x32 (BYTE),
    bookmark (key then data) from 0x33; rceid is the LRNODE_ field @0x20. ese/ver.cxx 7076-7160 (VERRedoPhysicalUndo): the RCE is
    found by bookmark and by rceid, the oper and level are asserted, the inverse is applied only when fRedoNeeded, and the RCE is
    then nullified (VERINullifyUncommittedRCE). ese/_log/logredo.cxx 3267-3300 (Undo redo): session level must be above 0
    (assert); the record does nothing when the page is not behind the record.
S32. inc/btsplit.hxx 19-27 (MERGETYPE): None 0, EmptyPage 1, FullRight 2, PartialRight 3, EmptyTree 4, FullLeft 5,
    PartialLeft 6, PageMove 7, Max 8.
S33. inc/logapi.hxx 949-951 (merge flags): KeyChange 0x01, DeleteNode 0x02, EmptyPage 0x04.
S34. ese/bt.cxx 16266-16430 (BTIPerformOneMerge). Leaf (no child level): types other than EmptyPage move nodes (BTIMergeMoveNodes),
    delete flagged nodes (BTIMergeDeleteFlagDeletedNodes) and fix siblings unless the merge is partial. Parent level with
    fEmptyPage: no node change at that level (the page is freed; "Assert(fEmptyPage)" in the last else). Parent with fDeleteNode
    (not FullLeft key change): NDDelete at iLine (with the null-key fixup). Parent with fKeyChange (not FullLeft): key change at
    iLine (PartialLeft: iLine-1) to kdfParentSep. FullLeft with DeleteNode and KeyChange: the pointer takes the left page and node
    iLine-1 is deleted.
S35. ese/bt.cxx 16461-16475 (BTIChangeKeyOfPagePointer): the pointer node is deleted and reinserted with the new key and the same
    child pointer at the same position. Implemented as a key replacement with the pointer kept (ApplyMerge, keyOnly).
S36. ese/bt.cxx 17089-17215 (BTIMergeMoveNodes): right merges copy source [ilineMerge, clines) to the front of the right page;
    left merges copy [0, ilineMerge] to the end of the left page; flagged-deleted nodes are skipped unless a version is active.
    Later pass: partial merges (3, PartialRight; 6, PartialLeft) are implemented. The source-side removal (PartialRight removes
    iline >= ilineMerge; PartialLeft removes iline <= ilineMerge), the sibling dbtime rule (the non-destination sibling's dbtime
    advances without a pointer change; required by the Delete at (31,199,0x54B) in p32768/dirty3) and the parent key change at
    iLine (PartialRight) or iLine-1 (PartialLeft) were NOT logged with source line numbers. UNVERIFIED against source; their only
    check is the dirty3 replay (0 mismatches).
S37. ese/_log/logredo.cxx 2251-2275 (lrtypEmptyTree = 48): for each freed pgno, inside a macro ErrInsertPgnoFreed, otherwise
    ClearPgno in the redo map. No page content is changed. (First pass: classified as ignored.) Later pass: EmptyTree is
    IMPLEMENTED (ApplyEmptyTree): each listed page is emptied (NDEmptyPage) and the root's single node is deleted (NDSetEmptyTree),
    each under the dbtime rule. Source cited in LogRecordTable.cs: logredo.cxx 2943-3015 and 3785-3796, node.hxx 590; not re-read
    in the later pass, so the exact node-level rule is UNVERIFIED beyond the samples (EmptyTree occurs once in p4096/dirty3 and not at all in p32768/dirty3).
S38. ese/_log/logredo.cxx 7421-7500 (FreeFDP, 74): waits until no read transaction can see the FDP, purges FCBs
    (ErrLGRIPurgeFcbs) and sets m_trxNewest. No page write in these lines. Classified as ignored; the lines after 7500 were not read.
S39. ese/_log/logredo.cxx 11497 onward (ErrLGRIRedoExtentFreed; ExtentFreed 100, ExtentFreed2 101): free-page counters
    (LGAddFreePages) and RBS bookkeeping (RBS on only). Classified as ignored by design.
S40. ese/_log/logredo.cxx 13222-13290 (dispatch): ShrinkDB (78, 94, 99) and TrimDB (81) are dispatched to ErrLGRIRedoShrinkDB and
    ErrLGRIRedoTrimDB, not filtered (the AssertSz at 7694-7698 is the ErrLGRIRedoOperation path). They change the database extent:
    NOT implemented here.
S41. ese/_log/logredo.cxx 12575-12700 (Init, Init2, Term, Term2, RecoveryQuit, RecoveryQuit2, RecoveryQuitKeepAttachments):
    ErrLGRIEndAllSessions (2379) runs unless m_fAfterEndAllSessions is set (sessions rolled back in ascending procid; S20).
S42. inc/logapi.hxx 111-274 (lrtyp enum): values as in LogRecordTable.cs; value 47 is not in the enum.

Rules as now implemented (replace the section 2 rules named above):
- Begin, Commit, Rollback, Refresh: gated on the session's first Begin (S23-S26). Rollback counts levels (S26).
- Node operations, splits, merges and undo are redone only when the record's lgpos is after the attach position and the session
  is past its first Begin (S27, S28); the attach position is set by AttachDB (S29). Records of a second dbid are refused.
- Macro buffering: only records whose dbtime equals an open macro's dbtime are buffered (S27). The 19 existing samples give the
  same compared output as the previous all-buffer rule (0 mismatches). Macros are keyed by dbtime: MacroCommit applies, MacroAbort
  drops the macro with that dbtime (pib.hxx 606-630).
- Undo (39): matched by rceid, procid and level (S31). The inverse is applied when the page dbtime is behind the record;
  otherwise the entry is only removed. For an entry whose key was not recorded (page effect skipped, UndoInfo case), the key
  is taken from the Undo bookmark (kinds 29, 30, 32). Kinds 31, 33, 34 and 37, 93 with no recorded before image or delta still
  throw as unsupported.
- FlagInsert (30): S30. Undo kind 30 (insert-family inverse).
- Init, Init2, Term, Term2, RecoveryQuit, RecoveryQuit2, RecoveryQuitKeepAttachments: end all sessions and clear session state (S41).
- Merge (63): leaf types 1, 2, 5 with leaf flags 0x4; parent flags 0x2 (DeleteNode), 0x3 (type 5), 0x1 (KeyChange, types 1, 2),
  0x4 (EmptyPage parent, type 1) per S34-S35. Types 3, 4, 6, 7 and other flags: NOT implemented (EseUnsupportedLogRecordException).

Assumptions and gaps introduced or still open in this pass:
- The on-disk DBFILEHDR le_lgposAttach is not read; it is assumed to precede the checkpoint (true for every sample: the first
  attach in a dirty3 log is inside the redo range and follows the checkpoint).
- One database per replay: a record whose dbid differs from the first dbid seen is refused.
- PartialLeft (6) and PartialRight (3) merges: implemented (see S36 for the unverified source-side rules). Merge type 4 (EmptyTree
  as a merge type) and 7 (PageMove): refused.
- DetachDB (16), ReAttach (72), SignalAttachDb (97), SetDbVersion (92, ignored; dbid based), ShrinkDB (78, 94, 99), TrimDB (81),
  PageMove (65), RootPageMove (96), Scrub (64), PagePatchRequest (66), FragmentBegin and Fragment (76, 77), CommitCtx (69),
  PrepCommit and PrepRollback (54, 55), ExtRestore (45, 59), Backup (46) and Backup2 (60): NOT implemented or not read; refused.
- Ignored by design with the cited lines read only: CreateDB (14), RecoveryUndo (17, 51), FreeFDP (74),
  ExtentFreed (100, 101), MacroInfo (67, 73), ExtendDB (68), NOP (0, 71), Trace (22), JetOp (21), ForceWriteLog (57),
  ForceLogRollover (61), Checksum (42), Ignored9-19 (75, 82-91), ShutDownMark (23), FullBackup and IncBackup (19, 20),
  CreateDBFinish (79), SetDbVersion (92), UndoInfo (36).
## F. Replay review fix pass (2026-12-08; RESULTS.md section 10)

Supersedes the following statements of sections C.3, C.4 and C.5 above (the old text is kept for the audit trail):

- C.3 (space-tree content not reproduced): still true, now bounded. A page is Opaque only when a Create/Convert record clears it in this replay; a disk image that is already
  newer stays a real page. Opaque pages accept only space operations (dbtime only) and refuse tree operations, split, merge, undo, EmptyTree and FreeFDP. NewPage, CreateSE/ME,
  ConvertFDP2 and split destinations reset Opaque. The strict comparison (EseDump `strictcmp`, part of `regress`) checks the identity of opaque pages. Real redo of space trees is not
  implemented (needs SPIConvertUpdateOE/AE, SPIConvertCalcExtents, split buffer, CSPExtentNodeKDF formats).
- C.5 (untested paths): Merge type 6 and splitoper 2 and 3 are now covered by engine-written databases; Delta64 (93), FlagInsert (30) and FlagInsertAndReplaceData occur in the
  review_replay_* cases. Still untested: Merge type 3 (not produced by the engine in about 60 delete workloads), MacroAbort (13), BeginDT (53), dehydrated-only preimage, undo of
  unknown entries. Merge types 4 and 7 fail closed.
- C.4 (record formats): CreateSEFDP / CreateMEFDP / ConvertFDP2 set the root page flags (Root, Leaf, NewRecordFormat) and the SPACE_HEADER external header; the offsets are listed
  in logrecords.md (Corrections 2026-12-08).
- Dirty database with no checkpoint file is no longer refused when the log set is complete: replay starts at the lowest generation present (checkpoint at its first record), and is
  refused when that generation is above lGenMinRequired.

Open items (fail closed, no sample): FlagInsertAndReplaceData UndoInfo adoption (two rceids); Scrub (64); PageMove (65); RootPageMove (96); PrepCommit / PrepRollback (54, 55);
Merge types 4 and 7; log format 7.3704 (legacy records); more than one usable checkpoint file or more than one log set matching the database (refused); a database flushed past its
logs is detected (NoteSkipped) but no engine-written positive case exists; space-tree redo; migration of the legacy static EseStats counters and RedoEngine.AllowPartial.

## G. Real-database pass (2026-12-08; RESULTS.md section 11)

- G.1 record.md said an odd byte count cannot occur in code page 1200 text. Wrong: a real `DataStore.edb` has one and the engine
  returns it unchanged. Rule now: return raw bytes. Reader fixed.
- G.2 catalog.md listed JET_bitIndexKeyMost without the rule and the reader never reported it. Rule: set when cbKeyMost > 255
  (fcreate.cxx:9693-9696). Reader fixed. Reader-visible effect is the reported index flags only; key decoding does not use it.
