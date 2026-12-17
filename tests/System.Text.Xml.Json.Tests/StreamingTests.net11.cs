using SystemTextXml.TestSupport;
using Xunit;

namespace SystemTextXml.Json.Tests;

public sealed partial class StreamingTests
{
    private static partial void AssertJsonAsyncLowering(AsyncMetadataInspector.Summary summary)
    {
        Assert.True(summary.RuntimeAsyncMethodCount > 0, "Expected runtime-async methods on net11.0 in System.Text.Xml.Json.");
        Assert.Equal(0, summary.CompilerAsyncStateMachineCount);
    }
}
