using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using System.Xml;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class GeneratedSettingsTests
{
    [Test]
    public void Attribute_getters_match_General_but_are_declaration_values_not_runtime_setters()
    {
        var attribute = new XmlSourceGenerationOptionsAttribute(); var general = new XmlSerializerOptions();
        attribute.WriteIndented.ShouldBe(general.WriteIndented); attribute.IgnoreNullValues.ShouldBe(general.IgnoreNullValues); attribute.AllowDtd.ShouldBe(general.AllowDtd);
        attribute.MaxDepth.ShouldBe(general.MaxDepth); attribute.MaxCharactersInDocument.ShouldBe(general.MaxCharactersInDocument);
        attribute.MaxCharactersFromEntities.ShouldBe(general.MaxCharactersFromEntities); attribute.UnmappedMemberHandling.ShouldBe(general.UnmappedMemberHandling);
        attribute.MaxDepth = 0; attribute.MaxDepth.ShouldBe(0); ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => general.MaxDepth = 0);
    }
    [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)]
    public void Default_zero_null_and_supplied_profiles_match_reflection_across_all_eight_routes(int profile)
    {
        var supplied = new XmlSerializerOptions { MaxDepth = 6, MaxCharactersInDocument = 8192, MaxCharactersFromEntities = 128 };
        var context = profile switch { 0 => AllSettingsContext.Default, 1 => new AllSettingsContext(), 2 => new AllSettingsContext(null), _ => new AllSettingsContext(supplied) };
        var reflection = profile == 3 ? new XmlSerializerOptions { MaxDepth = 6, MaxCharactersInDocument = 8192, MaxCharactersFromEntities = 128 } : Configured();
        var actual = context.Options; actual.IsReadOnly.ShouldBeTrue(); actual.TypeInfoResolver.ShouldBeSameAs(context); context.Options.ShouldBeSameAs(actual);
        actual.WriteIndented.ShouldBe(reflection.WriteIndented); actual.IgnoreNullValues.ShouldBe(reflection.IgnoreNullValues); actual.AllowDtd.ShouldBe(reflection.AllowDtd);
        actual.MaxDepth.ShouldBe(reflection.MaxDepth); actual.MaxCharactersInDocument.ShouldBe(reflection.MaxCharactersInDocument);
        actual.MaxCharactersFromEntities.ShouldBe(reflection.MaxCharactersFromEntities); actual.UnmappedMemberHandling.ShouldBe(reflection.UnmappedMemberHandling);
        actual.Converters.ShouldBeEmpty(); if (profile == 3) actual.ShouldBeSameAs(supplied);
        var value = new ContextOptionsModel { Value = 7 }; string expected = Serializer.Serialize(value, reflection);
        expected.Contains('\n').ShouldBe(profile != 3); expected.Contains("nil=").ShouldBe(profile == 3);
        Serializer.Serialize(value, context).ShouldBe(expected); Serializer.Serialize(value, typeof(ContextOptionsModel), context).ShouldBe(expected);
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, context); Encoding.UTF8.GetString(bytes).ShouldBe(expected);
        using (var output = new MemoryStream()) { Serializer.Serialize(output, value, context); output.ToArray().ShouldBe(bytes); output.CanWrite.ShouldBeTrue(); }
        Check(Serializer.Deserialize<ContextOptionsModel>(expected, context)); Check((ContextOptionsModel?)Serializer.Deserialize(expected, typeof(ContextOptionsModel), context));
        using (var input = new MemoryStream(bytes)) { Check(Serializer.Deserialize<ContextOptionsModel>(input, context)); input.CanRead.ShouldBeTrue(); }
        Check(Serializer.Deserialize<ContextOptionsModel>(bytes.AsSpan(), context));
        AllSettingsContext.Default.ContextOptionsModel.ShouldBeSameAs(context.ContextOptionsModel);
    }

    [Test]
    public void Required_nil_presence_and_namespace_identity_are_not_changed_by_ignore_null_defaults()
    {
        var context = AllSettingsContext.Default; var options = Configured();
        string nil = Serializer.Serialize(new RequiredRecord(), context); nil.ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive); nil.ShouldBe(Serializer.Serialize(new RequiredRecord(), options));
        Serializer.Deserialize<RequiredRecord>(nil, context)!.Value.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<RequiredRecord>("<RequiredRecord/>", context));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<RequiredRecord>("<RequiredRecord><Value/><Value/></RequiredRecord>", context));
        var value = new Record { Label = "namespace", Id = 2 };
        string xml = Serializer.Serialize(value, context); xml.ShouldBe(Serializer.Serialize(value, Configured()));
        xml.ShouldContain("urn:field",Shouldly.Case.Sensitive); Serializer.Deserialize<Record>(xml, context)!.Label.ShouldBe("namespace");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Record>("<record xmlns='urn:root'><label xmlns='urn:wrong'>x</label></record>", context));
    }

    [Test]
    public void Metadata_external_options_and_concurrent_instances_stay_isolated_from_attribute_defaults()
    {
        var context = new AllSettingsContext(); var other = new AllSettingsContext(); other.ContextOptionsModel.ShouldBeSameAs(context.ContextOptionsModel);
        var external = new XmlSerializerOptions { TypeInfoResolver = context };
        string xml = Serializer.Serialize(new ContextOptionsModel { Value = 7 }, external); xml.ShouldNotContain('\n'); xml.ShouldContain("nil=",Shouldly.Case.Sensitive);
        context.Options.ShouldNotBeSameAs(external); other.Options.ShouldNotBeSameAs(context.Options); context.Options.WriteIndented.ShouldBeTrue();
        var cold = new AllSettingsContext(); var options = new XmlSerializerOptions[32];
        Parallel.For(0, options.Length, i => { options[i] = cold.Options; var value = new ContextOptionsModel { Value = i }; Serializer.Deserialize<ContextOptionsModel>(Serializer.Serialize(value, cold), cold)!.Value.ShouldBe(i); });
        options.ShouldAllMatch(o => { o.ShouldBeSameAs(options[0]); o.TypeInfoResolver.ShouldBeSameAs(cold); o.IsReadOnly.ShouldBeTrue(); });
    }
    [TestCase("scalar")] [TestCase("object")] [TestCase("list")] [TestCase("dictionary")] [TestCase("nil")] [TestCase("child-namespace")]
    public void Generated_unmapped_policy_reaches_each_value_host_without_blanket_xsi_exemption(string host)
    {
        string attribute = " xmlns:p='urn:extra' p:unknown='x'";
        void Read(XmlSerializerContext context) {
            switch (host) {
                case "scalar": Serializer.Deserialize<string>("<String" + attribute + ">ok</String>", context).ShouldBe("ok"); break;
                case "list": (Serializer.Deserialize<List<int>>("<List" + attribute + "><Item>7</Item></List>", context)!).ShouldHaveSingleItem().ShouldBe(7); break;
                case "dictionary": Serializer.Deserialize<Dictionary<string, int>>("<Dictionary" + attribute + "><Entry key='k'><Value>7</Value></Entry></Dictionary>", context)!["k"].ShouldBe(7); break;
                case "nil": Serializer.Deserialize<ContextOptionsModel>("<wire" + attribute + " xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", context).ShouldBeNull(); break;
                case "child-namespace": Serializer.Deserialize<ContextOptionsModel>("<wire><p:Value xmlns:p='urn:wrong'/><Value>7</Value></wire>", context)!.Value.ShouldBe(7); break;
                default: Serializer.Deserialize<ContextOptionsModel>("<wire" + attribute + "><Value>7</Value></wire>", context)!.Value.ShouldBe(7); break;
            }
        }
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Read(AllSettingsContext.Default)); Read(SkipSettingsContext.Default);
    }

    [Test]
    public void Structural_entry_nil_still_rejects_in_both_generated_unmapped_profiles()
    {
        const string xml = "<Dictionary><Entry key='k' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='false'><Value>7</Value></Entry></Dictionary>";
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { AllSettingsContext.Default, SkipSettingsContext.Default })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>(xml, context)).Message.ShouldContain("The xsi:nil attribute is not supported on this element.",Shouldly.Case.Sensitive);
    }
    [TestCase("dtd")] [TestCase("depth-skipped")] [TestCase("document-skipped")] [TestCase("entities-skipped")] [TestCase("external")] [TestCase("external-subset")]
    public void Generated_reader_limits_cover_skipped_content_and_keep_external_denial_and_ownership(string policy)
    {
        XmlSerializerContext context = SkipSettingsContext.Default; string xml, message;
        switch (policy) {
            case "dtd": context = NoDtdSettingsContext.Default; xml = "<!DOCTYPE wire [<!ENTITY e '7'>]><wire><Value>&e;</Value></wire>"; message = "DTD"; break;
            case "depth-skipped": xml = "<wire><ignored><a><b/></a></ignored></wire>"; message = "XML element nesting limit exceeded."; break;
            case "document-skipped": xml = "<wire><ignored>" + new string('x', 300) + "</ignored></wire>"; message = "XML document character limit exceeded."; break;
            case "entities-skipped": xml = "<!DOCTYPE wire [<!ENTITY e '12345'>]><wire><ignored>&e;</ignored></wire>"; message = "XML expanded entity character limit exceeded."; break;
            case "external": xml = "<!DOCTYPE wire [<!ENTITY e SYSTEM 'urn:stx:blocked'>]><wire><Value>&e;</Value></wire>"; message = "External XML entities and DTDs are not permitted."; break;
            default: xml = "<!DOCTYPE wire SYSTEM 'urn:stx:blocked'><wire/>"; message = "External XML entities and DTDs are not permitted."; break;
        }
        void CheckPolicy(Action read)
        {
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(read);
            error.Message.ShouldContain(message,Shouldly.Case.Sensitive);
            ParserErrorCode? code = policy switch { "depth-skipped" => ParserErrorCode.ElementNestingLimit, "document-skipped" => ParserErrorCode.DocumentLimit, "entities-skipped" => ParserErrorCode.EntityLimit, _ => null };
            if (code is { } quota)
            {
                var failure = error.InnerException.ShouldBeOfType<ParserFailure>();
                failure.Code.ShouldBe(quota); failure.RawMessage.ShouldBe(message);
            }
        }
        foreach (bool bytes in new[] { false, true }) {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml)); using var text = new StringReader(xml);
            CheckPolicy(() => { using var reader = bytes ? context.Options.CreateReader(stream) : context.Options.CreateReader(text); while (reader.Read()) { } });
            stream.CanRead.ShouldBeTrue(); _ = text.Peek();
        }
        CheckPolicy(() => Serializer.Deserialize<ContextOptionsModel>(xml, context));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        CheckPolicy(() => Serializer.Deserialize<ContextOptionsModel>(input, context)); input.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Generated_DTD_optin_and_reader_only_quotas_do_not_redefine_write_limits()
    {
        var context = SkipSettingsContext.Default;
        Serializer.Deserialize<ContextOptionsModel>("<!DOCTYPE wire [<!ENTITY e '7'>]><wire><Value>&e;</Value></wire>", context)!.Value.ShouldBe(7);
        string xml = Serializer.Serialize(new ContextOptionsModel { Label = new string('x', 300) }, context); (xml.Length > context.Options.MaxCharactersInDocument).ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ContextOptionsModel>(xml, context));
        var value = new Child { Next = new Child { Next = new Child() } };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(value, context)).Message.ShouldContain("XML depth exceeds the limit of 3",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Generated_character_budget_counts_UTF16_not_bytes_and_stream_decoding_remains_native()
    {
        const string xml = "<r>😀</r>"; xml.Length.ShouldBe(9); Encoding.UTF8.GetByteCount(xml).ShouldBe(11);
        var generated = new CharacterSettingsContext(); var below = new CharacterSettingsContext(new XmlSerializerOptions { MaxCharactersInDocument = 8 });
        var bootstrap = new CharacterSettingsContext(new XmlSerializerOptions { MaxCharactersInDocument = 11 });
        // Legacy name retained: only the independent BCL UTF8 bootstrap charges 11; the owned reader charges 9 decoded UTF16 units.
        foreach (int encoding in new[] { 0, 1, 2 }) {
            byte[] bytes = encoding == 2 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray() : Encoding.UTF8.GetBytes(xml);
            foreach (var context in new[] { generated, below, bootstrap }) {
                using var text = new StringReader(xml); using var stream = new MemoryStream(bytes);
                using var nativeText = new StringReader(xml); using var nativeStream = new MemoryStream(bytes);
                void Read(bool native) {
                    var settings = new XmlReaderSettings { MaxCharactersInDocument = context.Options.MaxCharactersInDocument, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = false };
                    if (native)
                    {
                        using var reader = encoding == 0 ? XmlReader.Create(nativeText, settings) : XmlReader.Create(nativeStream, settings);
                        reader.MoveToContent(); reader.ReadElementContentAsString().ShouldBe("😀"); reader.Read().ShouldBeFalse();
                    }
                    else
                    {
                        using var reader = encoding == 0 ? context.Options.CreateReader(text) : context.Options.CreateReader(stream);
                        reader.MoveToContent(); reader.ReadElementContentAsString().ShouldBe("😀"); reader.Read().ShouldBeFalse();
                    }
                }
                var nativeError = TestRecord.Exception(() => Read(true)); var error = TestRecord.Exception(() => Read(false));
                bool nativeAccepts = context.Options.MaxCharactersInDocument >= (encoding == 1 ? 11 : 9);
                if (nativeAccepts) nativeError.ShouldBeNull();
                else nativeError.ShouldBeOfType<XmlException>().Message.ShouldContain("MaxCharactersInDocument",Shouldly.Case.Sensitive);
                if (context.Options.MaxCharactersInDocument >= 9) error.ShouldBeNull();
                else
                {
                    var actualError = error.ShouldBeOfType<XmlProcessingException>();
                    actualError.Message.ShouldContain("XML document character limit exceeded.",Shouldly.Case.Sensitive);
                    var failure = actualError.InnerException.ShouldBeOfType<ParserFailure>();
                    failure.Code.ShouldBe(ParserErrorCode.DocumentLimit);
                    failure.RawMessage.ShouldBe("XML document character limit exceeded.");
                }
                stream.CanRead.ShouldBeTrue(); nativeStream.CanRead.ShouldBeTrue(); _ = text.Peek(); _ = nativeText.Peek();
            }
        }
        generated.Options.MaxCharactersInDocument.ShouldBe(9); below.Options.MaxCharactersInDocument.ShouldBe(8); bootstrap.Options.MaxCharactersInDocument.ShouldBe(11);
    }

    private static XmlSerializerOptions Configured() => new() { WriteIndented = true, IgnoreNullValues = true, AllowDtd = true, MaxDepth = 8,
        MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 64, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
    private static void Check(ContextOptionsModel? value) { value.ShouldNotBeNull(); value.Value.ShouldBe(7); value.Label.ShouldBeNull(); }
}

[XmlSourceGenerationOptions(WriteIndented = true, IgnoreNullValues = true, AllowDtd = true, MaxDepth = 8,
    MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 64, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow)]
[XmlSerializable(typeof(ContextOptionsModel))] [XmlSerializable(typeof(Record))] [XmlSerializable(typeof(RequiredRecord))]
public partial class AllSettingsContext : XmlSerializerContext;

[XmlSourceGenerationOptions(WriteIndented = false, IgnoreNullValues = false, AllowDtd = true, MaxDepth = 3,
    MaxCharactersInDocument = 256, MaxCharactersFromEntities = 4, UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip)]
[XmlSerializable(typeof(ContextOptionsModel))] [XmlSerializable(typeof(Record))]
public partial class SkipSettingsContext : XmlSerializerContext;

[XmlSourceGenerationOptions(AllowDtd = false)] [XmlSerializable(typeof(ContextOptionsModel))]
public partial class NoDtdSettingsContext : XmlSerializerContext;

[XmlSourceGenerationOptions(MaxCharactersInDocument = 9)] [XmlSerializable(typeof(ContextOptionsModel))]
public partial class CharacterSettingsContext : XmlSerializerContext;
