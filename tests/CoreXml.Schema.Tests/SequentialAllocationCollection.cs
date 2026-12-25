using Xunit;

namespace CoreXml.Schema.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SequentialAllocationCollection
{
    public const string Name = "SequentialAllocationTests";
}
