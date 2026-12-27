using System.Reflection;
using System.Text;
using XmlConformance;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Synthetic Second Form controls. All expected bytes are authored literals, not renderer output.
public sealed class CanonicalNotationSystemIdTests
{
    [TestCase("image.gif","<!DOCTYPE r [\n<!NOTATION n SYSTEM 'image.gif'>\n]>\n<?before data?><r></r>")]
    [TestCase("images/icons/image-1_~.gif","<!DOCTYPE r [\n<!NOTATION n SYSTEM 'images/icons/image-1_~.gif'>\n]>\n<?before data?><r></r>")]
    [TestCase("http://example.invalid/","<!DOCTYPE r [\n<!NOTATION n SYSTEM 'http://example.invalid/'>\n]>\n<?before data?><r></r>")]
    [TestCase("https://example.invalid/","<!DOCTYPE r [\n<!NOTATION n SYSTEM 'https://example.invalid/'>\n]>\n<?before data?><r></r>")]
    public void Direct_paths_and_existing_remote_roots_preserve_whole_doctype_before_pi(
        string systemId, string expected)
    {
        Render(Document(systemId)).ShouldBe(Encoding.UTF8.GetBytes(expected));
    }
    [TestCase("input.xml","input.xml")]
    [TestCase("INPUT.XML","input.xml")]
    [TestCase("input.xml","INPUT.XML")]
    public void Possible_self_reference_is_conservatively_rejected_ignoring_case(string systemId, string fileName)
    {
        Unsupported(Document(systemId), fileName);
    }
    [TestCase(null)]
    [TestCase("")]
    public void Relative_identifiers_require_document_file_name(string? fileName)
    {
        Unsupported(Document("image.gif"), fileName);
    }
    [TestCase("")]
    [TestCase(".")]
    [TestCase("..")]
    [TestCase("./image.gif")]
    [TestCase("../image.gif")]
    [TestCase("images/./image.gif")]
    [TestCase("images/../image.gif")]
    [TestCase("images//image.gif")]
    [TestCase("images/")]
    [TestCase("image.gif?query")]
    [TestCase("/image.gif")]
    [TestCase("//example.invalid/image.gif")]
    [TestCase("file:///image.gif")]
    [TestCase("file:image.gif")]
    [TestCase("C:/image.gif")]
    [TestCase("urn:image")]
    [TestCase("image%20one.gif")]
    [TestCase("image one.gif")]
    [TestCase("imagé.gif")]
    [TestCase("images\\image.gif")]
    [TestCase("http://example.invalid/image.gif")]
    [TestCase("https://example.invalid/?query")]
    public void Non_shortest_or_outside_profile_identifiers_are_unsupported(string systemId)
    {
        Unsupported(Document(systemId));
    }
    [TestCase("image.gif#fragment")]
    [TestCase("https://example.invalid/#fragment")]
    public void Fragment_is_rejected_by_the_subset_reader_before_rendering(string systemId)
    {
        var error = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => Render(Document(systemId)));
        var failure = error.InnerException.ShouldBeOfType<CoreXml.Internal.Reader.ParserFailure>();
        failure.Code.ShouldBe(CoreXml.Internal.Reader.ParserErrorCode.SystemIdentifierFragment);
    }

    [Test]
    public void Parameter_entity_notation_remains_unsupported()
    {
        const string input = "<?before data?><!DOCTYPE r ["
            + "<!ENTITY % defs \"<!NOTATION n SYSTEM 'image.gif'>\">%defs;]><r/>";
        Unsupported(input);
    }

    [Test]
    public void Exact_utf8_output_budget_succeeds_and_one_byte_less_is_resource_limit()
    {
        const string input = "<?before é?><!DOCTYPE r [<!NOTATION n SYSTEM 'images/image.gif'>]><r/>";
        const string expected = "<!DOCTYPE r [\n<!NOTATION n SYSTEM 'images/image.gif'>\n]>\n<?before é?><r></r>";
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
        Render(input, maxOutputBytes: expectedBytes.Length).ShouldBe(expectedBytes);
        var error = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => Render(input, maxOutputBytes: expectedBytes.Length - 1));
        error.InnerException.ShouldBeAssignableTo<IOException>();
        error.InnerException!.GetType().FullName.ShouldBe("XmlConformance.CanonicalResourceLimitException");
        error.InnerException.Message.ShouldBe("Canonical output byte limit.");
    }
    [TestCase("file:/one/base/image.gif","file:///one/base/input.xml","image.gif")]
    [TestCase("file:/two/base/image.gif","file:///two/base/input.xml","image.gif")]
    [TestCase("file:/a/icons/image.gif","file:///a/input.xml","icons/image.gif")]
    [TestCase("file:/a/image.gif","file:///a/b/input.xml","../image.gif")]
    [TestCase("file:/images/icon.gif","file:///a/b/c/input.xml","/images/icon.gif")]
    [TestCase("file:/a/x","file:///a/b/input.xml","../x")] // Equal lengths retain the segment-relative spelling.
    [TestCase("file:/A/x","file:///a/input.xml","/A/x")]
    [TestCase("file:/a/INPUT.xml","file:///a/input.xml","INPUT.xml")]
    public void Local_file_identifiers_use_supplied_base_and_shortest_ordinal_roundtrip(
        string systemId, string basis, string expectedId)
    {
        var documentUri = new Uri(basis);
        string expected = "<!DOCTYPE r [\n<!NOTATION n SYSTEM '" + expectedId + "'>\n]>\n<?before data?><r></r>";
        Render(Document(systemId), documentUri: documentUri).ShouldBe(Encoding.UTF8.GetBytes(expected));
        // URI arithmetic only. Neither the document nor notation target is opened or probed.
        new Uri(documentUri, expectedId).AbsoluteUri.ShouldBe("file://" + systemId[5..]);
    }
    [TestCase("input.xml")]
    [TestCase("https://example.invalid/input.xml")]
    [TestCase("file:///a/input.xml?query")]
    [TestCase("file:///a/input.xml#fragment")]
    [TestCase("file://example.invalid/a/input.xml")]
    [TestCase("file:///a/space%20name/input.xml")]
    public void Local_file_normalization_does_not_expand_unsupported_bases(string basis)
    {
        var error = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() =>
            Render(Document("file:/a/image.gif"), documentUri: new Uri(basis, UriKind.RelativeOrAbsolute)));
        error.InnerException.ShouldBeOfType<NotSupportedException>();
    }
    [TestCase("file:/a/input.xml")]
    [TestCase("file:/a/input.xml/image.gif")]
    [TestCase("file:/a")]
    public void Local_file_normalization_keeps_self_and_containing_directory_exclusions(string systemId)
    {
        var error = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() =>
            Render(Document(systemId), documentUri: new Uri("file:///a/input.xml")));
        error.InnerException.ShouldBeOfType<NotSupportedException>();
    }

    private static string Document(string systemId) =>
        "<?before data?><!DOCTYPE r [<!NOTATION n SYSTEM '" + systemId + "'>]><r/>";

    private static void Unsupported(string input, string? fileName = "input.xml")
    {
        var error = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => Render(input, fileName));
        error.InnerException.ShouldBeOfType<NotSupportedException>();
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
