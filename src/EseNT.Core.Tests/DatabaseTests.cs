using static EseNT.Cli.Program;

namespace EseNT.Core.Tests;

/// <summary>
/// Whole databases written by esent.dll, each read every way the library offers. The engine's own dump (expected.json)
/// is the reference for the values; the other checks compare one way of reading with another.
/// </summary>
[Collection(ConsoleCollection.Name)]
public class DatabaseTests
{
    public static TheoryData<string> Cases() => [.. TestData.DatabaseCases()];

    /// <summary>Rows read whole; with deferred long values; and with deferred long values from plain streams with short reads.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Dump_EveryDatabase_EqualsTheEngineDump(bool lazy, bool streams)
    {
        using TempFolder output = TestData.NewTempFolder();
        (int exit, string text) = TestData.Run(() => Checks.RegressWith(lazy, streams, TestData.DatabaseRoot, output.Path));
        Assert.True(exit == 0, TestData.Tail(text));
        int withDump = TestData.DatabaseCases().Count(c => File.Exists(Path.Combine(TestData.DatabaseRoot, c, "expected.json")));
        Assert.Contains($"regress: {withDump} of {withDump} OK, 0 not OK, total mismatches 0", text);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ReadRows_ProjectionAndDeferredLongValues_EqualMaterializedRows(string database)
    {
        (int exit, string text) = TestData.Run(() => Checks.ProjTest(TestData.Database(database)));
        Assert.True(exit == 0, TestData.Tail(text));
        Assert.Contains("mismatches 0", text);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MakeKey_FindRow_ReadIndex_AgreeWithStoredKeys(string database)
    {
        (int exit, string text) = TestData.Run(() => Checks.KeyTest(TestData.Database(database), TestData.SortTablePath));
        Assert.True(exit == 0, TestData.Tail(text));
        Assert.Contains("mismatches 0", text);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MakeKey_WithoutSortTable_AgreesOrRefuses(string database)
    {
        (int exit, string text) = TestData.Run(() => Checks.KeyTest(TestData.Database(database)));
        Assert.True(exit == 0, TestData.Tail(text));
        Assert.Contains("mismatches 0", text);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void FindRows_ByIndexOrScan_EqualsAFullScan(string database)
    {
        (int exit, string text) = TestData.Run(() => Checks.FindTest(TestData.Database(database), TestData.SortTablePath));
        Assert.True(exit == 0, TestData.Tail(text));
        Assert.Contains("mismatches 0", text);
    }

    [Fact]
    public void LogRecordTable_ClassifiesEveryRecordType()
    {
        (int exit, string text) = TestData.Run(() => Main(["lrtyp"]));
        Assert.Equal(0, exit);
        Assert.True(text.Split('\n').Length > 100, TestData.Tail(text));
    }

    [Fact]
    public void EngineKeys_EveryIndexKeyIsRebuilt()
    {
        (int exit, string text) = TestData.Run(() => Checks.KeyTest(TestData.Database(TestData.EngineKeys), TestData.SortTablePath));
        Assert.True(exit == 0, TestData.Tail(text));
        // Every key type and index kind of review\UniKeys: none may be left out.
        Assert.Contains("secondary indexes 50 (0 with keys not rebuilt)", text);
    }
}
