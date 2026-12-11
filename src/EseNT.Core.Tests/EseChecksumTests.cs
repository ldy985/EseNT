using EseNT.Core.Storage;

namespace EseNT.Core.Tests;

/// <summary>
/// Page checksums and single-bit correction on pages of engine-written databases, and on the pages the negative
/// controls damage (one or two flipped bits; the engine corrected some and refused others).
/// </summary>
public class EseChecksumTests
{
    public static TheoryData<string> CleanDatabases() => ["review_values_p4096", "review_values_p16384", "edge_p4096", "review_nopk_p4096"];

    /// <summary>The checksum controls: patches whose regress.json says what the engine did with the damaged page.</summary>
    public static TheoryData<string> Corrected() =>
        [.. TestData.PatchCases().Where(c => c.RegressJson.Contains("\"expectCorrections\"", StringComparison.Ordinal)).Select(c => c.Name)];

    public static TheoryData<string> NotCorrectable() =>
        [.. TestData.PatchCases().Where(c => c.RegressJson.Contains("\"correctSingleBitErrors\"", StringComparison.Ordinal)
            && c.RegressJson.Contains("\"expectError\"", StringComparison.Ordinal)).Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CleanDatabases))]
    public void VerifyPage_EveryPageOfACleanDatabase_IsValid(string database)
    {
        byte[] data = File.ReadAllBytes(TestData.Database(database));
        int pageSize = PageSize(database);
        int verified = 0;
        for (int offset = 2 * pageSize; offset + pageSize <= data.Length; offset += pageSize)
        {
            ReadOnlySpan<byte> page = data.AsSpan(offset, pageSize);
            if (!page.ContainsAnyExcept((byte)0))
            {
                continue; // never written
            }

            uint pgno = (uint)(offset / pageSize) - 1;
            Assert.True(EseChecksum.VerifyPage(page, pgno, pageSize, out string? reason), $"page {pgno}: {reason}");
            verified++;
        }

        Assert.True(verified > 10, $"only {verified} pages");
    }

    [Theory]
    [MemberData(nameof(Corrected))]
    public void TryCorrectPage_SingleBitDamage_RestoresTheCleanPage(string name)
    {
        (byte[] clean, byte[] damaged, uint pgno, int pageSize) = DamagedPage(name);
        Assert.False(EseChecksum.VerifyPage(damaged, pgno, pageSize, out _));
        Assert.True(EseChecksum.TryCorrectPage(damaged, pgno, pageSize, out _, out int count, out string? reason), reason);
        Assert.True(count >= 1);
        Assert.True(clean.AsSpan().SequenceEqual(damaged), "the corrected page differs from the clean page");
        Assert.True(EseChecksum.VerifyPage(damaged, pgno, pageSize, out reason), reason);
    }

    [Theory]
    [MemberData(nameof(NotCorrectable))]
    public void TryCorrectPage_DamageTheEngineRefused_IsRefused(string name)
    {
        (_, byte[] damaged, uint pgno, int pageSize) = DamagedPage(name);
        Assert.False(EseChecksum.VerifyPage(damaged, pgno, pageSize, out string? reason));
        Assert.NotNull(reason);
        Assert.False(EseChecksum.TryCorrectPage(damaged, pgno, pageSize, out _, out _, out reason));
        Assert.NotNull(reason);
    }

    [Fact]
    public void VerifyPage_WrongPageNumber_IsInvalid()
    {
        byte[] data = File.ReadAllBytes(TestData.Database("review_values_p4096"));
        const int PageBytes = 4096;
        ReadOnlySpan<byte> page = data.AsSpan(5 * PageBytes, PageBytes);
        Assert.True(EseChecksum.VerifyPage(page, 4, PageBytes, out _));
        Assert.False(EseChecksum.VerifyPage(page, 5, PageBytes, out string? reason));
        Assert.NotNull(reason);
    }

    private static int PageSize(string name) => int.Parse(name[(name.LastIndexOf("_p", StringComparison.Ordinal) + 2)..], System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The page a checksum control damages: clean and damaged bytes.</summary>
    private static (byte[] Clean, byte[] Damaged, uint Pgno, int PageSize) DamagedPage(string name)
    {
        PatchCase patch = TestData.PatchCases().Single(c => c.Name == name);
        int pageSize = PageSize(patch.Base);
        byte[] data = File.ReadAllBytes(TestData.Database(patch.Base));
        int pageIndex = patch.Patches[0].Offset / pageSize;
        Assert.All(patch.Patches, p => Assert.Equal(pageIndex, p.Offset / pageSize));
        byte[] clean = data.AsSpan(pageIndex * pageSize, pageSize).ToArray();
        byte[] damaged = (byte[])clean.Clone();
        foreach ((int offset, byte[] bytes) in patch.Patches)
        {
            bytes.CopyTo(damaged, offset - (pageIndex * pageSize));
        }

        return (clean, damaged, (uint)pageIndex - 1, pageSize);
    }
}