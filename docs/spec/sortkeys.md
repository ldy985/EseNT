# Windows sort keys (LCMapStringEx, LCMAP_SORTKEY) and SortDefault.nls

Scope: what the reader needs to build the key body of a Unicode text index segment (keys.md 2.4) without calling Windows.
Source of the algorithm: kernel32.dll 10.0.26100 (IDA, decompiles in `decomp\kernel32\`); the sort functions for NLS version
6.5 live in kernel32, not KernelBase (`HKLM\SYSTEM\CurrentControlSet\Control\Nls\Sorting\Versions`: `000605xx` = kernel32.dll).
Source of the data: `%SystemRoot%\Globalization\Sorting\SortDefault.nls` (3,385,740 bytes, NLS version 0x00060502).
Implementation: `reader\src\EseReader\SortKeys.cs` (`EseSortTable`). Evidence tags: BIN = read in the binary, ORACLE = settled
by comparing with keys LCMapStringEx returned (`verify\sortkey_oracle.py`, `verify\sortkey_all.sh`).

## 1. Summary

- A sort key is four byte runs and a terminator: unicode weights, 01, diacritic weights, 01, case weights, 01, extra
  weights (Far East specials), 01, special weights (punctuation positions), 00.
- Every UTF-16 code unit has one 4-byte weight entry: AW (alphanumeric weight), SM (script member), DW (diacritic
  weight), CW (case weight; its top two bits say how long a contraction starting here may be).
- A locale selects a *sort id* (a GUID; `guidCustomVersion` of GetNLSVersionEx, stored by ESE in the catalog as SortID).
  A sort id may replace weights (a 256-entry page table), add contractions (compression tables), reverse the diacritic
  run (French) and change how some scripts are written.
- The reader's implementation returns the same bytes as Windows for 165 corpora of 307,629 strings (50,758,785 keys):
  one per sort id reachable from a locale name (72 of the table's 75) with the engine's default flags, and 18 flag sets
  on five locales. It also equals 802,306 index keys written by esent.dll (reader\RESULTS.md section 14).

## 2. File layout (BIN: SetupDefaultSortTables 0x180028C20, GetDefaultSortTablesInfo 0x180028F18, GetSortTablesInfo 0x18002897C, MakeSortNode 0x180028874)

Header: four u32 offsets `[16, 0x170010, 0x177468, 0x179F78]`.

| Offset | Content |
|---|---|
| off[0] | weights area, addressed in 4-byte units. The first 0x10000 entries are the default table (one per code unit). Sort-id page tables and their replacement pages also live here. |
| off[1] | casing tables (not used for sort keys) |
| off[2] | two further tables (not used for sort keys) |
| off[3] | sort tables info, below |

Sort tables info at off[3]:

| Field | Meaning |
|---|---|
| u32 version | NLS version (0x00060502) |
| u32 n, n x 36 bytes | sort id entries: GUID (16), u32 flags, u32 compression header index (0xFFFFFFFF = none), u32 page table A, u32 page table B (offsets in 4-byte units into the weights area; 0 = none), u32 casing offset |
| u32 n, n x 4 bytes | expansions: two UTF-16 code units each (730 entries) |
| u32 n, n x 24 bytes | compression headers: u32 offset of this header's tables (in 2-byte words from the end of the headers), u16 lowest and u16 highest code unit that takes part (bytes 4, 6), seven u16 counts of 2..8-unit contractions (bytes 8..20), u16 unused |
| ... | compression tables: entries of 4, 6, 6, 8, 8, 10, 10 words for 2..8 units; the units first, the 4-byte weight last; sorted for binary search |
| u16 n, u16 pad, n x 2 bytes | a word table (not used for sort keys) |
| u16 n, u16 pad, n x 8 bytes | conjoining jamo table (section 5) |
| u16 n, u16 pad, ... | a further table (not used for sort keys) |

Sort id flags (BIN: only these three are read by SortGetSortKey): 0x01 = scripts 0xC0..0xF9 use three-byte unicode
weights (the Chinese sorts), 0x10 = reverse diacritics (id 00000003, French), 0x20 = double compression (id 00000004,
Hungarian). 0x40 (ids 00000005, 00000006) is not read by the sort-key code.

Weight lookup: with a page table `t`, `entry = weights[t[unit >> 8] + (unit & 0xFF)]`; without, `weights[unit]`.
Page table choice (ORACLE; the decompiled field order suggested the opposite): table B when the flags have
NORM_LINGUISTIC_CASING (0x08000000) and B is not 0, else table A. Only the Turkic sort ids 00000022 and 00000023 have B.

## 3. Flags (BIN: InitializeSortInfo 0x180018470)

Case weight mask from `flags & 0x30001` (NORM_IGNORECASE 1, NORM_IGNOREKANATYPE 0x10000, NORM_IGNOREWIDTH 0x20000):
0x30001 -> C6, 0x20001 -> E6, 0x30000 -> DE, 0x20000 -> FE, 0x10001 -> C7, 0x10000 -> DF, 0x00001 -> E7, 0 -> FF.
Other flags: SORT_STRINGSORT 0x1000 (script 6 is written as a symbol), NORM_IGNORESYMBOLS 4, NORM_IGNORENONSPACE 2 (no
diacritic run), LINGUISTIC_IGNORECASE 0x10 and LINGUISTIC_IGNOREDIACRITIC 0x20 (weight 2 instead of the case or
diacritic weight for scripts <= 0x14 and 0x29), SORT_DIGITSASNUMBERS 8 (not implemented; ESE does not use it).
The API refuses some combinations (0x21432, 0x30431, 0x20001 without LCMAP_SORTKEY): nothing to reproduce.

## 4. Per code unit (BIN: SortGetSortKey 0x180047E40, SpecialCaseHandler2 0x180068CA8)

SM > 12 (ordinary):
- contraction first, when the sort id has a compression header and CW has a top bit: 0x40 tries 3 then 2 units, 0x80
  tries 5..2, 0xC0 tries 8..2; every unit must lie in the header's range; the match replaces the weight and consumes the
  units. With flag 0x20, if the first two units have equal weights (mask 0xE7FFFFFF) the match starts at the second unit
  and the weight is written twice.
- unicode run: SM, AW. Diacritic run: DW. Case run: (CW & 0x3F) & mask.
- three-byte scripts (SM 0xA9..0xAF, or 0xC0..0xF9 with sort id flag 0x01): DW goes to the unicode run as a third byte
  and nothing goes to the diacritic run.

SM <= 12:

| SM | Meaning | Output |
|---|---|---|
| 0 | unsortable | nothing (a pair DB40 + DD00..DDEF is skipped whole) |
| 1 | nonspacing mark | DW added (byte wrap) to the previous diacritic weight; its own entry if it is the first |
| 2 | expansion | index = bytes 2..3 of the entry; the two units of expansions[index] are written as ordinary characters; chained while the second is again an expansion |
| 3 | Far East special (repeat and length marks) | takes the unicode weight of the previous character, writes the four extra-weight runs |
| 4 | conjoining jamo | section 5 |
| 5 | extension | unicode run: FD FF AW DW; diacritic 2; case 2 |
| 6 | punctuation with a special weight | special run: BE16 position = ~(unicode bytes / 2) (at least 2), BE16 (AW << 8) + ((DW * 8) | (CW & mask)). With SORT_STRINGSORT: as 7..12 |
| 7..12 | symbols | SM, AW / DW / CW & mask; nothing with NORM_IGNORESYMBOLS |

Feature switches: kernel32 carries newer variants of four details behind velocity features (Feature_FixBug32498229:
the parts of an expansion go through the special cases; 32772476: saturating instead of wrapping nonspacing sums;
32772516 and 32793759: diacritic handling of SM 3). ORACLE: the keys of Windows 10.0.26200 follow the **old** variants in
all four. A Windows build with a switch turned on would report the same NLS version and produce different keys for the
affected strings; the constants at the top of `EseSortTable.Builder` mark the places.

Expansion index out of the table (ORACLE): the Croatian sort (id 00000019) has entries for U+01F1..01F3 whose index
bytes carry compression bits (index 0x4016 with 730 entries). Windows reads past the table without a check, and so does
the reader (bounded by the file).

Output: unicode run; 01; diacritic run without trailing bytes <= 2 (French: leading bytes <= 2 dropped, the rest
back to front; nothing with NORM_IGNORENONSPACE); 01; case run without trailing bytes <= 2 (nothing when
`flags & 0x20001 == 0x20001`); 01; if any SM 3 was seen: the four extra runs, each without its trailing filler
(C6, 03, E4, C5 - `pXWDrop`) and followed by its separator (FF, 02, FF, FF - `pXWSeparator`; with NORM_IGNORENONSPACE
`FF 02` and only the last two runs); 01; special run (nothing with NORM_IGNORESYMBOLS); 00.

## 5. Conjoining jamo (BIN: MapOldHangulSortKey 0x180012BF8, GetJamoIndex, UpdateJamoState)

Up to three units from the current one: a leading consonant (1100..115F, A960..A97C), a vowel (1160..11A7,
D7B0..D7C6), a trailing consonant (11A8..11FF, D7CB..D7FB); a missing leading consonant or vowel is replaced by the
filler (115F, 1160). Each has an 8-byte table entry: flag, indexes L, V, T, extra weight. The maxima give the modern
syllable `0xAC00 + (L * 21 + V) * 28 + T`; with a filler the code unit before it (0x3260 if that is below AC00) and
0x80 added to the first extra weight. If no entry has its flag set, only the first unit is used, with a vowel filler.
Unicode run: the syllable's SM, AW, then `FF x` for the three extra weights (each at least 2); diacritic 2; case 2.

## 6. How ESE uses it

keys.md 2.4. The index's catalog row gives the flags (LCMapFlags), the locale name, the NLS version (Version, high
half) and the sort id (SortID). The reader refuses to build a key when the supplied table's version differs from the
index's (the engine's own rule, FNORMNLSVersionEquals, os/norm.cxx:615-653), when the table lacks the sort id, or when
the catalog records neither.

## 7. Not covered

- Sort ids 00000006, 00000042, 00000049: no locale name of this Windows build maps to them; their tables are read by
  the same code but no key was compared.
- SORT_DIGITSASNUMBERS; LCMAP_UPPERCASE indexes (keys.md 2.4); other NLS versions than 6.5.2.
- CompareStringEx (not needed: the engine compares keys bytewise).
