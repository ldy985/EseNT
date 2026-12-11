# Separated long values (LV): on-disk format (longvalue area)

Binary: esent.dll 10.0.26100 (DB format 1568.300.620). Source: ref/ese-src (2022, DB 1568.290.600).
Evidence tags: `SRC file:line` = public source; `BIN-OK func @ addr` = confirmed in the binary (IDA);
`SAMPLE` = verified by `verify\longvalue_verify.py` on real bytes; `UNKNOWN` = not established.
Builds on `findings\btree.md` (tree walk, node layout, flags) and `findings\compression.md` (scheme decode).
Not re-derived here: record format of the in-record LID field (see section 2.6 for the bytes only).

> **Corrections (2026-12-07, Phase-1 gap pass):** (1) 4.2: LVChunkMax precedence stated (catalog column wins when present; formula is the fallback; catalog.md 2.3). (2) 2.2 LID64 threshold (0x8000000080000001) confirmed against source (rec.hxx:114); record.md 2.10 corrected to match. (3) Section 8c (verification status) added.
>
> **Corrections (2026-12-07, review fix pass):** (1) The earlier citation of line 4739 of the LV source file for the 0xFFFFFFFF refcount (2.3 and 4.4 step 5) was unsupported: the lines around it are an unrelated LVCorrupted offset check.
> The partially-deleted test is at lv.cxx:4660-4664 (InvalidLVRefcount firewall, JET_errInternalError).
> The refcount-only path returns JET_errRecordDeleted (lv.cxx:5052-5056). (2) New 4.4a: size and chunk validation rules a reader must apply before allocating.

## 1. Summary

- Format matrix (section 8b): LID32 keys in the 8020/7060 samples, LID64 in 9400 and 9620; XPRESS (3) in 8020/9400, LZ4 (7) in 9620. Every sample reproduces all 840 expected LVs byte-for-byte.

- A separated long value (LV) is stored outside the record, in one LV B+tree per table (the sample has one LV tree,
  objid 14, shared by all LV columns of table `Simple`; root pgno 34 at all four page sizes). Pages of the tree carry
  fPageLongValue (0x80). The owned/available space trees of that tree also carry 0x80 (plus 0x20): exclude 0x20.
- The record holds only a LID (LE, 4 bytes for LID32, 8 bytes for LID64). The LID is the key prefix in the LV tree.
- Per LID the tree holds one LVROOT node (key = LID, big-endian; data = refcount + logical size, 8 bytes, or 9 bytes
  with a flags byte) followed by chunk nodes (key = LID + big-endian byte offset; data = the chunk bytes, stored
  uncompressed or compressed).
- Chunk size C is fixed per table by JET_paramLVChunkSizeMost (or the catalog LVChunkMax if present): 4014 (4K),
  8110 (8K), 4050 (16K, a constant, not the page formula), 8150 (32K). Chunk i covers offsets [i*C, min((i+1)*C, ulSize)).
- A chunk is compressed iff its stored length is smaller than its logical length. There is no compression flag on
  the node. Each chunk is compressed on its own and carries its own scheme header (compression.md).
- Reader: find the LVROOT by LID, read ulSize, then read chunks in offset order until ulSize bytes are produced.
  Refuse encrypted LVs (LVROOT2 fFlags bit 0x01).
- Verified: on all four clean samples, all 840 live LVs reassemble exactly (decoded chunk lengths, offsets, total = ulSize),
  and every reassembled LV equals one expected Simple value byte-for-byte (multiset match, 0 left over).

## 2. Structures

### 2.1 LV tree location

| Item | Value | Evidence |
|---|---|---|
| Tree root | Found by fPageRoot + fPageLongValue (0x80) and not fPageSpaceTree (0x20). Sample: pgno 34, objid 14, 4K/8K/16K/32K | SAMPLE (`longvalue_verify.py` find_lv_roots) |
| Space trees of the LV tree | pgnoOE = 35, pgnoOE+1 = 36 (SPACE_HEADER tag 0 of root 34, multi-extent). Pages 35/36 carry 0x80 and 0x20, objid 14, 4-byte BE pgnoLast keys | SAMPLE (`btree_walk` SPACE_HEADER check); btree.md 2.4 |
| Catalog link (table -> LV tree pgnoFDP) | Not decoded here. Walker picks the one non-space LV root; the catalog worker owns the type-4 row | UNKNOWN (catalog worker) |
| One LV tree per table | All four LV columns of Simple (Note, Blob, Multi, Zip, ZipBin) live in the single objid-14 tree (LV count per column adds to 840) | SAMPLE |
| Page flags | 0x80 = fPageLongValue | SRC inc/cpage.hxx flags (delta9620.md section 3.1) |

### 2.2 LV node keys

LID rule: bit 63 set = LID64 (`lid64Flag`), otherwise LID32 (LID32 max 0x7FFFFFFF). SRC inc/rec.hxx:107-115, 152-156.

| Node | Key bytes | Key length | Data | Evidence |
|---|---|---|---|---|
| LID32 root | BE u32 lid (MSB clear) | 4 | LVROOT / LVROOT2 | SRC inc/lv.hxx:179-203 (LVRootKeyFromLid, LVKEY32 path); BIN-OK ErrLVIInsertLVROOT @ 0x18007E57C (`v5 >= 0` -> 4-byte ROL4 byte swap) |
| LID64 root | BE u64 lid (bit 63 set) | 8 | LVROOT / LVROOT2 | SRC inc/lv.hxx:179-203; BIN-OK ErrLVIInsertLVROOT @ 0x18007E57C (`_byteswap_uint64`) |
| LID32 chunk | BE u32 lid, BE u32 offset | 8 | chunk bytes | SRC inc/lv.hxx:53-60 (LVKEY32), 205-231 |
| LID64 chunk | BE u64 lid, BE u32 offset | 12 | chunk bytes | SRC inc/lv.hxx:37-51 (LVKEY64), 205-231; BIN-OK FLVCompressedChunk @ 0x1801199E8 (key length 12 -> offset at bytes 8..11, lid 0..7; 8 -> offset in last 4 bytes) |

Distinguishing rule (SRC inc/lv.hxx:99-177 FIsLVRootKey / FIsLVChunkKey):
- key length 4 -> LID32 root.
- key length 12 -> LID64 chunk.
- key length 8 -> LID64 root if byte 0 bit 7 is set (LVKEY_BUFFER.fLid64, lv.hxx:72-97); otherwise LID32 chunk.
  Safe because a LID32 never has bit 31 set.
- any other length -> corrupt (`LvNodeKeySizeMismatch`).

Ordering: a unique tree compared as raw bytes (SRC daedef.hxx compare, btree.md 4.4). Each LVROOT key is a prefix
of its chunk keys, so for one LID the root sorts first, then chunks by ascending offset; LIDs ascend. SAMPLE: the
walker found strictly ascending keys with 0 order failures in all four samples.

Offsets: the offset in a chunk key is a multiple of C (`ulOffset % cbLVChunkMost == 0`, SRC lv.cxx:1307-1326,
RECCHECKLV lv.cxx:6546+). In the samples the offsets are exactly i*C (see 4.2).

Byte order of the key vs the record: the key is big-endian (UnalignedBigEndian, SRC lv.hxx:37-60). The LID
inside the record is little-endian (see 2.6).

### 2.3 LVROOT (8 bytes) and LVROOT2 (9 bytes)

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x00 | 4 | u32 LE | ulReference | Reference count (number of record references). Sample: 1 for all 840 LVs. 0 = unreferenced (cleanup pending). 0xFFFFFFFF = partially deleted | SRC inc/rec.hxx:235-240 (LVROOT); SRC lv.hxx:415-418 (FPartiallyDeletedLV, ulMax); SAMPLE ulReference histogram {1: 840}; BIN-OK ErrRECRetrieveSLongField @ 0x1800861A0 (`*v29 == -1` -> FirewallTag "InvalidLVRefcount"; SRC lv.cxx:4660-4664: `if( plvroot->ulReference == ulMax ) { FireWall( "InvalidLVRefcount" ); Error( JET_errInternalError ); }`) |
| 0x04 | 4 | u32 LE | ulSize | Logical (uncompressed, decrypted) size of the whole LV in bytes. Not the stored size. Sample: min 2000, max 200000 | SRC lv.cxx:4538+ (ErrRECRetrieveSLongField: `ulActual = ulLVSize - ibGraphic`); SAMPLE: sum of decoded chunks == ulSize for all 840 LVs at 4 page sizes |
| 0x08 | 1 | u8 | fFlags (LVROOT2 only) | bit 0x01 = fLVEncrypted. Other bits unused in source | SRC inc/rec.hxx:242-253 (LVROOTFLAGS, LVROOT2), :244 fLVEncrypted |

Size selection: the 9-byte LVROOT2 is written only when fFlags != 0; otherwise 8 bytes. SRC lv.cxx:5410-5432 (ErrLVIInsertLVROOT,
"Only use new size LVROOT if any flags are set"); BIN-OK @ 0x18007E57C (`v14 = v4 + 8`, v4 = fFlags != 0). A reader
must accept both lengths (RECCHECKLV, lv.cxx:6546+: `sizeof(LVROOT) != Cb && sizeof(LVROOT2) != Cb` -> corrupt).
SAMPLE: 840 of 840 roots are 8 bytes; no LVROOT2 present.

### 2.4 Chunk data

| Form | Stored length | Logical length | Meaning | Evidence |
|---|---|---|---|---|
| Uncompressed chunk | == min(C, ulSize - offset) | same | raw bytes | SRC lv.cxx:1307-1326; BIN-OK FLVCompressedChunk @ 0x1801199E8 |
| Compressed chunk | < min(C, ulSize - offset) | min(C, ulSize - offset) | one compressed stream: byte 0 scheme (bits 3-7), then the scheme's own header (compression.md 2.1). Schemes seen in sample: 7 (LZ4, 3-byte header), 2 (7-bit Unicode) | SRC lv.cxx:1354-1478 (ErrLVITryCompress: keep compressed only if smaller); compression.md 4.7 |

There is no per-chunk compression flag. The node flag fNDCompressed (0x04) is the key-prefix count word
(btree.md 2.1, SRC node.hxx:249); it is unrelated to data compression. SAMPLE: flags 0x04 appear on LV nodes
(4K: 241 chunk nodes, 23 root nodes) and the walker rebuilt their full keys without error.

### 2.5 Encrypted chunks

When LVROOT2 fFlags & 0x01: each chunk is compressed (if worthwhile) then AES-256 encrypted with the table's key
(SRC lv.cxx:1434-1465; decrypt first, then decompress: lv.cxx:1670-1700 ErrLVRetrieve). The stored length then
includes encryption overhead (CbOSEncryptAes256SizeNeeded; formula not read). A read-only driver must refuse.
Not present in the samples. UNKNOWN: exact overhead formula (not needed).

### 2.6 LID inside the record (linkage only; record worker owns the field)

- LID64: 8 bytes LE (`UnalignedLittleEndian<_LID64>`); LID32: 4 bytes LE. SRC inc/rec.hxx:943-960 (CbLVSetLidInRecord);
  `LvId::FromULE` (rec.hxx ~128-143) picks the width by the field length (8 or 4).
- The LID value is the same number as the LV key lid, with byte order reversed (LE in record, BE in tree).
- A reader needs the width: the field length tells it (8 = LID64, 4 = LID32).

## 3. Constants / flags / enums

| Value | Name | Meaning | Evidence |
|---|---|---|---|
| bit 63 (0x8000000000000000) | lid64Flag | set = LID64 | SRC inc/rec.hxx:112 |
| 0x7FFFFFFF | lid32Max | max LID32 | SRC inc/rec.hxx:111 |
| 0x8000000080000001 | lid64First (computed) | first LID64 issued; sample range starts here | SRC inc/rec.hxx:114 (value = lid64Flag \| (lid32Max+2)); SAMPLE min LID 0x8000000080000001 |
| note | source comment error | rec.hxx:84-90 and rec.hxx:114 comment say 0x8000000010000001; the expression and the sample give 0x8000000080000001 | SAMPLE |
| 0xFFFFFFFF | ulMax (partially deleted) | FPartiallyDeletedLV | SRC inc/lv.hxx:415-418 |
| 0x01 | fLVEncrypted | LVROOT2 fFlags | SRC inc/rec.hxx:244 |
| 42 | LVChunkOverheadCommon | chunk overhead constant | SRC inc/cpage.hxx:1132 |
| 40 / 80 | PGHDR / PGHDR2 size | small / large page header | SRC inc/cpage.hxx:1133-1134; BIN-OK InitVariablesWithPageSize @ 0x180139B88 (`v1 - 82`) |
| 1023 | cbLVIntrinsicMost (default preferred intrinsic size) | an LV is separated when its size is > this (default) | SRC inc/rec.hxx:610 (cbLVIntrinsicMost), lv.cxx:2444-2451, 2762-2763 (`fForceSeparateLV = cbIntrinsicPhysical > cbPreferredIntrinsicLV`); BIN-OK ErrRECSetLongField @ 0x18008F0A0 (`v17 = 1023`) |
| 128 / 500 / 1024 | cbMinChiSquared / dChiSquaredThreshold / cbChiSquaredSample | compression trial gate (writer only, chi-squared test before compressing) | SRC inc/lv.hxx:21-24 |
| 4014 / 8110 / 4050 / 8150 | C = default LV chunk size | see 4.2 | section 4.2 |

## 4. Algorithms

### 4.1 Find the LV tree and its nodes (reader)

```
1. Obtain the table's LV tree root pgno from the catalog (catalog worker). UNKNOWN here; in the
   samples it is pgno 34 at every page size.
2. Walk that tree with btree.md section 4 (descent, leaves, pgnoNext).
   Do NOT scan all fPageLongValue pages: space trees (0x20) of the LV tree also have 0x80.
3. Skip nodes with fNDDeleted (0x02) and fNDVersion clear (btree.md 4.5). Sample: 0 deleted nodes.
```

### 4.2 Chunk size C (per table)

```
if table has catalog LVChunkMax (4-byte LE present):    C = that value (SRC cat.cxx:8449-8465, 8535; the writer
                                                       omits the column when cbLVChunkMax is 0, cat.cxx:2564-2576)
else:                                                    C = JET_paramLVChunkSizeMost, computed at init:
   page <= 8192:  C = cbPage - (42 + 40)      -> 4096: 4014,  8192: 8110
   page == 16384: C = 4050                    (not cbPage - (42+80) = 16262)
   page == 32768: C = 8150
   SRC ese/jetapi.cxx:6021-6040 (InitVariablesWithPageSize); cpage.hxx:1132-1134;
   BIN-OK InitVariablesWithPageSize @ 0x180139B88 (`v1 - 82`; 4050 for >0x2000; 8150 when 0x8000)
```

Catalog LVChunkMax: when the table was created with cbLVChunkMax = 0 the column is not written (SRC ese/cat.cxx:2564-2576).
Samples: the formula C reproduced every LV at all four sizes, so either the column is absent or equal to the formula.
Precedence (resolved 2026-12-07): the catalog column wins when present; the formula is only the fallback (JET_paramLVChunkSizeMost).
The catalog field is decoded in catalog.md 2.3 (fid 12). It is absent in the five sets checked on 2026-12-07 (42 table records), so the catalog branch is SOURCE-ONLY.

### 4.3 Compressed-chunk rule (FLVCompressedChunk, exact)

```
expected(off) = (off + C < ulSize) ? C : (ulSize - off)     // SRC lv.cxx:1307-1326
compressed(off) = stored_len(chunk) < expected(off)          // BIN-OK FLVCompressedChunk @ 0x1801199E8
```
Binary: returns `stored_len < min(C, ulSize - off)` (the min is computed by `if (off + C >= ulSize) a1 = ulSize - off`).
No node-flag test. If compressed: decode per compression.md 4.1 (scheme = byte0 >> 3); the decoded length must equal
expected(off) (SAMPLE: all 7208 compressed chunks at 4K, 3737 at 8K). If stored_len > expected(off): corrupt.

### 4.4a Size validation (reader rules)

`ulSize` and every chunk length come from an untrusted file. The engine trusts its own pages; a reader must not. Rules: (1) the chunk size C must be in 1..cbPage (catalog LVChunkMax outside 0..cbPage is corruption); (2) `ulSize` larger than the maximum .NET array length is refused (EseUnsupportedException) instead of attempting the allocation; (3) the output buffer is NOT allocated from `ulSize`: it grows (doubling, capped at `ulSize`) only as chunks that really exist are read, so a root that claims 4 GiB over one chunk costs one chunk, and the loop is bounded because each iteration must find the next chunk node; (4) loop counters and offsets are 64-bit (an `off += C` loop on a 32-bit counter wraps for ulSize near 2^32); (5) LVROOT2 flags other than 0x01 are refused as unknown; (6) per chunk: key = BE(L) + BE(off), `off` equal to the running offset, stored length <= min(C, ulSize - off), decompressed length exactly equal to min(C, ulSize - off). Evidence: `EseDump fuzz` targeted LVROOT-size cases (ulSize 0xFFFFFFF0, 0x7FFFFFC7, 0x40000000, 0x01000000, 0): no hang, no OutOfMemory, all refused or read consistently.

### 4.4 Retrieval (what a reader does for LID L, ulSize from the root)

```
input: L (from the record, width from the field length), offset range [0, n) requested (n = whole value)
1. root = exact-match node with key = BE(L) (4 bytes if L < 2^31 else 8 bytes)
   not found -> corrupt (ErrRECRetrieveSLongField: missing LV tree/root -> JET_errLVCorrupted, lv.cxx:4538+)
2. data = root.data; if len not in {8, 9}: corrupt (RECCHECKLV lv.cxx:6546+)
3. ulReference = u32 LE at 0; ulSize = u32 LE at 4; fFlags = byte 8 if len == 9 else 0
4. if fFlags & 1: refuse (encrypted, section 2.5)
5. if ulReference == 0xFFFFFFFF: partially deleted -> treat as corrupt/absent (engine: JET_errInternalError, lv.cxx:4660-4664; the refcount-only call returns JET_errRecordDeleted, lv.cxx:5052-5056)
   if ulReference == 0: unreferenced, pending cleanup -> do not return it as a live value
6. out = empty
   for off = 0; off < ulSize; off += C:
       chunk = next node after the current one; require key == BE(L) + BE(off) (8 or 12 bytes)
       else -> corrupt (missing chunk; RECCHECKLV "missing chunk")
       exp = min(C, ulSize - off)
       if len(chunk.data) == exp:  out += chunk.data
       elif len(chunk.data) < exp: out += decode(chunk.data), require decoded length == exp
       else: corrupt ("node is wrong size" / "LV too long")
7. after the loop, the next node must belong to another LID (or be the end): else corrupt ("LV too long")
8. require len(out) == ulSize
```
Sources: SRC lv.cxx:4538-4916 (ErrRECRetrieveSLongField: chunk loop via ErrDIRNext, `ulOffset += cbLVChunkMost`,
ErrLVCheckDataNodeOfLid), 1670-1770 (ErrLVRetrieve: `dataIn.Cb() > cbLVChunkMost` -> corrupt; decompress when
FLVCompressedChunk), 6546-6698 (RECCHECKLV integrity list). BIN-OK ErrLVRetrieve @ 0x180161F74 (decompile only).

### 4.5 Integrity checks a reader should mirror (SRC RECCHECKLV, lv.cxx:6546-6698)

- root data length must be 8 or 9.
- LIDs strictly increasing across roots (`LIDs are not increasing`).
- previous LV complete before the next root ("LV too short": seen bytes != ulSize, and ulReference != 0 and not ulMax).
- chunk offset == bytes seen so far ("missing chunk"); offset % C == 0 ("incorrect offset").
- chunk longer than C, or a non-final chunk shorter than C without being compressed ("node is wrong size").
- total seen > ulSize ("LV too long").
- scrubbed data on a referenced LV is corruption (scheme 4; compression.md 4.6).
- Samples: none of the checks fires (all 840 LVs pass the reassembly with these rules).

### 4.6 Refcount and deletion states

| ulReference | State | Reader behaviour | Evidence |
|---|---|---|---|
| 1..N | live | read | SAMPLE: all 840 = 1 |
| 0 | unreferenced (cleanup pending; chunks may remain) | not referenced by any record; do not return | SRC lv.cxx:LVCheckOneNodeWhileWalking comment (`its O.K. to have an unreferenced LV`) |
| 0xFFFFFFFF | partially deleted (deletion in progress) | treat as absent/corrupt; engine raises InvalidLVRefcount on read | SRC lv.hxx:415-418; BIN-OK 0x1800862D2 |
| - | deleted chunks | fNDDeleted nodes: skip (btree.md 4.5) | SAMPLE: 0 deleted LV nodes; after the 14 deletes the LVs are physically gone (see 5) |

### 4.7 Small vs large pages (what differs)

| Page | Chunk C | Node header of tree pages | Separation threshold (default) | LV tree leaves (SAMPLE) |
|---|---|---|---|---|
| 4096 | 4014 (formula) | small PGHDR 40 | 1023 bytes (same at all sizes) | 2799 leaves, 16 internal |
| 8192 | 8110 (formula) | small | 1023 | 1400 leaves, 5 internal |
| 16384 | 4050 (constant) | large PGHDR2 80 | 1023 | 687 leaves, 1 internal |
| 32768 | 8150 (constant) | large | 1023 | 345 leaves, 1 internal |

Sample separation outcome was identical across page sizes (section 5): the separation threshold is not page-dependent.
The record-side maximum for an intrinsic LV (CbLVIntrinsicTableMost) is page-dependent but is not needed to read LVs.

## 5. Sample verification (`verify\longvalue_verify.py`, `python -I`, all four clean samples)

Per page size (exit 0 for all four):

| Item | 4096 | 8192 | 16384 | 32768 |
|---|---|---|---|---|
| LV tree root (objid 14) | 34 | 34 | 34 | 34 |
| Walk errors / order / bound failures | 0 / 0 / 0 | 0 / 0 / 0 | 0 / 0 / 0 | 0 / 0 / 0 |
| Live LVROOT (LID64, 8-byte keys) | 840 | 840 | 840 | 840 |
| Chunk nodes (uncompressed / compressed) | 2687 / 7208 | 1436 / 3737 | 2687 / 7208 | 1436 / 3737 |
| Compressed chunk schemes | 7 (LZ4): 6941, 2 (7-bit U): 267 | 7: 3559, 2: 178 | as 4096 | as 8192 |
| LVROOT data lengths | 8: 840 | 8: 840 | 8: 840 | 8: 840 |
| ulReference | 1: 840 | 1: 840 | 1: 840 | 1: 840 |
| Reassembly problems (offsets, lengths, decode, total = ulSize) | none | none | none | none |
| Live LVs matching an expected value (byte-exact) | 840 / 840 | 840 / 840 | 840 / 840 | 840 / 840 |
| Multiset: expected separated values consumed / LVs unexplained | 840 / 0 | 840 / 0 | 840 / 0 | 840 / 0 |
| LVs by column (Blob / Zip / ZipBin / Note) | 243 / 267 / 266 / 64 | same | same | same |
| LVs with >=1 compressed chunk (Zip / ZipBin / Blob / Note) | 267 / 177 / 0 / 0 | same | same | same |

Expected values and separation (all four page sizes give the same counts):

| Column (Simple) | Separated expected values (size range) | Found exactly | Not separated (size range) |
|---|---|---|---|
| Note (LongText, uncompressed) | 64 (10002..10014 bytes) | 64 / 64 | 325 (12..24 bytes) |
| Blob (LongBinary, uncompressed) | 243 (2000..70000 bytes) | 243 / 243 | 61 (10 bytes) |
| Zip (LongText, compressed) | 267 (6000..200000 bytes) | 267 / 267 | 178 (40..400 bytes) |
| ZipBin (LongBinary, compressed) | 266 (3000..100000 bytes) | 266 / 266 | 177 (20..200 bytes) |
| Multi (LongText, multi-valued) | 0 | - | 973 (12..16 bytes) |

Reading: every expected value above 1023 bytes is found exactly as an LV (uncompressed and compressed columns alike).
No expected value between 401 and 1999 bytes exists in the sample, so the exact threshold is pinned only to the range
(400, 2000] by the sample; 1023 comes from the binary (section 3).
"Compressed" columns: 267 of 267 Zip LVs and 177 of 266 ZipBin LVs have compressed chunks; the remaining 89 ZipBin
LVs are stored uncompressed (not individually inspected; they are the incompressible category by the generator rule).

Deleted rows (ids 406, 413, ..., 497: 14 rows, regenerated Blob/Multi from sample\README.md rules):
- 0 live LVROOTs remain unexplained, so no LV of a deleted row is still referenced.
- 0 fNDDeleted nodes and 0 refcount-0 roots in the tree: the deleted rows' LVs were removed physically.
- LID slots: the live LIDs run 0x8000000080000001 .. 0x800000008000035F (863 slots); 840 are live, 23 are absent.
  Consistent with the LVs of the deleted rows, but not fully accounted for: 12 regenerable Blob values of the deleted
  rows (7 separated, > 1023 bytes), and their Note/Zip/ZipBin LVs cannot be regenerated.
- The stray space trees (pages 35/36) are not LV nodes; they hold 4-byte keys with 4-byte data (owned/available extents).

Not verified: the dirty copies (`dirty\`, log replay needed); encrypted LVs (none); LVROOT2 (none); XPRESS (scheme 3)
chunks (none; the engine chose LZ4 for the XPRESS flag, see 6); the catalog LVChunkMax column; the table-to-LV-tree link.

Decoders used: `verify\compression_verify.py` (decompress_value: LZ4 scheme 7, 7-bit scheme 2), reimplemented by
the compression worker; no ntdll oracle was needed because no scheme 3 chunks occur.

## 6. C# notes

```csharp
using System.Buffers.Binary;
// Search key of the LVROOT for a LID: 4 bytes BE (LID32) or 8 bytes BE (LID64, bit 63 set).
static byte[] LvRootKey(ulong lid, bool lid64)
{
    var k = new byte[lid64 ? 8 : 4];
    if (lid64) BinaryPrimitives.WriteUInt64BigEndian(k, lid);
    else BinaryPrimitives.WriteUInt32BigEndian(k, (uint)lid);
    return k;
}
static bool IsLvRootKey(ReadOnlySpan<byte> k) =>
    k.Length == 4 || (k.Length == 8 && (k[0] & 0x80) != 0);
static bool IsLvChunkKey(ReadOnlySpan<byte> k) =>
    k.Length == 12 || (k.Length == 8 && (k[0] & 0x80) == 0);
static (ulong lid, uint off) ParseChunkKey(ReadOnlySpan<byte> k) => k.Length == 12
    ? (BinaryPrimitives.ReadUInt64BigEndian(k), BinaryPrimitives.ReadUInt32BigEndian(k[8..]))
    : (BinaryPrimitives.ReadUInt32BigEndian(k), BinaryPrimitives.ReadUInt32BigEndian(k[4..]));
// LVROOT: 8 or 9 bytes, LE
static (uint refCount, uint size, byte flags) ParseLvRoot(ReadOnlySpan<byte> d) =>
    (BinaryPrimitives.ReadUInt32LittleEndian(d), BinaryPrimitives.ReadUInt32LittleEndian(d[4..]),
     d.Length == 9 ? d[8] : (byte)0);
// Chunk size and compression test
static int LvChunkSize(int cbPage) => cbPage <= 8192 ? cbPage - 82 : cbPage == 16384 ? 4050 : 8150;
static bool IsCompressed(int storedLen, ulong size, uint off, int c) =>
    storedLen < Math.Min((ulong)c, size - off);
```

Record LID: `LID64` = 8 bytes little-endian; `LID32` = 4 bytes little-endian. Tree key = same value, big-endian.

## 7. Reader-relevant vs ignorable

Reader-relevant: LV tree location (4.1), key forms (2.2), LVROOT/LVROOT2 (2.3), chunk size (4.2), compressed rule (4.3),
retrieval and integrity (4.4-4.5), refcount states (4.6), encryption refusal (2.5), key-prefix flag 0x04 (btree.md 2.1).

Ignorable: write path, the separation decision (4.7 is informational), the compression trial gate, LVROOT2 writing
(needed only to accept it), the catalog LVChunkMax if your reader already uses the formula with a check, preread,
repair, space-tree content of the LV tree (except to skip pages with 0x20), version store.

## 8. Open questions

1. Catalog link: table -> LV tree pgnoFDP / objid (type-4 row) not decoded here; the walker picks the non-space LV root.
2. Catalog LVChunkMax column (MSysObjects column fidMSO_LVChunkMax, SRC cat.cxx:8449-8465): not decoded; the formula C was
   right in all four samples, so the column was absent or equal. A table created with cbLVChunkMax != default would differ.
3. Separation threshold: 1023 is from source and binary (ErrRECSetLongField @ 0x18008F0A0, `v17 = 1023`); the samples
   only show the threshold lies in (400, 2000]. A user preference (JET_bitSetSeparateLV/Intrinsic, space hints
   CbPreferredIntrinsicLV) can change it; not sample-tested.
4. Separation uses the uncompressed size. SAMPLE: LVs with ulSize 3000 (88, ZipBin) store only 28 bytes in total and
   LVs with ulSize 6000 (89, Zip) store 72..82 bytes, yet all are separated; this matches the source decision on the
   uncompressed length (SRC lv.cxx:2719-2763). Confirmed for the sizes above 1023 only.
5. Encrypted LVs: format and overhead not measured (no sample); the reader refuses.
6. XPRESS (scheme 3) vs LZ4 (scheme 7): now sample-verified (section 8b): XPRESS at format 8020 and 9400, LZ4 at 9620. The 9420 boundary itself is not sample-tested.
7. LID64 enablement: table m_fLid64 follows JET_efvLid64 (9080) at open (SRC ese/fileopen.cxx:191-197; sysver.cxx:70). Sample-verified
   at 8020 (LID32) and 9400 / 9620 (LID64); the switch point itself is not sample-tested.
8. LVROOT2 with fFlags != 0 other than encryption: none.
9. Stale LV-tree-like pages: none beyond the OE/AE space trees.
10. Not verified: dirty copies; LVs with ulReference 0 or 0xFFFFFFFF (no such samples); ErrRECRetrieveSLongField 8-vs-9
    length test in the binary (the release build only has asserts for it; not checked in IDA).

## 8b. Format-version matrix (sample-verified, follow-up)

Older clean samples (read-only, same schema and expected.json as the current samples; `verify\longvalue_verify.py`,
exit 0 on each). The LV tree is pgno 34, objid 14 in every sample. Key and compression shapes:

| Sample | DB header (ulVersion) | Engine format gate (sysver.cxx) | LV key form | Root / chunk key length | Chunk C | Compression seen (chunks) | Expected values reproduced |
|---|---|---|---|---|---|---|---|
| efv8020_p8192 | 1568.20.0 | 8020 (oldest row) | LID32 | 4 / 8 | 8110 | XPRESS scheme 3: 3559; 7-bit Unicode scheme 2: 178 | 840 / 840 LVs; 840 separated values consumed, 0 left over |
| efv7060_p8192 | 1568.20.0 | 7060 (directory name) | LID32 | 4 / 8 | 8110 | same as efv8020 | same: 840 / 840 |
| efvold_p4096 | 1568.200.440 | 9400 (ExtentPageCountCache) | LID64 | 8 / 12 | 4014 | XPRESS 3: 6941; 7-bit Unicode 2: 267 | 840 / 840; 840 consumed, 0 left over |
| efvold_p32768 | 1568.200.440 | 9400 | LID64 | 8 / 12 | 8150 | XPRESS 3: 3559; 2: 178 | 840 / 840; 840 consumed, 0 left over |
| current p4096/p8192/p16384/p32768 | 1568.300.620 | 9620 | LID64 | 8 / 12 | 4014/8110/4050/8150 | LZ4 7: 6941 (4K), 3559 (8K); 2: 267 / 178 | 840 / 840 at all four |

Observations:
- LID32 vs LID64 is the key width of the LV tree: LID32 (4-byte root key, 8-byte chunk key, MSB of the LID clear)
  in the 8020 and 7060 samples; LID64 (bit 63 set, 8-byte root key, 12-byte chunk key) in 9400 and 9620. All
  LIDs in a sample have one form. The reader handles both through the key length and byte 0 bit 7 (section 2.2).
- The LID64 gate is JET_efvLid64 = 9080 (DB 1568.70.160) (sysver.cxx:70; fileopen.cxx:191-197 sets the table flag).
  Sample-verified: 8020 is LID32, 9400 is LID64. The exact switch between 8020 and 9400 is NOT sample-tested (no
  sample between them); 9080 is from source and is consistent with the samples.
- The compression scheme changes with the format: XPRESS (3) at 8020 and 9400; LZ4 (7) at 9620. The LZ4 gate is
  JET_efvLz4Compression = 9420 (DB 1568.210.460), which is between the 9400 and 9620 samples. LVIAddCompressionFlagsIfEnabled
  (lv.cxx:1329-1352) picks LZ4 when that gate is open, and XPRESS10 only when the flight parameter is set (default off).
  So the 9400 sample's XPRESS is what the engine writes below 9420. Boundary at 9420 is source-based (not sample-tested).
- Scheme 7 (LZ4) did not occur below 9420 in the samples, and scheme 3 (XPRESS) did not occur at 9620. Both decode
  correctly with `verify\compression_verify.py` (decode_xpress, decode_lz4_block): every chunk reproduced the expected
  bytes. The XPRESS decode was checked byte-for-byte against the expected values; the ntdll oracle was NOT used.
- Chunk size is the same formula in all formats (C = 4014 / 8110 / 4050 / 8150 by page size); reassembly was exact
  in every sample, so C did not change with the format in these samples.
- The separation outcome (Blob 243, Note 64, Zip 267, ZipBin 266 separated; the 1023-byte default) is the same in
  every sample.
- Not covered by the older samples: 16K and 32K at the 8020/7060 formats, 4K and 8K at the 9400 format (only the
  combinations above exist), and the dirty copies.

## 8c. Verification status (added 2026-12-07)

| Feature | Status | Sample sets / basis |
|---|---|---|
| LVROOT 8-byte, LID64 root and chunk keys (2.2, 2.3) | SAMPLE-VERIFIED (840 LVs at 4K-32K, efvold/9620) | p*, efvold_* |
| LID32 keys (4-byte LID, 8-byte chunk key) (2.2, 8b) | SAMPLE-VERIFIED (efv7060_p8192, efv8020_p8192) | efv7060, efv8020 |
| LID64 threshold (lid64Flag, lid64First = 0x8000000080000001) | SAMPLE-VERIFIED (min sample LID); constant SOURCE (rec.hxx:111-114) | p*, efvold_* |
| Chunk size C: formula (4.2) | SAMPLE-VERIFIED (longvalue_verify.py at 4 main page sizes; efv* in section 8b) | p4096..p32768, efv* |
| Chunk size C: catalog LVChunkMax override | SOURCE-ONLY (absent in the five sets checked, 42 table records) | none |
| Intrinsic/zero-length LV, separated LV retrieval (4.3, 4.4) | SAMPLE-VERIFIED (LZ4 on 9620, XPRESS on 8020/9400) | all sets |
| Compression schemes 3 (XPRESS) and 7 (LZ4) inside chunks | SAMPLE-VERIFIED | efv, p* |
| Encrypted LV (2.5, LVROOT2 flag 0x01) | UNKNOWN (not produced) | none |
| LVROOT2 9-byte root | UNKNOWN (no sample) | none |
| Refcount states 0 and 0xFFFFFFFF (4.6) | UNKNOWN (only ref 1 seen) | none |
| Key normalization of LV keys | not needed by a read-only reader (keys are decoded from the stored bytes) | - |

## 9. Functions analysed

| Address / location | Name | Role |
|---|---|---|
| 0x180139B88 | InitVariablesWithPageSize | BIN-OK: C = cbPage-82 (small), 4050 (16K), 8150 (32K) |
| 0x1801199E8 | FLVCompressedChunk | BIN-OK: compressed iff stored < min(C, ulSize-off) |
| 0x18007E57C | ErrLVIInsertLVROOT | BIN-OK: root key 4 BE or 8 BE by MSB; data 8 or 9 bytes |
| 0x18008F0A0 | ErrRECSetLongField | BIN-OK: default preferred intrinsic 1023 |
| 0x1800861A0 | ErrRECRetrieveSLongField | BIN-OK: ulReference 0xFFFFFFFF -> InvalidLVRefcount firewall |
| 0x180161F74 | ErrLVRetrieve | decompile read; chunk decompress/size checks (not line-checked) |
| 0x18007BEA4 | TDB::SetFLid64 | exists; not decoded |
| lv.hxx:37-231, 99-177, 415-418 | LVKEY64/32/BUFFER, FIsLVRootKey/ChunkKey, LVRootKeyFromLid, FPartiallyDeletedLV | SRC key forms |
| lv.cxx:1307, 1354, 1670, 4538, 5410, 6546 | FLVCompressedChunk, ErrLVITryCompress, ErrLVRetrieve, ErrRECRetrieveSLongField, ErrLVIInsertLVROOT, RECCHECKLV | SRC retrieval, write, integrity |
| rec.hxx:107-253, 610, 943 | LvId, lid64Flag, LVROOT/LVROOT2, cbLVIntrinsicMost, CbLVSetLidInRecord | SRC LID and root formats |
| jetapi.cxx:6021-6040 | InitVariablesWithPageSize (source) | SRC C formula |
