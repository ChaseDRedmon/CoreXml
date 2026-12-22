using CoreXml.Http;
using CoreXml.AspNetCore;
using CoreXml.TestSupport;
using Xunit;

namespace CoreXml.Integration.Tests;

public sealed partial class AsyncLoweringAndConfigureAwaitTests
{
    [Fact]
    public void Http_and_AspNetCore_assemblies_use_ConfigureAwaitOptions_and_preserve_async_lowering()
    {
        var http = AsyncMetadataInspector.InspectFile(typeof(XmlContent).Assembly.Location);
        Assert.True(http.OptionsTaskConfigureAwaitCount > 0, "Expected Task.ConfigureAwait(ConfigureAwaitOptions) references in CoreXml.Http.");
        Assert.Equal(0, http.BoolTaskConfigureAwaitCount);
        Assert.Empty(http.BoolTaskConfigureAwaitEntries);
        AssertAdapterAsyncLowering("CoreXml.Http", http);

        var aspNetCore = AsyncMetadataInspector.InspectFile(typeof(CoreXmlOutputFormatter).Assembly.Location);
        Assert.True(aspNetCore.OptionsTaskConfigureAwaitCount > 0, "Expected Task.ConfigureAwait(ConfigureAwaitOptions) references in CoreXml.AspNetCore.");
        Assert.Equal(0, aspNetCore.BoolTaskConfigureAwaitCount);
        Assert.Empty(aspNetCore.BoolTaskConfigureAwaitEntries);
        AssertAdapterAsyncLowering("CoreXml.AspNetCore", aspNetCore);
    }

    private static partial void AssertAdapterAsyncLowering(string assemblyName, AsyncMetadataInspector.Summary summary);
}
