using System.Text.Json;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Records;
using EseNT.Core.Values;

namespace EseNT.Core.Tests;

/// <summary>
/// <see cref="EseCompression.Decompress"/> on stored values taken from engine-written sample databases
/// (Resources\Compression\Compressed.json: the stored bytes as esent.dll wrote them, and the plain bytes; the rows they
/// come from compare equal to the engine's dump).
/// </summary>
public class EseCompressionTests
{
    private static readonly Lazy<(CompressionScheme Scheme, byte[] Stored, byte[] Plain)[]> Snippets = new(() =>
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestData.Resources, "Compression", "Compressed.json")));
        return [.. doc.RootElement.EnumerateArray().Select(e => (
            (CompressionScheme)e.GetProperty("scheme").GetByte(),
            Convert.FromHexString(e.GetProperty("stored").GetString()!),
            Convert.FromHexString(e.GetProperty("plain").GetString()!)))];
    });

    /// <summary>Index into the snippets, with the scheme and stored length for the test name.</summary>
    public static TheoryData<int, CompressionScheme, int> Cases() =>
        [.. Snippets.Value.Select((s, i) => new TheoryDataRow<int, CompressionScheme, int>(i, s.Scheme, s.Stored.Length))];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Decompress_EngineWrittenValue_GivesThePlainBytes(int index, CompressionScheme scheme, int storedLength)
    {
        (CompressionScheme expectedScheme, byte[] stored, byte[] plain) = Snippets.Value[index];
        Assert.Equal(expectedScheme, scheme);
        Assert.Equal(storedLength, stored.Length);
        Assert.Equal(scheme, (CompressionScheme)(stored[0] >> 3));
        Assert.True(plain.AsSpan().SequenceEqual(EseCompression.Decompress(stored)), "decompressed bytes differ");

        // The same through the caller's buffer: the size is known from the header, nothing outside it is written.
        Assert.Equal(plain.Length, EseCompression.GetDecompressedSize(stored));
        byte[] buffer = new byte[plain.Length + 8];
        buffer.AsSpan().Fill(0xA5);
        Assert.Equal(plain.Length, EseCompression.Decompress(stored, buffer.AsSpan(4, plain.Length)));
        Assert.True(plain.AsSpan().SequenceEqual(buffer.AsSpan(4, plain.Length)), "bytes decompressed into a buffer differ");
        Assert.All(buffer[..4].Concat(buffer[^4..]), b => Assert.Equal(0xA5, b));
        if (plain.Length > 0)
        {
            Assert.Throws<ArgumentException>(() => EseCompression.Decompress(stored, new byte[plain.Length - 1]));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        EseCompression.Decompress(stored, buffer);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Snippets_CoverEverySupportedScheme()
    {
        CompressionScheme[] schemes = [.. Snippets.Value.Select(s => s.Scheme).Distinct().Order()];
        Assert.Equal([CompressionScheme.SevenBitAscii, CompressionScheme.SevenBitUnicode, CompressionScheme.Xpress, CompressionScheme.Lz4], schemes);
    }

    /// <summary>Every proper prefix of a stored value is damaged input: refused or decoded, never another exception.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Decompress_TruncatedValue_IsRefusedOrDecoded(int index, CompressionScheme scheme, int storedLength)
    {
        byte[] stored = Snippets.Value[index].Stored;
        Assert.Equal(storedLength, stored.Length);
        for (int length = 0; length < stored.Length; length += Math.Max(1, stored.Length / 64))
        {
            try
            {
                EseCompression.Decompress(stored.AsSpan(0, length));
            }
            catch (EseException)
            {
            }
        }

        Assert.NotEqual(CompressionScheme.None, scheme);
    }

    /// <summary>esent.dll 10.0.26100 has no decoder for these (JET_errDecompressionFailed).</summary>
    [Theory]
    [InlineData(CompressionScheme.Xpress9)]
    [InlineData(CompressionScheme.Xpress10)]
    public void Decompress_SchemeTheEngineDoesNotRead_IsUnsupported(CompressionScheme scheme)
    {
        byte[] stored = [(byte)((byte)scheme << 3), 0, 0, 0, 0];
        Assert.Throws<EseUnsupportedException>(() => EseCompression.Decompress(stored));
    }

    /// <summary>
    /// The scrub marker as CDataCompressor::ErrScrub writes it (header 0x20, then the fill byte): the engine has no data
    /// for it, and in a value a record refers to it is corruption. Scheme 0 and values above 7 do not exist.
    /// </summary>
    [Theory]
    [InlineData(new byte[] { 0x20 })]
    [InlineData(new byte[] { 0x20, 0x6C, 0x6C, 0x6C, 0x6C })] // chSCRUBLegacyLVChunkFill 'l'
    [InlineData(new byte[] { 0x20, 0x4C, 0x4C, 0x4C, 0x4C })] // chSCRUBDBMaintLVChunkFill 'L'
    [InlineData(new byte[] { 0x00, 0x41 })]
    [InlineData(new byte[] { 0x40, 0x41 })]
    [InlineData(new byte[] { 0xF8, 0x41 })]
    public void Decompress_ScrubMarkerOrNoSuchScheme_IsCorrupt(byte[] stored)
    {
        Assert.Throws<EseCorruptException>(() => EseCompression.Decompress(stored));
    }

    [Fact]
    public void Decompress_Empty_IsCorrupt() => Assert.Throws<EseCorruptException>(() => EseCompression.Decompress([]));
}