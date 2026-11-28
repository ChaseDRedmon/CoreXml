using System.Reflection;
using System.Text;
using XmlConformance;
using Xunit;

namespace SystemTextXml.Tests;

// Synthetic Second Form controls. All expected bytes are authored literals, not renderer output.
public sealed class CanonicalNotationSystemIdTests
{
    [Theory]
    [InlineData("image.gif", "<!DOCTYPE r [\n<!NOTATION n SYSTEM 'image.gif'>\n]>\n<?before data?><r></r>")]
    [InlineData("images/icons/image-1_~.gif", "<!DOCTYPE r [\n<!NOTATION n SYSTEM 'images/icons/image-1_~.gif'>\n]>\n<?before data?><r></r>")]
    [InlineData("http://example.invalid/", "<!DOCTYPE r [\n<!NOTATION n SYSTEM 'http://example.invalid/'>\n]>\n<?before data?><r></r>")]
    [InlineData("https://example.invalid/", "<!DOCTYPE r [\n<!NOTATION n SYSTEM 'https://example.invalid/'>\n]>\n<?before data?><r></r>")]
    public void Direct_paths_and_existing_remote_roots_preserve_whole_doctype_before_pi(
        string systemId, string expected)
    {
        Assert.Equal(Encoding.UTF8.GetBytes(expected), Render(Document(systemId)));
    }

    [Theory]
    [InlineData("input.xml", "input.xml")]
    [InlineData("INPUT.XML", "input.xml")]
    [InlineData("input.xml", "INPUT.XML")]
    public void Possible_self_reference_is_conservatively_rejected_ignoring_case(string systemId, string fileName)
    {
        Unsupported(Document(systemId), fileName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Relative_identifiers_require_document_file_name(string? fileName)
    {
        Unsupported(Document("image.gif"), fileName);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("./image.gif")]
    [InlineData("../image.gif")]
    [InlineData("images/./image.gif")]
    [InlineData("images/../image.gif")]
    [InlineData("images//image.gif")]
    [InlineData("images/")]
    [InlineData("image.gif?query")]
    [InlineData("/image.gif")]
    [InlineData("//example.invalid/image.gif")]
    [InlineData("file:///image.gif")]
    [InlineData("file:image.gif")]
    [InlineData("C:/image.gif")]
    [InlineData("urn:image")]
    [InlineData("image%20one.gif")]
    [InlineData("image one.gif")]
    [InlineData("imagé.gif")]
    [InlineData("images\\image.gif")]
    [InlineData("http://example.invalid/image.gif")]
    [InlineData("https://example.invalid/?query")]
    public void Non_shortest_or_outside_profile_identifiers_are_unsupported(string systemId)
    {
        Unsupported(Document(systemId));
    }

    [Theory]
    [InlineData("image.gif#fragment")]
    [InlineData("https://example.invalid/#fragment")]
    public void Fragment_is_rejected_by_the_subset_reader_before_rendering(string systemId)
    {
        var error = Assert.Throws<TargetInvocationException>(() => Render(Document(systemId)));
        var failure = Assert.IsType<System.Text.Xml.Experimental.Reader.ParserFailure>(error.InnerException);
        Assert.Equal(System.Text.Xml.Experimental.Reader.ParserErrorCode.SystemIdentifierFragment, failure.Code);
    }

    [Fact]
    public void Parameter_entity_notation_remains_unsupported()
    {
        const string input = "<?before data?><!DOCTYPE r ["
            + "<!ENTITY % defs \"<!NOTATION n SYSTEM 'image.gif'>\">%defs;]><r/>";
        Unsupported(input);
    }

    [Fact]
    public void Exact_utf8_output_budget_succeeds_and_one_byte_less_is_resource_limit()
    {
        const string input = "<?before é?><!DOCTYPE r [<!NOTATION n SYSTEM 'images/image.gif'>]><r/>";
        const string expected = "<!DOCTYPE r [\n<!NOTATION n SYSTEM 'images/image.gif'>\n]>\n<?before é?><r></r>";
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
        Assert.Equal(expectedBytes, Render(input, maxOutputBytes: expectedBytes.Length));
        var error = Assert.Throws<TargetInvocationException>(() => Render(input, maxOutputBytes: expectedBytes.Length - 1));
        Assert.IsAssignableFrom<IOException>(error.InnerException);
        Assert.Equal("XmlConformance.CanonicalResourceLimitException", error.InnerException!.GetType().FullName);
        Assert.Equal("Canonical output byte limit.", error.InnerException.Message);
    }

    [Theory]
    [InlineData("file:/one/base/image.gif", "file:///one/base/input.xml", "image.gif")]
    [InlineData("file:/two/base/image.gif", "file:///two/base/input.xml", "image.gif")]
    [InlineData("file:/a/icons/image.gif", "file:///a/input.xml", "icons/image.gif")]
    [InlineData("file:/a/image.gif", "file:///a/b/input.xml", "../image.gif")]
    [InlineData("file:/images/icon.gif", "file:///a/b/c/input.xml", "/images/icon.gif")]
    [InlineData("file:/a/x", "file:///a/b/input.xml", "../x")] // Equal lengths retain the segment-relative spelling.
    [InlineData("file:/A/x", "file:///a/input.xml", "/A/x")]
    [InlineData("file:/a/INPUT.xml", "file:///a/input.xml", "INPUT.xml")]
    public void Local_file_identifiers_use_supplied_base_and_shortest_ordinal_roundtrip(
        string systemId, string basis, string expectedId)
    {
        var documentUri = new Uri(basis);
        string expected = "<!DOCTYPE r [\n<!NOTATION n SYSTEM '" + expectedId + "'>\n]>\n<?before data?><r></r>";
        Assert.Equal(Encoding.UTF8.GetBytes(expected), Render(Document(systemId), documentUri: documentUri));
        // URI arithmetic only. Neither the document nor notation target is opened or probed.
        Assert.Equal("file://" + systemId[5..], new Uri(documentUri, expectedId).AbsoluteUri);
    }

    [Theory]
    [InlineData("input.xml")]
    [InlineData("https://example.invalid/input.xml")]
    [InlineData("file:///a/input.xml?query")]
    [InlineData("file:///a/input.xml#fragment")]
    [InlineData("file://example.invalid/a/input.xml")]
    [InlineData("file:///a/space%20name/input.xml")]
    public void Local_file_normalization_does_not_expand_unsupported_bases(string basis)
    {
        var error = Assert.Throws<TargetInvocationException>(() =>
            Render(Document("file:/a/image.gif"), documentUri: new Uri(basis, UriKind.RelativeOrAbsolute)));
        Assert.IsType<NotSupportedException>(error.InnerException);
    }

    [Theory]
    [InlineData("file:/a/input.xml")]
    [InlineData("file:/a/input.xml/image.gif")]
    [InlineData("file:/a")]
    public void Local_file_normalization_keeps_self_and_containing_directory_exclusions(string systemId)
    {
        var error = Assert.Throws<TargetInvocationException>(() =>
            Render(Document(systemId), documentUri: new Uri("file:///a/input.xml")));
        Assert.IsType<NotSupportedException>(error.InnerException);
    }

    private static string Document(string systemId) =>
        "<?before data?><!DOCTYPE r [<!NOTATION n SYSTEM '" + systemId + "'>]><r/>";

    private static void Unsupported(string input, string? fileName = "input.xml")
    {
        var error = Assert.Throws<TargetInvocationException>(() => Render(input, fileName));
        Assert.IsType<NotSupportedException>(error.InnerException);
    }

    private static byte[] Render(string input, string? fileName = "input.xml", int maxOutputBytes = 4096,
        Uri? documentUri = null)
    {
        // Exercise the actual internal renderer without widening its production visibility.
        MethodInfo method = typeof(Catalog).Assembly.GetType("XmlConformance.CandidateCanonicalOutput", throwOnError: true)!
            .GetMethod("Render", BindingFlags.Public | BindingFlags.Static)!;
        return (byte[])method.Invoke(null,
            [new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(input)), maxOutputBytes, true, fileName, documentUri])!;
    }
}
