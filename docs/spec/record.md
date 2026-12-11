# ESE data record format (record area)

> **Corrections (2026-12-07, Phase-1 gap pass):** (1) 2.10: lid64First corrected to 0x8000000080000001 (= lid64Flag | (lid32Max+2), SRC rec.hxx:114; the source comment's "0x8000000010000001" is an arithmetic slip; matches longvalue.md 2.2 and the sample minimum). (2) 2.8: stated why large pages and LongText/LongBinary never produce TWOVALUES (SRC tagfld.cxx ErrSetColumn second-instance branch). (3) 3.4: maximum record size rewritten: K is the index's own KeyMost (on-disk CbKeyMost; 255 when absent, and minimized to 1 + fixed key size for fixed-key primaries on every open), not the 1000/2000 JET_cbKeyMost limits; sample values now match. (4) 4.4: no change; source rule re-checked (tagfld.cxx:1499-1519: explicit NULL only for default-bearing columns, with the JET_bitSetRevertToDefaultValue exception). (5) 8.14 / 7c: flag-deleted nodes all carry fNDVersion (3000 of 3000 in Del); skip rule is fNDDeleted regardless of fNDVersion (btree.md 4.5). (6) LID32 separated references are sample-verified on efv7060/efv8020 (stale "not seen" removed from 2.10, 2.1 summary, 8.5). (7) Section 10 added (verification status).
>
> **Corrections (2026-12-07, review fix pass):** (1) 3.1 / 3.1a: DateTime is an arbitrary raw double; FromOADate is not a valid decoder (throws, rounds to ms); the reader keeps the 8 bytes and offers a non-throwing precision-preserving conversion. (2) 4.7: Unicode text is not validated by the engine (lone surrogates are legal and must be preserved); cp 1252 undefined bytes and other code pages return raw bytes plus a best-effort string. (3) 4.5: the ESE97 derived-table tagged-column rule (no fDerived bit below FidTaggedFirst) is stated; the reader fails closed for such tables. ENGINE-VERIFIED: review_values_p4096.

Binary: esent.dll 10.0.26100 (IDA, DB format 1568.300.620). Source: ref/ese-src/dev/ese (2022, DB 1568.290.600).
Evidence tags: `SRC file:line` = public source; `BIN-OK func @ addr` = confirmed in the binary; `SAMPLE` = decoded
and compared by `verify\record_verify.py` on the real samples (4K, 8K, 16K, 32K); `SRC-ONLY` = source only, not
seen in any sample and not binary-checked; `UNKNOWN` = not established.
Builds on `findings\btree.md` (leaf node = key + data; data = this record) and `findings\page.md` (tags, page size).

## 1. Summary

- A record is the data part of a primary-index leaf node (`btree.md` 2.1). It is a self-describing blob: a 4-byte
  header, a fixed area, a null bitmap, a variable offset table, variable data, then the tagged area (TAGFIELDS).
- Column ids (JET_COLUMNID) are FIDs: fixed 1..127, variable 128..255, tagged 256..JET_ccolMost. Fixed fid N is
  bit (N-1)&7 of the null bitmap; variable fid 128+k is entry k of the offset table (SRC rec.hxx:21-41, daedef.hxx:145-194).
- Fixed columns sit at their catalog `ibRecordOffset` (absolute from the record start). Catalog-open fixup (SRC cat.cxx:6322-6356): a fixed column added later (AddColumn) gets an offset at the end of the fixed area, and a deleted fixed column keeps a placeholder offset that is never read. Columns created with the table are laid out in order from offset 4 (SRC cat.cxx:5396-5401, the MSO pattern; the user-table create path was not read). Verification assumed this and it held
  on every record (SAMPLE: 486 + 50 + 20000 records, all layouts consistent).
- Null: fixed = bit 1 in the null bitmap; variable = bit 0x8000 of the offset entry; tagged = absence of the TAGFLD, or an
  explicit NULL entry (ib bit 0x2000 on small pages, zero length; header bit 0x20 on large pages, length 1). An explicit
  NULL overrides a column default (SAMPLE, 67 rows). An entry with an empty body is a zero-length value, not NULL (2.11). Columns past the last stored fid are absent, which is how a
  trailing NULL variable column is stored (SAMPLE: Bin NULL rows have fidVarLast 129, not 130).
- Tagged values: a TAGFLD array (fid + ib word, 4 bytes each) followed by the values. Small pages (2K..8K) and large
  pages (16K/32K) differ in the ib mask (0x1FFF vs 0x7FFF), in whether the 1-byte TAGFLD_HEADER is always present, and in
  where the NULL override bit sits (section 2.6). The sample exercised the header rule and the NULL override on both
  page classes (edge samples, 67 explicit NULLs). The large-page ib mask (0x7FFF) is SAMPLE-verified by the bigtag
  samples: tagged ib values up to 16269 (16K) and 32656 (32K) decode with mask 0x7FFF (section 7c).
- Derived tables (edge samples): an inherited template column and an own column can share a tagged fid (256). The TAGFLD
  fDerived bit (ib 0x8000) selects the column, so lookup is by (fid, fDerived) (section 4.5, 4.8).
- TWOVALUES (header 0x10, body = cb1 + value1 + value2): sample-verified on 4K and 8K pages (15 records in three Tagged
  columns; header 0x18, which also carries 0x08). The source rule for the form: adding a second instance to a small-page
  value that has no TAGFLD_HEADER gives TWOVALUES; a large page always gives MULTIVALUES (tagfld.cxx:1419-1450; section 2.8).
- A tagged value's header byte carries: fLongValue 0x01, fCompressed 0x02, fSeparated 0x04, fMultiValues 0x08,
  fTwoValues 0x10, fNull 0x20 (large only), fEncrypted 0x40. Separated values hold a LID (LID32 = 4 bytes, LID64 = 8
  bytes; the 9400/9620 samples use LID64, the 7060/8020 samples LID32). Compressed values are handed to the compression decoder after the header byte.
- Text: UTF-16LE for code page 1200, 1252 for code page 1252, raw bytes for binary; no terminator (SAMPLE, all rows).
- Primary keys: the leaf KEY is a normalized key and is NOT used to rebuild column values. Values come only from the
  record data (SAMPLE: the record's Id matched expected.json for all 20000 Big rows and all 486 Simple rows).

## 2. Structures

### 2.1 Record header RECHDR (4 bytes, at the record start)

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x00 | 1 | u8 | fidFixedLastInRec | FID value of the last fixed column present in the record. 0 = no fixed column (fidFixedNone). Fixed column count = this value (fids start at 1) | SRC inc/rec.hxx:296-301, 456, 503-505; BIN-OK ErrRECIFixedColumnInRecord @ 0x18011B58C (`v3 = byte0`, `a1 > v3` -> not in record); SAMPLE (Simple 10, Wide 40, Big 2) |
| 0x01 | 1 | u8 | fidVarLastInRec | FID value of the last variable column present. 127 = none (fidVarNone); otherwise 128..255. Variable count = value - 127 | SRC rec.hxx:297-299, 457, 464, 509; SAMPLE (Simple 130/129, Big/Wide 127) |
| 0x02 | 2 | u16 LE | ibEndOfFixedData | Offset from record start to the end of the fixed area = start of the variable offset table. The null bitmap ends here (bitmap at ibEnd - cbBitmap) | SRC rec.hxx:300, 512-526; SAMPLE: layout consistent on 100% of records |

Total header 4 bytes (`cbRecordMin`, SRC rec.hxx:344-345; rec.cxx:8 `ibRECStartFixedColumns = REC::cbRecordMin` = 4).
A record of 4 bytes is valid (no columns).

### 2.2 Fixed area and null bitmap

Fixed user data runs from offset 4 to `ibEndOfFixedData - cbNullBitmap`. Each fixed column is at its catalog
`ibRecordOffset` (absolute from the record start), size per coltyp (section 3.1).

Null bitmap (`cbNullBitmap = (fidFixedLastInRec + 7) / 8`, located at `ibEndOfFixedData - cbNullBitmap`):

| Bit | Meaning | Evidence |
|---|---|---|
| byte `(fid-1) >> 3`, bit `(fid-1) & 7` | 1 = NULL, 0 = not NULL. Fixed fid N has bit index N-1 | SRC rec.hxx:1-13 (`FixedNullBit(ifid) = 1 << (ifid % 8)`), rec.hxx:522-531; BIN-OK ErrRECIFixedColumnInRecord @ 0x18011B58C (`1 << ((a1-1)&7)`, byte `(a1-1)>>3` from `ibEnd - ((cfix+7)>>3)`); SAMPLE (Flag null = 44 rows, all match) |

Fixed columns with fid > fidFixedLastInRec are not in the record (section 4.4).

### 2.3 Variable offset table (2 bytes per variable column in the record)

Starts at `ibEndOfFixedData`. Entry k (fid 128+k), k = 0 .. varCount-1, `varCount = fidVarLastInRec - 127`.

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 2k | 2 | u16 LE | entry k | Bits 0-14 (`& 0x7FFF`) = end of variable column k, relative to the start of variable data (`PbVarData`). Bit 15 (`0x8000`) = NULL flag | SRC rec.hxx:21-41 (`IbVarOffset` mask `WORD(-1)>>1`, `FVarNullBit` 0x8000), rec.hxx:543-566; BIN-OK REC::IbVarOffsetStart @ 0x180094620 (`& 0x7FFF`, returns 0 for fid 128), ErrRECIRetrieveVarColumn @ 0x18005AEE0 (`& 0x7FFF` for end and length); ErrRECIVarColumnInRecord @ 0x180132810 (NULL = entry < 0 as int16, i.e. bit 0x8000); SAMPLE (Name null 12, Ascii null 11, all match) |

Start of column k = 0 for k = 0, else end of column k-1 (the offset of the previous entry with the NULL bit cleared).
A NULL variable column has start = end (zero length) and the NULL bit set (SRC rec.hxx:1580-1583 DEBUG assert).

### 2.4 Variable data area

Starts at `ibEndOfFixedData + 2 * varCount` (SRC rec.hxx:568-574). Length = `offset[varCount-1] & 0x7FFF`
(`IbEndOfVarData`, SRC rec.hxx:576-582; zero if no variable columns). The tagged area begins at
`PbVarData + IbEndOfVarData` (SRC rec.hxx:594-597).

### 2.5 Tagged area: TAGFIELDS array (4 bytes per entry)

Starts at `PbTaggedData` (end of variable data). The first TAGFLD's ib word gives the array size in bytes:
`count = ib0 / 4` (ib0 masked with the page-size ib mask). Entry k's value spans `[ib_k, ib_{k+1})`, the last one
ends at the end of the record. Offsets are relative to the start of the TAGFLD array (= PbTaggedData).

Evidence: SRC inc/tagfld.hxx:1045-1070 (TAGFIELDS ctor: `count = Ib(0)/sizeof(TAGFLD)`), tagfld.hxx:1129-1153
(`PbData = PbTaggedColumns() + Ib`, `CbData = next Ib - this Ib`); BIN-OK FIsValidTagfields @ 0x180255648
(first TAGFLD ib >= 4, ib % 4 == 0, ib <= record bytes). SAMPLE: 2229 entries (Simple, 4 sizes), 374 (Wide).

### 2.6 TAGFLD (4 bytes): fid + ib word

| Offset | Size | Type | Name | Small page (cbPage <= 0x2000: 2K, 4K, 8K) | Large page (16K, 32K) | Evidence |
|---|---|---|---|---|---|---|
| +0 | 2 | u16 LE | fid | FID (256..) of the tagged column | same | SRC tagfld.hxx:174, 186 |
| +2 | 2 | u16 LE | ib word | bits 0-12 (`& 0x1FFF`) = offset of the value (from the TAGFLD array start) | bits 0-14 (`& 0x7FFF`) = offset | SRC tagfld.hxx:241-246 (`maskIb = fSmallPage ? 0x1fff : 0x7fff`); BIN-OK InitVariablesWithPageSize @ 0x180139B88 (`cbPage > 0x2000` -> fExtendedInfo = 0, maskIb = 0x7FFF; else fExtendedInfo = 0x4000, maskIb = 0x1FFF; globals @0x1803FF9EC / 0x1803FF9E8) |
| +2 bit 15 | 1 | bit | fDerived | 0x8000: column derived from a template column in a derived table | 0x8000 (same bit; ib mask is 0x7FFF) | SRC tagfld.hxx:177, 192, 165-166; SAMPLE (edge 4K..32K, DerivedA/DerivedB): set on the inherited TTag entry (fid 256), 50 entries per size, clear on own ATag/BTag entries with the same fid |
| +2 bit 14 | 1 | bit | fExtendedInfo | 0x4000: a TAGFLD_HEADER byte precedes the value. Clear = plain value, no header | NOT a flag: bit 14 is part of the ib (value always has a header) | SRC tagfld.hxx:244, 248-257; BIN-OK TAGFLD::FExtendedInfo @ 0x180093780 (`!fExtendedInfo || (ib & fExtendedInfo)`) |
| +2 bit 13 | 1 | bit | fNullSmallPage | 0x2000: column is NULL (overrides a default). Value length 0 | NOT a flag: bit 13 is part of the ib (ib uses bits 0-14) | SRC tagfld.hxx:178, 1169-1173; BIN-OK TAGFLD::FNull @ 0x1800E7FE0 (`if (qword_1803FB3D8 <= 0x2000) return ib & 0x2000`); SAMPLE (edge 4K/8K): 67 explicit NULLs, Defaults.DTag, all match (the default is not applied) |

Large-page NULL: the header byte's fNull bit 0x20 (section 2.7), not the ib bit (SRC tagfld.hxx:1171-1177, 1188-1190;
BIN-OK TAGFLD::FNull @ 0x1800E7FE0, large branch `header & 0x20`).

### 2.7 TAGFLD_HEADER (1 byte, first byte of a value that has one)

Whether a header byte exists:
- Large page: always (ib bit 14 is part of the offset, `FExtendedInfo` is unconditionally true).
- Small page: only if the ib bit 0x4000 is set. The writer sets it only when the header byte is non-zero
  (`FNeedExtendedInfo = !FIsSmallPage() || m_bHeader`, SRC tagfld.hxx:58; tagfld.cxx:1087, 1122-1125).

| Bit | Value | Name | Meaning | Evidence |
|---|---|---|---|---|
| 0 | 0x01 | fLongValue | Value is of coltyp LongText (12) or LongBinary (11) (`FRECLongValue`) | SRC tagfld.hxx:18-19, rec.hxx:1286-1289; BIN-OK TAGFLD_HEADER ctor @ 0x180095714 (`coltyp - 11 <= 1` -> 0x01); SAMPLE (all LV columns) |
| 1 | 0x02 | fCompressed | Value is compressed (decompress with the compression worker's routine). Input = bytes after the header byte | SRC tagfld.hxx:47, 27-31; BIN-OK ctor @ 0x180095714 (`a5` -> 0x02); tagfld.cxx:4421-4430 (header skipped before decompress); BIN-OK CreateTagfldIterator_ @ 0x180253B4C (body at ib+1); SAMPLE (Zip 178, ZipBin 177 single values) |
| 2 | 0x04 | fSeparated | Value is not inline: the body is a LID referencing the LV tree (`lv`) | SRC tagfld.hxx:48, 21-25; BIN-OK ctor @ 0x180095714 (`a3` -> 0x04); SAMPLE (840 references, all 8 bytes) |
| 3 | 0x08 | fMultiValues | Column has several values; body = MULTIVALUES (section 2.9) | SRC tagfld.hxx:49; SAMPLE (Multi: 243 records, 852 instances) |
| 4 | 0x10 | fTwoValues | Column has exactly two values; body = TWOVALUES (section 2.8). Set together with 0x08 in the sample | SRC tagfld.hxx:50; BIN-OK TAGFIELDS::FIsValidTwoValues @ 0x180255780 (layout); TWOVALUES exists only for non-LV columns (SRC tagfld.hxx:450); SAMPLE (edge 4K/8K): 15 records: Tagged.MvLong 5, MvBin 5, MvText 5 (section 2.8). Clean samples: none, because their multi-valued column is LongText (LV, not allowed). On 16K/32K the same values are MULTIVALUES (0x08 only) |
| 5 | 0x20 | fNull | NULL value (LARGE pages only; on small pages NULL is ib bit 0x2000). Value length = 1 (header only) | SRC tagfld.hxx:51, 39-41, 1171-1177; tagfld.cxx:1646 (`cb == 1` for large NULL); BIN-OK TAGFLD::FNull @ 0x1800E7FE0 (`header & 0x20`); SAMPLE (edge 16K/32K): 67 explicit NULLs, header byte 0x20, Defaults.DTag (a column with a default), all match. Columns without a default store NULL as absence (BigTag, section 7c) |
| 6 | 0x40 | fEncrypted | Encrypted long value (a flag; see the encryption worker, if any) | SRC tagfld.hxx:52, 33-37; SAMPLE: not produced |
| 7 | 0x80 | (unused) | Not used by TAGFLD_HEADER (`maskFlags = 0x7F`) | SRC tagfld.hxx:53 |

Single value, no multi/two flags: the body follows the header byte. For a separated LV the body is the LID (section 2.10).
Compressed and separated are mutually exclusive (SRC tagfld.hxx:15, 95-96).

### 2.8 TWOVALUES (header 0x10; layout SAMPLE-verified on 4K and 8K)

| Offset (from the header byte) | Size | Name | Meaning | Evidence |
|---|---|---|---|---|
| 0 | 1 | header | fTwoValues | SRC tagfld.hxx:397-421 |
| 1 | 1 | cb1 | Length of the first value (u8) | SRC tagfld.hxx:408, 443-461; BIN-OK FIsValidTwoValues @ 0x180255780 (`v8 = byte[+1]`, `v8 <= total-2`) |
| 2 | cb1 | value 1 | First value | SRC tagfld.hxx:461 |
| 2+cb1 | rest | value 2 | Second value = remaining bytes (`cbSecond = total - 2 - cb1`) | SRC tagfld.hxx:457; BIN-OK (`v4 - 2` bound) |

Limit: the binary rejects a TWOVALUES column larger than 0x200 bytes (BIN-OK FIsValidTwoValues, message "larger
than maximum possible size for TWOVALUES"). The largest sample body is about 202 bytes, so the limit is not reached.

SAMPLE (edge 4K and 8K, 15 records: Tagged.MvLong 5 rows, MvBin 5, MvText 5). Example, MvLong: the body after the header
is `04 d0 07 00 00 d1 07 00 00`, i.e. cb1 = 4, value 1 = 2000, value 2 = 2001 (Long). MvBin: cb1 = 100 and 100 bytes.
MvText: cb1 = 14 (2 rows) or 16 (3 rows). Header = 0x18. The decoder matched every value.
Reader rule: test 0x10 BEFORE 0x08. A header with both bits is TWOVALUES, not MULTIVALUES (the MULTIVALUES array
would read the cb1 byte as an offset and fail). On 16K and 32K the same two-instance values use header 0x08 with the
MULTIVALUES array (`04 00 08 00 | d0 07 00 00 | d1 07 00 00`), so the choice between the two forms depends on the
page class. Source rule (tagfld.cxx:1419-1450, ErrSetColumn): when a second instance is added and the existing value has a
TAGFLD_HEADER (or the page is large), the value is converted with ConvertToMultiValues; otherwise (small page, plain value)
ConvertToTwoValues, which sets fTwoValues (tagfld.cxx:537-575). The two forms in the sample follow that rule.
Why large pages never use TWOVALUES: a large page always has a TAGFLD_HEADER (2.7), so the existing value always takes
the `pheader != NULL` MULTIVALUES branch. The TWOVALUES branch asserts `!fLargePage` and `!FRECLongValue(coltyp)`
(tagfld.cxx second-instance `else` branch, ~1440-1446). The same assert means LongText/LongBinary never use TWOVALUES on
any page size (their values carry a header, 2.11). Reader rule therefore reduces to: TWOVALUES only for a non-LV value
on a small page with header bit 0x10 set.

### 2.9 MULTIVALUES (header 0x08; body = offset array + instance data)

The offset array starts right after the header byte (`PbMultiValues = header + 1`). Entries are u16 LE.

| Offset (from the array start) | Size | Name | Meaning | Evidence |
|---|---|---|---|---|
| 0 | 2 | MVOFFSET[0] | `ib0 & 0x7FFF`; count = ib0 / 2 (first instance starts right after the array) | SRC tagfld.hxx:498-503, 584-590, 616-622; BIN-OK MULTIVALUES::ErrRetrieveInstance @ 0x18011AAEC (`& 0x7FFF`) |
| 2k | 2 | MVOFFSET[k] | `& 0x7FFF` = start of instance k (relative to the array start); bit 15 (`0x8000`) = fSeparatedInstance (instance k is a LID) | SRC tagfld.hxx:501-503, 529, 536; BIN-OK ErrRetrieveInstance @ 0x18011AAEC (`v6 & 0x8000`) |
| ib0 .. | - | instance data | Instance k = bytes `[start_k, start_{k+1})`; last = up to the end of the body | SRC tagfld.hxx:675-686 (`CbData`); BIN-OK MULTIVALUES::CbData @ 0x180123254 |

The count in the binary is `(u16 >> 1) & 0x3FFF` (BIN-OK CreateTagfldIterator_ @ 0x180253B4C), equal to `(ib0 & 0x7FFF) / 2`.
Compression of a multi-valued column: the header's fCompressed applies to instance 0 only (SRC tagfld.hxx:698-699,
`FCompressed() && imv == 0`). Not produced by the sample generator for MV (the Zip columns are single values).
SAMPLE (clean): 243 MULTIVALUES records; instance counts 2 and 5 (i.e. 2 * 121 + 5 * 122 = 852), all intrinsic LongText.
SAMPLE (bigtag, 16K and 32K): BigTag.M02 has 40 instances; the largest MULTIVALUES body is 9212 bytes (above 8191), and its 805 cells match on each size. Instance offsets stay below 0x7FFF. SAMPLE (edge): Tagged.MvLong, MvBin, MvText and MvLB: 50 MULTIVALUES records on 4K/8K and 65 on 16K/32K (the 15
two-instance rows of the small pages are counted here on large pages). Separated instances (offset bit 0x8000, LID64,
references only; LV content not walked): MvLB has 12 separated instances (one in each of 12 rows; 25 intrinsic cells in
total across MvLB); MvLT has 16 separated instances in 8 two-instance rows (header 0x09) plus 9 single separated values
(header 0x05): 25 separated cells, 0 intrinsic. Compressed instance 0: not produced.

### 2.10 Separated value: LID reference (the body of a separated value)

| Body length | Format | Evidence |
|---|---|---|
| 4 bytes | LID32, u32 LE | SRC rec.hxx:152-216 (`LvId`, `_LID32`), rec.hxx:934-941 (`LidOfSeparatedLV` = `LvId::FromULE`) |
| 8 bytes | LID64, u64 LE; the top bit (1<<63) marks it as a LID64 value (`lid64Flag`), `lid64First = lid64Flag \| (lid32Max + 2) = 0x8000000080000001` (SAMPLE minimum LID, longvalue.md 2.2) | SRC rec.hxx:111-114 (the comment there reads 0x8000000010000001, an arithmetic slip), 152-180 |

Which format is used: the table flag `ptdb->m_fLid64` is set when the database format feature `JET_efvLid64` (9080)
is enabled (SRC fileopen.cxx:191-199; sysver.cxx:70; tdb.hxx:588). In these samples (DB format 1568.300.620) all 840
separated references are 8 bytes (SAMPLE); the edge samples add 69 single and 28 multi-instance references, all 8 bytes. The reader should choose the LID width by the body length (4 or 8), which
is how the engine validates it (SRC rec.hxx:431-447 `FValidLidRef`). LID32 IS sample-verified: efv7060_p8192 and
efv8020_p8192 (engine formats 1568.20.0) hold 840 single separated 4-byte references (verify\record_verify.py counter
`single_separated_lid4=840`), and efvold_p4096 (1568.200.440) holds 840 8-byte ones. The width follows the format, as
the tree key does (longvalue.md 8b). The earlier "not seen" note was stale (corrected 2026-12-07).
The LV tree lookup (LID -> chunks) is the `longvalue` worker's job; this worker stops at "value is LID x".

### 2.11 Intrinsic LongText / LongBinary (fLongValue set, no separated/compressed flag)

Short LongText/LongBinary values are stored inline: the body is the raw value (UTF-16LE for code page 1200). Their
header byte is 0x01 (single) so a small page keeps a header byte. SAMPLE: 629 intrinsic LV-coltype single values
(Note 325 of length 6..12 chars, Blob 183 of 0..10 bytes, Multi 121 single-value rows), all match.

Zero-length values (edge, verified): an entry whose body is empty (header 0x01 only for LongText; no body bytes for
Binary, with or without a header byte depending on the page class) reads as a zero-length value. Tagged.ZLLT (9 rows) and
Tagged.ZLBin (8 rows) read ''. This is distinct from an explicit NULL (2.7, header 0x20 or ib 0x2000) and from an absent
entry (no TAGFLD: ZLLT 16 rows, ZLBin 17 rows, both read NULL).

## 3. Constants, coltyp sizes and encodings

### 3.1 Fixed-column size by coltyp (JET_coltyp values from published/inc/jethdr.w:5451-5502)

| coltyp | Value | Stored size | Encoding | Evidence |
|---|---|---|---|---|
| Bit | 1 | 1 | 0 = false, non-zero = true | SRC cat.cxx:8729-8733 (`ulLength = 1`); SAMPLE (Flag, 442 true/false matches) |
| UnsignedByte | 2 | 1 | u8 | SRC cat.cxx:8729-8733; SAMPLE (U8) |
| Short | 3 | 2 | i16 LE | SRC cat.cxx:8735-8739; SAMPLE (Small) |
| Long | 4 | 4 | i32 LE | SRC cat.cxx:8741-8746; SAMPLE (Id, Def, F00..F39, Opt) |
| Currency | 5 | 8 | i64 LE (scaled integer, value as stored) | SRC cat.cxx:8748-8754; SAMPLE (Big) |
| IEEESingle | 6 | 4 | IEEE 754 binary32 LE | SRC cat.cxx:8741-8746; SAMPLE (edge, Types.cSingle: 15 values, float32 round trip, match) |
| IEEEDouble | 7 | 8 | IEEE 754 binary64 LE | SRC cat.cxx:8748-8754; SAMPLE (Dbl, exact) |
| DateTime | 8 | 8 | An arbitrary 8-byte IEEE double (OLE date convention: days since 1899-12-30, fraction = time of day) that the engine stores WITHOUT validation: NaN, infinities, -0, subnormals and values outside the .NET/OLE range are all legal and are returned bit for bit | SRC cat.cxx:8748-8754; SAMPLE (When, 466 rows match to < 1 ms); ENGINE-VERIFIED review_values_p4096 (20 bit patterns incl. NaN, +-Inf, -0, 1e300, 5e-324). See 3.1a |
| Binary (fixed) | 9 | cbMax (1..JET_cbColumnMost) | raw bytes | SRC cat.cxx:8760-8775; SAMPLE (Big.Payload, 200 bytes, 20000 rows); SAMPLE (edge, Types.cBinFix cbMax 16: 15 values, all 16 bytes) |
| Text (fixed) | 10 | cbMax | code-page bytes, no terminator | SRC cat.cxx:8760-8775; SAMPLE (edge, Types.cTxtFixU cbMax 10 = 5 chars and cTxtFixA cbMax 10 = 10 chars: all 15 values full length). Padding of shorter values was NOT observed |
| UnsignedLong | 14 | 4 | u32 LE | SRC cat.cxx:8741-8746; SAMPLE (U32) |
| LongLong | 15 | 8 | i64 LE | SRC cat.cxx:8748-8754; SAMPLE (edge, Types.cLL: 15 values, match) |
| GUID | 16 | 16 | Windows GUID layout: Data1 u32 LE, Data2 u16 LE, Data3 u16 LE, Data4 8 bytes raw. Same as Python `uuid.UUID(bytes_le=...)` | SRC cat.cxx:8756-8758; SAMPLE (G, 470 rows match the printed GUID) |
| UnsignedShort | 17 | 2 | u16 LE | SRC cat.cxx:8735-8739; SAMPLE (edge, Types.cUShort: 15 values, match) |
| UnsignedLongLong | 18 | 8 | u64 LE | SRC cat.cxx:8748-8754; SAMPLE (edge, Types.cULL: 15 values, match; values set by number, see sample README) |
| LongBinary / LongText | 11 / 12 | variable (never fixed) | see 2.7 / 2.11 | SRC rec.hxx:1286-1297 |
| SLV | 13 | obsolete | not used | SRC published jethdr.w:5474 |

UlCATColumnSize @ 0x1800B3F74 is the binary's size function (BIN, 147 bytes, `coltyp <= 8` switch present);
the per-branch values were not all decoded; the sizes above are source plus the sample-verified rows.
Endianness: all integers little-endian, as the host (SRC rec.cxx `SetPbDataField` byte-swaps only on big-endian hosts,
rec.hxx:1154-1181).

### 3.1a DateTime conversion (reader rules)

The stored value is the double `v`. The engine returns it unchanged; its own text/API form is a .NET `DateTime` only when `v` is inside the OLE range. A lossless reader keeps `bits = uint64` (bit pattern, so NaN payloads and -0 survive) and derives the calendar time only on request: `ticks = 599264352000000000 + trunc(v) * 864000000000 + round(|v - trunc(v)| * 864000000000)` (the time-of-day part of a NEGATIVE date is the positive fraction, e.g. -1.25 = 1899-12-29 06:00, not 18:00), reported as unavailable (never an exception) for NaN, infinities and values outside 0001-01-01..9999-12-31. The conversion keeps 100 ns ticks; `FromOADate` rounds to 1 ms, which made distinct stored doubles compare equal in the earlier dump format. A dump format must therefore show the bits (the reader writes `{"bits":"<16 hex>","iso":"<100 ns rendering or empty>"}`; comparisons use the bits).

### 3.2 Field-ID ranges (FID, daedef.hxx:145-225)

| Range (FID value) | Kind | Column id (JET_COLUMNID) | Index into null bitmap / offset table / TAGFLD | Evidence |
|---|---|---|---|---|
| 1..127 | fixed | = fid | `fid - 1` (null bit index) | SRC daedef.hxx:186, 218-225 (`_fidFixedLeastVal = 1`, `_fidFixedMostVal = 127`) |
| 128..255 | variable | = fid | `fid - 128` (offset entry) | SRC daedef.hxx:190, 218-219 (`_fidVarLeastVal = 128`) |
| 256..JET_ccolMost | tagged | = fid | `fid - 256` | SRC daedef.hxx:194, 212-213 (`_fidTaggedLeastVal = 256`) |
| 0 | none (fidFixedNone) | - | - | SRC daedef.hxx:148, 225; rec.hxx:456 |
| 127 | none (fidVarNone) | - | - | SRC rec.hxx:457, 464 |

Template bit: `fCOLUMNIDTemplate = 0x80000000` in the JET_COLUMNID value (SRC daedef.hxx:716). A template column is
stored in the template table's record layout; a derived table's TAGFLD uses fDerived 0x8000 for template columns that
it overrides or inherits (SRC rec.hxx:257-280, tagfld.hxx:284-289). Edge samples (DerivedA, DerivedB over template
Tmpl) verify the derived layout and the (fid, fDerived) lookup (4.5, 4.8). FESE97 derived rules and column
overrides (a derived column with a template column's name) are not verified.

### 3.3 Page-size dependent constants

| Constant | Small (2K/4K/8K) | Large (16K/32K) | Evidence |
|---|---|---|---|
| TAGFLD ib mask | 0x1FFF | 0x7FFF | SRC tagfld.hxx:241-246; BIN-OK InitVariablesWithPageSize @ 0x180139B88 (writes TAGFLD::maskIb and fExtendedInfo by page size) |
| TAGFLD fExtendedInfo (header present flag) | 0x4000 (per value, conditional) | 0 (always header) | SRC tagfld.hxx:244, 248-257 |
| TAGFLD fNullSmallPage | 0x2000 (ib bit) | not used (header 0x20) | SRC tagfld.hxx:1169-1190; BIN-OK FNull @ 0x1800E7FE0 |
| TAGFLD fDerived | 0x8000 | 0x8000 | SRC tagfld.hxx:177 |
| Header (PGHDR) size for the page the record sits on | 40 | 80 | page.md 2.1-2.2 |
| Variable offset NULL bit / mask | 0x8000 / 0x7FFF | same | SRC rec.hxx:21-41; BIN-OK @ 0x180094620 |
| MULTIVALUES offset mask / separated bit | 0x7FFF / 0x8000 | same | SRC tagfld.hxx:501-503 |

### 3.4 Maximum record size (SRC rec.hxx:348-411; cpage.hxx:1100-1110; node.hxx:256; daedef.hxx:5798-5816)

- CbNDNodeMost(cbPage) = CbPageDataMax = cbPage - hdr - 8, with hdr = 40 (small) / 80 (large), 8 = one reserved TAG (4) + insertion overhead (4) (cpage.hxx:1100-1110).
- Small pages: CbRecordMost(K) = CbNDNodeMost - 2 - max(255, 2 + K). Large pages: CbRecordMost(K) = CbNDNodeMost - 2 - 2 - K (rec.hxx:373, 377).
- K = the index's own key limit `pidb->CbKeyMost()` (rec.hxx:405-411 `CbRecordMost(cbPage, pidb)`). That is the on-disk
  KeyMost column (catalog.md 2.5, fid 11) when present, and 255 (JET_cbKeyMost_OLD, jethdr.w:3651) when absent. For a
  primary index whose segments are all fixed-size, the engine minimizes K to 1 + sum of segment sizes on every index
  open (catalog.md section 3; fileopen.cxx:375-545, 2356, 2381). It is NOT
  the table-wide default JET_cbKeyMost 1000/2000 (jethdr.w:3640-3641), which an earlier draft used. sizeof(DBK) = 4 is
  used only by the CHECK form CbRecordMostCHECK (rec.hxx:385-387), a reference value.
- Small pages: the key term is `max(JET_cbKeyMostMin = 255, 2 + K)` (rec.hxx:373), so any K <= 253 gives the same limit.
- Large pages: `CbNDNodeMost - 2 - 2 - K` (rec.hxx:377, cbKeyCount = 2, node.hxx:256, cpage.hxx CbPageDataMax).

| Page | K = 5 (fixed Long primary key: stored KeyMost, and the minimized value on open) | K = 4 (CHECK form) | K = 255 (no stored KeyMost and a non-fixed key, e.g. text primary; not sample-verified) |
|---|---|---|---|
| 4K | 3791 (4048 - 2 - 255) | 3791 | 3789 |
| 8K | 7887 (8144 - 2 - 255) | 7887 | 7885 |
| 16K | 16287 (16296 - 2 - 2 - 5) | 16288 | 16037 |
| 32K | 32671 (32680 - 2 - 2 - 5) | 32672 | 32421 |

The samples' primary indexes have KeyMost 5 (catalog.md 3, open question 1 resolved), so K = 5 is the reader value for
these tables. Sample maxima (WideRec 3781/7873/16240 bytes at 4K/8K/16K, BigTag 16283 at 16K, 32000 at 32K) are all below
the K = 5 limit, and the refused next size is consistent with it (section 7b, 7c).

The CHECK column matches the binary constants `cbPage - 305` (small) and `cbPage - 96` (large) in
ErrRECIRetrieveVarColumn @ 0x18005AEE0 (decompile line 28) and ErrRECIRetrieveFixedColumn @ 0x180055A90 (line 33):
BIN-OK by value.

Sample evidence (edge samples, WideRec; section 7b; build_notes.txt per folder). The largest accepted records are 3781
(4K), 7873 (8K), 16240 (16K) and 32000 (32K) bytes. All are below the K = 5 limits (3791, 7887, 16287, 32671). The engine
refuses a record when `cbRec + cbGrow > REC::CbRecordMost(pfucb)` (tagfld.cxx:1427-1450, JET_errRecordTooBig):
build_notes shows the next size refused (EsentRecordTooBigException) on 4K, 8K and 16K. The 32K generator stopped at 120
variable columns, not at a size limit, so no 32K refusal was seen.
The WideRec and BigTag primary indexes have KeyMost 5 (1 segment-header byte + Long), so their K is 5, not 4. BigTag fills rows
to 16283 and 32670 bytes; the next column is refused, consistent with limits 16287 and 32671 (section 7c). The earlier
"K = 4 / CHECK form" reading was an inference that the samples cannot distinguish from K = 5 on the refusal side; K = 5 is
the value the engine stores. The 1000/2000 table defaults are not a limit for these tables and must not be used.
Status: small-page limits are SAMPLE-consistent; large-page limits are SAMPLE-consistent only as upper bounds (no sample
record reaches the limit exactly). K = 255 (absent KeyMost) is SOURCE-ONLY.

## 4. Algorithms

Input: `rec` = record bytes (the leaf node data), `small` = (cbPage <= 0x2000), and the table's fixed column list
(fid, coltyp, cbMax, offset, size) from the catalog. Verified in `verify\record_verify.py` (`parse_record`).

### 4.1 Parse the record header and areas

```
fidFixed = rec[0]                 // raw FID value, 0 = no fixed columns
fidVar   = rec[1]                 // raw FID value, 127 = no variable columns
ibEnd    = u16le(rec, 2)
nFixedBitmapBytes = (fidFixed + 7) / 8
bitmap   = ibEnd - nFixedBitmapBytes
nVar     = (fidVar >= 128) ? fidVar - 127 : 0
offTable = ibEnd                  // u16 entries
varBase  = ibEnd + 2 * nVar       // start of variable data
tagBase  = (nVar > 0) ? varBase + (u16(offTable + 2*(nVar-1)) & 0x7FFF) : ibEnd
// tagged area = rec[tagBase : len(rec)]   (empty if tagBase == len(rec))
```
Evidence: SRC rec.hxx:503-586, 594-597; BIN-OK ErrRECIRetrieveVarColumn @ 0x18005AEE0 (offset table reads and masks).

### 4.2 Fixed column (fid f, catalog offset o, size s)

```
if f > fidFixed:                    -> column not in record (4.4)
ifid = f - 1
isNull = rec[bitmap + ifid/8] & (1 << (ifid % 8))
if isNull:  value = NULL
else:       value = rec[o : o+s] decoded per coltyp (3.1)
```
Evidence: SRC rec.hxx:1503-1518; BIN-OK ErrRECIFixedColumnInRecord @ 0x18011B58C.

### 4.3 Variable column (fid f = 128 + k)

```
if f > fidVar:                      -> column not in record (4.4)
end   = u16(offTable + 2k) & 0x7FFF
start = (k == 0) ? 0 : (u16(offTable + 2(k-1)) & 0x7FFF)
if u16(offTable + 2k) & 0x8000:     -> NULL
else value = rec[varBase + start : varBase + end]
```
Evidence: SRC rec.hxx:549-566, 1559-1593; BIN-OK IbVarOffsetStart @ 0x180094620, ErrRECIRetrieveVarColumn @ 0x18005AEE0.

### 4.4 Column not in the record (missing)

- Fixed: `f > fidFixedLastInRec` -> the catalog default record value if the field has the DEFAULT flag (ffieldDefault
  0x0010, SRC inc/tdb.hxx:179), else NULL (JET_wrnColumnNull). SRC ese/fldext.cxx:340-372.
- Variable: `f > fidVarLastInRec` -> not in record (SRC rec.hxx:1559-1562, JET_errColumnNotFound); the caller reads the
  default if the field has one, else NULL. SAMPLE: the 10 trailing-NULL Bin rows read as NULL and match.
- Tagged: no TAGFLD with that (fid, derived) pair (4.5) -> the default record value if the column has a default
  (SRC tagfld.cxx:1759, 2051), else NULL; multi-valued: zero instances. An explicit NULL entry is written only when the column has a default (tagfld.cxx:1499-1519; a column without a default is NULL by absence) (ib bit 0x2000 on small
  pages, header 0x20 on large pages) overrides the default (SRC tagfld.hxx:178, 1169-1204; tagfld.cxx:1519).
- Default bytes come from the catalog column record (`DefaultValue`, see catalog.md; the default record itself is the
  catalog worker's). In the clean samples Simple.Def is stored in every record, so the default path was not used there.
- SAMPLE (edge, verified): an absent column with the default flag reads the catalog default.
  NewFixDef (fixed, fid 3, default 7, added after the rows were written): 100 absent rows read 7, all match.
  Defaults.DTag (tagged, default bytes "tagged-default"): 66 absent rows read the default, all match.
- SAMPLE (edge, verified): an explicit NULL overrides the default and is NOT replaced by it. DFix (fixed bit), DVar
  (offset 0x8000), DBin (offset 0x8000) and DTag (ib 0x2000 on small pages, header 0x20 on large pages) each hold 67
  explicit NULLs in exactly the same 67 rows (no row has a partial NULL pattern), and all read NULL.
- SAMPLE (edge, verified): an absent column without the default flag reads NULL: NewFixNoDef (150 rows), NewVar (175),
  NewTag (180), all match.
- NOT exercised: a default on an absent variable or binary column (no DVar/DBin row is absent); a default on a
  derived-table column (none exists in the samples); a default on a multi-valued column.
- Verifier (edge): `edge_value` applies the catalog default when the value is ABSENT and ffieldDefault (0x0010) is set;
  otherwise the value is compared as NULL. The clean-sample path is unchanged (no defaults there).
### 4.5 Tagged column (fid F, derived flag)

TAGFIELDS orders entries with derived entries (fDerived 0x8000) before non-derived ones, each group by fid
(SRC inc/tagfld.hxx:302-317, 1120-1127). A lookup therefore matches the pair (fid, derived), where
`derived = FRECUseDerivedBit(columnid, ptdb)`: true only for a template column of a table that has a template
and is not in the FESE97 exception (SRC inc/rec.hxx:257-280). For an ordinary table derived = false and the lookup is
by fid alone. For a derived table of an ESE97-format template (`FESE97DerivedTable`, catalog.md 4.7) `FRECUseDerivedBitForTemplateColumnInDerivedTable` returns `!FESE97DerivedTable() || fid >= FidTaggedFirst`: template tagged columns with fid BELOW the derived table's FidTaggedFirst were written WITHOUT the fDerived bit, so a lookup of such a column must use derived = false (SRC rec.hxx:257-270, tagfld.hxx:284-289, 1727). Implementing this needs the template layout of an ESE97 file, for which no sample exists; the reader refuses such tables (EseUnsupportedException) rather than return wrong values. Then:

```
find t with t.fid == F and t.derived == want_derived     (sorted search)
if none: default-or-NULL (4.4)
value = bytes [tagBase + t.ib : tagBase + nextIb]   (nextIb = next TAGFLD's ib, or len(rec) - tagBase)
small = (cbPage <= 0x2000)
if small and (t.ib_word & 0x2000): NULL (length 0)
if small: hasHeader = (t.ib_word & 0x4000) != 0 ; else hasHeader = True
if hasHeader:
    h = value[0]; body = value[1:]
    if not small and (h & 0x20): NULL (length 1)
    if h & 0x10: TWOVALUES on body (2.8)      // tested BEFORE 0x08: a two-value entry carries both bits
    elif h & 0x08: MULTIVALUES on body (4.6)
    elif h & 0x04: separated: LID = u32 or u64 from body (2.10)
    elif h & 0x02: compressed: body -> compression worker (input = body bytes)
    else intrinsic body (decode per coltyp)
else: intrinsic value = value (plain, no header)
```
Evidence: SRC tagfld.hxx:58, 1160-1204; tagfld.cxx:4352-4432 (header skip before decode); BIN-OK TAGFLD::FNull
@ 0x1800E7FE0, TAGFLD_HEADER ctor @ 0x180095714, FExtendedInfo @ 0x180093780, CreateTagfldIterator_ @ 0x180253B4C
(body at ib+1; 0x10, 0x08, 0x04, 0x02, 0x40 tests). SAMPLE: 2603 tagged entries decoded on each page size (2229 Simple,
374 Wide). SAMPLE (edge): DerivedA and DerivedB (template Tmpl) store the inherited TTag entry with fDerived set and their own
ATag/BTag entries with fDerived clear, all with fid 256. The (fid, fDerived) pair selects the column; every value
matched (ATag 16 non-NULL + 34 absent, BTag 12 + 38, TTag 25 separated). Without fDerived, ATag would have read the
TTag entry and failed (LV header on a Long column). The reader's `derived` flag is "this column is inherited from the
template" (catalog origin: the template's column list), which is how the samples were decoded.

### 4.6 MULTIVALUES

```
arr = body                          // offsets are relative to body
count = (u16(arr,0) & 0x7FFF) / 2
for k in 0..count-1:
    start = u16(arr, 2k) & 0x7FFF
    end   = (k+1 < count) ? (u16(arr, 2(k+1)) & 0x7FFF) : len(arr)
    sepK  = u16(arr, 2k) & 0x8000
    inst  = arr[start:end]
    if sepK (and fLongValue): inst is a LID
    elif (k == 0) and fCompressed: inst is compressed
    else: intrinsic
```
Evidence: SRC tagfld.hxx:575-686; BIN-OK ErrRetrieveInstance @ 0x18011AAEC, CbData @ 0x180123254.

### 4.7 Text decode

Code page 1200: UTF-16LE, length = byte count / 2, no terminator, no BOM. The engine does NOT validate Unicode text: unpaired (lone) surrogates are legal, stored verbatim and returned verbatim by the engine API, so a reader must copy the UTF-16 code units (a UTF-8 round trip or `Encoding.Unicode.GetString` with replacement turns them into U+FFFD and loses data). An odd byte count CAN occur (corrected 2026-12-08, REAL: 127 values of a LongText code page 1200 column in a Windows Update `DataStore.edb` have an odd byte count, and the ESE API returns them unchanged; whether any engine path rejects such a value on write was not traced in the source). A reader must return such a value as raw bytes, never truncate it or treat it as corruption.

Code page 1252: single-byte; bytes 0x81, 0x8D, 0x8F, 0x90, 0x9D are undefined in Windows-1252 (a .NET decoder maps them to C1 controls, a strict one fails); a reader returns the raw bytes together with a best-effort string instead of throwing. Other code pages: the engine accepts only 1252 and 1200 for Text/LongText columns (code page 0 on a Text column is stored as 1252); a catalog with any other code page is outside the spec, the reader returns the bytes (no exception) and a best-effort decode. Binary (cp 0): raw. SAMPLE: Name (1200, var), Ascii (1252, var), Note (1200, LV), Multi (1200, MV), Zip (1200, LV), all match. ENGINE-VERIFIED: review_values_p4096 (lone surrogates in a fixed-size column, a variable column and an LV; cp 1252 text with undefined bytes).

### 4.8 Derived table layout (SAMPLE-verified on DerivedA and DerivedB over template Tmpl)

- The derived table's catalog column list holds its own columns only. The template's columns (Tmpl: TKey fid 1 at
  ib 4, TVar fid 128, TTag fid 256) are read from the template table and inherited. Records of the derived table store
  them: TKey in the fixed area, TVar in the variable area, TTag as a tagged entry with fDerived set.
- Own fixed columns follow the template's fixed area: AFix (fid 2) sits at ib 8, after TKey (ib 4, size 4). Catalog
  offsets are contiguous; fidFixedLast = 2 in the records (SRC inc/tdb.hxx:886-912 for the rule).
- Own variable columns continue the variable fid sequence: AVar (fid 129) follows TVar (fid 128). fidVarLast = 129.
- Own tagged columns start again at fid 256 (ATag, BTag are catalog columnid 256, and the record agrees). The source
  rule (fileopen.cxx:112-170, documented in catalog.md 4.7) gives template last+1 only for an ESE97-format template and
  256 otherwise. The sample's template is ESE98-format, so 256 is the expected value. The fDerived bit separates the two (4.5).
- Not verified: a derived column that overrides a template column of the same name (no such column in the samples);
  FESE97 derived layouts; writes.
## 5. C# notes

```csharp
// Record header (4 bytes, LE). Fixed/variable/tagged layout is computed, not a struct.
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct RecHdr { public byte FidFixedLast; public byte FidVarLast; public ushort IbEndOfFixed; }

// TAGFLD (4 bytes)
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct TagFld { public ushort Fid; public ushort IbWord; }

// Sketch: fixed column
static ReadOnlySpan<byte> FixedValue(ReadOnlySpan<byte> rec, int fidFixedLast, int ibEnd, int fid, int off, int size)
{
    int bm = ibEnd - (fidFixedLast + 7) / 8;
    int ifid = fid - 1;
    if ((rec[bm + ifid / 8] & (1 << (ifid & 7))) != 0) return ReadOnlySpan<byte>.Empty; // NULL
    return rec.Slice(off, size);
}

// Sketch: tagged entry
static int TagIbMask(bool small) => small ? 0x1FFF : 0x7FFF;
// value i: start = tagBase + (IbWord & mask); end = (i+1 < n) ? tagBase + (next IbWord & mask) : rec.Length
// small: NULL if (IbWord & 0x2000) != 0; header present iff (IbWord & 0x4000) != 0
// large: header always present; NULL iff header & 0x20
// header: 0x01 LV, 0x02 compressed, 0x04 separated, 0x08 MV, 0x10 two, 0x20 null (large), 0x40 encrypted
// test 0x10 (two) BEFORE 0x08 (MV): a two-value entry carries both bits
```
Use `BinaryPrimitives.ReadUInt16LittleEndian` and `BitConverter`-free decoding (`BinaryPrimitives.ReadInt64LittleEndian`
etc.). For DateTime: keep the raw 8 bytes (`BitConverter.ToUInt64`); `DateTime.FromOADate` THROWS for NaN/infinity/out-of-range values and rounds to milliseconds, so it is not a decoder (see 3.1a). (Verified 466/466 vs expected.json to 1 ms for the ordinary values.)
GUID: `new Guid(span)` (little-endian layout, same as `uuid.UUID(bytes_le)`).

## 6. Reader-relevant vs ignorable

Reader-relevant: record header (2.1), fixed bitmap and offsets (2.2), variable table (2.3-2.4), TAGFLD array (2.5-2.6),
header byte (2.7), MV/TWO (2.8-2.9), LID body (2.10), default/missing rules (4.4), per-coltyp decode (3.1), text code page (4.7).

Ignorable for a read-only driver: fEncrypted handling unless the DB is encrypted (LV worker), write-side
(`recupd`, `tagfld` insert/delete/ConvertToMultiValues), reserved/derived template bookkeeping beyond fDerived,
CbRecordMost limits, fixed-column ordering bookkeeping (`FidFixedLastInitial`), TDB/FIELD flags.

## 7. Sample verification (verify\record_verify.py, all four sizes)

Command: `python -I N:\refs\esent\verify\record_verify.py` (exit 0, OVERALL OK). Walks the primary trees with
`btree_walk.py` (imported, not modified) and decodes every non-deleted leaf record. Results (identical on all four sizes):

| Table | Root pgno (4K / 8K / 16K / 32K) | Nodes | Matched rows | Missing / extra | Layout consistent |
|---|---|---|---|---|---|
| Simple | 31 / 31 / 31 / 31 | 486 | 486 / 486 | 0 / 0 | 486/486 |
| Wide | 47 / 47 / 47 / 47 | 50 | 50 / 50 | 0 / 0 | 50/50 |
| Empty | 68 / 63 / 63 / 63 | 0 | 0 | 0 / 0 | - |
| Big | 84 / 79 / 79 / 79 | 20000 | 20000 | 0 / 0 | 20000/20000 |

Per-column rows compared and mismatches (zero mismatches in every column on every size). Compared = non-NULL rows +
NULL rows where expected.json says NULL. "absent" = column not stored in the record (trailing NULL / no tag).

| Column (cid, coltyp) | Rows compared (all sizes) | Mismatch | Notes |
|---|---|---|---|
| Simple.Id (1, Long) | 486 | 0 | key column |
| Flag (2, Bit) | 486 | 0 | 44 NULL |
| Small (3, Short) | 486 | 0 | 37 NULL |
| Big (4, Currency) | 486 | 0 | 28 NULL |
| Dbl (5, Double) | 486 | 0 | 26 NULL |
| When (6, DateTime) | 486 | 0 | 20 NULL; within 1 ms |
| G (7, GUID) | 486 | 0 | 16 NULL |
| U8 (8, UByte) | 486 | 0 | 15 NULL |
| U32 (9, ULong) | 486 | 0 | 13 NULL |
| Def (10, Long) | 486 | 0 | stored in every record: 476 rows hold 42 (the default), 10 rows hold i*50 values; no absent value |
| Name (128, Text 1200) | 486 | 0 | 474 match (incl. zero-length values), 12 NULL |
| Ascii (129, Text 1252) | 486 | 0 | 11 NULL |
| Bin (130, Binary) | 486 | 0 | 10 absent (trailing NULL) |
| Note (256, LongText 1200) | 486 = 325 intrinsic + 64 separated + 97 NULL | 0 | intrinsic 6..12 chars; separated = LID64, expected 5001..5007 chars |
| Blob (257, LongBinary) | 486 = 183 intrinsic + 243 separated + 60 NULL | 0 | intrinsic 0..10 bytes; separated = LID64 for the 2000 and 70000 byte values |
| Opt (258, Long tagged) | 486 | 0 | 162 values; 324 absent (NULL) |
| Multi (259, LongText MV) | 973 instances (243 records) | 0 | single/MV/absent as expected; [] for 0 values |
| Zip (260, LongText compressed) | 486 = 41 NULL + 178 compressed + 267 separated | 0 | compressed = short values 20..200 chars (not decompressed); separated = LID64, 3000..100000 chars |
| ZipBin (261, LongBinary compressed) | 486 = 43 NULL + 177 compressed + 266 separated | 0 | same pattern as Zip |
| F00..F39 (1..40, Long) | 50 each | 0 | all match |
| T00..T29 (256..285, Long tagged) | 50 each | 0 | 12-13 present per column; absent = NULL |
| Big.Id (1, Long) | 20000 | 0 | |
| Big.Payload (2, Binary 200 fixed) | 20000 | 0 | exact bytes |

Note on Blob: the 243 separated values are the 2000-byte and 70000-byte values (expected hex length 4000 and 140000).
The 0-byte and 10-byte values are intrinsic. So the Blob classification is by the value size, not a page-size effect:
identical counts on 4K, 8K, 16K and 32K (the LV-separation threshold did not change with page size in these samples).

Format facts counted by the verifier (identical on the pages of the same class):

| Fact | 4K / 8K (small) | 16K / 32K (large) | Meaning |
|---|---|---|---|
| Tagged values with header byte present | 2067 | 2603 | small: only if ib 0x4000; large: always |
| Tagged values without header (small) / header byte = 0 (large) | 536 | 536 | plain Long values (Opt 162 + Wide T 374) |
| NULL via ib 0x2000 (small) or header 0x20 (large) | 0 | 0 | clean samples: none (absence only). Edge samples: 67 explicit NULLs per size (section 7b) |
| fDerived bit set | 0 | 0 | clean samples: no template tables. Edge samples: 50 per size (section 7b) |
| LID references: 8-byte / 4-byte | 840 / 0 | 840 / 0 | LID64 only |
| MULTIVALUES records / instances | 243 / 852 | same | Multi: 2-value and 5-value rows both MV |
| TWOVALUES records | 0 | 0 | clean samples: none (their two-value column is LongText; TWOVALUES is non-LV only). Edge: section 7b |
| Compressed single values | 355 | 355 | Zip + ZipBin short values; instance-0-compressed MV: 0 |
| Intrinsic LV-coltype single values | 629 | 629 | |
| Record header fidFixedLast (Simple/Wide/Big) | 10 / 40 / 2 | same | |
| Record header fidVarLast | 130 (476), 129 (10), 127 (Wide, Big) | same | |
| Largest record (Simple, clean samples) | 731 bytes | 732 bytes | all < 0x2000: the 0x2000/0x4000 ib bits never set in the clean samples (set in the edge samples, 7b) |

What was verified against the bytes: fixed column placement at the assumed offsets (the layout check holds on every
record, so the offsets from "columnid order from 4" are the stored ones for these tables), null bitmap bit order (1 =
NULL), variable offset table (0x8000 null, 0x7FFF end, start = previous end), tagged TAGFLD array and value spans,
header bits 0x01/0x02/0x04/0x08 (clean), 0x10 and 0x20 (edge, section 7b; 0x20 on large pages only), the small/large header-presence rule,
MV offset array with 0x7FFF/0x8000, LID width by body length, text decoding (UTF-16LE, cp1252), GUID byte order,
DateTime as OLE date, Currency as i64, Bit as byte.

## 7b. Edge-case samples (verify\record_verify.py, check_edge; edge_p4096, edge_p8192, edge_p16384, edge_p32768)

Command: the same script (`python -I N:\refs\esent\verify\record_verify.py`, OVERALL OK). Every table of each edge
sample is decoded: all live leaf nodes of the primary tree are parsed; fixed offsets are the catalog `ibRecordOffset`;
inherited template columns are merged in; each expected.json column is compared. "cmp" = compared cells (absent,
NULL and default cells included; separated and compressed cells are counted separately and not decoded further).

| Table (template) | Live rows | Matched / missing / extra | Cells compared (sum of columns) | Mismatch | Decode errors | Notes |
|---|---|---|---|---|---|---|
| Tagged (-) | 25 | 25 / 0 / 0 | 340 | 0 | 0 | MvLong/MvBin/MvText (TWOVALUES on 4K/8K, MULTIVALUES on 16K/32K), MvLB, MvLT multi-valued; ZLBin/ZLLT zero-length; 37 separated cells (MvLB 12 instances, MvLT 25 cells) not decoded (LV chunks not walked); MvLT has cmp 0 (no decoded cell) |
| Defaults (-) | 200 | 200 / 0 / 0 | 1800 | 0 | 0 | 166 defaults applied (NewFixDef 100, DTag 66); 268 explicit NULLs; 505 absent cells read NULL (NewFixNoDef 150, NewVar 175, NewTag 180) |
| DerivedA (Tmpl) | 50 | 50 / 0 / 0 | 275 | 0 | 0 | TKey, TVar, TTag inherited; AFix, AVar, ATag own; 25 TTag separated |
| DerivedB (Tmpl) | 50 | 50 / 0 / 0 | 275 | 0 | 0 | same layout as DerivedA; BFix, BVar, BTag own; 25 TTag separated |
| Deleted (-) | 999 | 999 / 0 / 0 | 1998 | 0 | 0 | leaves hold exactly the 999 live rows; 0 flag-deleted nodes on disk |
| Types (-) | 20 | 20 / 0 / 0 | 470 | 0 | 0 | every column of the table: coltypes 1-12 and 14-18 (13 unused); 90 NULL cells (5 per nullable column); separated cells: cLT 5, cLB 5 (not decoded); AutoInc, Ver, Esc match 20/20 |
| WideRec (-) | 30 | 30 / 0 / 0 | 4530 | 0 | 0 | 30 rows; the number of stored columns per row depends on page size (4K: 1194 stored cells, 8K: 2148, 16K: 3346, 32K: 4180; the rest absent = NULL/trailing) |

Per-size facts (edge counters, `K` in the verifier):

| Fact | 4K / 8K (small) | 16K / 32K (large) | Meaning |
|---|---|---|---|
| Explicit NULL tagged (DTag) | 67 (ib 0x2000) | 67 (header 0x20) | NULL override verified on both classes |
| fDerived entries | 50 | 50 | inherited TTag entries (DerivedA/B) |
| TWOVALUES records (header 0x18) | 15 | 0 | 16K/32K store the same two values as MULTIVALUES (65 MV records) |
| MULTIVALUES records | 50 | 65 | includes the 15 two-value rows on 16K/32K |
| Separated LID references (single / MV instance) | 69 / 28 | 69 / 28 | all LID64 |
| Plain tagged value (no header on small; header 0 on large) | 601 | 601 | same count on both classes |

Layout: all catalogs of the edge samples have contiguous fixed offsets (`catalogFixedContiguous=True`), and the
record layout check held on every live record of every table (layout_ok = all). Deleted-table leaves had no deleted flag.

Cells that were compared but not decoded (all are references, not values): separated cells = Tagged.MvLB 12, Tagged.MvLT
25, Types.cLT 5, Types.cLB 5, DerivedA.TTag 25, DerivedB.TTag 25 (97 cells per size; 69 single + 28 MV instances). Tagged.MvLT
therefore has no decoded cell at all. Absent-as-NULL cells (for example 3336 of the 4530 WideRec cells on 4K) are compared
as expected NULL, so they count as matches only where expected.json says NULL. Tmpl (the template) has no rows and is not
in expected.json, so it is not checked.

## 7c. BigTag and Del (bigtag_p16384, bigtag_p32768; verify\record_verify.py, check_edge)

Command: the same script; `check_edge(size, "bigtag_p<size>")` for both sizes (OVERALL OK). Samples are clean
(state clean, EFV 0x620). Both tables decode on both sizes:

| Table | Sizes | Live records / flagged nodes | Matched / missing / extra | Cells compared (absent in brackets) | Mismatch | Decode errors |
|---|---|---|---|---|---|---|
| BigTag (25 rows; Id, 150 B Binary 255, 20 M Binary 255 multi, 5 G Long) | 16K / 32K | 25 / 0 | 25 / 0 / 0 | 5135 (3552 / 2147) | 0 | 0 |
| Del (5000 nodes) | 16K / 32K | 2000 live / 3000 flagged | 2000 / 0 / 0 | 4000 | 0 | 0 |

Del check (both sizes, PASS): skipping the fNDDeleted nodes (flag 0x2) gives exactly the 2000 expected.json rows (the same
key set), and the 3000 flagged nodes have exactly the keys 1000..3999.

Maxima seen (verifier `note_max`):

| Quantity | 16K | 32K | Meaning |
|---|---|---|---|
| Largest TAGFLD ib value (mask 0x7FFF) | 16269 | 32656 | above 0x1FFF on both sizes: the large-page mask is exercised |
| Largest MULTIVALUES body (excluding header) | 9212 | 9212 | BigTag.M02, 40 instances, offsets below 0x7FFF |
| Largest record (bytes) | 16283 | 32670 | limit 16288 / 32672 (below) |

NULL encoding on large pages: the BigTag NULL cells (B and G columns with no default) are absent TAGFLD entries. No header
0x20 entry occurs in BigTag on either size. The source writes an explicit NULL entry only for a column with a default
(tagfld.cxx:1499-1519). The explicit form (header 0x20) is sample-verified only for Defaults.DTag (section 7b).

Why a 16K row holds about 3 KB of B data and a 32K row about 19 KB (from source and the samples):
- The stop is the record-size limit, not the page size directly. The insert check is
  `cbRec + cbGrow > REC::CbRecordMost(pfucb)` (tagfld.cxx:1126-1138, 1368-1378; the same check everywhere, section 3.4).
  CbRecordMost for a large page with key size K is CbNDNodeMost - cbKeyCount - cbKeyCount - K (rec.hxx:377), with
  CbNDNodeMost(16K) = 16296, CbNDNodeMost(32K) = 32680, cbKeyCount = sizeof(USHORT) = 2 (daeconst.hxx:220) and K = 4
  for the Id key: limits 16288 and 32672.
- Every row is filled to within 5 bytes (16K) or 2 bytes (32K) of that limit, and the next 200+ byte column is refused
  (build_notes: "last refused EsentRecordTooBigException").
- The M and G columns are the same on both sizes: their tagged data is about 13.6 KB per row (M02 alone is 9.2 KB).
  That leaves about 2.7 KB of room for B on 16K and about 19 KB on 32K. The build_notes figures (about 2.9 KB and 21 KB) are
  the sums of the generated B values. Columns with (i+j)%7 == 0 are never stored, so the stored B bytes are about 6/7 of
  the generated sum (measured largest stored B: 2592 bytes on 16K, 18681 on 32K).

Caveat: the earlier statement that the 16K rows fit "3 KB of tagged Binary" omits the M columns, which share the record.

Not verified here: a non-default explicit NULL on a large page (none in these samples); a second page-size limit other than
CbRecordMost; the LV path (no LV in BigTag).

## 8. Open questions and what was NOT verified

1. Large-page ib mask (0x7FFF): SAMPLE-verified by the bigtag samples (section 7c). Max TAGFLD ib 16269 on 16K and 32656
   on 32K, all decoded with mask 0x7FFF. (The earlier WideRec records had a largest tagged ib of 950; that is why the
   bigtag tables were needed.)
2. NULL tagged encoding (ib 0x2000 on small pages, header 0x20 on large pages): SAMPLE-verified for a LongText column
   with a default (Defaults.DTag, 67 explicit NULLs per size, section 7b). The source writes an explicit entry only for a
   column with a default (tagfld.cxx:1499-1519). The bigtag NULLs (B and G columns, no default) are absences: no 0x20
   entry was found in BigTag on 16K or 32K. The explicit-NULL form for a non-default column does not occur.
3. TWOVALUES (header 0x10): SAMPLE-verified on 4K and 8K (15 records: Long, Binary 100 bytes, Text 14/16 bytes). Not
   produced on 16K/32K; the page-class rule is in the source (section 2.8, tagfld.cxx:1419-1450). The 0x200-byte limit
   is not reached (largest body about 202 bytes); the LV rejection (SRC tagfld.hxx:450) is not exercised.
4. MULTIVALUES separated instances: SAMPLE-verified as LID references (MvLB 12 instances, MvLT 16 instances, all LID64).
   Compressed instance 0: not produced. The LV content behind the separated references was not walked.
5. LID32 (4-byte separated reference): SAMPLE-verified on efv7060_p8192 and efv8020_p8192 (840 single references, 4 bytes; see 2.10). Multi-valued LID32 instances were not counted separately.
6. Compression: classification only. Compressed bytes were handed off, not decompressed (the compression worker's job).
   The compressed payload = the body after the header byte (SRC tagfld.cxx:4421-4430; BIN-OK CreateTagfldIterator_ @ 0x180253B4C sets the body at ib+1).
7. Default values (fldext.cxx:340-372): SAMPLE-verified for a fixed column added after rows were written (NewFixDef) and a
   tagged column (DTag), and for explicit NULL overrides (section 4.4). NOT exercised: a default on an absent variable or
   binary column; a default on a derived column; a default on a multi-valued column.
8. Escrow, version and autoincrement columns: SAMPLE-verified (Types.AutoInc: 20 distinct values 1..20, all match;
   Types.Ver: 20 values, all 0, all match; Types.Esc: 20 values, 0 / 5 / -3, all match). Flags: ffieldVersion 0x0002,
   ffieldAutoincrement 0x0004, ffieldEscrowUpdate 0x0020 (SRC tdb.hxx:176-180). The table's autoincrement counter is not
   in the record; it is in the root's external header (btree.md 2.4, noderf 2). Escrow update semantics (concurrent
   pending deltas) are not visible in a clean-shutdown sample.
9. Template and derived tables: layout, inheritance and the (fid, fDerived) lookup are SAMPLE-verified on DerivedA and
   DerivedB (section 4.8). NOT verified: FESE97 derived rules, a derived column overriding a template column of the same
   name, and derived-table writes.
10. Fixed column sizes for IEEESingle, LongLong, UnsignedShort, UnsignedLongLong: SAMPLE-verified (Types, 15 non-NULL
    values each; section 3.1). UlCATColumnSize in the binary was located but its switch was not fully decoded.
11. Maximum record size: the binary constants are cbPage - 305 (small) and cbPage - 96 (large), the CHECK form, BIN-OK by
   value (section 3.4). The samples accept records up to 3781 / 7873 / 16240 / 32000 bytes and refuse the next size, which
   fits the K = 5 formula (section 3.4), not the 1000/2000 defaults. The bigtag samples (primary key Id, 4 bytes, stored KeyMost 5) reach
   16283 / 32670 bytes against limits 16287 / 32671 (section 7c). The limit for tables whose KeyMost is absent (255) or
   differs is SOURCE-ONLY.
12. Primary-key normalization: the leaf KEY is normalized (sign flips, etc.). This worker did NOT decode it and does
    not claim a formula. Column values must come from the record; SAMPLE confirms the record's own Id matches expected.json.
13. Not covered: record write paths, LV chunk contents (longvalue worker), compression algorithm (compression worker),
    catalog-derived ibRecordOffset (catalog worker), large-page checksum, and fixed-column reordering after ALTER.
14. Flag-deleted nodes (fNDDeleted, flag 0x2): SAMPLE-verified by the bigtag Del table (section 7c): 3000 flagged nodes with
    keys 1000..3999 sit in the leaves of a clean database; skipping them gives exactly the 2000 expected rows. Every one of
    the 3000 flagged nodes also has fNDVersion set, and so do all 2000 live nodes (checked with btree_walk, 16K and 32K).
    So fNDVersion cannot be used to tell deleted from live. Rule: skip any node with fNDDeleted, ignore fNDVersion
    (btree.md 4.5). The edge Deleted table had no flagged nodes.
15. Fixed columns at non-contiguous offsets: NOT observed (every catalog in the edge samples is contiguous). The parser
    uses the catalog offsets, so it would read a gap correctly, but this is not sample-verified.
16. Explicit NULL on a LongBinary column: NOT observed (the LongText NULL override is; see item 2).
17. catalog_dump.py main() stops with StopIteration on the edge samples (derived index segments refer to template
    columns that are absent from the derived table's own column list). record_verify.py calls its bootstrap() directly.
18. Padding of short fixed Text/Binary values: NOT observed (every Types value fills cbMax). A reader must still handle a
    shorter stored value; its padding rule is not established.
19. Tmpl (template table): no rows, not in expected.json, not checked.
20. Resolved: large-page tagged offsets above 0x1FFF (item 1) are now sample-verified (section 7c).

## 9. Functions analysed

| Address / file | Name | Role |
|---|---|---|
| inc/rec.hxx:284-597 | REC, RECHDR, CFixedColumns, PbFixedNullBitMap, PibVarOffsets, PbVarData | record header and areas (SRC) |
| inc/rec.hxx:1503-1593 | ErrRECIFixedColumnInRecord / ErrRECIVarColumnInRecord | null and presence (SRC) |
| inc/rec.hxx:1609-1667 | ErrRECIRetrieve*DefaultValue | default record retrieval (SRC) |
| ese/fldext.cxx:340-372 | fixed retrieve: fid > fidFixedLast -> default or NULL | missing-column rule (SRC) |
| inc/tagfld.hxx:4-53, 58-63 | TAGFLD_HEADER bits, FNeedExtendedInfo | header format (SRC) |
| inc/tagfld.hxx:150-258 | TAGFLD, fExtendedInfo, maskIb, InitStaticMembersWithPageSize | tag entry and page-size masks (SRC) |
| inc/tagfld.hxx:397-461 | TWOVALUES | two-value layout (SRC) |
| inc/tagfld.hxx:487-700 | MULTIVALUES | multi-value layout and flags (SRC) |
| inc/tagfld.hxx:706-1204 | TAGFIELDS, Ptagfld, PbData, CbData, FNull, Pheader | tagged array and null (SRC) |
| ese/tagfld.cxx:4352-4432 | TAGFIELDS_ITERATOR: header skip and decode dispatch | value start after header (SRC) |
| ese/cat.cxx:8722-8791 | UlCATColumnSize | fixed sizes per coltyp (SRC) |
| ese/cat.cxx:5326-5410, 6329-6351 | MSO / user table ibRecordOffset assignment | fixed offsets (SRC) |
| ese/fileopen.cxx:191-199, inc/tdb.hxx:588 | m_fLid64 from JET_efvLid64 | LID width (SRC) |
| inc/rec.hxx:112-180, 431-447, 934-941 | LID32/LID64, FValidLidRef, LidOfSeparatedLV | LID format (SRC) |
| 0x180095714 | TAGFLD_HEADER::TAGFLD_HEADER | header bits (BIN-OK) |
| 0x180093780 | TAGFLD::FExtendedInfo | fExtendedInfo test (BIN-OK) |
| 0x1800E7FE0 | TAGFLD::FNull | small ib 0x2000 / large header 0x20 (BIN-OK) |
| 0x18016AC5C | TAGFLD::SetFNull | (not decompiled; not needed) |
| 0x180255648 | TAGFIELDS::FIsValidTagfields | first TAGFLD ib rule (BIN-OK) |
| 0x180255780 | TAGFIELDS::FIsValidTwoValues | TWOVALUES layout and 0x200 limit (BIN-OK) |
| 0x18011AAEC | MULTIVALUES::ErrRetrieveInstance | MV offset mask 0x7FFF, separated 0x8000 (BIN-OK) |
| 0x180123254 | MULTIVALUES::CbData | MV instance length (BIN-OK) |
| 0x18011B58C | ErrRECIFixedColumnInRecord | fixed null bit formula (BIN-OK) |
| 0x180094620 | REC::IbVarOffsetStart | var start, mask 0x7FFF, fid 128 = 0 (BIN-OK) |
| 0x18005AEE0 | ErrRECIRetrieveVarColumn | var offsets and lengths (BIN-OK) |
| 0x180132810 | ErrRECIVarColumnInRecord | var NULL bit 0x8000 (BIN-OK) |
| 0x180139B88 | InitVariablesWithPageSize | TAGFLD maskIb / fExtendedInfo by page size (BIN-OK) |
| 0x180253B4C | TAGFIELDS_ITERATOR::CreateTagfldIterator_ | header at ib, body at ib+1, flag tests 0x10/0x08/0x04/0x02/0x40 (BIN-OK) |
| 0x18005B320 | ErrRECIRetrieveTaggedColumn | tagged retrieve (located, not decompiled) |
| 0x180055A90 | ErrRECIRetrieveFixedColumn | fixed retrieve (located, not decompiled) |
| 0x1800B3F74 | UlCATColumnSize | fixed sizes (located; switch not fully decoded) |
| verify\record_verify.py | record decoder and comparison | sample verification (this worker) |

## 10. Verification status

Labels: SAMPLE-VERIFIED (sets named; record_verify.py or reader counters), BINARY-CHECKED (BIN-OK address cited), SOURCE-ONLY, UNKNOWN. Full list of unverified items: `findings\UNVERIFIED.md`.

| Feature | Status | Sample sets / basis |
|---|---|---|
| Record header, fixed area, null bitmap, var offset table (2.1-2.4) | SAMPLE-VERIFIED (4K-32K) | p4096..p32768, edge_*, bigtag_* |
| Fixed column sizes by coltyp (3.1) | SAMPLE-VERIFIED for all types used; BIN-CHECKED for size switch fragments | Types (edge_*) covers IEEESingle, LongLong, UnsignedShort, UnsignedLongLong, GUID, Binary fixed |
| Fixed text padding (short values in cbMax) | UNKNOWN (every sample value fills cbMax) | UNVERIFIED.md |
| TAGFLD ib masks 0x1FFF / 0x7FFF (2.6) | SAMPLE-VERIFIED (small: edge_4K/8K; large: bigtag_16K/32K, max ib 16269 / 32656) | bigtag_* |
| TAGFLD_HEADER bits 0x01 0x02 0x04 0x08 0x20 (2.7) | SAMPLE-VERIFIED (0x40 encrypted: UNVERIFIED) | edge_*, p*, bigtag_* |
| TWOVALUES 0x10 (2.8), test order 0x10 before 0x08 | SAMPLE-VERIFIED on 4K/8K (15 records); page-class rule SOURCE-ONLY (tagfld.cxx) | edge_p4096, edge_p8192 |
| MULTIVALUES (2.9, 4.6), separated instances | SAMPLE-VERIFIED (incl. 9212-byte body, 40 instances) | p*, edge_*, bigtag_* |
| Compressed MV instance 0 | UNVERIFIED | none |
| Separated LID64 reference (2.10) | SAMPLE-VERIFIED (840 + edge references); LID64 constant SOURCE (rec.hxx:111-114) | all |
| Separated LID32 reference (2.10) | SAMPLE-VERIFIED (efv7060_p8192, efv8020_p8192: 840 single refs, 4 bytes); multi-valued LID32 instances not counted | efv* |
| Intrinsic LongText/LongBinary (2.11), zero-length value | SAMPLE-VERIFIED | edge_* |
| Explicit NULL 0x2000 / 0x20 (2.7, 4.4) | SAMPLE-VERIFIED for default-bearing columns; explicit NULL for non-default column: SOURCE-ONLY (writer omits) | edge_*, Defaults table |
| Default value from catalog (4.4) | SAMPLE-VERIFIED for fixed and tagged; UNVERIFIED for variable and binary and multi-valued | edge_* |
| Absent column without default = NULL | SAMPLE-VERIFIED | edge_* |
| Template / derived inheritance and (fid, fDerived) match (4.5, 4.8) | SAMPLE-VERIFIED (DerivedA/B); ESE97 template rule SOURCE-ONLY | edge_* |
| Maximum record size (3.4) | SAMPLE-CONSISTENT (K = 5 stored KeyMost); absent-KeyMost case SOURCE-ONLY | edge_*, bigtag_* |
| Fixed columns at non-contiguous offsets | UNKNOWN (not observed) | UNVERIFIED.md |
| Explicit NULL on LongBinary | UNKNOWN (not observed) | UNVERIFIED.md |
| Callback default (ffieldUserDefinedDefault) | UNKNOWN (catalog.md 2.4) | none |
| Encrypted tagged value (header 0x40) | UNKNOWN (not produced) | none |

Open questions remaining in this document: items 4, 5, 6, 13, 15, 16, 18 of section 8 (see UNVERIFIED.md).
