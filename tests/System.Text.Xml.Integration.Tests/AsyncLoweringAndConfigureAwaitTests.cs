using System.Net.Http.Xml;
using System.Text.Xml.AspNetCore;
using SystemTextXml.TestSupport;
using Xunit;

namespace SystemTextXml.Integration.Tests;

public sealed partial class AsyncLoweringAndConfigureAwaitTests
{
    [Fact]
    public void Http_and_AspNetCore_assemblies_use_ConfigureAwaitOptions_and_preserve_async_lowering()
    {
        var http = AsyncMetadataInspector.InspectFile(typeof(XmlContent).Assembly.Location);
        Assert.True(http.OptionsTaskConfigureAwaitCount > 0, "Expected Task.ConfigureAwait(ConfigureAwaitOptions) references in System.Net.Http.Xml.");
        Assert.Equal(0, http.BoolTaskConfigureAwaitCount);
        Assert.Empty(http.BoolTaskConfigureAwaitEntries);
        AssertAdapterAsyncLowering("System.Net.Http.Xml", http);

        var aspNetCore = AsyncMetadataInspector.InspectFile(typeof(SystemTextXmlOutputFormatter).Assembly.Location);
        Assert.True(aspNetCore.OptionsTaskConfigureAwaitCount > 0, "Expected Task.ConfigureAwait(ConfigureAwaitOptions) references in System.Text.Xml.AspNetCore.");
        Assert.Equal(0, aspNetCore.BoolTaskConfigureAwaitCount);
        Assert.Empty(aspNetCore.BoolTaskConfigureAwaitEntries);
        AssertAdapterAsyncLowering("System.Text.Xml.AspNetCore", aspNetCore);
    }

    private static partial void AssertAdapterAsyncLowering(string assemblyName, AsyncMetadataInspector.Summary summary);
}
