using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Integration.Tests;

public sealed partial class AsyncLoweringAndConfigureAwaitTests
{
    private static partial void AssertAdapterAsyncLowering(string assemblyName, AsyncMetadataInspector.Summary summary)
    {
        summary.RuntimeAsyncMethodCount.ShouldBe(0);
        (summary.CompilerAsyncStateMachineCount > 0).ShouldBeTrue($"Expected compiler async state machines on net10.0 in {assemblyName}.");
    }
}
