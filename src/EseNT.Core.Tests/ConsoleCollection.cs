namespace EseNT.Core.Tests;

/// <summary>Tests that capture the process console run one at a time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ConsoleCollection
{
    /// <summary>The collection name.</summary>
    public const string Name = "Console";
}
