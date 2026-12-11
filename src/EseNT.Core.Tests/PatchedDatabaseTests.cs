using static EseNT.Cli.Program;

namespace EseNT.Core.Tests;

/// <summary>
/// The negative controls and the format versions: a clean engine-written database with a few bytes changed, and what
/// esent.dll did with the changed file (regress.json): read it, read it after correcting a single-bit error, read it
/// through the shadow catalog, or refuse it.
/// </summary>
[Collection(ConsoleCollection.Name)]
public class PatchedDatabaseTests
{
    public static TheoryData<string> Cases() => [.. TestData.PatchCases().Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(Cases))]
    public void PatchedDatabase_BehavesAsTheEngineDid(string name)
    {
        PatchCase patch = TestData.PatchCases().Single(c => c.Name == name);
        using TempFolder root = TestData.NewTempFolder();
        using TempFolder output = TestData.NewTempFolder();
        patch.WriteTo(root.Path);
        (int exit, string text) = TestData.Run(() => Checks.Regress(Mode.Auto, root.Path, output.Path));
        Assert.True(exit == 0, TestData.Tail(text));
        Assert.Contains("regress: 1 of 1 OK, 0 not OK, total mismatches 0", text);
    }

    [Fact]
    public void Patches_CoverEveryKindOfControl()
    {
        IReadOnlyList<PatchCase> cases = TestData.PatchCases();
        Assert.Equal(25, cases.Count);
        Assert.Contains(cases, c => c.RegressJson.Contains("expectCorrections", StringComparison.Ordinal));
        Assert.Contains(cases, c => c.RegressJson.Contains("expectShadow", StringComparison.Ordinal));
        Assert.Contains(cases, c => c.RegressJson.Contains("EseUnsupportedException", StringComparison.Ordinal));
        Assert.Contains(cases, c => c.RegressJson == "{}" && c.ReadsLikeBase);
    }
}
