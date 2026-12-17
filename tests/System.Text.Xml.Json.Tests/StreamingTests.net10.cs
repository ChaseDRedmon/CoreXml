using SystemTextXml.TestSupport;
using Xunit;

namespace SystemTextXml.Json.Tests;

public sealed partial class StreamingTests
{
    private static partial void AssertJsonAsyncLowering(AsyncMetadataInspector.Summary summary)
    {
        Assert.Equal(0, summary.RuntimeAsyncMethodCount);
        Assert.True(summary.CompilerAsyncStateMachineCount > 0, "Expected compiler async state machines on net10.0 in System.Text.Xml.Json.");
    }
}
