using Xunit;

namespace CoreXml.CoreWCF.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SequentialAllocationCollection
{
    public const string Name = "SequentialAllocationTests";
}
