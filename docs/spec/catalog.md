# ESE catalog (MSysObjects / MSysObjectsShadow): bootstrap from a bare file

Binary: esent.dll 10.0.26100 (IDA; DB format 1568.300.620). Source: ref/ese-src (2022, DB 1568.290.600).
Evidence tags: `SRC file:line` = public source; `BIN-OK` = confirmed in the binary (function @ address);
`SAMPLE` = verified by `verify\catalog_dump.py` on real bytes (4 clean samples); `UNKNOWN` = not established.
Builds on `findings\page.md` (pages, tags, node flags) and `findings\btree.md` (tree walk, leaf chain).
Record layout: `findings\record.md` did not exist when this was written; the record decoding below was
implemented from `src\inc\rec.hxx`, `src\inc\tagfld.hxx` and checked on the samples. Re-check against record.md
when it appears.

> **Corrections (2026-12-07, Phase-1 gap pass):** (1) 2.1 fidVarLast: none is 127 (0x7F) as written by the engine (rec.hxx:457); "0" removed. (2) 2.3/2.5 KeyMost and LVChunkMax: writer and reader rules cited; KeyMost = 5 origin traced (section 3, open question 1). (3) 4.2 step 2: one deleted-node rule (skip fNDDeleted, ignore fNDVersion; btree.md 4.5). (4) 4.7: derived-table column inheritance and the (fid, fDerived) rule moved into the main section (SAMPLE: DerivedA columnids 0x80000001/0x80000080/0x80000100). (5) Section 13 (verification status) and section 12 items 9-12 added.
>
> **Corrections (2026-12-07, review fix pass):** (1) 4.5: a table may have NO primary index (the "exactly one" check was wrong); new 4.7b describes sequential tables and DBK keys (ENGINE-VERIFIED review_nopk_p4096). (2) New 4.7a: JetDeleteColumn leaves the catalog row as a stub (coltyp 0, name JetStub_<objid>_<fid>); stubs are skipped as columns, stale record data tolerated (ENGINE-VERIFIED review_delcols_*). (3) 4.7: the ESE97 derived-table rule is stated from the source (FESE97DerivedTable); the reader fails closed for such tables. Verification table updated below.

## 1. Summary

- The catalog is two B-trees with fixed root pages: MSysObjects (root pgno 4, objid 2) and its shadow
  MSysObjectsShadow (root pgno 24, objid 3). Every table, column, index, long-value tree and callback of the
  database is one record in MSysObjects. The records of one table share `ObjidTable` (the table objid).
- Every record has the same shape: 4-byte record header, fixed columns at hard-coded offsets, a null bitmap for
  the fixed part, variable columns (fid 128..137), and tagged columns (fid 256..261). The column list is
  hard-coded (29 columns) and identical in the source and in the 9620 binary.
- The reader bootstrap is: walk the leaf chain of pgno 4 (any leaf), decode each record with the fixed layout
  of section 2.1, then group by `ObjidTable` and `Type` (1 table, 2 column, 3 index, 4 LV, 5 callback). Every
  table then has its columns (fid order), indexes (with KeyFldIDs), and LV tree root.
- Column/index attributes are stored in the engine's own flag bit sets (FIELD flags, IDB flags, JET_bitObject*).
  Section 3 gives the mapping to the JET grbit values a driver usually reports.
- Verified on the four clean samples (4K/8K/16K/32K): 180 records in MSysObjects, identical (key,data) set in
  the shadow tree; 8 tables (MSysObjects, MSysObjectsShadow, MSysObjids, MSysLocales, Simple, Wide, Empty, Big),
  1 LV tree (Simple, objid 14), 12 indexes. Per-attribute comparison with expected.json: 0 mismatches in 93
  columns and 6 indexes (section 9).
- The catalog is in a 'system' state the reader can trust: MSysObjects must be read after the database header
  check (`findings\dbheader.md`); the shadow is equal on all clean samples and is the fallback (section 8).

## 2. Structures

### 2.1 MSysObjects record header and fixed columns

Record = node data (leaf data of the catalog tree, `btree.md` 2.1). Layout (SRC `inc/rec.hxx:296-303` RECHDR,
`ese/cat.cxx:5321-5422` ErrCATIInitCatalogTDB, `ese/rec.cxx:8` ibRECStartFixedColumns = cbRecordMin = 4):

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x00 | 1 | u8 | fidFixedLastInRec | highest fixed fid stored in this record (1..13); fixed fids above it are absent (NULL) | SRC rec.hxx:298; SAMPLE (record 0: 8, index records: 10, 13) |
| 0x01 | 1 | u8 | fidVarLastInRec | highest var fid stored (128..137 in MSysObjects; 0x7F = 127 = none, written by the engine, rec.hxx:457; daedef.hxx:219). A reader treats any value < 128 as "no variable columns" | SRC rec.hxx:299, 457, 464; daedef.hxx:219; SAMPLE (0x80 = Name only; 0x84 = to KeyFldIDs; 0x7F for no variable columns) |
| 0x02 | 2 | u16 LE | ibEndOfFixedData | end of fixed area incl. the fixed null bitmap; = start of the var offset array | SRC rec.hxx:300, 543-546; SAMPLE (32, 35, 39, 53) |

Fixed area: user data at the offsets below (for the catalog itself only; for user tables use the stored RecordOffset); then the fixed null bitmap of `ceil(fidFixedLast/8)` bytes ending
at ibEndOfFixedData (bit `fid-1`, LSB first, 1 = NULL). Offsets come from `ErrCATIInitCatalogTDB` (packing each
fixed column's `cbMaxLen` from offset 4 in fid order). The catalog's own offsets are therefore:

| Offset | Size | Type (JET coltyp) | Name | fid | Meaning (see 2.2) | Evidence |
|---|---|---|---|---|---|---|
| 0x04 | 4 | Long (4) | ObjidTable | 1 | owning table objid (table = its own objid) | SRC cat.hxx:90; cat.cxx:2486; BIN-OK entry 1 of rgcdescMSO; SAMPLE |
| 0x08 | 2 | Short (3) | Type | 2 | sysobj: 1 table, 2 column, 3 index, 4 LV, 5 callback | SRC cat.hxx:53-61 (SYSOBJ); SAMPLE |
| 0x0A | 4 | Long (4) | Id | 3 | tables/indexes/LV: objid; columns: columnid; callback: 5 | SRC cat.cxx:2466, 2643, 2735 |
| 0x0E | 4 | Long (4) | ColtypOrPgnoFDP | 4 | column: coltyp; table/index/LV: pgnoFDP (overloaded) | SRC cat.hxx:57-58; SAMPLE (Simple pgnoFDP 31 at 4K) |
| 0x12 | 4 | Long (4) | SpaceUsage | 5 | column: cbMaxLen; table/index/LV: density (% , e.g. 80, 100) | SRC cat.hxx:59; cat.cxx:2658; SAMPLE (MSysObjects 80) |
| 0x16 | 4 | Long (4) | Flags | 6 | column: FIELD flags (2.4); index: LE_IDXFLAG (2.5); table: JET_bitObject* (2.3) | SRC cat.hxx:60; cat.cxx:2661, 2768, 2501 |
| 0x1A | 4 | Long (4) | PagesOrLocale | 7 | table/LV: initial pages; column: code page (1252, 1200, 0); index: 0 (LCID, unused) | SRC cat.hxx:61-62; cat.cxx:2664, 2777 |
| 0x1E | 1 | Bit (1) | RootFlag | 8 | 0xFF for tables (TRUE); NULL otherwise | SRC cat.cxx:2506; SAMPLE (0xFF on all tables) |
| 0x1F | 2 | Short (3) | RecordOffset | 9 | column: ibRecordOffset of a fixed column (absolute offset in user records); NULL for var/tagged. For the catalog's own columns (MSysObjects, Shadow) the stored value is the placeholder 4 for every fixed column; the real offsets are the packing above (cat.cxx:2061 comment) | SRC cat.cxx:2679; SAMPLE (Simple: Id 4, Flag 8, Small 9, Big 11, Dbl 19, When 27, G 35, U8 51, U32 52, Def 56) |
| 0x21 | 4 | Long (4) | LCMapFlags | 10 | index: DwLCMapFlags (LCMAP flags for Unicode indexes); SAMPLE 0x30401 on Simple's primary index | SRC cat.cxx:2785 |
| 0x25 | 2 | UnsignedShort (17) | KeyMost | 11 | index: cbKeyMost, written only if != 255 (JET_cbKeyMost_OLD) | SRC cat.cxx:2891-2895; SAMPLE: value 5 on the user primary indexes with a fixed Long key (Simple, Wide, Big, Empty, Tagged, Types, Defaults, Deleted, DerivedA/B, BigTag, Del); absent on the template Tmpl, on non-primary indexes and on system tables. Origin in section 3 |
| 0x27 | 4 | Long (4) | LVChunkMax | 12 | table: LV chunk size; written only if non-zero. Present (4 bytes) = use it; absent = JET_paramLVChunkSizeMost (see longvalue.md 4.2) | SRC cat.cxx:2564-2576 (writer), 8449-8465 and 8535 (reader); SAMPLE: absent in all 42 table records of five sets checked 2026-12-07 (p4096, bigtag_p16384, efvold_p4096, edge_p8192, efv7060_p8192) |
| 0x2B | 8 | DateTime (8) | PgnoFDPLastSetTime | 13 | FILETIME of last FDP move; written only with JET_paramFlight_EnablePgnoFDPLastSetTime and efv RBSNonRevertableTableDeletes | SRC cat.cxx:2564-2585 (tables), 2974-2990; SAMPLE present on 6 table records |
| 0x33 | - | - | (end of user fixed data) | - | ibEndFixedColumns = 51 (0x33); with a full record the bitmap is 2 bytes (fidFixedLast 13) | SRC cat.cxx:5409 (ibRec) |

### 2.2 Variable and tagged catalog columns

Var offsets: `fidVarLast - 127` u16 entries starting at ibEndOfFixedData. Entry j = end of var column (128+j),
relative to the start of the var data; bit 0x8000 = NULL; the start of column j is the end of column j-1 (0 for
j = 0). Var data starts right after the offset array. Tagged data starts at var data + end of last var column.
(SRC rec.hxx:543-600; rec.hxx:21-44 for the 0x8000 null bit; SAMPLE: record 0 Name = offset 0x0B, `MSysObjects`.)

| fid | Name | coltyp | cbMax (catalog) | Meaning | Evidence |
|---|---|---|---|---|---|
| 128 | Name | Text (10) | 255 | table/column/index/LV name (ASCII, cp 1252, no NUL; see 4.6) | SRC cat.hxx:108; cat.cxx:2600-2606; SAMPLE |
| 129 | Stats | Binary (9) | 255 | unused (never written; SAMPLE NULL on all 720 MSysObjects records) | SRC cat.hxx:109; cat.cxx:2504 |
| 130 | TemplateTable | Text (10) | 255 | table: template table name (derived tables); column/callback: callback name | SRC cat.hxx:110-111; cat.cxx:2511, 2572, 3018 |
| 131 | DefaultValue | Binary (9) | 255 | column default value bytes (or NULL); used when the column is absent in a record | SRC cat.cxx:2670; SAMPLE (Simple.Def = 2a 00 00 00) |
| 132 | KeyFldIDs | Binary (9) | 255 | index key segments, LE_IDXSEG[] (2.5) | SRC cat.cxx:2816; SAMPLE |
| 133 | VarSegMac | Binary (9) | 255 | index VarSegMac (u16), written only if != KeyMost | SRC cat.cxx:2849 |
| 134 | ConditionalColumns | Binary (9) | 255 | conditional index columns (LE_IDXSEG[]) | SRC cat.cxx:2843 |
| 135 | TupleLimits | Binary (9) | 255 | LE_TUPLELIMITS = 5 x u32 LE (20 bytes: chLengthMin, chLengthMax, chToIndexMax, cchIncrement, ichStart); V1 = 3 x u32 (12 bytes). Present only for tuple indexes; its presence is the on-disk tuples marker | SRC inc/idb.hxx:119-134; cat.cxx:2858-2872 (write), 7517-7543 (read V1 or current) |
| 136 | Version | Binary (9) | 255 | index sort version (u64 LE), only when the index is localised | SRC cat.cxx:2880-2883; SAMPLE 1694356008731906 on ixName |
| 137 | SortID | Binary (9) | 255 | SORTID for the locale (16 bytes, opaque) | SRC cat.cxx:2885; SAMPLE 16 bytes on ixName |
| 256 | CallbackData | LongBinary (11) | 0 | callback user data (column or table callback) | SRC cat.hxx:122; cat.cxx:2634 |
| 257 | CallbackDependencies | LongBinary (11) | 0 | callback dependency list | SRC cat.hxx:123 |
| 258 | SeparateLV | LongBinary (11) | 0 | table: LV separation threshold (u32 in a LongBinary) | SRC cat.cxx:2551-2556 |
| 259 | SpaceHints | LongBinary (11) | 0 | table/index: marshalled JET_SPACEHINTS (version byte 1 + fields) | SRC cat.hxx:286 (bCATExtendedSpaceHintsVersion), cat.cxx:1191 (ErrCATIMarshallExtendedSpaceHints) |
| 260 | SpaceDeferredLVHints | LongBinary (11) | 0 | table: deferred LV space hints (same marshalling) | SRC cat.cxx:1774 |
| 261 | LocaleName | LongBinary (11) | 0 | index locale name, UTF-16LE, no NUL (e.g. `en-US` = 10 bytes) | SRC cat.cxx:2775-2776; SAMPLE 'en-US' |

Tagged layout (SRC inc/tagfld.hxx:150-260, 1056-1098; SAMPLE on 4K and 16K/32K):
- TAGFLD array at the start of the tagged area, 4 bytes per entry: `u16 fid` (256..261), `u16 ib`.
  ib = offset of that value from the start of the TAGFLD array. Count = ib(entry 0) / 4.
  Value i = bytes [ib_i, ib_{i+1}) (last one: to the end of the record).
- ib masks: small page (<= 8K): ib = word & 0x1FFF, bit 0x4000 = "extended info" (a TAGFLD_HEADER byte precedes the
  value only when this bit is set); large page (>= 16K): ib = word & 0x7FFF and the header byte is always present.
  Bit 0x8000 = fDerived (template column of a derived table; never set on catalog records).
- TAGFLD_HEADER byte: 0x01 fLongValue, 0x02 fCompressed, 0x04 fSeparated (value is an LV key, not inline),
  0x08 fMultiValues, 0x10 fTwoValues, 0x20 fNull, 0x40 fEncrypted (tagfld.hxx:46-67). None of 0x04/0x08/0x10 is
  seen in the samples; catalog values are inline.

### 2.3 Table record (Type 1)

Id = objidTable; Name = table name; ColtypOrPgnoFDP = pgnoFDP; Flags = JET_bitObject* (2.3a); PagesOrLocale =
initial pages; SpaceUsage = density; RootFlag = 0xFF; TemplateTable = template name (derived only); LVChunkMax,
SeparateLV, SpaceHints, SpaceDeferredLVHints, PgnoFDPLastSetTime as in 2.1-2.2 (when present).
Written by `ErrCATAddTable` (SRC cat.cxx:2458-2610); flags are the grbit passed from fcreate.cxx:2800-2860.

2.3a Table Flags (SRC published/inc/jethdr.w:1002-1010, BIN-OK not checked):

| Value | Name | Meaning |
|---|---|---|
| 0x80000000 | JET_bitObjectSystem | system object (internal) |
| 0x40000000 | JET_bitObjectTableFixedDDL | DDL is fixed |
| 0x20000000 | JET_bitObjectTableTemplate | template table (DDL inheritable; implies FixedDDL) |
| 0x10000000 | JET_bitObjectTableDerived | derived from a template (TemplateTable set) |
| 0x08000000 | JET_bitObjectSystemDynamic | dynamic system table (with System) |
| 0x04000000 | JET_bitObjectTableNoFixedVarColumnsInDerivedTables | used with Template |

SAMPLE: MSysObjects 0xC0000000, MSysObjids 0xC8000000, MSysLocales 0x88000000, user tables 0x00000000.

### 2.4 Column record (Type 2)

| Catalog field | Meaning | Evidence |
|---|---|---|
| Id | columnid as stored: fixed fid 1..127 / var 128..255 / tagged 256.. . The stored Id never carries the 0x80000000 template bit; that bit appears only in index segments (IDXSEG bit 0x80, 2.5) | SRC cat.cxx:2649 (iMSO_Id = columnid), daedef.hxx:212-225 |
| ColtypOrPgnoFDP | JET_coltyp (1 Bit ... 19) | SRC cat.cxx:2655 |
| SpaceUsage | cbMaxLen (fixed: size; var/tagged: max length; 0 = max 255 or LV) | SRC cat.cxx:2658; UlCATColumnSize cat.cxx:8722 |
| Flags | FIELD flags, `ffield & 0xFFFF` (2.4a) | SRC cat.cxx:2600, tdb.hxx:175-196 |
| PagesOrLocale | code page (1252 for ASCII, 1200 Unicode, 0 binary) | SRC cat.cxx:2664 |
| RecordOffset | ibRecordOffset for fixed columns only | SRC cat.cxx:2679 |
| DefaultValue | default value bytes (NULL if none) | SRC cat.cxx:2670 |
| TemplateTable | callback name (user-defined default); written by the column/callback path (exact line not re-located, UNKNOWN) | SRC cat.cxx 2610-2698 (column), 2511 (table template name) |
| CallbackData | user data for the callback | SRC cat.cxx:2634 |

2.4a FIELD flags persisted in Column.Flags (SRC inc/tdb.hxx:175-196; stored as-is, `ffieldPersistedMask = 0xFFFF`):

| Value | Name | Meaning | JET_bitColumn* equivalent |
|---|---|---|---|
| 0x0001 | ffieldNotNull | NULL not allowed | JET_bitColumnNotNULL 0x4 |
| 0x0002 | ffieldVersion | version column | JET_bitColumnVersion 0x8 |
| 0x0004 | ffieldAutoincrement | autoincrement | JET_bitColumnAutoincrement 0x10 |
| 0x0008 | ffieldMultivalued | multi-valued | JET_bitColumnMultiValued 0x400 |
| 0x0010 | ffieldDefault | has ISAM default value | (no JET bit; internal) |
| 0x0020 | ffieldEscrowUpdate | escrow-updated | JET_bitColumnEscrowUpdate 0x800 |
| 0x0040 | ffieldFinalize | finalizable (deprecated) | JET_bitColumnFinalize 0x4000 |
| 0x0080 | ffieldUserDefinedDefault | default from callback | JET_bitColumnUserDefinedDefault 0x8000 |
| 0x0100 | ffieldTemplateColumnESE98 | template column (ESE98+) | (internal) |
| 0x0200 | ffieldDeleteOnZero | delete record at zero | JET_bitColumnDeleteOnZero 0x20000 |
| 0x0800 | ffieldPrimaryIndexPlaceholder | no longer in primary index | (internal) |
| 0x1000 | ffieldCompressed | compressed data | JET_bitColumnCompressed 0x80000 |
| 0x2000 | ffieldEncrypted | encrypted data | JET_bitColumnEncrypted 0x100000 |

Fixed/Tagged is not stored in Flags; it follows from the columnid (JET_bitColumnFixed 0x1, JET_bitColumnTagged 0x2).
The JET grbit of a column is therefore: (fixed ? 0x1 : tagged ? 0x2 : 0) | the table above (section 3).

### 2.5 Index record (Type 3)

| Catalog field | Meaning | Evidence |
|---|---|---|
| Id | objid of the index. For the primary index it equals the table objid | SRC cat.cxx:2713; SAMPLE (primary objid = table objid) |
| ColtypOrPgnoFDP | pgnoFDP of the index tree (primary index: the table's pgnoFDP) | SRC cat.cxx:2725; SAMPLE |
| SpaceUsage | density | SRC cat.cxx:2971 |
| Flags | LE_IDXFLAG: `u16 fidb` (IDB flags, 3.2) then `u16 fIDXFlags` (3.3). Both LE. Total 4 bytes | SRC cat.cxx:2760-2763; idb.hxx:81-86; BIN-OK ErrCATIInitIDB @ 0x18002AA90 reads the Flags record |
| PagesOrLocale | 0 (lcidZero, unused) | SRC cat.cxx:2781 |
| LCMapFlags | DwLCMapFlags | SRC cat.cxx:2785 |
| KeyMost | cbKeyMost, only if != 255 | SRC cat.cxx:2892 |
| LocaleName | locale name (UTF-16LE), set for every index written by ErrCATAddTableIndex | SRC cat.cxx:2775 |
| KeyFldIDs | key segments, 2.5a | SRC cat.cxx:2816 |
| ConditionalColumns | conditional columns (same format) | SRC cat.cxx:2843 |
| VarSegMac / TupleLimits / Version / SortID | see 2.2 | SRC cat.cxx:2849-2886 |

2.5a IDXSEG (LE_IDXSEG, 4 bytes per segment when fIDXExtendedColumns is set, which it always is in the catalog):

| Offset | Size | Name | Meaning | Evidence |
|---|---|---|---|---|
| 0 | 1 | bFlags | 0x80 fIDXSEGTemplateColumn (column is in the template table); 0x40 fIDXSEGDescending; 0x20 fIDXSEGMustBeNull | SRC daedef.hxx:710-712, 795-806 |
| 1 | 1 | bReserved | 0 | SRC daedef.hxx:800 |
| 2 | 2 | fid (u16 LE) | FID; columnid = fid, plus 0x80000000 when bit 0x80 is set | SRC daedef.hxx:800-803, 830-840 |

Old form (fIDXExtendedColumns clear, old catalogs): one 2-byte FID per segment, no flags (ascending). BIN-OK
ErrCATIInitIDB @ 0x18002AA90: `if (fIDX & 1) count = len >> 2, ErrIDBSetIdxSeg; else count = len >> 1,
ErrIDBSetIdxSegFromOldFormat`. Sample key `+3,-4` (ixSmallBig) = (flags 0x00, fid 3), (flags 0x40, fid 4).

2.5b IDB flags (fidb, persisted, SRC inc/idb.hxx:7-33; BIN-OK bit tests in ErrCATIInitIDB):

| Value | Name | Meaning |
|---|---|---|
| 0x0001 | fidbUnique | duplicate keys not allowed |
| 0x0002 | fidbAllowAllNulls | index entries for all-NULL keys |
| 0x0004 | fidbAllowFirstNull | first segment may be NULL |
| 0x0008 | fidbAllowSomeNulls | some segments may be NULL |
| 0x0010 | fidbNoNullSeg | no NULL segment allowed (JET_bitIndexDisallowNull) |
| 0x0020 | fidbPrimary | primary index |
| 0x0040 | fidbLocaleSet | locale set (JET_bitIndexUnicode) |
| 0x0080 | fidbMultivalued | has a multi-valued segment |
| 0x0100 | fidbTemplateIndex | index of a template table |
| 0x0200 | fidbDerivedIndex | index derived from a template (persisted, not used in memory) |
| 0x0400 | fidbLocalizedText | has a localised (text) segment; Version/SortID present |
| 0x0800 | fidbSortNullsHigh | NULLs sort high (persisted; SRC idb.hxx:21). fidbTuples is also 0x0800 but lives in the NON-persisted block (idb.hxx:40, 537-539): it is never stored in fidb. Tuples are recorded by TupleLimits presence (2.2) |
| 0x2000 | fidbCrossProduct | cross product of multi-valued columns |
| 0x4000 | fidbDisallowTruncation | fail instead of truncating keys |
| 0x8000 | fidbNestedTable | nested-table multi-valued index |

2.5c fIDXFlags (SRC idb.hxx:68-76): 0x0001 fIDXExtendedColumns (4-byte IDXSEG form, always set on catalogs),
0x0002 fIDXDotNetGuid, 0x0004 fIDXDeferredPopulate, 0x0008 fIDXOptionallyUnique.

### 2.6 Long-value record (Type 4)

Written by `ErrCATIAddTableLV` (SRC cat.cxx:2933-3000). Id = LV tree objid; Name = `LV` (2 bytes); ObjidTable =
owning table objid; ColtypOrPgnoFDP = pgnoFDP of the LV tree; SpaceUsage = density (ulFILEDensityMost = 100);
Flags = 0; PagesOrLocale = cpgLVTree (SAMPLE: 1). Each table with a LV has exactly one such record.
SAMPLE: Simple (objid 8) -> LV objid 14, pgnoFDP 34, density 100, pages 1. The LV tree itself is the other
worker's area (`findings\lv*` if present).

### 2.7 Callback record (Type 5)

Written by `ErrCATAddTableCallback` (SRC cat.cxx:3003-3052). Id = 5 (sysobjCallback), Name = `CB`, Flags = the
JET_cbtyp, TemplateTable = callback DLL/function name. Not present in the samples (UNKNOWN layout beyond source).

### 2.8 Catalog tree indexes (IDESC, SRC `ese/_cat.cxx:150-180`)

| Index name | objid | pgnoFDP | Key (segments) | Flags | Evidence |
|---|---|---|---|---|---|
| Id (primary) | 2 | 4 | +ObjidTable +Type +Id | Primary, DisallowNull (fidb 0x31, grbit 0x7) | SRC _cat.cxx:170-175; SAMPLE (IDX Id: key +1,+2,+3) |
| Name | 4 | 7 | +ObjidTable +Type +Name | Unique, DisallowNull (fidb 0x11, grbit 0x5) | SRC _cat.cxx:170-175; pgnoFDPMSO_NameIndex cat.hxx:160; SAMPLE |
| RootObjects | 5 | 10 | +RootFlag +Name | Unique, IgnoreFirstNull (fidb 0x09, grbit 0x49) | SRC _cat.cxx:177-178; pgnoFDPMSO_RootObjectIndex cat.hxx:161; SAMPLE |

The shadow (MSysObjectsShadow, pgno 24) has only the primary index `Id` (objid 3, pgnoFDP 24, fidb 0x31).
Its table columns are identical to MSysObjects (same 29 columns, same ids).

## 3. Constants, flags and the JET grbit mapping

| Item | Value | Evidence |
|---|---|---|
| pgnoFDPMSO | 4 | SRC inc/cat.hxx:159 |
| objidFDPMSO | 2 | SRC inc/cat.hxx:136 |
| pgnoFDPMSOShadow / objidFDPMSOShadow | 24 / 3 | SRC inc/cat.hxx:137, 169 |
| pgnoFDPMSO_NameIndex / _RootObjectIndex | 7 / 10 (objid 4 / 5) | SRC inc/cat.hxx:138-139, 160-161 |
| cpgMSOInitial | 20 (MSysObjects pages) | SRC cat.hxx:157; SAMPLE PagesOrLocale 20 |
| sysobj values | 1 table, 2 column, 3 index, 4 LV, 5 callback | SRC ref/ese-src/dev/ese/src/inc/cat.hxx:27-35 (sysobjTable..sysobjCallback) |
| fid ranges | fixed 1..127, var 128..255, tagged 256..(JET_ccolMost) | SRC inc/daedef.hxx:212-225 (`_fidTaggedLeastVal = 256`, `_fidVarLeastVal = 128`, `_fidFixedLeastVal = 1`) |
| fCOLUMNIDTemplate | 0x80000000 | SRC inc/daedef.hxx (template bit of columnid; re-check line when cited) |
| JET_cbKeyMost_OLD | 255 | SRC cat.cxx:2133, 2892 |
| JET_cbColumnMost | 255 (cbMax of Text/Binary when 0) | SRC cat.cxx:8722 |

IDB -> JET index grbit (`IDB::GrbitFromFlags`, SRC fcreate.cxx ~9620-9700; applied in SAMPLE to all 12 indexes):

| Condition on fidb | JET grbit |
|---|---|
| Primary (0x20) | JET_bitIndexPrimary 0x2 |
| Unique (0x01) | JET_bitIndexUnique 0x1 |
| TupleLimits present (not a fidb bit; tuples are non-persisted in IDB) | JET_bitIndexTuples 0x1000 |
| CrossProduct (0x2000) | JET_bitIndexCrossProduct 0x4000 |
| NestedTable (0x8000), only if not CrossProduct | JET_bitIndexNestedTable 0x20000 |
| DisallowTruncation (0x4000) | JET_bitIndexDisallowTruncation 0x10000 |
| NoNullSeg (0x10) | JET_bitIndexDisallowNull 0x4 |
| else: not AllowAllNulls (0x02) | JET_bitIndexIgnoreNull 0x8 |
| else: not AllowFirstNull (0x04) | JET_bitIndexIgnoreFirstNull 0x40 |
| else: not AllowSomeNulls (0x08) | JET_bitIndexIgnoreAnyNull 0x20 |
| else: SortNullsHigh (0x0800) | JET_bitIndexSortNullsHigh 0x400 |

Index-level stored flags that are not fidb bits (values from the source headers, not re-verified in this pass):
| Stored as | Meaning | JET grbit |
|---|---|---|
| KeyMost stored only if != 255 (cat.cxx:2891-2895) | KeyMost = the index's cbKeyMost, the key-size limit used for the record-size limit (record.md 3.4). Absent = 255 (JET_cbKeyMost_OLD, jethdr.w:3651). Values > 255 come from the caller (JET_cbKeyMostMin 255 .. CbKeyMostForPage, fcreate.cxx:1476-1487) | JET_bitIndexKeyMost 0x8000, reported exactly when cbKeyMost > 255 (fcreate.cxx:9693-9696). REAL: one primary index in each catroot2 `catdb` copy (CatNameAttrTable_Index) reports grbit 0x18003 (corrected 2026-12-08; the first reader never set this bit and no generated sample has KeyMost > 255) |
| fIDXDotNetGuid (fIDXFlags 0x2) | .NET GUID sort order | JET_bitIndexDotNetGuid 0x40000 |
| fIDXDeferredPopulate (fIDXFlags 0x4) | index populated later | JET_bitIndexDeferredPopulate 0x100000 |

KeyMost origin (resolved 2026-12-07, SRC chain): index creation calls ErrFILEIGenerateIDB (fcreate.cxx ~6836), which
for a primary index calls FILEIMinimizePrimaryCbKeyMost (fileopen.cxx:818, body 375-545). That function replaces the key
limit by the actual key size when every key segment is fixed-size: sum of (1-byte segment header + field size). One
Long key gives 1 + 4 = 5, which is the sample value. A text or variable-binary segment makes the function return early,
so KeyMost stays 255 and is not written. Then ErrCATAddTableIndex (fcreate.cxx ~6974) writes the IDB through
cat.cxx:2891-2895. ErrFILEIGenerateIDB is also called on every index open (fileopen.cxx:2356, 2381), so the in-memory key
limit of a fixed-size primary index is the minimized value even when the stored KeyMost is absent. Effective K for record
limits (record.md 3.4): if the primary key is all fixed-size segments, K = min(stored KeyMost or 255, 1 + sum of field
sizes); otherwise K = stored KeyMost or 255. Consequence: KeyMost is not used to decode keys.
Open: the template table Tmpl (objid 14, primary on fixed Long TKey) has NO KeyMost on disk, while the user tables do.
The template creation path that skips the write was not traced (SAMPLE; SOURCE open).
Non-primary indexes and ESE-created system tables have no KeyMost (255).

Table flags and column flags are in 2.3a and 2.4a.

## 4. Algorithms

### 4.1 Read a catalog record (any of pgno 4 / 24)

```
input: data (node data bytes from the leaf), small (page size <= 8K)
fFixedLast = data[0]; fVarLast = data[1]; ibEnd = u16(data, 2)
cFixed     = fFixedLast                    # fixed fids are 1-based
bitmap     = data[ibEnd - ceil(cFixed/8) : ibEnd]
for each fixed column c (fid f, offset o, size s):
    if f > fFixedLast or bit (f-1) of bitmap set: value = NULL
    else: value = data[o : o+s]
var:  for j in 0..(fVarLast-128):    raw = u16(data, ibEnd + 2j)
      value = NULL if raw & 0x8000 else data[varBase+prevEnd : varBase+(raw & 0x7FFF)]
      prevEnd = raw & 0x7FFF;  varBase = ibEnd + 2*(fVarLast-127)     (fVarLast = 0x80..0x89)
tagged: T = varBase + prevEnd (end of last var column; prevEnd = 0 if no var)
        n = ib0 / 4 where ib0 = u16(data, T+2) & mask   (mask 0x1FFF small / 0x7FFF large)
        entry i = (fid u16, ib u16) at T+4i; value i = data[T+ib_i : T+ib_{i+1}] (last: to record end)
        small page: header byte present only if (ib & 0x4000); large page: always.
        header bit 0x20 -> NULL; 0x04 -> LV key (separated); else value = bytes after header.
```
Evidence: SRC rec.hxx:296-600, tagfld.hxx:46-67, 150-260, 1050-1098. SAMPLE: all 1440 records of the four
samples (180 MSysObjects + 180 shadow, per size) decode with consistent NULL bitmaps and sensible values (verify\catalog_dump.py).

### 4.2 Bootstrap (no other ESE structure needed)

1. Open the database file. Read the database header (`findings\dbheader.md`) and take the page size. Both
   catalog roots are fixed: MSysObjects = pgno 4, MSysObjectsShadow = pgno 24. No catalog lookup is needed.
2. Walk the MSysObjects tree (`btree.md` 4.3-4.4): descend the leftmost path, then follow pgnoNext over all
   leaves. Skip every node with fNDDeleted, whatever its fNDVersion; ignore fNDVersion (`btree.md` 4.5, the single rule; SAMPLE: bigtag Del, 3000 flagged nodes, all also versioned). Visit every node
   (`btree.md` 4.4 gives the leaf order; the catalog is a unique tree so the key is ObjidTable+Type+Id).
3. Decode each node data with 4.1.
4. Group by Type:
   - Type 1 (table): tables[Id] = {name=Name, pgnoFDP=ColtypOrPgnoFDP, flags=Flags, RootFlag, TemplateTable,
     LVChunkMax, ...}.
   - Type 2 (column): cols[ObjidTable] += {columnid=Id, name, coltyp, cbMax=SpaceUsage, ffield=Flags, cp=PagesOrLocale,
     ibRecordOffset=RecordOffset (fixed only), defaultValue=DefaultValue}.
   - Type 3 (index): idxs[ObjidTable] += {objid=Id, name, pgnoFDP, fidb=u16(Flags,0), fIDX=u16(Flags,2),
     segments = KeyFldIDs (4.3), conditional = ConditionalColumns, localeName, ...}.
   - Type 4 (LV): lvs[ObjidTable] = {objid=Id, pgnoFDP=ColtypOrPgnoFDP}.
   - Type 5 (callback): callbacks[ObjidTable] += {name, Flags(cbtyp)}.
5. Per table: sort columns by columnid (fixed < var < tagged in fid order); the primary index is the index
   with fidb & 0x20 (its Id == table objid). Index names and column names are compared case-insensitively (4.6).
6. Consistency checks (4.5) before using the result.

### 4.3 KeyFldIDs / ConditionalColumns decode

`segments = []`; if fIDX & 1: for each 4-byte entry (bFlags, bReserved, fid): columnid = fid | (bFlags & 0x80 ? 0x80000000 : 0),
descending = bFlags & 0x40, mustbenull = bFlags & 0x20. Else 2-byte FIDs, ascending.
SAMPLE: primary Simple `+1`, ixSmallBig `+3,-4` (columnid 3 ascending, 4 descending), MSO Name `+1,+2,+128`.

### 4.4 Table / index / LV roots

pgnoFDP of each table = ColtypOrPgnoFDP of its Type 1 record; each index's tree = pgnoFDP of its Type 3 record;
the LV tree = pgnoFDP of its Type 4 record. The objid of an index tree = Id. SAMPLE: roots Simple 31, Wide 47,
Empty 68, Big 84 (4K), and Simple's ixName 32, ixSmallBig 33, LV 34; equal to the root pgnos found by btree_walk.py.

### 4.5 Consistency checks a reader can apply

- Every Type 2/3/4/5 record's ObjidTable names an existing table record. (SAMPLE: all pass.)
- A table has AT MOST one index with fidb & 0x20 (primary); when present its objid equals the table objid and its pgnoFDP equals the table pgnoFDP (SAMPLE: 32/32 tables over 4 sizes: MSysObjects, Shadow, MSysObjids, MSysLocales and the 4 user tables). A table with NO primary index is legal (sequential table, section 4.7b; ENGINE-VERIFIED review_nopk_p4096) and must be readable. The earlier text "every table has exactly one" was wrong. More than one primary index is a corruption.
- Index pgnoFDP values are unique within a table; the roots of tables, non-primary indexes and LV trees are unique across the database (SAMPLE: 13 roots per size, all unique).
- Column ids of one table are unique (SAMPLE: 32/32). For user tables the stored fixed ibRecordOffset values are ascending and >= 4 (SAMPLE). Not true for MSysObjects/Shadow, whose stored offsets are the placeholder 4 (section 2.1).
- MSysObjects and MSysObjectsShadow decode to the same record set (SAMPLE: identical on 4/4, 180 records each).
- Every LV record ObjidTable is a table with a non-zero LV pgnoFDP (SAMPLE: 4/4).

### 4.6 Names and case

- Name (fid 128, Text) is stored as the bytes of the name, no terminator, length from the var offsets
  (SRC cat.cxx:2600 `strlen`, 2609). The MSO TDB code page is usEnglishCodePage = 1252 (cat.cxx:5331), so
  names are cp1252 bytes; all sample names are ASCII.
- Names are compared with `UtilCmpName` = `_stricmp` (SRC inc/_osu/normu.hxx:29-32): case-insensitive for
  ASCII (locale-dependent above 0x7F). The Name index and RootObjects index are unique on this comparison.
- LocaleName and index-level Unicode are UTF-16LE without terminator (SAMPLE `en-US`).

### 4.7 Template and derived tables (ESE98 template SAMPLE-VERIFIED on edge_*; ESE97 rule UNKNOWN)

- Template table: Flags has JET_bitObjectTableTemplate (0x20000000). Its columns use ffieldTemplateColumnESE98
  (0x100) in Flags (SRC fcreate.cxx:469-510). The stored Id is a plain fid (no template bit, see 2.4).
- Derived table: Flags has JET_bitObjectTableDerived (0x10000000); TemplateTable (fid 130) = template name.
  `ErrCATIInitTDB` (SRC cat.cxx:6789-6923) copies the template's FidAutoincrement and FidVersion into the derived
  TDB. Index records are stored per derived table (own objid; SAMPLE: DerivedA objid 15 has its own `primary` record, see
  the inheritance rule below). The source's ErrFILEIInheritIndexes (fcreate.cxx ~2880) is not re-verified.
- **Inheritance rule (main section; moved here from the appendix, 2026-12-07).** The derived table's own MSysObjects
  records hold ONLY its own columns and its own indexes. A reader must ADD the template's columns to the derived table:
  each template column is appended with `columnid = fid | 0x80000000` (the template bit, 2.5) and `inheritedFromTemplate
  = true`. Indexes are NOT taken from the template at read time: the derived table has its own index records (own objid,
  e.g. DerivedA objid 15, index `primary`, fidb 0x22f, KeyMost 5), whose segments name the template column with columnid
  0x80000001 (SAMPLE, edge_p8192; km/derived check). SAMPLE (edge_p*): DerivedA lists TKey
  0x80000001, TVar 0x80000080, TTag 0x80000100 with inheritedFromTemplate = true; its own AFix 2, AVar 129, ATag 256 are
  false. Index segments that name a template column carry IDXSEG bit 0x80 (2.5) and resolve against the template.
- **Record matching rule (main section; full text record.md 4.5 and 4.8).** A tagged value of a derived table is found by
  the pair (fid, fDerived): fDerived = 0x8000 in the TAGFLD ib word marks the inherited template column, clear marks
  the table's own column. Both can share fid 256. SAMPLE: DerivedA/DerivedB, 50 fDerived entries per edge set.
- Derived first-fid rules (SRC fileopen.cxx:112-170). ESE98 result SAMPLE-VERIFIED (DerivedA/B: own fids 2, 129, 256); the ESE97 branch is UNKNOWN (no sample):
  fixed columns of the derived table start at template FidFixedLast+1; var columns start at template FidVarLast+1;
  tagged columns start at template FidTaggedLastOfESE97Template+1 when the template is ESE97-format, otherwise 256.
- Record side: a tagged TAGFLD with fDerived (0x8000 in ib, tagfld.hxx:177) is a template column of a derived
  table. ESE97 derived tagged template columns below FidTaggedFirst carry no derived bit (rec.hxx ~1450).
- Index side: a derived table's index segment that refers to a template column has IDXSEG bit 0x80, and
  columnid = fid | 0x80000000 (2.5). The reader resolves that columnid against the TEMPLATE table's columns
  (by fid in the template's MSysObjects columns), not the derived table's own columns.
- SAMPLE (edge set, ESE98 template Tmpl): DerivedA/B own fids 2 (fixed), 129 (var), 256 (tagged) match the rules above;
  their records store template columns under plain fids and tagged template columns with fDerived set (9b).
- ESE97-format templates: the engine decides `FESE97TemplateTable` from the template's own columns (a template-table column WITHOUT ffieldTemplateColumnESE98 0x0100); a derived table of such a template is `FESE97DerivedTable` (`SetFESE97TemplateTable` cat.cxx:6515-6525; derived: cat.cxx:6866-6872). Records of such derived tables carry NO fDerived bit on the template tagged columns whose fid is below the derived table's FidTaggedFirst (record.md 4.5, SRC rec.hxx:257-270, tagfld.hxx:284-289). No sample exists (the engine cannot create ESE97 templates). The reader detects the condition from the catalog (any template column lacking 0x0100) and REFUSES to read rows of such a derived table (EseUnsupportedException) instead of returning wrong values; it never returns NULL silently.

### 4.7a Deleted columns (stubs)

JetDeleteColumn does NOT remove the Type 2 catalog row. It rewrites it in place: `coltyp` becomes JET_coltypNil (0) and the name becomes `JetStub_<objidFDP>_<columnid>` (SRC cat.cxx:3606-3633; prefix `szDeletedColumnStubPrefix`). When the table is next opened the engine marks every field whose coltyp is Nil as deleted (`FIELDSetDeleted`, cat.cxx:6366-6376) and hides it from the column list (the engine API lists only the surviving columns). Rows are NOT rewritten: records written before the delete still hold the old column's bytes (fixed area, variable area or a TAGFLD), and records written after it do not. A reader must therefore (1) accept a Type 2 row with coltyp 0, never use its name, and keep its fid/offset only for layout purposes (fixed columns occupy their offset range; variable and tagged columns keep their fid numbering), (2) never return it as a column, (3) tolerate stale TAGFLD entries of a deleted tagged column (ignore the fid, do not treat it as corruption), and (4) not require the fixed-offset contiguity that holds for tables without deletes. Non-last tagged stubs are physically removed by the next READ-WRITE open (cat.cxx:6607-6618, skipped for read-only attach), so a stub may or may not be present in a given file; both forms must read. ENGINE-VERIFIED: sample\out\review_delcols_p4096 (deleted fixed, last fixed, variable, last variable and tagged columns, rows before and after) and review_delcols_purged_p4096 (after a read-write reopen); expected.json comes from the engine API.

### 4.7b Tables without a primary index (sequential tables, DBK keys)

A table created without an index definition has no Type 3 row with fidb & 0x20.
The engine then initializes only a sequential index (ErrFILEIInitializeFCB with pidbNil, cat.cxx:8538-8551).
Creation: ErrFILECreateTable makes "a sequential file" with no fields or indexes (fcreate.cxx:2626-2640).
Rows are keyed by a database key DBK, `typedef ULONG DBK` (tdb.hxx:344): a 4-byte unsigned number stored as an ordinary encoded Long key.
The engine reads it back with LongFromKey (recupd.cxx:1503) and numbers keys from 1 in insertion order (ErrRECIInitDbkMost, recupd.cxx:1475-1519).
The maximum record size uses the DBK size as the key size (rec.hxx:387-410).
So the leaf key is 4 bytes, nothing in a record is derived from it, and the tree (pgnoFDP of the table's Type 1 row) is walked like any other: leaf chain order = DBK order = insertion order.
A reader must not require a primary index. ENGINE-VERIFIED: sample\outeview_nopk_p4096 (NoPk; NoPkBig with 3000 rows of which every 7th was deleted; NoPkIdx with a secondary index only).

### 4.8 Other catalog-side tables (names are plain Type 1 records; objids are normal)

See section 7.

## 5. C# notes

```csharp
// Fixed catalog layout (MSysObjects / MSysObjectsShadow). All LE.
static class MsoLayout {
    public const int ObjidTable = 4, Type = 8, Id = 10, ColtypOrPgnoFDP = 14, SpaceUsage = 18,
                     Flags = 22, PagesOrLocale = 26, RootFlag = 30, RecordOffset = 31,
                     LCMapFlags = 33, KeyMost = 37, LVChunkMax = 39, PgnoFDPLastSetTime = 43,
                     IbEndFixedUser = 51;
}
// fidFixedLast = rec[0], fidVarLast = rec[1], ibEnd = BinaryPrimitives.ReadUInt16LittleEndian(rec[2..])
// null bit for fixed fid f: bitmap at ibEnd - (fidFixedLast+7)/8, bit (f-1) (LSB first)
// IDXSEG: [bFlags][bReserved][fid u16 LE]; columnid = fid | (bFlags & 0x80 ? 0x80000000u : 0)
// IDB: fidb = u16 LE at Flags[0..1], fIDXFlags = u16 LE at Flags[2..3]
// JET grbit for an index: see section 3 table (Primary 0x2, Unique 0x1, DisallowNull 0x4, ...)
```

## 6. Reader-relevant vs ignorable

Reader-relevant: the record header and fixed layout (2.1), var and tagged layout (2.2), the table/column/index/
LV records (2.3-2.6), KeyFldIDs (2.5a, 4.3), the bootstrap (4.2), names (4.6), derived tables (4.7 minimum).

Ignorable for a read-only driver: Stats, CallbackData/CallbackDependencies (only needed for callbacks), SpaceHints,
SpaceDeferredLVHints, SeparateLV, LCMapFlags, SortID/Version (only for collation), PgnoFDPLastSetTime, KeyMost,
VarSegMac, TupleLimits, Callback records (unless the column has a callback default), MSysObjids/MSysLocales,
the write paths in cat.cxx.

## 7. Other system tables a reader will see

Found in the samples (SAMPLE): MSysObjids, MSysLocales (both with a System flag). Named in the source but not in the
samples: the rest.

| Table | objid / pgnoFDP (4K sample) | Purpose | Needed for reading? |
|---|---|---|---|
| MSysObjects | 2 / 4 | the catalog | yes (bootstrap) |
| MSysObjectsShadow | 3 / 24 | copy of MSysObjects (same records; primary index only) | fallback only (section 8) |
| MSysObjids | 6 / 29 | objid -> (objidTable, type) secondary index for every tree, `primary` key on objid (fid 256). Flags 0xC8000000. Written by ErrCATIPopulateMSObjids (cat.cxx:13055) | no (it duplicates Type 1-5 records) |
| MSysLocales | 7 / 30 | KVP store of locale/sort information (Type, iValue, i64Value, Key, rgbValue; index KeyPrimary on Key). Flags 0x88000000 | no (only for locale/sort data) |
| MSysUnicodeFixupVer2 | not in samples | old Unicode fixup table (MSU); deleted by ErrCATDeleteMSU (cat.cxx:12437). SRC _cat.cxx:8 | no |
| MSysDefrag1 / MSysDefrag2 | not in samples | temporary defragmentation tables, FOLD system tables (fcreate.cxx:2678) | no |
| MSysScan1 | not in samples | scan (online maintenance) table | no |
| MSysExtentPageCountCache | not in samples | cache of extent page counts (ErrCATCreateMSExtentPageCountCache cat.cxx:14975) | no |
| MSysDeferredPopulateKeys | not in samples | state of deferred index population (ErrCATGetDeferredPopulateKey cat.cxx:11065) | only if deferred indexes exist |
| MSysDatabaseShrink | not in samples; binary-only (delta9620 2.4) | one u32 column `PgnoPrimingDone`; shrink priming progress | no (a driver must tolerate the table) |
| MSysDBM tables, MSysOLD2, MSysTESTING_* | test/internal | not produced by normal databases | no |

KVP and temp stores: the `MSysTESTING_*` names are test-only; temp tables are not in the catalog.

## 8. When to prefer the shadow catalog, and checks

- Read MSysObjects (pgno 4) first. Fall back to MSysObjectsShadow (pgno 24) when the MSysObjects walk fails
  (btree.md checks: page checksum, tree order, leaf chain) or a consistency check of 4.5 fails. Both trees hold
  the same records on all clean samples (SAMPLE 4/4). The shadow has only one index (primary, Id); do not
  expect Name or RootObjects there.
- For a dirty database (logs replay pending, `dirty\` sample), do not decide from either tree before recovery:
  uncommitted DDL may be in the catalog (`delta9620` and `findings\logfile.md` if present).
- If MSysObjects and the shadow differ (not seen), prefer MSysObjects for the object list and report the difference.

## 9. Verification (what was checked, and how)

Script: `N:\refs\esent\verify\catalog_dump.py` (`python -I verify\catalog_dump.py <sample dir> [--dump]`). Uses only
the walker of `verify\btree_walk.py` (page/tag/node) and the layout of this file. Exit code is 0 only when the total
mismatch count is 0. Run on all four clean samples: exit 0, total mismatches 0 on each (4K, 8K, 16K, 32K).

Additional checks in the script: each user table's data root has fPageRoot and objid equal to the table Id;
leaf non-deleted row counts equal expected.json (Simple 486, Wide 50, Empty 0, Big 20000) on all four sizes;
every index LocaleName equals `en-US` (12 indexes with a locale on each size).

Per-attribute comparison with `expected.json` (user tables Simple, Wide, Empty, Big; all four sizes identical):

| Attribute | Match | Mismatch | Note |
|---|---|---|---|
| table present / table name | 4 / 4 | 0 | |
| root walk clean / root objid == table Id | 4 / 4 | 0 | fPageRoot, objid from walker (all four sizes) |
| leaf row count | 4 | 0 | 486, 50, 0, 20000 rows (all four sizes) |
| index LocaleName en-US | 12 | 0 | indexes with a locale name only |
| column present / column count | 93 / 4 | 0 | 93 = 19 + 70 + 2 + 2 |
| columnid | 93 | 0 | |
| coltyp | 93 | 0 | |
| cbMax (SpaceUsage) | 93 | 0 | |
| cp (PagesOrLocale) | 93 | 0 | |
| grbit (FIELD flags -> JET grbit, section 2.4a) | 93 | 0 | includes Compressed (0x80002), Multi (0x402), Tagged, Fixed/NotNULL |
| index present / index count | 6 / 4 | 0 | |
| index grbit (IDB -> JET, section 3) | 6 | 0 | includes IndexUnique|IndexPrimary, None |
| index key segments (columnid + ascending/descending) | 6 | 0 | includes `+Small-Big` |
| default value | not compared | - | expected.json has no default field. Decoded: Simple.Def = 2a 00 00 00 (= 42; the row value of Def in row 1 is 42) |
| table flags, LV, sort info | not in expected.json | - | reported only |

Root pgnos (4K): Simple 31, Wide 47, Big 84 equal the btree.md roots; Empty 68 (btree.md objid 12 root 68). At 8K:
Big 79 (btree.md root 79). Catalog pgnoFDPs and the walker's roots agree for every table at every size.

MSysObjects vs MSysObjectsShadow: 180 records each; identical (key, data) multiset, tables, columns and indexes
on all four sizes (SAMPLE).

System tables found (all four sizes): MSysObjects, MSysObjectsShadow, MSysObjids, MSysLocales; and the four user
tables with their LV (Simple, objid 14) and indexes (12 in total, including the primary indexes of
MSysObjects / Shadow / MSysObjids / MSysLocales). No MSysDatabaseShrink, MSysDefrag*, MSysExtentPageCountCache,
MSysUnicodeFixupVer2 in the samples.

### 9b Edge-case and older-format samples (follow-up)

Run on `sample\out\edge_p4096|8192|16384|32768` (WideRec, Tagged, Defaults, Tmpl + DerivedA/DerivedB, Deleted,
Types) and on the older-format samples `efvold_p4096`, `efvold_p32768`, `efv7060_p8192`, `efv8020_p8192`.
Exit code 0 means total mismatches 0.

| Check | edge (each size) | older formats |
|---|---|---|
| table / column / index attributes (incl. inherited template columns) | 0 mismatches | 0 |
| index key segments, descending `-cLong`, index grbit, multi-valued flag (fidb 0x80 vs segment ffieldMultivalued 0x8) | 0 | 0 |
| row values decoded from primary-tree records vs expected.json (9688 values compared on edge_p4096) | 0 mismatches | 0 |
| row set equal to expected.json (7 tables) | yes | yes |
| LV root objid == type 4 record Id (Tagged 12, DerivedA 16, DerivedB 18, Types 23 at 4K) | 4/4 | n/a |
| template/derived: DerivedA/B fixed first fid 2, var first 129, tagged first 256 (= template FidLast+1 rules, 4.7) | confirmed | n/a |
| default value bytes = README literals (DFix 2a000000, NewFixDef 07000000, DVar "dflt" UTF-16LE, DBin 01..08, DTag "tagged-default") | 5/5 | n/a |
| ffield default bit 0x10 on exactly the five default columns | 8/8 | n/a |
| Types AutoInc 0x4 / Ver 0x2 / Esc 0x20 ffield bits | yes | n/a |

Findings from this follow-up:
- Derived tables store only their own columns in MSysObjects. Template columns are not records of the derived
  table; the derived record stores them under their plain fids (TKey fid 1 fixed, TVar fid 128 var). The
  verifier adds the template columns with columnid `fid | 0x80000000` (as expected.json does).
- Tagged fid 256 occurs twice in a derived record: the template column TTag and the derived own column ATag.
  The TAGFLD fDerived bit (ib word 0x8000) tells them apart (TTag entries carry 0xC004, ATag entries 0x0004).
  A reader must match tagged columns on (fid, fDerived), not on fid alone.
- Default values: 166 absent column values in Defaults were resolved through the catalog DefaultValue bytes
  (ffieldDefault 0x10). The catalog bytes are the default value; the reader applies them when the column is
  beyond fidFixedLast or has no tag/var entry.
- expected.json stores UnsignedLongLong as a decimal string and IEEESingle with 8 significant digits. The
  verifier compares those at the native precision (documentation issue in the expected writer, not a decode issue).
- Older formats (DB 1568.200.440 and 1568.20.0): MSysObjects has the same 29 columns with the same ids, coltypes,
  cbMax and cp as the 9620 format (including LocaleName, TupleLimits, KeyMost, SortID). No catalog column
  difference was found. The index attributes checked (KeyMost, fIDX, LocaleName) are the same too.
- KeyMost: user primary indexes with a fixed Long key have KeyMost 5, others have none, in every format sampled (origin:
  section 3, open question 1 resolved).

Not verified on samples: callbacks (type 5 rows), deleted/versioned catalog rows, a table with a SpaceHints
value, a table with cbSeparateLV, PgnoFDPLastSetTime rules, the 8-byte LVROOT2 case, fixed-column defaults whose
DefaultValue is a callback (ffieldUserDefinedDefault 0x80 not set in any sample). Separated and compressed
values (97 values on edge sets) are counted as "not compared"; their content is the LV worker's area.

## 10. Binary spot checks (IDA) and binary vs source

- `ErrCATIInitCatalogTDB @ 0x18002BD1C` (894 bytes): loops `i < 0x1D` (29 columns, `if (i >= 0x1D)` at 0x18002BE54);
  the descriptor table is at VA 0x1803FEBA0 (BIN-OK): 29 entries, stride 24 bytes; entry = {`char* name` at +0,
  `u32` (zero) at +8, `u32 coltyp` at +12, `u32 grbit` at +16, `u32` pad at +20}. The +8 field is zero in the
  static table; the dynamic initializer `_dynamic_initializer_for__rgcdescMSO__` @0x1801468E0 fills it from
  0x1803FFC10+4k with the columnid (BIN-OK: 29 of 29 values match the source fids). The on-disk record stores
  the columnid in Id (+8 of the descriptor is the source of that value, not a column field).
  The source asserts ids are generated in order (cat.cxx:5344-5346).
- Parsed entries (BIN-OK): names ObjidTable, Type, Id, Name, ColtypOrPgnoFDP, SpaceUsage, Flags, PagesOrLocale,
  Stats, RootFlag, TemplateTable, RecordOffset, DefaultValue, KeyFldIDs, VarSegMac, ConditionalColumns,
  LCMapFlags, KeyMost, TupleLimits, Version, SortID, CallbackData, CallbackDependencies, SeparateLV, SpaceHints,
  SpaceDeferredLVHints, LocaleName, LVChunkMax, PgnoFDPLastSetTime; coltyp and grbit equal the source
  rgcdescMSO for all 29 entries (`_cat.cxx:83-168`).
- Binary-only columns: none. Source-only columns: none. Binary delta for the catalog: a new catalog TABLE
  MSysDatabaseShrink (delta9620 section 2.4), not a column.
- `ErrCATIInitIDB @ 0x18002AA90`: `if (fIDX & 1) {count = len>>2; ErrIDBSetIdxSeg} else {count = len>>1;
  ErrIDBSetIdxSegFromOldFormat}` (BIN-OK, the fIDX&1 switch only). The 0x800 store (fidb persisted bit
  SortNullsHigh) is taken from source; the binary tests were not extended to the tuples bit (not persisted).
- Not checked in the binary: rgidescMSO names, FIELD/IDB bit values (taken from source headers), the
  JET_bitObject* values (from published jethdr.w).

## 11. Functions analysed

| Address / file | Name | Role |
|---|---|---|
| 0x18002BD1C | ErrCATIInitCatalogTDB | builds the MSO TDB: 29 columns, fixed packing from 4 (BIN-OK loop; source cat.cxx:5321) |
| 0x180027E74 | ErrCATInitFCB | builds MSO FCB (not read in detail) |
| 0x18002AA90 | ErrCATIInitIDB | index IDB from catalog: KeyFldIDs format switch (BIN-OK) |
| 0x18015E44C | CATPatchFixedOffsets | fixes fixed offsets for columns missing from older records (not used for MSO) |
| 0x18014FAF8 | ErrCATCreate | creates MSO/shadow (source cat.cxx:2247) |
| src ese/cat.cxx 2458-2610 | ErrCATAddTable | table record |
| src ese/cat.cxx 2610-2698 | ErrCATAddTableColumn | column record |
| src ese/cat.cxx 2699-2932 | ErrCATAddTableIndex | index record (LE_IDXFLAG, KeyFldIDs, LocaleName) |
| src ese/cat.cxx 2933-3002 | ErrCATIAddTableLV | LV record |
| src ese/cat.cxx 3003-3052 | ErrCATAddTableCallback | callback record |
| src ese/cat.cxx 6789-6923 | ErrCATIInitTDB | table TDB, derived-table inheritance |
| src ese/_cat.cxx | rgcdescMSO, rgidescMSO | catalog column and index tables |
| src inc/tagfld.hxx, rec.hxx | TAGFLD, REC | record and tagged formats |

## 12. Open questions

1. RESOLVED (2026-12-07): KeyMost = 5 is the minimized key size of a user primary index with a fixed Long key; the
   trace is in section 3 (fcreate.cxx ~6836 -> fileopen.cxx:375-545, 818 -> cat.cxx:2891). Absent (255) elsewhere. Same
   in the 7060/8020/9400/9620 samples. Not IDA-checked (source chain only; status SOURCE-ONLY).
2. Resolved: fidbTuples (0x0800) is in the non-persisted block (idb.hxx:40, 537-539), so there is no collision in
   the stored fidb. Tuples are persisted as TupleLimits presence (TupleLimits is 5 x u32, section 2.2).
   The verifier derives the grbit 0x1000 from TupleLimits presence; no sample index has TupleLimits.
3. Derived-table column resolution (4.7): ESE98 SAMPLE-VERIFIED (edge_*, DerivedA/B, 9b). fidFixedLast/VarLast of derived tables: sample-checked through the same rows.
4. Callback records and multi-valued catalog values: not in samples. Template and derived tables: sampled (edge_*), see 4.7 and 9b.
5. SortID (16 bytes): layout not read (opaque in this file).
6. Whether 9620 writes the catalog differently: the column table is identical (BIN-OK); the record encoding was
   not compared beyond the sample decode. MSysDatabaseShrink's record layout: see delta9620 open question 2.
7. findings\record.md now exists. This pass did not reconcile field by field; the record decoder in the verifier is a
   local implementation of the same layout (section 6). Disagreements, if any, are for the record worker to settle.
8. Key encoding of catalog B-tree keys (ObjidTable/Type/Id as encoded key bytes) was not needed (full scan)
   and was not documented; a reader that must seek by objid needs it from record.md.
9. Old 2-byte KeyFldIDs form (fIDX bit 0 clear, section 2.5a): no sample; every index record read on p4096, efvold_p4096
   and efv7060_p8192 has fIDX = 0x1 (checked 2026-12-07; other sets not individually checked). UNVERIFIED.
10. Callback default (ffieldUserDefinedDefault 0x80) and type-5 callback records: no sample. UNVERIFIED.
11. ESE97-format template first-fid rule (4.7): no sample. UNVERIFIED.
12. LVChunkMax present (non-zero) in a catalog record: no sample (absent in all). Source rule in 2.3 and longvalue.md 4.2.

## 13. Verification status

| Feature | Status | Sample sets / basis |
|---|---|---|
| MSysObjects record layout, 29 columns, fixed ids and coltyps (2.1, 2.2) | SAMPLE-VERIFIED (catalog_dump.py on p4096 and edge_p8192) + BINARY-CHECKED (ErrCATIInitCatalogTDB @ 0x18002BD1C) | all main, edge, bigtag, efv sets |
| Table record (2.3), column record (2.4) incl. fidVarLast 127 = none | SAMPLE-VERIFIED | all sets |
| Index record and KeyFldIDs new form (fIDX 0x1) (2.5, 4.3) | SAMPLE-VERIFIED | all sets (index segments decoded by catalog_dump.py; fIDX = 0x1 on p4096, efvold_p4096, efv7060_p8192) |
| KeyFldIDs old 2-byte form (2.5a) | UNKNOWN in samples; BINARY-CHECKED switch (ErrCATIInitIDB @ 0x18002AA90) | none |
| KeyMost (2.5, section 3) | SAMPLE-VERIFIED (value); SOURCE-ONLY (writer chain) | Simple, Wide, Big, Tagged, Types, etc. |
| LVChunkMax (2.3) | SOURCE-ONLY (reader rule); absent in the five sets checked (2026-12-07) | none present |
| LV record (2.6) | SAMPLE-VERIFIED | p*, efv* |
| Callback record (2.7) and callback default (2.4) | UNKNOWN (no sample) | none |
| Catalog B-tree walk, bootstrap, shadow root pgno 24 (4.1, 4.2, 8) | SAMPLE-VERIFIED (p* and edge_*); shadow fallback: earlier scratch tests only | sample sets |
| Node deleted/versioned skip rule (4.2 step 2) | SAMPLE-VERIFIED (bigtag Del, btree.md 4.5) | bigtag_p16384, bigtag_p32768 |
| Template table and derived table inheritance (4.7) | SAMPLE-VERIFIED for ESE98 template (DerivedA/B, Tmpl); ESE97 rule SOURCE-ONLY (reader fails closed) | edge_* |
| Deleted-column stubs (4.7a) | ENGINE-VERIFIED (engine-written files, engine API dump) | review_delcols_p4096, review_delcols_purged_p4096 |
| Tables without a primary index, DBK keys (4.7b) | ENGINE-VERIFIED (key encoding SOURCE-ONLY: the reader never uses the key) | review_nopk_p4096 |
| Fixed-column offsets (ibRecordOffset, 2.4) | SAMPLE-VERIFIED (contiguous); non-contiguous UNKNOWN | edge_*, p* |
| Older catalog formats 1568.200.440, 1568.20.0 (9) | SAMPLE-VERIFIED (efvold_p4096/p32768, efv7060/8020 p8192) | efv* |
| Shrink priming table MSysDatabaseShrink | SOURCE/BINARY only; no sample | delta9620.md 2.4 |

Open items for this document: section 12, items 2-12.
