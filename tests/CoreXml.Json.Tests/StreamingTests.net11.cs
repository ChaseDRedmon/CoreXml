using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Json.Tests;

public sealed partial class StreamingTests
{
    private static partial void AssertJsonAsyncLowering(AsyncMetadataInspector.Summary summary)
    {
        (summary.RuntimeAsyncMethodCount > 0).ShouldBeTrue("Expected runtime-async methods on net11.0 in CoreXml.Json.");
        summary.CompilerAsyncStateMachineCount.ShouldBe(0);
    }
}
