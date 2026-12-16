using SystemTextXml.TestSupport;
using Xunit;

namespace SystemTextXml.Integration.Tests;

public sealed partial class AsyncLoweringAndConfigureAwaitTests
{
    private static partial void AssertAdapterAsyncLowering(string assemblyName, AsyncMetadataInspector.Summary summary)
    {
        Assert.True(summary.RuntimeAsyncMethodCount > 0, $"Expected runtime-async methods on net11.0 in {assemblyName}.");
        Assert.Equal(0, summary.CompilerAsyncStateMachineCount);
    }
}
