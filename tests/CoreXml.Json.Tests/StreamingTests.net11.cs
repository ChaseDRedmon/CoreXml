using CoreXml.TestSupport;
using Xunit;

namespace CoreXml.Json.Tests;

public sealed partial class StreamingTests
{
    private static partial void AssertJsonAsyncLowering(AsyncMetadataInspector.Summary summary)
    {
        Assert.True(summary.RuntimeAsyncMethodCount > 0, "Expected runtime-async methods on net11.0 in CoreXml.Json.");
        Assert.Equal(0, summary.CompilerAsyncStateMachineCount);
    }
}
