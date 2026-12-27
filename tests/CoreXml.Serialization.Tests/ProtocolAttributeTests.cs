using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ProtocolAttributeTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string UnsupportedNil = "The xsi:nil attribute is not supported on this element.";
    private static readonly string[] Lexicals = ["true", "false", "1", "0", "not-a-boolean"];

    public static IEnumerable<object[]> EntryCases() => from lexical in Lexicals from content in new[] { "value", "empty", "self-closing", "text" } select new object[] { lexical, content };
    [TestCaseSource(nameof(EntryCases))]
    public void Recognized_Entry_rejects_nil_in_both_modes_before_examining_value_content(string lexical, string content)
    {
        foreach (var mode in Enum.GetValues<XmlUnmappedMemberHandling>())
        for (int profile = 0; profile < 3; profile++)
        for (int route = 0; route < 4; route++)
        foreach (bool nested in new[] { false, true })
        {
            string body = content switch { "value" => nested ? "<Value><Name>ok</Name></Value>" : "<Value>1</Value>", "text" => "payload", _ => "" };
            string entry = "<Entry xmlns:p='" + Xsi + "' key='k' p:nil='" + lexical + "'" + (string.Equals(content, "self-closing", StringComparison.Ordinal) ? "/>" : ">" + body + "</Entry>");
            string xml = nested ? "<record xmlns='urn:root'><Map xmlns=''>" + entry + "</Map></record>" : "<Dictionary>" + entry + "</Dictionary>";
            var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => {
                if (nested) Read<Record>(xml, mode, profile, route);
                else Read<Dictionary<string, int>>(xml, mode, profile, route);
            });
            failure.Message.ShouldContain(UnsupportedNil,Shouldly.Case.Sensitive);
            (failure.LineNumber > 0).ShouldBeTrue(); (failure.LinePosition > 0).ShouldBeTrue();
        }
    }

    public static IEnumerable<object[]> ValueCases() => from host in new[] { "scalar", "object", "list", "dictionary", "Item", "Value", "member" } from lexical in Lexicals select new object[] { host, lexical };
    [TestCaseSource(nameof(ValueCases))]
    public void Value_hosts_keep_boolean_nil_semantics_in_all_input_routes(string host, string lexical)
    {
        foreach (var mode in Enum.GetValues<XmlUnmappedMemberHandling>())
        for (int profile = 0; profile < 3; profile++)
        for (int route = 0; route < 4; route++)
        {
            if (string.Equals(lexical, "not-a-boolean", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => CheckHost(host, lexical, mode, profile, route));
            else CheckHost(host, lexical, mode, profile, route);
        }
    }

    private static void CheckHost(string host, string lexical, XmlUnmappedMemberHandling mode, int profile, int route)
    {
        bool nil = lexical is "true" or "1"; string? expected = nil ? null : "ok";
        string attribute = " xmlns:p='" + Xsi + "' p:nil='" + lexical + "'";
        string Element(string name, string value) => "<" + name + attribute + ">" + value + "</" + name + ">";
        string text = nil ? "" : "ok";
        switch (host)
        {
            case "scalar": Read<string>(Element("String", text), mode, profile, route).ShouldBe(expected); break;
            case "object":
                var child = Read<Child>(Element("Child", nil ? "" : "<Name>ok</Name>"), mode, profile, route);
                if (nil) child.ShouldBeNull(); else { child.ShouldNotBeNull(); child.Name.ShouldBe("ok"); }
                break;
            case "list":
                var list = Read<List<string?>>(Element("List", nil ? "" : "<Item>ok</Item>"), mode, profile, route);
                if (nil) list.ShouldBeNull(); else { list.ShouldNotBeNull(); list.ShouldHaveSingleItem().ShouldBe("ok"); }
                break;
            case "dictionary":
                var dictionary = Read<Dictionary<string, string?>>(Element("Dictionary", nil ? "" : "<Entry key='k'><Value>ok</Value></Entry>"), mode, profile, route);
                if (nil) dictionary.ShouldBeNull(); else { dictionary.ShouldNotBeNull(); dictionary["k"].ShouldBe("ok"); }
                break;
            case "Item": (Read<List<string?>>("<List>" + Element("Item", text) + "</List>", mode, profile, route)!).ShouldHaveSingleItem().ShouldBe(expected); break;
            case "Value": Read<Dictionary<string, string?>>("<Dictionary><Entry key='k'>" + Element("Value", text) + "</Entry></Dictionary>", mode, profile, route)!["k"].ShouldBe(expected); break;
            default:
                var required = Read<RequiredRecord>("<RequiredRecord>" + Element("Value", text) + "</RequiredRecord>", mode, profile, route);
                required.ShouldNotBeNull(); required.Value.ShouldBe(expected); break;
        }
    }
    [TestCase("q:nil='not-a-boolean'")]
    [TestCase("p:Nil='not-a-boolean'")]
    [TestCase("nil='not-a-boolean'")]
    [TestCase("p:type='opaque'")]
    public void Only_exact_expanded_nil_is_control_other_attributes_keep_unknown_policy(string attribute)
    {
        string declarations = " xmlns:p='" + Xsi + "' xmlns:q='urn:other' ";
        foreach (var mode in Enum.GetValues<XmlUnmappedMemberHandling>())
        for (int profile = 0; profile < 3; profile++)
        for (int route = 0; route < 4; route++)
        foreach (bool entry in new[] { false, true })
        {
            string xml = entry ? "<Dictionary" + declarations + "><Entry key='k' " + attribute + "><Value>ok</Value></Entry></Dictionary>" : "<String" + declarations + attribute + ">ok</String>";
            void ReadUnknown()
            {
                if (entry) Read<Dictionary<string, string>>(xml, mode, profile, route)!["k"].ShouldBe("ok");
                else Read<string>(xml, mode, profile, route).ShouldBe("ok");
            }
            if (mode == XmlUnmappedMemberHandling.Skip) ReadUnknown();
            else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(ReadUnknown).Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void Key_admission_duplicate_keys_and_required_presence_are_unchanged()
    {
        foreach (var mode in Enum.GetValues<XmlUnmappedMemberHandling>())
        for (int profile = 0; profile < 3; profile++)
        for (int route = 0; route < 4; route++)
        {
            Read<Dictionary<string, int>>("<Dictionary xmlns:p='urn:unused'><Entry key='k'><Value>1</Value></Entry></Dictionary>", mode, profile, route)!["k"].ShouldBe(1);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<Dictionary<string, int>>("<Dictionary><Entry><Value>1</Value></Entry></Dictionary>", mode, profile, route)).Message.ShouldContain("needs a key",Shouldly.Case.Sensitive);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<Dictionary<string, int>>("<Dictionary xmlns:q='urn:key'><Entry q:key='k'><Value>1</Value></Entry></Dictionary>", mode, profile, route)).Message.ShouldContain("needs a key",Shouldly.Case.Sensitive);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<Dictionary<string, int>>("<Dictionary><Entry key='k'><Value>1</Value></Entry><Entry key='k'><Value>2</Value></Entry></Dictionary>", mode, profile, route)).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<RequiredRecord>("<RequiredRecord/>", mode, profile, route));
            string misplaced = "<Dictionary key='ignored'><Entry key='k'><Value>1</Value></Entry></Dictionary>";
            if (mode == XmlUnmappedMemberHandling.Skip) Read<Dictionary<string, int>>(misplaced, mode, profile, route)!["k"].ShouldBe(1);
            else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<Dictionary<string, int>>(misplaced, mode, profile, route)).Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void Real_nil_preserves_nullability_content_and_whitespace_rules()
    {
        foreach (var mode in Enum.GetValues<XmlUnmappedMemberHandling>())
        for (int profile = 0; profile < 3; profile++)
        for (int route = 0; route < 4; route++)
        foreach (string lexical in new[] { "true", "1" })
        {
            string attribute = " xmlns:p='" + Xsi + "' p:nil='" + lexical + "'";
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<int>("<Int32" + attribute + "/>", mode, profile, route));
            Read<int?>("<Int32" + attribute + "/>", mode, profile, route).ShouldBeNull();
            Read<string>("<String" + attribute + "> \r\n\t</String>", mode, profile, route).ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<string>("<String" + attribute + ">not-empty</String>", mode, profile, route));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<List<string>>("<List" + attribute + "><Item>not-empty</Item></List>", mode, profile, route));
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Entry_guard_does_not_invoke_value_factories_or_converters_or_retry_and_keeps_prior_effects(bool priorEntry)
    {
        foreach (var mode in Enum.GetValues<XmlUnmappedMemberHandling>())
        {
            int queries = 0, factories = 0, setters = 0, fallback = 0;
            var info = new XmlTypeInfo(typeof(Child), "Child", () => { factories++; return new Child(); }, [
                new XmlPropertyInfo("Name", typeof(string), o => ((Child)o).Name, (o, value) => { setters++; ((Child)o).Name = (string)value!; })
            ]);
            var options = new XmlSerializerOptions { UnmappedMemberHandling = mode, TypeInfoResolver = XmlTypeInfoResolver.Combine(
                new Probe(t => { queries++; return t == typeof(Child) ? info : null; }), new Probe(_ => { fallback++; return null; })) };
            string first = priorEntry ? "<Entry key='first'><Value><Name>before</Name></Value></Entry>" : "";
            string xml = "<Dictionary xmlns:p='" + Xsi + "'>" + first + "<Entry key='bad' p:nil='false'><Value><Name>after</Name></Value></Entry></Dictionary>";
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, Child>>(xml, options)).Message.ShouldContain(UnsupportedNil,Shouldly.Case.Sensitive);
            queries.ShouldBe(priorEntry ? 1 : 0); factories.ShouldBe(priorEntry ? 1 : 0); setters.ShouldBe(priorEntry ? 1 : 0); fallback.ShouldBe(0);
            var converter = new CountingIntConverter();
            var converted = new XmlSerializerOptions { UnmappedMemberHandling = mode }; converted.Converters.Add(converter);
            first = priorEntry ? "<Entry key='first'><Value>1</Value></Entry>" : "";
            xml = "<Dictionary xmlns:p='" + Xsi + "'>" + first + "<Entry key='bad' p:nil='false'><Value>2</Value></Entry></Dictionary>";
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>(xml, converted)).Message.ShouldContain(UnsupportedNil,Shouldly.Case.Sensitive);
            converter.Calls.ShouldBe(priorEntry ? 1 : 0);
        }
    }

    [Test]
    public void Error_uses_native_attribute_location_and_missing_key_still_precedes_nil()
    {
        string xml = "<Dictionary xmlns:p='" + Xsi + "'>\n  <Entry key='k' p:nil='0'><Value>1</Value></Entry>\n</Dictionary>";
        using var text = new StringReader(xml);
        using var native = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        native.ReadToDescendant("Entry").ShouldBeTrue(); native.MoveToAttribute("nil", Xsi).ShouldBeTrue();
        var location = native.ShouldBeAssignableTo<IXmlLineInfo>();
        foreach (var mode in Enum.GetValues<XmlUnmappedMemberHandling>())
        {
            var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<Dictionary<string, int>>(xml, mode, 0, 0));
            failure.LineNumber.ShouldBe(location.LineNumber); failure.LinePosition.ShouldBe(location.LinePosition);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<Dictionary<string, int>>("<Dictionary xmlns:p='" + Xsi + "'><Entry p:nil='true'/></Dictionary>", mode, 0, 0)).Message.ShouldContain("needs a key",Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void Duplicate_expanded_nil_is_parser_rejected_and_unknown_subtrees_are_not_control_scanned()
    {
        foreach (var mode in Enum.GetValues<XmlUnmappedMemberHandling>())
        {
            string duplicate = "<Dictionary xmlns:p='" + Xsi + "' xmlns:q='" + Xsi + "'><Entry key='k' p:nil='false' q:nil='true'><Value>1</Value></Entry></Dictionary>";
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<Dictionary<string, int>>(duplicate, mode, 0, 0));
            string skipped = "<Dictionary xmlns:p='" + Xsi + "'><Unknown p:nil='not-a-boolean'/></Dictionary>";
            if (mode == XmlUnmappedMemberHandling.Skip) (Read<Dictionary<string, int>>(skipped, mode, 0, 0)!).ShouldBeEmpty();
            else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read<Dictionary<string, int>>(skipped, mode, 0, 0)).Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
        }
    }

    private static T? Read<T>(string xml, XmlUnmappedMemberHandling mode, int profile, int route)
    {
        var options = new XmlSerializerOptions { UnmappedMemberHandling = mode };
        XmlSerializerContext? context = null;
        if (profile == 1) options.TypeInfoResolver = TestContext.Default;
        else if (profile == 2) context = new TestContext(options);
        switch (route)
        {
            case 0: return context is null ? Serializer.Deserialize<T>(xml, options) : Serializer.Deserialize<T>(xml, context);
            case 1: return (T?)(context is null ? Serializer.Deserialize(xml, typeof(T), options) : Serializer.Deserialize(xml, typeof(T), context));
            case 2:
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
                {
                    try { return context is null ? Serializer.Deserialize<T>(stream, options) : Serializer.Deserialize<T>(stream, context); }
                    finally { stream.CanRead.ShouldBeTrue(); }
                }
            default:
                var bytes = Encoding.UTF8.GetBytes(xml);
                return context is null ? Serializer.Deserialize<T>(bytes.AsSpan(), options) : Serializer.Deserialize<T>(bytes.AsSpan(), context);
        }
    }

    private sealed class Probe(Func<Type, XmlTypeInfo?> query) : IXmlTypeInfoResolver
    { public XmlTypeInfo? GetTypeInfo(Type type) => query(type); }
    private sealed class CountingIntConverter : XmlConverter<int>
    {
        internal int Calls;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Calls++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
}
