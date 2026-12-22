# ESE reader results (per sample)

Names and paths: sections 1 to 18 were written when the project was `reader\` inside the research folder. They cite its folders
and use the names of that time: `EseReader` is `EseNT.Core`, `EseDump` is `EseNT.Cli`,
`EseReader.Tests` is `EseNT.Core.Tests` with `EseNT.Testing`, `findings\` is `docs\spec\`, and `reader\_baseline`,
`review\`, `sample\`, `verify\` are folders of it, which are not published. Section 19 records the move, section 25 the present test data.

## Current status (2026-12-08; this block supersedes every number in sections 1-9)

Note: the reader changed once more after the outputs below were produced (section 11: two clean-read fixes found by real Windows
databases). Regress, both negative controls and the database fuzz were re-run on that build with the same results
(`review\out\real_pass\`). The library was then refactored for production use (section 12); every figure in this block that was re-run on that final build is listed there.

Build: `reader\EseDump\bin\Release\net11.0\EseDump.dll`, final reader code (the redo fix pass, the log reader fix pass and the opaque-page rules of `findings\redo.md` 5.10 are all in). All outputs below were produced by that build on 2026-12-08 and are kept in `review\out\final\`.

| Item | Result |
|---|---|
| `EseDump regress sample\out` (default mode) | 68 of 68 OK, total mismatches 0 (`review\out\final\default.txt`) |
| Strict every-tree compare (ReplayStrict, `strictcmp`, 23 dirty cases with a recovered copy, run inside regress) | 0 non-benign differences, 2375 benign (categories: `findings\redo.md` 8.7) |
| Random workloads (DirtyLab rand seeds 1-12, newtable, flaginsert, reuse, merge; page sizes 4096, 8192, 16384, 32768) | 0 mismatches, 0 non-benign (`review\replay\batch3.txt`, `batch4.txt`) |
| Log corruption suite (ReplayLab `logtest`, 27 cases on 3 engine-written dirty sets) | all pass |
| Negative control `--raw` (no replay) | 45 of 68 OK, 23 not OK, total mismatches 58,484 |
| Negative control `--noundo` (replay without undo) | 56 of 68 OK, 12 not OK, total mismatches 50,455 |
| `EseDump fuzz` (database fuzz, seed 7, 40 s) | 4583 cases, 0 failures, 0 hangs, 0 failures outside the library (Redo/Log), 0 backstop conversions |
| ReplayLab `logfuzz` (150 iterations each of byte, zero, trunc, hdr on dirty3) | 0 hangs; every outcome is a clean replay or an `Ese*Exception` (0 non-Ese exceptions) |
| Real Windows databases (2 x catroot2 `catdb`, Windows Update `DataStore.edb`, SRUM `SRUDB.dat`; clean shutdown) | 6,677,227 values+schema compared with the engine, 0 mismatches; selftest OK (section 11) |
| Record types 0..101 | classification: `findings\redo.md` section 1 and section 7 below (regenerated from `EseDump lrtyp`) |

Sections 1-9 below are HISTORICAL: they record the state after earlier passes (21 original cases, then 52 cases) and are kept for the evidence trail. Their figures are not current. Section 10 is the last pass and agrees with this block.

### Exact outputs

`dotnet EseDump.dll regress "N:\refs\esent\sample\out" <outdir> --raw` (review\out\final\raw.txt):

```
regress mode Raw: 68 samples under sample/out
sample                         state            values mismatch  applied  skipped  undone  unimpl  pages result
bigtag_p16384                  clean              9299        0        0        0       0       0      0 OK
bigtag_p32768                  clean              9299        0        0        0       0       0      0 OK
edge_p16384                    clean             10691        0        0        0       0       0      0 OK
edge_p32768                    clean             10691        0        0        0       0       0      0 OK
edge_p4096                     clean             10691        0        0        0       0       0      0 OK
edge_p8192                     clean             10691        0        0        0       0       0      0 OK
efv7060_p8192                  clean             53222        0        0        0       0       0      0 OK
efv8020_p8192                  clean             53222        0        0        0       0       0      0 OK
efvold_p32768                  clean             53222        0        0        0       0       0      0 OK
efvold_p4096                   clean             53222        0        0        0       0       0      0 OK
p16384                         clean             53222        0        0        0       0       0      0 OK
p16384_dirty                   dirty-raw             1        4        0        0       0       0      0 MISMATCH
p32768                         clean             53222        0        0        0       0       0      0 OK
p32768_dirty                   dirty-raw         53222    49234        0        0       0       0      0 MISMATCH
p32768_dirty3                  error                 -        -        0        0       0       0      0 ERROR EseCorruptException: table Simple: LV root for LID 8000000080000001 not found
p4096                          clean             53222        0        0        0       0       0      0 OK
p4096_dirty                    error                 -        -        0        0       0       0      0 ERROR EseCorruptException: table Simple has a separated value but no LV tree in the catalog
p4096_dirty2                   dirty-raw          9338     9238        0        0       0       0      0 MISMATCH
p4096_dirty3                   error                 -        -        0        0       0       0      0 ERROR EseCorruptException: table Simple: LV root for LID 8000000080000002 not found
p8192                          clean             53222        0        0        0       0       0      0 OK
p8192_dirty                    dirty-raw             1        4        0        0       0       0      0 MISMATCH
review_delcols_p4096           clean               162        0        0        0       0       0      0 OK
review_delcols_purged_p4096    clean               162        0        0        0       0       0      0 OK
review_ecc16k_2blocks_p16384   clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc16k_blk0_p16384      clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc16k_blk1_p16384      clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc16k_blk3_p16384      clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc16k_pgnofld_p16384   clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc16k_rgcksum_p16384   clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc4k_cksum_p4096       error                 -        -        0        0       0       0      0 OK (refused: EseCorruptException)
review_ecc4k_data_p4096        clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc4k_flagbit_p4096     clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc4k_objid_p4096       clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc4k_tag_p4096         clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc4k_twobit_p4096      error                 -        -        0        0       0       0      0 OK (refused: EseCorruptException)
review_nopk_p4096              clean              5233        0        0        0       0       0      0 OK
review_replay_flaginsert_p32768 error                 -        -        0        0       0       0      0 ERROR EseCorruptException: table T: LV root for LID 8000000080000001 not found
review_replay_flaginsert_p4096 error                 -        -        0        0       0       0      0 ERROR EseCorruptException: table T: LV root for LID 800000008000002B not found
review_replay_merge6_p16384    error                 -        -        0        0       0       0      0 ERROR EseCorruptException: table T: LV root for LID 800000008000001C not found
review_replay_merge6_p4096     error                 -        -        0        0       0       0      0 ERROR EseCorruptException: table T: LV root for LID 800000008000006D not found
review_replay_mergeall_p4096   error                 -        -        0        0       0       0      0 ERROR EseCorruptException: table T: LV root for LID 800000008000000D not found
review_replay_multidb_first_p4096 error                 -        -        0        0       0       0      0 ERROR EseCorruptException: table T: LV root for LID 800000008000002D not found
review_replay_multidb_second_p4096 error                 -        -        0        0       0       0      0 ERROR EseCorruptException: table U: LV root for LID 8000000080000007 not found
review_replay_newtable_big_p4096 dirty-raw          1247        1        0        0       0       0      0 MISMATCH
review_replay_newtable_p8192   dirty-raw          1247        1        0        0       0       0      0 MISMATCH
review_replay_pagereuse_p16384 dirty-raw             2        1        0        0       0       0      0 MISMATCH
review_replay_pagereuse_p4096  dirty-raw             2        1        0        0       0       0      0 MISMATCH
review_replay_rand1_p32768     error                 -        -        0        0       0       0      0 ERROR EseCorruptException: LVROOT ulReference = 0 (unreferenced LV, not returned)
review_replay_rand1_p4096      error                 -        -        0        0       0       0      0 ERROR EseCorruptException: LVROOT ulReference = 0 (unreferenced LV, not returned)
review_replay_rand2_p16384     error                 -        -        0        0       0       0      0 ERROR EseCorruptException: LVROOT ulReference = 0 (unreferenced LV, not returned)
review_replay_rand3_p8192      error                 -        -        0        0       0       0      0 ERROR EseCorruptException: LVROOT ulReference = 0 (unreferenced LV, not returned)
review_replay_rand4_dupundo_p4096 error                 -        -        0        0       0       0      0 ERROR EseCorruptException: LVROOT ulReference = 0 (unreferenced LV, not returned)
review_shadow_catalog_p4096    clean               280        0        0        0       0       0      0 OK
review_values_p16384           clean               280        0        0        0       0       0      0 OK
review_values_p4096            clean               280        0        0        0       0       0      0 OK
review_ver_major1567_refused_p4096 error                 -        -        0        0       0       0      0 OK (refused: EseUnsupportedException)
review_ver_major1569_refused_p4096 error                 -        -        0        0       0       0      0 OK (refused: EseUnsupportedException)
review_ver_u000_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u001_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u002_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u016_refused_p16384 error                 -        -        0        0       0       0      0 OK (refused: EseUnsupportedException)
review_ver_u017_p16384         clean               280        0        0        0       0       0      0 OK
review_ver_u019_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u020_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u220_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u300_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u301_refused_p4096  error                 -        -        0        0       0       0      0 OK (refused: EseUnsupportedException)
review_ver_u400_refused_p4096  error                 -        -        0        0       0       0      0 OK (refused: EseUnsupportedException)
regress: 45 of 68 OK, 23 not OK, total mismatches 58484
```

`... --noundo` (review\out\final\noundo.txt):

```
regress mode NoUndo: 68 samples under sample/out
sample                         state            values mismatch  applied  skipped  undone  unimpl  pages result
bigtag_p16384                  clean              9299        0        0        0       0       0      0 OK
bigtag_p32768                  clean              9299        0        0        0       0       0      0 OK
edge_p16384                    clean             10691        0        0        0       0       0      0 OK
edge_p32768                    clean             10691        0        0        0       0       0      0 OK
edge_p4096                     clean             10691        0        0        0       0       0      0 OK
edge_p8192                     clean             10691        0        0        0       0       0      0 OK
efv7060_p8192                  clean             53222        0        0        0       0       0      0 OK
efv8020_p8192                  clean             53222        0        0        0       0       0      0 OK
efvold_p32768                  clean             53222        0        0        0       0       0      0 OK
efvold_p4096                   clean             53222        0        0        0       0       0      0 OK
p16384                         clean             53222        0        0        0       0       0      0 OK
p16384_dirty                   dirty-noundo      53222        0     3747    33634       0       0   1018 OK
p32768                         clean             53222        0        0        0       0       0      0 OK
p32768_dirty                   dirty-noundo      53222        0     9766    20909       0       0    526 OK
p32768_dirty3                  error                 -        -        0        0       0       0      0 ERROR EseCorruptException: ReplaceD: produced 1239 bytes, record says 1304
p4096                          clean             53222        0        0        0       0       0      0 OK
p4096_dirty                    dirty-noundo      53222        0     7209    40351       0       0   4116 OK
p4096_dirty2                   dirty-noundo      53624    40475     7506    41443       0       0   4163 MISMATCH
p4096_dirty3                   dirty-noundo      27576     9312     5562    49834       0       0   3595 MISMATCH
p8192                          clean             53222        0        0        0       0       0      0 OK
p8192_dirty                    dirty-noundo      53222        0     6616    30701       0       0   2053 OK
review_delcols_p4096           clean               162        0        0        0       0       0      0 OK
review_delcols_purged_p4096    clean               162        0        0        0       0       0      0 OK
review_ecc16k_2blocks_p16384   clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc16k_blk0_p16384      clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc16k_blk1_p16384      clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc16k_blk3_p16384      clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc16k_pgnofld_p16384   clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc16k_rgcksum_p16384   clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc4k_cksum_p4096       error                 -        -        0        0       0       0      0 OK (refused: EseCorruptException)
review_ecc4k_data_p4096        clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc4k_flagbit_p4096     clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc4k_objid_p4096       clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc4k_tag_p4096         clean               280        0        0        0       0       0      0 OK (1 corrected)
review_ecc4k_twobit_p4096      error                 -        -        0        0       0       0      0 OK (refused: EseCorruptException)
review_nopk_p4096              clean              5233        0        0        0       0       0      0 OK
review_replay_flaginsert_p32768 dirty-noundo       1253       93     1178       70       0       0     19 MISMATCH
review_replay_flaginsert_p4096 dirty-noundo       1253       92      937      619       0       0    107 MISMATCH
review_replay_merge6_p16384    dirty-noundo      10937        0     4366     3209       0       0    162 OK
review_replay_merge6_p4096     dirty-noundo      10847        0     6081     2071       0       0    632 OK
review_replay_mergeall_p4096   dirty-noundo        215        0    18571     3246       0       0    671 OK
review_replay_multidb_first_p4096 dirty-noundo       2153      243      469      948       0       0    114 MISMATCH
review_replay_multidb_second_p4096 dirty-noundo       1187      240      539      915       0       0    121 MISMATCH
review_replay_newtable_big_p4096 dirty-noundo       2663        0      165      737       0       0     51 OK
review_replay_newtable_p8192   dirty-noundo       1273        0       20        2       0       0      7 OK
review_replay_pagereuse_p16384 dirty-noundo          1        0       34        0       0       0      5 OK
review_replay_pagereuse_p4096  dirty-noundo          1        0       34        0       0       0      5 OK
review_replay_rand1_p32768     error                 -        -        0        0       0       0      0 ERROR EseCorruptException: ReplaceD: produced 66 bytes, record says 53
review_replay_rand1_p4096      error                 -        -        0        0       0       0      0 ERROR EseCorruptException: redo at (1,217,0x556): iline 47 outside page 85 (46 nodes)
review_replay_rand2_p16384     error                 -        -        0        0       0       0      0 ERROR EseCorruptException: ReplaceD: produced 140 bytes, record says 94
review_replay_rand3_p8192      error                 -        -        0        0       0       0      0 ERROR EseCorruptException: ReplaceD: produced 154 bytes, record says 56
review_replay_rand4_dupundo_p4096 error                 -        -        0        0       0       0      0 ERROR EseCorruptException: ReplaceD: produced 175 bytes, record says 41
review_shadow_catalog_p4096    clean               280        0        0        0       0       0      0 OK
review_values_p16384           clean               280        0        0        0       0       0      0 OK
review_values_p4096            clean               280        0        0        0       0       0      0 OK
review_ver_major1567_refused_p4096 error                 -        -        0        0       0       0      0 OK (refused: EseUnsupportedException)
review_ver_major1569_refused_p4096 error                 -        -        0        0       0       0      0 OK (refused: EseUnsupportedException)
review_ver_u000_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u001_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u002_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u016_refused_p16384 error                 -        -        0        0       0       0      0 OK (refused: EseUnsupportedException)
review_ver_u017_p16384         clean               280        0        0        0       0       0      0 OK
review_ver_u019_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u020_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u220_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u300_p4096          clean               280        0        0        0       0       0      0 OK
review_ver_u301_refused_p4096  error                 -        -        0        0       0       0      0 OK (refused: EseUnsupportedException)
review_ver_u400_refused_p4096  error                 -        -        0        0       0       0      0 OK (refused: EseUnsupportedException)
regress: 56 of 68 OK, 12 not OK, total mismatches 50455
```

Database fuzz (review\out\final\dbfuzz.txt):

```
fuzz: seed 7, 40 s, corpus 11 files: bigtag_p16384, bigtag_p32768, edge_p16384, edge_p32768, edge_p4096, edge_p8192, review_delcols_p4096, review_delcols_purged_p4096, review_nopk_p4096, review_values_p16384, review_values_p4096
kind                     cases  refused(Ese)  read ok   FAIL  outside
catalog-page               421            40      381      0        0
header-repaired            441             7      434      0        0
page-bytes-repaired        971           372      599      0        0
page-garbage               446           224      222      0        0
page-hdr-tags-repaired     465           100      365      0        0
sibling-objid-rewrite      466           208      258      0        0
single-bit                 419             0      419      0        0
targeted:lvroot-size       270           184       86      0        0
targeted:next=huge          61            40       21      0        0
targeted:next=prev-of-prev      61            40       21      0        0
targeted:next=self          61            40       21      0        0
targeted:prev=self          61            35       26      0        0
truncate                   440           173      267      0        0
fuzz: 4583 cases in 40.0 s, failures 0 (hangs 0), failures outside the library (Redo/Log) 0, backstop conversions 0
FUZZ OK
```

Log fuzz, ReplayLab `logfuzz` (review\out\final\logfuzz.txt):

```
== byte
checkpoint (20,27,0x0); 16 logs in range
  140  EseCorruptException   e.g. tst00019.log sector 222 off 2720
    8  replay ok   e.g. tst.log sector 70 off 3215
    2  EseUnsupportedLogRecordException   e.g. tst00016.log sector 85 off 2048
hangs 0
== zero
checkpoint (20,27,0x0); 16 logs in range
  150  EseCorruptException   e.g. tst00019.log sector 222 zeroed
hangs 0
== trunc
checkpoint (20,27,0x0); 16 logs in range
  141  EseCorruptException   e.g. tst00019.log truncated at sector 222 of 255
    8  replay ok   e.g. tst.log truncated at sector 75 of 79
    1  EseUnsupportedLogRecordException   e.g. tst.log truncated at sector 35 of 79
hangs 0
== hdr
checkpoint (20,27,0x0); 16 logs in range
  134  replay ok   e.g. tst00019.log header byte 0x249
   15  EseCorruptException   e.g. tst00020.log header byte 0x14
    1  EseUnsupportedException   e.g. tst.log header byte 0x23
hangs 0
```

Last lines of the default regress (review\out\final\default.txt):

```
regress: 68 of 68 OK, 0 not OK, total mismatches 0
```


Single command for the whole regression (dumps and compares every sample under the root that has test.edb and
expected.json, writes dumps, comparisons and replay counters under the output directory, prints one table):

    dotnet EseDump\bin\Debug\net11.0\EseDump.dll regress "N:\refs\esent\sample\out" out\regress_auto

Modes: default (replay dirty databases, undo open sessions); `--clean` (refuse dirty); `--raw` (negative control: pages
as on disk, no replay); `--noundo` (negative control: replay without undo). Compare counts every row value, table and
column attributes (columnid, coltyp, cbMax, grbit, cp, inheritedFromTemplate when present) and index attributes (flags, key, segments), in both
directions (extra tables, columns, indexes, rows and cells in the actual dump are mismatches); DateTime compares the raw 8-byte double. Template tables are
not in expected.json and are not compared. Section 9 (review fix pass) has the finding-to-fix table.

## 1. Regression, default mode (out\regress_auto.txt; per-lrtyp counters in out\regress_auto\<sample>.json.replay.txt) [HISTORICAL]

Clean samples are read without replay. Dirty samples (dbstate 2) are replayed in memory. Columns: applied and
skippedDbtime are summed over all lrtyps; undone is the number of versioned operations undone at end of log;
unimpl is the number of records of a type the engine does not implement (silently skipped, so it must be 0).

| Sample | State | Values+schema compared | Mismatches | Applied | Skipped (dbtime) | Undone | Unimpl | Overlay pages | Result |
|---|---|---|---|---|---|---|---|---|---|
| bigtag_p32768 | clean | 9294 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| edge_p16384 | clean | 10660 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| edge_p32768 | clean | 10660 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| edge_p4096 | clean | 10660 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| edge_p8192 | clean | 10660 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| efv7060_p8192 | clean | 53211 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| efv8020_p8192 | clean | 53211 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| efvold_p32768 | clean | 53211 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| efvold_p4096 | clean | 53211 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| p16384 | clean | 53211 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| p16384_dirty | dirty-replayed | 53211 | 0 | 3664 | 33634 | 22 | 0 | 1018 | OK |
| p32768 | clean | 53211 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| p32768_dirty | dirty-replayed | 53211 | 0 | 9750 | 20909 | 0 | 0 | 526 | OK |
| p32768_dirty3 | dirty-replayed | 27380 | 0 | 2431 | 38320 | 226 | 0 | 683 | OK |
| p4096 | clean | 53211 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| p4096_dirty | dirty-replayed | 53211 | 0 | 6740 | 40351 | 15 | 0 | 4116 | OK |
| p4096_dirty2 | dirty-replayed | 53213 | 0 | 7201 | 41443 | 707 | 0 | 4163 | OK |
| p4096_dirty3 | dirty-replayed | 27380 | 0 | 5576 | 49834 | 193 | 0 | 3595 | OK |
| p8192 | clean | 53211 | 0 | 0 | 0 | 0 | 0 | 0 | OK |
| p8192_dirty | dirty-replayed | 53211 | 0 | 4812 | 30701 | 14 | 0 | 2053 | OK |

## 2. Negative controls (replay must matter) [HISTORICAL]

Raw (`--raw`: pages as on disk, no replay; out\regress_raw.txt):

| Sample | Values compared | Mismatches | Result |
|---|---|---|---|
| p4096/dirty | - | - | ERROR: catalog load fails ("table Simple has a separated value but no LV tree in the catalog") |
| p8192/dirty | 0 | 4 | MISMATCH |
| p16384/dirty | 0 | 4 | MISMATCH |
| p32768/dirty | 53211 | 49234 | MISMATCH |
| p4096/dirty2 | 9334 | 9238 | MISMATCH |

No replay (raw) changes the answer in every dirty set; all five are wrong or unreadable.

Redo without undo (`--noundo`: replay kept, uncommitted sessions not undone; out\regress_noundo.txt):

| Sample | Open sessions at end of log | Undone (not applied) | Mismatches | Result |
|---|---|---|---|---|
| p4096/dirty | (8,1) | 15 | 0 | OK |
| p8192/dirty | (7,1) (9,1) (8,1) | 14 | 0 | OK |
| p16384/dirty | (8,1) | 22 | 0 | OK |
| p32768/dirty | none | 0 | 0 | OK |
| p4096/dirty2 | (5,1) | 707 | 40475 | MISMATCH (53613 values vs 53213 expected) |

Consequence: among the five dirty sets only p4096/dirty2 shows that undo is needed by the compared output. For the other four
the undone operations do not change any compared value. Those four therefore do not prove the undo rules; they only show the
undo does not break them.

## 3. Pagediff: replay against the recovered copies (out\pagediff_<set>.txt) [HISTORICAL]

Pagediff compares every page of the replayed image with the same page of `<set>_recovered` (logical content: flags with the
flush-type bits 0x18000 masked, objidFDP, links, node count, node keys, node data, node flags 0x1/0x2). Page 0 is not comparable
in every set (its stored checksum does not verify as an old-format page; the cursor never reads it).

| Set | Pages compared | Pages differing | Category (count) | Explanation |
|---|---|---|---|---|
| p4096/dirty | 4096 | 7 | flags 0x2000 (6); node fNDVersion (1) | see below |
| p8192/dirty | 2033 | 5 | flags 0x2000 (5) | see below |
| p16384/dirty | 1000 | 4 | flags 0x2000 (3); node fNDVersion (1) | see below |
| p32768/dirty | 508 | 2 | flags 0x2000 (2) | see below |
| p4096/dirty2 | 4143 | 6 | flags 0x2000 (5); node fNDVersion (1) | see below |

Opaque space-tree pages skipped by pagediff: 20, 20, 18, 18, 20 per set (not compared; see section 5).

- flags, category "flags # vs #": the masked difference is exactly bit 0x2000 in every case (for example 0x881 vs 0x1A881: the
  0x10000 and 0x8000 bits are masked, so only 0x2000 remains). The reader reads that bit as the new ECC page format
  (Page reading, `newFormat`). The recovered copy has it set, the dirty file and the replayed page do not. The log carries no
  such bit, so replay cannot produce it. The cause is the page format written by the engine after recovery, not row content.
  Not further investigated.
- node flags, category "node # flags 0x4 vs 0x5": node 10 of page 103 (p4096 sets) and node 24 of page 97 (p16384). The
  recovered node has fNDVersion (0x1); the replayed node does not. Row values are identical (compare shows 0 mismatches).
  Engine check: ErrNDReplace (node.cxx 1659-1748) ORs the version bit in and never clears it, and the engine's Replace and
  ReplaceD cases (33/34) do not change node flags. So the bit comes from an earlier state the replay did not produce. Not
  resolved. redo.md 275 says a reader may drop version bits, so the logical result is unaffected.

## 4. Replay counters per lrtyp (applied, skipped by dbtime, undone, preimage, ignored, unimplemented) [HISTORICAL]

Full tables: out\regress_auto\<set>.json.replay.txt. Summary of which record types each set contains (union over the 5 dirty
logs) and how each is handled:

| lrtyp | Name | Handling | In samples |
|---|---|---|---|
| 5, 8 | Begin, Begin0 | session level | yes |
| 6, 9 | Commit, Commit0 | session commit; entries move to committed level, level 0 clears them | yes |
| 7 | Rollback | undo entries above the level in reverse order | yes (4 in each dirty3 set; applied 0, undone 0) |
| 11, 12, 13 | Macro begin, commit, abort | buffer, apply at commit, discard at abort | 11, 12 yes; 13 no |
| 24, 25 | CreateMEFDP, CreateSEFDP | root page set; ME: OE/AE opaque | yes |
| 29 | Insert | node op; versioned skip records undo key | yes |
| 30 | FlagInsert | not implemented: throws if met | no |
| 31 | FlagInsertAndReplaceData | node op | yes (1 each) |
| 32 | FlagDelete | node op; versioned undo | yes |
| 33, 34 | Replace, ReplaceD | node op; undo restores before image | yes |
| 35 | Delete | node op; no version record | yes |
| 36 | UndoInfo | no page effect (ignored by design) | yes |
| 37 | Delta (LONG) | node op; undo adds the negated delta | yes |
| 38 | SetExternalHeader | node op | yes |
| 53 | BeginDT | same as Begin0 | no |
| 58 | ConvertFDP2 | root and OE/AE pages | yes |
| 62 | Split2 | macro; per-level redo; preimage when needed | yes |
| 63 | Merge2 | macro; merge types 0, 1, 2, 5 and flags 0x2, 0x3, 0x4 | yes |
| 67 | MacroInfo | ignored by design | yes |
| 93 | Delta64 | node op (same as 37, 8-byte) | no |
| 95 | NewPage | page pre-initialised, no dbtime test | yes |
| 1, 2, 14, 17, 22, 23, 49, 68, 71, 79, 92 | Init, Term, CreateDB, RcvUndo, Trace, ShutDown, Init2, ExtendDB, NOP2, CreateDBFinish, SetDbVersion | ignored by design (no page effect on logical content) | 14, 22, 49, 68, 71, 79, 92 yes |

Unhandled record types in the five dirty logs: none (unimpl column 0 in every set). Every lrtyp seen is either handled or
ignored by design. Types that are handled in code but absent from every sample: 7, 13, 30 (throws), 53, 93, 1, 2, 17, 23.

Split and merge variants in the samples (logdump counts, p4096/dirty): Split2 (splittype, splitoper) pairs (0,0) 4054,
(0,1) 8, (1,0) 11, (1,1) 29, (2,1) 4031; p4096/dirty2 adds (1,2) once, the Replace split. splittype 0 = vertical, 1 = right,
2 = append (btsplit.hxx). Merge2 in p4096/dirty2 (144 records): mergetype 0 (72), 1 EmptyPage (62), 2 FullRight (7),
5 FullLeft (3); mflags 0x4 EmptyPage (72), 0x2 DeleteNode (69), 0x3 KeyChange plus DeleteNode (3). Not in samples: mergetype
3 (PartialRight), 4 (EmptyTree), 6 (PartialLeft), 7 (PageMove).

Preimages decoded (EseStats counter "replay preimage decoded"): p4096/dirty 3 (flags 0x2), p4096/dirty2 4 (flags 0x2),
p8192/dirty 1 (flags 0x2) and 1 (flags 0x3, dehydrated plus Xpress), p16384 and p32768 none used.

Open sessions at end of log: p4096/dirty (procid 8, level 1), p8192/dirty (procids 7, 8, 9), p16384/dirty (procid 8),
p4096/dirty2 (procid 5). p32768/dirty has none.

## 5. Space-tree deviation (declared, asserted) [HISTORICAL]

Space-tree pages created by ConvertFDP2 and CreateMultipleExtentFDP (OE and AE roots) are not reproduced. They are marked
Opaque; their dbtime follows the record, and their node content is not built. The assertion is in ApplyNodeOp: a node
operation on an opaque page is accepted only when the record carries the space flag (LRPAGE flags 0x08). Any other node
operation on an opaque page raises EseCorruptException. Merges and undo already refuse opaque pages. A regression run
with the assertion in place raises no exception, so no opaque page was touched by a tree operation in the samples.
Space-only operations (SpaceOnly column, node operations applied to opaque pages): p4096/dirty Replace 3971, Insert 534,
Delete 273, FlagDelete 2, FlagInsertAndReplaceData 1; p8192/dirty Replace 1968, Insert 262, Delete 130, FlagDelete 2;
p16384/dirty Replace 956, Insert 148, Delete 70, FlagDelete 3; p32768/dirty Replace 438, Insert 80, Delete 37, FlagDelete 2;
p4096/dirty2 Replace 4078, Insert 628, Delete 347, FlagDelete 2, FlagInsertAndReplaceData 1.

Effect on compared output: none (compare has 0 mismatches). Effect on pagediff: the opaque pages are not compared.

## 6. Not run or not covered (checkpoint, Delta64, FlagInsert, MacroAbort and merge items are updated in section 10) [HISTORICAL]

- p2048: no sample. The generator failed to set page size 2048 (out\p2048\build_error.txt).
- Negative control with a changed expected value: an earlier run showed Compare reports it. Not repeated in this pass.
- Dirty database with no checkpoint file: refused with EseUnsupportedException (not exercised on a sample).
- Shadow-header election and catalog fallback to the shadow root: verified earlier on scratch copies, not on samples.
- Merge types 7 (PageMove) and the merge flag combinations not listed in section 8: fail closed (EseUnsupportedLogRecordException).
- Rollback (7) occurs in the samples (4 records in each dirty3 set, applied 0, undone 0). Delta64 (93), FlagInsert (30) and
  MacroAbort (13) do not occur in any sample or dirty3 set (counters in out\regress_auto\*.json.replay.txt); their code is
  unverified by the regression (rules in section 8).
- Undo of unknown entries (Replace or Delta skipped by dbtime without a before image) throws if it is ever reached. None was
  reached in the samples.

## 7. Fail-closed classification of every lrtyp (LogRecordTable.cs; regenerate with EseDump.dll lrtyp) [regenerated 2026-12-08, current]

Ignored records are counted in the Ignored column of the replay report; refused records in Unimplemented.

| lrtyp | class | reason |
|---|---|---|
| 0 | Ignored | NOP padding (logapi.hxx lrtypNOP; redo switch: break) |
| 1 | Implemented | Init / Init2: ends all sessions (logredo.cxx ErrLGRIEndAllSessions) and clears session state |
| 2 | Implemented | Term / Term2: ends all sessions and clears session state (logredo.cxx lrtypTerm case) |
| 3 | NotImplemented | lrtypMS: not in the redo switch; not looked up in source |
| 4 | NotImplemented | lrtypEnd: not in the redo switch; not looked up in source |
| 5 | Implemented | Begin / Begin0 / BeginDT: level from levelBeginFrom + clevels; gated on first BT (logredo.cxx 7014) |
| 6 | Implemented | Commit / Commit0: level lowered to levelCommitTo; gated on first BT (logredo.cxx 7087) |
| 7 | Implemented | Rollback: levelRollback is a count of levels undone (logredo.cxx 7161) |
| 8 | Implemented | Begin / Begin0 / BeginDT: level from levelBeginFrom + clevels; gated on first BT (logredo.cxx 7014) |
| 9 | Implemented | Commit / Commit0: level lowered to levelCommitTo; gated on first BT (logredo.cxx 7087) |
| 10 | Implemented | Refresh: level set to 1 when past first BT (logredo.cxx 7056) |
| 11 | Implemented | MacroBegin: opens a macro keyed by dbtime (pib.hxx FMacroGoing) |
| 12 | Implemented | MacroCommit: applies the buffered records of the macro with that dbtime |
| 13 | Implemented | MacroAbort: discards the buffered records of the macro with that dbtime |
| 14 | Implemented | CreateDB: sets up the attachment like AttachDB (LRCREATEDB dbid @3, signDb @0xC; logredo.cxx 12727); the file exists already and its pages are redone by dbtime |
| 15 | Implemented | AttachDB: sets the attach position (records at or before it are not redone); no page effect (logredo.cxx 12987) |
| 16 | Implemented | DetachDB: LRDETACHDB dbid @3; closes the database (logredo.cxx 13097), no page content change; its records are not redone until the next AttachDB |
| 17 | Ignored | RecoveryUndo / RecoveryUndo2: only records the position for online backup (logredo.cxx 12495-12500 SetLgposUndoForOB0), no page effect |
| 18 | Implemented | RecoveryQuit / RecoveryQuit2 / RecoveryQuitKeepAttachments: end all sessions |
| 19 | Ignored | FullBackup / IncBackup: debug-only records (logapi.hxx comment; redo break) |
| 20 | Ignored | FullBackup / IncBackup: debug-only records (logapi.hxx comment; redo break) |
| 21 | Ignored | JetOp: redo switch break |
| 22 | Ignored | Trace: debug-only record (redo switch break) |
| 23 | Ignored | ShutDownMark: consistency marker (redo switch break) |
| 24 | Implemented | CreateMultipleExtentFDP (ApplyCreateMEFDP; space tree pages are opaque, SPEC_GAPS.md) |
| 25 | Implemented | CreateSingleExtentFDP (ApplyCreateSEFDP; dbid checked at offset 3) |
| 26 | NotImplemented | ConvertFDP (old form): superseded by ConvertFDP2 (58); not in samples |
| 27 | NotImplemented | Split / Merge (old form): source refuses with JET_errBadLogVersion (logredo.cxx 7193) |
| 28 | NotImplemented | Split / Merge (old form): source refuses with JET_errBadLogVersion (logredo.cxx 7193) |
| 29 | Implemented | Insert: key (prefix+suffix) and data inserted at iline; versioned: undo kind 29 (sets deleted) |
| 30 | Implemented | FlagInsert: the deleted node with the record's key becomes visible (ErrNDFlagInsert, logredo.cxx 3348); versioned: undo kind 30 |
| 31 | Implemented | FlagInsertAndReplaceData: deleted node with the key takes the new data; versioned: undo restores the before image |
| 32 | Implemented | FlagDelete: node marked deleted; versioned: undo clears the mark |
| 33 | Implemented | Replace: node data replaced by the after image; versioned: before image kept for undo |
| 34 | Implemented | ReplaceD: diff applied to the node data; versioned: before image kept for undo |
| 35 | Implemented | Delete: node removed at iline; no version record is written (redo.md 15.2) |
| 36 | Ignored | UndoInfo: no page effect; the RCE link is carried by Undo (redo.md 6.2) |
| 37 | Implemented | Delta (LONG): 4-byte integer at an offset changed by a delta; versioned: inverse delta |
| 38 | Implemented | SetExternalHeader: tag 0 (external header) data |
| 39 | Implemented | Undo: inverse of a versioned operation, matched by rceid and level (ver.cxx VERRedoPhysicalUndo) |
| 40 | NotImplemented | SLV / ForceDetachDB obsolete record types; not in samples |
| 41 | NotImplemented | SLV / ForceDetachDB obsolete record types; not in samples |
| 42 | Ignored | Checksum: redo switch break |
| 43 | NotImplemented | SLV / ForceDetachDB obsolete record types; not in samples |
| 44 | NotImplemented | SLV / ForceDetachDB obsolete record types; not in samples |
| 45 | Ignored | ExtRestore / ExtRestore2: tracing only (logredo.cxx 13210-13213) |
| 46 | Ignored | Backup (obsolete form): backup bookkeeping only (logredo.cxx 12512-12547) |
| 47 | NotImplemented | value not in the lrtyp enum |
| 48 | Implemented | EmptyTree: freed pages emptied (NDEmptyPage) and the root's single node deleted (NDSetEmptyTree); logredo.cxx 2943-3015, 3785-3796; node.hxx 590 |
| 49 | Implemented | Init / Init2: ends all sessions (logredo.cxx ErrLGRIEndAllSessions) and clears session state |
| 50 | Implemented | Term / Term2: ends all sessions and clears session state (logredo.cxx lrtypTerm case) |
| 51 | Ignored | RecoveryUndo / RecoveryUndo2: only records the position for online backup (logredo.cxx 12495-12500 SetLgposUndoForOB0), no page effect |
| 52 | Implemented | RecoveryQuit / RecoveryQuit2 / RecoveryQuitKeepAttachments: end all sessions |
| 53 | Implemented | Begin / Begin0 / BeginDT: level from levelBeginFrom + clevels; gated on first BT (logredo.cxx 7014) |
| 54 | NotImplemented | PrepCommit / PrepRollback: two-phase commit records; not implemented |
| 55 | NotImplemented | PrepCommit / PrepRollback: two-phase commit records; not implemented |
| 56 | NotImplemented | value 56 (lrtypDbList) is commented out of the lrtyp enum (logapi.hxx 205); not a valid record |
| 57 | Ignored | ForceWriteLog / ForceLogRollover: redo switch break |
| 58 | Implemented | ConvertFDP2 (ApplyConvertFDP2) |
| 59 | Ignored | ExtRestore / ExtRestore2: tracing only (logredo.cxx 13210-13213) |
| 60 | Ignored | Backup2: backup-state header update only (logredo.cxx 12549-12557, ErrLGRIRedoBackupUpdate); no page effect |
| 61 | Ignored | ForceWriteLog / ForceLogRollover: redo switch break |
| 62 | Implemented | Split2: buffered in its macro (dbtime rule), redone at MacroCommit |
| 63 | Implemented | Merge2: buffered in its macro; leaf types 1 (EmptyPage), 2 (FullRight), 5 (FullLeft) with leaf flags 0x4; parent flags 0x1, 0x2, 0x3 (type 5), 0x4 (type 1); types 3 and 6 partial (source-side removal, sibling dbtime rule; SPEC_GAPS.md E, unverified line refs); types 4 and 7 refused |
| 64 | NotImplemented | Scrub: zeroes deleted-node data / unused pages (ErrLGRIRedoScrub logredo.cxx 3882, dbtime-gated); logical content is unchanged but the page dbtime chain is not reproduced, so later records on the page would mismatch |
| 65 | NotImplemented | PageMove: moves a page to another pgno and rewrites parent and links (ErrLGRIRedoPageMove, online shrink); not implemented |
| 66 | Ignored | PagePatchRequest: asks the recovery callback for a page patch (logredo.cxx 7517, ErrLGRIRedoPagePatch); no page effect in redo |
| 67 | Ignored | MacroInfo: page list for the macro (redo switch: break) |
| 68 | Ignored | ExtendDB: grows the file (ErrLGRIRedoExtendDB logredo.cxx 13215); pages beyond EOF read as empty |
| 69 | Ignored | CommitCtx: client commit-context callback (logredo.cxx 7650); no page effect |
| 70 | Ignored | ScanCheck: verifies a page for DB scan/shrink (logredo.cxx 7528, ErrLGRIRedoScanCheck); reads only |
| 71 | Ignored | NOP2: redo switch break |
| 72 | Ignored | ReAttach: header re-attach time and callback (logredo.cxx 7562); no page effect |
| 73 | Ignored | MacroInfo2: redo switch break (originally lrtypIgnored7) |
| 74 | Ignored | FreeFDP: redo purges in-memory FCBs after read transactions end and sets trxNewest (logredo.cxx 7421-7500, no page write in those lines); the freed extents are space-tree effects (opaque, SPEC_GAPS.md) |
| 75 | Ignored | Ignored9: redo switch break |
| 76 | NotImplemented | FragmentBegin / Fragment: consumed by LogStream reassembly before records reach the engine; one arriving here means a malformed stream |
| 77 | NotImplemented | FragmentBegin / Fragment: consumed by LogStream reassembly before records reach the engine; one arriving here means a malformed stream |
| 78 | Ignored | ShrinkDB / ShrinkDB2 / ShrinkDB3: shrinks the file and resets pages beyond the new end (ErrLGRIRedoShrinkDB logredo.cxx 13222); those pages are free, unreachable, and read as empty beyond EOF; a later reuse starts with NewPage |
| 79 | Ignored | CreateDBFinish: creation marker (redo switch break) |
| 80 | Implemented | RecoveryQuit / RecoveryQuit2 / RecoveryQuitKeepAttachments: end all sessions |
| 81 | Ignored | TrimDB: zeroes free pages and trims the file (ErrLGRIRedoTrimDB logredo.cxx 13275); free pages are unreachable |
| 82 | Ignored | Ignored10..Ignored19: redo switch break |
| 83 | Ignored | Ignored10..Ignored19: redo switch break |
| 84 | Ignored | Ignored10..Ignored19: redo switch break |
| 85 | Ignored | Ignored10..Ignored19: redo switch break |
| 86 | Ignored | Ignored10..Ignored19: redo switch break |
| 87 | Ignored | Ignored10..Ignored19: redo switch break |
| 88 | Ignored | Ignored10..Ignored19: redo switch break |
| 89 | Ignored | Ignored10..Ignored19: redo switch break |
| 90 | Ignored | Ignored10..Ignored19: redo switch break |
| 91 | Ignored | Ignored10..Ignored19: redo switch break |
| 92 | Ignored | SetDbVersion: database version of the attached database; no page effect |
| 93 | Implemented | Delta64 (LONGLONG): 8-byte integer at an offset changed by a delta; versioned: inverse delta (no sample) |
| 94 | Ignored | ShrinkDB / ShrinkDB2 / ShrinkDB3: shrinks the file and resets pages beyond the new end (ErrLGRIRedoShrinkDB logredo.cxx 13222); those pages are free, unreachable, and read as empty beyond EOF; a later reuse starts with NewPage |
| 95 | Implemented | NewPage: redone without a dbtime test (ApplyNewPage) |
| 96 | NotImplemented | RootPageMove: macro operation moving a tree root (logredo.cxx 7215); not implemented |
| 97 | Ignored | SignalAttachDb: attach callback only (logredo.cxx 7613) |
| 98 | Ignored | ScanCheck2: as ScanCheck (logredo.cxx 7529); reads only |
| 99 | Ignored | ShrinkDB / ShrinkDB2 / ShrinkDB3: shrinks the file and resets pages beyond the new end (ErrLGRIRedoShrinkDB logredo.cxx 13222); those pages are free, unreachable, and read as empty beyond EOF; a later reuse starts with NewPage |
| 100 | Ignored | ExtentFreed / ExtentFreed2: ErrLGRIRedoExtentFreed (logredo.cxx 11497) touches free-page counters and RBS (only when RBS is on, which the reader does not check); no page content otherwise |
| 101 | Ignored | ExtentFreed / ExtentFreed2: ErrLGRIRedoExtentFreed (logredo.cxx 11497) touches free-page counters and RBS (only when RBS is on, which the reader does not check); no page content otherwise |
| 102 and above | NotImplemented | lrtyp above lrtypMax (102): unknown record type |

## 8. Review pass: correctness fixes, dirty3 sets, what still fails closed [HISTORICAL]

Result (out\regress_auto.txt): 21 of 21 OK, 0 mismatches. The 19 original samples are unchanged (0 mismatches each).
p4096/dirty3 and p32768/dirty3 both replay to the end of the log with 0 mismatches (27380 values each).
Negative controls (expected nonzero): --noundo 18 of 21 OK, 49787 mismatches; --raw 14 of 21 OK, 58480 mismatches.

What changed (each rule cites the engine source; line references and their status are in SPEC_GAPS.md section E):

1. Fail closed: every lrtyp is classified (section 7). NotImplemented types throw EseUnsupportedLogRecordException
   (lrtyp, log position, reason), a subclass of EseUnsupportedException. The replay never skips them silently.
2. Rollback (7): levelRollback is a count (logredo.cxx 7161). Begin (5, 8, 53), Commit (6, 9), Refresh (10) and Rollback
   are gated on the session's first Begin (7014, 7056, 7087, 7161).
3. Undo (39): matched by rceid, procid and level (ver.cxx VERRedoPhysicalUndo). The inverse is applied only when the page
   dbtime is behind the record; the RCE is removed either way. An entry whose page effect was skipped takes its key from the
   Undo bookmark (kinds 29, 30, 32) or from the UndoInfo record (36). Kinds 31, 33, 34, 37 and 93 with no recorded before
   image or delta still throw.
4. FlagInsert (30): redone (node must be deleted and match the key; FNDDeleted cleared). Undo kind 30. Not present in any
   sample or dirty3 set, so this code is unverified by the regression.
5. Merges (63): leaf types EmptyPage (1), FullRight (2), FullLeft (5) with leaf flags 0x4; PartialRight (3) and PartialLeft (6)
   with leaf flags 0x0 (source keeps the remaining nodes; PartialRight removes iline >= ilineMerge, PartialLeft iline <= ilineMerge;
   the non-destination sibling dbtime advances without a pointer change). Parent flags 0x1 (key change), 0x2 (delete),
   0x3 (FullLeft key change and delete), 0x4 (EmptyPage parent). Types 4 (EmptyTree as a merge type) and 7 (PageMove) throw.
6. EmptyTree (48) is implemented as a record: each listed page is emptied (NDEmptyPage) and the root's single node is deleted
   (NDSetEmptyTree), each under the dbtime rule.
7. Macro buffering (logredo.cxx 2896-2905; pib.hxx FMacroGoing): a record is buffered only when an open macro of its session
   has the record's dbtime. MacroCommit applies that macro's buffer; MacroAbort (13) drops it.
8. Boundaries: Init, Init2, Term, Term2, RecoveryQuit, RecoveryQuit2 and RecoveryQuitKeepAttachments roll back every open
   session and clear all session state (logredo.cxx ErrLGRIEndAllSessions).
9. AttachDB (15) sets the attach position; records at or before it are not redone. Node operations of a session before its
   first Begin are not redone. One database per replay: a record with another dbid throws.

dirty3 record counts (out\regress_auto\*.json.replay.txt; seen / applied / skipped by dbtime / undone):
- p4096/dirty3: Undo (39) 826 / 23 / 803 / 0; Merge2 (63) 2194 / 288 / 907 (1094 consumed by a macro); Rollback (7) 4 / 0 / 0 / 0.
- p32768/dirty3: Undo (39) 706 / 50 / 656 / 0; Merge2 (63) 354 / 125 / 120 (177 consumed by a macro); Rollback (7) 4 / 0 / 0 / 0.
- FlagInsert (30), MacroAbort (13) and Delta64 (93) occur in neither dirty3 set. Undo kind 30 is therefore not exercised.
- The replay report has no separate count for node operations dropped by the first-Begin or attach gate. Their Ignored
  count is 0 in both sets, so the report does not show whether the gate dropped anything there.

Pagediff (diagnostic only, not a pass criterion; the logical compare above is the pass criterion):
- p4096/dirty3: 5980 non-empty pages compared, 6 differ, 1 not comparable (page 0, old-format checksum), 2 opaque space-tree
  pages skipped. Differences: node flag fNDVersion 0x4 vs 0x5 on pages 102, 107, 108, 2615, 2664; page 6063 page flags 0x0 vs
  0xA803 (last touched by lrtyp 29 at (35,56,0x4BC)).
- p32768/dirty3: 824 non-empty pages compared, 4 differ, 1 not comparable (page 0). Differences: node flags 0x4 vs 0x5 on pages
  97 and 103; page 896 flags 0x440 vs 0xAC43 (last touched at (31,194,0xA66), lrtyp 29); page 911 flags 0x0 vs 0xA803.
- The 0x4/0x5 node-flag and 0xA803 header-flag differences were previously recorded as format residuals the log does not carry.
  This pass did not confirm that for pages 6063, 896 and 911. Byte-level equivalence is NOT claimed; the value compare is.

Space-tree deviation: unchanged (section 5).

Still fail closed (no sample covers them; each throws EseUnsupportedLogRecordException or EseUnsupportedException):
DetachDB (16), ReAttach (72), SignalAttachDb (97), ShrinkDB (78, 94, 99), TrimDB (81), PageMove (65, merge type 7), RootPageMove (96),
Scrub (64), PagePatchRequest (66), FragmentBegin and Fragment (76, 77), CommitCtx (69), PrepCommit and PrepRollback (54, 55),
ExtRestore (45, 59), Backup (46, 60), MS (3), End (4), ScanCheck (70, 98), DbList (56), obsolete types (40, 41, 43, 44),
merge type 4 (EmptyTree as merge), undo kinds 31, 33, 34, 37, 93 without a recorded before image or delta, lrtyp 47 and 102 and above.

## 9. Review fix pass (2026-12-07): findings of review\REVIEW_clean.md [HISTORICAL]

Scope: the clean read path, the comparer, the tests and the spec. `Redo\` and `Log\` and findings\redo.md / logrecords.md / logfile.md were not touched (another reviewer owns them).
Every finding was re-verified against the engine source and, where it concerned file contents, against the REAL engine (review\Gen2: ManagedEsent / esent.dll
10.0.26100, read-only attach of scratch copies, full dump; the expected.json of every new case comes from that dump, never from this reader).

Results (this pass, out\regress_final.txt):
- Full regress at that time (HISTORICAL; current: 68 of 68): 52 of 52 OK, 0 mismatches (21 original cases unchanged in values: 0 mismatches each; 31 new `sample\out\review_*` cases: 23 read and compared with engine expected.json, 8 refusals with `regress.json`/`engine_result.txt`; 12 of the 31 use the ECC option, 1 the shadow-catalog option).
  The two original-sample cases p4096_dirty/p4096_dirty2 were first reported STRICT by the replay reviewer's new page-level comparison
  (ReplayStrict.cs, not part of this pass) and passed on the last run.
- The 31 review cases against the OLD build (before this pass, out\review_old_build\summary.txt): all 22 that have an expected.json fail (deleted column, no primary
  index, "Not a legal OleAut date", single-bit page errors); that is the evidence that the new cases test the fixes.
- Comparer negative controls (review\negctl2\negctl2.py, output negctl2_out.txt): 5129 real-difference mutations over four bases (edge_p4096, review_values_p4096, review_nopk_p4096,
  review_delcols_p4096), each applied to the expected side and to the actual side: 5129 detected, 0 missed; 979 informational controls: 0 wrongly flagged. The original
  review\negctl detected 327 of 341 (misses: index segments, extra table, extra column); those are now compared in both directions.
- Limit: an expected.json written before the bits were recorded (the 21 original cases) can only be compared at millisecond precision for DateTime cells; the engine-written review_* cases carry exact bits.
- Corruption run (EseDump fuzz, out\fuzz_seed7_120s.txt): seed 7, 120 s, 2745 cases (11 clean engine files; checksum-repaired page/header/tag mutations, sibling and objid rewrites,
  garbage and truncated files, unrepaired single-bit flips, 270 LVROOT-size cases, 244 sibling-pointer cases): 0 failures, 0 hangs, 0 non-Ese exceptions, 0 backstop conversions.
  A first run (seed 1, 40 s, 1576 cases) gave the same. Every unrepaired single-bit case that read without error equalled the clean file.

| # | Finding | Fix (file / method) | Test | Status |
|---|---|---|---|---|
| 1 | Deleted columns (coltyp 0 stubs) make the table unreadable | Catalog.cs `Load` (stub rows to `TableDef.DeletedColumns`, never columns); RecordDecoder.cs (layout validation, stale TAGFLD tolerated) | review_delcols_p4096, review_delcols_purged_p4096 (fixed/last-fixed/variable/last-variable/tagged deleted; before/after rows) | fixed |
| 2 | Tables with no primary index unreadable | Catalog.cs (0 primary indexes legal, `IsSequential`; more than one is corruption); BTreeCursor.cs | review_nopk_p4096 (3 tables, 3000-row one with deletes) | fixed |
| 3 | DateTime via FromOADate (throws, ms rounding) | Values.cs `EseDateTime` (raw bits, `TryGetTicks`/`ToDateTime`/`Iso` never throw, 100 ns); RecordDecoder.cs `Scalar`; EseDump `WriteValue`/`JsonEq` (bits compared) | review_values_p4096/p16384 (20 bit patterns incl. NaN, Inf, -0, 1e300, 5e-324); negctl2 (bits differing, iso identical) | fixed |
| 4 | Unicode text altered (lone surrogates) | RecordDecoder.cs `Scalar` (UTF-16 units copied with string.Create; cp 1252 round-trip check else `EseRawText`; other code pages: bytes + best effort, no throw); EseDump `{utf16le}` / `{cp,hex}` forms | review_values_* (lone surrogates in fixed, variable and LV; cp 1252 undefined bytes) | fixed |
| 5 | Version gate; spec contradiction | DatabaseHeader.cs `Parse` (1568 and updMajor <= 300, measured; large pages need >= 17); ESE97 derived tables: Catalog.cs `IsEse97Derived` + EseDatabase.ReadRows refuse (EseUnsupportedException), never NULL; dbheader.md 4.3a, delta9620.md 4.1 | review_ver_u000..u300 (7 accepted, dump equal), review_ver_u301/u400/major1567/major1569/u016 (refused, as the engine) | fixed (gate was already right; spec corrected). ESE97 rule: fail closed, not implemented (no sample exists) |
| 6 | Sibling-chain cycle hangs | BTreeCursor.cs (hop bound = pages in file, next must be a leaf with matching prev, strictly increasing live keys, leftmost prev 0, depth <= 64, child != self, space-tree and fPageLongValue checks, `ValidateLayout`) | fuzz targeted next=self / prev=self / next=prev-of-prev / next=huge (4 x 6 pages, 0 hangs) | fixed |
| 7 | Unbounded allocation from LVROOT ulSize | EseDatabase.cs `ReadLongValue` (lazy doubling buffer, 64-bit counters, size > Array.MaxLength refused, chunk size 1..page, LVROOT2 unknown flags refused), `ChunkSize` | fuzz targeted lvroot-size (0xFFFFFFF0, 0x7FFFFFC7, 0x40000000, 0x01000000, 0; 270 cases) | fixed |
| 8 | Uncontrolled exception types | Validations in Page.cs (`ReadNode`, `ValidateLayout`), RecordDecoder.cs (fixed area, tags, exact scalar lengths), Catalog.cs (typed cells, orphans, duplicates), Compression.cs; `EseGuard` backstop converts any remaining non-Ese exception to `EseCorruptException` and counts it in `Diagnostics.BackstopConversions` (the fuzz asserts 0) | `EseDump fuzz` 4321 cases over two runs | fixed for the clean path; `Log\`/`Redo\` not reviewed or fuzzed here |
| 9 | Single-bit page errors rejected | Checksum.cs `TryCorrectPage` (engine algorithm, page.md 4.9); EseDatabase.cs `VerifyOrCorrect` (option `CorrectSingleBitErrors`, event `PageBitCorrected`, in memory only, also `VerifyAllPages` and `LoadPageForReplay`) | review_ecc4k_data/tag/objid, review_ecc16k_blk0/blk1/blk3/rgcksum/pgnofld/2blocks (engine-corrected, equal dumps); review_ecc4k_cksum/twobit (engine -1018, refused); each also must fail by default | fixed, including review_ecc4k_flagbit (format flag bit cleared; the engine attached it, the binary retries with the new-format checksum, the reader now does too; UNVERIFIED.md 33) |
| 10 | Silent shadow catalog fallback | Catalog.cs `Load` (primary failure is the error unless `AllowShadowCatalogFallback`; sets `Diagnostics.CatalogFromShadow`, event `CatalogFromShadow`; header shadow and header-copy differences also raise events) | review_shadow_catalog_p4096 (engine -1018 on the damaged primary; default refused; option reads and reports) | fixed |
| 11 | Silent paths sweep | ParseTags trailing bytes and duplicate TAGFLD now errors; inconsistent page layout error; orphan/duplicate catalog rows error; unknown catalog row types (not obsolete 6, 7) Unsupported; LVROOT2 unknown flags refused | fuzz; regress | partially: MULTIVALUES count 0 still tolerated, XPRESS trailing payload still ignored (README "Known design limitations") |
| 12 | Design / API | PageCache.cs (bounded LRU, `EseOpenOptions.PageCacheBytes`), no EseStats in the read path (per-database `EseDiagnostics`), `IDisposable` guard (`ObjectDisposedException`), thread-safety contract in the `EseDatabase` summary and README, multi-valued default returns a one-element array (engine returns [77]) | review_values_* (MvDef); fuzz; regress | partially: rows still materialised and LVs eager; FileShare.ReadWrite torn reads documented; `Log\`/`Redo\` still use `EseStats` and static `RedoEngine.AllowPartial` (needs a Redo/Log change, below) |
| 13 | Test gaps | EseDump `Compare` bidirectional (tables, columns, indexes, segments, inheritedFromTemplate when expected has it, extra cells/rows, pageSize), typed cell comparison without lossy decoding; Gen2 (engine-written expected.json); `fuzz` command; negctl2 | all `review_*` regress cases; negctl2 5129/5129; fuzz | fixed |
| 14 | Spec contradictions and citations | catalog.md (4.5, 4.7a, 4.7b, 4.7), record.md (3.1a, 4.5, 4.7), dbheader.md 4.3a, delta9620.md 4.1, page.md 4.9, btree.md 4.4a, longvalue.md 4.4a and the lv.cxx:4739 citation (now lv.cxx:4660-4664 and 5052-5056), UNVERIFIED.md; dead template-bit branch removed from Catalog.cs | verify\audit_citations.py and audit_addresses.py run on every edited document: no new flagged citation (remaining flags pre-exist) | fixed |

Needs a change in code this pass was not allowed to edit: `Log\LogStream.cs` (12 calls), `Log\Checkpoint.cs` (2) and `Redo\RedoEngine.cs` (8) call the global static `EseStats.Count` (legacy, kept in
Exceptions.cs only for them), and `Redo\RedoEngine.cs:125` has the static mutable `RedoEngine.AllowPartial`. They should move to the per-database `db.Diagnostics.Count(...)` and to a
field/option of the replay. The page and header read paths used by replay (`EseDatabase.LoadPageForReplay`) already honour the ECC option and report through `db.Diagnostics`.

## 10. Replay review fix pass (2026-12-08): findings of review\REVIEW_replay.md

Scope: `Redo\` and `Log\` (plus two small hooks in shared files: `EseDatabase` is `partial`; `EseDump\Program.cs` calls `ReplayStrict`). Every fix was checked
against the engine source and, for behaviour, against databases written and recovered by the REAL engine (review\DirtyLab, esentutl recovery as the oracle).
New permanent cases: `sample\out\review_replay_*` (16 cases, each with a sibling `_recovered\test.edb`; expected.json is dumped from that recovered copy, never from this reader).

Results (review\out\reg7, EseDump regress): 68 of 68 OK, 0 mismatches. 23 cases have a recovered copy and go through the strict comparison
(`ReplayStrict.cs`, below): 22,720 pages compared node by node, 0 non-benign differences. Random workloads (DirtyLab rand seeds 1-12, newtable, flaginsert,
reuse, merge on 4096/8192/16384/32768): 0 mismatches, 0 non-benign (review\replay\batch3.txt, batch4.txt). Log corruption suite (ReplayLab `logtest`, 27 cases, run on
p4096 dirty3, p8192 dirty and review_replay_rand1_p32768): all pass. Log fuzz (ReplayLab `logfuzz`, 150 iterations each of byte, zero, trunc, hdr on dirty3): 0 hangs, 0 non-Ese exceptions.

| # | Review finding | Fix (file / method) | Covering test | Status |
|---|---|---|---|---|
| 1 | Create SE/ME FDP omit Root/Leaf flags and the external header | RedoEngine.ApplyCreateSEFDP / ApplyCreateMEFDP: flags `fPageFlags + Root + Leaf + NewRecordFormat`, SPACE_HEADER from `SpaceHeader()` (cpg, parent, pgnoOE, multiple) | strict compare (root external header differences are failures); review_replay_newtable_* | fixed |
| 2 | UndoInfo not adopted for Replace/ReplaceD | `AdoptUndoInfoKey` handles oper 2 (key, old data, bookmark data) | review_replay_rand*, flaginsert | fixed; FlagInsertAndReplaceData (31) with two rceids still refuses ("undo needs the UndoInfo record") |
| 3 | Delta / Delta64 skipped by dbtime recorded as Unknown | key taken from the record (key @0x36 / @0x3A, cbKey @0x2C), inverse delta recorded; Delta64 bounds check | review_replay_rand* (escrow columns) | fixed |
| 4 | Undo matches by key only | `UndoEntry.BmData`; `ApplyUndo` Match compares bookmark data on non-unique trees (page flag 0x400); Insert, FlagInsert and UndoInfo feed it | review_replay_rand4_dupundo_p4096 (a wrong-entry undo before the fix) | fixed |
| 5 | ChooseTag0 prefix capped at 64; compression of short prefixes | PageImage.ChooseTag0 uncapped; node compression only when the shared prefix is > 2; stored external header kept unless smaller; `ChooseTag0Thorough` fallback when a page does not fit | strict serialisation round trip of every overlay page | fixed |
| 6 | Log header validated only for geometry and checksum | LogStream: version rule (8.4000, update major <= 130; 7.3704 refused with a precise message), signLog (foreign files ignored, never mixed), generation from the header, chain (tmPrevGen, checksumPrev), abrupt end, missing generation with hints | logtest: version, signLog, foreign file, tmPrevGen, checksumPrev, truncated middle generation | fixed |
| 7 | Checkpoint handling refuses valid directories | RedoEngine.Run: *.chk filtered by signLog and checksum; more than one usable refused; none usable: start at the lowest generation present (LGFakeCheckpointToLogFile), refused when that is above lGenMinRequired | logtest: no checkpoint, corrupt, foreign, two checkpoints, low generations missing | fixed |
| 8 | Mid-log invalid sector truncates silently | LogStream.ReadGeneration: engine sector scan (stale, shadow repair, empty, zero); an invalid sector with no valid shadow, garbage after the tail, or a sector with a later position is JET_errLogFileCorrupt | logtest: mid-log flip, tail damage with and without shadow, garbage after the tail, later position, stale older sector | fixed |
| 9 | No page-newer-than-log detection | `NoteSkipped`: a record skipped by dbtime beyond the header's lGenMaxRequired is an error (FContainsDataFromFutureLogs) | all strict samples (no false positive) | fixed; negative case untested (needs a database flushed past its logs) |
| 10 | Opaque space pages stay opaque across reuse; RedoLevel ignores opaque | Opaque cleared by NewPage, CreateSE/ME root, ConvertFDP2, split destination; set only when a Create record actually clears the page; RedoLevel refuses a needed split of an opaque page | review_replay_pagereuse_*; logtest "no checkpoint" (replay from generation 1 used to mark real pages opaque and failed in Split2) | fixed |
| 11 | ConvertFDP2 clobbers root flags | flags unchanged; external header becomes the multiple-extent SPACE_HEADER | strict compare | fixed |
| 12 | pagediff / regress prove less than claimed | `ReplayStrict` (EseDump `strictcmp`, wired into `regress`): dbtime, flags, objid, links, external header, node count, per node key, data, deleted and version bits, serialisation round trip of every overlay page; only proven-benign categories counted | regress, 23 cases | fixed |
| 13 | Record-type table contradictions | LogRecordTable.cs; section 7 regenerated; each Ignored type cites the source line showing no page effect | `EseDump lrtyp` | fixed (the rest fails closed, below) |
| 14 | Single-database assumption | dbid learned from the log header attach list and CreateDB / AttachDB (signDb @0xC / @0x10); records of other databases are skipped and counted; DetachDB handled; an unknown situation refuses | review_replay_multidb_first_p4096 and _second_p4096 (two databases in one log set; the second case replays the other database from the same logs) | fixed |
| 15 | ReplayDiff.Apply has no bounds checks | header and length reads bounds-checked (EseCorruptException) | log fuzz | fixed |
| 16 | Observed, not diagnosed | delete then insert of the same key (FlagInsert, FlagInsertAndReplaceData) and page reuse reproduced; Split2 split operation 3 implemented | review_replay_flaginsert_*, pagereuse_* | fixed; the F11 catalog discrepancy could not be reproduced with the engine and is not diagnosed |

Strict comparison, benign categories (counts over the 23 cases): non-root tag 0 prefix choice 1394 (the engine's key-prefix choice; keys identical); engine dbtime ahead 616
(recovery-end work the logical replay does not do); node version bit 343 (version-store state at the end of recovery); page flag 0x2000 (NewChecksumFormat, set at flush) 22.
A root external header difference is a failure, never benign. Opaque pages (17 over all cases) are compared by identity (objid) only. `regress` reports a case with a
non-benign difference as STRICT and counts it as not OK.

Space-tree pages (decision for review item 2): real redo of space trees is NOT implemented. It needs SPIConvertUpdateOE/AE, SPIConvertCalcExtents, the split buffer and the
CSPExtentNodeKDF key and data formats (about the size of the rest of the redo engine), and no value read depends on it. The shortcut is kept and made provably safe:
(a) a page is marked Opaque only when a Create/Convert record actually clears it in this replay (a disk image that is already newer is complete and stays a real page);
(b) on an opaque page only space operations (LRPAGE flag 0x08) are accepted and they only advance dbtime; any tree operation, split, merge, undo, EmptyTree or FreeFDP touching it raises
EseCorruptException or EseUnsupportedLogRecordException; (c) NewPage, CreateSE/ME root, ConvertFDP2 and a split destination reset Opaque (page reuse);
(d) the strict comparison checks the identity of every opaque page against the engine.

Merge2: types 1, 2, 5 and 6 are exercised by engine-written databases (type 6 PartialLeft: review_replay_merge6_p4096 and _p16384, strict 0). Type 3 (PartialRight) is implemented
from the source, but the engine did not produce it in about 60 delete workloads (random, ascending, descending, delete-all; 4, 8, 16 KB): untested. Types 4 (EmptyTree) and 7 (PageMove)
fail closed. MacroAbort (13) is implemented; no engine-written log contains one (the engine writes it only when a split or merge fails at run time): untested.

Record types (section 7, regenerated): 38 Implemented, 46 Ignored, 19 NotImplemented. Implemented in this pass: CreateDB (14, as an attach), DetachDB (16), split operation 3
(FlagInsertAndReplaceData inside a Split2). Reclassified Ignored after reading the source: RecoveryUndo (17, 51), 45, 59, 46, 60, 66, 69, 70, 72, ShrinkDB (78, 94, 99: file size only), 81,
SignalAttachDb (97), ScanCheck2 (98), ExtentFreed (100, 101). Still failing closed, most likely in real logs first: Scrub (64: zeroes deleted-node data and unused pages; logical content
unchanged, but the page bytes and flags would differ and the SCRUBOPER and fill layout are not verified by a sample), PageMove (65) and RootPageMove (96) (online defragmentation and
shrink; parent and link rewrite), PrepCommit and PrepRollback (54, 55), obsolete 26-28 and 40-44, and 3, 4, 47, 56 (not records). Fragment records (76, 77) are consumed by the log
reader; one reaching the engine is a malformed stream.

Not done in this pass: (1) FlagInsertAndReplaceData UndoInfo adoption (two rceids); (2) Scrub, PageMove, RootPageMove, PrepCommit and PrepRollback; (3) migration of `EseStats.Count`
and the static `RedoEngine.AllowPartial` to per-database diagnostics (the clean-read reviewer's request; Log\ and Redo\ still use the legacy static counters); (4) a positive test for the
page-newer-than-log check; (5) real redo of space trees (above); (6) the torn-tail rules were tested by synthetic mutation of engine-written logs (logtest), not by a power-loss crash.

## 11. Real Windows databases (2026-12-08, coordinator run)

Copies of four databases from this machine, taken with a plain shared read (source size and timestamp unchanged during the copy;
`esentutl /mh` on each copy: Clean Shutdown), kept in `sample\real\<name>\pristine`. Oracle: `review\Gen2 dump` (ESE API, read-only
attach of its own copy, recovery off). The reader only ever saw the pristine copy. Row contents are not reproduced anywhere outside
`sample\real`.

| Copy | Source | Format, page | Tables / rows / indexes | Values+schema compared | Mismatches | selftest |
|---|---|---|---|---|---|---|
| `catdb_small` | `System32\catroot2\{127D0A1D-...}\catdb` | 1568.20.0, 4 KB | 3 / 1 / 3 | 51 | 0 | OK, 25 pages |
| `catdb_big` | `System32\catroot2\{F750E6C3-...}\catdb` (118 MB) | 1568.20.0, 4 KB | 3 / 177,379 / 3 | 358,727 | 0 | OK, 28,663 pages |
| `wu_datastore` | `SoftwareDistribution\DataStore\DataStore.edb` (47 MB) | 1568.300.620, 16 KB | 32 / 27,474 / 68 | 904,336 | 0 | OK, 2,695 pages |

| `srudb` | `System32\sru\SRUDB.dat` (79 MB, elevated copy from one volume shadow copy, with 10 log files and checkpoint) | 1568.300.620, 4 KB | 12 / 382,672 / 35 | 5,414,113 | 0 | OK, 19,172 pages |

selftest = every page checksum, and every key of every user tree found again by seek. Negative control: one cell changed in the
reader's `wu_datastore` dump gives exactly 1 mismatch. After the fixes below, `regress sample\out`: 68 of 68 OK, 0 mismatches.

Two reader defects found by these databases and fixed (neither was reachable by the generated samples):
1. A Unicode text value with an odd byte count (`wu_datastore`) was rejected as corruption. The engine returns it as is; the
   reader now returns `EseRawText` (`RecordDecoder.DecodeText`; `findings\record.md` corrected).
2. Index grbit lacked JET_bitIndexKeyMost (0x8000) when cbKeyMost > 255 (`catdb`). `IndexDef.KeyMost` added
   (`Model.cs`, `Catalog.cs`; `findings\catalog.md` corrected). The oracle prints this combination as a number (98307) because the
   managed enum has no name for the bit; `compare` converts a numeric expected value with the same flag-name table and keeps
   unnamed bits as hex, so a missing bit still fails.

Real log set (`EseDump logscan sample\real\wu_datastore\pristine edb`, output in `sample\real\wu_datastore\logscan.txt`): the 13
Windows Update generations 1925..1937 (log 8.4000.130.280) read from first to last with every sector checksum and generation chain
check passing: 53,069 records, 24 record types, every one Implemented or Ignored in section 7, none of the refused types (scrub, page
move, root page move, prepare-commit/rollback). `esentutl /ml` passes on the newest archived generation. This checks log parsing only.

SRUM log set (`sample\real\srudb\logscan.txt`): 10 generations of 64 KB log files (the generated samples and Windows Update use larger
files), 9,116 records, 20 record types incl. 97 splits and 96 merges, all Implemented or Ignored, no refused type.

Not covered by this test: all four copies were clean-shutdown (SRUDB.dat too, although its service was running: the shadow copy
caught it between sessions), so replay was not applied to real data. secedit.sdb was not touched; Windows.edb, WebCacheV01.dat and ntds.dit were not looked for.

Outputs of this pass (build with both fixes and `logscan`): `review\out\real_pass\` (`default.txt` 68 of 68 OK; `raw.txt` 45 of 68,
58,484 mismatches; `noundo.txt` 56 of 68, 50,455 mismatches; `fuzz.txt` seed 7, 40 s: 3,649 cases, 0 failures, 0 hangs).

## 12. Production pass of the library (2026-12-08)

Behaviour-preserving refactor in four passes (storage abstraction with `EseFile` / `EseContext`, removal of global statics, enums,
native integer types), each gated by `reader\_baseline\golden.sh`: 666 output files (regress in default, `--raw` and `--noundo`
mode, dumps and selftests of the four real databases, both log scans, the lrtyp table) byte-identical to the pre-refactor build.
Final build (after a review-fix round: `Validate()` hardened, unnamed and path-named parts, `.jtx`/`.jcp` names, an explicit
check for a non-positive log record size, 0 build warnings), coordinator run, outputs in `review\out\prod_pass\`: `default.txt` 68 of 68 OK, 0 mismatches; `raw.txt` 45 of 68,
58,484 mismatches; `noundo.txt` 56 of 68, 50,455 mismatches; `streams.txt` (every file through a non-file stream returning at most
1000 bytes per read) 68 of 68 OK with dumps identical to the path-based run; `fuzz.txt` seed 7, 40 s: 2,604 cases, 0 failures,
0 hangs, 0 backstop conversions (the library now builds with overflow checking on). `streams_unnamed.txt`, `streams_path.txt`,
`streams_mixed.txt`: the same stream regression with no part names, with full paths as names, and with only the checkpoint named:
each 68 of 68 OK with identical dumps. `validate.txt`: `EseContext.Validate()` on a clean database, a dirty set, a 10-byte stream
(reports the header problem) and a dirty set with one required log left out (reports generation 21 missing).
`verify\audit_enums.py`: 298 enum members compared with the definitions in the engine source, 0 real mismatches (1 false positive
on `CodePage.None`).

Deliberate differences, all on invalid input only: a catalog code page outside 0..65535 and a log file of more than 65536 sectors
are rejected; page numbers and sizes with the high bit set print as unsigned in messages; dbtime comparisons are signed, as in the
engine (differs only for dbtime >= 2^63).

Log suites on the final library (`review\ReplayLab` ported to the new API, outputs in `review\out\replaylab_new\`): `logtest` (24 cases per set; the "27 cases" in the Current status block is an earlier count) on
p4096\dirty3, p8192\dirty and review_replay_rand1_p32768: every case PASS, 0 FAIL; `logfuzz` 150 iterations each of byte, zero,
trunc, hdr on dirty3 (seed 1): 0 hangs, every outcome a clean replay or an `Ese*Exception`. The DirtyLab random-workload batches
were not re-run (they regenerate databases with the real engine).

## 13. Streaming reads, key lookup, index order, typed access (2026-12-08)

API added (`LongValue.cs`, `Keys.cs`, `EseDatabase.cs`): `ReadRows(table, EseReadOptions)` with column projection, deferred
long values (`EseLongValue`: `Size`, `OpenRead()` seekable chunk-by-chunk stream, `ToArray`, `GetValue`) **as the default**
(`EseReadOptions.Materialized` gives the old behaviour), `Index` / `StartKey` / `KeyPrefix` / `EndKey`; `FindRow` (key bytes),
`FindRowByValues`, `ReadIndex`, `EseKey.Make` / `CanMake`; `Row` indexers, `Get<T>`, `GetString` etc., `OpenStream`,
`GetValues`; `TableDef.PrimaryIndex` / `FindColumn` / `FindIndex`; `IndexDef.VarSegMac` / `HasTuples` / `IsConditional`.
Source snapshot: `_baseline\snap7_final`. Outputs: `review\out\streaming_pass\`.

Found and fixed on the way: the catalog table and its shadow, read as tables through `db.Tables`, decoded every fixed column
from offset 4 (the catalog's rows about its own columns store RecordOffset 4, catalog.md 2.4); the built-in layout is now used.
User tables were never affected (golden outputs identical).

One final run on the final build (0 build warnings):

| Check | Result |
|---|---|
| `_baseline\golden.sh` (666 files; dumps now made with `EseReadOptions.Materialized`) | GOLDEN: IDENTICAL; regress 68 of 68 OK (default), 45 of 68 / 58,484 (`--raw`), 56 of 68 / 50,455 (`--noundo`), as before |
| `--lazy regress`: default (deferred) rows, every long value pulled through its stream in 777-byte reads after a seek to the tail | 68 of 68 OK; all 75 dumps byte-identical to the materialized ones; also with `--streams` |
| `fuzz` 40 s seed 7 (materialized) and `--lazy fuzz` 40 s seed 11; the fuzz read path now also walks every secondary index, fetches each row by bookmark and looks one up by key | 2,911 and 3,233 cases, 0 failures, 0 hangs, 0 backstop conversions |
| `projtest`, 59 readable samples (18 are the corrupt / refused negative controls) | 0 mismatches: projected rows, deferred rows and 24 random-offset stream reads per long value against the full read |
| `projtest`, 4 real databases | 0 mismatches over 587,526 rows; 7,744 separated long values (802 multi-chunk), 185,856 random reads |
| `keytest`, 59 samples (system tables included) | 0 mismatches |
| `keytest`, 4 real databases | 0 mismatches: 589,027 primary keys and 775,404 secondary index keys rebuilt from row values equal the engine-written keys; 4,516 rows found again by key; 68 secondary indexes walked (790,810 entries), each entry resolved to its row; 1,207 prefix / range reads equal a full walk |
| `review\Fuzz`, `review\Targeted`, `review\ReplayLab` | build against the new library, 0 warnings (not re-run) |

Key segment types rebuilt against engine-written keys (samples and real databases): Long (ascending, descending, tagged), Short,
Currency descending, UnsignedByte, Bit, DateTime (ascending, descending), fixed Binary, variable Binary, tagged LongBinary,
fixed and variable Text cp 1252. 5 of the 39 secondary indexes of the Windows Update database and the Unicode indexes of the
samples have Unicode text segments: walked and resolved, keys not rebuilt (not supported). Not covered by any database:
GUID, IEEESingle/Double, UnsignedShort/Long/LongLong segments, SortNullsHigh, tuple and conditional indexes, and a text or
binary segment cut at KeyMost / VarSegMac (keys of exactly KeyMost bytes do occur: fixed-width primary keys).

## 14. Unicode text keys without Windows calls (2026-12-09)

API added: `EseSortTable` (`SortKeys.cs`: `Load(path | stream | bytes)`, `GetSortKey(text, flags, sortId)`, `Obstacle`,
`Version`, `SortIds`), `SortKeyFlags`, `EseContext.SortTable` / `AddSortTable`, `EseDatabase.SortTable` / `MakeKey` /
`CanMakeKey`, `EseKey.Make(sortTable, ...)` / `CanMake(..., sortTable)` / `Obstacle`, `IndexDef.LocaleName` / `LCMapFlags` /
`NlsVersion` / `DefinedNlsVersion` / `SortId` (catalog LocaleName, LCMapFlags, Version, SortID). The caller supplies
`SortDefault.nls`; the library calls no Windows API. Format and algorithm: `findings\sortkeys.md` (recovered from
kernel32.dll in IDA). Source snapshot: `_baseline\snap8_unicode_keys`. Outputs: `review\out\unicode_pass.gates.txt`,
`review\out\sortkeys\results.txt`.

Sort keys against Windows (LCMapStringEx on Windows 10.0.26200, NLS 6.5.2; `verify\sortkey_all.sh`):

| Check | Result |
|---|---|
| Corpora (307,629 strings each: every BMP code unit alone, sampled supplementary pairs, ASCII pairs, units in context, combining sequences, 60,000 random strings over 14 script pools) | 165 |
| Keys compared | 50,758,785, all identical |
| Sort ids covered (engine default flags 0x30401) | 72 of the table's 75 (every sort id a locale name of this build selects; 00000006, 00000042, 00000049 are not reachable) |
| Flag sets on en-US, ja-JP, hu-HU, fr-FR, tr-TR | 0x400, 0x401, 0x10400, 0x10401, 0x20400, 0x20401, 0x30400, 0x1400, 0x1404, 0x402, 0x404, 0x410, 0x420, 0x430, 0x30403, 0x30405, 0x8030401, 0x8010420 |
| Damaged weight tables (`sortkeyfuzz`, 30 s) | 16,851 tables, 3,120,800 keys: refused or built, 0 failures, slowest case 0.09 s |

Index keys against the engine (`keytest <edb> SortDefault.nls`; keys rebuilt from row values and compared with the keys
esent.dll stored):

| Database | Unicode segments rebuilt | Mismatches |
|---|---|---|
| `review\out\unikeys` (made by `review\UniKeys` through esent.dll: 36,463 rows from the corpus incl. texts of 100-1400 bytes and odd byte counts; 21 Unicode indexes over 11 sort ids and 8 flag sets, KeyMost 255/300/400/500/600/1000, VarSegMac 40/60, descending, two-segment; a Unicode primary key of 9,397 rows found by value) | 811,585 | 0 |
| 73 sample databases | 25,586 | 0 |
| Windows Update DataStore (real) | 1,572 | 0 |

Found on the way (keys.md 2.4): the engine builds an entry's key from the first KeyMost bytes of a value and doubles
that while the text segment does not fill its space; for KeyMost 255 it never doubles (254 bytes of text). Without this
rule 7,607 of the 802,295 keys of long texts differed. A one-byte Unicode value is refused by the engine
(JET_errUnicodeTranslationFail), so `MakeKey` refuses it too.

Refusals (no key rather than a wrong one): no weight table; the table's NLS version differs from the index's (exact
match, as FNORMNLSVersionEquals); sort id not in the table or not recorded; flags without LCMAP_SORTKEY or outside the
verified set; sort id flags the code does not know.

Limits: one NLS version (6.5.2) was available. kernel32 has four feature-switched variants in this code
(`findings\sortkeys.md` section 4); the reader follows what Windows 10.0.26200 produces. A build with other switch
states has the same NLS version and would differ for expansions made of special characters, stacked nonspacing marks and
Japanese repeat marks; nothing in the database records that. SORT_DIGITSASNUMBERS and LCMAP_UPPERCASE indexes are refused.

One final run on the final build, 0 build warnings (`_baseline\gates.sh`): `GOLDEN: IDENTICAL` (regress 68/68; raw 45/68
58484; noundo 56/68 50455); lazy regress 68/68 and 0 of 75 dumps differing; lazy + streams 68/68; fuzz 3,765 and 2,710
cases, 0 failures; projtest and keytest (with and without the weight table) on 73 sample databases 0 mismatches, 18
refused negative controls; four real databases 0 mismatches (4 multi-valued indexes not rebuilt by the test);
review\Fuzz, Targeted, ReplayLab build with 0 warnings.

## 15. Remaining key types, FindRows, test project (2026-12-09)

**Key types against the engine.** `review\UniKeys` now also makes table K (6,000 rows) through esent.dll with indexes on the
column types no sample had: GUID, IEEESingle, IEEEDouble (incl. +0, -0, NaN, infinities, denormals, extremes),
UnsignedShort, UnsignedLong, LongLong, UnsignedLongLong, plus Currency, DateTime, UnsignedByte, Short; ascending and
descending, JET_bitIndexSortNullsHigh, a five-segment mixed index, two conditional indexes (MustBeNull, MustBeNonNull),
IgnoreNull and IgnoreAnyNull. `keytest`: 25 indexes, 142,243 keys rebuilt from the row values, all equal to the stored
keys; no change to `Keys.cs` was needed. With sections 13 and 14 every column type is now checked against engine-written
keys. Still source-only: cutting a code-page text or binary segment at KeyMost / VarSegMac.

**FindRows.** `EseDatabase.FindRows(table, column | name, value, options, exact)` and `FindIndexFor`: rows by a column
value through an index that starts with the column (not tuple or conditional, not one whose ignore-null flags could hide
a match, Unicode text only with a matching weight table), else by a scan; the same rows either way (exact equality),
or `exact: false` for the index's own comparison. The value is converted as key building converts it and compared in
that form on both paths (an int, a decimal or a numeric string find the same rows of a numeric column; a value that
cannot be a value of the column is an ArgumentException with or without an index). `EseDump findtest <edb> [SortDefault.nls]` looks up, for every column
of every table, NULL and up to seven values taken from rows spread over the table (of a multi-valued cell alternately its first and
last value), and compares with a full scan:

| Database | Lookups (by index / by scan) | Rows found | Mismatches |
|---|---|---|---|
| 73 sample databases | all cases OK | | 0 |
| catdb_small | 230 (19 / 211) | 6,385 | 0 |
| catdb_big | 280 (41 / 239) | 9,987 | 0 |
| srudb | 1,081 (259 / 822) | 12,839,137 | 0 |
| wu_datastore | 2,099 (337 / 1,762) | 2,112,705 | 0 |
| unikeys (with the weight table) | 387 (129 / 258) | 53,476 | 0 |

The index-collation mode never returned fewer rows than the exact match and returned more in 13 lookups (4 in the samples, 3 in wu_datastore, 6 in unikeys: text differing in case, width or kana
type, or values longer than the key).

**Test project.** `reader\EseReader.Tests` (xUnit v3, `dotnet test`): 290 tests = API tests, sort-key tests (the 307,629-key
Windows corpus, damaged tables), the full regression, a short fuzz, and for each of the 91 sample databases the dump
tool's projtest, keytest and findtest. The 18 negative controls (named by their `regress.json`: 13 damaged on purpose and
refused with default options, 5 of a format version the engine refuses too) must fail with an EseException; the other
73 must pass each check. Result: 290 passed, 0 failed, 0 skipped, 4 minutes.

One final run on the final library build, 0 build warnings (`_baseline\gates.sh`, output `review\out\find_pass.gates.txt`):
`GOLDEN: IDENTICAL`; lazy regress 68/68, 0 of 75 dumps differing; lazy + streams 68/68; fuzz 3,384 and 3,115 cases, 0
failures; sortkeyfuzz 19,128 tables, 0 failures; projtest, keytest (with and without the weight table) and findtest on 73
sample databases 0 mismatches (18 refused negative controls); four real databases and unikeys 0 mismatches (944,549 index
keys rebuilt on unikeys); review\Fuzz, Targeted, ReplayLab build with 0 warnings; `dotnet test` 290 passed (the gate script now fails when it
does). Source snapshot:
`_baseline\snap9_find_tests`.

## 16. Project layout, sort enums, tests in the test project (2026-12-10)

**Layout.** `EseReader.slnx` with `src\EseReader`, `src\EseDump`, `src\EseReader.Tests`; shared `Directory.Build.props`
(warnings as errors, analyzers at latest-recommended) and `Directory.Packages.props`; one type per file in folders
(`Storage`, `Pages`, `Records`, `Schema`, `Keys`, `Log`, `Redo`, `Exceptions`, `Diagnostics`).

**Sort enums.** `SortKeyFlags` (every LCMapStringEx flag), `SortIdFlags` (per sort id: ThreeByteWeights 0x01,
ReverseDiacritics 0x10, DoubleCompression 0x20; 0x40 is set for two sort ids and tested nowhere in kernel32 or KernelBase,
named `Untested40`), `CaseWeights` (the case-weight byte; 0x04 is never tested alone, named `Untested04`). All tests use
`HasFlag`. Keys are unchanged: see the corpus run below.

**Tests.** The checks that were EseDump commands (regress, fuzz, projtest, keytest, findtest, sortkeytest, sortkeyfuzz)
are code of the test project (`Checks.cs`, `Fuzz.cs`) and run in-process; EseDump keeps the dump, compare and inspection
commands. The default tests use only `src\EseReader.Tests\Resources` (53 MB; README "Tests"): 9 engine-written databases
with the engine's dumps (4 of them dirty with logs), the `enginekeys` database (611 rows, 50 secondary indexes, every key
type), 25 negative controls and format versions as byte patches of two of the databases with what the engine did, and
17,649 sort keys from LCMapStringEx over 53 locale and flag sets that reach every sort id property, and 8 compressed
values as the engine stored them (all four supported schemes). Besides the whole-database checks there are tests per
type on these snippets: checksums and single-bit correction on the pages the controls damage, decompression, page tags
and nodes, file parts, the header and its shadow copy, opening, sort keys, dates, log positions. Result: 236 passed,
0 failed, 12 seconds; no test is skipped for missing data (the 7 explicit sweep tests are listed as not run).

Line coverage of the library by the default tests is 82.4 percent (branches 72.4). A separate run of only the full
sample sweep and the golden test gave 81.5 percent (70.4); the two runs are not subsets of each other. What the sweep
reaches and the default tests do not is mostly replay of record types that only the larger samples contain.

The same checks over the full data, as explicit tests (`tools\Invoke-Gates.ps1`, output `review\out\testmove.gates.txt`):

| Sweep | Result |
|---|---|
| Golden: regress in three modes, dumps of the four real databases, selftest, log scans | 666 of 666 outputs identical to `_baseline\golden.sums` (regress 68 of 68) |
| Samples: regress, deferred long values, deferred + plain streams | 68 of 68 each, 0 mismatches |
| Samples: projection, keys (with and without the weight table), FindRows | 73 read with 0 mismatches, 18 negative controls refused (`review\out\testmove.samples.txt`) |
| Samples: fuzz, two seeds, 40 s each | 0 failures |
| Real databases (4): projection, keys, FindRows | 0 mismatches |
| Full `review\out\unikeys` database | 944,549 of 944,549 index keys rebuilt with the weight table, 0 mismatches (`review\out\testmove.unikeys.txt`) |
| Sort-key corpora (`verify\New-SortKeyCorpora.ps1`): 165 files, 50,758,785 keys | 0 different, 0 refused |
| Damaged weight tables, 30 s | 0 failures |

These are the counts of section 15 and of the enum pass. The bash scripts `_baseline\gates.sh`, `_baseline\golden.sh` and
`verify\sortkey_all.sh` called the removed commands; they are deleted and superseded by `tools\Invoke-Gates.ps1` and
`verify\New-SortKeyCorpora.ps1`. Source snapshot: `_baseline\snap10_test_move`.

**Later the same day.** (1) The four always-false switches for newer kernel32 sort-key variants (Feature_FixBug32498229,
32772476, 32772516, 32793759) and their unreachable branches were removed from `EseSortTable`: Windows has them off, and
the 50,758,785 corpus keys are unchanged. (2) `EseCompression.Decompress` reads exactly what esent.dll 10.0.26100 reads.
A scrub marker (scheme 4: no data in the engine, warning 420) is now an `EseCorruptException` that names the scrub,
because the engine scrubs only orphaned long-value chunks and treats one on a referenced value as corruption; XPRESS9 and
XPRESS10 stay refused (`EseUnsupportedException`), as the engine has no decoder for them (-1620); scheme 0 and values
above 7 are corrupt. Scrub has no sample: the test uses the marker as `CDataCompressor::ErrScrub` writes it.

## 17. Native structures, span layer, Try* lookups, logging (2026-12-11)

No change to what is read: the gate (`tools\Invoke-Gates.ps1`) gives 666 of 666 golden outputs identical to
`_baseline\golden.sums`, including the 166 `.stats.txt` counter files, and the sample, real-database, sort-key and fuzz
sweeps pass. Default tests: 254, 247 passed, 0 failed, 7 explicit sweeps not run. `review\Fuzz` and `review\Targeted`
build against the changed library. Source snapshot: `_baseline\snap12_native_spans_logging` (before:
`snap11_before_native`).

**Flags.** Every test of an enum bit is `HasFlag`. The `bool` properties that repeated one flag are removed
(`Page.IsLeaf`, `Node.IsDeleted`, `ColumnDef.IsMultiValued`, `IndexDef.IsPrimary`, `TableDef.IsSystem` / `IsTemplate` /
`IsDerived`, `DatabaseHeader.IsDirty`, and the like). `CaseWeights.ContractionClass` is a two-bit mask whose test means
"either bit" and is written as two `HasFlag` calls.

**Native structures.** Each takes the raw bytes in its constructor, decodes every field there in offset order with the
engine's width and sign, and gives the layout in its XML documentation:

| Type | Engine structure | Size |
|---|---|---|
| `DatabaseHeader` (with `Signature`, `LogTime`, `BkInfo`, `LgPos`) | DBFILEHDR | 748 |
| `PageHeader`, `PageHeader2` | PGHDR, PGHDR2 | 40, 80 |
| `Tag` | CPAGE::TAG | 4 |
| `RecordHeader`, `TagField` | REC::RECHDR, TAGFLD | 4, 4 |
| `LvRoot` | LVROOT, LVROOT2 | 8, 9 |
| `LogFileHeader` (with `DbmsParam`, `AttachInfo`) | LGFILEHDR | 4096 |
| `Checkpoint` | CHECKPOINT | 4096 |

`DatabaseHeader.Validate` is apart from the decoding and keeps the order and messages of the checks. `Page` decodes its
header when created; its tags, nodes and common prefix stay lookups.

Checked by a fixture: the header fields a clean and a dirty database must have (`EseDatabaseOpenTests`), the checkpoint
and log headers of two dirty sets against the database header (`EseFileTests`: signatures, page size, version, the
tmPrevGen chain, the attachment list), and on every page of four databases the space accounting
`header + tag data + tag array + cbFree = cbPage`, `ibMicFree`, `cbUncommittedFree <= cbFree`, and for large pages the
page number and zero reserved bytes of PGHDR2 (`PageTests`).

Decoded but not checked by any fixture, because the samples hold only zero there or do not contain the case: the
backup, repair, scrub, ECC-fix and revert fields of DBFILEHDR and its three BKINFO; the DBMS_PARAM paths and limits; the
9-byte LVROOT2 and its flags (the samples have none); `PageHeader2.Checksum1`..`Checksum3` as
properties (the checksum code reads the same bytes itself).

**Span layer.** `Node` is a `readonly ref struct`: key prefix, key suffix and data are spans into the page, and keys
are compared without joining the two parts. `BTreeCursor` gives `Key` (a buffer it reuses) and `Data` as spans, valid
until it moves; `Seek` takes a span and copies nothing. `EseCompression` has `GetDecompressedSize` and
`Decompress(stored, destination)`; long-value chunks are decoded into the output or the stream's one chunk buffer, a
compressed column value into stack or pooled memory. `Row`, `IndexEntry` and `PageImage` stay the layer that owns
copies. Page buffers are allocated per page and never reused, so a span into a cached page stays valid.
`SpanReadTests`: a walk over the largest tree of a 4K and a 16K database allocates at most a key-buffer growth,
nothing per node; decompression into a buffer allocates nothing (`EseCompressionTests`).

**Try\* lookups.** `EseDatabase.TryFindTable`, `TryFindRow`, `TryFindRowByValues`, `TryFindIndexFor`, `TryMakeKey`;
`TableDef.TryFindColumn`, `TryFindIndex`, `TryGetColumn`; `LogStream.TryGetHeader`. `MakeKey` stays as the throwing
form.

**Logging.** `EseOpenOptions.LoggerFactory` replaces `DiagnosticsCallback`; `LogStream.Open` takes an
`ILogger<LogStream>`. The 38 messages are source generated (`Diagnostics\EseLog.cs`) and written where the event
happens. `EseDiagnostics` keeps only the three results (`CorrectedPages`, `CatalogFromShadow`,
`BackstopConversions`); its event list and counters are gone, with `EseDiagnosticEvent` and `EseDiagnosticKind`.
`EseDump` counts the messages itself (`CounterLog`) and writes the same `.stats.txt` files as before.
Microsoft.Extensions.Logging.Abstractions comes with the framework on net11.0, so there is no package reference.

**Left as it is.** `EseSortTable` keeps its file offsets as `int` (range-checked once when the table is loaded): they
are private indexes into its own buffer, not fields it exposes. The log record bodies that `RedoEngine` reads with
inline offsets became structures in section 18.

## 18. Log record structures (2026-12-11)

`RedoEngine`, `LogStream` and `LogRecordSize` read log records through structures in `Log\Records\` instead of inline
offsets. Layouts, widths and signs are those of `logapi.hxx` (DBTIME and CPG signed, `btsplit.hxx` for EMPTYPAGE).

| Type | Engine structure | Fixed size |
|---|---|---|
| `LrPage`, `LrNode` | LRPAGE_, LRNODE_ | 32, 44 |
| `LrInsert`, `LrFlagInsert`, `LrFlagInsertAndReplaceData`, `LrReplace` | LRINSERT, LRFLAGINSERT, LRFLAGINSERTANDREPLACEDATA, LRREPLACE | 50, 48, 52, 50 |
| `LrDelta32`, `LrDelta64` | _LRDELTA&lt;LONG&gt;, _LRDELTA&lt;LONGLONG&gt; | 54, 58 |
| `LrUndoInfo`, `LrUndo`, `LrSetExternalHeader` | LRUNDOINFO, LRUNDO, LRSETEXTERNALHEADER | 56, 51, 46 |
| `LrSplit`, `LrSplitNew`, `LrMerge`, `LrMergeNew` | LRSPLIT_, LRSPLITNEW, LRMERGE_, LRMERGENEW | 102, 110, 88, 96 |
| `LrEmptyTree`, `EmptyPage` | LREMPTYTREE, EMPTYPAGE | 46, 16 |
| `LrNewPage`, `LrCreateMeFdp`, `LrCreateSeFdp`, `LrConvertFdpObsolete`, `LrConvertFdp` | LRNEWPAGE, LRCREATEMEFDP, LRCREATESEFDP, LRCONVERTFDP_OBSOLETE, LRCONVERTFDP | 20, 56, 48, 60, 68 |
| `LrTrx`, `LrBegin`, `LrCommit`, `LrRollback`, `LrMacro` | LRTRX_, LRBEGIN, LRCOMMIT, LRROLLBACK, LRMACROBEGIN / LRMACROEND | 3, 4, 4, 4, 11 |
| `LrCreateDb`, `LrAttachDb`, `LrDetachDb` | LRCREATEDB, LRATTACHDB, LRDETACHCOMMON | 43, 75, 7 |
| `LrFragmentBegin`, `LrFragment` | LRFRAGMENTBEGIN, LRFRAGMENT | 7, 3 |

A record with a variable part is a `readonly ref struct` over the record: the fixed fields are decoded when it is
created, the key, data and preimage parts are spans cut on access, and `Length` is the size its own fields give.
`LogRecordSize.FixedPart` gives the fixed size per type from the same constants.

**Behaviour.** One change: a record shorter than the fixed part of its type is refused before it is decoded
(`EseCorruptException`, with type, position and both sizes). Before, such a record failed inside the handler that read
past its end. No fixture, `logtest` case or fuzz outcome is known to reach this refusal, so it is untested. Nothing else: the replay baseline taken before the change (dump, `--noundo` dump and comparison with the
engine-recovered database for every dirty sample, 158 outputs) is identical after it, and the gate gives 666 of 666
golden outputs.

**Checked.** `LogRecordTests` reads every record of four dirty log sets (more than 47,000): each structure's `Length`
equals the record's length, the trailing spans have the lengths the fields give, and page number, object id, dbtime,
level, operation, split and merge type and flag bits are in range (the test's own invariants, not engine checks). ReplayLab against this build:
`logtest` 24 of 24 on three dirty sets; `logfuzz` (150 each of byte, zero, trunc, hdr) gives the same outcomes as
before, no hang and no exception outside `Ese*Exception`.

**Not checked by a fixture.** `LrDetachDb`, and `LrEmptyTree` with `EmptyPage`: no test fixture holds a DetachDB or
EmptyTree record. Refresh, MacroAbort and BeginDT are also absent, but are read with `LrTrx`, `LrMacro` and `LrBegin`,
which other types exercise. `LrCreateDb.UsVersion` / `UsUpdateMajor` and the `LrSplit` / `LrMerge` fields the replay
does not use (uncommitted-free counts, size totals beyond `cbSizeTotal <= cbSizeMaxTotal`) are decoded without an
assertion of their own.

Default tests: 259, 252 passed, 0 failed, 7 explicit sweeps not run. `review\ReplayLab` builds against the reader with
`-p:ReaderDll=...` (four lines in `LogFuzz.cs` and `LogTest.cs` changed for `Checkpoint.LgposCheckpoint`, so it no
longer builds against its default, the older `..\replay\snap\EseReader.dll`); `review\replay\fix\EseDump` uses its own older
copy of the reader and was not rebuilt. Source snapshot: `_baseline\snap13_log_records`.

## 19. Repository layout and names (2026-12-11)

The reader moved out of the research folder into its own repository, `EseNT`, with the repository layout of the coding guidelines (what is still unmet is in `PLAN.md`).
No change to what is read: `tools\Invoke-Gates.ps1 -Dataset <folder>` gives `GATES OK` on the renamed projects, run on
the staging copy the repository was then copied from (in the repository itself: build and default tests) (default
tests 259, 252 passed, 7 explicit; all 7 sweeps passed, the golden test with 666 of 666 outputs equal to the baseline
recorded before the move).

| Before | Now |
|---|---|
| `EseReader.slnx` | `EseNT.slnx` |
| `src\EseReader` (namespace `EseReader`) | `src\EseNT.Core` (namespace `EseNT.Core`) |
| `src\EseDump` | `src\EseNT.Cli` |
| `src\EseReader.Tests` | `src\EseNT.Core.Tests`; its helpers `TestData`, `Checks`, `Fuzz` are `src\EseNT.Testing` |
| `src\EseReader.Tests\Resources` | `samples\`, linked into test projects as `Resources` by `Directory.Build.props` |
| `findings\*.md` (research folder) | `docs\spec\` |
| `RESULTS.md`, `SPEC_GAPS.md` | `docs\`, with the new `docs\PLAN.md` |
| `ESE_SAMPLE_ROOT`, `ESE_REAL_ROOT`, `ESE_SORTKEY_CORPUS`, `ESE_GOLDEN_SUMS` | one variable, `ESENT_DATASET`, with fixed folders below it |
| `_baseline\golden.sums` | `sample\golden.sums` of the dataset |
| `_baseline\snap*` source snapshots | git history |

The rename is textual (`EseReader` to `EseNT.Core`, `EseDump` to `EseNT.Cli`) and was compared file by file with the
sources before the move: 158 files, no other difference outside the four files changed for the testing project and the
dataset variable. New: `.gitattributes`, `.github\` (CI: build and default tests; dependabot).

Not moved: the dataset and research folders (`sample\`, `review\`, `verify\`, `ref\`, `decomp\`). Copies of real
databases stay in `sample\real` there. `review\ReplayLab`, `review\Fuzz` and `review\Targeted` still reference the old
names and were not rebuilt against this repository. Open items against the guidelines are in `PLAN.md`.

## 20. Folders by kind, large files split (2026-12-11)

Files were moved and eight large files were split into partial classes. No line of code changed apart from the word
`partial` on six class declarations (`RedoEngine`, `Checks`, `EseSortTable`, `Fuzz`, `RecordDecoder`, `LogStream`). The namespaces were then changed by the owner to follow
the new folders (commit "Restructure").

Moves in `EseNT.Core` (`git mv`, 78 files):

| To | What |
|---|---|
| `Enums\` | the 47 enum and flag files of `Keys`, `Log`, `Log\Records`, `Pages`, `Records`, `Redo`, `Schema`, `Storage` |
| root | `EseOpenOptions` (from `Storage`) |
| `Headers\` | `DatabaseHeader`, `BkInfo`, `Signature`, `LogTime` (from `Storage`) |
| `BTree\` | `BTreeCursor` (from `Pages`) |
| `Values\` | `Row`, `IndexEntry`, `EseLongValue`, `EseRawText`, `EseDateTime`, `EseCompression` (from `Records`) |
| `Log\` | `LogRecordTable` (from `Redo`) |
| `Internal\` under its area | the 15 non-public types (`RedoEngine`, `PageImage`, `RecordDecoder`, `EseCatalog`, `PageCache`, `LogChecksum`, ...) |

Splits (members moved whole, in their original order):

| File | Lines before | Parts |
|---|---|---|
| `Redo\Internal\RedoEngine.cs` | 2410 | `.cs` 531, `.Undo.cs` 392, `.Split.cs` 595, `.Merge.cs` 389, `.Node.cs` 345, `.Space.cs` 222 |
| `EseDatabase.cs` | 1026 | `.cs` 219, `.Pages.cs` 197, `.Rows.cs` 460, `.LongValues.cs` 198 |
| `EseNT.Cli\Program.cs` | 1603 | `.cs` 138, `.Dump.cs` 380, `.Streams.cs` 273, `.Compare.cs` 477, `.Replay.cs` 221, `.Log.cs` 157, and `RegressSidecar.cs` 57 |
| `EseNT.Testing\Checks.cs` | 856 | `.cs`, `.Find.cs`, `.SortKey.cs`, `.Regress.cs` |
| `Keys\EseSortTable.cs` | 795 | `.cs` 211 (the table), `.Builder.cs` 592 (the nested `Builder` of one sort key) |
| `EseNT.Testing\Fuzz.cs` | 541 | `.cs` 281 (the run), `.Cases.cs` 280 (mutations and repairs) |
| `Records\Internal\RecordDecoder.cs` | 528 | `.cs` 186 (fixed and variable columns), `.Tagged.cs` 220, `.Scalar.cs` 146 |
| `Log\LogStream.cs` | 520 | `.cs` 266 (names, headers, versions), `.Read.cs` 271 (generations and records) |

Check of the splits: each original (`git show HEAD:<file>`) was compared with its parts. Every non-blank line of the
original is in exactly one part and in the original order within it (2125, 886, 1391, 758, 691, 472, 455 and 434
lines, in the order of the table); the only added
lines are the repeated usings, the namespace line, the class declaration and its braces. Line endings (LF) and the
absence of a BOM are unchanged.

Result: build 0 warnings, 0 errors; `tools\Invoke-Gates.ps1 -Dataset <folder>` run in this repository gives `GATES OK`
(default tests 259, 252 passed, 7 explicit; the 7 sweeps passed, the golden test included). This is also the first full
gate run on this repository itself. The namespace change was being made while that gate ran, so the gate may have
built the tree before it; on the committed tree with the new namespaces the build (0 errors) and the default tests
(259, 252 passed, 7 explicit) were run, the sweeps were not repeated. The last four splits of the table were made
after that commit; the full gate was then run again on the tree with the new namespaces and all eight splits:
`GATES OK` (default tests 259, 252 passed, 7 explicit; the 7 sweeps passed, the golden test included).

Largest files now: `RedoEngine.Split.cs` (595 lines), `EseSortTable.Builder.cs` (592, one nested type),
`DatabaseHeader.cs` (560, one structure).

## 21. Review of the project and its fixes (2026-12-22)

Three wrong results, each reproduced on the samples before the fix and now covered by a default test:

| What | Before | After | Test |
|---|---|---|---|
| `FindRows(column, null)` on a multi-valued column (7 columns, 49 rows without a value in the samples) | 0 rows | 49 | `ApiTests.FindRows_Null_FindsRowsWithoutAValueInAMultiValuedColumn`, and the oracle of `Checks.FindTest` |
| Exact search on a code page 1252 column for a character the code page lacks (U+0100) | the rows holding the similar `A` (7) | `ArgumentException` | `ApiTests.CodePageText_*` |
| Dirty database without a checkpoint whose logs have 8-digit names (3 of the 4 dirty samples, renamed in memory) | refused, "2 log sets match" | opens, same rows as with the checkpoint | `EseDatabaseOpenTests.Open_DirtyDatabaseWithoutACheckpoint_FindsItsLogSet` |

The last one came from separating base name and digits by pattern. A base name has exactly 3 characters
(JET_paramBaseName), which is now the rule, so "edb", itself hex digits, is not ambiguous either.

Other changes:

- Replay undo: debug output of row keys removed (an exception message no longer has key bytes either); a node is matched by
  key and, on a non-unique tree, always by its data; the pages of a tree are looked up through an index built per undo
  pass instead of scanning the whole overlay per operation. `PageImage` has no static state.
- `BTreeCursor`: binary search within a page for seek and descend.
- `EseGuard`: running out of memory is no longer reported as damaged data. `ReadDbHeaderGenerations` refuses a file too short for a header.
- Logging: extension-style messages that name the page, log position, table or size; `ILoggerFactory` at every public
  entry point (`LogStream.Open`, `ReplayHeader.ReadCheckpoint`, `EseContext.Validate`), never null in `EseOpenOptions`.
- API: `TableDef.Columns`, `DeletedColumns` and `Indexes` are read-only collections; `EseDatabase.Open(context, leaveOpen)`
  can take ownership of the context.
- Leftovers of the split: 180 unused usings, doc comments attached to the wrong member, damaged source references.
- `tools\Gates.cs` replaces `tools\Invoke-Gates.ps1` and runs the four sweep groups at the same time.

Result: `dotnet run tools\Gates.cs -- <dataset>` gives `GATES OK` in about 4 minutes (9 before): build 0 warnings, 0 errors;
default tests 291, 284 passed, 7 explicit; the 7 sweeps passed, the golden test against the unchanged baseline.

## 22. net10.0 next to net11.0 (2026-12-22)

Every project targets `net10.0;net11.0`. No source file of the library changed. On net10.0 the library references
Microsoft.Extensions.Logging.Abstractions 10.0.16; the net11.0 part of the package has no dependency.

One test differed: `SpanReadTests.Cursor_WalkOverCachedPages_AllocatesNothing` measured about 96 bytes per node on
net10.0. The cause is the first JIT tier of that runtime, which boxes the operands of `Enum.HasFlag`; with quick JIT off
the walk allocates nothing on either runtime. The test projects now set `TieredCompilationQuickJit` to false, so that
allocation tests measure optimized code. Until the JIT has optimized a method, a net10.0 process does have these allocations.

Result: `GATES OK`: build 0 warnings, 0 errors; default tests on both frameworks (2 x 291, 2 x 284 passed, 7 explicit each);
the golden test on both against the unchanged baseline; the other sweeps on net11.0.

## 23. Preparation of 0.1.0-preview (2026-12-22)

`SortDefault.nls` is a file of Windows and is no longer in the repository or its history. The tests read the one of the
running system. When it is missing or its NLS version is not that of `SortKeys.json`, the default tests that need it are
skipped and the sweeps fail. Checked with a copy of the test binaries whose recorded version was changed: 0 of 291 failed,
87 skipped. `tools\MakeTestResources.cs` no longer copies the file; a rebuild gave the same files as `samples`.

Added: LICENSE (MIT), `THIRD-PARTY-NOTICES.md` (the ESE source), package metadata and a README for the package, and the
release workflow. The package was used from a small program on net10.0 and net11.0 to read a dirty sample database.

Result: `GATES OK` with the unchanged baseline. The two workflows have not run yet.

## 24. Sorting tables: `NlsSortTable` and `NlsSort` (2026-12-22)

`EseSortTable` is gone. `EseNT.Core.Sorting` replaces it:

- `NlsSortTable` is the file (`FromPath`, `FromStream`, `FromBytes`, `Version`, `Sorts`, `DefaultSort`, `TryGetSort`).
- `NlsSort` is one sort id of it (`Id`, `Flags`, `IsSupported`, `TryGetSortKey` into a span, `GetSortKey` as a new array).
- `Sorting\Internal\` has one structure per layout of the file, each decoded in its constructor (`SortDefaultHeader`,
  `SortIdEntry`, `SortCompressionHeader`, `SortWeight`, `SortExpansion`, `JamoWeight`), and `SortKeyBuilder`, which builds
  one key. `ScriptMember` names the special values of the weight entries.
- Every read of the file goes through one bounds check that throws `InvalidDataException`; no index exceptions are caught.
- Writing a key into a span allocates nothing once its buffers suffice (test).

An empty GUID no longer stands for the default sort; use `DefaultSort`. The reason `EseKey` gives when a table lacks a
sort id or a sort cannot use an index's flags is worded differently.

Result: `GATES OK` with the unchanged baseline. `TryGetSortKey` replaced a span overload and a length method after that run;
the default tests (2 x 295, 2 x 288 passed, 7 explicit each) and the two sort key sweeps passed again with it.

## 25. Test data made by the repository (2026-12-22)

`EseNT.SampleGenerator` replaces the generators of the research folder and `tools\MakeTestResources.cs`. No code of the
reader takes part: esent.dll writes, recovers and dumps the databases, LCMapStringEx gives the sort keys.

**Sort keys.** The sweep no longer reads 3.2 GB of recorded keys; it asks the running Windows. The generated cases and
strings were checked against the recording first: the same 165 locale and flag sets, all 247,629 fixed strings, and
50,758,785 recorded keys equal to those of the running Windows. `SortKeys.json` comes out byte for byte the same.

**Databases.** 48 cases and the 25 damaged copies.
`ver_u300` of the old set is not made: it is byte for byte `values_p4096`. Of the 42 cases with an engine dump from before, the reader's dump of the
new database equals that old dump in 40, 0 mismatches. The other two are `merge6_p16384` and `mergeall_p4096`: the old
generator failed with an exception there before its last commits were on disk, so its databases kept 15 and 28 rows that
were meant to be deleted; every other row is equal. Every log record type that replay applied or undid in the old set also
occurs in the new one, and none is unimplemented. How many records are applied and how many skipped differs from run to
run, because the engine decides when it writes a page.

New are four cases that the exception had cut off: `mergewaves` (deletes in four waves with page merges between them) and
`pagereuse_filled` (a new table written over the pages of a deleted one), each on two page sizes, and `emptytree` (below).
`enginekeys` is now part of the sample set.

**A wrong result in replay, fixed.** One generated `mergeall` database had an index whose tree became empty within the
replayed logs. The reader refused to read that index: `internal page 35 has no nodes`. The EmptyTree log record (48) removes
the last node of the root and also makes the root a leaf (`NDSetEmptyTree`, node.hxx 590), and it marks the freed pages empty
(`NDEmptyPage`); `ApplyEmptyTree` and `redo.md` 5.8a had only the removal of the nodes. No earlier sample had reached the
record with a tree that was read afterwards. `emptytree` now reaches it for all three trees (12 of 12 runs), with every page equal to the
engine's recovered copy, and is part of `samples`: without the fix 7 default tests fail.

**Sweeps.** Lookups are one test per database. The dataset is the folder with `out`, `real` and `golden.sums`; the sweeps
over it are skipped without one. The gate fails when a sweep runs no test or skips one.
