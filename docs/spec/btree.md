# ESE B+tree on-disk format (btree area)

Binary: esent.dll 10.0.26100 (IDA, DB format 1568.300.620). Source: ref/ese-src (2022, DB 1568.290.600).
Evidence tags: `SRC file:line` = public source; `BIN-OK` = confirmed in the binary (function @ address);
`SAMPLE` = verified by `verify\btree_walk.py` on real bytes; `UNKNOWN` = not established.
Builds on `findings\page.md` (page header, flags, tag address/masks, which are not repeated here).

> **Corrections (2026-12-07, Phase-1 gap pass):** (1) 4.5: one deleted-node rule (skip fNDDeleted, ignore fNDVersion); the old "both bits set: reasoned" paragraph replaced; SAMPLE-verified by bigtag Del (3000 tombstones, all versioned). (2) 7.1-7.2: open questions resolved or restated. (3) Section 8 verification status added (before the functions list).
>
> **Corrections (2026-12-07, review fix pass):** (1) New 4.4a: the cycle and bounds checks a reader must enforce (sibling chain strictly increasing keys, hop bound, depth limit, child != self, tag/length validation); the older text only listed the consistency checks as optional verification.

## 1. Summary

- A B-tree is a set of pages with `objidFDP` = tree id and `fPageRoot` (0x1) on the root. Internal pages
  hold `(key, child pgno)` nodes; leaf pages hold `(key, data)` nodes. Leaves are chained by PGHDR
  `pgnoPrev`/`pgnoNext` (page.md 2.1).
- Node = optional 2-byte prefix count, 2-byte suffix count (both masked 0x1FFF), suffix bytes, data bytes.
  The full key is `commonPrefix[0:cbPrefix] + suffix`. `commonPrefix` is tag 0 of the page (the external
  header) on non-root pages.
- Node flags: 0x1 fNDVersion, 0x2 fNDDeleted, 0x4 fNDCompressed. On small pages they sit in the tag's ib
  word bits 13-15; on large pages in bits 13-15 of the node's first 16-bit word.
- Tag 0 of a root page is the external header: space header (SPACE_HEADER, 16 bytes) for an FDP root;
  SPLIT_BUFFER (16 bytes) for a space-tree root; nothing for other roots. Non-root tag 0 is the prefix.
- Descent: a search key goes to the first internal node whose key is strictly greater than the search
  key; an equal key goes to the next node. The last node of an internal page acts as +infinity: any key
  >= the previous separator descends into it, whatever its own key bytes are.
- Space trees (owned/available extents) store 4-byte big-endian pgnoLast keys and 4-byte LE cpg data. An
  owned-extent root is pgnoOE, and the available-extent root is pgnoOE+1 (multi-extent form).
- Reader rule for versions: a clean-shutdown database still has fNDVersion set on almost every node. Do not
  treat 0x1 as "uncommitted". Only fNDDeleted (0x2) changes visibility.

Verified on the four clean samples (p4096, p8192, p16384, p32768) with `verify\btree_walk.py` (exit 0):
- Catalog MSysObjects (pgno 4, objid 2) and MSysObjectsShadow (pgno 24, objid 3) walk cleanly: keys
  strictly ascending, separators consistent, leaf chain = DFS order, pgnoPrev/Next consistent.
  Shadow key/data set equals MSysObjects' set (p4096/8192/16384/32768: all True).
- All fPageRoot pages walk cleanly in each sample (34 roots at 4K/8K, 32 at 16K/32K; 0 errors).
- Primary trees with expected row counts (identified by count, cross-checked by objid order
  Simple=8, Wide=11, Empty=12, Big=13 which follows the table creation order in expected.json):
  - Simple (root 31 at 4K): 486 non-deleted nodes, 46 leaves at 4K.
  - Wide (root 47 at 4K): 50 nodes. Empty (root 68 at 4K, objid 12): 0 nodes (empty root leaf).
  - Big (root 84 at 4K): 20000 non-deleted nodes, 1112 leaves under 6 internal pages (root plus 5 at
    depth 1; leaves at depth 2). At 8K: root 79, 541 leaves under 1 internal root. At 16K: 271 leaves
    under 1 root. At 32K: 135 leaves under 1 root.
    All four match expected.json (20000).
- Secondary (non-unique) index trees, including a 2-level one (Simple ixName/ixSmallBig, 486 entries):
  bounds and ordering OK with the key||data descent rule.
- The 20 (4K) / 18 (16K, 32K) space trees have BE pgnoLast and LE cpg in range.
- Owned/available pairs: for every multi-extent owner root, pgnoOE and pgnoOE+1 are space-tree roots with
  the owner's objidFDP (20/20 at 4K/8K, 18/18 at 16K/32K), and the non-unique bit (SPACE_HEADER 0x2)
  agreed with the owner's fPageNonUniqueKeys (0x400) with no mismatch printed.

## 2. Structures

### 2.1 Node inside a tag (per node, offset relative to the node start = page + hdrSize + ib)

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| +0 | 2 | u16 | cbPrefix word (only if fNDCompressed) | low 13 bits (`& 0x1FFF`) = number of prefix bytes taken from the common prefix (tag 0). Large page: bits 13-15 = node flags | SRC node.cxx:153-161 (`usNDCbKeyMask = 0x1fff`, node.hxx:246); BIN-OK NDIGetKeydataflags<2> @ 0x180044370 (`v27 = *(u16)v17 & 0x1FFF` under `v23 & 4`) |
| +0 or +2 | 2 | u16 | cbSuffix word | `& 0x1FFF` = suffix byte count. Large page & uncompressed node: this is the node's first word, so bits 13-15 = flags | SRC node.cxx:169; BIN-OK @ 0x180044370 (`v28 = *v24 & 0x1FFF`) |
| +2/+4 | cbSuffix | bytes | suffix | key bytes not covered by prefix | SRC node.cxx:172 |
| +2+cbSuffix (+4 if compressed, offset counted from node start) | cb - header - cbSuffix | bytes | data | Leaf: record / bookmark data. Internal page: 4-byte LE child pgno. Space tree: 4-byte LE cpg | SRC node.cxx:221-222; BIN-OK @ 0x180044370 (`data = key_end`) |

Header bytes before the suffix: 2 (uncompressed: cbSuffix word) or 4 (compressed: cbPrefix word + cbSuffix word).
`cbKeyCount = 2`, `cbPrefixOverhead = 2` (SRC inc/daeconst.hxx:220-221). A node with cb < 2 is corrupt.

Full key rebuild: `key = prefix[0 : cbPrefix] + suffix` where `prefix` is the page's common prefix
(section 2.3). If cbPrefix > len(prefix), the node is corrupt. Uncompressed nodes have no prefix.

### 2.2 Node flags (tag / node word)

| Bit | Value | Name | Meaning for a reader | Evidence |
|---|---|---|---|---|
| 0 | 0x1 | fNDVersion | Node has version-store state. Set on most nodes of a clean DB (see section 4.7). Not a visibility test by itself | SRC inc/node.hxx:247; BIN-OK DumpTag @ 0x1801A65DC (`v & 1` -> 'v'); BIN-OK FBTINodeCommittedDelete @ 0x1800565C0 (`(flags & 1)`) |
| 1 | 0x2 | fNDDeleted | Node is logically deleted. Skip it unless it must be seen as a tombstone | SRC node.hxx:248; BIN-OK FBTINodeCommittedDelete @ 0x1800565C0 (`if ((flags & 2) == 0) return 0`) |
| 2 | 0x4 | fNDCompressed | Node has a 2-byte cbPrefix word (section 2.1) | SRC node.hxx:249; BIN-OK NDIGetKeydataflags<2> @ 0x180044370 (`v23 & 4`) |

Location (page.md 2.3): small pages: `tag.ib_word >> 13` (flags in the tag). Large pages: `u16 at node >> 13`
when `tag.cb >= 2`, else 0 (BIN-OK NDIGetKeydataflags<2> @ 0x180044370; TAG::FFlags @ 0x1800412F0).

### 2.3 Tag 0 = external header (common prefix on non-root pages)

| Page kind | Tag 0 content (raw bytes, cb = tag 0 cb, may be 0) | Common prefix used for node keys | Evidence |
|---|---|---|---|
| Non-root (any tree, internal or leaf) | the common key prefix (cb 0 allowed) | the whole tag 0 | SRC ese/node.cxx:2359-2382 (NDGetPrefix, `!FRootPage()` branch); SAMPLE: non-root tag 0 cb values 12 and 5 (4K), 12/5/164/62 (32K); 5 non-root pages have no tag 0 |
| Root, non-space (FDP root of a table/index/catalog) | external header: 16 bytes = SPACE_HEADER only, or the flag form in 2.4 | none (no prefix) | SRC node.cxx:2262-2332 (NDGetPtrExternalHeader), node.cxx:2359-2400; SAMPLE: all 14 non-space roots at each size have cb = 16 |
| Root, space tree (fPageSpaceTree 0x20 and fPageRoot) | SPLIT_BUFFER, 16 bytes (2 x EXTENTINFO) | bytes after the 16-byte SPLIT_BUFFER (empty in samples: 20/20 at 4K, 18/18 at 16K/32K) | SRC node.cxx:2385-2396 (prefix = line + sizeof(SPLIT_BUFFER)); BIN-OK ErrREPAIRCheckSPLITBUFFERInSpaceTree @ 0x180238E80 (`DWORD2(v30) == 16`) |

### 2.4 External header of a non-space root: SPACE_HEADER and flag form

Stored lengths (BIN-OK `g_rgcbExternalHeaderSize` @ 0x180389314 = `{0, 16, 8}`, u16 LE):
noderf 1 = SPACE_HEADER (16 bytes), noderf 2 = IsamAutoInc (QWORD, 8 bytes).

Decode of tag 0 of a non-space root (SRC node.cxx:2281-2331):
- cb == 16: the bytes are a SPACE_HEADER (flag form not used).
- cb > 16 (flag form): byte 0 = persisted flags. Bit 0 (0x01) = SPACE_HEADER present; bit 1 (0x02) =
  IsamAutoInc present. Then the present sections follow in that order (SPACE_HEADER 16 bytes, then
  autoinc 8 bytes).
- Not present in any sample (UNKNOWN: whether 9620 writes the flag form at all; source only).

SPACE_HEADER (16 bytes, all little-endian; SRC inc/space.hxx:32-92, `#pragma pack(1)`; BIN-OK size 16):

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x00 | 4 | u32 | cpgPrimary (v1) / cpgLastAlloc (v2) | v1: size of the primary extent; v2: last allocated page count | SRC space.hxx:49,113-114; SAMPLE: 254 at pgno 1 (4K) |
| 0x04 | 4 | u32 | pgnoParent | FDP of parent tree (0 = none). Sample: pgno 1 has 0 | SRC space.hxx:50,115; SAMPLE pgno 1 = 0 |
| 0x08 | 1 | u8 | flags byte 0 | 0x01 fSPHMultipleExtent, 0x02 fSPHNonUnique, 0x04 fSPHv2. Bytes 0x09-0x0B unused (0) | SRC space.hxx:26-28,116-119 (`m_rgbSPHFlags[0]`) |
| 0x0C | 4 | u32 | pgnoOE (if 0x01) / rgbitAvail (if not 0x01) | Multi: pgnoOE = owned-extent tree root; AE = pgnoOE+1 (`PgnoAE`). Single: 32-bit bitmap of available pages in the primary extent (mapping not established; UNKNOWN, not needed for tree walking) | SRC space.hxx:121-122,120; SAMPLE: pgnoOE = 2 for root 1, OE/AE roots verified (section 1) |

Which form is present: tag 0 cb == 16 means SPACE_HEADER only; cb > 16 means the flag form (byte 0 bit 0 = SPACE_HEADER
present). Unique vs non-unique: SPACE_HEADER flag bit 1 (0x02); it must agree with the owner tree's
fPageNonUniqueKeys (0x400) (SAMPLE: agrees, no mismatch).

### 2.5 SPLIT_BUFFER (space-tree root tag 0, 16 bytes)

Two EXTENTINFO records (SRC inc/fcb.hxx:20-36, 73-100, PERSISTED; BIN-OK size 16):

| Offset | Size | Type | Name | Meaning | Evidence |
|---|---|---|---|---|---|
| 0x00 | 4 | u32 LE | buffer1.pgnoLastInExtent | last page of buffered extent 1 (0 = none) | SRC fcb.hxx:22-25 |
| 0x04 | 4 | i32 LE | buffer1.cpgExtent | pages in extent 1 (-1 = invalid / 0 = none) | SRC fcb.hxx:22-25 |
| 0x08 | 4 | u32 LE | buffer2.pgnoLastInExtent | as above, buffer 2 | SRC fcb.hxx:22-25 |
| 0x0C | 4 | i32 LE | buffer2.cpgExtent | as above | SRC fcb.hxx:22-25 |

Buffers hold extents taken out of the tree during a split/allocation (transient). A reader ignores them.

### 2.6 Space-tree node (owned and available extents)

Key (SRC ese/space.cxx:1113-1130, 1131-1191 SPEXTKEY; SRC daedef.hxx:2072-2075 big-endian read):

| Form | Key bytes | Data | Used by |
|---|---|---|---|
| OE (owned) | `[pgnoLast BE u32]` (4 bytes) | `cpgExt LE u32` | owned-extent tree (root = pgnoOE) |
| AE legacy (general pool) | `[pgnoLast BE u32]` (4 bytes) | `cpgExt LE u32` | available-extent tree (root = pgnoOE+1) |
| AE pool | `[0x80 | pool][pgnoLast BE u32]` (5 bytes); pool in bits 0-2 (`fSPPoolMask 0x07`), bit 6 reserved 0 | `cpgExt LE u32` | available extent in a non-zero pool (SRC only; UNKNOWN in 9620) |

Extent = pages `pgnoLast - cpg + 1 .. pgnoLast`. Samples: 508/278/150/94 nodes, all 4-byte key with 4-byte data;
no pool keys seen (SAMPLE). BIN-OK of the BE read: not checked; SAMPLE: BE pgnoLast in range for every node.

### 2.7 Internal (non-leaf) node

Key = separator; data = 4-byte LE child pgno (SRC node.cxx:2296 `sizeof(PGNO) == kdfNode.data.Cb()`; bt.cxx:2531).
The last node of an internal page may have cbKey = 0, meaning +infinity (SRC bt.cxx:15189-15211
`FBTINullKeyedLastNode`). SAMPLE: 11 of 29 internal pages at 4K, 9 of 12 at 8K, 4 of 4 at 16K/32K have an
empty last key; the others carry a real key, which the walker verified is an upper bound for the last child
(keys of the last child are < that key). Descent treats the last node as +infinity in both cases (4.3).
No non-last separator was empty (SAMPLE).

Separator semantics (SRC bt.cxx:10583-10707 ErrBTIComputeSeparatorKey / ErrBTISplitComputeSeparatorKey):
- Leaf split: separator = the shortest bytes that are > previous leaf's last key and <= first key of the new
  right leaf (common prefix + 1 byte). For a non-unique tree whose keys are equal, the separator also takes
  common bytes of data (key||data view), so separator bytes may include data bytes.
- Internal split: separator = key of node ilineSplit-1 (copied as is).

### 2.8 Reserved tags (ctagReserved > 1)

Reserved tags are tags 1..ctagReserved-1 (tag 0 is the external header). Each reserved tag holds a
`NodeResvTag`: `u8 resvTagId` (1..0x1F, `rtidMax = 0x1F`, 0 = invalid) followed by opaque bytes.
SRC inc/node.hxx:44-57; cpage.cxx:3330-3370 (IAddReservedTag); node.cxx:2640-2660 (INDIGetReservedTag).
Feature gated by JET_efvReservedTags = 9560 (SRC sysver.cxx:97). The 2022 source defines no production
resvTagId; only unit tests use ids 1 and 30 (SRC node_test.cxx:1436-1470). SAMPLE (effective value; raw field is 0 on some pages, see page.md 4.2): ctagReserved = 1 on
every page (no reserved tags), so this feature is not exercised by the samples.

## 3. Constants / flags / enums

| Value | Name | Meaning | Evidence |
|---|---|---|---|
| 0x1FFF | usNDCbKeyMask | low 13 bits of cbPrefix / cbSuffix word | SRC node.hxx:246; BIN-OK @ 0x180044370 |
| 0x01 | fNDVersion | node version bit | SRC node.hxx:247; BIN-OK @ 0x1801A65DC, 0x1800565C0 |
| 0x02 | fNDDeleted | node logically deleted | SRC node.hxx:248; BIN-OK @ 0x1800565C0 |
| 0x04 | fNDCompressed | node has prefix count word | SRC node.hxx:249; BIN-OK @ 0x180044370 |
| 0xE000 | node flags mask (word bits 13-15) | | SRC cpage.hxx:938 (`mskTagFlags`), shfTagFlags = 13 |
| 2 | cbKeyCount / cbPrefixOverhead | size of each key length word | SRC inc/daeconst.hxx:220-221 |
| 16 | sizeof(SPACE_HEADER) | | BIN-OK g_rgcbExternalHeaderSize[1] @ 0x180389314 |
| 8 | sizeof(autoinc) | | BIN-OK g_rgcbExternalHeaderSize[2] |
| 16 | sizeof(SPLIT_BUFFER) | | BIN-OK ErrREPAIRCheckSPLITBUFFERInSpaceTree @ 0x180238E80 |
| 0x01 | fSPHMultipleExtent | SPACE_HEADER flag byte bit 0 | SRC space.hxx:26 |
| 0x02 | fSPHNonUnique | SPACE_HEADER flag byte bit 1 | SRC space.hxx:27 |
| 0x04 | fSPHv2 | SPACE_HEADER flag byte bit 2 | SRC space.hxx:28 |
| 0x80 | fSPAvailExtReservedPool | space key first byte = pool key form | SRC space.cxx:1152 |
| 0x07 | fSPPoolMask | pool bits in the key's first byte | SRC space.cxx:1174 |
| 0 | pgnoNull | no page (end of chain, empty prev/next) | SAMPLE: chains end with 0 (verifier) |
| 4 | pgnoFDPMSO (objid 2) | MSysObjects root | SRC inc/cat.hxx:136,159 |
| 24 | pgnoFDPMSOShadow (objid 3) | MSysObjectsShadow root | SRC inc/cat.hxx:137,169 |
| 0x0FFF | itagMicFree mask (itagState) | | page.md 2.1 |
| 0x7000 | CTAG_RESERVED_MASK | source: 3 bits of itagState; binary uses >>12 (no mask) | SRC cpage.hxx:1007; page.md 2.1 |
| 9560 | JET_efvReservedTags | format feature for reserved tags | SRC sysver.cxx:97 |
| 0x400 | fPageNonUniqueKeys | index page with non-unique keys (data = primary bookmark) | page.md 3.1; SRC cpage.hxx |
| 0x20 | fPageSpaceTree | space tree page | page.md 3.1 |
| 0x8 | fPageEmpty | empty page (no nodes) | page.md 3.1; SRC cpage.cxx:4712-4716 |
| 0x20000 | fPagePreInit | pre-initialised, never used | page.md 3.1; SRC cpage.cxx:4751 |
| 0x4000 | fPageScrubbed | scrubbed page | page.md 3.1 |
| 0x00 | chSCRUBDBMaintEmptyPageLastNodeFill | placeholder last node of an empty page is zero-filled | SRC inc/daedef.hxx:1072 |

## 4. Algorithms

### 4.1 Read a node and rebuild its key

```
input: page pg (cbPage bytes), itag, commonPrefix (section 4.2), pageIsSmall
hdr  = small ? 40 : 80
t0   = tagWord0(pg, itag)  ; cb  = small ? t0 & 0x1FFF : t0 & 0x7FFF
t1   = tagWord1(pg, itag)  ; ib  = small ? t1 & 0x1FFF : t1 & 0x7FFF
p    = pg + hdr + ib
if cb < 2: corrupt
flags = small ? (t1 >> 13) : (u16(p) >> 13)      // 0 for large when cb < 2
off = 0; pre = 0
if flags & 4:  pre = u16(p+0) & 0x1FFF;  off = 2
suf = u16(p+off) & 0x1FFF;  off += 2
suffix = p[off : off+suf];  off += suf
data = p[off : cb]                              // (cb - off) bytes
if pre > len(commonPrefix): corrupt
key = commonPrefix[0:pre] + suffix
```

Flags: `v = flags`; visible-check uses only bit 0x2 (4.5).

### 4.2 Common prefix of a page (external header tag 0)

```
t0 cb of tag 0 (small: & 0x1FFF, large: & 0x7FFF); raw = tag 0 bytes
if page is not root:         prefix = raw                   (may be empty)
elif page is space-tree root: prefix = raw[16:]             (raw[0:16] = SPLIT_BUFFER)
else (non-space root):        prefix = empty                (raw = SPACE_HEADER or flag form)
```

### 4.3 Descent (seek key K, bookmark bytes K = key || data for non-unique trees, key for unique)

Internal page with nodes n_0..n_{m-1}, separators S_i = key of n_i, child c_i = LE u32(data of n_i).
```
lo = 0; hi = m-1; child = m-1          // last node is the fallback (+infinity)
while lo <= hi:
    mid = (lo+hi)//2
    if mid == m-1 and S_mid == empty: c = +1      // +infinity
    else: c = compare(S_mid, K)                    // shorter is less
    if c > 0: child = mid; hi = mid-1              // S_mid > K: candidate, look left
    else:     lo = mid+1                           // S_mid <= K (equal goes right)
return child                                       // node index; its pgno = LE u32(data)
```
Closed form (equivalent, and what the walker checks): child index = first i with S_i > K, where the last
node always matches (treat S_last as +infinity). Equal separator goes RIGHT. So child i holds keys with
S_{i-1} <= K < S_i. Evidence: SRC node.cxx:700-805 (IlineNDISeekGEQInternal);
node.cxx:913-948 (ErrNDISeekInternalPage: `compare == 0 -> iline+1`); BIN-OK IlineNDISeekGEQInternal
@ 0x180041BD0 (`v8 < 0 -> first = mid+1`), ErrNDSeek @ 0x18000B780 (equal -> +1; `iline >= clines-1`
-> FirewallTag "SeekBadLastNode" at 0x18000CA78).

Byte compare (SRC inc/daedef.hxx:1812-1900 CmpKeyShortest / CmpKey): memcmp over the shorter length, then
length; equal to Python/C# lexicographic compare of byte arrays. Compare of separator vs bookmark uses
concatenated key||data (daedef.hxx:1947 CmpKeyWithKeyData) for non-unique trees; for unique trees data is
empty, so it is key only.

Subtree bounds (checked by the walker on all trees): for child i, every key K in its subtree satisfies
`S_{i-1} <= K` and `K < S_i`, with S_{-1} = -inf and an empty S_last = the parent's upper bound.

### 4.4 Leaf order and full scan

- Unique trees (primary, catalog, LV, space): leaf order is by key bytes only. A node's data is the
  record/chunk and is not part of the order.
- Non-unique trees (index trees with page flag 0x400): order is (key bytes, data bytes) (SRC
  daedef.hxx:1922 CmpKeyData). Data = primary bookmark (the table's primary key bytes).
- Full ordered scan: descend the leftmost path (always child of node 0), then follow pgnoNext until 0. Verify
  each next leaf's pgnoPrev equals the previous leaf, the first leaf's pgnoPrev = 0 and the last leaf's
  pgnoNext = 0. Verified: DFS leaf order equals the chain (SAMPLE, all trees).
- Verify per tree: objidFDP equal on every page; all leaves at the same depth; internal nodes non-empty;
  every internal child node data = 4 bytes; separators ascending (non-empty pairs).

### 4.4a Consistency checks a reader enforces (cycles, bounds)

The engine does not walk untrusted trees defensively (it relies on checksums and asserts); a reader of arbitrary files must, or a crafted or damaged file can make it loop forever or allocate without bound. The reader enforces, and reports every violation as a corruption error (never an unchecked exception):

- Sibling chain: every hop must reach a LEAF page whose pgnoPrev equals the page just left; the number of hops is bounded by the number of pages in the file; the leftmost leaf must have pgnoPrev 0; live keys of a unique tree must be STRICTLY increasing along the whole chain (this alone makes any cycle detectable, because a cycle returns to a smaller key). A chain that ends is fine (pgnoNext 0).
- Descent: depth at most 64 levels; a child pointer may not point to the page itself; every internal node's data is exactly 4 bytes; an internal page has at least one node.
- Pages: objidFDP equal to the tree's objid on every page; the page must not be a space-tree page; the fPageLongValue (0x80) flag must match the tree kind (an LV tree: set; a table tree: clear); `itagMicFree >= ctagReserved`; every tag (offset, length) lies inside the page; prefix/suffix length words inside the node.
- Every length read from the file (record, LV, chunk, tag) is validated against the buffer before any allocation or slice.

Evidence: `EseDump fuzz` (checksum-repairing mutations, sibling pointer rewrites, huge LVROOT sizes): 0 hangs and 0 non-Ese exceptions (reader\RESULTS.md). These are reader rules, not engine rules; none of them rejects any clean sample (regress 52/52).

### 4.5 Skipping nodes (reader visibility)

- **Single rule (resolved 2026-12-07):** skip every node with fNDDeleted (0x2) set, whatever fNDVersion (0x1) says.
  Ignore fNDVersion. This is the rule for a clean database and it is SAMPLE-VERIFIED: in bigtag_p16384 and bigtag_p32768
  table Del, the 3000 fNDDeleted nodes (keys 1000..3999) ALL also have fNDVersion set, and so do the 2000 live nodes.
  Skipping fNDDeleted gives exactly the 2000 expected rows (record_verify.py "Del check ... -> PASS"). A rule that
  skipped only "deleted and not versioned" would have kept all 3000 deleted rows, so catalog.md 4.2 and the earlier
  wording were wrong.
- Basis: BIN-OK FBTINodeCommittedDelete @ 0x1800565C0 is the version-store test used for live transactions. A clean
  database has no live transactions, so the stored bits are committed state (this reasoning is consistent with the sample, not
  separately proven by a binary trace).
- A node with only 0x1 set is visible: its on-disk data is the committed data (see 4.7).
- Leaf nodes of non-root empty pages: none (fPageEmpty pages hold no nodes in samples; empty roots are
  leaves with zero nodes, see 4.6).

### 4.6 Empty tree / empty page

- An empty table is a root leaf with itagMicFree = ctagReserved = 1 (tag 0 only). Flags are fPageRoot|fPageLeaf
  (+ new-record/checksum bits). SAMPLE: objid 12 (Empty) = pgno 68 (4K), 0 nodes; pgno 1 (objid 1) and
  pgno 12 (objid 5, space) also have zero nodes.
- A non-root leaf must never have zero nodes (SRC bt.cxx: "b-tree pages can't be empty"); a reader should
  treat it as corruption (walker reports it; none in samples).
- fPageEmpty (0x8): page is free and outside any tree. SAMPLE: 72 such pages at 4K, 6 at 32K, none reachable
  from a root; they have no nodes. Check: `ITagMicFree == 0` is only valid with fPageEmpty or fPagePreInit
  (SRC cpage.cxx:4712-4716). SAMPLE: no page had itagMicFree == 0.
- fPagePreInit (0x20000): never-used page, ITagMicFree == 0 and no links (SRC cpage.cxx:4751-4762). None in samples.
- Scrubbed pages (fPageScrubbed 0x4000): content may be overwritten with fill characters; flag only. None in samples.
- All-zero pages: uninitialised (page.md 4.3). SAMPLE: 490 / 505 / 516 / 496 at 4K/8K/16K/32K. Skip them.

### 4.7 fNDVersion on a clean database

On the clean samples, fNDVersion is set on 540 + 31793 of the primary/index/LV nodes at 4K (flag-value
histogram from the verifier: 1 -> 540, 5 -> 31793), and on all 20000 nodes of Big at 4K/8K/16K/32K. The version store is not
persisted, so after a clean shutdown the bit is a leftover, not a live state. Rule for a reader of a clean
database: ignore fNDVersion; use fNDDeleted to skip; read the data as stored. For a dirty database (log
replay needed, `dirty\` copy) do not read the B-tree without recovery: uncommitted changes may be on disk.

## 5. C# notes

```csharp
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct SpaceHeader16 {          // 16 bytes, LE
    public uint CpgPrimary;            // 0x00 (v1) / cpgLastAlloc (v2)
    public uint PgnoParent;            // 0x04
    public byte Flags;                 // 0x08: 1 multi-extent, 2 non-unique, 4 v2
    public byte Pad1, Pad2, Pad3;      // 0x09-0x0B
    public uint PgnoOeOrBitmap;        // 0x0C: pgnoOE if (Flags & 1), else rgbitAvail
}
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct SplitBuffer16 { public uint Pgno1; public int Cpg1; public uint Pgno2; public int Cpg2; }

// node (after ib is resolved): 
static (byte[] key, ReadOnlySpan<byte> data, byte flags) ReadNode(ReadOnlySpan<byte> node, bool small, ReadOnlySpan<byte> prefix, ushort tagIbWord)
{
    byte flags = small ? (byte)(tagIbWord >> 13) : (byte)(BinaryPrimitives.ReadUInt16LittleEndian(node) >> 13);
    int off = 0, pre = 0;
    if ((flags & 4) != 0) { pre = BinaryPrimitives.ReadUInt16LittleEndian(node) & 0x1FFF; off = 2; }
    int suf = BinaryPrimitives.ReadUInt16LittleEndian(node[off..]) & 0x1FFF; off += 2;
    var key = new byte[pre + suf];
    prefix[..pre].CopyTo(key); node.Slice(off, suf).CopyTo(key.AsSpan(pre)); off += suf;
    return (key, node[off..], flags);
}
// compare keys: ReadOnlySpan<byte>.SequenceCompareTo (lexicographic, shorter is less).
```

Tag address: `cbPage - 4*(itag+1)`; reserved tags: `itag in [1, ctagReserved)`; nodes: `itag in [ctagReserved, itagMicFree)`
with `iline = itag - ctagReserved`. Tree walk pseudo-code: section 4.3 / 4.4.

## 6. Reader-relevant vs ignorable

Reader-relevant: node layout and flags (2.1-2.2), tag 0 prefix and external header (2.3-2.5), descent (4.3),
leaf chain (4.4), committed-delete skip (4.5), space-tree key/data (2.6) if you read space or free-space info,
root identification (fPageRoot + objidFDP).

Ignorable for a read-only driver: fNDVersion semantics beyond 4.5/4.7, reserved-tag content (2.8, unless
a future ctagReserved > 1 appears), SPLIT_BUFFER contents (2.5, transient), SPACE_HEADER bitmap (2.4,
single-extent form), LV chunk content (other worker), record format inside data (other worker), page
checksum (page.md), write-side split/merge/latching.

## 7. Open questions / not verified

1. RESOLVED: fNDDeleted nodes on a clean database are SAMPLE-VERIFIED (bigtag Del, 3000 nodes skipped, 2000 rows; 4.5).
2. fNDVersion + fNDDeleted on a clean DB: SAMPLE-VERIFIED as "committed" (all 3000 Del tombstones carry both bits and the
   expected rows are the ones without tombstones). An uncommitted delete cannot occur in a clean database; the dirty-replay
   case is Phase 2 (redo.md).
3. Reserved tags (ctagReserved > 1): no sample; the 9620 binary's ids are not known (2022 source defines none in production).
   Binary: ctagReserved = max(1, itagState >> 12) with no 0x7000 mask (page.md 2.1); values above 7 are treated as corrupt.
4. External header flag form (tag 0 cb > 16, flag byte, autoinc): not decoded from any sample. edge Types has an autoincrement
   column, so its root tag 0 may carry the autoinc form; not checked (btree_walk.ext_header_raw takes a page object and was not
   exercised on 2026-12-07). Layout from source only
   (node.cxx:2281-2331), binary decode not checked.
5. Space key pool form (0x80|pool, 5-byte key): source only; no sample. Binary decode of the BE pgnoLast not checked.
6. Single-extent SPACE_HEADER bitmap mapping: not established (UNKNOWN); not needed to walk trees.
7. BTNew vs BTLegacy (delta, binary-only): esent.dll 9620 has two BT implementations (BTNew ErrBTDown
   @ 0x18018D8E8, legacy ErrBTDown @ 0x18004FB00). Both descend through ErrNDSeek (0x18000B780) and the same IlineNDISeekGEQInternal, so the
   on-disk rule is the same; the 2022 source only has the legacy code path.
8. Separator bytes in non-unique trees: source says they may include data bytes (ErrBTIComputeSeparatorKey,
   bt.cxx:10583); the walker's bound check uses key||data and passed on the index trees, but I did not measure
   how often separators carry data bytes.
9. Empty-table identification: Empty = objid 12 by creation order and 0 nodes; not decoded from the catalog
   (record format is the other worker's).
10. Big identification: by non-deleted node count 20000 and objid order; not decoded from MSysObjects.
11. Large-page (16K/32K) prefix: the same node layout was walked (flags 4/5 present on 16K/32K), but no
    large-page checksum was checked here (page.md covers that).
12. Not covered: record/column format in data, catalog contents, LV chunk format, page checksum, write paths.

## 7b. Verification status (added 2026-12-07)

| Feature | Status | Sample sets / basis |
|---|---|---|
| Node layout, tag array, itagMicFree and ctagReserved >= 1 (2.1, 2.2, 4.1) | SAMPLE-VERIFIED (verify_page.py, record_verify.py, btree_walk.py) | p4096..p32768, edge_*, bigtag_*, efv* |
| Non-root external header (tag 0 prefix) (2.3, 4.2) | SAMPLE-VERIFIED for prefix form used by walk; flag/autoinc form UNKNOWN | p*, edge_* |
| Space-tree root SPLIT_BUFFER and SPACE_HEADER (2.4, 2.5) | SAMPLE-VERIFIED for SPACE_HEADER walk; SPLIT_BUFFER UNKNOWN | p* (space trees walked) |
| Space key pool form (0x80 flag, pool byte, 5-byte key) (2.6) | SOURCE-ONLY | none |
| Internal (non-leaf) node descent (2.7, 4.3) | SAMPLE-VERIFIED (multi-level trees in Big, Simple) | p*, bigtag_* |
| Leaf order and full scan (4.4) | SAMPLE-VERIFIED | all record_verify sets |
| fNDDeleted skip (4.5) | SAMPLE-VERIFIED (bigtag Del) | bigtag_p16384, bigtag_p32768 |
| fNDVersion ignored (4.5, 4.7) | SAMPLE-VERIFIED (all live nodes carry it; 540 + 31793 at 4K) | p*, bigtag_* |
| Empty tree / empty root leaf (4.6) | SAMPLE-VERIFIED (Empty table) | p*, edge_* |
| fPageEmpty, all-zero uninitialised pages (4.6) | SAMPLE-VERIFIED (zero pages); fPagePreInit and scrubbed flag UNKNOWN | p* |
| Reserved tags ctagReserved > 1 (2.8) | UNKNOWN (never seen; effective ctagReserved 1 on every walked page; raw field 0 on 580 pages, see page.md 4.2) | p4096, bigtag_p16384, efv7060_p8192 |
| Old-format checksum on pages (page.md 4.4) | UNKNOWN (no old-format page in any sample) | none |

## 8. Functions analysed

| Address | Name (short) | Role |
|---|---|---|
| 0x180044370 | NDIGetKeydataflags<2> (template instance) | node decode: masks, flags, prefix/suffix/data (BIN-OK) |
| 0x180043CE0 | NDIGetKeydataflags<1> (template instance) | same decode with checks (not separately read) |
| 0x1800412F0 | CPAGE::TAG::FFlags | flags, small = tag word, large = node word (page.md) |
| 0x180041BD0 | IlineNDISeekGEQInternal | internal-page binary search, compare direction (BIN-OK) |
| 0x18000B780 | ErrNDSeek (inlines the internal-page seek) | equal -> iline+1; SeekBadLastNode path (BIN-OK) |
| 0x1800DC0D0 | IlineNDISeekGEQ | leaf binary search (not decoded) |
| 0x18018ED70 | BTNew::ErrBTIDownSubtree | descent of the BTNew implementation; calls ErrNDSeek (BIN) |
| 0x18018D8E8 | BTNew::ErrBTDown | BTNew entry (BIN) |
| 0x180117760 / 0x18004FB00 | BTImplLegacy::ErrBTDown / BTLegacy::ErrBTDown | legacy descent (source ErrBTDown, bt.cxx:3970) |
| 0x1800565C0 | BTNew::FBTINodeCommittedDelete | fNDDeleted (0x2) and fNDVersion (0x1) tests (BIN-OK) |
| 0x1801A65DC | CPAGE::DumpTag | flag letters 'v' (bit 0x1) (BIN-OK) |
| 0x180389314 | g_rgcbExternalHeaderSize | {0,16,8} (BIN-OK) |
| 0x180238E80 | ErrREPAIRCheckSPLITBUFFERInSpaceTree | SPLIT_BUFFER size 16 (BIN-OK) |
| 0x1801A5920 | CPAGE::DumpHeader | header fields (page.md) |

Source (not binary) functions read: node.cxx:147-226 (NDILineToKeydataflags), 373-512 (NDIGetKeydataflags),
595-805 (seek), 913-948 (ErrNDISeekInternalPage), 2253-2400 (external header, prefix); bt.cxx:10583-10760
(separators), 15189-15211 (null last key), 3970 (ErrBTDown); space.cxx:1113-1260, 1381 (SPEXTKEY/SPEXTDATA);
space.hxx:20-130; fcb.hxx:20-110; cpage.cxx:3330-3400 (reserved tags), 4700-4760 (page flag rules).

## 9. Verification

Script: `N:\refs\esent\verify\btree_walk.py` (run: `python -I verify\btree_walk.py N:\refs\esent\sample\out\p<size>`).
Uses only the rules in this file. Results (all four clean samples, exit 0):
- catalog walks OK (MSO pgno 4 objid 2; Shadow pgno 24 objid 3), key sets equal.
- all fPageRoot pages walk with zero errors (34 roots at 4K/8K, 32 at 16K/32K).
- Big / Simple / Wide primary roots match expected.json node counts (20000 / 486 / 50) at every size.
- space trees, OE/AE pairing and non-unique bit consistent with owners.
- Not in the samples: deleted nodes (0x2), reserved tags (ctag > 1), flag-form external headers, pool space keys.
