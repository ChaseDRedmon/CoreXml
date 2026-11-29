using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class GeneratedSettingsTests
{
    [Fact]
    public void Attribute_getters_match_General_but_are_declaration_values_not_runtime_setters()
    {
        var attribute = new XmlSourceGenerationOptionsAttribute(); var general = new XmlSerializerOptions();
        Assert.Equal(general.WriteIndented, attribute.WriteIndented); Assert.Equal(general.IgnoreNullValues, attribute.IgnoreNullValues); Assert.Equal(general.AllowDtd, attribute.AllowDtd);
        Assert.Equal(general.MaxDepth, attribute.MaxDepth); Assert.Equal(general.MaxCharactersInDocument, attribute.MaxCharactersInDocument);
        Assert.Equal(general.MaxCharactersFromEntities, attribute.MaxCharactersFromEntities); Assert.Equal(general.UnmappedMemberHandling, attribute.UnmappedMemberHandling);
        attribute.MaxDepth = 0; Assert.Equal(0, attribute.MaxDepth); Assert.Throws<ArgumentOutOfRangeException>(() => general.MaxDepth = 0);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void Default_zero_null_and_supplied_profiles_match_reflection_across_all_eight_routes(int profile)
    {
        var supplied = new XmlSerializerOptions { MaxDepth = 6, MaxCharactersInDocument = 8192, MaxCharactersFromEntities = 128 };
        var context = profile switch { 0 => AllSettingsContext.Default, 1 => new AllSettingsContext(), 2 => new AllSettingsContext(null), _ => new AllSettingsContext(supplied) };
        var reflection = profile == 3 ? new XmlSerializerOptions { MaxDepth = 6, MaxCharactersInDocument = 8192, MaxCharactersFromEntities = 128 } : Configured();
        var actual = context.Options; Assert.True(actual.IsReadOnly); Assert.Same(context, actual.TypeInfoResolver); Assert.Same(actual, context.Options);
        Assert.Equal(reflection.WriteIndented, actual.WriteIndented); Assert.Equal(reflection.IgnoreNullValues, actual.IgnoreNullValues); Assert.Equal(reflection.AllowDtd, actual.AllowDtd);
        Assert.Equal(reflection.MaxDepth, actual.MaxDepth); Assert.Equal(reflection.MaxCharactersInDocument, actual.MaxCharactersInDocument);
        Assert.Equal(reflection.MaxCharactersFromEntities, actual.MaxCharactersFromEntities); Assert.Equal(reflection.UnmappedMemberHandling, actual.UnmappedMemberHandling);
        Assert.Empty(actual.Converters); if (profile == 3) Assert.Same(supplied, actual);
        var value = new ContextOptionsModel { Value = 7 }; string expected = Serializer.Serialize(value, reflection);
        Assert.Equal(profile != 3, expected.Contains('\n')); Assert.Equal(profile == 3, expected.Contains("nil="));
        Assert.Equal(expected, Serializer.Serialize(value, context)); Assert.Equal(expected, Serializer.Serialize(value, typeof(ContextOptionsModel), context));
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, context); Assert.Equal(expected, Encoding.UTF8.GetString(bytes));
        using (var output = new MemoryStream()) { Serializer.Serialize(output, value, context); Assert.Equal(bytes, output.ToArray()); Assert.True(output.CanWrite); }
        Check(Serializer.Deserialize<ContextOptionsModel>(expected, context)); Check((ContextOptionsModel?)Serializer.Deserialize(expected, typeof(ContextOptionsModel), context));
        using (var input = new MemoryStream(bytes)) { Check(Serializer.Deserialize<ContextOptionsModel>(input, context)); Assert.True(input.CanRead); }
        Check(Serializer.Deserialize<ContextOptionsModel>(bytes.AsSpan(), context));
        Assert.Same(context.ContextOptionsModel, AllSettingsContext.Default.ContextOptionsModel);
    }

    [Fact]
    public void Required_nil_presence_and_namespace_identity_are_not_changed_by_ignore_null_defaults()
    {
        var context = AllSettingsContext.Default; var options = Configured();
        string nil = Serializer.Serialize(new RequiredRecord(), context); Assert.Contains("nil=\"true\"", nil); Assert.Equal(Serializer.Serialize(new RequiredRecord(), options), nil);
        Assert.Null(Serializer.Deserialize<RequiredRecord>(nil, context)!.Value);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<RequiredRecord>("<RequiredRecord/>", context));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<RequiredRecord>("<RequiredRecord><Value/><Value/></RequiredRecord>", context));
        var value = new Record { Label = "namespace", Id = 2 };
        string xml = Serializer.Serialize(value, context); Assert.Equal(Serializer.Serialize(value, Configured()), xml);
        Assert.Contains("urn:field", xml); Assert.Equal("namespace", Serializer.Deserialize<Record>(xml, context)!.Label);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Record>("<record xmlns='urn:root'><label xmlns='urn:wrong'>x</label></record>", context));
    }

    [Fact]
    public void Metadata_external_options_and_concurrent_instances_stay_isolated_from_attribute_defaults()
    {
        var context = new AllSettingsContext(); var other = new AllSettingsContext(); Assert.Same(context.ContextOptionsModel, other.ContextOptionsModel);
        var external = new XmlSerializerOptions { TypeInfoResolver = context };
        string xml = Serializer.Serialize(new ContextOptionsModel { Value = 7 }, external); Assert.DoesNotContain('\n', xml); Assert.Contains("nil=", xml);
        Assert.NotSame(external, context.Options); Assert.NotSame(context.Options, other.Options); Assert.True(context.Options.WriteIndented);
        var cold = new AllSettingsContext(); var options = new XmlSerializerOptions[32];
        Parallel.For(0, options.Length, i => { options[i] = cold.Options; var value = new ContextOptionsModel { Value = i }; Assert.Equal(i, Serializer.Deserialize<ContextOptionsModel>(Serializer.Serialize(value, cold), cold)!.Value); });
        Assert.All(options, o => { Assert.Same(options[0], o); Assert.Same(cold, o.TypeInfoResolver); Assert.True(o.IsReadOnly); });
    }

    [Theory]
    [InlineData("scalar")] [InlineData("object")] [InlineData("list")] [InlineData("dictionary")] [InlineData("nil")] [InlineData("child-namespace")]
    public void Generated_unmapped_policy_reaches_each_value_host_without_blanket_xsi_exemption(string host)
    {
        string attribute = " xmlns:p='urn:extra' p:unknown='x'";
        void Read(XmlSerializerContext context) {
            switch (host) {
                case "scalar": Assert.Equal("ok", Serializer.Deserialize<string>("<String" + attribute + ">ok</String>", context)); break;
                case "list": Assert.Equal(7, Assert.Single(Serializer.Deserialize<List<int>>("<List" + attribute + "><Item>7</Item></List>", context)!)); break;
                case "dictionary": Assert.Equal(7, Serializer.Deserialize<Dictionary<string, int>>("<Dictionary" + attribute + "><Entry key='k'><Value>7</Value></Entry></Dictionary>", context)!["k"]); break;
                case "nil": Assert.Null(Serializer.Deserialize<ContextOptionsModel>("<wire" + attribute + " xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", context)); break;
                case "child-namespace": Assert.Equal(7, Serializer.Deserialize<ContextOptionsModel>("<wire><p:Value xmlns:p='urn:wrong'/><Value>7</Value></wire>", context)!.Value); break;
                default: Assert.Equal(7, Serializer.Deserialize<ContextOptionsModel>("<wire" + attribute + "><Value>7</Value></wire>", context)!.Value); break;
            }
        }
        Assert.Throws<XmlProcessingException>(() => Read(AllSettingsContext.Default)); Read(SkipSettingsContext.Default);
    }

    [Fact]
    public void Structural_entry_nil_still_rejects_in_both_generated_unmapped_profiles()
    {
        const string xml = "<Dictionary><Entry key='k' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='false'><Value>7</Value></Entry></Dictionary>";
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { AllSettingsContext.Default, SkipSettingsContext.Default })
            Assert.Contains("The xsi:nil attribute is not supported on this element.", Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Dictionary<string, int>>(xml, context)).Message);
    }

    [Theory]
    [InlineData("dtd")] [InlineData("depth-skipped")] [InlineData("document-skipped")] [InlineData("entities-skipped")] [InlineData("external")] [InlineData("external-subset")]
    public void Generated_reader_limits_cover_skipped_content_and_keep_external_denial_and_ownership(string policy)
    {
        XmlSerializerContext context = policy is "depth-skipped" or "document-skipped" or "entities-skipped"
            ? new NativeSkipSettingsContext() : SkipSettingsContext.Default; string xml, message;
        switch (policy) {
            case "dtd": context = NoDtdSettingsContext.Default; xml = "<!DOCTYPE wire [<!ENTITY e '7'>]><wire><Value>&e;</Value></wire>"; message = "DTD"; break;
            case "depth-skipped": xml = "<wire><ignored><a><b/></a></ignored></wire>"; message = "XML depth exceeds the limit of 3"; break;
            case "document-skipped": xml = "<wire><ignored>" + new string('x', 300) + "</ignored></wire>"; message = "MaxCharactersInDocument"; break;
            case "entities-skipped": xml = "<!DOCTYPE wire [<!ENTITY e '12345'>]><wire><ignored>&e;</ignored></wire>"; message = "MaxCharactersFromEntities"; break;
            case "external": xml = "<!DOCTYPE wire [<!ENTITY e SYSTEM 'urn:stx:blocked'>]><wire><Value>&e;</Value></wire>"; message = "External XML entities and DTDs are not permitted."; break;
            default: xml = "<!DOCTYPE wire SYSTEM 'urn:stx:blocked'><wire/>"; message = "External XML entities and DTDs are not permitted."; break;
        }
        foreach (bool bytes in new[] { false, true }) {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml)); using var text = new StringReader(xml);
            var error = Assert.Throws(context.Options.UseNativeReader ? typeof(System.Xml.XmlException) : typeof(System.Text.Xml.XmlProcessingException), () => { using var reader = bytes ? context.Options.CreateReader(stream) : context.Options.CreateReader(text); while (reader.Read()) { } });
            Assert.Contains(message, error.Message); Assert.True(stream.CanRead); _ = text.Peek();
        }
        Assert.Contains(message, Assert.Throws(context.Options.UseNativeReader ? typeof(System.Xml.XmlException) : typeof(System.Text.Xml.XmlProcessingException), () => Serializer.Deserialize<ContextOptionsModel>(xml, context)).Message);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        Assert.Contains(message, Assert.Throws(context.Options.UseNativeReader ? typeof(System.Xml.XmlException) : typeof(System.Text.Xml.XmlProcessingException), () => Serializer.Deserialize<ContextOptionsModel>(input, context)).Message); Assert.True(input.CanRead);
    }

    [Fact]
    public void Generated_DTD_optin_and_reader_only_quotas_do_not_redefine_write_limits()
    {
        var context = SkipSettingsContext.Default;
        Assert.Equal(7, Serializer.Deserialize<ContextOptionsModel>("<!DOCTYPE wire [<!ENTITY e '7'>]><wire><Value>&e;</Value></wire>", context)!.Value);
        string xml = Serializer.Serialize(new ContextOptionsModel { Label = new string('x', 300) }, context); Assert.True(xml.Length > context.Options.MaxCharactersInDocument);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ContextOptionsModel>(xml, context));
        var value = new Child { Next = new Child { Next = new Child() } };
        Assert.Contains("XML depth exceeds the limit of 3", Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(value, context)).Message);
    }

    [Fact]
    public void Generated_character_budget_counts_UTF16_not_bytes_and_stream_decoding_remains_native()
    {
        const string xml = "<r>😀</r>"; Assert.Equal(9, xml.Length); Assert.Equal(11, Encoding.UTF8.GetByteCount(xml));
        var generated = new NativeCharacterSettingsContext(); var below = new CharacterSettingsContext(new XmlSerializerOptions { UseNativeReader = true, MaxCharactersInDocument = 8 });
        var bootstrap = new CharacterSettingsContext(new XmlSerializerOptions { UseNativeReader = true, MaxCharactersInDocument = 11 });
        // Retained test identity has a native UTF8 bootstrap exception: provisional SafeAscii decoding charges 11, not the final 9 units.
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
                        reader.MoveToContent(); Assert.Equal("😀", reader.ReadElementContentAsString()); Assert.False(reader.Read());
                    }
                    else
                    {
                        using var reader = encoding == 0 ? context.Options.CreateReader(text) : context.Options.CreateReader(stream);
                        reader.MoveToContent(); Assert.Equal("😀", reader.ReadElementContentAsString()); Assert.False(reader.Read());
                    }
                }
                var nativeError = Xunit.Record.Exception(() => Read(true)); var error = Xunit.Record.Exception(() => Read(false));
                bool accepts = context.Options.MaxCharactersInDocument >= (encoding == 1 ? 11 : 9);
                if (accepts) { Assert.Null(nativeError); Assert.Null(error); }
                else { var expectedError = Assert.IsType<XmlException>(nativeError); var actualError = Assert.IsType<XmlException>(error); Assert.Equal(expectedError.Message, actualError.Message); Assert.Contains("MaxCharactersInDocument", actualError.Message); }
                Assert.True(stream.CanRead); Assert.True(nativeStream.CanRead); _ = text.Peek(); _ = nativeText.Peek();
            }
        }
        Assert.Equal(9, generated.Options.MaxCharactersInDocument); Assert.Equal(8, below.Options.MaxCharactersInDocument); Assert.Equal(11, bootstrap.Options.MaxCharactersInDocument);
    }

    // Keep the real generated defaults factory; select the native reader before context binding freezes its result.
    private sealed class NativeSkipSettingsContext : SkipSettingsContext
    {
        protected override XmlSerializerOptions? CreateGeneratedOptions()
        {
            var options = base.CreateGeneratedOptions()!; options.UseNativeReader = true; return options;
        }
    }
    private sealed class NativeCharacterSettingsContext : CharacterSettingsContext
    {
        protected override XmlSerializerOptions? CreateGeneratedOptions()
        {
            var options = base.CreateGeneratedOptions()!; options.UseNativeReader = true; return options;
        }
    }

    private static XmlSerializerOptions Configured() => new() { WriteIndented = true, IgnoreNullValues = true, AllowDtd = true, MaxDepth = 8,
        MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 64, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
    private static void Check(ContextOptionsModel? value) { Assert.NotNull(value); Assert.Equal(7, value.Value); Assert.Null(value.Label); }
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
