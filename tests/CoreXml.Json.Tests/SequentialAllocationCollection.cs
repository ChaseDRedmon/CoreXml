using Xunit;

namespace CoreXml.Json.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SequentialAllocationCollection
{
    public const string Name = "SequentialAllocationTests";
}
