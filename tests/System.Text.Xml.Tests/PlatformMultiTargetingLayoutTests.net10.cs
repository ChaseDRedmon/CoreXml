using System.Text.Xml.Internal.Platform;
using Xunit;

namespace SystemTextXml.Tests;

public sealed partial class PlatformMultiTargetingLayoutTests
{
    private static partial void AssertExpectedPlatformCapabilities()
    {
        Assert.False(PlatformCapabilities.IsNet11OrGreater);
        Assert.Equal("net10.0", PlatformCapabilities.GetTargetFrameworkProfile());
        Assert.Equal(10, Environment.Version.Major);
    }
}
