using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using XmlConformance;
using Xunit;

namespace SystemTextXml.Tests;

// Independent literals; not historical OUTPUT3 and not renderer-generated expectations.
public sealed class ThirdFormControlTests
{
    [Theory]
    [InlineData("<!ENTITY e SYSTEM 'http://www.w3.org/'>")]
    [InlineData("<!ENTITY e SYSTEM 'http://example.org/' NDATA n>")]
    [InlineData("<!ENTITY e SYSTEM 'http://www.w3.org/' NDATA other>")]
    [InlineData("<!ENTITY e SYSTEM 'http://www.w3.org/' NDATA n><!ENTITY extra 'text'>")]
    public void Unsupported_declarations_cannot_publish_a_partial_third_form(string declarations)
    {
        var writer = new ThirdFormWriter(new Dictionary<string, bool>(StringComparer.Ordinal) { ["doc"] = true });
        byte[] xml = Encoding.UTF8.GetBytes("<!DOCTYPE doc [<!NOTATION n SYSTEM 'http://www.w3.org/'>" + declarations + "]><doc/>");
        Assert.Throws<NotSupportedException>(() => writer.ObserveDeclarations(xml));
        Assert.Throws<InvalidOperationException>(() => writer.ObserveDeclarations(xml));
        Assert.Throws<InvalidOperationException>(() => writer.Finish());
    }

    [Theory]
    [InlineData("../xmltech.gif", "gif")]
    [InlineData("xmltech.gif", "unknown")]
    [InlineData("xmltech.gif", "UTF-8")]
    public void Multiple_declarations_require_the_pinned_direct_filenames_and_notation_links(string file, string link)
    {
        var writer = new ThirdFormWriter(new Dictionary<string, bool>(StringComparer.Ordinal) { ["root"] = true });
        string xml = "<!DOCTYPE root [<!NOTATION gif SYSTEM 'gif'><!NOTATION UTF-8 SYSTEM 'UTF-8'>"
            + "<!ENTITY IBMlogo SYSTEM 'IBMlogo.gif' NDATA gif><!ENTITY xmltech SYSTEM '" + file + "' NDATA " + link + ">]><root/>";
        Assert.Throws<NotSupportedException>(() => writer.ObserveDeclarations(Encoding.UTF8.GetBytes(xml), multiple: true));
        Assert.Throws<InvalidOperationException>(() => writer.Finish());
    }

    [Fact]
    public void Element_only_whitespace_is_ignorable_but_mixed_whitespace_is_content()
    {
        var element = Render("<!DOCTYPE r [<!ELEMENT r (e)><!ELEMENT e EMPTY>]><r> \n<e/>\t</r>",
            new Dictionary<string, bool>(StringComparer.Ordinal) { ["r"] = false, ["e"] = false });
        Assert.Contains(XmlNodeType.Whitespace, element.Nodes);
        Assert.Equal(Encoding.UTF8.GetBytes("<r><e></e></r>"), element.Bytes);

        var mixed = Render("<!DOCTYPE r [<!ELEMENT r (#PCDATA|e)*><!ELEMENT e EMPTY>]><r> \n<e/>\t</r>",
            new Dictionary<string, bool>(StringComparer.Ordinal) { ["r"] = true, ["e"] = false });
        Assert.DoesNotContain(XmlNodeType.Whitespace, mixed.Nodes);
        Assert.Equal(Encoding.UTF8.GetBytes("<r> &#10;<e></e>&#9;</r>"), mixed.Bytes);
    }

    [Fact]
    public void Default_attributes_join_sorted_supplied_attributes_and_values_are_escaped()
    {
        const string input = "<!DOCTYPE r [<!ELEMENT r (#PCDATA)><!ATTLIST r z CDATA #IMPLIED a CDATA 'default'>]>"
            + "<r z='&quot;&amp;&lt;&gt;&#9;&#10;&#13;'>&quot;&amp;&lt;&gt;&#9;&#10;&#13;</r>";
        var result = Render(input, new Dictionary<string, bool>(StringComparer.Ordinal) { ["r"] = true });
        Assert.True(result.SawDefault);
        Assert.Equal(Encoding.UTF8.GetBytes("<r a=\"default\" z=\"&quot;&amp;&lt;&gt;&#9;&#10;&#13;\">"
            + "&quot;&amp;&lt;&gt;&#9;&#10;&#13;</r>"), result.Bytes);
    }

    [Fact]
    public void Xml_space_preserve_does_not_retain_element_only_whitespace()
    {
        // XML 1.0 section 2.10 permits preserve. It does not change r's element-only model.
        const string input = "<!DOCTYPE r [<!ELEMENT r (e)><!ELEMENT e EMPTY>"
            + "<!ATTLIST r xml:space (default|preserve) #IMPLIED>]><r xml:space='preserve'> \n<e/>\t</r>";
        var result = Render(input, new Dictionary<string, bool>(StringComparer.Ordinal) { ["r"] = false, ["e"] = false });
        Assert.Contains(XmlNodeType.SignificantWhitespace, result.Nodes);
        Assert.DoesNotContain(XmlNodeType.Whitespace, result.Nodes);
        Assert.Equal(Encoding.UTF8.GetBytes("<r xml:space=\"preserve\"><e></e></r>"), result.Bytes);
    }

    [Theory]
    [InlineData(false, "<doc a=\"v\"></doc>", "7c3555c6e03c044543f3edef4db41e5e322b18ff1b13dcf6037e751cd38ca7f5")]
    [InlineData(true, "<doc>Data&#10;</doc>", "592375cafd0333dce30d2590ac50ec5c0c5706ae3faff51449e35d0e0488617c")]
    public void Original_pinned_valid_cases_have_independently_derived_bytes(bool external, string expected, string hash)
    {
        const string standalone = "<!DOCTYPE doc [\r\n<!ELEMENT doc (#PCDATA)>\r\n<!ATTLIST doc a CDATA #REQUIRED>\r\n]>\r\n<doc a=\"v\"></doc>\r\n";
        const string withEntity = "<!DOCTYPE doc [\r\n<!ELEMENT doc (#PCDATA)>\r\n<!ENTITY e SYSTEM \"001.ent\">\r\n]>\r\n<doc>&e;</doc>\r\n";
        string input = external ? withEntity : standalone;
        Assert.Equal(external ? "4844b0782236032a6232da17cd6907300b7aa94c7156b440bad41ab971d0024f"
            : "7c3d10a81827dd1b76f1b03b0b0fcbcfc6a3127bd1786ad0471f76d9db8202d3", Hash(Encoding.UTF8.GetBytes(input)));
        byte[] bytes = Encoding.UTF8.GetBytes(expected);
        Assert.Equal(hash, Hash(bytes));
        Assert.Equal(bytes, Render(input, new Dictionary<string, bool>(StringComparer.Ordinal) { ["doc"] = true }, external).Bytes);
    }

    private static XmlReaderSettings Settings() => new()
    {
        DtdProcessing = DtdProcessing.Parse, ValidationType = ValidationType.DTD,
        XmlResolver = null, IgnoreWhitespace = false,
        MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 64
    };

    private static (byte[] Bytes, List<XmlNodeType> Nodes, bool SawDefault) Render(
        string input, IReadOnlyDictionary<string, bool> mixed, bool external = false)
    {
        var settings = Settings();
        if (external) settings.XmlResolver = new SingleEntity();
        settings.ValidationEventHandler += (_, e) => throw new InvalidDataException("Unexpected validation event: " + e.Message);
        using var reader = XmlReader.Create(new StringReader(input), settings, "https://third-form.invalid/input.xml");
        Type type = typeof(Catalog).Assembly.GetType("XmlConformance.ThirdFormWriter", throwOnError: true)!;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        ConstructorInfo constructor = type.GetConstructor(flags, null, [typeof(IReadOnlyDictionary<string, bool>)], null)!;
        object writer = constructor.Invoke([mixed]);
        MethodInfo observe = type.GetMethod("Observe", flags, null, [typeof(XmlReader)], null)!;
        MethodInfo finish = type.GetMethod("Finish", flags, null, Type.EmptyTypes, null)!;
        var nodes = new List<XmlNodeType>();
        bool sawDefault = false;
        while (reader.Read())
        {
            nodes.Add(reader.NodeType);
            if (reader.NodeType == XmlNodeType.Element && reader.MoveToFirstAttribute())
            {
                do { sawDefault |= reader.IsDefault; } while (reader.MoveToNextAttribute());
                reader.MoveToElement();
            }
            observe.Invoke(writer, [reader]);
        }
        Assert.True(reader.EOF);
        return ((byte[])finish.Invoke(writer, null)!, nodes, sawDefault);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    // No filesystem/network fallback. Only the one original literal dependency is authorized.
    private sealed class SingleEntity : XmlResolver
    {
        public override ICredentials? Credentials { set { } }
        public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            if (!string.Equals(absoluteUri.AbsoluteUri, "https://third-form.invalid/001.ent"
, StringComparison.Ordinal) || role is not null || (ofObjectToReturn is not null && ofObjectToReturn != typeof(Stream)))
                throw new XmlException("Unexpected entity request.");
            byte[] bytes = Encoding.UTF8.GetBytes("Data\r\n");
            Assert.Equal("88e850796c1971e0a772e56fff14bb1bbf38bbca4278129b89eb9b51c0466142", Hash(bytes));
            return new MemoryStream(bytes, writable: false);
        }
    }
}
