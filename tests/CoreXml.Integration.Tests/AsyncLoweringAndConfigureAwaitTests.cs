using CoreXml.Http;
using CoreXml.AspNetCore;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Integration.Tests;

public sealed partial class AsyncLoweringAndConfigureAwaitTests
{
    [Test]
    public void Http_and_AspNetCore_assemblies_use_ConfigureAwaitOptions_and_preserve_async_lowering()
    {
        var http = AsyncMetadataInspector.InspectFile(typeof(XmlContent).Assembly.Location);
        (http.OptionsTaskConfigureAwaitCount > 0).ShouldBeTrue("Expected Task.ConfigureAwait(ConfigureAwaitOptions) references in CoreXml.Http.");
        http.BoolTaskConfigureAwaitCount.ShouldBe(0);
        http.BoolTaskConfigureAwaitEntries.ShouldBeEmpty();
        AssertAdapterAsyncLowering("CoreXml.Http", http);

        var aspNetCore = AsyncMetadataInspector.InspectFile(typeof(CoreXmlOutputFormatter).Assembly.Location);
        (aspNetCore.OptionsTaskConfigureAwaitCount > 0).ShouldBeTrue("Expected Task.ConfigureAwait(ConfigureAwaitOptions) references in CoreXml.AspNetCore.");
        aspNetCore.BoolTaskConfigureAwaitCount.ShouldBe(0);
        aspNetCore.BoolTaskConfigureAwaitEntries.ShouldBeEmpty();
        AssertAdapterAsyncLowering("CoreXml.AspNetCore", aspNetCore);
    }

    private static partial void AssertAdapterAsyncLowering(string assemblyName, AsyncMetadataInspector.Summary summary);
}
