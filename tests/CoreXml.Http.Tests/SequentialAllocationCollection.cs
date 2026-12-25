using Xunit;

namespace CoreXml.Http.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SequentialAllocationCollection
{
    public const string Name = "SequentialAllocationTests";
}
