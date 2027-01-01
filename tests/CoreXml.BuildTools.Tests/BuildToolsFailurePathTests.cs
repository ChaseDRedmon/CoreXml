using CoreXml.TestSupport;
using CoreXml.Trivia;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.BuildTools.Tests;

[TestFixture]
public sealed class BuildToolsFailurePathTests
{
    [Test]
    public void ReplaceEmptyContainer_InvalidEntryThrows_LeavesEditorClean()
    {
        const string csproj = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup />
            </Project>
            """;

        MsBuildProjectEditor editor = MsBuildProjectEditor.Parse(csproj);
        Should.Throw<Exception>(() => editor.SetProperty("Bad\0Prop", "val"));
        editor.EditCount.ShouldBe(0);

        editor.SetProperty("TargetFramework", "net10.0");
        editor.ToXmlString().ShouldContain("<TargetFramework>net10.0</TargetFramework>");
    }

    [Test]
    public void ReadContainedFileBytes_ExceedsMaxInputBytes_ThrowsMaxSizeExceededViaStreamingRead()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"corexml_bt_size_{Guid.NewGuid():N}.csproj");
        try
        {
            File.WriteAllText(tempFile, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Foo>" + new string('x', 512) + "</Foo></PropertyGroup></Project>");
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                MsBuildProjectEditor.ParseFile(tempFile, options: new XmlTriviaOptions { MaxInputBytes = 64 }));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }
}
