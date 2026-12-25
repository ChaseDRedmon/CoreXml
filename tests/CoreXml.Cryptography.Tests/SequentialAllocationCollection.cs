using Xunit;

namespace CoreXml.Cryptography.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SequentialAllocationCollection
{
    public const string Name = "SequentialAllocationTests";
}
