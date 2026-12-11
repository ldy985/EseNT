# ESE log FILE container (logfile area)


Scope: how a .log file becomes an ordered stream of raw log records (naming, header, segments,
LGPOS, record framing, end of valid data, recovery start). Record layouts and redo logic are out of
scope (record worker). Source: `N:\refs\esent\ref\ese-src\dev\ese\src` (Aug 2022, log 8.130.280).
Binary: esent.dll 10.0.26100 (9620), log 8.130.280. Verifier: `N:\refs\esent\verify\logfile_verify.py`
(output saved in `N:\refs\esent\verify\out\logfile_verify_output.txt`; esentutl dumps in `verify\out\esentutl\`).

Tags: **BIN-OK** = checked in the 10.0.26100 binary (IDA address given). **SAMPLE-OK** = verified on the
ground-truth logs by `logfile_verify.py`. Anything without a tag is source-only.

## 1. Summary

- A log is a sequence of generation files, each exactly 1 MiB in the samples: a 4096-byte header
  sector (csecHeader = 1) plus 255 segment sectors (csecLGFile = 256). cbSec = 4096 for all 8.x logs
  (`_logstream.hxx:24` LOG_SEGMENT_SIZE; `logstream.cxx:562`). **SAMPLE-OK** (148/148 files).
- Every sector after the header is a segment: a 40-byte LGSEGHDR (checksum, own LGPOS, start time,
  flags) followed by records. A record never crosses a sector except through LRFRAGMENTBEGIN (76) /
  LRFRAGMENT (77) continuation records. Fragments are common in practice (NewPage/Split2 carry page
  images). **SAMPLE-OK**.
- LGPOS (lGeneration, isec, ib): byte position inside the generation file = `isec*4096 + ib` (isec 0 is
  the header). Ordering = lexicographic on (lGeneration, isec, ib). **SAMPLE-OK** (ib is the physical offset
  inside the sector; see 6 for the esentutl display quirk).
- Segment checksum: the 10.0.26100 binary (and all samples) use a 64-bit ECC checksum with pgno = isec when
  fFlags bit 0x2000 is set; the public 2022 source describes a 32-bit XOR. Both must be supported. **BIN-OK, SAMPLE-OK**.
- Log body = the run of VALID sectors starting at isec csecHeader; the first sector that is empty (zero-filled or stale: an
  older log position) ends the data. A damaged sector is repaired from its shadow when the shadow is valid; otherwise it is an
  ERROR (`JET_errLogFileCorrupt`), never silently the end of the log (section 8). **SAMPLE-OK** (esentutl "Last Lgpos" = that
  sector, 148/148) and tested by mutation (review\ReplayLab `logtest`).
- A generation file is accepted only after header validation: checksum, geometry, filetype, log version 8.4000 with update major
  <= 130, and a signLog equal to the database's (section 3.0). The chain between generations (tmPrevGen, checksumPrevLogAllSegments)
  and the abrupt-end rule are checked when generations are read in order (section 9).
- Recovery starts at the checkpoint's lgposCheckpoint (or, with no usable checkpoint, at the lowest generation present) and walks
  generations upward; the database header's lGenMinRequired/lGenMaxRequired define which generations must exist (section 9).

## 2. Log file names and generation order

| Name (base `tst`) | Meaning | Evidence |
|---|---|---|
| `tst.log` (or `.jtx`) | current generation file; gen is in the header, not the name | `daeconst.hxx:14-15`; `logstream.cxx:841` |
| `tst<gen>.log` | archived generation, gen in hex, uppercase, 5 digits (8 digits when gen > 0xFFFFF) | `logstream.cxx:774-822` (LGSzLogIdAppend); digits `0-9A-F` |
| `tsttmp.log` | temp log (`eCurrentTmpLog`); all zero bytes in samples | `logstream.cxx:303` (wszLogTmp "tmp") |
| `tstres<gen5>.jrs` | reserve (spare) log, always 5 hex digits; all zero bytes in samples | `logstream.cxx:307-309`; `daeconst.hxx:16` |
| `tst<gen>.jsl` | shadow / secondary log (log shipping) | `daeconst.hxx:19` |

- Generation order: sort by the header's lGeneration, never by name. Names are a locator only.
- Files a reader needs: the current log plus every archived `tst<gen>.log` from the first required
  generation upward. `.jrs`, `tsttmp.log` and `.jsl` are not part of the redo sequence.
- Missing-generation rule (source `logredo.cxx:4235-4330`): when the next generation file is absent and
  no higher generation exists, it is the end of the log; if higher generations exist, it is a gap
  (JET_errMissingLogFile). Note the header is authoritative for the generation. For redo, a generation <= the database
  header's lGenMaxRequired that is missing is `JET_errRequiredLogFilesMissing`; the reader's message also names files that carry that
  generation but belong to another log set (different signLog) or have an unusable header.
- Candidate files: `<base>*.log` where the name ends in nothing or in 5 (or more) hex digits (reader regex
  `^<base>([0-9A-Fa-f]{5})?\.log$`). Any such file with a valid header and the database's signLog is a generation; a file of another
  log set is ignored (it is never mixed into the stream); two files with the same generation in one set are an error.
- Sample census: 148 log files (8 sets: p4096/p8192/p16384/p32768 x clean/dirty), generations 1..20;
  plus 24 zero-filled non-log files (`tstres00001.jrs`, `tstres00002.jrs`, `tsttmp.log` in each set).
  esentutl /ml on `tsttmp.log` gives -501 (JET_errLogFileCorrupt): an all-zero file is not a log. **SAMPLE-OK**.

## 3. LGFILEHDR (generation file header, 4096 bytes)

Source: `inc\log.hxx:143-231` (LGFILEHDR_FIXED, LGFILEHDR), `daedef.hxx:2209` (LOGTIME), `daedef.hxx:2298`
(SIGNATURE), `daedef.hxx:3835` (DBMS_PARAM), `daedef.hxx:874-905` (LE_LGPOS, LGPOS).
cbLogFileHeader = 4096 (`log.hxx:130`), cbAttach = 2048 (`log.hxx:132`). Sizes below are the struct
sizes; the C_ASSERTs at `log.hxx:199` (le_filetype at 667) and `log.hxx:231` (rgbAttach at 671) confirm
the offsets. Sample values (tst00001.log, p4096): csecHeader 1, csecLGFile 256, cbSec 4096,
cbPageSize 4096 (8192/16384/32768 in the other sets, matching the database page size), ulMajor 8,
ulMinor 4000, ulUpdateMajor 130, ulUpdateMinor 280, fLGFlags 0, filetype 3, checkpoint (ib 0, isec 1, gen 1),
checksumPrevLogAllSegments 0 (first generation).

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x000 | 4 | ULONG | ulChecksum | legacy 32-bit checksum of the 4096 bytes (section 4.1) | log.hxx:145; BIN-OK `ErrLGIReadFileHeader @0x1800C122C` (reads 0x1000 bytes at file offset 0, checksum compare, -501 on mismatch); SAMPLE-OK 148/148 |
| 0x004 | 4 | LONG | lGeneration | this file's generation | log.hxx:146; SAMPLE-OK (matches file name) |
| 0x008 | 2 | USHORT | cbSec | sector size, must be 4096 for 8.x | log.hxx:149; `logstream.cxx:562` |
| 0x00A | 2 | USHORT | csecHeader | header size in sectors (1) | log.hxx:150; SAMPLE-OK |
| 0x00C | 2 | USHORT | csecLGFile | sectors per file (256); file size must be csecLGFile*cbSec | log.hxx:151; `logstream.cxx:571-575`; SAMPLE-OK |
| 0x00E | 2 | USHORT | cbPageSize | database page size (0 = 4096) | log.hxx:152; SAMPLE-OK (4096..32768) |
| 0x010 | 8 | LOGTIME | tmCreate | creation time of this file | log.hxx:156; daedef.hxx:2209 |
| 0x018 | 8 | LOGTIME | tmPrevGen | tmCreate of generation-1 (zero in the first generation) | log.hxx:157; SAMPLE-OK: equals previous file's tmCreate in 140/140 links |
| 0x020 | 4 | ULONG | ulMajor | log format major (8) | log.hxx:160 |
| 0x024 | 4 | ULONG | ulMinor | log format minor (4000) | log.hxx:161 |
| 0x028 | 4 | ULONG | ulUpdateMajor | update major (130) | log.hxx:162 |
| 0x02C | 28 | SIGNATURE | signLog | le_ulRandom (4), logtimeCreate (8), szComputerName[16] | log.hxx:170; daedef.hxx:2298-2302 |
| 0x048 | 567 | DBMS_PARAM | dbms_param | szSystemPathDebugOnly[261], szLogFilePathDebugOnly[261], fDBMSPARAMFlags (1), 7 x ULONG, rgbReserved[16] | log.hxx:174; daedef.hxx:3835-3847 |
| 0x27F | 1 | BYTE | fLGFlags | 0x01 fLGReservedLog, 0x02 fLGCircularLoggingCurrent, 0x04 fLGCircularLoggingHistory | log.hxx:118-121, 177 |
| 0x280 | 8 | LE_LGPOS | le_lgposCheckpoint | checkpoint when the file was created (ib, isec, lGen) | log.hxx:178; header field read by the verifier; value not cross-checked against esentutl |
| 0x288 | 4 | ULONG | ulUpdateMinor | update minor (280) | log.hxx:179 |
| 0x28C | 1 | BYTE | bDiskSecSizeMismatch | diagnostic | log.hxx:183 |
| 0x28D | 8 | XECHECKSUM | checksumPrevLogAllSegments | accumulated segment checksum of generation-1 | log.hxx:185; SAMPLE-OK: equals esentutl "prev gen accumulated" in 140/140 links |
| 0x295 | 4 | JET_ENGINEFORMATVERSION | le_efvEngineCurrentDiagnostic | engine that wrote the file (diagnostic; 0x2594 = 9620) | log.hxx:186 |
| 0x299 | 2 | BYTE[2] | rgbReserved | zero | log.hxx:189 |
| 0x29B | 4 | ULONG | le_filetype | must be JET_filetypeLog = 3 (Checkpoint = 4) | log.hxx:194; `published\inc\jethdr.w:5432`; SAMPLE-OK |
| 0x29F | 2048 | BYTE[] | rgbAttach | ATTACHINFO list at the time of the file | log.hxx:205 |
| 0xA9F | rest | BYTE[] | padding | zero, file header sector is 4096 bytes | log.hxx:208 |

Version rule: `LgvFromLgfilehdr` (log.hxx:212) = (ulMajor, ulUpdateMajor, ulUpdateMinor). esentutl prints
8.4000.130.280 = (ulMajor 8, ulMinor 4000, ulUpdateMajor 130, ulUpdateMinor 280).
Acceptance (`ErrLGICheckVersionCompatibility`, `log.cxx 1019-1070`; reader `LogStream.ReadHeader`): ulMajor = 8, ulMinor = 4000 and
ulUpdateMajor <= 130 (the last row of the engine's version table is { 8, 130, 280 }; a lower update major is accepted). Major 7 with minor 3704 (Exchange
2000/2003 era) is accepted by the engine through a separate legacy record format (`ENABLE_LOG_V7_RECOVERY_COMPAT`, `logread_legacy.cxx`) that the reader does not
implement: it refuses such a generation with a precise message when it is read. Every other combination is `JET_errBadLogVersion`.
Geometry: csecLGFile (0x0C) is taken from the header (at least 4), not assumed to be 256; the file size should equal csecLGFile * 4096 (a different size marks an
abrupt end, section 9).

### 3.0 Header validation, signLog and the attach list

A header is usable when all of the following hold (the reader checks them in this order): file length >= 4096; checksum (3.1); u16 at 8 = 4096, u16 at 10 = 1, csec >= 4; u32 at 0x29B = 3; version (above).
Its generation is the i32 at 4. A file that fails is "unusable" and is only named in error hints. A usable header whose signLog (0x2C, 28 bytes) differs from the database header's signLog (dbheader.md, 0x6C) belongs to another log set: the engine refuses it with
`JET_errBadLogSignature` when it reads it; the reader skips it so that a directory holding several log sets still works, and refuses the dirty database only when the needed generation exists solely in another set.
The checkpoint file carries its own signLog (0x14, 28 bytes; `JET_errBadCheckpointSignature` on mismatch), compared the same way.
rgbAttach (0x29F): entries of 64 bytes + cbNames: dbid u8 @0, cbNames u16 @2, lgposAttach @20 (ib u16, isec u16, gen i32), signDb @36 (28 bytes). Entries end at a zero dbid or after 2048 bytes. It tells which dbid is which database (redo.md 2.7).

### 3.1 Header checksum and shadow

- Checksum: legacy 32-bit form (4.1) over the 4096 bytes, stored in the first 4 bytes (`logstream.cxx:2281`:
  `SetPageChecksum(plgfilehdr, sizeof(LGFILEHDR), logfileHeader, 0)`). BIN-OK: the binary calls
  ComputePageChecksum with pagetype 31 (not 19), so the legacy branch is taken. SAMPLE-OK 148/148.
- No shadow copy of the header: written once at file creation (`logstream.cxx:2253`). A bad header makes the
  file unusable (JET_errLogFileCorrupt).

## 4. Checksums

### 4.1 Legacy 32-bit checksum (ChecksumOldFormat)

Source `checksum\checksum.cxx:165-232` (all variants agree; `ChecksumOldFormat64Bit` folds the same XOR).

```
x = 0x89ABCDEF
for dword index i = 1 .. N-1        // dword 0 holds the checksum and is excluded
    x ^= d[i]
checksum32 = x
```

Used for the header (3.1) and for legacy-form segments (4.3). SAMPLE-OK (header 148/148; legacy form not present in samples).

### 4.2 Segment checksum = 64-bit ECC (ChecksumNewFormat, pgno = isec, fHeaderBlock = TRUE)

Source `checksum\checksum_amd64.cxx:612-790` (ChecksumNewFormatSlowly) and `checksum_amd64.cxx:349`
(MakeChecksumFromECCXORAndPgno). BIN-OK: `SetPageChecksum @0x180067614` (for pagetype 19 it sets
byte 37 |= 0x20, then writes the 64-bit value at offset 0) and `ComputePageChecksum @0x180067E00`
(pagetype 19 -> ECC branch when byte 37 & 0x20; ChecksumNewFormat for cb blocks, pgno = isec).

Reference implementation: `verify\logfile_verify.py: ecc_new_format()`. It reproduces every stored segment
checksum in the samples (36,627 of 36,627 VALID sectors, 0 mismatches against esentutl /v printed values).

```
ecc_new_format(sector[4096], pgno = isec):       // fHeaderBlock = TRUE: dwords 0 and 1 are treated as 0
  d[0..1023] = dwords; p = p0 = p1 = p2 = p3 = 0; idxp = 0xFF800000
  for i = 0; i < 1024; i += 8:
      p0^=d[i+0]; p1^=d[i+1]; p2^=d[i+2]; p3^=d[i+3]     (d[0], d[1] taken as 0 in the first pass)
      p ^= idxp & parity(d[i+0]^d[i+1]^d[i+2]^d[i+3]); idxp = (idxp + 0xFF800080) mod 2^32
      p0^=d[i+4]; p1^=d[i+5]; p2^=d[i+6]; p3^=d[i+7]
      p ^= idxp & parity(d[i+4]^d[i+5]^d[i+6]^d[i+7]); idxp = (idxp + 0xFF800080) mod 2^32
  p |= 0x00400000 & parity(p0^p1);  p |= 0x00000040 & parity(p2^p3)
  r0 = p0^p2;  r1 = p1^p3
  p |= 0x00200000 & parity(r0);     p |= 0x00000020 & parity(r1)
  r2 = r0^r1                                        // XOR of the data dwords
  r = 0; idxr = 0xFFFF0000
  for bit in 1,2,4,...,2^31:  if (r2 & bit): r ^= idxr;  idxr = (idxr + 0xFFFF0001) mod 2^32
  mask = (4096 << 19) - 1 = 0x7FFFFFFF
  ecc  = (p & 0xFFE0FFE0 & mask) | (r & 0x001F001F)
  checksum64 = (ecc << 32) | (r2 ^ pgno)
  parity(x) = 0xFFFFFFFF if popcount(x) is odd else 0
```

Sample check: every VALID segment in the samples (36,627 sectors) matches the algorithm (the verifier compares all 64 bits).
The reader compares all 64 bits. (The engine's ECC can also correct a single flipped bit: `TryFixPage`
in `checksumu.cxx`; not used by the samples and optional for a read-only reader.)

### 4.3 Which form a sector uses

Byte 37 of the sector (bit 0x20 = fFlags bit 0x2000 of LGSEGHDR.fFlags, offset 36):
- set: ECC 64-bit form (4.2). All 254 non-zero segments of each sample file have it. **BIN-OK, SAMPLE-OK**.
- clear: legacy form `checksum64 = (pgno << 32) | ChecksumOldFormat(sector)`. BIN-OK: the binary's
  ComputePageChecksum returns `((uint64)a5 << 32) | ChecksumOldFormat(...)` for non-flagged pages.
  Not present in samples; reader should still accept it (low 32 bits compared, high 32 bits = isec).
- Difference from the public source: `checksumu.cxx:155-159` (FPageHasLongChecksum = databasePage only)
  implies the 32-bit form for logs; the 10.0.26100 binary uses the ECC form for logfilePage (pagetype 19).
  The samples follow the binary. Write the reader for the binary's behaviour.

### 4.4 Accumulated segment checksum

`LOG_STREAM::AccumulateSectorChecksum` (`_logstream.hxx:758-785`): running XOR of the 64-bit segment
checksums of the valid sectors of the generation (a rewritten last sector replaces its earlier term). It is
the value esentutl prints as "Accumulated segment checksum", and the next generation stores it in
checksumPrevLogAllSegments (0x28D). **SAMPLE-OK**: 148/148 files match esentutl; 140/140 chain links match.

## 5. Segments (the record stream)

Source: `_logstream.hxx:12-24` (LGSEGHDR), `logwrite.cxx:985-1070` (record placement),
`logwrite.cxx:2490-2520, 2800-2890` (segment write, shadow), `logread.cxx:1270-1760` (end-of-log scan),
`logread.cxx:2132-2330` (record iteration).

| Offset | Size | Type | Name | Meaning | Evidence |
|---|---|---|---|---|---|
| 0x00 | 8 | XECHECKSUM | checksum | segment checksum (4.2 / 4.3) | _logstream.hxx:14; BIN-OK SetPageChecksum @0x180067614; SAMPLE-OK |
| 0x08 | 8 | LE_LGPOS | le_lgposSegment | (ib 0, isec, lGeneration) of this sector | _logstream.hxx:16; logwrite.cxx:2813-2816; SAMPLE-OK |
| 0x10 | 8 | LOGTIME | logtimeSegmentStart | time the sector's first record was placed | _logstream.hxx:17; logwrite.cxx:1003 |
| 0x18 | 12 | BYTE[12] | rgbReserved | zero | _logstream.hxx:18 |
| 0x24 | 4 | ULONG | fFlags | bit 0x2000 = ECC checksum form (byte 37 bit 0x20); others zero in samples | _logstream.hxx:19; BIN-OK SetPageChecksum; SAMPLE-OK |
| 0x28 | - | records | - | first record at offset 40 (sizeof LGSEGHDR) | logread.cxx:1690, 2195; SAMPLE-OK |

Record placement (writer, `logwrite.cxx:985-1070`):
- The record goes in the current sector if it fits. If fewer than LOG_MIN_FRAGMENT_SIZE (32) bytes remain
  and it does not fit, the rest of the sector is filled with 0x00 (lrtypNOP) and the record starts at offset
  40 of the next sector. **SAMPLE-OK** (e.g. p4096 tst00001: 26 bytes NOP-filled at 4070..4095).
- Otherwise a record larger than the remaining space is split: LRFRAGMENTBEGIN (76) =
  `[76][le_cbTotalLRSize u32][le_cbFragmentSize u16][data]` at the end of the sector; each continuation
  sector starts at offset 40 with LRFRAGMENT (77) = `[77][le_cbFragmentSize u16][data]`. Total data =
  le_cbTotalLRSize; its first byte is the logical record's lrtyp. **SAMPLE-OK** (continuations common;
  reassembled records match esentutl's record count and names).
- Terminal records (lrtypTerm, lrtypTerm2, lrtypRecoveryQuit*) are never fragmented: `logread.cxx:1686`.

Shadow sector (partial last sector of a flush), `logwrite.cxx:2822-2890`: a partially filled sector is
written at isec and copied to isec+1 (same LGSEGHDR, lgposSegment.isec = isec). The next flush rewrites both.
The last sector of the file is reserved for this (`logwrite.cxx:1334, 2836`). Shadow recovery is in
`logread.cxx:1582-1600`. No ground-truth sample needed a shadow to recover (every BAD sector was the end of the log, see 8); the
reader implements it and it is tested on engine-written logs by damaging a sector whose shadow is valid (repaired, same result) and one
whose shadow is not (error), see 8 and review\ReplayLab `logtest`.

## 6. LGPOS

Source: `daedef.hxx:874-955` (LE_LGPOS, LGPOS; field order ib, isec, lGeneration so the QWORD orders),
`daedef.hxx:908-924` (SetByIbOffset / IbOffset).

| Field | Size | Meaning |
|---|---|---|
| ib | 2 | byte offset inside the 4096-byte sector (physical; records start at >= 40) |
| isec | 2 | sector index in the generation file (0 = header; log data isec >= csecHeader) |
| lGeneration | 4 | generation number (signed LONG) |

- Byte offset inside the generation file: `off = isec * cbSec + ib` (IbOffset, `daedef.hxx:919-924`, cSec =
  csecLGFile, cbSec = 4096). Absolute stream position: `lGeneration * csecLGFile * cbSec + off`.
- Ordering: compare (lGeneration, isec, ib) lexicographically; the QWORD `ib | isec<<16 | gen<<32` orders the same way
  (`daedef.hxx:882-901`). lgposMin = (0,0,0).
- **SAMPLE-OK**: esentutl /v LGPOS values equal the physical offsets (offset = isec*4096 + ib, with the ib-0
  display quirk below). Checked on the segment-header-to-record mapping for every record in the 148 files
  (the record walk reaches every esentutl LGPOS, 0 differences); the verifier does not print individual byte values.
- **Display quirk (esentutl)**: a record that starts at offset 40 is printed with ib 0
  (`logread.cxx:1702-1703` does the same in the quit scan), and a record that follows a NOP tail (zero-filled
  bytes at the end of the previous sector) is printed at the NOP start in the previous sector, e.g.
  `(2, 0xFE6)` for the first record of sector 3. The physical position is (next sector, 40). A reader must
  use physical positions; this is an esentutl display convention, not the file format.

## 7. Record framing

- Every record starts with a 1-byte LRTYP (`logapi.hxx:94-102`; `LR` class `logapi.hxx:284-296`). lrtypMax = 102
  (`logapi.hxx:272`; BIN-OK: CbLGSizeOfRec @0x180006420 returns 0 for lrtyp >= 0x66).
- Size function: `CbLGSizeOfRec` (`logread.cxx:3192-3400`; BIN-OK `@0x180006420`, 454 bytes):
  1. fixed size from the table `mplrtyplrd` (source `logread.cxx:3057`; binary WORD table at `0x1803C87F0`,
     102 entries, size = word & 0x7FFF; BIN-OK table read from the IDA bytes table);
  2. if the entry is 0, the variable-size switch applies (for example lrtypInsert, lrtypReplace, lrtypNewPage,
     lrtypSplit2, lrtypUndoInfo, lrtypMacroInfo2, lrtypNOP2 = `sizeof(LRIGNORED) + le_cb`, FragmentBegin = 7 + le_cbFragmentSize,
     Fragment = 3 + le_cbFragmentSize). BIN-OK for the first special cases (lrtyp 29 uses fields at +22,+23,+24 plus 50; lrtyp 36 uses +22,+23,+27 plus 56).
     The per-type layouts belong to the record worker.
- Fixed sizes used by the samples (name from `SzLrtyp`, `ese\logapi.cxx`): 0 NOP 1; 2 Term 18; 3 MS 9; 4 Fill 1;
  5 Begin 4; 6 Commit 4; 7 Rollback 4; 8 Begin0 8; 9 Commit0 8; 18 RecoveryQuit 18; 21 (FDebug) 4; 23 1;
  24 56; 25 48; 26 60; 32 44; 35 44; 42 22; **49 Init2 576** (the record every new log starts with: sample
  Init2 at offset 40 spans 40..615, CreateDB at 616); 50 Term2 26; 51 9; 52 26; 53 8; 57 3; 58 68; 66 46;
  78 ShrinkDB 10; 79 CreateDBFinish 4; 80 RecoveryQuitKeepAttachments 26; 81 DBTrim 10; 92 SetDbVersion 14;
  94 ShrinkDB2 10; 95 NewPage 20; 96 PageMoveR 16; 97 SigAttachDB 2; 98 ScanCheck2 27; 99 ShrinkDB3 18;
  100 ExtentFreed 11; 101 ExtentFreed2 19. Lrtyp 1 (Init, legacy) has table size 568, but this build writes
  lrtypInit2 (49) = 576 (the table value is the one the binary uses for lrtyp 1; the samples only contain 49).
  Types that have table entry 0 (variable size) include Insert, Replace, Split2, UndoInfo, NOP2 (71) and the
  fragment types 76/77; their lengths come from the per-type switch in CbLGSizeOfRec, which the verifier does
  not reimplement (it uses esentutl boundaries for them).
  Names: `verify\logfile_verify.py: load_name_map()` parses `SzLrtyp` at run time.
- NOP fill: 0x00 bytes to the end of a sector (see section 5). Lrtyp 0 is never a record.
- lrtypNOP2 (71) is a real padding record with its own length (le32 at +1 after the 5-byte header, section 7).
- End of records in a sector: the first zero byte (NOP fill) or the end of the sector.

## 8. Valid data in a generation: the sector scan (end of log, shadow, torn tail, corruption)

Reader rule (`logread.cxx:1270-1760`, ErrLGCheckReadLastLogRecordFF; reader `LogStream.ReadGeneration`). Classify each sector isec = csecHeader .. csec-1 in order:
- ZERO: all 4096 bytes zero.
- VALID: stored checksum (4.2 or 4.3 form, chosen by byte 37) equals the recomputed one AND lgposSegment == (gen, isec, 0).
- STALE: checksum ok but lgposSegment carries an older position (data of an earlier lifetime of the file slot).
- BAD: anything else (checksum mismatch, or a position that is not older).
Rules:
1. ZERO and STALE sectors are EMPTY. The first empty sector ends the data of the generation. This is the normal end of the current log.
2. VALID sectors are read.
3. A BAD sector whose next sector (isec+1, the shadow, 5) is VALID for position isec is REPAIRED: the shadow's content is used as sector isec.
4. A BAD sector with no valid shadow is `JET_errLogFileCorrupt`. It is NOT treated as the end of the log, whether it lies in the middle of the generation or is the last sector written: only an empty sector ends the data.
5. After the first empty sector, a BAD sector, or a VALID/other sector that carries a LATER log position than the generation being read, is `JET_errLogFileCorrupt` (garbage after the tail).
6. The generation's size: a file shorter than csec * 4096, or one whose data ends before the declared end, is simply a short current log when it is the LAST generation read; when another generation follows it is an abrupt end (9).
Records are walked from offset 40 of each good sector with section 7; the last valid record ends at the first zero byte or at the end of the sector. An open fragment at the end (LRFRAGMENTBEGIN whose continuation is missing) is an incomplete record and is dropped.
The accumulated segment checksum (4.4) is computed over the sectors actually read (a repaired sector counts with the shadow's checksum for its own position).

**SAMPLE-OK** (all 148 original log files): the first non-VALID sector equals esentutl's "Last Lgpos" sector (with ib 0) in 148/148 files; BAD sectors (9 in total across the samples) were always the first non-VALID sector at the end of the valid run, which the verifier reports as the end;
rules 3-5 were therefore not exercised by those samples. p16384 dirty tst.log: VALID 226, ZERO 29, no BAD, an open fragment at the end (dropped). The dirty-shutdown logs end the same way as the clean ones; the "dirty" state is in the database header.
**Tested by mutation** (review\ReplayLab `logtest`, 27 cases on 3 engine-written dirty sets; all pass): bit flip in a middle sector with no shadow (error); last valid sector damaged with a valid shadow (repaired, identical replay) and with an invalid shadow (error); last valid sector and its shadow both damaged (error);
garbage after the empty tail (error); a sector with a later position (error); a stale valid sector of an older lifetime after the tail (ignored); last generation shortened (replays what is there); middle generation truncated (abrupt end, error).
Caveat on rule 4: for the very last sector of the current log the engine's own tolerance after a real torn write was not observed (a kill leaves whole sectors); the strict rule is the safe one.

## 9. Recovery start: which generations and which LGPOS

Source: `logredo.cxx:14080-14120` (redo starts at pcheckpoint->checkpoint.le_lgposCheckpoint); `logredo.cxx:4235-4330` (next-generation open and gap rules); `logredo.cxx:4417-4465` (chain); `logredo.cxx:13614-13650` (ErrLGCheckDatabaseGens: lGenMaxRequired and lGenMaxCommitted must be <= the last generation found,
else JET_errRequiredLogFilesMissing / JET_errCommittedLogFilesMissing); `log.cxx:2440-2452` (initial checkpoint: lGen = lgenInitial, isec = csecHeader, ib 0); `logredo.cxx:15170-15215` (LGFakeCheckpointToLogFile).

Rule for a reader (all implemented in `RedoEngine.Run` and `LogStream.ReadFrom`; tests: `logtest`):
1. Checkpoint election: the `*.chk` files whose signLog equals the database header's signLog (dbheader.md, 0x6C) and that have a valid copy (copy 1 at 0, copy 2 at 4096; checksum and filetype 4). Exactly one: start position = its lgposCheckpoint. More than one: refuse (cannot tell the set). None: start at (lowest generation present, isec 1, ib 0), using the single
   log set whose files carry the database's signLog; refuse when that lowest generation is above the database header's lGenMinRequired (JET_errRequiredLogFilesMissing).
2. The database header's lGenMaxRequired bounds which generations must exist: a missing generation <= lGenMaxRequired is an error; the first missing one above it ends the replay. (lGenMaxCommitted must be covered by the engine; the reader checks only lGenMaxRequired.)
3. Open generations upward from the start generation; each must have a usable header (3.0) and, when it is not the first read, chain to its predecessor: tmPrevGen (0x18, first 6 bytes) equals the predecessor's tmCreate (0x10, first 6 bytes), else `JET_errInvalidLogSequence`; and, when ulUpdateMinor (0x288) >= 13,
   checksumPrevLogAllSegments (0x28D, u64) equals the accumulated segment checksum (4.4) of the predecessor, else `JET_errLogSequenceChecksumMismatch`.
4. Abrupt end (`logredo.cxx:4345, 4530`): a predecessor whose file size is not csec * 4096 and that is followed by another generation is `JET_errRedoAbruptEnded`. The last generation is the current log; its body (section 8) bounds the replay; records after the last valid record are not replayed.
5. Records with LGPOS < the start position are skipped (the engine positions at le_lgposRedo, `logread.cxx:1958-1980`).
6. Each generation's attach list (3.0) is read when the generation is opened; it supplies the dbid to database mapping (redo.md 2.7).

## 10. C# notes

```csharp
// LOGTIME (8 bytes): sec, min, hour, day, month, year-1900, byte6 (bit0 UTC, bits1-7 ms low), byte7 (bits1-3 ms high)
[StructLayout(LayoutKind.Sequential, Pack = 1)]
struct LogTime { public byte Sec, Min, Hour, Day, Month, YearMinus1900, B6, B7; }
// ms = (B6 >> 1) | (((B7 >> 1) & 7) << 7)

// LE_LGPOS (8 bytes): ib u16, isec u16, lGen i32; ordering = (lGen, isec, ib)
readonly record struct LgPos(int Gen, ushort Isec, ushort Ib) : IComparable<LgPos> {
    public long FileOffset(int cbSec) => (long)Isec * cbSec + Ib;
    public int CompareTo(LgPos o) => (Gen, Isec, Ib).CompareTo((o.Gen, o.Isec, o.Ib));
}

// Header checksum (legacy 32-bit), header is 4096 bytes
static uint LegacyChecksum32(ReadOnlySpan<byte> s) {
    uint x = 0x89ABCDEF;
    for (int i = 4; i < s.Length; i += 4) x ^= BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(i));
    return x;
}
// Segment: byte 37 & 0x20 -> ECC 64-bit (section 4.2, pgno = isec); else (isec << 32) | LegacyChecksum32(sector)
```

## 11. Reader-relevant vs ignorable

Relevant: header 0x00-0x0F (checksum, gen, cbSec, csec), 0x10-0x1F (times), 0x20-0x2B (version), 0x280 (checkpoint
LGPOS), 0x28D (checksum chain), 0x29B (filetype); the 40-byte segment header (checksum, lgpos, fFlags); record framing
including fragments; LGPOS order.

Also relevant for replay: signLog (0x2C; log-set matching, 3.0), the version fields (3.0), rgbAttach (dbid to database mapping, 3.0), tmCreate and tmPrevGen (0x10, 0x18; chain, 9).

Ignorable for a read-only reader: dbms_param, fLGFlags circular logging, logtimeSegmentStart, bDiskSecSizeMismatch, efv diagnostic,
the ECC single-bit correction, `.jrs` reserve logs, `tsttmp.log`, `.jsl` shadow logs, and the `res` naming.

## 12. Verification results (this run)

Command: `python -I N:\refs\esent\verify\logfile_verify.py` (about 2 minutes). Output: `verify\out\logfile_verify_output.txt`.

| Check | Result |
|---|---|
| Log files parsed | 148 (8 sets x 16-20 generations, clean and dirty) |
| Non-log files (all zero) | 24 (`tstres00001.jrs`, `tstres00002.jrs`, `tsttmp.log` per set); not logs |
| Header checksum (legacy 32-bit) | 148/148 OK |
| Header geometry (cbSec 4096, csecHeader 1, csecLGFile 256, file size = csecLGFile*cbSec, cbPageSize per set) | 148/148 OK |
| Generation names vs header gen | 148/148 OK |
| Generation chain (tmPrevGen = prev tmCreate; checksumPrev = prev accumulated) | 140/140 links OK (first generation of each set has none) |
| Segment checksums (64-bit ECC recomputed) vs stored | 36,627 VALID sectors; all equal; all equal to esentutl /v values (0 mismatches) |
| Accumulated segment checksum vs esentutl | 148/148 equal |
| Last Lgpos vs first non-VALID sector | 148/148 equal |
| Records walked (framing + fixed table + fragments) vs esentutl /v | 723,411 vs 723,411; per-name counts identical in all 148 files |
| Every esentutl record start reached by the walk, lrtyp byte matches its name | 148/148 (0 mismatches) |
| Final suite (2026-12-08) | the sector scan, shadow repair, chain, version, signLog, abrupt end and checkpoint rules of sections 3.0, 8 and 9 are exercised by reviewReplayLab `logtest` (27 cases x 3 engine-written sets, all pass) and the log fuzz (600 mutations: 0 hangs, 0 non-Ese exceptions); see readerRESULTS.md "Current status" |
| Errors | only the 24 non-log files (header all zero), and 1 open-fragment note at the torn end of p16384 dirty tst.log |

Caveats: (a) variable-size record lengths are taken from esentutl boundaries, not from a re-implemented
CbLGSizeOfRec switch; the walk therefore proves the segment/sector/fragment layer and the fixed-size table, not
the variable formulas. (b) The legacy 32-bit segment form and shadow sectors do not occur in these samples.
(c) No 7.x (LRCHECKSUM) logs were available.

## 13. Open questions

- Variable-size record length formulas (CbLGSizeOfRec switch) are not reimplemented; the record worker supplies them.
- Whether every 8.x log written by 9620 uses the ECC form (fFlags 0x2000). The samples are all 9620 logs; a log written
  by an older 8.x engine would test the legacy form (4.3); not available.
- The exact esentutl display rule for records after NOP tails (section 6) is inferred from the samples; it is consistent
  across 148 files but was not traced in source.
- Checkpoint file (tst.chk / .jcp) content beyond lgposCheckpoint: dbheader worker.
- Legacy 7.x logs (major 7, minor 3704; LRCHECKSUM framing, `logread_legacy.cxx`, `ENABLE_LOG_V7_RECOVERY_COMPAT`): the engine reads them; this reader refuses them with a precise message (3.0). A driver for Exchange 2000/2003-era databases must implement that format.
- ErrLGCheckReadLastLogRecordFF and the record iterator were read in source, not decompiled in the binary.

## 14. Functions analysed

| Address / source | Name | Role |
|---|---|---|
| 0x1800C122C | ErrLGIReadFileHeader | 4096-byte header read at offset 0 and legacy checksum compare (BIN-OK) |
| 0x1800BFF00 | LOG_STREAM::ErrLGReadFileHdr | header read + cbSec / csec / size / page-size checks (source `logstream.cxx:525`) |
| 0x180006420 | CbLGSizeOfRec | record length: lrtypMax 102, fixed-size table word_1803C87F0, variable switch (BIN-OK) |
| 0x180067614 | SetPageChecksum | pagetype 19: sets byte 37 |= 0x20 and writes the 64-bit ECC (BIN-OK) |
| 0x180067E00 | ComputePageChecksum | pagetype 19 + flag -> ECC branch; otherwise (pgno << 32) | legacy (BIN-OK) |
| 0x180068260 | ChecksumNewFormat | ECC dispatcher (implementation in `checksum_amd64.cxx`; reference implemented in verifier) |
| `logread.cxx:1270` | LOG_READ_BUFFER::ErrLGCheckReadLastLogRecordFF | end-of-log scan, shadow (source only; binary 0x180005090) |
| `logread.cxx:1927` | ErrLGLocateFirstRedoLogRecFF | redo start positioning (source only) |
| `logredo.cxx:13614` | LOG::ErrLGCheckDatabaseGens | required-generation check (source only) |
| `logstream.cxx:774` | LGFileHelper::LGSzLogIdAppend | generation digits in file names (source only) |

No IDA types were created or modified.

## 15. Change log

- 2026-12-08 (replay review fix pass): body synced to the final reader. Header validation (version, signLog, geometry from the header, attach list) added as 3.0; sector scan rewritten with the engine's empty/repair/corrupt rules (section 8: a damaged sector is an error unless its shadow is valid; only an empty sector ends the data);
  recovery start rewritten (section 9: checkpoint election by signLog, checkpoint-less start, chain, abrupt end, attach list); name matching, foreign log files and the missing-generation message (section 2); legacy 7.3704 logs refused (section 13). Shadow sectors are now tested by mutation. Evidence: reader\RESULTS.md section 10.
- 2026-12-07: earlier corrections folded into the sections they concern.
