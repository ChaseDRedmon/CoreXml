using Xunit;

namespace SystemTextXml.Tests;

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
        Assert.Equal(0, runtimeAsyncMethodCount);
        Assert.True(compilerAsyncStateMachineCount > 20, $"Expected >20 compiler AsyncStateMachine methods on net10.0, observed {compilerAsyncStateMachineCount}.");
        Assert.Equal(0, asyncIteratorStateMachineCount);
    }
}
