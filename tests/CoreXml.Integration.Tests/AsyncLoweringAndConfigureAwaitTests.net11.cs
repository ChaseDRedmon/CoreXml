using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Integration.Tests;

public sealed partial class AsyncLoweringAndConfigureAwaitTests
{
    private static partial void AssertAdapterAsyncLowering(string assemblyName, AsyncMetadataInspector.Summary summary)
    {
        (summary.RuntimeAsyncMethodCount > 0).ShouldBeTrue($"Expected runtime-async methods on net11.0 in {assemblyName}.");
        summary.CompilerAsyncStateMachineCount.ShouldBe(0);
    }
}
