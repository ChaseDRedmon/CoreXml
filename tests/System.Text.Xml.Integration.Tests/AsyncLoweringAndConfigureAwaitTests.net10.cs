using SystemTextXml.TestSupport;
using Xunit;

namespace SystemTextXml.Integration.Tests;

public sealed partial class AsyncLoweringAndConfigureAwaitTests
{
    private static partial void AssertAdapterAsyncLowering(string assemblyName, AsyncMetadataInspector.Summary summary)
    {
        Assert.Equal(0, summary.RuntimeAsyncMethodCount);
        Assert.True(summary.CompilerAsyncStateMachineCount > 0, $"Expected compiler async state machines on net10.0 in {assemblyName}.");
    }
}
