using System.Text.Xml.Internal.Platform;
using Xunit;

namespace SystemTextXml.Tests;

public sealed partial class PlatformMultiTargetingLayoutTests
{
    private static partial void AssertExpectedPlatformCapabilities()
    {
        Assert.True(PlatformCapabilities.IsNet11OrGreater);
        Assert.Equal("net11.0", PlatformCapabilities.GetTargetFrameworkProfile());
        Assert.True(Environment.Version.Major >= 11, $"Expected .NET 11+ runtime, observed {Environment.Version}.");
    }
}
