# ESE database page layout (page area)

Binary: esent.dll 10.0.26100 (IDA). Source cross-check: ref/ese-src (older build). Where noted, the public source and binary agree; where a row is only in source it is marked SOURCE-ONLY.

Revision note (guide 2026-12-07, source-first): the public source is engine format 9600, the binary is 9620 (same log format). Every row below was taken from the binary (function @ address) and, where the public source has the same item, the source file is named in the Evidence column (`cpage.hxx`, `checksum_amd64.cxx`, `checksumu.cxx`, `cpage.cxx`, `io.hxx`). Rows marked BIN-OK were spot-checked in the binary against the source; rows with only a source reference are SOURCE-ONLY. No difference in page layout, flags, tag format, checksum algorithm or file offset was found between the 9600 source and the 9620 binary for the items below.

> **Corrections (2026-12-07, Phase-1 gap pass):** (1) 4.2 (ctagReserved text): binary rule (no mask) and source rule (0x7000) stated as identical except for bit 15; no change of value. (2) Section 8 verification status added. Old XOR checksum remains UNVERIFIED: the efv7060/efv8020 samples (1568.20.0) also carry the new ECC checksum (verify_page.py: ok_new_small).
>
> **Corrections (2026-12-07, review fix pass):** (1) New 4.9: the engine's ECC single-bit correction stated precisely (block layout, correctable test, bit location, format-flag exception, large-page rgChecksum adjustment, multiple blocks) with engine-measured evidence; the earlier "a read-only driver can ignore correction" is only true for a strict driver, the real engine reads such pages. (2) Section 7: the "correction not described" gap is closed. (3) 4.9 (2026-12-08): the format-flag bit is correctable when it is clear (binary ErrValidatePage computes the new-format checksum for a flag-clear page); only a set flag bit is never flipped.

## 1. Summary

- Every database page is `cbPage` bytes (2K, 4K, 8K = "small"; 16K, 32K = "large"). Small: `cbPage <= 0x2000`. Large: `cbPage > 0x2000`.
- Page N (pgno) is at file offset `(pgno + 1) * cbPage`. The two header pages are pgno -1 (primary header, offset 0) and pgno 0 (shadow header, offset cbPage). Page 1 starts at 2*cbPage.
- Layout: a header (`PGHDR`, 40 bytes; `PGHDR2`, 80 bytes for large pages), node data growing up from the header, and a tag array growing down from the end of the page. Each tag is 4 bytes (cb word, ib word). Tag `itag` is at `cbPage - 4*(itag+1)`.
- Page checksum is 64-bit at offset 0: either the old format (`pgno<<32 | XOR32`) or the new format (`ECC32<<32 | (XOR32 ^ pgno)`). Large pages carry three more 64-bit checksums at offsets 40/48/56 for blocks 1..3. Format is selected by flag `fPageNewChecksumFormat` (0x2000).
- A page whose bytes are all zero is "uninitialized" (error -1019 in the binary), not a checksum failure.
- A reader needs: header fields, flags, tag decode, the uninitialized test, and the checksum algorithm in section 4. The ECC algorithm (scalar) is fully recovered below and the scalar variant was confirmed in the binary (`ChecksumNewFormat64Bit`).

## 2. Structures

### 2.1 PGHDR (small page header, 40 bytes; also the first 40 bytes of PGHDR2)

Little-endian. Offsets confirmed in `CPAGE::DumpHeader @ 0x1801A5920` (field name strings at 0x180373FB0..0x180374098; each field is printed with `*v3 + a3 + off`).

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x00 | 8 | XECHECKSUM (u64) | checksum | Page checksum (section 4). Low dword is the XOR32 (old: plain XOR; new: XOR ^ pgno); high dword is pgno (old) or ECC (new) | DumpHeader @ 0x1801A5920 (`checksum`, 8 bytes); ChecksumNewFormat64Bit @ 0x18030F270 (return value layout); ChecksumAndPossiblyFixPage @ 0x180067960 |
| 0x08 | 8 | u64 | dbtimeDirtied | Database time when dirtied | DumpHeader (`dbtimeDirtied`, 8 bytes) |
| 0x10 | 4 | u32 | pgnoPrev | Previous sibling pgno | DumpHeader (`pgnoPrev`, 4 bytes) |
| 0x14 | 4 | u32 | pgnoNext | Next sibling pgno | DumpHeader (`pgnoNext`, 4 bytes) |
| 0x18 | 4 | u32 | objidFDP | Object id of owning tree | DumpHeader (`objidFDP`, 4 bytes) |
| 0x1C | 2 | u16 | cbFree | Free bytes (see CbPageFree) | DumpHeader (`cbFree`, 2 bytes); CPAGE::CbPageFree @ 0x18003E9C0 |
| 0x1E | 2 | u16 | cbUncommittedFree | Free bytes reclaimable by rollback (<= cbFree). Reader can ignore | DumpHeader (`cbUncommittedFree`, 2 bytes) |
| 0x20 | 2 | u16 | ibMicFree | Free-gap start, as an offset from the start of the data area (page + header size, the same base as tag ib). Source PbFromIb_ = pv + CbPageHeader() + ib. Binary ErrCheckPage @ 0x180042BD0 (line ~565) requires `tag.ib + tag.cb <= ibMicFree` | DumpHeader @ 0x1801A5920 (`ibMicFree`, line 0x1801A5C2C / value 0x1801A5BED); ErrCheckPage @ 0x180042BD0; source cpage.cxx ibMicFree init (line ~2036) |
| 0x22 | 2 | u16 | itagState | bits 0-11 = itagMicFree (`& 0x0FFF`); ctagReserved = `max(1, itagState >> 12)` in the binary (no mask; source uses a 3-bit mask 0x7000 with bit 15 reserved). A value of 0 in the field still gives 1 reserved tag (legacy) | InitItagState @ 0x1800E5700 (`& 0xFFF`; `v2=1; if (x>>12 > 1) v2 = x>>12`); DumpHeader (`itagState` line 0x1801A5C7B / value 0x1801A5C49; ctagReserved printed from CPAGE+58, itagMicFree from CPAGE+56 at 0x1801A5CD8) |
| 0x24 | 4 | u32 | fFlags | Page flags (section 3). Byte 0x25 (`fFlags >> 8`) carries bit 0x2000 | DumpHeader (`fFlags` line 0x1801A5D22 / value 0x1801A5CED); FPageHasNewChecksumFormat @ 0x18010D670 reads byte 0x25 bit 5 |
| 0x28 | - | - | (node data starts) | Small pages: data starts at offset 40 (0x28) | DumpTag @ 0x1801A65DC: pb = page + 80 - 40 + ib for small pages |

Total: 40 bytes (`sizeof(PGHDR)`; PGHDR is `pshpack1`).

### 2.2 PGHDR2 (large page header, 80 bytes, used when cbPage > 0x2000)

PGHDR2 = PGHDR (0x00..0x27) + extra checksums + pgno + reserved.

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x00..0x27 | 40 | PGHDR | pghdr | As 2.1. In large pages `pghdr.checksum` is still at 0x00 | DumpHeader (`if (!*(this+24))` branch prints rgChecksum only in large-page case) |
| 0x28 | 8 | XECHECKSUM | rgChecksum[0] | Checksum of block 1 (second block, first after the header block) | DumpHeader (`rgChecksum[0]`, offset 40); ComputePageChecksum @ 0x180067E00 writes `a2+40` |
| 0x30 | 8 | XECHECKSUM | rgChecksum[1] | Checksum of block 2 | DumpHeader (`rgChecksum[1]`, offset 48) |
| 0x38 | 8 | XECHECKSUM | rgChecksum[2] | Checksum of block 3 | DumpHeader (`rgChecksum[2]`, offset 56) |
| 0x40 | 4 | u32 | pgno | This page's pgno (redundant copy). Large pages only: ErrValidatePage compares it with the expected pgno and fails with -1118 on mismatch | DumpHeader (`pgno`, value 0x1801A5E51 / label 0x1801A5E80); ErrValidatePage @ 0x18004DD49 (`*(page+64)` vs `m_pgno`, guarded by `!*(this+24)` = large page) |
| 0x44 | 12 | char[12] | rgbReserved | Unused | SOURCE-ONLY (cpage.hxx PGHDR2) |

Large page: the header block covers bytes 0..(blockSize-1) (blockSize = 4K for 16K pages, 8K for 32K pages). Block 0 is the header block and is the only one that contains PGHDR/PGHDR2 bytes.

### 2.3 TAG (4 bytes, tag array entry)

Tag `itag` is at `cbPage - 4*(itag+1)`. Layout: word0 = cb, word1 = ib. Confirmed by PtagFromItag_ @ 0x180041290 (`cbPage + pv - 4*(itag+1)`) and by DumpTag @ 0x1801A65DC and ErrCheckPage @ 0x180042BD0 (`cb = word[-4]`, `ib = word[-2]` relative to the tag end).

| Offset in tag | Size | Name | Small page (cbPage <= 0x2000) | Large page (cbPage > 0x2000) | Evidence |
|---|---|---|---|---|---|
| +0 | 2 | cb word | `cb = word & 0x1FFF`. Bits 13-15 unused | `cb = word & 0x7FFF` | DumpTag (`v21 & 0x1FFF` / `& 0x7FFF`); ErrCheckPage (`v55 = 0x1FFF`/`0x7FFF`, line ~557) |
| +2 | 2 | ib word | `ib = word & 0x1FFF`. Bits 13-15 = node flags (fNDVersion/fNDDeleted/fNDCompressed) | `ib = word & 0x7FFF`. No flags here | DumpTag (`v23 & 0x1FFF` / `& 0x7FFF`); source cpage.cxx TAG::FFlags (small) |

Large-page flags are stored in the node itself: the first u16 of the node at `ib` holds the 3 flag bits in its bits 13-15 (only if `cb >= 2`). Confirmed in binary by `CPAGE::TAG::FFlags @ 0x1800412F0`: small (`a3 != 0`) returns `word1 >> 13`; large reads `*(u16*)(page + (small ? 40 : 80) + (word1 & 0x7FFF)) >> 13` when `(word0 & 0x7FFF) >= 2`, else 0.
ib is an offset from the start of the page data area: pb = page + headerSize + ib, where headerSize = 40 (small) or 80 (large). Confirmed in DumpTag: `pv + 40 + ib` (small) and `pv + 80 + ib` (large) (the expression `-40 & -(fSmall) + 80`).

## 3. Constants / flags / enums

### 3.1 Page flags (fFlags, 32-bit at offset 0x24)

| Value | Name | Meaning | Evidence |
|---|---|---|---|
| 0x00000001 | fPageRoot | root of B-tree | DumpHeader (`(byte36 & 1)` → "Root page") |
| 0x00000002 | fPageLeaf | leaf page | DumpHeader (`byte36 & 2` → "Leaf page") |
| 0x00000004 | fPageParentOfLeaf | parent of leaf pages | DumpHeader (`byte36 & 4`) |
| 0x00000008 | fPageEmpty | empty page | DumpHeader (`byte36 & 8`) |
| 0x00000010 | fPageRepair | repaired page | DumpHeader (`byte36 & 0x10` → "Repaired page") |
| 0x00000000 | fPagePrimary | primary tree (no space/index bits) | DumpHeader (`fFlags & 0x20040 == 0` → "Primary page") |
| 0x00000020 | fPageSpaceTree | space tree page | DumpHeader (`byte36 & 0x20` → "Space tree page") |
| 0x00000040 | fPageIndex | index page | DumpHeader (`byte36 & 0x40` → "Index page") |
| 0x00000080 | fPageLongValue | long-value tree page | DumpHeader @ 0x1801A64BF: `(char)(byte36) < 0` (sign bit of byte 36) prints "Long Value page" |
| 0x00000100 | (obsolete SLV avail) | legacy, printed with 0x200 in DumpHeader | SOURCE-ONLY name; DumpHeader tests 0x200 and 0x100 |
| 0x00000200 | (obsolete SLV owner map) | legacy | SOURCE-ONLY name; DumpHeader tests 0x200 |
| 0x00000400 | fPageNonUniqueKeys | index with non-unique keys | DumpHeader (`fFlags & 0x400`) |
| 0x00000800 | fPageNewRecordFormat | new record format; always set on valid pages | DumpHeader (`fFlags & 0x800`); ErrCheckPage: preinit check `(fFlags & 0xFFFC5FFF) != 0x800` |
| 0x00002000 | fPageNewChecksumFormat | page uses new (ECC+XOR) checksum; byte 0x25 bit 5 | FPageHasNewChecksumFormat @ 0x18010D670 (`(byte37 >> 5) & 1`); ChecksumAndPossiblyFixPage `(byte37 & 0x20)`; SetPageChecksum sets byte37 |0x20 |
| 0x00004000 | fPageScrubbed | page scrubbed; reset on dirty | DumpHeader (`fFlags & 0x4000`) |
| 0x00018000 | maskFlushType | 2-bit flush type (0 unknown, paper/rock/scissors) | SOURCE-ONLY (cpage.hxx); not decoded in binary |
| 0x00020000 | fPagePreInit | pre-initialized (never consumed) page | DumpHeader (`fFlags & 0x20000` → "Pre-init page"); ErrCheckPage |
| 0x00040000 | fPageFDPDelete | RBS-reverted deleted FDP page | DumpHeader (`fFlags & 0x40000`) |

Derived: internal page = `!(fFlags & 0x2) && !(fFlags & 0x20000)` (DumpHeader `fFlags & 0x20002 == 0`).

### 3.2 PAGETYPE (argument to checksum functions)

From `ref/ese-src/.../src/inc/_osu/checksumu.hxx` (enum PAGETYPE). Binary confirms the value 19 as the long-checksum type (every `a3 == 19` / `a3 != 19` test in ChecksumAndPossiblyFixPage, ComputePageChecksum, SetPageChecksum, ChecksumPage).

| Value | Name | Checksum kind | Evidence |
|---|---|---|---|
| 19 | databasePage (= logfilePage = flushmapDataPage = rbsPage) | 64-bit long checksum with pgno, small or large | binary `== 19` tests (ChecksumAndPossiblyFixPage @ 0x180067960) |
| 23 | databaseHeader | 32-bit old checksum only, stored at offset 0 | binary: any pagetype != 19 uses ChecksumOldFormat and 4 bytes; JetGetPageInfoEx picks 23 when pgno is -1 or 0 and the page's header fields are zero (conditions at 0x1801FADE7) |
| 31 | logfileHeader | 32-bit old, not a DB page | SOURCE-ONLY value |
| 37 | flushmapHeaderPage | 32-bit old | SOURCE-ONLY value |

Note: JetGetPageInfoEx @ 0x1801FAAFC uses pagetype 23 when the page is pgno -1 or 0 (header pages, see 4.7); otherwise 19.

### 3.3 Other constants

| Value | Name | Meaning | Evidence |
|---|---|---|---|
| 0x1FFF | small cb/ib mask | tag word mask, small pages | DumpTag / ErrCheckPage |
| 0x7FFF | large cb/ib mask | tag word mask, large pages | DumpTag / ErrCheckPage |
| 0x0FFF | ITAG_MIC_FREE_MASK | bits of itagState = itagMicFree | ErrCheckPage (`& 0xFFF`) |
| 0x89ABCDEF | old checksum seed constant | XOR seed of ChecksumOldFormat | ChecksumOldFormat64Bit @ 0x18030EF10 (`^ 0x89ABCDEF`) |
| -1019 (0xFFFFFC05) | JET_errPageNotInitialized | returned by ErrValidatePage / ErrCheckForUninitializedPage_ when the page is all zero ("Blank database page") | ErrCheckForUninitializedPage_ @ 0x180106B80, ErrValidatePage @ 0x18004D6D0 (`VerifyFailure = -1019`); name from published/inc/jethdr.w:6309 |
| 0x2000 (8192) | small/large threshold | cbPage <= 0x2000 is small | ChecksumAndPossiblyFixPage `a2 > 0x2000`; CbBlockSize (source) |
| 4096, 0x2000 | large block sizes | 16K page: blocks of 4K; 32K page: blocks of 8K | ComputePageChecksum @ 0x180067E00 (`v10 = 4096` for cb in (8K,16K]; `0x2000` for (16K,32K]) |
| 0xFFFFFFFF | parity mask | used by ECC table lookup (table value is 0 or -1) | ChecksumNewFormat64Bit (`movsx ecx, byte [table]`) |

### 3.4 Parity lookup table (ECC helper)

`byte_1803CB100[256]` (signed byte). Entry i = 0xFF if popcount(i) is odd, else 0x00. Verified against all 256 binary entries (0 mismatches). It is read with `movsx`, so 0xFF becomes all-ones (0xFFFFFFFF) in the 32-bit computation.

## 4. Algorithms

### 4.1 Page size, offset, small/large

```
small  = (cbPage <= 0x2000)            // 2K, 4K, 8K
header = small ? 40 : 80               // PGHDR / PGHDR2
fileOffset(pgno) = (pgno + 1) * cbPage // pgno -1 = offset 0, pgno 0 = offset cbPage
```
Evidence: BF read path (ErrBFIAsyncRead @ 0x1800BC720, line `v10 = g_cbPage * (pgno + 1)`, where pgno is BF field at +68). JetGetPageInfoEx treats pgno -1 and 0 as the two header pages. Source `OffsetOfPgno = (pgno - 1 + cpgDBReserved) * cbPage`, cpgDBReserved = 2 (io.hxx) equals the same expression.

Page size variable: `qword_1803FB3D8` in the binary (used as cb in JetGetPageInfoEx). The DB header is not covered here (other worker).

### 4.2 Tag access and node decode

```
tagAddr(page, itag) = page + cbPage - 4*(itag+1)           // PtagFromItag_
cb  = small ? (tag.w0 & 0x1FFF) : (tag.w0 & 0x7FFF)
ib  = small ? (tag.w1 & 0x1FFF) : (tag.w1 & 0x7FFF)
dataAddr = page + header + ib                               // header = 40 or 80
```
Tag counts:
- `itagMicFree = itagState & 0x0FFF` (number of tags in use including reserved, indices 0..itagMicFree-1).
- `ctagReserved = max(1, itagState >> 12)` (binary InitItagState @ 0x1800E5700; source masks with 0x7000 (bits 12-14) and uses the same max(1, ..) rule; the two differ only when bit 15 is set, which no sample page has). Sample (2026-12-07, btree_walk ctag_values): the raw field is 0 on 580 pages (efv7060 578, p4096 2), the effective ctagReserved is 1 on every sampled tree page. Reserved tags are itag 0..ctagReserved-1; tag 0 is the external header. Legacy pages with 0 in those bits still get one reserved tag.
- Line number `iline` maps to `itag = iline + ctagReserved` (DumpTag: `v5 = a3 + *(this+58)`).
- Walk all tags: `for itag in [0, itagMicFree)` as ErrCheckPage does.

Tag flags (node flags): small page: `flags = tag.w1 >> 13` (3 bits). Large page: `flags = node.u16 at dataAddr >> 13` if cb >= 2, else 0 (binary: TAG::FFlags @ 0x1800412F0). Bits: 0x1 = fNDVersion (binary-confirmed: DumpTag tests `v & 1` for 'v'), 0x2 = fNDDeleted and 0x4 = fNDCompressed (source node.hxx; DumpTag prints 'd' and 'c'; binary tests for these were not isolated).

Tag 0 with cb=0 and ib=0 is the external header and holds no node.

### 4.3 Uninitialized page test (run before checksum)

```
pageBytes = cbPage            // from buffer size
if every byte in [page, page+cbPage) == 0:
    treat as UNINITIALIZED (error -1019); do not verify checksum
```
Binary: ErrCheckForUninitializedPage_ @ 0x180106B80 and ErrValidatePage @ 0x18004D6D0 compare the buffer region with a zero block (256-byte memcmp loop, then tail). The region length is cbPage (decoded from the buffer-size word; for the reader use cbPage).

### 4.4 Old checksum (XOR32) - ChecksumOldFormat

```
X = 0x89ABCDEF
for each dword d[i], i = 1 .. cbPage/4 - 1:     // dword 0 is excluded
    X ^= d[i]
return X
```
Derivation from ChecksumOldFormat64Bit @ 0x18030EF10: it XORs all qwords of the page into a 64-bit accumulator seeded with dword0, then returns `low32 ^ high32 ^ 0x89ABCDEF`. The dword0 seed cancels, so dword 0 (the checksum field) is not covered. Public source ChecksumOldFormatSSE gives the same value (`0x89abcdef ^ pdw[0] ^ XOR(all)`).

### 4.5 New checksum (ECC + XOR) - scalar ChecksumNewFormat64Bit

Input: buf (block start), cb (block size in bytes, power of two), pgno, fHeaderBlock (1 for the first block of a page, 0 otherwise). Output: 64-bit.

Confirmed in binary: ChecksumNewFormat64Bit @ 0x18030F270 (scalar, 241 bytes). Selected by ChecksumSelectNewFormat @ 0x1801484E0 when no SSE/AVX; the SSE/AVX variants are the same function and must agree.

```
n     = cb / 4                    // dwords in block
start = fHeaderBlock ? 2 : 0      // skip dwords 0,1 (the 8-byte checksum field) for header block
M     = n - 1                     // mask (n is a power of two)

xor = 0; A = 0; B = 0             // xor = v6, A = v8, B = v9
for i = start .. n-1:
    w = d[i]                      // 32-bit dword, i is the block-relative index
    xor ^= w
    idx = (w ^ (w >> 16)) ; idx = (idx ^ (idx >> 8)) & 0xFF   // = b0^b1^b2^b3 of w
    par = PARITY[idx] ? 0xFFFFFFFF : 0x00000000               // = 0xFFFFFFFF iff popcount(w) odd
    A ^= (i)  & par
    B ^= (~i) & par

// row parity over the 32 bit positions of xor
v4 = 0            // XOR of bit positions b (5 bits used)
v15 = 0           // XOR of ~b (use low 5 bits: 31-b)
for b = 0..31:
    if (xor >> b) & 1:
        v4  ^= b
        v15 ^= ~b

X   = ((B & M) << 5) | (v15 & 0x1F)              // (v9 & M)<<5 | (v15&0x1F)
Y   = ((X << 11) | (A & M))                      // 32-bit
E   = ((Y << 5) | (v4 & 0x1F))                   // 32-bit result, truncated to 32 bits
return ((uint64)E << 32) | (uint64)(xor ^ pgno)  // low = XOR ^ pgno, high = ECC
```

Notes:
- All arithmetic is 32-bit (`unsigned int`); `X` and `Y` are truncated to 32 bits by `E`.
- For n = 2048 (8K block), M = 2047; for n = 1024 (4K), M = 1023; for n = 512 (2K), M = 511. The masks always come from `n-1` of the block being summed.
- The `idx` fold and table lookup are equivalent to testing popcount parity of `w`; the table is used by the binary, so implement the table-free form `par = popcount(w) & 1 ? ~0 : 0` (verified equivalent: the table equals popcount parity for all 256 indexes, and the XOR-fold of 4 bytes preserves parity).
- Both `A` and `B` use the block-relative index `i` (not the page index), and the loop starts at `start`, so index 2 is the first summed dword of a header block.

Scalar confirmation: decompiled body and disassembly of ChecksumNewFormat64Bit (`shl ecx,5`, `shl ecx,0Bh`, `shl eax,5`, `shl rax,20h`, `xor rdx,r14` with r14 = pgno) match the formula above.

### 4.6 Whole-page checksum (ComputePageChecksum), database pages (pagetype 19)

Output: 4 x u64 `rg[0..3]` (only rg[0..0] used for small pages).

```
if fFlags & 0x2000 == 0:                       // old format
    rg[0] = ((uint64)pgno << 32) | ChecksumOldFormat(page, cbPage)
    rg[1..3] = 0
    return
// new format
if cbPage <= 0x2000:                           // small
    rg[0] = ChecksumNew(page, cbPage, pgno, fHeaderBlock=1)
    rg[1..3] = 0
else:                                          // large
    blk = (cbPage <= 0x4000) ? 0x1000 : 0x2000 // 16K -> 4K blocks, 32K -> 8K blocks
    // blocks 1..3 are computed first and stored in the page (the header block then covers them)
    for k = 1 .. 3 while (k*blk + blk <= cbPage):
        rg[k] = ChecksumNew(page + k*blk, blk, pgno, fHeaderBlock=0)
        store rg[k] at page+40+8*(k-1)           // only when writing
    rg[0] = ChecksumNew(page, blk, pgno, fHeaderBlock=1)   // header block, includes the stored rg[1..3]
    rg[1..3] as computed above
```
Binary: ComputePageChecksum @ 0x180067E00 (the store to `a2+40/+48/+56` happens at label LABEL_13 when fNew/a6 is set, before the header-block ECC). ComputePageChecksum_ @ 0x180068020 is the verify variant. Public source (checksumu.cxx ComputePageChecksum) matches this exactly.

Read/verify rule (what a reader compares): for a read-only verifier, compute the header block with the stored rg[1..3] already in the page (do not zero them). Expected = stored values, actual = computed values.

Pages with cbPage > 16K: blocks are 8K. A 32K page has header block 8K and blocks at 8K, 16K, 24K (3 blocks). A 16K page has header 4K and blocks at 4K, 8K, 12K.

### 4.7 Verification (what a reader must compare)

Binary: ChecksumAndPossiblyFixPage @ 0x180067960 (called by JetGetPageInfoEx @ 0x1801FAAFC with expected = stored, actual = computed, pagetype 19 or 23, fCorrectError=1).

```
pagetype 19 (database page):
    expected = stored 8 bytes at 0
    if large: expected.rg[1..3] = stored at 40, 48, 56   (rg[0] = stored at 0)
    actual   = ComputePageChecksum(page)               // 4.6
    if new format (small or large): compare 32 bytes [rg0..rg3] (small: rg1..3 are zero on both sides)
    if old format: compare the 8 bytes (pgno<<32 | XOR); binary compares 32 bytes with zeros in the unused qwords
pagetype != 19 (header pages, pagetype 23 etc.):
    expected = stored dword at 0 (zero-extended to 64)
    actual   = ChecksumOldFormat(page, cbPage)         // 4.4, no pgno
    compare 4 bytes
```
- Mismatch means the page is corrupt unless the engine's single-bit correction (4.9) applies. A strict read-only driver may report a mismatch; a driver that wants to read what the engine reads must implement 4.9 (the real engine corrects such pages in memory and reads on).
- The old-format pgno in the high dword is the pgno the page was written at. Compare it to the requested pgno (mismatch = wrong page). For large pages, also compare PGHDR2.pgno at offset 64 (ErrValidatePage, -1118 on mismatch).

Sample verification (read-only; script `N:\refs\esent\verify\verify_page.py`, usage `python -I verify_page.py <test.edb> <cbPage>`): all checksum and tag checks below were run over every non-zero page of each sample database.

| Sample | Pages (non-zero) | Checksum result | Tag pass result |
|---|---|---|---|
| p4096/test.edb | 4116 | 4116 ok, 0 bad (new, small) | 0 failures |
| p8192/test.edb | 2053 | 2053 ok, 0 bad (new, small) | 0 failures |
| p16384/test.edb | 1018 | 1018 ok, 0 bad (new, large, 4K blocks) | 0 failures |
| p32768/test.edb | 526 | 526 ok, 0 bad (new, large, 8K blocks) | 0 failures |
| p4096/dirty, p8192/dirty, p16384/dirty, p32768/dirty | 4085, 2048, 1009, 475 | all ok, 0 bad | 0 failures |

Large pages: PGHDR2.pgno at offset 64 equals the page's pgno on every large page (0 mismatches). Old-format (flag 0x2000 clear) pages: none in any sample, so the old format is still not verified. 2K: `p2048` has no database (`build_error.txt`: JetSetSystemParameter rejected the 2048 page size), so 2K is not sample-verified; it takes the same small-page code path as 4K/8K.
- `expected == 0` (all zero stored checksum) is not a valid match; it is reported as checksum failure. A page that is also all zero is uninitialized (4.3), checked first.

JetGetPageInfoEx @ 0x1801FAAFC (lines ~0x1801FADE7 and ~0x1801FADDC) uses pagetype 23 when `(header-field test) || ((pgno + 1) & ~1) == 0`, i.e. pgno is -1 or 0 (the two header pages) or the page's fields match the zero test. The second term is the exact pgno test; the first is the zero-header test on fields at +4, +8, +12, +24. The DB header itself is the other worker's area.

Old vs new is decided by fFlags bit 0x2000 (byte 0x25 bit 5) for pagetype 19. Large pages are always written with the new format (source comment; binary's large path requires the flag, DumpPageChecksumInfo @ 0x18030E7E8 selects the large path only when `a2 > 0x2000 && flag`).

### 4.8 Tag-array sanity and cbFree relation (sample-verified)

For a non-zero page with header size `hdr` (40 small / 80 large), `ibMicFree`, `itagMicFree`, tag array start `tagArr = cbPage - 4*itagMicFree`:

- `hdr + ibMicFree <= tagArr` (data area ends before the tag array). 0 violations in all samples.
- Each tag with cb > 0 satisfies `ib + cb <= ibMicFree` (ErrCheckPage rule) and lies within the data area. 0 violations.
- Tags with cb > 0 do not overlap in the data area. 0 violations.
- cbFree relation, exact on every page of every sample:

```
cbFree == (cbPage - hdr - 4*itagMicFree) - SUM(cb of all tags with cb > 0)
```
i.e. cbFree is the total data-area capacity minus the bytes held by live nodes (cbUncommittedFree is not subtracted; it is 0 on these samples). 0 deviations.

### 4.9 ECC single-bit correction (the engine algorithm, exact)

Called from `CPAGE::ErrValidatePage` (cpage.cxx:4282, `ChecksumAndPossiblyFixPage`) when the stored and computed checksums differ and the page has the NEW checksum format (flag 0x2000 at 0x24; `FPageHasNewChecksumFormat`, checksumu.cxx:492-496). Pages with the old format are never corrected. The correction is made in the page buffer in memory; the file is not written by a reader.

Blocks: for a page of up to 8 KiB the page is ONE block of `cbBlock = cbPage` bytes whose checksum is the 64-bit value at offset 0. A large page has a 4 KiB (16 KiB page) or 8 KiB (32 KiB page) block 0 (header block, checksum at offset 0, skipping dwords 0 and 1) plus blocks 1..3 whose stored checksums sit at page offsets 40, 48 and 56 (4.6). The block sizes and the checksum of a block are exactly those of 4.5/4.6. A 64-bit block checksum is `(ECC << 32) | (XOR ^ pgno)`.

Per block `i` with `expected[i] != actual[i]` (checksum.cxx:347-420, checksumu.cxx:340-366):

```
dwEcc  = ECC(actual[i]) ^ ECC(expected[i])           // high dwords
mask   = cbBlock*8 - 1
x      = ((dwEcc >> 16) ^ dwEcc) & mask
correctable(i) = (x == mask) && popcount(XOR(actual[i]) ^ XOR(expected[i])) == 1
ibit   = dwEcc & 0xFFFF                              // bit offset inside the block
fatal if !correctable(i)  or  ibit >= 8*cbBlock  or  (i == 0 && ibit == 9*32+13)   // the format flag bit is never flipped
page bit = ibit + 8*i*cbBlock
```

Large pages: when the FIRST correctable error lies in block 0 inside the stored checksums of blocks 1..3 (page bit 320 .. 511, i.e. `offsetof(PGHDR2, rgChecksum)*8 ..` + 3*64), the engine flips the same bit in its local copy of the expected checksums of the other blocks (checksumu.cxx:407-421), because that damaged stored checksum is the very value those blocks are compared with. Every correctable block is flipped (one bit per block, up to four bits per page; the first one is what the engine reports); any block that is fatal makes the whole page fatal. The corrected page is then validated again (uninitialized-page test, `ErrCheckPage`), which for a reader means: the corrected bytes must verify with 4.7.

ENGINE-VERIFIED (read-only attach of copies damaged with `flipbit`, dump identical to the undamaged file): a bit in the data area, the tag array, the page header (objidFDP); on 16 KiB pages a bit in block 0, block 1, block 3, in the stored checksums of block 0 (rgChecksum region) and in the PGHDR2 pgno field, and one bit each in two different blocks. The engine fails with -1018 (JET_errReadVerifyFailure) for a flipped bit inside the stored checksum of a 4 KiB page and for two flipped bits in one block. Regression cases: sample\out\review_ecc4k_* and review_ecc16k_*; the reader corrects only with `EseOpenOptions.CorrectSingleBitErrors` and reports every correction (`EseDiagnostics.CorrectedPages`).

Format-flag bit (UNVERIFIED.md row 33, resolved 2026-12-08): clearing the format-flag bit itself (0x2000 at 0x24) makes the page look old-format.
The source calls such a corruption not fixable (IbitNewChecksumFormatFlag, checksumu.cxx:632-634), but esent.dll 10.0.26100 attached a copy with that bit cleared (pages 4 and 31 tried) and returned identical data.
Binary: ErrValidatePage (decomp 18004D6D0, near 18004DE0B) takes a branch for a cleared flag that computes the new-format checksum anyway and hands it to TryFixPage.
So the flag bit is fixable when it is clear, and never flipped when it is set. The reader does the same (Checksum.TryCorrectPage); case review_ecc4k_flagbit_p4096 (expected.json from the engine dump).
The reader fails closed for it (case review_ecc4k_flagbit_p4096).

## 5. C# notes

```csharp
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct PGHDR          // 40 bytes
{
    public ulong Checksum;          // 0x00
    public ulong DbtimeDirtied;     // 0x08
    public uint PgnoPrev;           // 0x10
    public uint PgnoNext;           // 0x14
    public uint ObjidFDP;           // 0x18
    public ushort CbFree;           // 0x1C
    public ushort CbUncommittedFree;// 0x1E
    public ushort IbMicFree;        // 0x20
    public ushort ItagState;        // 0x22  itagMicFree = & 0x0FFF; ctagReserved = max(1, ItagState >> 12) (binary; source masks 0x7000)
    public uint FFlags;             // 0x24
}
// PGHDR2 (large) = PGHDR + ulong[3] RgChecksum (0x28) + uint Pgno (0x40) + byte[12] reserved (0x44)
```

Read a page:
```csharp
long ib = (pgno + 1L) * cbPage;     // pgno -1 => 0 (primary header), 0 => cbPage
ReadOnlySpan<byte> page = file.Slice(ib, cbPage);
bool small = cbPage <= 0x2000;
int hdr = small ? 40 : 80;
bool allZero = page.IndexOfAnyExcept((byte)0) < 0;   // uninitialized
ushort TagCb(int itag)  { int o = cbPage - 4*(itag+1); ushort w = BinaryPrimitives.ReadUInt16LittleEndian(page[o..]); return (ushort)(w & (small ? 0x1FFF : 0x7FFF)); }
ushort TagIb(int itag)  { int o = cbPage - 4*(itag+1)+2; ushort w = BinaryPrimitives.ReadUInt16LittleEndian(page[o..]); return (ushort)(w & (small ? 0x1FFF : 0x7FFF)); }
```

Checksum helper (scalar), as in 4.5 (use uint arithmetic, ulong result).

## 6. Reader-relevant vs ignorable

Reader-relevant: section 2 header fields (pgnoPrev/Next, objidFDP, ibMicFree, itagState, fFlags, pgno for large pages), tag address and cb/ib masks, large-page header size 80, checksum verification (optional), uninitialized test, file offset formula.

Ignorable for a read-only driver: cbFree/cbUncommittedFree bookkeeping, dbtimeDirtied (except debugging), flush-type bits (0x18000), fPageScrubbed/fPagePreInit semantics, fPageFDPDelete, ECC correction (TryFixPage / FECCErrorIsCorrectable), CbPageFree math, LatchManager, BF encodings of cbPage (the (v & 7)==1 page-size index encoding in the buffer word is an in-memory detail; a file reader knows cbPage).

## 7. Open questions / not confirmed

- Node flag bit values 0x2 (fNDDeleted) and 0x4 (fNDCompressed): SOURCE-ONLY for the bit meaning (DumpTag only shows 0x1 as 'v'; the 'd'/'c' tests were not isolated in the binary). Their location (bits 13-15 of the tag word or node word) is binary-confirmed via TAG::FFlags.
- obsolete 0x100/0x200 names and maskFlushType 0x18000: SOURCE-ONLY. DumpHeader prints "Base"/"Password" text under 0x200/0x100 which these legacy flags relate to; not analysed further.
- ctagReserved: the binary has no 0x7000 mask; it uses `itagState >> 12` clamped to >=1 (InitItagState). Confirmed; the mask in source is 3 bits. Treat values above 7 as corrupt.
- Old-format checksums (flag 0x2000 clear) are not exercised by any sample; large-page new-format verification is sample-verified (section 1 table).
- 2K databases: not produced by the sample build (see section 1 table).
- The reader-side large-page path with the new-format flag clear was not analysed (source says it does not occur).
- Page size variable `qword_1803FB3D8` is used as page size in the binary, but its symbol name was not confirmed.
- SSE/AVX checksum variants (ChecksumNewFormatSSE/AVX/SSE2<0/1>) were not decompiled. ChecksumSelectNewFormat chooses them at runtime; a C# reader must use the scalar 4.5 form, which is the reference behaviour.
- Database header pages (pgno -1, 0, pagetype 23 with the 2-page header and shadow header): owned by the DB header worker. Only the offset and pagetype selection are described here.
- ECC single-bit correction: described in 4.9 (2026-12-07). The one engine/source disagreement left is the format-flag bit (4.9, last paragraph).
- Dehydrated pages (LoadDehydratedPage / DehydratePage) and CbPageFree / tag insert/delete write paths not covered (write path, not needed).

## 7b. Verification status (added 2026-12-07)

| Feature | Status | Sample sets / basis |
|---|---|---|
| PGHDR 40 bytes, PGHDR2 80 bytes, itagState split (2.1, 2.2) | SAMPLE-VERIFIED (verify_page.py on 4K, 8K, 16K, 32K) | p*, bigtag_* |
| Page flags 0x2000 new-format bit, flush-type bits (3.1) | SAMPLE-VERIFIED (every non-zero sample page uses the new format; reader counts) | p*, efv* |
| New ECC checksum, small pages (4.5) | SAMPLE-VERIFIED (ok_new_small: 4116 at 4K, 2053 at 8K; efv7060/8020/efvold also pass) | p4096, p8192, efv7060/8020, efvold |
| New ECC checksum, large pages (4.5) | SAMPLE-VERIFIED (ok_new_large: 86 at 16K, 63 at 32K bigtag; 526 at 32K main) | bigtag_p16384, bigtag_p32768, p32768 |
| Whole-page checksum for database pages (4.6) | SAMPLE-VERIFIED with 4.5 | p* |
| Old XOR32 checksum (4.4) | UNKNOWN: no sample page uses it. efv7060 and efv8020 (1568.20.0) are also new-format | none |
| Tag array and cbFree relation (4.8) | SAMPLE-VERIFIED (cbFree = cap - livecb on every page) | p*, efv* |
| Uninitialised all-zero pages (4.3) | SAMPLE-VERIFIED (zero pages skipped; 490..516 per set) | p* |
| fPageScrubbed, fPagePreInit (3.1) | UNKNOWN (not seen) | none |
| 2048-byte pages | UNKNOWN (build rejected by engine) | none |
| ctagReserved > 1 | UNKNOWN (never seen; effective value 1 on every walked page; raw field 0 on 580 pages, mapped to 1 by max(1, ..)) | p4096, bigtag_p16384, efv7060_p8192 (btree_walk ctag_values) |

## 8. Functions analysed

| Address | Name (short) | Role |
|---|---|---|
| 0x18003E9C0 | CPAGE::CbPageFree | cbFree + gap computation (size encoding) |
| 0x180041290 | CPAGE::PtagFromItag_ | tag address = page + cbPage - 4*(itag+1) |
| 0x1800BC720 | ErrBFIAsyncRead | BF read: offset = (pgno+1)*cbPage |
| 0x180042BD0 | CPAGE::ErrCheckPage | header and tag validation; masks 0x1FFF/0x7FFF, itagState & 0xFFF |
| 0x18004D6D0 | CPAGE::ErrValidatePage | uninitialized-page check (-1019), pgno/flag checks |
| 0x180106B80 | CPAGE::ErrCheckForUninitializedPage_ | all-zero page test |
| 0x18010D670 | FPageHasNewChecksumFormat | byte 0x25 bit 5 |
| 0x1801A5920 | CPAGE::DumpHeader | header field names and offsets (confirmation) |
| 0x1801A65DC | CPAGE::DumpTag | tag cb/ib masks, flags letters, data pb (40/80) |
| 0x180067614 | SetPageChecksum | write checksum (old: pgno<<32; new: 8 or 32 bytes) |
| 0x180067960 | ChecksumAndPossiblyFixPage | expected vs actual compare and fix path |
| 0x180067E00 | ComputePageChecksum | whole page checksum, large-page blocks |
| 0x180068020 | ComputePageChecksum_ | verify variant |
| 0x180068260 | ChecksumNewFormat | dispatch via function pointer |
| 0x18006827C | ChecksumOldFormat | dispatch via function pointer |
| 0x1801484E0 | ChecksumSelectNewFormat | picks AVX/SSE2/SSE/64-bit variant |
| 0x1801534D0 | ChecksumSelectOldFormat | picks SSE/SSE2/64-bit variant |
| 0x18030F270 | ChecksumNewFormat64Bit | scalar ECC+XOR (section 4.5) |
| 0x18030EF10 | ChecksumOldFormat64Bit | scalar XOR32 with 0x89ABCDEF (section 4.4) |
| 0x180113B80 | ChecksumFromPage | reads stored checksum (8 bytes; 32 bytes for large) |
| 0x1801315FC | ChecksumPage | computes and returns checksum pair |
| 0x18030E7E8 | DumpPageChecksumInfo | dumps checksum fields; selects large path when a2 > 0x2000 and flag set |
| 0x18030E5A8 | DumpLargePageChecksumInfo | large page checksum dump (rg[0..3]) |
| 0x1801FAAFC | JetGetPageInfoEx | external caller: pagetype 19, 23 for pgno -1/0; compares expected vs actual |
| 0x1803CB100 | byte table | 256-entry parity table (section 3.4) |

Source files read: ref/ese-src/dev/ese/src/inc/cpage.hxx (PGHDR, PGHDR2, TAG, flags), src/inc/_osu/checksumu.hxx (PAGETYPE), src/ese/_osu/checksumu.cxx (ComputePageChecksum, CbBlockSize), src/checksum/checksum_amd64.cxx (ECC comments, MakeChecksumFromECCXORAndPgno), src/ese/cpage.cxx (TAG accessors, DumpTag), src/inc/io.hxx (OffsetOfPgno).
