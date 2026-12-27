using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed partial class RuntimeAsyncVerificationTests
{
    private static partial void AssertCompiledAssemblyAsyncLowering(
        int runtimeAsyncMethodCount,
        int compilerAsyncStateMachineCount,
        int asyncIteratorStateMachineCount,
        HashSet<string> runtimeAsyncMethodNames)
    {
        // .NET 10 target uses conventional compiler-generated state machines and emits zero runtime-async flags.
        _ = runtimeAsyncMethodNames;
        runtimeAsyncMethodCount.ShouldBe(0);
        (compilerAsyncStateMachineCount > 20).ShouldBeTrue($"Expected >20 compiler AsyncStateMachine methods on net10.0, observed {compilerAsyncStateMachineCount}.");
        asyncIteratorStateMachineCount.ShouldBe(0);
    }
}
