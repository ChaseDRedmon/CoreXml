using CoreXml.Internal.Platform;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed partial class PlatformMultiTargetingLayoutTests
{
    private static partial void AssertExpectedPlatformCapabilities()
    {
        PlatformCapabilities.IsNet11OrGreater.ShouldBeTrue();
        PlatformCapabilities.GetTargetFrameworkProfile().ShouldBe("net11.0");
        (Environment.Version.Major >= 11).ShouldBeTrue($"Expected .NET 11+ runtime, observed {Environment.Version}.");
    }
}
