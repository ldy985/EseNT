# ESE index key normalization (keys area)

Binary: esent.dll 10.0.26100 (IDA, DB format 1568.300.620). Source: ref/ese-src/dev/ese (2022, DB 1568.290.600).
Evidence tags: `SRC file:line` = public source (`src/ese/fldnorm.cxx` = normalizer, `src/os/norm.cxx` = Unicode/NLS,
`src/ese/_osu/normu.cxx` = ASCII text, `src/ese/fcreate.cxx` = index build, `src/ese/recupd.cxx` = DBK);
`BIN-OK func @ addr` = confirmed in the binary; `SAMPLE` = verified by `verify\keys_verify.py` on real bytes (section 7);
`SRC-READ` = read in source and implemented, but not exercised by any sample; `UNKNOWN` = not established.
Line numbers were taken from the source reads of this pass.
Builds on `findings\btree.md` (node, descent, leaf order), `findings\catalog.md` (IDB, IDXSEG, KeyMost, VarSegMac,
LCMapFlags, LocaleName) and `findings\record.md` (column encodings).

## 1. Summary

- An index key is the concatenation of one normalized segment per index column, in KeyFldIDs order. A segment is a
  1-byte header followed by a body: 0x7F = data, 0x00 = NULL, 0xC0 = NULL (SortNullsHigh), 0x40 = present but
  zero-length text/binary. Bodies are ordered byte strings: big-endian integers with the sign bit flipped, the IEEE
  transform for floats, a Unicode sort key (LCMapStringEx), NUL-terminated uppercased bytes for cp1252 text, and 8-byte
  chunks with a count byte for variable binary. A descending segment is complemented byte by byte (header included).
- Limits: the key is cut at KeyMost (255 when not stored); a variable segment is also cut at VarSegMac when stored.
  A cut key has no terminator; a reader treats a key of length KeyMost as a candidate and confirms it on the record.
- Primary index: node key = normalized primary key; node data = the record. A table without a user primary key uses
  a 4-byte big-endian DBK counter (SRC recupd.cxx:1795-1803).
- Non-unique secondary index: node key = normalized secondary key; node data = the row's primary key bytes (bookmark).
  Leaf order is (key, data).
- Seeks: build the same key bytes from typed values, then descend (btree.md 4.3). Leading complete segments form an
  exact prefix seek; Unicode range seeks are not exact.
- Catalog: MSysObjects primary = (ObjidTable, Type, Id). The Name index starts with ObjidTable, so it cannot find a
  table by name alone. The RootObjects index (RootFlag, Name) can: a table is found with the key `7F FF 7F + upper(name) + 00`.
- Verified on the five samples (p4096, p32768, edge_p4096, edge_p32768, bigtag_p32768): 0 mismatches in every user
  primary tree, every secondary index (Unicode text, multi-valued, descending and Short/Long/Currency segments
  included), every bookmark, and the three MSysObjects trees (Id, Name, RootObjects). Full table in section 7.

## 2. Structures

### 2.1 Key layout

| Item | Layout | Evidence |
|---|---|---|
| Key | `seg_1 ‖ seg_2 ‖ ... ‖ seg_n` (KeyFldIDs order, catalog.md 2.5a) | SRC fldnorm.cxx:2888-2895 (`UtilMemCpy` of the segment at the end of ErrFLDNormalizeSegment's caller ErrIsamMakeKey, clip to CbLimitKeyMost); SAMPLE |
| Segment | 1 header byte + body. NULL and zero-length segments are 1 byte | SRC fldnorm.cxx:705-737 (FLDNormalizeNullSegment, `plineNorm->SetCb(1)` at 2212-2213 region) |
| Descending | every byte of the segment (header and body) XOR 0xFF | SRC fldnorm.cxx:2330-2335 (`if (fDescending) ... *pb-- ^= 0xff`); SAMPLE: ixSmallBig (Big is descending) and ixMulti (cLong descending) |
| Segment space | `cbKeyAvail = cbKeyMost - bytes so far`; a later segment gets no space once the key is full | SRC fldnorm.cxx:2839-2843 (`cbKeyMost - pfucb->dataSearchKey.Cb()`) |

Each segment is self-delimiting: fixed width (integers, floats, GUID); a 0x00 terminator (cp1252 text and Unicode
sort keys end with one); or the count byte (binary). So a key can be parsed left to right.

### 2.2 Segment header bytes

| Value | Name | Meaning | Evidence |
|---|---|---|---|
| 0x00 | bPrefixNull | NULL (index without SortNullsHigh) | SRC fldnorm.cxx:8, 705-737; SAMPLE: NULL Name rows in ixName |
| 0x40 | bPrefixZeroLength | present but zero-length text or binary value | SRC fldnorm.cxx:9, 705-737; record path 1702-1706 (`fZeroLength = JET_wrnColumnNull != err`); SAMPLE: the ixName entries of rows with Name = '' are 0x40 (the first verifier version that wrote 0x00 failed on exactly those entries) |
| 0x7F | bPrefixData | data follows | SRC fldnorm.cxx:11; BIN-OK FLDNormalizeFixedSegment @ 0x180015680 (`*a3 = 127` at 0x180015684); BIN-OK ErrFLDNormalizeTextSegment @ 0x1801097F4 (`*a3 = 127` at 0x18010989E); BIN-OK FLDNormalizeBinarySegment @ 0x18010F8A0 (`*a3 = 127` at 0x18010F8BE) |
| 0xC0 | bPrefixNullHigh | NULL when the index has fidbSortNullsHigh (0x0800) | SRC fldnorm.cxx:10, 711-713; SRC-READ (no sample index has 0x0800) |
| 0xFF | bSentinel | search padding only, never stored | SRC fldnorm.cxx:12, 1953-2132 |

NULL vs zero-length: the record path (ErrRECIIRetrieveKey, fldnorm.cxx:1697-1706) gives 0x40 for a column that is
present with an empty value and 0x00 (0xC0) for a NULL column. The user search path (ErrFLDNormalizeSegment,
fldnorm.cxx:2196-2216) gives a zero-length value a NULL segment unless `JET_bitKeyDataZeroLength` is passed, in which
case 0x40. Stored keys come from the record path, so the reader uses 0x40 for empty values.

### 2.3 Body by coltyp (stored value -> body)

"LE" = the column's stored little-endian bytes (record.md 3.1). Segment length = 1 + body length.

| coltyp (JET) | Body | Transform | Evidence | Exercised in a sample index |
|---|---|---|---|---|
| Bit (1) | 1 byte | 0x00 if byte = 0, else 0xFF | SRC fldnorm.cxx:466-470 (case JET_coltypBit) | yes: MSysObjects RootObjects (RootFlag 0xFF); false is never indexed there |
| UnsignedByte (2) | 1 byte | as is | SRC fldnorm.cxx:472-480 | no |
| Short (3) | 2 bytes BE | `u16 ^ 0x8000` | SRC fldnorm.cxx:484-495; BIN-OK `ROR2(x ^ 0x8000, 8)` @ 0x18001572A | yes: ixSmallBig (Small), ixMulti (cShort), MSysObjects Type |
| UnsignedShort (17) | 2 bytes BE | as is | SRC fldnorm.cxx:497-505 | no |
| Long (4) | 4 bytes BE | `u32 ^ 0x80000000` | SRC fldnorm.cxx:517-527; BIN-OK `v ^ 0x80000000` and byte swap @ 0x18001568F-0x1800156B2 | yes: every primary key, ixMvLong, MSysObjects ObjidTable/Id |
| UnsignedLong (14) | 4 bytes BE | as is | SRC fldnorm.cxx:537-547 | no |
| Currency (5), LongLong (15) | 8 bytes BE | `u64 ^ 0x8000000000000000` | SRC fldnorm.cxx:555-566; BIN-OK @ 0x180015731-0x18001574B | yes: ixSmallBig (Big, descending) |
| UnsignedLongLong (18) | 8 bytes BE | as is | SRC fldnorm.cxx:573-584 | no |
| IEEESingle (6) | 4 bytes BE | sign set: `~bits`; else `bits ^ 0x80000000` | SRC fldnorm.cxx:592-612; BIN-OK `~v15` @ 0x180015916, `^0x80000000` @ 0x1803173D6 | no |
| IEEEDouble (7), DateTime (8) | 8 bytes BE | sign set: `~bits`; else `bits ^ 0x8000000000000000` | SRC fldnorm.cxx:621-641; BIN-OK `~v7` @ 0x1800156F4, `^sign` @ 0x1800156FA | no |
| GUID (16) | 16 bytes | order `10,11,12,13,14,15,8,9,6,7,4,5,0,1,2,3` of LE bytes (non-.NET); .NET order `3,2,1,0,5,4,7,6,8..15` | SRC fldnorm.cxx:644-675; BIN-OK byte shuffle @ 0x180015841-0x18001587E (not byte-compared) | no |
| Text, Unicode (cp 1200), LongText (12) | Unicode sort key (2.4) | LCMapStringEx, LCMAP_SORTKEY | SRC os/norm.cxx:774-870 (CbNORMMapString_), 871-1050 (ErrNORMMapString); BIN-OK LCMapStringEx call @ 0x180109EA6 in CbNORMMapString_ @ 0x180109DE0 | yes: ixName, ixTxt, ixMvText |
| Text, cp 1252 (ASCII) | uppercased bytes + NUL (2.4) | C-locale uppercase | SRC ese/_osu/normu.cxx:31-107 (ErrUtilNormText) | yes: MSysObjects Name (cp 1252) in the RootObjects and Name indexes (180 + 8 entries) |
| Binary, LongBinary (9, 11) variable | 8-byte chunks + count (2.5) | chunked | SRC fldnorm.cxx:243-410; BIN-OK count 9 and step 8 @ 0x18010F9B4-0x18010F9C2 | no |
| Binary fixed (fid < 128) | raw bytes, cut to segment space (2.5) | 0x7F + raw | SRC fldnorm.cxx:243-300 (fFixedField branch); record path passes fFixedField at 1750-1762 | no (SRC-READ) |
| Text fixed (fid < 128) | as variable text, value already cbMaxLen | in the user path, shorter values are space-padded (RECTextColumnPadding, fldnorm.cxx:2775) | SRC-READ | no |

### 2.4 Text

**Unicode (cp 1200).** Body = LCMapStringEx(locale, flags, text, cch, dst, cb) with `LCMAP_SORTKEY` (0x400). The bytes
returned, including the API's own terminator, are the body (SRC os/norm.cxx:871-1050; BIN-OK 0x180109EA6 passes
`locale = NORM_LOCALE_VER + 14 WCHARs` (byte 0x1C), `flags = DWORD at byte 0x10` (`*(DWORD*)(a1+4 dwords)`, tested for
0x400 at 0x180109E8E), `cchSrc = cb >> 1`, `lpVersionInformation` = the index's NLS version (NULL when none), reserved = 0).
- Flags: the index's LCMapFlags (catalog.md 2.5). Default `dwLCMapFlagsDefault = LCMAP_SORTKEY | NORM_IGNORECASE |
  NORM_IGNOREKANATYPE | NORM_IGNOREWIDTH` = **0x30401** (SRC os/norm.cxx:24). SAMPLE: 0x30401 on every index.
- Locale: LocaleName (UTF-16LE in the catalog, `en-US` on every sample index).
- Truncation (SRC os/norm.cxx:1043-1053): if the sort key is longer than cbT (= segment space - 1), the first cbT bytes
  are kept and nothing is appended. SRC-READ (no sample key is cut; longest sample ixName key is 164 bytes).
- Source data limit (SRC fldnorm.cxx:875-928, 1581-1583, 1777-1793; VERIFIED on 802,306 engine-written keys, reader
  RESULTS.md section 14): an index entry's key is built from the first cbDataMost bytes of each value, whole characters
  only. cbDataMost starts at cbKeyMost and is doubled, and the whole key rebuilt, while a text segment used all
  cbDataMost bytes and still came out shorter than cbKeyMost, the remaining key space and cbVarSegMac. This matters for
  Unicode only: the sort key of a prefix is not a prefix of the sort key of the whole text (the diacritic and case runs
  follow the unicode weights of all characters).
- OLD rule: with cbKeyMost == 255 there is no doubling, so an entry's key comes from the first 255 bytes cut to whole
  characters = **254 bytes (127 chars)**. (The search path, JetMakeKey, cuts the caller's value at 256 bytes instead,
  SRC fldnorm.cxx:95-97; the two agree unless 127 characters give fewer than 254 key bytes.)
- A one-byte value cannot be indexed: LCMapStringEx refuses an empty string and the update fails with
  JET_errUnicodeTranslationFail (VERIFIED, review\UniKeys).
- `LCMAP_UPPERCASE` (SRC os/norm.cxx:702-722, 1021-1032): only when the flags are exactly LCMAP_UPPERCASE (0x200) and
  the upper-case option is on. The body is then the uppercased UTF-16 characters **big-endian**, followed by 0x0000.
  SRC-READ; no sample index.

**cp 1252 (ASCII).** Source bytes of the value (cut at 255 bytes when KeyMost is OLD). `ErrUtilNormText(src, cbT)`
(SRC ese/_osu/normu.cxx:31-107) gives three cases, with `cbT` = segment space - 1:
1. `cbT > len(src)`: the bytes up to the first NUL, C-locale uppercase (a-z only), then 0x00. Length = len + 1.
2. `cbT <= len(src)`, the first cbT-1 bytes contain no NUL, and `src[cbT-1] != 0`: the first cbT-1 uppercased bytes,
   then `src[cbT-1] - 0x20` (unconditional subtraction, `_crt_clocale_toupper_broken`, normu.cxx:80-86). No NUL.
   Length = cbT. Reported as wrnFLDKeyTooBig.
3. Otherwise (embedded NUL): the uppercased bytes up to the NUL, then 0x00.
Verified on the catalog names (case 1 only; no sample name reaches the cut in MSysObjects). Cases 2 and 3: SRC-READ.

**Zero-length text:** header 0x40, no body (2.2).

### 2.5 Binary

Variable binary (SRC fldnorm.cxx:243-410; rec.hxx:981-982 cbFLDBinaryChunk = 8, cbFLDBinaryChunkNormalized = 9):
- Full chunk that is not the last: 8 data bytes + 0x09.
- Last chunk of exactly 8 bytes (column not truncated): 8 bytes + 0x08.
- Last chunk of 1..7 bytes: the bytes, zero-padded to 8, then the count (1..7).
- Truncated column: whole chunks as above (0x09 markers), then the remaining space takes raw bytes (no count).
- Untruncated length = 1 + 9 * ceil(n / 8). BIN-OK 0x18010F8A0 (`v12 -= 8; v19[8] = 9; v17 -= 9`).

Fixed binary (fid < 128): `0x7F` + raw bytes, cut to the segment space (SRC fldnorm.cxx:243-300, fFixedField branch:
`cbSeg = cbField + 1`, then `memcpy`). No chunks. SRC-READ; no sample index. Zero-length: 0x40.

### 2.6 Limits: KeyMost and VarSegMac

| Field | Stored when | Default | Effect | Evidence |
|---|---|---|---|---|
| cbKeyMost (KeyMost, fid 11) | only when != 255 | 255 (`JET_cbKeyMost_OLD`) | max total key bytes. Page maxima: 4K 1000, 8K/16K/32K 2000, 2K 500 | SRC cat.cxx:2891-2895, 4927-4935; jethdr.w:3640-3651; idb.hxx:336-347 |
| cbVarSegMac (VarSegMac, fid 133) | only when != KeyMost | = KeyMost | max bytes of one variable segment, header included; applied only when less than KeyMost (KeyMost+1 means "not set") | SRC fldnorm.cxx:2171-2173; cat.cxx:2846-2850 |
| JET_bitKeyDataZeroLength | search grbit | off | zero-length user value becomes 0x40 (text/binary only); otherwise a NULL segment | SRC fldnorm.cxx:2196-2216 |

Observed: every user primary index in the samples stores **KeyMost = 5** (the Long key size, catalog.md open question 1).
Secondary indexes store no KeyMost (255). The stored value must be used; the page maximum is not the index limit.

### 2.7 Index entries: generation, suppression and bookmarks

- Entry generation (index build, SRC fcreate.cxx:3951-4061): for each row, the key is retrieved by the record path
  (2.8); the entry is written with data = the primary bookmark (`dataPrimaryBM`).
- Suppression, index build (SRC fcreate.cxx:4001-4040). An all-NULL key is written only if fidbAllowAllNulls (0x02);
  a NULL first segment only if fidbAllowFirstNull (0x04); a NULL in any other segment only if fidbAllowSomeNulls (0x08).
  fidbNoNullSeg (0x10) rejects the row (JET_errNullKeyDisallowed). The write path (recupd.cxx) was not read: UNKNOWN
  whether it applies the same rules, but the stored result on the samples follows them.
  SAMPLE: RootObjects (fidb 0x09, no AllowFirstNull) stores only the 8 table rows; ixName (0x40E) stores all 486
  rows including its NULL names; ixSmallBig (0x0E) stores all 486.
- Conditional index (ConditionalColumns, catalog.md 2.5): the record is outside the index unless every conditional
  column satisfies its MustBeNull flag (SRC fldnorm.cxx:1094-1100, 1219-1226: `fMustBeNull && !null` or
  `!fMustBeNull && null` -> wrnFLDNotPresentInIndex). No sample index is conditional. SRC-READ.
- Bookmark: data = the primary key bytes of the row (the normalized primary key, 5 bytes for Simple). SAMPLE: the data
  of every secondary entry equals the normalized primary key of its row (all indexes in section 7).
- Leaf order: (key, data) (btree.md 4.4; SRC daedef.hxx:1922 CmpKeyData). Duplicate values sort by bookmark.
- Page flag 0x400 (fPageNonUniqueKeys) marks the tree. Unique secondary trees (MSysObjects Name, RootObjects) use the
  same node layout with the bookmark as data.

### 2.8 Record path: ErrRECIRetrieveKey / ErrRECIIRetrieveKey (SRC fldnorm.cxx:875-1900)

This is the path that writes stored keys (fcreate.cxx:3951-3964, 4064-4076 call it). Per segment (`iidxsegT`):
1. The column is read: tagged via ErrRECRetrieveTaggedColumn(itag = rgitag[seg]) (fldnorm.cxx:1310-1320), others via
   ErrRECRetrieveNonTaggedColumn. `rgitag[seg]` is the instance number (1-based) that the index iteration assigns to a
   multi-valued segment (fcreate.cxx:3951-3964: one call per combination of instances; `ksT.Increment`).
2. Instance 1 absent (JET_wrnColumnNull): NULL segment (fldnorm.cxx:1352-1363, 1699-1706; `fNullFirstSeg` / `fNullSeg`
   are set). So a multi-valued column with no values gives one NULL entry (SAMPLE, section 7).
3. Instance > 1 absent: wrnFLDOutOfKeys; no entry for that instance (fldnorm.cxx:1356, 1621-1624).
4. Present, length 0: NULL-type segment with fZeroLength = 1 (0x40 for text/binary; fldnorm.cxx:1702-1706).
5. Present: normalized with the same helpers as 2.3-2.5, with cbKeyAvail and cbVarSegMac: text -> ErrFLDNormalizeTextSegment
   (fldnorm.cxx:1721-1736), binary -> FLDNormalizeBinarySegment with fFixedField (1750-1762), other fixed -> FLDNormalizeFixedSegment (1766-1770).
6. Long values: the value is read up to cbDataMost bytes (initially cbKeyMost, fldnorm.cxx:1002-1031; intrinsic 1446-1498,
   separated LV 1505-1569 read by LID). If the segment is shorter than the key space and the value was cut at cbDataMost,
   fNeedMoreData is set (fldnorm.cxx:1795-1797) and the caller doubles cbDataMost and retries (fldnorm.cxx:902-910).
   Consequence: for a long Unicode value the reader must supply enough characters for the sort key to fill the segment.
7. Tuple indexes (pidb->FTuples, first segment only): the text starts at ichOffset (ibTupleOffset, fldnorm.cxx:1257-1300),
   is cut to CchTuplesLengthMax, and a value shorter than CchTuplesLengthMin gives wrnFLDOutOfTuples (1619-1660). The
   index build loops over ichOffset = IchTuplesStart + k * CchTuplesIncrement, one entry per tuple (fcreate.cxx:4040-4061).
   SRC-READ; no sample.
8. The normalized segments are appended (the caller keeps the total within cbKeyMost).

Descending: applied to each segment after normalization. The record path's own descending statement was not located
line by line (UNKNOWN location); the verifier applies XOR 0xFF per segment and reproduces every descending key
(ixSmallBig, ixMulti).

### 2.9 Primary index and DBK

- Primary key = normalized user primary key (2.1-2.6). Data = the record (record.md).
- Table without a user primary: key = DBK, a 4-byte big-endian counter. recupd.cxx:1795-1803 gets the next value
  (`ptdb->ErrGetAndIncrDbkMost(&dbk)`) and writes `KeyFromLong(pbKey, dbk)`; `suffix.SetCb(sizeof(DBK))`. KeyFromLong =
  `ReverseBytesOnLE(ul)` (SRC inc/daedef.hxx:2050-2053). SRC-READ; no sample table without a primary. The starting value
  (ErrRECIInitDbkMost, recupd.cxx ~1790) was not read: UNKNOWN.

### 2.10 Multi-valued, tagged and LV values in keys

Covered by 2.8 steps 1-3 and 6. Multi-valued columns (fidbMultivalued 0x80 in the index, grbit 0x400 in the column):
one entry per instance. At most one multi-valued segment per index is verified here; a cross-product index (fidbCrossProduct
0x2000) was not read and is UNKNOWN. Tagged single values: the tagged value bytes as in record.md 4.5. Separated LV: the
LV bytes read through the LID (record.md 2.10; LV tree is the LV worker's area).

## 3. Constants / flags / enums

| Value | Name | Meaning | Evidence |
|---|---|---|---|
| 0x00 | bPrefixNull | NULL | SRC fldnorm.cxx:8 |
| 0x40 | bPrefixZeroLength | present, zero-length text/binary | SRC fldnorm.cxx:9; SAMPLE |
| 0xC0 | bPrefixNullHigh | NULL, SortNullsHigh | SRC fldnorm.cxx:10 |
| 0x7F | bPrefixData | data segment | SRC fldnorm.cxx:11; BIN-OK (3 functions, 2.2) |
| 0xFF | bSentinel | search padding only | SRC fldnorm.cxx:12 |
| 0x01 / 0x00 | bUnicodeSortKeySentinel / Terminator | sort-key separator and end (in the LCMapStringEx output) | SRC fldnorm.cxx:21-22 |
| 0x00 | bASCIISortKeyTerminator | end of cp1252 body | SRC fldnorm.cxx:24 |
| 8 / 9 | cbFLDBinaryChunk / Normalized | binary chunk / segment chunk | SRC inc/rec.hxx:981-982; BIN-OK 0x18010F9B4 |
| 0x80000000, 0x8000, 0x8000000000000000 | sign flips (Long, Short, Currency/LongLong) | integer order | SRC fldnorm.cxx:517-566; BIN-OK |
| 0x30401 | default LCMapFlags | LCMAP_SORTKEY 0x400 \| NORM_IGNORECASE 0x1 \| NORM_IGNOREKANATYPE 0x10000 \| NORM_IGNOREWIDTH 0x20000 | SRC os/norm.cxx:24; SAMPLE (every index) |
| 0x400 | LCMAP_SORTKEY | return a sort key | SRC os/norm.cxx:51; BIN-OK test @ 0x180109E8E |
| 0x200 | LCMAP_UPPERCASE | uppercase-only body (UTF-16BE) | SRC os/norm.cxx:62, 1021-1032 |
| 255 | JET_cbKeyMost_OLD | default KeyMost / VarSegMac | jethdr.w:3651; SRC cat.cxx:2892 |
| 500 / 1000 / 2000 | JET_cbKeyMost2K / 4K / 8K-32K page | page maximum of KeyMost | jethdr.w:3640-3642; idb.hxx:336-347 |
| 0x02, 0x04, 0x08, 0x10 | fidbAllowAllNulls, fidbAllowFirstNull, fidbAllowSomeNulls, fidbNoNullSeg | entry suppression (2.7) | catalog.md 2.5b; SRC fcreate.cxx:4001-4040 |
| 0x0400 / 0x0800 | fidbLocalizedText / fidbSortNullsHigh | Version/SortID present / NULL header 0xC0 | catalog.md 2.5b; SAMPLE (0x0400 on ixName, 0x40E) |
| 0x0080 / 0x2000 | fidbMultivalued / fidbCrossProduct | multi-valued segment / cross product | catalog.md 2.5b; SAMPLE (0x80 on ixMvText, ixMvLong) |

## 4. Algorithms

### 4.1 Build a key from typed values (search path, 2.1-2.6)

```
cbKeyMost = KeyMost (stored) or 255
vsm       = VarSegMac (stored) or cbKeyMost
capVar    = vsm if vsm < cbKeyMost else none
key = empty
for each segment s (col = column of s.columnid, desc = s.descending):
    if len(key) >= cbKeyMost: break                        # no room: later segments dropped
    avail = cbKeyMost - len(key)
    cap   = min(avail, capVar) if capVar else avail
    if value is NULL:                  seg = [0xC0 if fidb&0x0800 else 0x00]
    elif text/binary and len 0:        seg = [0x40]
    elif fixed numeric:                seg = [0x7F] + body(coltyp, LE bytes)            # 2.3
    elif Unicode text:                 seg = [0x7F] + LCMapStringEx(locale, LCMapFlags, text)   # 2.4
    elif cp1252 text:                  seg = [0x7F] + ErrUtilNormText(src, cap-1)       # 2.4 (3 cases)
    elif fixed binary:                 seg = [0x7F] + raw
    else (variable binary):            seg = binary_chunks(value)                        # 2.5
    seg = seg[:cap]                                        # cut, no terminator added
    if desc: seg = XOR 0xFF over every byte
    key += seg
```
Evidence: SRC fldnorm.cxx:2143-2403 (ErrFLDNormalizeSegment), 2444-2912 (ErrIsamMakeKey). SAMPLE: `keys_verify.py`
(`build_segment`, `make_key`) reproduces every sample key (section 7).

### 4.2 Primary seek

K = normalized primary key (4.1). Example, Id = 1 (Long): `7F 80 00 00 01`. Descend the primary tree with K
(btree.md 4.3; unique tree, K = key only). The leaf node with key == K is the row; its data is the record. Exact match.

### 4.3 Secondary seek by value (non-unique)

1. K = normalized key of the search values. A prefix of complete leading segments is a valid K; a partial segment is not.
2. Descend the index tree with K (key bytes only, no data). btree.md 4.3 places the descent in child c = first i
   with S_i > K; entries in children before c are < K, so every entry with key == K is in child c or after it.
3. From that position scan forward in leaf order (pgnoNext, btree.md 4.4). Stop at the first entry whose key is not
   K (exact) or does not start with K (prefix).
4. Each match: data = bookmark. Resolve with 4.2.
A key of length KeyMost (2.6) is a candidate only: confirm the record's column value after the lookup.
Evidence: btree.md 4.3 (BIN-OK IlineNDISeekGEQInternal @ 0x180041BD0, ErrNDSeek @ 0x18000B780). Not run as a seek in this
pass: SAMPLE covers the key bytes and the leaf order used here; the descent itself is UNKNOWN as tested.

Prefix exactness: K = leading complete segments is an exact prefix because each segment is self-delimiting (2.1).
Range seeks on Unicode text (LIKE 'abc%') are NOT exact: the sort key of a prefix is not in general a prefix of the sort
key of the longer string (UNKNOWN for the NLS tables; do not rely on it).

### 4.4 Table by name (catalog)

- Name index (objid 4, pgno 7, fidb 0x11): key = `[ObjidTable][Type][Name]`. A table's ObjidTable is its own objid, so
  the name alone is not a seek key.
- RootObjects index (objid 5, pgno 10, fidb 0x09): key = `[RootFlag][Name]`. Tables have RootFlag = 0xFF; rows with a
  NULL RootFlag are not in the tree (2.7). To find table "Simple":
  `K = 7F FF | 7F 53 49 4D 50 4C 45 00` (`7F FF 7F 53 49 4D 50 4C 45 00`, the name uppercased, NUL-terminated).
  Descend pgno 10 with K and read the matching entry; its data is the MSysObjects primary key of the table (13 bytes).
  SAMPLE: the entries of pgno 10 include exactly `7FFF7F53494D504C4500` for Simple (p4096), and the 8 table entries
  match the expected set (section 7).

### 4.5 Catalog primary (MSysObjects Id index, pgno 4)

Key = `7F ‖ BE(ObjidTable ^ 0x80000000) ‖ 7F ‖ BE(Type ^ 0x8000) ‖ 7F ‖ BE(Id ^ 0x80000000)` = 13 bytes.
SAMPLE: all records of 5 samples matched (section 7).

### 4.6 Descending example

Simple ixSmallBig (+Small -Big), Small = -697, Big = 1234567 (values of row 1 of the sample set).
Small (ascending): `7F ‖ BE(Small ^ 0x8000)` = `7F 7D 47`.
Big (descending): `7F 80 00 00 00 00 12 D6 87`, then XOR 0xFF over all 9 bytes = `80 7F FF FF FF FF ED 29 78`.
Key = `7F 7D 47 80 7F FF FF FF FF ED 29 78`. Computed by the formula; the verifier compares all 486 ixSmallBig keys.

## 5. C# notes

```csharp
using System.Buffers.Binary;
static byte[] SegLong(int v) { var s = new byte[5]; s[0] = 0x7F; BinaryPrimitives.WriteUInt32BigEndian(s.AsSpan(1), (uint)v ^ 0x80000000u); return s; }
static byte[] SegShort(short v) { var s = new byte[3]; s[0] = 0x7F; BinaryPrimitives.WriteUInt16BigEndian(s.AsSpan(1), (ushort)((ushort)v ^ 0x8000)); return s; }
static byte[] SegCurrency(long v) { var s = new byte[9]; s[0] = 0x7F; BinaryPrimitives.WriteUInt64BigEndian(s.AsSpan(1), (ulong)v ^ 0x8000000000000000UL); return s; }
static byte[] SegNull(bool sortNullsHigh) => [sortNullsHigh ? (byte)0xC0 : (byte)0x00];
static void Desc(Span<byte> seg) { for (int i = 0; i < seg.Length; i++) seg[i] ^= 0xFF; }
// Unicode: kernel32 LCMapStringEx(locale, 0x30401, text, text.Length, buf, cb, IntPtr.Zero, IntPtr.Zero, 0) via P/Invoke.
//   Body = returned bytes (includes the API terminator); segment = 0x7F + body, cut to the segment space.
//   Windows only; depends on the NLS data of the running OS (section 8.1).
// Cp1252 text: ErrUtilNormText rules (2.4). Variable binary: 8-byte chunks with count bytes (2.5).
// Primary seek: SegLong(id). Secondary: key = concatenated segments; data = bookmark.
// Table by name: [0x7F,0xFF] ++ SegAsciiUpper(name); SegAsciiUpper = [0x7F] ++ upper(name) ++ [0x00].
```

## 6. Reader-relevant vs ignorable

Reader-relevant: segment headers and bodies (2.2-2.5), Unicode sort keys and flags (2.4), descending complement (2.1),
KeyMost/VarSegMac (2.6), entry suppression and bookmarks (2.7), the record-path rules (2.8), seeks (4.2-4.4),
catalog keys (4.4-4.5).

Ignorable for a read-only driver: key writing; the write path of suppression (2.7); DBK generation (2.9: only the
stored key is needed); conditional and tuple indexes unless the driver seeks into them; search-only limit encodings
(0xFF padding, JET_bitPartialColumn*, JET_bitSubStrLimit); NLS version handling beyond section 8.1.

## 7. Verification

Script: `N:\refs\esent\verify\keys_verify.py` (`python -I keys_verify.py [sample dirs]`). It imports `btree_walk.py` and
`catalog_dump.py` (not modified). Keys are built from expected.json values with the rules of 4.1. Unicode sort keys come
from kernel32 `LCMapStringEx` through ctypes, with the catalog's locale and flags (en-US, 0x30401). The engine's stored NLS
version is NOT passed (NULL lpVersionInformation), so the sort keys come from **the local Windows NLS data** (Windows 11,
build 26200). Final run: exit 0, OVERALL mismatches 0 on all five samples. Full output saved at
C:\Users\ldy\AppData\Local\Temp\claude\s\492721505978\scratchpad\keys_verify_out.txt.

Index segment types of the samples (dumped from the catalog):

| Sample | Table | Index | fidb | keyMost | Segments (coltyp, D = descending, M = multi-valued) |
|---|---|---|---|---|---|
| p4096, p32768 | Simple | primary | 0x2F | 5 | Id (Long) |
| p4096, p32768 | Simple | ixName | 0x40E | - | Name (Text, cp 1200) |
| p4096, p32768 | Simple | ixSmallBig | 0x0E | - | Small (Short), Big (Currency, D) |
| p4096, p32768 | Wide, Empty, Big | primary | 0x2F | 5 | F00 / Id (Long) |
| edge sets | Tagged | ixMvText | 0x48E | - | MvText (Text 1200, M) |
| edge sets | Tagged | ixMvLong | 0x8E | - | MvLong (Long, M) |
| edge sets | DerivedA, DerivedB | primary | 0x22F | 5 | TKey (Long, inherited template column) |
| edge sets | Types | ixTxt | 0x40E | - | TxtVarU (Text 1200) |
| edge sets | Types | ixMulti | 0x0E | - | cShort (Short), cLong (Long, D) |
| bigtag | BigTag, Del | primary | 0x2F | 5 | Id (Long) |

Entries compared (mismatches 0 in every row):

| Sample | Tree | Entries | Notes |
|---|---|---|---|
| p4096 | Simple primary (root 31) | 486 | Long |
| p4096 | Simple ixName (root 32) | 486 | Unicode; NULL and 0x40 entries |
| p4096 | Simple ixSmallBig (root 33) | 486 | Short + descending Currency |
| p4096 | Wide primary (47) / Empty (68) / Big (84) | 50 / 0 / 20000 | primary only |
| p4096 | MSysObjects Id (pgno 4) / Name (7) / RootObjects (10) | 180 / 180 / 8 | cp1252 Name; Bit RootFlag; Short Type |
| p32768 | same trees (roots 31, 32, 33, 47, 63, 79) | 486 / 486 / 486 / 50 / 0 / 20000 | |
| p32768 | MSysObjects Id / Name / RootObjects | 180 / 180 / 8 | |
| edge_p4096 | Tagged ixMvText (85), ixMvLong (86) | 85 / 85 | multi-valued; 5 empty rows give 5 NULL entries |
| edge_p4096 | Types ixTxt (384), ixMulti (385) | 20 / 20 | Unicode; Short + descending Long |
| edge_p4096 | primaries: WideRec 30, Tagged 25, Defaults 200, DerivedA 50, DerivedB 50, Deleted 999, Types 20 | as listed | |
| edge_p4096 | MSysObjects Id / Name / RootObjects | 303 / 303 / 12 | |
| edge_p32768 | same trees (large pages) | as above (ixMvText 85, ixMvLong 85, ixTxt 20, ixMulti 20) | |
| bigtag_p32768 | BigTag primary (31) / Del primary (63) | 25 / 2000 | |
| bigtag_p32768 | MSysObjects Id / Name / RootObjects | 258 / 258 / 6 | |

Also checked: every secondary entry's data is the normalized primary key of an existing row (zero "bookmark not found"),
and the primary tree holds that exact key (membership against the walked leaves, not a separate descent).

Not exercised by any sample (SRC-READ or SRC-ONLY, formulas not verified on bytes): Unicode truncation and the OLD
256-byte rule; cp1252 cases 2 and 3 of 2.4; KeyMost other than 5/255; VarSegMac; SortNullsHigh (0xC0); variable and fixed
binary indexes; fixed Text; GUID, Double, Single, DateTime, UnsignedByte, UnsignedLong, UnsignedLongLong, UnsignedShort in
indexes; Bit false in an index; DBK; cross-product indexes; conditional and tuple indexes; long LV values in keys;
`LCMAP_UPPERCASE` bodies.

Binary spot checks (IDA): FLDNormalizeFixedSegment @ 0x180015680 (127 prefix; Short, Long, Currency, Single, Double
transforms), FLDNormalizeBinarySegment @ 0x18010F8A0 (127 prefix; chunk step 8 and count 9), ErrFLDNormalizeTextSegment
@ 0x1801097F4 (127 prefix at 0x18010989E), CbNORMMapString_ @ 0x180109DE0 (LCMapStringEx at 0x180109EA6; flags test 0x400 at
0x180109E8E). The LCMapStringEx flag value is a runtime field, not a constant in the binary.

## 8. Open questions

1. **Reproducibility of Unicode sort keys.** [Mostly closed 2026-12-09: the sort-key algorithm and SortDefault.nls are
   described in sortkeys.md and implemented in the reader, which builds the same keys as LCMapStringEx and as the engine
   (reader RESULTS.md section 14). Version, SortID, LCMapFlags and LocaleName are decoded into IndexDef. Still open: other
   NLS versions than 6.5.2, and the kernel32 feature switches of sortkeys.md section 4.] Original text:
   Sort keys come from the NLS data of the running Windows build. The index
   records its sort version (catalog Version, fid 136; SAMPLE 1694356008731906 on ixName) and SortID (fid 137, 16 bytes).
   The engine passes that version to LCMapStringEx (SRC os/norm.cxx:774-830, `lpVersionInformation`). This verifier
   passed NULL and got byte-identical keys on this machine for every Unicode index key (ixName 486 per clean sample,
   ixMvText 85, ixTxt 20). Whether a different Windows NLS build yields different sort keys for these strings is NOT
   established; decoding Version/SortID and reading MSysLocales (catalog.md section 7, a key-value store for locale and
   sort data, not decoded here) would settle it. Until then a reader that seeks by Unicode value may miss rows on another
   NLS build; seek by primary key or walk the index.
2. Why KeyMost = 5 is stored on every user primary (catalog.md open question 1). The value equals the Long key size in every
   sample; no sample has a longer primary key.
3. Truncation and the cut rules (2.4 cases 2-3, 2.5 truncated binary, 2.6) are source-only.
4. Fixed-type transforms (Double, Single, DateTime, GUID, UnsignedByte, UnsignedLong, Bit false) were source plus IDA
   spot checks. [Closed 2026-12-09: verified against engine-written keys, reader RESULTS.md section 15.]
5. The record path's descending statement (2.8) was not located line by line; the sample evidence covers it.
6. The write path of entry suppression (recupd.cxx) was not read.
7. ErrRECIInitDbkMost (starting DBK) and ErrFLDNormalizeTaggedData (fldnorm.cxx:741-860, used by fldmod.cxx) were not read.
8. Seek descent (4.3): now executed by the C# reader (`EseDump keytest`, reader\RESULTS.md section 13): exact primary
   seeks, seeks to the first key at or after a value, and prefix reads on secondary indexes return the same entries as a
   full walk. Seeks by a Unicode value: run since 2026-12-09 (primary key of 9,397 Unicode text rows, prefix reads on
   21 Unicode indexes; reader RESULTS.md section 14).

## 9. Functions analysed

| Address / file | Name | Role |
|---|---|---|
| src ese/fldnorm.cxx:8-24 | prefix and sentinel constants | 0x00 / 0x40 / 0xC0 / 0x7F / 0xFF; sort-key sentinels |
| src ese/fldnorm.cxx:23-178 | ErrFLDNormalizeTextSegment | text: Unicode sort key or cp1252, cut to cbT |
| src ese/fldnorm.cxx:243-410 | FLDNormalizeBinarySegment | variable binary chunks; fixed branch at 243-300 |
| src ese/fldnorm.cxx:448-700 | FLDNormalizeFixedSegment | fixed numeric, GUID bodies (cases at 466-675) |
| src ese/fldnorm.cxx:705-737 | FLDNormalizeNullSegment | NULL / zero-length headers |
| src ese/fldnorm.cxx:862-1900 | ErrRECIIRetrieveKey (record path) | per-segment read, itagSequence, NULL instances, normalization, doubling, conditional, tuples |
| src ese/fldnorm.cxx:875-929 | ErrRECIRetrieveKey | entry point and cbDataMost doubling loop |
| src ese/fldnorm.cxx:2143-2403 | ErrFLDNormalizeSegment | user search path: dispatch, cap, descending, limit grbits |
| src ese/fldnorm.cxx:2444-2912 | ErrIsamMakeKey | key assembly over segments |
| src os/norm.cxx:24 | dwLCMapFlagsDefault | 0x30401 |
| src os/norm.cxx:774-870 | CbNORMMapString_ | LCMapStringEx call (BIN-OK 0x180109DE0) |
| src os/norm.cxx:871-1053 | ErrNORMMapString | sort-key copy, truncation, LCMAP_UPPERCASE body |
| src ese/_osu/normu.cxx:31-107 | ErrUtilNormText | cp1252 uppercase, NUL, truncated branch |
| src inc/rec.hxx:981-982 | cbFLDBinaryChunk(Normalized) | 8 / 9 |
| src ese/recupd.cxx:1795-1803 | DBK write | ErrGetAndIncrDbkMost + KeyFromLong |
| src inc/daedef.hxx:2050-2053 | KeyFromLong | ReverseBytesOnLE |
| src ese/fcreate.cxx:3951-4061 | index build loop | record key per instance, suppression 4001-4040, tuples 4040-4061 |
| src ese/cat.cxx:2846-2895, 4864-4935 | VarSegMac / KeyMost store and read | limits in the catalog |
| 0x180015680 | FLDNormalizeFixedSegment (binary) | prefix 127, integer and float transforms (BIN-OK) |
| 0x18010F8A0 | FLDNormalizeBinarySegment (binary) | prefix 127, chunk step 8, count 9 (BIN-OK) |
| 0x1801097F4 | ErrFLDNormalizeTextSegment (binary) | prefix 127 (BIN-OK) |
| 0x180014EB0 | ErrFLDNormalizeSegment (binary) | dispatch (not byte-checked) |
| 0x180109DE0 | CbNORMMapString_ (binary) | LCMapStringEx(name, flags, src, cb/2, dst, cb, nlsver, NULL, 0) (BIN-OK call) |
| 0x180109A70 | ErrNORMMapString (binary) | sort-key buffer handling (not byte-checked) |
| 0x1800143D0 | ErrRECIRetrieveKey (binary) | record-to-key entry point (not byte-checked) |
| `N:\refs\esent\verify\keys_verify.py` | le_bytes, fixed_data, binary_segment, fixed_binary_segment, ascii_norm, build_segment, make_key, make_keys, check_sample, check_catalog | verifier (section 7) |
