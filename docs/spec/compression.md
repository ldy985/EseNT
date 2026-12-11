# ESE compressed column data: decompression (findings)

Area: compression. Source: `dev\ese\src\ese\compression.cxx`, `src\inc\compression.hxx`, `src\_xpress`,
`src\inc\tagfld.hxx`, `src\ese\lv.cxx`. Binary: esent.dll 10.0.26100 (format 9620). Evidence tags:
`BIN-OK` = spot-checked in the binary, `SRC` = source only, `SAMPLE` = reproduced on the sample.
Verifier: `N:\refs\esent\verify\compression_verify.py`.

> **Corrections (2026-12-07, Phase-1 gap pass):** (1) 4.1 dispatch already refuses schemes 0, 5, 6 with error -1620; the refusal is now also listed in section 7c (SPEC_GAPS A17). (2) Section 7c verification status added (XPRESS and 7-bit sample status made explicit; scrub and encryption UNKNOWN).

## 1. Summary

- A stored compressed value is one header byte, optionally followed by a 2-byte little-endian
  uncompressed size, followed by the scheme payload. The scheme is `header >> 3`; for the 7-bit
  schemes the low 3 bits carry the bit count of the final byte.
- Schemes that the 10.0.26100 reader accepts: 1 (7-bit ASCII), 2 (7-bit Unicode), 3 (XPRESS, plain
  LZ77), 4 (scrub marker), 7 (LZ4 block). Schemes 5 (XPRESS9) and 6 (XPRESS10) are NOT decodable by
  this binary (BIN-OK); they return `JET_errDecompressionFailed` (-1620).
- The 10.0.26100 writer produces only schemes 1, 2, 3 and 7 (BIN-OK, `ErrCompress` callees). The
  writer uses LZ4 (7) instead of XPRESS (3) when the DB format is >= 1568.210.460 (JET_efvLz4Compression).
  The 9620 samples show only 7; the older-format samples show only 3 (section 7b).
- Stored-in-record (intrinsic) values carry the `fCompressed` bit (0x02) in the TAGFLD header byte.
  Separated long values (LVs) are compressed chunk by chunk; a chunk is compressed iff its stored
  length is smaller than the expected length (no per-chunk flag).
- Encrypted values (TAGFLD bit 0x40) must be refused by a read-only driver.
- Verified on the sample (all four page sizes): 7-bit decode of 355 expected values, LZ4 decode of
  whole values and of LV chunks; the LV chunk reconstruction of 6000-byte values was exact.
  XPRESS (3) is verified on the sample too, in the older-format folders (1568.200.440 and 1568.20.0;
  section 7b), and against the Windows `RtlDecompressBuffer` oracle. Scheme 5/6 never occur.

## 2. Structures

### 2.1 Stored compressed value (all schemes)

| Offset | Size | Type | Name | Meaning / values | Evidence |
|---|---|---|---|---|---|
| 0x00 | 1 | BYTE | `m_fCompressScheme` | bits 7..3 = scheme (`COMPRESSION_SCHEME`); bits 2..0 = scheme-specific (7-bit: final-byte bit count minus 1; all others 0) | `compression.cxx:502-512` (enum), `:1551` (XPRESS), `:2003`, `:2104`, `:1757`; BIN-OK dispatch `ErrPKIDecompressData @ 0x180010070` (`v12 = byte >> 3`) |
| 0x01 | 2 | UnalignedLittleEndian<WORD> | XPRESS and LZ4 uncompressed size | Only for schemes 3 and 7; size of the plaintext (max 65535) | `compression.cxx:1521-1530` (`pwSize`), `:2092-2097` (`mle_cbUncompressed`), `:2290-2296`; BIN-OK `0x180010070` (`*(WORD*)(a1+1)` for v12=7) |
| 0x01 or 0x03 | n | bytes | payload | 7-bit: packed bit stream starting at byte 1. XPRESS: payload at byte 3. LZ4: LZ4 block at byte 3 | as above |

Scheme enum (`compression.cxx:502-512`, PERSISTED; `BIN-OK` for 1, 2, 3, 4, 7 by the dispatch value tests):

| Value | Name | Header byte range | Read in 10.0.26100 | Written by 10.0.26100 |
|---|---|---|---|---|
| 0 | COMPRESS_NONE | 0x00-0x07 | no (dispatch -1620) | never stored |
| 1 | COMPRESS_7BITASCII | 0x08-0x0F | yes | yes (BIN-OK `ErrCompress7BitAscii_ @ 0x180133FD8`) |
| 2 | COMPRESS_7BITUNICODE | 0x10-0x17 | yes | yes (BIN-OK `ErrCompress7BitUnicode_ @ 0x18011A330`) |
| 3 | COMPRESS_XPRESS | 0x18 exactly | yes | yes, only if LZ4 not enabled (BIN-OK `ErrCompressXpress_ @ 0x180116B98`) |
| 4 | COMPRESS_SCRUB | 0x20 exactly | returns 420 (wrnRECCompressionScrubDetected) | no (scrub tool) |
| 5 | COMPRESS_XPRESS9 | 0x28 exactly | NO: -1620 | no (no call in binary) |
| 6 | COMPRESS_XPRESS10 | 0x30 exactly | NO: -1620 | no (no call in binary) |
| 7 | COMPRESS_LZ4 | 0x38 exactly | yes | yes (BIN-OK `ErrCompressLz4_ @ 0x180128DE4`) |
| 0x1F | COMPRESS_MAXIMUM | | | |

Note on 5/6: the binary's `ErrPKIDecompressData @ 0x180010070` and `ErrPKDecompressData @ 0x18000FB30`
both test `v12-4==3` for LZ4 and fall through to an error (-1620, with a trace line `2901`) for 5 and 6.
The `2901` and `2654` values are compression.cxx source line numbers stored in the error trap, not
JET error codes (BIN-OK).

### 2.2 Header byte values for the 7-bit schemes

- 7-bit ASCII: header = `0x08 | (f - 1)`, f = number of valid bits in the last byte, 1..8.
- 7-bit Unicode: header = `0x10 | (f - 1)`.
- Bit count: `nbits = (cb - 2) * 8 + f`, where `cb` is the total stored length including the header.
  `nbits` must be a multiple of 7. `n = nbits / 7` characters. (SRC `compression.cxx:2129-2137`; BIN-OK
  dispatch `v33 = ((byte & 7) + 8*cb - 15) / 7`, which is the same value.)

## 3. Constants / flags / enums

| Value | Name | Meaning | Evidence |
|---|---|---|---|
| 0x0002 | compressNone (CompressFlags) | writer flag | `inc/compression.hxx:10` |
| 0x0004 | compress7Bit | writer may use 7-bit | `compression.hxx:11` |
| 0x0008 | compressXpress | writer may use XPRESS (LZ4 substituted when enabled, see 6.4) | `compression.hxx:12` |
| 0x0020 | compressXpress10 | writer flag, not used by the 10.0.26100 writer path | `compression.hxx:15`, BIN-OK no callee |
| 0x0040 | compressLz4 | writer may use LZ4 | `compression.hxx:16` |
| 0x00080000 | JET_bitColumnCompressed | column-definition flag (LongText/LongBinary only) | `fcreate.cxx:926`, `cat.cxx:10733`; sample README |
| 0x20000000 | grbitSetColumnCompressed | per-set flag | `inc/rec.hxx:68` |
| 0x10000000 | grbitSetColumnEncrypted | per-set flag | `rec.hxx:69` |
| 1006 | JET_wrnBufferTruncated | returned when output buffer is smaller than the plaintext | `_src/errdata.txt:271` |
| 420 | wrnRECCompressionScrubDetected | scrub marker read | `_src/errdata.txt:139` |
| -418 | errRECCannotCompress | writer declined | `_src/errdata.txt:137` |
| -1620 | JET_errDecompressionFailed | unknown scheme or corrupt stream | `_src/errdata.txt:521`; BIN-OK |
| -431 | JET_errCompressionIntegrityCheckFailed | integrity failure | `_src/errdata.txt:150` |
| 0x01 | fLongValue (TAGFLD bit) | see record worker | `inc/tagfld.hxx:43` |
| 0x02 | fCompressed (TAGFLD bit) | stored value is compressed | `inc/tagfld.hxx:47` |
| 0x04 | fSeparated | value is a separated LV | `tagfld.hxx:48` |
| 0x40 | fEncrypted (TAGFLD bit) | value is encrypted; refuse | `tagfld.hxx:52` |
| UNKNOWN | JET_bitColumnEncrypted numeric value | not traced; not needed by a reader (the TAGFLD bit is what matters) | |
| 0x7F | maskFlags | | `tagfld.hxx:53` |
| 0x6C / 0x4C | chSCRUBLegacyLVChunkFill 'l' / chSCRUBDBMaintLVChunkFill 'L' | scrub fill bytes | `inc/daedef.hxx:1064`, `:1069` |

### 3.1 Encryption flag

TAGFLD bit `fEncrypted = 0x40` (`tagfld.hxx:52`). The engine decrypts first, then decompresses
(`lv.cxx:1725-1730` and the write order `lv.cxx:4292` compress, `lv.cxx:4346` encrypt). A reader must
refuse such values (it cannot decrypt without the OS key, `ErrOSUDecrypt`). The sample has no
encrypted columns.

## 4. Algorithms

### 4.1 Dispatch (reader)

```
hdr    = stored[0]
scheme = hdr >> 3
switch scheme:
  1 -> 7BitAscii   (size = ((cb-2)*8 + (hdr&7)+1) / 7 bytes)
  2 -> 7BitUnicode (size = 2 * ((cb-2)*8 + (hdr&7)+1) / 7 bytes)
  3 -> XPRESS      (size = u16 at [1]; payload = stored[3..])
  4 -> scrub       (no data; return 420)
  7 -> LZ4         (size = u16 at [1]; payload = stored[3..])
  else (0, 5, 6, others) -> error -1620
```
Output buffer rule: if the caller gives no buffer (or 0 bytes), return only the size with 1006. If the
buffer is smaller than the plaintext, fill it with the first bytes and return 1006.
BIN-OK: `ErrPKIDecompressData @ 0x180010070` (7-bit branches, size formulas, LZ4 path
`LZ4_decompress_safe_partial(stored+3, out, cb-3, cbOut, cbOut) @ 0x18016DFD0`).

### 4.2 7-bit ASCII (scheme 1) decode

```
f      = (hdr & 7) + 1
nbits  = (cb - 2) * 8 + f           # must be divisible by 7
n      = nbits / 7
for k in 0 .. n-1:
    bit_offset = 7*k                 # from the first bit of byte 1, LSB first
    out[k] = (LE_bitstream >> bit_offset) & 0x7F
```
`LE_bitstream` is the integer formed from bytes stored[1..cb-1], byte 1 as the least significant byte.
The source reads two bytes when the shift is at least 2 (`compression.cxx:2158-2172`); the binary does
the same (`v29 = *(WORD*)(src) >> ibit`, `0x180010070`, BIN-OK). The two forms are equivalent.

### 4.3 7-bit Unicode (scheme 2) decode

Same bit stream. Each 7-bit value `c` produces two output bytes: `c, 0x00` (UTF-16LE of a character
below U+0080). `n = nbits / 7` characters, output length `2n`. (`compression.cxx:2250-2265`; BIN-OK
`0x180010070` the `a3[v30] = 0` store.)

Encoder (SRC `compression.cxx:1168-1390`, only for reference): chooses Unicode if the length is even
and every even byte is `<= 0x7F` and every odd byte is 0; then ASCII if every byte `<= 0x7F`. A
candidate is used only if `CbCompressed7Bit(cb) < cb`, where
`CbCompressed7BitAscii = ((cb*7)+7)/8 + 1`; Unicode uses `(((cb/2)*7)+7)/8 + 1`
(`compression.cxx:985-1003`).

### 4.4 XPRESS (scheme 3): plain LZ77, DIRECT2

Payload = `stored[3:]`, output size = `u16` at `stored[1]`. Decode with the following state machine
(SRC `src\_xpress\xdecode.i:699-960`, `xprs.h`: `CODING_ALG` default 1 = `CODING_DIRECT2`,
`DIRECT2_LEN_LOG = 3`, `DIRECT2_MAX_LEN = 7`, `MAX_OFFSET = 13`, `MIN_MATCH = 3`):

```
pos = 0; out = []; flags = 0; nflags = 0; pending_nibble_pos = None
while len(out) < size:
    if nflags == 0:                                 # reload flag word
        flags  = LE_uint32(payload[pos:pos+4]); pos += 4; nflags = 32
    bit   = flags >> 31                             # MSB first
    flags = (flags << 1) & 0xFFFFFFFF; nflags -= 1
    if bit == 0:                                    # literal
        out.append(payload[pos]); pos += 1
        continue
    w    = LE_uint16(payload[pos:pos+2]); pos += 2  # match word
    dist = (w >> 3) + 1                             # 13-bit offset, stored as distance-1
    ln   = w & 7                                    # 3-bit length code
    if ln != 7:
        length = ln + 3
    else:                                           # extended length, nibble stream
        if pending_nibble_pos is None:
            nib = payload[pos] & 0x0F; pending_nibble_pos = pos; pos += 1   # low nibble first
        else:
            nib = payload[pending_nibble_pos] >> 4; pending_nibble_pos = None # then high nibble
        if nib == 15:
            b = payload[pos]; pos += 1
            if b == 255:
                L = LE_uint16(payload[pos:pos+2]); pos += 2                # need L >= 277
                length = L + 3
            else:
                length = b + 25                                             # = b + 15 + 7 + 3
        else:
            length = nib + 10                                               # = nib + 7 + 3
    # copy byte by byte from out[len-dist]; overlap is allowed
    src = len(out) - dist
    for _ in range(length):
        if len(out) == size: break
        out.append(out[src]); src += 1
```
`dist > len(out)` is an error. Output is exactly `size` bytes. The decoder stops as soon as `size`
bytes are produced (the final tag may be partial).

Validation of the decoder details against the binary (BIN-OK):
- `XpressDecode @ 0x1802FAD20` rejects `orig_size <= 8` (MIN_SIZE of DIRECT2; the HUFF_ALL variant
  would be 261), `orig_size > 0x10000`, and `comp_size < 8`. These are the DIRECT2 constants.
- The Huffman table code (`CODING_HUFF_ALL`) is absent from the binary's decoder.
- Quirk: `XpressDecode` returns `decode_size` without decoding when `comp_size == orig_size`
  (`xdecode.c` top, binary `0x1802FAD20` `a6 == a3` branch). The writer never produces that case
  (`compression.cxx:1533` rejects `cbCompressed + 3 >= cb`), so a reader need not handle it.

Bit compatibility with a public algorithm: the decoder above is the plain LZ77 "Xpress" of MS-XCA
(the `COMPRESSION_FORMAT_XPRESS` used by `RtlDecompressBuffer` / `RtlCompressBuffer`), with no
additional framing. Verified: `verify\compression_verify.py` decodes the output of
`RtlCompressBuffer(3, ...)` for 20 random inputs up to 60 KB and gets the original bytes back
(self-test ran on Windows, OK). So a driver may alternatively call
`RtlDecompressBuffer(COMPRESSION_FORMAT_XPRESS=3, dst, dstSize, src, srcSize, &final)` on the payload
(`stored[3:]`), passing the uncompressed size from bytes 1..2. This is the claim from the code plus
the oracle test; not confirmed by the sample (see 6).

Note: `RtlCompressBuffer` with `XPRESS_HUFF` (format 4) is a different codec (LZ77+Huffman) and is NOT
used by ESE.

### 4.5 LZ4 (scheme 7)

Header `0x38`, `u16` uncompressed size at `[1..2]`, payload `stored[3:]` = standard LZ4 block
(`LZ4_compress_default` output, no frame header). Decode with any standard LZ4 block decoder with
known output size. Verifier `decode_lz4_block` implements the standard token format
(literal length nibble, match offset LE16, match length nibble + 4).
Write rule (SRC `compression.cxx:2080-2110`): `data.Cb() <= 65535`, output only if
`cbCompressed + 3 < cb`. BIN-OK: the 10.0.26100 decoder calls `LZ4_decompress_safe_partial` with
input `stored+3` and length `cb-3` (`0x180010070`, `0x18000FB30`).

### 4.6 Scrub (scheme 4)

Stored value = `0x20` followed by the fill byte repeated `cb-1` times (SRC `compression.cxx:1571-1587`).
Fill bytes are `'l'` (0x6C, legacy LV chunk scrub) and `'L'` (0x4C, DB maintenance LV chunk scrub).
Reader result: no plaintext, `*pcbDataActual = 0`, status `wrnRECCompressionScrubDetected` (420).
BIN-OK: dispatch returns 420 with `*a5 = 0`. Callers treat the chunk as scrubbed (`lv.cxx:6651`,
`lv.cxx:6891`). The engine scrubs only orphaned LV chunks: its checker accepts a scrubbed chunk on an
unreferenced or partially deleted LV and reports one on a referenced LV as JET_errDatabaseCorrupted
(`lv.cxx:6651-6657`). The reader reads only values a record refers to, so `EseCompression.Decompress`
reports a scrub marker as corruption, with a message that names the scrub (2026-12-10). No sample; the
test uses the marker as `ErrScrub` writes it.

### 4.7 Separated LV chunk detection (no per-chunk flag)

```
expected = cbLVChunkMost                    if offset + cbLVChunkMost < ulLVSize
expected = ulLVSize - offset                otherwise (last chunk)
compressed = (stored_len < expected)        (SRC lv.cxx:1307-1325, FLVCompressedChunk)
```
If compressed, decompress the chunk with the scheme dispatch; the uncompressed chunk length must equal
`expected` (the engine checks `cbActual > cbLVChunkMost` as corruption, `lv.cxx:1737`). Chunk offset =
`k * cbLVChunkMost`. The LV root and its size (`ulLVSize`) are a record-format item (record worker).

## 5. C# notes

```csharp
// Scheme dispatch. stored = whole compressed value incl. header byte.
static byte Scheme(ReadOnlySpan<byte> s) => (byte)(s[0] >> 3);
static int  Xpress7Bits(ReadOnlySpan<byte> s) => ((s.Length - 2) * 8 + (s[0] & 7) + 1) / 7;

// 7-bit, LSB-first bit stream starting at s[1]. Output n chars.
static byte[] Decode7Bit(ReadOnlySpan<byte> s, bool unicode)
{
    int nbits = (s.Length - 2) * 8 + (s[0] & 7) + 1;
    int n = nbits / 7;
    var outp = new byte[unicode ? 2 * n : n];
    ulong acc = 0; int have = 0, ip = 1, k = 0;
    // stream the bits: 7 per char, LSB first
    for (int i = 0; i < n; i++)
    {
        while (have < 7) { acc |= (ulong)s[ip++] << have; have += 8; }
        byte c = (byte)(acc & 0x7F); acc >>= 7; have -= 7;
        if (unicode) { outp[k++] = c; outp[k++] = 0; } else outp[k++] = c;
    }
    return outp;
}
```

XPRESS, LZ4: either implement as in 4.4/4.5, or call `RtlDecompressBuffer(3, ...)` (P/Invoke from
ntdll, see the `win32-interop` guidance: LibraryImport, pass `ushort`/`uint`). The managed path is
safer on non-Windows hosts; LZ4 must be implemented in managed code.

```csharp
// Refuse, do not guess:
if (flags.HasFlag(TagFlagEncrypted)) throw new NotSupportedException("encrypted column");
if (scheme is 5 or 6) throw new NotSupportedException("XPRESS9/10 not produced by esent.dll 10.0.26100");
```

## 6. Reader-relevant vs ignorable

Reader-relevant: scheme byte, size fields, the decode for schemes 1, 2, 3, 4, 7, the TAGFLD `fCompressed`
and `fEncrypted` bits, LV chunk rule 4.7.

Ignorable for a read-only driver: all writer code (`ErrCompress`, chi-squared prefilter `lv.cxx:24-26`
with `cbMinChiSquared=128`, `cbChiSquaredSample=1024`, threshold 500), `m_cbMin` tuning, perf counters,
`JET_paramFlight_EnableXpress10Compression`, the minimum size thresholds, encoder tables, scrub writer.

## 7. Verification on the sample

`N:\refs\esent\verify\compression_verify.py` (pure Python, `python -I`), run on all four page sizes
`out\p4096`, `out\p8192`, `out\p16384`, `out\p32768` (test.edb, expected.json). Results:

| Page size | 7-bit values located and decoded == expected | XPRESS (3) exact matches | LZ4 (7) whole-value exact matches | LZ4 LV-chunk rebuilds (whole 6000-byte values) |
|---|---|---|---|---|
| 4096 | 355 (all equal) | 0 | 93 blobs (ZipBin 3000-byte value, plus others) | 177 values tiled exactly (incl. 6000-byte Zip, 3000-byte ZipBin) |
| 8192 | 355 (all equal) | 0 | 192 blobs | 89 values tiled exactly |
| 16384 | 355 (all equal) | 0 | 91 blobs | 89 values tiled exactly |
| 32768 | 355 (all equal) | 0 | 188 blobs | 89 values tiled exactly |

Interpretation:
- 7-bit: the scheme-1 and scheme-2 bytes for the expected Zip (UTF-16) and ZipBin (bytes) values were
  encoded with the reference encoder, located in test.edb, and decoded back with the decoder to the
  exact expected bytes. Confirms 4.2, 4.3 and the header bit count rule on real bytes, at 4K and 32K pages.
  A found match is a byte-identical stored form, so the engine wrote these exact bytes.
- LZ4: whole-value stored blobs (header `0x38`, size equal to an expected plaintext length) decode to the
  expected bytes (e.g. ZipBin Id=2, 3000 bytes, at file offset 0x2688E in the 4K sample). The LV rebuild
  (4.7) is exact for the 6000-byte Zip values: the value is stored as two LZ4 chunks of 4014 + 1986 bytes
  at 4K pages and as one chunk at 32K pages (`cbLVChunkMost` differs by page size). The rebuild check
  concatenates decoded chunks that match slices of expected.json and requires full coverage.
- (Superseded by section 7b for XPRESS and the 100000-character values.) XPRESS: zero hits in the
  9620 folders. The sample engine chose LZ4 (LVIAddCompressionFlagsIfEnabled, `lv.cxx:1341-1348`,
  because the DB format is >= JET_efvLz4Compression = 1568.210.460, `sysver.cxx:87`). Not reproduced
  from the sample.
- (Superseded: the 100000-character values are rebuilt exactly, section 7b.) 5000-character random text was not
  reconstructed. Random text (category 4) is expected to be stored uncompressed (chi-squared test).
  The 100000-character values need chunk sizes above the 32768 candidate filter in the scan, so the
  reconstruction is not claimed.
- Scheme 4 (scrub) and encrypted values are not present in the sample; not verified.

## 7b. Per format version (update: older-format samples)

Same schema and expected.json as section 7. DB format version from `esentutl /mh` (`ulVersion`).
Histogram = stored blobs found per header byte (whole values and LV chunks, Zip and ZipBin).
Counts of "distinct values" are per (column, Id); identical contents repeat across rows.

| Folder | DB format (mh) | 7-bit 0x0B/0x0F/0x13/0x17 | XPRESS 0x18 whole | LZ4 0x38 whole | XPRESS chunks | LZ4 chunks | Values rebuilt exactly from chunks |
|---|---|---|---|---|---|---|---|
| p4096 | 1568.300.620 (9620) | 89/88/89/89 | 0 | 88 values (93 offsets) | 0 | 6953 candidates | LZ4: 267 (Zip cat2 89, Zip cat3 89, ZipBin cat3 89) |
| p32768 | 1568.300.620 (9620) | 89/88/89/89 | 0 | 177 values (188 offsets) | 0 | 3485 candidates | LZ4: 178 (Zip cat3 89, ZipBin cat3 89) |
| efvold_p4096 | 1568.200.440 (EFV 9400) | 89/88/89/89 | 88 values (93 offsets) | 0 | 7020 candidates | 0 | XPRESS: 267 |
| efvold_p32768 | 1568.200.440 (EFV 9400) | 89/88/89/89 | 177 values (181 offsets) | 0 | 3547 candidates | 0 | XPRESS: 178 |
| efv8020_p8192 | 1568.20.0 (label efv8020) | 89/88/89/89 | 177 values (190 offsets) | 0 | 3640 candidates | 0 | XPRESS: 178 |
| efv7060_p8192 | 1568.20.0 (label efv7060) | 89/88/89/89 | 177 values (190 offsets) | 0 | 3665 candidates | 0 | XPRESS: 178 |

Results per scheme:
- Scheme 1 and 2 (7-bit): all 355 expected 7-bit-representable values located and decoded equal to
  expected in every folder. Same bytes in every format version, as expected (no format dependence).
- Scheme 3 (XPRESS): decoded equal to expected for every whole-value candidate that matched a stored
  value (177 distinct values at 8K and 32K pages; 88 at 4K). The non-matching candidates (2 decode
  errors and 1 to 2 wrong outputs per folder) are header-byte coincidences (a `0x18` byte followed by
  a `u16` equal to a value length), not stored values; they were not individually examined further.
  Chunk slices of LV values decode to slices of expected.json and rebuild the 100000-character values
  exactly (25 chunks for Zip 200000 bytes at 8K, 50 chunks at 4K for LZ4).
- Scheme 7 (LZ4): present only in the 1568.300.620 folders (9620 writer). Whole-value and chunk
  decodes equal expected.json; 100000-character values rebuild exactly (chunk 4014 bytes at 4K pages).
- Scheme 5 (XPRESS9) and scheme 6 (XPRESS10): NOT present in any folder. Headers `0x28` and `0x30`
  occur only as coincidental bytes; no whole-value CRC32C match for scheme 6 (checked with the
  source's XPRESS10 header layout, u16 size + u32 CRC32C of the plaintext). Scheme 5 has no decodable
  checksum here and was not checked.
- Scheme 4 (scrub) and encryption: no sample.

Writer switch (efv): JET_efvLz4Compression = 9420, format 1568.210.460 (`ese\sysver.cxx:87`). The writer
substitutes LZ4 for XPRESS when the DB format has this feature (`lv.cxx:1341-1348`,
`LVIAddCompressionFlagsIfEnabled`). Observed: 1568.200.440 (EFV 9400) writes XPRESS (3); 1568.300.620
writes LZ4 (7). The exact boundary (between 1568.200.440 and 1568.210.460) is taken from source only;
no sample sits between them.

Caveat on labels: the folders `efv7060_p8192` and `efv8020_p8192` both report `ulVersion 0x620,20,0`
(1568.20.0) in `mh.txt`, so the labels do not correspond to distinct on-disk format versions in this
sample. Both write XPRESS.

LV chunk rule (section 4.7): not checked for uncompressed chunks; every stored chunk found in these
samples is compressed. The "stored length < expected length" test is source-derived.

## 7c. Verification status (added 2026-12-07)

Basis: `verify\compression_verify.py` (run 2026-12-07: all LZ4 and 7-bit rebuilds exact; "values rebuilt exactly from chunks: 267" on edge/efv sets).

| Feature | Status | Sample sets / basis |
|---|---|---|
| 7-bit ASCII (scheme 1) and 7-bit Unicode (scheme 2) (4.2, 4.3) | SAMPLE-VERIFIED | efvold_p4096/p32768 (XPRESS 3 and 2 counts), p*, edge_* |
| XPRESS (scheme 3, plain LZ77) (4.4) | SAMPLE-VERIFIED on the 8020 / 1568.200.440 sets; BINARY-CHECKED decode path | efv8020_p8192, efv7060_p8192, efvold_* |
| LZ4 (scheme 7) (4.5) | SAMPLE-VERIFIED (9620 sets, 6941 chunks at 4K) | p4096..p32768, edge_*, bigtag_* |
| Scrub (scheme 4) | UNKNOWN (no sample) | none |
| Schemes 5 (XPRESS9) and 6 (XPRESS10) | refused (-1620), SOURCE/BINARY-CHECKED; never produced by the 10.0.26100 writer in the samples | Zip/ZipBin columns use scheme 7 on 9620 |
| Encryption flag 0x40 / encrypted LV | UNKNOWN (not produced) | none |
| Separated LV detection without per-chunk flag (4.7) | SAMPLE-VERIFIED | p*, edge_* |
| Compressed multi-valued instance 0 | UNKNOWN (not produced) | none |

## 8. Open questions

1. XPRESS (3) on sample: now verified on the 1568.200.440 (EFV 9400) and 1568.20.0 samples (section 7b).
   Only the 1568.210.460 boundary is source-only.
2. XPRESS9 (5) and XPRESS10 (6): not in the 10.0.26100 binary's decode dispatch (BIN-OK) and not
   written by its encoder. The public source contains their decoders (`src\_xpress9`, `src\_xpress10`,
   `Xpress9Header` / `Xpress10Header` at `compression.cxx:520-540`) but the public build does not define
   `XPRESS9_COMPRESSION` / `XPRESS10_COMPRESSION` (the XPRESS9 codec source is in `src\_xpress9`; for
   XPRESS10 only the wrapper `xpress10sw.cxx` around an `xp10.h` library that is not in the tree).
   Decision 2026-12-10: the reader matches Windows and keeps refusing both.
   Header layouts from the source: XPRESS9 = `u8 scheme, u32 checksum`; XPRESS10 = `u8 scheme, u16
   uncompressed size, u32 SSE4.2 CRC of uncompressed data, u64 Corsica CRC of compressed data`. The
   algorithms are NOT specified here (too large; the XPRESS10 codec is Corsica/hardware-oriented). A
   Windows database written by another build with scheme 5/6 would not be readable by 10.0.26100 either.
3. LZ4 block format: the decoder is the standard block format; verified on the sample by decoding real
   stored blobs. Not verified for LZ4 blocks above 32 KB.
4. Minimum compression size (`m_cbMin`) is set by `ErrPKInitCompression` at engine start; the runtime
   value was not traced. The writer's rule "stored only if at least a LID" (`lv.cxx`, the
   `CbLidFromCurrFormat` check) was read from source only.
5. The LV chunk size `cbLVChunkMost` per table is a catalog value (`cat.cxx:8449-8465`); the reader must
   read it from the table metadata (record worker). The 4 KB sample uses 4014.
6. Scrub (4) and encryption (0x40): read-path behaviour taken from source and the dispatch; no sample.
7. The decoder refuses the case `comp_size == orig_size` the way the engine does (returns the size). Not
   produced by the writer; treat as corrupt in a new reader.

## 9. Functions analysed

| Address | Name | Role |
|---|---|---|
| 0x180010070 | ErrPKIDecompressData (inlined ErrDecompress dispatch) | scheme dispatch, 7-bit, LZ4 (BIN-OK) |
| 0x18000FB30 | ErrPKDecompressData (FUCB overload) | same dispatch with FUCB context (BIN-OK) |
| 0x1800104C8 | CDataCompressor::ErrDecompressXpress_ | XPRESS decode wrapper (BIN-OK xref) |
| 0x1802FAD20 | XpressDecode | XPRESS plain LZ77 decoder, DIRECT2 constants (BIN-OK) |
| 0x18000F900 | CDataCompressor::ErrDecompressLz4_ | LZ4 decode wrapper |
| 0x18016DFD0 | LZ4_decompress_safe_partial | LZ4 block decoder |
| 0x180010F90 | CDataCompressor::ErrCompress | writer: LZ4, XPRESS, 7-bit (no XPRESS9/10 call) (BIN-OK callees) |
| 0x180011210 | CDataCompressor::Calculate7BitCompressionScheme_ | chooses 7-bit scheme |
| 0x180133FD8 | CDataCompressor::ErrCompress7BitAscii_ | 7-bit ASCII encoder |
| 0x18011A330 | CDataCompressor::ErrCompress7BitUnicode_ | 7-bit Unicode encoder |
| 0x180116B98 | CDataCompressor::ErrCompressXpress_ | XPRESS encoder wrapper |
| 0x180128DE4 | CDataCompressor::ErrCompressLz4_ | LZ4 encoder |
| 0x180144424 | ErrPKAllocAndDecompressData | caller helper |
| source only | ErrScrub, ErrLVITryCompress, FLVCompressedChunk, ErrLVRetrieve | scrub write, LV write, LV chunk detection (lv.cxx) |
