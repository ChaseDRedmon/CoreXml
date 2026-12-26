using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Json.Tests;

public sealed partial class StreamingTests
{
    private static partial void AssertJsonAsyncLowering(AsyncMetadataInspector.Summary summary)
    {
        summary.RuntimeAsyncMethodCount.ShouldBe(0);
        (summary.CompilerAsyncStateMachineCount > 0).ShouldBeTrue("Expected compiler async state machines on net10.0 in CoreXml.Json.");
    }
}
