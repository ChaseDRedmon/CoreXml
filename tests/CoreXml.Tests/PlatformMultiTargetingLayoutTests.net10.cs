using CoreXml.Internal.Platform;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed partial class PlatformMultiTargetingLayoutTests
{
    private static partial void AssertExpectedPlatformCapabilities()
    {
        PlatformCapabilities.IsNet11OrGreater.ShouldBeFalse();
        PlatformCapabilities.GetTargetFrameworkProfile().ShouldBe("net10.0");
        Environment.Version.Major.ShouldBe(10);
    }
}
