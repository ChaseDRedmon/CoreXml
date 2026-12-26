using System.Buffers;
using System.IO.Pipelines;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using CoreXml;
using CoreXml.Healthcare.Contracts.Fhir;
using CoreXml.Json;
using CoreXml.Json.AspNetCore;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Json.AspNetCore.Tests;

public sealed class DirectoryTests
{
    private static readonly XmlJsonTranscoder s_map = XmlJsonTranscoder.ForFhirR4Directory();
    [TestCase(0)]
    [TestCase(975)]
    [TestCase(1024)]
    [TestCase(16384)]
    public async Task Primitive_attribute_value_survives_encoding_and_escaping(int padding)
    {
        string name = new string('x', padding) + "A&B<>\"\t\n\ré😀";
        string json = """{"resourceType":"Organization","name":""" + JsonSerializer.Serialize(name) + "}";
        byte[] input = Encoding.UTF8.GetBytes(json);
        byte[] xml = Map(input, fromXml: false);
        XElement root = XElement.Parse(Encoding.UTF8.GetString(xml));
        XElement child = root.Elements().Single();
        child.Name.ShouldBe(root.Name.Namespace + "name");
        child.Attribute("value")!.Value.ShouldBe(name);
        child.IsEmpty.ShouldBeTrue();
        (await ThroughPipesAsync(s_map, input, fromXml: false, split: padding == 0)).ShouldBe(xml);

        var exact = XmlJsonTranscoder.ForFhirR4Directory(new() { MaxDocumentBytes = Math.Max(xml.Length, input.Length) });
        var sink = new ArrayBufferWriter<byte>();
        exact.JsonToXml(input, sink);
        sink.WrittenSpan.ToArray().ShouldBe(xml);
    }
    [TestCase(254)]
    [TestCase(255)]
    [TestCase(448)]
    [TestCase(449)]
    [TestCase(18000)]
    public async Task Length_boundaries_reordered_resources_and_extension_URLs(int length)
    {
        string url = "urn:" + new string('a', length - 4);
        string json = """{"extension":[{"valueCode":"ok","url":""" + JsonSerializer.Serialize(url) +
            """},{"valueBoolean":false,"url":"urn:1\u0026b","id":"two"}],"resource\u0054ype":"Organization"}""";
        byte[] input = Encoding.UTF8.GetBytes(json);
        byte[] xml = Map(input, fromXml: false);
        XElement root = XElement.Parse(Encoding.UTF8.GetString(xml));
        XElement[] extensions = root.Elements(root.Name.Namespace + "extension").ToArray();
        extensions.Length.ShouldBe(2);
        extensions[0].Attribute("url")!.Value.ShouldBe(url);
        extensions[1].Attribute("url")!.Value.ShouldBe("urn:1&b");
        extensions[1].Attribute("id")!.Value.ShouldBe("two");
        extensions[1].Elements().Single().Attribute("value")!.Value.ShouldBe("false");
        (await ThroughPipesAsync(s_map, input, fromXml: false, split: length == 255)).ShouldBe(xml);
        var limited = XmlJsonTranscoder.ForFhirR4Directory(new() { MaxAttributes = 1 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => limited.JsonToXml(input, new ArrayBufferWriter<byte>()));
    }

    [Test]
    public void Token_storage_limits_include_decoded_names_and_container_framing()
    {
        byte[] input = """{"resourceType":"Organization","n\u0061me":"a"}"""u8.ToArray();
        // 6 + (2 + 12) + (2 + 12) + (2 + 4) + (2 + 1)
        var exact = XmlJsonTranscoder.ForFhirR4Directory(new() { MaxBufferedBytes = 43 });
        var sink = new ArrayBufferWriter<byte>();
        exact.JsonToXml(input, sink);
        sink.WrittenSpan.ToArray().ShouldBe(Map(input, fromXml: false));
        var limited = XmlJsonTranscoder.ForFhirR4Directory(new() { MaxBufferedBytes = 42 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => limited.JsonToXml(input, new ArrayBufferWriter<byte>()));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() =>
            Map("""{"resourceType":"Organization","extension":[{"url":"urn:\u0000","valueString":"ok"}]}"""u8.ToArray(), fromXml: false));
    }

    [Test]
    public void Primitive_element_enforces_depth_output_and_character_limits()
    {
        byte[] input = """{"resourceType":"Organization","name":"A&&&B"}"""u8.ToArray();
        byte[] expected = Map(input, fromXml: false);
        (expected.Length > input.Length).ShouldBeTrue();
        var exact = XmlJsonTranscoder.ForFhirR4Directory(new() { MaxDocumentBytes = expected.Length });
        var writer = new ArrayBufferWriter<byte>();
        exact.JsonToXml(input, writer);
        writer.WrittenSpan.ToArray().ShouldBe(expected);
        foreach (XmlJsonTranscodeOptions options in new XmlJsonTranscodeOptions[]
        {
            new() { MaxDocumentBytes = expected.Length - 1 },
            new() { MaxAttributes = 0 },
            new() { MaxDepth = 1 },
        })
        {
            var map = XmlJsonTranscoder.ForFhirR4Directory(options);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => map.JsonToXml(input, new ArrayBufferWriter<byte>()));
        }
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() =>
            Map("""{"resourceType":"Organization","name":"a\u0000b"}"""u8.ToArray(), fromXml: false));
    }
    [TestCase(50)]
    [TestCase(500)]
    public async Task Directory_pipeline_preserves_all_entries_and_nested_extensions(int size)
    {
        byte[] xml = XmlSerializer.SerializeToUtf8Bytes(FhirDirectoryFixtures.CreateDirectoryBundle(size), FhirDirectoryXmlContext.Default);
        // A single entry fits but the Bundle cannot fit in the reordering window.
        var map = XmlJsonTranscoder.ForFhirR4Directory(new() { MaxBufferedBytes = 8192 });
        byte[] json = await ThroughPipesAsync(map, xml, fromXml: true);
        using var body = JsonDocument.Parse(json);
        JsonElement root = body.RootElement;
        root.GetProperty("resourceType").GetString().ShouldBe("Bundle");
        // Derive the fixture generation from the source XML, independently of the
        // bridge. The original workload counted every entry. The R4 workload
        // distinguishes Organization matches from included Endpoint records.
        XNamespace fhir = "http://hl7.org/fhir";
        bool search = XElement.Parse(Encoding.UTF8.GetString(xml)).Elements(fhir + "entry")
            .First().Element(fhir + "search") is not null;
        root.GetProperty("total").GetInt32().ShouldBe(search ? size / 2 : size);
        JsonElement entries = root.GetProperty("entry");
        entries.GetArrayLength().ShouldBe(size);
        JsonElement org = entries[0].GetProperty("resource");
        org.GetProperty("resourceType").GetString().ShouldBe("Organization");
        entries[1].GetProperty("resource").GetProperty("resourceType").GetString().ShouldBe("Endpoint");
        org.GetProperty("contained")[0].GetProperty("resourceType").GetString().ShouldBe("Location");
        JsonElement extension = org.GetProperty("extension")[0];
        extension.GetProperty("url").GetString().ShouldBe(FhirNamespaces.SequoiaDomainsExt);
        if (search)
        {
            extension.GetProperty("valueCoding").GetProperty("code").GetString().ShouldBe("RCE");
            org.GetProperty("identifier").GetArrayLength().ShouldBe(3);
            org.GetProperty("meta").TryGetProperty("profile", out _).ShouldBeFalse();
            root.GetProperty("timestamp").GetString().ShouldBe("2026-04-01T12:00:00Z");
            for (int i = 0; i < size; i++)
                entries[i].GetProperty("search").GetProperty("mode").GetString().ShouldBe((i & 1) == 0 ? "match" : "include");
        }
        else
        {
            CheckLegacyExtension(extension);
            org.GetProperty("identifier").GetArrayLength().ShouldBe(2);
            org.GetProperty("meta").GetProperty("profile").ValueKind.ShouldBe(JsonValueKind.Array);
        }
        Equivalent(xml, await ThroughPipesAsync(map, json, fromXml: false));
    }

    private static void CheckLegacyExtension(JsonElement extension)
    {
        extension.GetProperty("extension")[0].GetProperty("valueCode").GetString().ShouldBe("RCE");
        extension.GetProperty("extension")[1].GetProperty("valueBoolean").GetBoolean().ShouldBeTrue();
    }

    [Test]
    public void Nested_extension_and_profile_array_survive_independently_of_search_fixtures()
    {
        byte[] xml = """
            <Organization xmlns="http://hl7.org/fhir">
              <meta><profile value="https://example.invalid/Organization"/></meta>
              <extension url="https://example.invalid/nested">
                <extension url="domain"><valueCode value="RCE"/></extension>
                <extension url="enabled"><valueBoolean value="true"/></extension>
              </extension>
            </Organization>
            """u8.ToArray();
        byte[] json = Map(xml, fromXml: true);
        using var doc = JsonDocument.Parse(json);
        CheckLegacyExtension(doc.RootElement.GetProperty("extension")[0]);
        doc.RootElement.GetProperty("meta").GetProperty("profile")[0].GetString().ShouldBe("https://example.invalid/Organization");
        Equivalent(xml, Map(json, fromXml: false));
    }

    [Test]
    public async Task Search_metadata_and_both_contact_shapes_survive_byte_splits()
    {
        byte[] xml = """
            <Bundle xmlns="http://hl7.org/fhir">
              <type value="searchset"/><total value="1"/>
              <entry>
                <resource><Organization>
                  <contact>
                    <purpose><coding><code value="ADMIN"/></coding></purpose>
                    <name>
                      <use value="official"/><text value="Alex Example"/><family value="Example"/>
                      <given value="Alex"/><given value="Jo"/><prefix value="Dr"/><suffix value="Jr"/>
                      <period><start value="2026-01-01"/></period>
                    </name>
                    <telecom><system value="phone"/><value value="202-555-0101"/></telecom>
                    <telecom><system value="email"/><value value="alex@example.invalid"/></telecom>
                    <address><text value="1 Example Lane"/><line value="1 Example Lane"/></address>
                  </contact>
                </Organization></resource>
                <search><mode value="match"/><score value="1.000"/></search>
              </entry>
              <entry>
                <resource><Endpoint>
                  <contact><system value="email"/><value value="help@example.invalid"/></contact>
                  <period><start value="2026-01-01"/><end value="2027-01-01"/></period>
                  <payloadType><text value="XML"/></payloadType>
                  <header value="X-Example: synthetic"/>
                </Endpoint></resource>
                <search><mode value="include"/></search>
              </entry>
            </Bundle>
            """u8.ToArray();
        byte[] json = await ThroughPipesAsync(s_map, xml, fromXml: true, split: true);
        using var doc = JsonDocument.Parse(json);
        JsonElement entries = doc.RootElement.GetProperty("entry");
        JsonElement search = entries[0].GetProperty("search");
        search.GetProperty("mode").GetString().ShouldBe("match");
        search.GetProperty("score").GetRawText().ShouldBe("1.000");
        entries[1].GetProperty("search").GetProperty("mode").GetString().ShouldBe("include");
        JsonElement contact = entries[0].GetProperty("resource").GetProperty("contact")[0];
        contact.GetProperty("name").GetProperty("given")[1].GetString().ShouldBe("Jo");
        contact.GetProperty("telecom")[1].GetProperty("value").GetString().ShouldBe("alex@example.invalid");
        JsonElement endpoint = entries[1].GetProperty("resource");
        endpoint.GetProperty("contact")[0].GetProperty("value").GetString().ShouldBe("help@example.invalid");
        endpoint.GetProperty("period").GetProperty("end").GetString().ShouldBe("2027-01-01");
        endpoint.GetProperty("header")[0].GetString().ShouldBe("X-Example: synthetic");
        Equivalent(xml, await ThroughPipesAsync(s_map, json, fromXml: false, split: true));
    }

    [Test]
    public void Standalone_resources_round_trip_including_location_scale()
    {
        FhirOrganization org = FhirDirectoryFixtures.CreateOrganization(0);
        CheckResource(org, "Organization");
        CheckResource(FhirDirectoryFixtures.CreateEndpoint(20), "Endpoint");
        CheckResource(org.Contained![0].Location!, "Location");

        static void CheckResource<T>(T resource, string expected)
        {
            byte[] xml = XmlSerializer.SerializeToUtf8Bytes(resource, FhirDirectoryXmlContext.Default);
            byte[] json = Map(xml, fromXml: true);
            using var doc = JsonDocument.Parse(json);
            doc.RootElement.GetProperty("resourceType").GetString().ShouldBe(expected);
            Equivalent(xml, Map(json, fromXml: false));
        }
    }

    [Test]
    public async Task Primitive_companions_and_mixed_XHTML_survive_byte_splits()
    {
        byte[] xml = """
            <f:Organization xmlns:f="http://hl7.org/fhir">
              <f:id value="test"/>
              <f:text><f:status value="generated"/><div xmlns="http://www.w3.org/1999/xhtml"><p lang="fr">A &amp; <b>café</b> 😀</p></div></f:text>
              <f:contained><f:Location><f:position><f:longitude value="-95.0000"/><f:latitude value="35.0000"/></f:position></f:Location></f:contained>
              <f:identifier id="identifier1"><f:value value="0123"/></f:identifier>
              <f:active id="a" value="false"><f:extension url="urn:test"><f:valueCode value="inactive"/></f:extension></f:active>
              <f:name><f:extension url="urn:missing"><f:valueString value="withheld"/></f:extension></f:name>
              <f:alias value="First"/>
              <f:alias><f:extension url="urn:missing"><f:valueString value="unknown"/></f:extension></f:alias>
              <f:alias id="last" value="Final"/>
              <f:alias value="After"/>
            </f:Organization>
            """u8.ToArray();
        byte[] json = await ThroughPipesAsync(s_map, xml, fromXml: true, split: true);
        using var body = JsonDocument.Parse(json);
        JsonElement root = body.RootElement;
        root.GetProperty("active").GetBoolean().ShouldBeFalse();
        root.GetProperty("_active").GetProperty("id").GetString().ShouldBe("a");
        root.TryGetProperty("name", out _).ShouldBeFalse();
        root.GetProperty("_name").GetProperty("extension")[0].GetProperty("valueString").GetString().ShouldBe("withheld");
        root.GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe("0123");
        root.GetProperty("alias").GetRawText().ShouldBe("""["First",null,"Final","After"]""");
        root.GetProperty("_alias")[0].ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("_alias")[2].GetProperty("id").GetString().ShouldBe("last");
        root.GetProperty("_alias")[3].ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("contained")[0].GetProperty("position").GetProperty("longitude").GetRawText().ShouldBe("-95.0000");
        XElement.Parse(root.GetProperty("text").GetProperty("div").GetString()!).Value.ShouldBe("A & café 😀");
        Equivalent(xml, await ThroughPipesAsync(s_map, json, fromXml: false, split: true));
    }

    [Test]
    public void Reordered_fields_and_escaped_keys_emit_XML_in_definition_order()
    {
        byte[] json = """
            {"entry":[{"resource":{"name":"A & B","_active":{"id":"x"},"active":true,"\u0069d":"one","resourceType":"Organization"}}],
            "total":1,"resourceType":"Bundle","type":"searchset"}
            """u8.ToArray();
        Equivalent("""
            <Bundle xmlns="http://hl7.org/fhir">
              <type value="searchset"/><total value="1"/>
              <entry><resource><Organization><id value="one"/><active id="x" value="true"/><name value="A &amp; B"/></Organization></resource></entry>
            </Bundle>
            """u8.ToArray(), Map(json, fromXml: false));
    }

    [Test]
    public async Task Large_entry_array_writes_before_EOF_and_rejects_a_late_header()
    {
        var map = XmlJsonTranscoder.ForFhirR4Directory(new() { MaxBufferedBytes = 128 });
        const string entry = """{"fullUrl":"urn:test","resource":{"resourceType":"Organization","name":"A"}}""";
        byte[] prefix = Encoding.UTF8.GetBytes("""{"resourceType":"Bundle","type":"searchset","entry":[""" + entry + "," + entry);
        var source = new Pipe();
        var sink = new Pipe();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task conversion = map.JsonToXmlAsync(source.Reader, sink.Writer, timeout.Token);
        await source.Writer.WriteAsync(prefix, timeout.Token);
        ReadResult first = await sink.Reader.ReadAsync(timeout.Token);
        Encoding.UTF8.GetString(first.Buffer).ShouldContain("<entry>",Case.Sensitive);
        sink.Reader.AdvanceTo(first.Buffer.End);
        conversion.IsCompleted.ShouldBeFalse();
        await source.Writer.WriteAsync("""],"total":2}"""u8.ToArray(), timeout.Token);
        await source.Writer.CompleteAsync();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => conversion);
        await source.Reader.CompleteAsync();
        await sink.Writer.CompleteAsync();
        await sink.Reader.CompleteAsync();
    }
    [TestCase("""{"resourceType":"Organization","contact":[{"system":"email"}]}""")]
    [TestCase("""{"resourceType":"Endpoint","contact":[{"name":{"text":"Alex"}}]}""")]
    [TestCase("""{"resourceType":"Organization","contact":[{"name":{"given":"Alex"}}]}""")]
    [TestCase("""{"resourceType":"Bundle","entry":[{"search":{"score":"1.000"}}]}""")]
    [TestCase("""{"resourceType":"Bundle","entry":[{"search":[{"mode":"match"}]}]}""")]
    [TestCase("""{"resourceType":"Organization","name":true}""")]
    [TestCase("""{"resourceType":"Organization","active":"false"}""")]
    [TestCase("""{"resourceType":"Organization","active":0}""")]
    [TestCase("""{"resourceType":"Organization","alias":[],"_alias":[{"id":"needed"}]}""")]
    [TestCase("""{"resourceType":"Organization","_alias":[],"alias":["needed"]}""")]
    [TestCase("""{"resourceType":"Bundle","total":"1"}""")]
    [TestCase("""{"resourceType":"Bundle","entry":[null]}""")]
    [TestCase("""{"resourceType":"Patient","name":"A"}""")]
    [TestCase("""{"resourceType":"Bundle","type":"searchset","entry":[]}""")]
    [TestCase("""{"resourceType":"Bundle","total":-1}""")]
    [TestCase("""{"resourceType":"Organization","_identifier":[]}""")]
    [TestCase("""{"resourceType":"Organization","resourceType":"Organization","id":"x"}""")]
    [TestCase("""{"resourceType":"Organization","id":"x","\u0069d":"y"}""")]
    [TestCase("""{"resourceType":"Organization","active":"true"}""")]
    [TestCase("""{"resourceType":"Organization","_active":{},"active":true}""")]
    [TestCase("""{"resourceType":"Organization","alias":[null]}""")]
    [TestCase("""{"resourceType":"Organization","alias":["a","b"],"_alias":[{"id":"a"}]}""")]
    [TestCase("""{"resourceType":"Organization","name":null}""")]
    [TestCase("""{"resourceType":"Organization","extension":[{"url":"urn:t","valueCode":"x","valueString":"y"}]}""")]
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<div xmlns='http://www.w3.org/1999/xhtml'><script/></div>"}}""")]
    [TestCase("""{"resourceType":"Organization","name":" \t\n"}""")]
    [TestCase("""{"resourceType":"Organization","_name":{"id":" "},"name":"a"}""")]
    [TestCase("""{"resourceType":"Organization","extension":[{"url":"\t","valueCode":"x"}]}""")]
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<div xmlns='http://www.w3.org/1999/xhtml'><p> </p></div>"}}""")]
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<div xmlns='http://www.w3.org/1999/xhtml'/>"}}""")]
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<?xml version='1.0'?><div xmlns='http://www.w3.org/1999/xhtml'>abc</div>"}}""")]
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<!--extra--><div xmlns='http://www.w3.org/1999/xhtml'>abc</div>"}}""")]
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<div xmlns='http://www.w3.org/1999/xhtml'>abc</div><?extra a?>"}}""")]
    public void Rejects_ambiguous_or_unsupported_JSON(string value) =>
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Map(Encoding.UTF8.GetBytes(value), fromXml: false));
    [TestCase("<Organization><name value='X'/></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><name xmlns='urn:other' value='X'/></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><active value='1'/></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><id/><name value='X'/></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><name value='X'/><id value='Y'/></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><extension><valueString value='A'/></extension></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><contained><Location><id value='x'/></Location><Endpoint><id value='y'/></Endpoint></contained></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><div>Wrong namespace</div></text></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><div xmlns='http://www.w3.org/1999/xhtml' onclick='foo'>Unsafe</div></text></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><name value=' &#xA; '/></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><name id=' ' value='a'/></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><extension url=' '><valueCode value='a'/></extension></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><div xmlns='http://www.w3.org/1999/xhtml'/></text></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><div xmlns='http://www.w3.org/1999/xhtml'><p> </p></div></text></Organization>")]
    public void Rejects_ambiguous_or_unsupported_XML(string value) =>
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Map(Encoding.UTF8.GetBytes(value), fromXml: true));
    [TestCase(8192)]
    [TestCase(1048576)]
    public async Task Stream_adapters_preserve_data_and_ownership_under_concurrent_use(int window)
    {
        byte[] xml = XmlSerializer.SerializeToUtf8Bytes(FhirDirectoryFixtures.CreateDirectoryBundle(50), FhirDirectoryXmlContext.Default);
        var map = XmlJsonTranscoder.ForFhirR4Directory(new() { MaxBufferedBytes = window });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await Task.WhenAll(ExchangeAsync(), ExchangeAsync());

        async Task ExchangeAsync()
        {
            await Task.Yield();
            await using var source = new MemoryStream(xml, writable: false);
            await using var json = new MemoryStream();
            await using var destination = new MemoryStream();
            await map.XmlToJsonAsync(source, json, timeout.Token);
            source.CanRead.ShouldBeTrue();
            json.CanWrite.ShouldBeTrue();
            json.Position = 0;
            await map.JsonToXmlAsync(json, destination, timeout.Token);
            json.CanRead.ShouldBeTrue();
            destination.CanWrite.ShouldBeTrue();
            Equivalent(xml, destination.ToArray());
        }
    }

    [Test]
    public void Shipping_assemblies_do_not_reference_models_or_document_trees()
    {
        // Inspect all IL type references, including those inside newobj instructions.
        foreach (Assembly assembly in new[] { typeof(XmlJsonTranscoder).Assembly, typeof(FhirDirectoryBridge).Assembly })
        {
            using var stream = File.OpenRead(assembly.Location);
            using var pe = new PEReader(stream);
            MetadataReader md = pe.GetMetadataReader();
            foreach (TypeReferenceHandle handle in md.TypeReferences)
            {
                TypeReference type = md.GetTypeReference(handle);
                string ns = md.GetString(type.Namespace);
                (ns is "System.Xml.Linq" or "System.Text.Json.Nodes" or "CoreXml.Healthcare.Contracts.Fhir").ShouldBeFalse();
                (md.GetString(type.Name) is "XmlDocument" or "JsonDocument" or "JsonElement" or "XPathDocument").ShouldBeFalse();
            }
        }
    }

    private static async Task<byte[]> ThroughPipesAsync(XmlJsonTranscoder map, byte[] input, bool fromXml, bool split = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var source = new Pipe(split ? new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1) : PipeOptions.Default);
        await using var output = new MemoryStream();
        PipeWriter writer = PipeWriter.Create(output, new StreamPipeWriterOptions(leaveOpen: true));
        Task conversion = fromXml
            ? map.XmlToJsonAsync(source.Reader, writer, timeout.Token)
            : map.JsonToXmlAsync(source.Reader, writer, timeout.Token);

        int step = split ? 1 : 16001;
        for (int i = 0; i < input.Length; i += step)
        {
            Task write = source.Writer.WriteAsync(input.AsMemory(i, Math.Min(step, input.Length - i)), timeout.Token).AsTask();
            if (await Task.WhenAny(write, conversion) == conversion) await conversion;
            await write;
        }
        await source.Writer.CompleteAsync();
        await conversion;
        await source.Reader.CompleteAsync();
        await writer.CompleteAsync();
        return output.ToArray();
    }

    private static byte[] Map(byte[] input, bool fromXml)
    {
        var output = new ArrayBufferWriter<byte>();
        if (fromXml) s_map.XmlToJson(input, output);
        else s_map.JsonToXml(input, output);
        return output.WrittenSpan.ToArray();
    }

    private static void Equivalent(byte[] expected, byte[] actual)
    {
        // Expanded element and attribute names, ordinal child order and exact
        // lexical values, ignoring prefix choices, indentation and the prolog.
        XElement left = Normalize(XElement.Parse(Encoding.UTF8.GetString(expected)));
        XElement right = Normalize(XElement.Parse(Encoding.UTF8.GetString(actual)));
        XNode.DeepEquals(left, right).ShouldBeTrue("Directory round-trip changed an XML field.");

        static XElement Normalize(XElement current) => new(current.Name,
            current.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal),
            current.Nodes().Select(node => node is XElement e ? Normalize(e) : node));
    }
}
