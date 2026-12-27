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
        // .NET 11 target is compiled with runtime-async=on: eligible async Task/ValueTask methods
        // emit MethodImplAttributes.Async (0x2000) rather than compiler AsyncStateMachine structs.
        // ScalarAsyncEnumerator<T> is also hand-written (no async iterator state machines in core).
        (runtimeAsyncMethodCount > 20).ShouldBeTrue($"Expected >20 runtime-async methods on net11.0, observed {runtimeAsyncMethodCount}.");
        compilerAsyncStateMachineCount.ShouldBe(0);
        asyncIteratorStateMachineCount.ShouldBe(0);
        runtimeAsyncMethodNames.Any(name => name.Contains("Serialize", StringComparison.Ordinal) && name.Contains("Async", StringComparison.Ordinal)).ShouldBeTrue();
        runtimeAsyncMethodNames.Any(name => name.Contains("Deserialize", StringComparison.Ordinal) && name.Contains("Async", StringComparison.Ordinal)).ShouldBeTrue();
        runtimeAsyncMethodNames.Any(name => name.Contains("ReadAsync", StringComparison.Ordinal)).ShouldBeTrue();
    }
}
