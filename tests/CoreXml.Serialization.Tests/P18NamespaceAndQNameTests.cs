using System.Buffers;
using System.IO.Pipelines;
using CoreXml.Serialization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using BclXmlNamespaceDeclarationsAttribute = System.Xml.Serialization.XmlNamespaceDeclarationsAttribute;
using BclXmlSerializerNamespaces = System.Xml.Serialization.XmlSerializerNamespaces;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[XmlRoot("ClinicalDocument", Namespace = "urn:hl7-org:v3")]
public sealed class P18Hl7Document
{
    [XmlNamespaceDeclarations]
    public XmlSerializerNamespaces? Namespaces { get; set; }

    [XmlAttribute("typeCode")]
    public XmlQualifiedName? TypeCode { get; set; }

    [XmlAttribute("classCode", Namespace = "urn:hl7-org:v3")]
    public string? ClassCode { get; set; }

    [XmlElement("code", Namespace = "urn:hl7-org:v3")]
    public XmlQualifiedName? Code { get; set; }

    [XmlElement("entry", Namespace = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0")]
    public P18RimEntry? Entry { get; set; }

    [XmlElement("expanded", Namespace = "urn:hl7-org:v3")]
    public XmlExpandedName? Expanded { get; set; }
}

public sealed class P18RimEntry
{
    [XmlElement("id", Namespace = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0")]
    public string? Id { get; set; }

    [XmlElement("valueType", Namespace = "urn:hl7-org:v3")]
    public XmlQualifiedName? ValueType { get; set; }

    [XmlElement("tags", Namespace = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0")]
    public List<XmlQualifiedName>? Tags { get; set; }
}

[XmlRoot("BclDto", Namespace = "urn:bcl:ns")]
public sealed class P18BclNamespaceDto
{
    [BclXmlNamespaceDeclarations]
    public BclXmlSerializerNamespaces? Xmlns { get; set; }

    [XmlElement("Item", Namespace = "urn:bcl:item")]
    public string? Item { get; set; }
}

public sealed class P18DictNamespaceDto
{
    [XmlNamespaceDeclarations]
    public Dictionary<string, string>? Prefixes { get; set; }

    [XmlElement("Child", Namespace = "urn:dict:child")]
    public string? Child { get; set; }
}

public sealed class P18QNameTextHolder
{
    [XmlAttribute("label")]
    public string? Label { get; set; }

    [XmlText]
    public XmlQualifiedName? Value { get; set; }
}

public sealed class P18QNameDictionaryHolder
{
    public Dictionary<XmlQualifiedName, string>? Map { get; set; }
}

[XmlRoot("HoistedSimple", Namespace = "urn:hl7-org:v3")]
public sealed class P18HoistedSimple
{
    [XmlElement("title", Namespace = "urn:hl7-org:v3")]
    public string? Title { get; set; }

    [XmlElement("rimId", Namespace = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0")]
    public string? RimId { get; set; }
}

public sealed class P18NestedInstanceNsOuter
{
    [XmlNamespaceDeclarations]
    public XmlSerializerNamespaces? Namespaces { get; set; }

    [XmlElement("Inner", Namespace = "urn:inner")]
    public P18NestedInstanceNsInner? Inner { get; set; }
}

public sealed class P18NestedInstanceNsInner
{
    [XmlNamespaceDeclarations]
    public XmlSerializerNamespaces? Namespaces { get; set; }

    [XmlElement("Leaf", Namespace = "urn:leaf")]
    public string? Leaf { get; set; }
}

public sealed class P18PrivateNsDto
{
    [XmlNamespaceDeclarations]
    private XmlSerializerNamespaces? _ns;

    public XmlSerializerNamespaces? GetNamespaces() => _ns;
    public void SetNamespaces(XmlSerializerNamespaces? value) => _ns = value;

    [XmlElement("Name", Namespace = "urn:priv")]
    public string? Name { get; set; }
}

public sealed class P18InvalidDuplicateNsDto
{
    [XmlNamespaceDeclarations]
    public XmlSerializerNamespaces? First { get; set; }

    [XmlNamespaceDeclarations]
    public XmlSerializerNamespaces? Second { get; set; }
}

public sealed class P18InvalidConflictingNsDto
{
    [XmlNamespaceDeclarations]
    [XmlElement("ns")]
    public XmlSerializerNamespaces? Namespaces { get; set; }
}

public sealed class P18InvalidTypeNsDto
{
    [XmlNamespaceDeclarations]
    public string? Bad { get; set; }
}

[XmlSerializable(typeof(P18Hl7Document))]
[XmlSerializable(typeof(P18RimEntry))]
[XmlSerializable(typeof(P18BclNamespaceDto))]
[XmlSerializable(typeof(P18DictNamespaceDto))]
[XmlSerializable(typeof(P18QNameTextHolder))]
[XmlSerializable(typeof(P18QNameDictionaryHolder))]
[XmlSerializable(typeof(P18HoistedSimple))]
[XmlSerializable(typeof(P18NestedInstanceNsOuter))]
[XmlSerializable(typeof(P18NestedInstanceNsInner))]
[XmlSerializable(typeof(P18PrivateNsDto))]
public sealed partial class P18TestXmlContext : XmlSerializerContext;

public sealed class P18NamespaceAndQNameTests
{
    private const string Hl7Ns = "urn:hl7-org:v3";
    private const string RimNs = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0";
    private const string XsiNs = "http://www.w3.org/2001/XMLSchema-instance";

    [Test]
    public void XmlSerializerNamespaces_ValidatesPrefixesAndReservedBindings()
    {
        var ns = new XmlSerializerNamespaces();
        ns.Add("hl7", Hl7Ns);
        ns.Add("", "urn:default");
        ns.Add("hl7", RimNs); // overwrite preserves count & updates mapping
        ns.Count.ShouldBe(2);
        ns.TryGetNamespace("hl7", out string? uri).ShouldBeTrue();
        uri.ShouldBe(RimNs);
        ns.TryGetPrefix(RimNs, out string? prefix).ShouldBeTrue();
        prefix.ShouldBe("hl7");

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => ns.Add(null!, Hl7Ns));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => ns.Add("a", null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ns.Add("xml", "http://www.w3.org/XML/1998/namespace"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ns.Add("xml", "urn:custom"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ns.Add("xmlns", "http://www.w3.org/2000/xmlns/"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ns.Add("xmlns", "urn:custom"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ns.Add("p", "http://www.w3.org/XML/1998/namespace"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ns.Add("p", "http://www.w3.org/2000/xmlns/"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ns.Add("p", ""));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ns.Add("1bad", Hl7Ns));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ns.Add("a:b", Hl7Ns));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ns.Add("bad", "urn:\u0001invalid"));

        // BCL conversion round-trips
        BclXmlSerializerNamespaces bcl = ns.ToBclNamespaces();
        var fromBcl = new XmlSerializerNamespaces(bcl);
        fromBcl.Count.ShouldBe(2);
        fromBcl.ToArray().Length.ShouldBe(2);

        ns.Remove("hl7").ShouldBeTrue();
        ns.Remove("missing").ShouldBeFalse();
        ns.Clear();
        ns.ShouldBeEmpty();
    }

    [Test]
    public void XmlSerializerOptions_Namespaces_FreezesAndIsolatesCopies_AndValidatesFourthEdition()
    {
        var callerNs = new XmlSerializerNamespaces { { "hl7", Hl7Ns } };
        var options = new XmlSerializerOptions { Namespaces = callerNs };
        options.MakeReadOnly();

        // Options' own Namespaces reference is read-only after freeze.
        options.Namespaces!.IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.Namespaces!.Add("rim", RimNs));

        // Mutating caller's original instance does not affect frozen options.
        callerNs.Add("rim", RimNs);
        (options.Namespaces!).ShouldHaveSingleItem();

        // Copy constructor clones into a fresh mutable collection.
        var copy = new XmlSerializerOptions(options);
        copy.Namespaces!.IsReadOnly.ShouldBeFalse();
        copy.Namespaces!.Add("rim", RimNs);
        copy.Namespaces!.Count.ShouldBe(2);
        (options.Namespaces!).ShouldHaveSingleItem();

        // Fourth Edition rejects Fifth-Edition-only NCName prefix (\u037F).
        var fourthOptions = new XmlSerializerOptions
        {
            XmlEdition = Xml10Edition.Fourth,
            Namespaces = new XmlSerializerNamespaces { { "\u037Fp", Hl7Ns } }
        };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => fourthOptions.MakeReadOnly());
    }

    [Test]
    public void Utf8XmlWriter_And_CoreXmlWriter_HoistNonRedundantNamespaceDeclarations()
    {
        var ns = new XmlSerializerNamespaces
        {
            { "hl7", Hl7Ns },
            { "rim", RimNs }
        };

        // Direct Utf8XmlWriter in namespace mode.
        var utf8Buf = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(utf8Buf, new XmlWriterOptions { NamespaceMode = true }))
        {
            writer.StartElement("hl7:Root");
            writer.WriteNamespaceDeclarations(ns);
            // Repeating on the same open start tag must not duplicate pending xmlns attributes.
            writer.WriteNamespaceDeclarations(ns);
            writer.StartElement("rim:Child");
            // Calling again on child must not emit duplicate xmlns:hl7 / xmlns:rim declarations.
            writer.WriteNamespaceDeclarations(ns);
            writer.Text("ok");
            writer.EndElement();
            writer.EndElement();
            writer.Complete();
        }
        string utf8Xml = Encoding.UTF8.GetString(utf8Buf.WrittenSpan);
        utf8Xml.ShouldContain("xmlns:hl7=\"urn:hl7-org:v3\"",Shouldly.Case.Sensitive);
        utf8Xml.ShouldContain("xmlns:rim=\"urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0\"",Shouldly.Case.Sensitive);
        CountOccurrences(utf8Xml, "xmlns:hl7=").ShouldBe(1);
        CountOccurrences(utf8Xml, "xmlns:rim=").ShouldBe(1);

        // Direct Utf8XmlWriter without namespace mode rejects WriteNamespaceDeclarations.
        var nonNsBuf = new ArrayBufferWriter<byte>();
        using (var nonNsWriter = new Utf8XmlWriter(nonNsBuf, new XmlWriterOptions { NamespaceMode = false }))
        {
            nonNsWriter.StartElement("Root");
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => nonNsWriter.WriteNamespaceDeclarations(ns));
        }

        // CoreXmlWriter.WriteNamespaceDeclarations
        var coreBuf = new ArrayBufferWriter<byte>();
        using (CoreXmlWriter coreWriter = XmlSerializerOptions.Default.CreateCandidateWriter(coreBuf))
        {
            coreWriter.WriteStartElement("hl7", "Root", Hl7Ns);
            coreWriter.WriteNamespaceDeclarations(ns);
            coreWriter.WriteStartElement("Child", RimNs);
            coreWriter.WriteNamespaceDeclarations(ns);
            coreWriter.WriteString("ok");
            coreWriter.WriteEndElement();
            coreWriter.WriteEndElement();
        }
        string coreXml = Encoding.UTF8.GetString(coreBuf.WrittenSpan);
        coreXml.ShouldContain("<hl7:Root",Shouldly.Case.Sensitive);
        coreXml.ShouldContain("<rim:Child>ok</rim:Child>",Shouldly.Case.Sensitive);
        CountOccurrences(coreXml, "xmlns:hl7=").ShouldBe(1);
        CountOccurrences(coreXml, "xmlns:rim=").ShouldBe(1);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task OptionsNamespaces_HoistsPrefixesAcrossSyncAsyncAndContext_WithoutRedundantChildXmlns(bool useContext)
    {
        var options = new XmlSerializerOptions
        {
            Namespaces = new XmlSerializerNamespaces
            {
                { "hl7", Hl7Ns },
                { "rim", RimNs }
            }
        };
        var context = new P18TestXmlContext(options);
        var model = new P18HoistedSimple { Title = "Summary", RimId = "R-42" };

        string syncXml = useContext
            ? XmlSerializer.Serialize(model, context)
            : XmlSerializer.Serialize(model, options);

        byte[] bytesXml = useContext
            ? XmlSerializer.SerializeToUtf8Bytes(model, context)
            : XmlSerializer.SerializeToUtf8Bytes(model, options);

        using var ms = new MemoryStream();
        if (useContext) await XmlSerializer.SerializeAsync(ms, model, context);
        else await XmlSerializer.SerializeAsync(ms, model, options);
        string streamAsyncXml = Encoding.UTF8.GetString(ms.ToArray());

        var pipe = new Pipe();
        if (useContext) await XmlSerializer.SerializeAsync(pipe.Writer, model, context);
        else await XmlSerializer.SerializeAsync(pipe.Writer, model, options);
        await pipe.Writer.CompleteAsync();
        string pipeAsyncXml = await ReadPipeAsStringAsync(pipe.Reader);

        foreach (string xml in new[] { syncXml, Encoding.UTF8.GetString(bytesXml), streamAsyncXml, pipeAsyncXml })
        {
            xml.ShouldStartWith("<hl7:HoistedSimple ",Shouldly.Case.Sensitive);
            xml.ShouldContain("<hl7:title>Summary</hl7:title>",Shouldly.Case.Sensitive);
            xml.ShouldContain("<rim:rimId>R-42</rim:rimId>",Shouldly.Case.Sensitive);
            CountOccurrences(xml, "xmlns:hl7=").ShouldBe(1);
            CountOccurrences(xml, "xmlns:rim=").ShouldBe(1);

            P18HoistedSimple? roundTripped = useContext
                ? XmlSerializer.Deserialize<P18HoistedSimple>(xml, context)
                : XmlSerializer.Deserialize<P18HoistedSimple>(xml, options);
            roundTripped.ShouldNotBeNull();
            roundTripped.Title.ShouldBe("Summary");
            roundTripped.RimId.ShouldBe("R-42");
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void XmlRootOverride_Namespaces_OverridesOptionsAndSupportsOmitRootElement(bool useContext)
    {
        var options = new XmlSerializerOptions
        {
            Namespaces = new XmlSerializerNamespaces
            {
                { "hl7", Hl7Ns },
                { "rim", "urn:overridden" }
            }
        };
        var overrideNs = new XmlSerializerNamespaces
        {
            { "rim", RimNs }
        };
        var rootOverride = new XmlRootOverride(
            rootName: "Envelope",
            rootNamespace: Hl7Ns,
            namespaces: overrideNs);

        var model = new P18HoistedSimple { Title = "Overridden", RimId = "R-99" };
        string xml = useContext
            ? XmlSerializer.Serialize(model, rootOverride, new P18TestXmlContext(options))
            : XmlSerializer.Serialize(model, rootOverride, options);

        xml.ShouldStartWith("<hl7:Envelope ",Shouldly.Case.Sensitive);
        xml.ShouldContain($"xmlns:rim=\"{RimNs}\"",Shouldly.Case.Sensitive);
        xml.ShouldNotContain("urn:overridden",Shouldly.Case.Sensitive);
        xml.ShouldContain("<rim:rimId>R-99</rim:rimId>",Shouldly.Case.Sensitive);

        // OmitRootElement writes hoisted declarations into the caller's open wrapper element.
        var omitOverride = new XmlRootOverride(omitRootElement: true, namespaces: new XmlSerializerNamespaces { { "hl7", Hl7Ns }, { "rim", RimNs } });
        var buf = new ArrayBufferWriter<byte>();
        using (CoreXmlWriter writer = XmlSerializerOptions.Default.CreateCandidateWriter(buf))
        {
            writer.WriteStartElement("soap", "Wrapper", "urn:soap");
            if (useContext) XmlSerializer.Serialize(writer, model, omitOverride, P18TestXmlContext.Default);
            else XmlSerializer.Serialize(writer, model, omitOverride);
            writer.WriteEndElement();
        }
        string wrapped = Encoding.UTF8.GetString(buf.WrittenSpan);
        wrapped.ShouldContain("xmlns:hl7=\"urn:hl7-org:v3\"",Shouldly.Case.Sensitive);
        wrapped.ShouldContain("xmlns:rim=\"urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0\"",Shouldly.Case.Sensitive);
        wrapped.ShouldContain("<hl7:title>Overridden</hl7:title>",Shouldly.Case.Sensitive);
        wrapped.ShouldContain("<rim:rimId>R-99</rim:rimId>",Shouldly.Case.Sensitive);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task NamespaceDeclarations_And_XmlQualifiedName_FullRoundTrip_SyncAndAsync(bool useContext)
    {
        var doc = new P18Hl7Document
        {
            Namespaces = new XmlSerializerNamespaces
            {
                { "hl7", Hl7Ns },
                { "rim", RimNs },
                { "xsi", XsiNs }
            },
            TypeCode = new XmlQualifiedName("CD", Hl7Ns),
            ClassCode = "DOCCLIN",
            Code = new XmlQualifiedName("LoincCode", Hl7Ns),
            Expanded = new XmlExpandedName("RimObject", RimNs),
            Entry = new P18RimEntry
            {
                Id = "E-1",
                ValueType = new XmlQualifiedName("ST", "urn:unhoisted:qname"),
                Tags =
                [
                    new XmlQualifiedName("First", RimNs),
                    new XmlQualifiedName("LocalOnly", ""),
                    XmlQualifiedName.Empty,
                    null!
                ]
            }
        };

        string xml = useContext
            ? XmlSerializer.Serialize(doc, P18TestXmlContext.Default)
            : XmlSerializer.Serialize(doc);

        xml.ShouldStartWith("<hl7:ClinicalDocument ",Shouldly.Case.Sensitive);
        xml.ShouldContain("typeCode=\"hl7:CD\"",Shouldly.Case.Sensitive);
        xml.ShouldContain("hl7:classCode=\"DOCCLIN\"",Shouldly.Case.Sensitive);
        xml.ShouldContain("<hl7:code>hl7:LoincCode</hl7:code>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<hl7:expanded>rim:RimObject</hl7:expanded>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<rim:entry>",Shouldly.Case.Sensitive);
        xml.ShouldContain("xmlns:q1=\"urn:unhoisted:qname\">q1:ST</hl7:valueType>",Shouldly.Case.Sensitive);
        CountOccurrences(xml, "xmlns:hl7=").ShouldBe(1);
        CountOccurrences(xml, "xmlns:rim=").ShouldBe(1);

        // Sync deserialize
        P18Hl7Document? syncParsed = useContext
            ? XmlSerializer.Deserialize<P18Hl7Document>(xml, P18TestXmlContext.Default)
            : XmlSerializer.Deserialize<P18Hl7Document>(xml);
        AssertDocument(syncParsed);

        // Async Stream serialize + deserialize
        using var ms = new MemoryStream();
        if (useContext) await XmlSerializer.SerializeAsync(ms, doc, P18TestXmlContext.Default);
        else await XmlSerializer.SerializeAsync(ms, doc);
        ms.Position = 0;
        P18Hl7Document? asyncStreamParsed = useContext
            ? await XmlSerializer.DeserializeAsync<P18Hl7Document>(ms, P18TestXmlContext.Default)
            : await XmlSerializer.DeserializeAsync<P18Hl7Document>(ms);
        AssertDocument(asyncStreamParsed);

        // Async PipeReader deserialize
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(xml));
        await pipe.Writer.CompleteAsync();
        P18Hl7Document? asyncPipeParsed = useContext
            ? await XmlSerializer.DeserializeAsync<P18Hl7Document>(pipe.Reader, P18TestXmlContext.Default)
            : await XmlSerializer.DeserializeAsync<P18Hl7Document>(pipe.Reader);
        AssertDocument(asyncPipeParsed);

        static void AssertDocument(P18Hl7Document? actual)
        {
            actual.ShouldNotBeNull();
            actual.Namespaces.ShouldNotBeNull();
            actual.Namespaces.TryGetNamespace("hl7", out string? h).ShouldBeTrue();
            h.ShouldBe(Hl7Ns);
            actual.Namespaces.TryGetNamespace("rim", out string? r).ShouldBeTrue();
            r.ShouldBe(RimNs);
            actual.TypeCode.ShouldBe(new XmlQualifiedName("CD", Hl7Ns));
            actual.ClassCode.ShouldBe("DOCCLIN");
            actual.Code.ShouldBe(new XmlQualifiedName("LoincCode", Hl7Ns));
            actual.Expanded.ShouldBe(new XmlExpandedName("RimObject", RimNs));
            actual.Entry.ShouldNotBeNull();
            actual.Entry.Id.ShouldBe("E-1");
            actual.Entry.ValueType.ShouldBe(new XmlQualifiedName("ST", "urn:unhoisted:qname"));
            actual.Entry.Tags.ShouldNotBeNull();
            actual.Entry.Tags.Count.ShouldBe(4);
            actual.Entry.Tags[0].ShouldBe(new XmlQualifiedName("First", RimNs));
            actual.Entry.Tags[1].ShouldBe(new XmlQualifiedName("LocalOnly", ""));
            actual.Entry.Tags[2].ShouldBe(XmlQualifiedName.Empty);
            actual.Entry.Tags[3].ShouldBeNull();
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void NamespaceDeclarations_SupportsBclType_Dictionary_PrivateField_AndNestedNonRedundant(bool useContext)
    {
        // BCL XmlSerializerNamespaces + BCL attribute
        var bclNs = new BclXmlSerializerNamespaces();
        bclNs.Add("b", "urn:bcl:ns");
        bclNs.Add("bi", "urn:bcl:item");
        var bclDto = new P18BclNamespaceDto { Xmlns = bclNs, Item = "hello" };
        string bclXml = useContext
            ? XmlSerializer.Serialize(bclDto, P18TestXmlContext.Default)
            : XmlSerializer.Serialize(bclDto);
        bclXml.ShouldContain("<b:BclDto ",Shouldly.Case.Sensitive);
        bclXml.ShouldContain("<bi:Item>hello</bi:Item>",Shouldly.Case.Sensitive);
        P18BclNamespaceDto? bclBack = useContext
            ? XmlSerializer.Deserialize<P18BclNamespaceDto>(bclXml, P18TestXmlContext.Default)
            : XmlSerializer.Deserialize<P18BclNamespaceDto>(bclXml);
        (bclBack?.Xmlns).ShouldNotBeNull();
        bclBack.Xmlns.ToArray().Any(q => string.Equals(q.Name, "bi", StringComparison.Ordinal) && string.Equals(q.Namespace, "urn:bcl:item", StringComparison.Ordinal)).ShouldBeTrue();

        // Dictionary<string, string>
        var dictDto = new P18DictNamespaceDto
        {
            Prefixes = new Dictionary<string, string>(StringComparer.Ordinal) { ["dc"] = "urn:dict:child" },
            Child = "world"
        };
        string dictXml = useContext
            ? XmlSerializer.Serialize(dictDto, P18TestXmlContext.Default)
            : XmlSerializer.Serialize(dictDto);
        dictXml.ShouldContain("<dc:Child>world</dc:Child>",Shouldly.Case.Sensitive);
        P18DictNamespaceDto? dictBack = useContext
            ? XmlSerializer.Deserialize<P18DictNamespaceDto>(dictXml, P18TestXmlContext.Default)
            : XmlSerializer.Deserialize<P18DictNamespaceDto>(dictXml);
        (dictBack?.Prefixes).ShouldNotBeNull();
        dictBack.Prefixes["dc"].ShouldBe("urn:dict:child");

        // Private field via reflection and source-gen UnsafeAccessor
        var privDto = new P18PrivateNsDto { Name = "secret" };
        privDto.SetNamespaces(new XmlSerializerNamespaces { { "pr", "urn:priv" } });
        string privXml = useContext
            ? XmlSerializer.Serialize(privDto, P18TestXmlContext.Default)
            : XmlSerializer.Serialize(privDto);
        privXml.ShouldContain("<pr:Name>secret</pr:Name>",Shouldly.Case.Sensitive);
        P18PrivateNsDto? privBack = useContext
            ? XmlSerializer.Deserialize<P18PrivateNsDto>(privXml, P18TestXmlContext.Default)
            : XmlSerializer.Deserialize<P18PrivateNsDto>(privXml);
        (privBack?.GetNamespaces()).ShouldNotBeNull();
        privBack.GetNamespaces()!.TryGetNamespace("pr", out string? privUri).ShouldBeTrue();
        privUri.ShouldBe("urn:priv");

        // Nested [XmlNamespaceDeclarations] does not redeclare ancestor-hoisted bindings
        var nested = new P18NestedInstanceNsOuter
        {
            Namespaces = new XmlSerializerNamespaces { { "inn", "urn:inner" }, { "lf", "urn:leaf" } },
            Inner = new P18NestedInstanceNsInner
            {
                Namespaces = new XmlSerializerNamespaces { { "inn", "urn:inner" }, { "lf", "urn:leaf" } },
                Leaf = "value"
            }
        };
        string nestedXml = useContext
            ? XmlSerializer.Serialize(nested, P18TestXmlContext.Default)
            : XmlSerializer.Serialize(nested);
        CountOccurrences(nestedXml, "xmlns:inn=").ShouldBe(1);
        CountOccurrences(nestedXml, "xmlns:lf=").ShouldBe(1);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task XmlQualifiedName_Text_DictionaryKey_RootScalar_AndAsyncEnumerable_RoundTrip(bool useContext)
    {
        // [XmlText] XmlQualifiedName with local xmlns declaration on the element
        const string localTextXml = "<P18QNameTextHolder label=\"k1\" xmlns:loc=\"urn:local:text\">loc:Payload</P18QNameTextHolder>";
        P18QNameTextHolder? textParsed = useContext
            ? XmlSerializer.Deserialize<P18QNameTextHolder>(localTextXml, P18TestXmlContext.Default)
            : XmlSerializer.Deserialize<P18QNameTextHolder>(localTextXml);
        textParsed.ShouldNotBeNull();
        textParsed.Label.ShouldBe("k1");
        textParsed.Value.ShouldBe(new XmlQualifiedName("Payload", "urn:local:text"));

        string textWritten = useContext
            ? XmlSerializer.Serialize(textParsed, P18TestXmlContext.Default)
            : XmlSerializer.Serialize(textParsed);
        P18QNameTextHolder? textRoundTrip = useContext
            ? XmlSerializer.Deserialize<P18QNameTextHolder>(textWritten, P18TestXmlContext.Default)
            : XmlSerializer.Deserialize<P18QNameTextHolder>(textWritten);
        (textRoundTrip?.Value).ShouldBe(textParsed.Value);

        // Dictionary<XmlQualifiedName, string>
        var dictHolder = new P18QNameDictionaryHolder
        {
            Map = new Dictionary<XmlQualifiedName, string>
            {
                [new XmlQualifiedName("CodeA", Hl7Ns)] = "Alpha",
                [new XmlQualifiedName("Bare", "")] = "Beta"
            }
        };
        var hoistedOpts = new XmlSerializerOptions { Namespaces = new XmlSerializerNamespaces { { "hl7", Hl7Ns } } };
        P18TestXmlContext? hoistedCtx = useContext ? new P18TestXmlContext(new XmlSerializerOptions(hoistedOpts)) : null;
        string dictXml = useContext
            ? XmlSerializer.Serialize(dictHolder, hoistedCtx!)
            : XmlSerializer.Serialize(dictHolder, hoistedOpts);
        dictXml.ShouldContain("key=\"hl7:CodeA\"",Shouldly.Case.Sensitive);
        P18QNameDictionaryHolder? dictParsed = useContext
            ? XmlSerializer.Deserialize<P18QNameDictionaryHolder>(dictXml, hoistedCtx!)
            : XmlSerializer.Deserialize<P18QNameDictionaryHolder>(dictXml, hoistedOpts);
        (dictParsed?.Map).ShouldNotBeNull();
        dictParsed.Map[new XmlQualifiedName("CodeA", Hl7Ns)].ShouldBe("Alpha");
        dictParsed.Map[new XmlQualifiedName("Bare", "")].ShouldBe("Beta");

        // Root scalar XmlQualifiedName across sync & async Stream
        var rootQName = new XmlQualifiedName("RootCode", Hl7Ns);
        string rootXml = XmlSerializer.Serialize(rootQName, hoistedOpts);
        XmlSerializer.Deserialize<XmlQualifiedName>(rootXml).ShouldBe(rootQName);
        using var rootStream = new MemoryStream(Encoding.UTF8.GetBytes("<XmlQualifiedName xmlns:loc=\"urn:root:loc\">loc:Item</XmlQualifiedName>"));
        XmlQualifiedName? asyncRoot = await XmlSerializer.DeserializeAsync<XmlQualifiedName>(rootStream);
        asyncRoot.ShouldBe(new XmlQualifiedName("Item", "urn:root:loc"));

        // DeserializeAsyncEnumerable<XmlQualifiedName> with both root-hoisted and item-local bindings
        const string listXml = "<List xmlns:hl7=\"urn:hl7-org:v3\"><Item>hl7:CD</Item><Item xmlns:loc=\"urn:item\">loc:ST</Item><Item xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" /></List>";
        using var listStream = new MemoryStream(Encoding.UTF8.GetBytes(listXml));
        var pulled = new List<XmlQualifiedName?>();
        await foreach (XmlQualifiedName? q in XmlSerializer.DeserializeAsyncEnumerable<XmlQualifiedName>(listStream))
        {
            pulled.Add(q);
        }
        pulled.Count.ShouldBe(3);
        pulled[0].ShouldBe(new XmlQualifiedName("CD", Hl7Ns));
        pulled[1].ShouldBe(new XmlQualifiedName("ST", "urn:item"));
        pulled[2].ShouldBeNull();
    }

    [Test]
    public void XmlQualifiedName_DefaultNamespace_Vs_UnprefixedAttribute_And_FailureCases()
    {
        // Under default xmlns="urn:hl7-org:v3", unprefixed attribute NAME is in "" (matches [XmlAttribute("typeCode")]),
        // while unprefixed QName VALUE resolves against active default namespace per xs:QName.
        const string defaultNsXml = "<ClinicalDocument xmlns=\"urn:hl7-org:v3\" typeCode=\"CD\"><code>Loinc</code></ClinicalDocument>";
        P18Hl7Document? parsed = XmlSerializer.Deserialize<P18Hl7Document>(defaultNsXml);
        parsed.ShouldNotBeNull();
        parsed.TypeCode.ShouldBe(new XmlQualifiedName("CD", Hl7Ns));
        parsed.Code.ShouldBe(new XmlQualifiedName("Loinc", Hl7Ns));

        // Undeclared QName prefix fails cleanly with XmlProcessingException across element, attribute, and text.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<P18Hl7Document>("<ClinicalDocument xmlns=\"urn:hl7-org:v3\" typeCode=\"missing:CD\" />"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<P18Hl7Document>("<ClinicalDocument xmlns=\"urn:hl7-org:v3\"><code>missing:Loinc</code></ClinicalDocument>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<P18QNameTextHolder>("<P18QNameTextHolder>missing:Val</P18QNameTextHolder>"));

        // Invalid lexical QNames (multiple colons, leading digit, reserved xmlns prefix) fail with XmlProcessingException.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<XmlQualifiedName>("<XmlQualifiedName xmlns:a=\"urn:a\">a:b:c</XmlQualifiedName>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<XmlQualifiedName>("<XmlQualifiedName>1invalid</XmlQualifiedName>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<XmlQualifiedName>("<XmlQualifiedName>xmlns:foo</XmlQualifiedName>"));

        // Invalid QName values on write fail with ArgumentException.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(new XmlQualifiedName("", Hl7Ns)));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(new XmlQualifiedName("bad:name", Hl7Ns)));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(new XmlQualifiedName("local", "http://www.w3.org/2000/xmlns/")));

        // Conflicting default namespace on unprefixed root fails with ArgumentException.
        var conflicting = new XmlSerializerOptions { Namespaces = new XmlSerializerNamespaces { { "", "urn:other" } } };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(new P18DictNamespaceDto { Child = "x" }, conflicting));

        // Invalid [XmlNamespaceDeclarations] contract shapes fail cleanly.
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(new P18InvalidDuplicateNsDto()));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(new P18InvalidConflictingNsDto()));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(new P18InvalidTypeNsDto()));

        // Explicit legal xmlns:xml declaration is ignored rather than crashing [XmlNamespaceDeclarations] capture.
        const string explicitXmlBinding = "<hl7:ClinicalDocument xmlns:xml=\"http://www.w3.org/XML/1998/namespace\" xmlns:hl7=\"urn:hl7-org:v3\"><hl7:code>hl7:CD</hl7:code></hl7:ClinicalDocument>";
        P18Hl7Document? withXmlBinding = XmlSerializer.Deserialize<P18Hl7Document>(explicitXmlBinding);
        (withXmlBinding?.Namespaces).ShouldNotBeNull();
        withXmlBinding.Namespaces.TryGetNamespace("xml", out _).ShouldBeFalse();
        withXmlBinding.Namespaces.TryGetNamespace("hl7", out string? capturedHl7).ShouldBeTrue();
        capturedHl7.ShouldBe(Hl7Ns);

        // Invalid prefix inside BCL XmlSerializerNamespaces / Dictionary fails on write.
        var badDict = new P18DictNamespaceDto
        {
            Prefixes = new Dictionary<string, string>(StringComparer.Ordinal) { ["xml"] = "urn:bad" },
            Child = "x"
        };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(badDict));
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;
        int pos = 0;
        while ((pos = haystack.IndexOf(needle, pos, StringComparison.Ordinal)) >= 0)
        {
            count++;
            pos += needle.Length;
        }
        return count;
    }

    private static async Task<string> ReadPipeAsStringAsync(PipeReader reader)
    {
        using var ms = new MemoryStream();
        while (true)
        {
            ReadResult result = await reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> segment in result.Buffer)
            {
                ms.Write(segment.Span);
            }
            reader.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted) break;
        }
        await reader.CompleteAsync();
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
