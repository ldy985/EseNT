namespace EseNT.Core.Records;

/// <summary>
/// Compression scheme, the high 5 bits of the first byte of a compressed value (COMPRESSION_SCHEME, src\ese\compression.cxx:502-512;
/// the low 3 bits belong to the 7-bit schemes; maximum 0x1f).
/// </summary>
public enum CompressionScheme : byte
{
    /// <summary>COMPRESS_NONE (compression.cxx:504).</summary>
    None = 0,
    /// <summary>COMPRESS_7BITASCII (compression.cxx:505).</summary>
    SevenBitAscii = 1,
    /// <summary>COMPRESS_7BITUNICODE (compression.cxx:506).</summary>
    SevenBitUnicode = 2,
    /// <summary>COMPRESS_XPRESS (compression.cxx:507).</summary>
    Xpress = 3,
    /// <summary>COMPRESS_SCRUB (compression.cxx:508).</summary>
    Scrub = 4,
    /// <summary>COMPRESS_XPRESS9 (compression.cxx:509).</summary>
    Xpress9 = 5,
    /// <summary>COMPRESS_XPRESS10 (compression.cxx:510).</summary>
    Xpress10 = 6,
    /// <summary>COMPRESS_LZ4 (compression.cxx:511).</summary>
    Lz4 = 7,
}