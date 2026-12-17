using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using Xunit;
using XmlTools.Shared.HistoricalNativeReader;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class DefaultOptionsTests
{
    [Fact]
    public void Public_getter_exposes_frozen_baseline_with_accessor_warnings()
    {
        var property = typeof(XmlSerializerOptions).GetProperty(nameof(XmlSerializerOptions.Default))!;
        Assert.Equal(typeof(XmlSerializerOptions), property.PropertyType);
        Assert.Null(property.SetMethod);
        var getter = property.GetMethod!;
        Assert.True(getter.IsPublic && getter.IsStatic);
        Assert.NotEmpty(getter.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.NotEmpty(getter.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
        Assert.Null(property.GetCustomAttribute<RequiresUnreferencedCodeAttribute>());
        Assert.Null(property.GetCustomAttribute<RequiresDynamicCodeAttribute>());

        var options = XmlSerializerOptions.Default;
        Assert.Same(options, XmlSerializerOptions.Default);
        Assert.True(options.IsReadOnly);
        Assert.False(options.WriteIndented);
        Assert.False(options.IgnoreNullValues);
        Assert.Null(typeof(XmlSerializerOptions).GetProperty("UseNativeReader"));
        Assert.False(options.IgnoreReferenceCycles);
        Assert.False(options.AllowLatin1AndWindows1252);
        Assert.False(options.AllowAdditionalEncodings);
        Assert.Null(options.EncodingProvider);
        Assert.Equal(Xml10Edition.Fifth, options.XmlEdition);
        Assert.Equal(XmlVersion.Xml10, options.XmlVersion);
        Assert.False(options.AllowDtd);
        Assert.Null(options.ExternalDtdResolver);
        Assert.Same(XmlExternalDtdLimits.Default, options.ExternalDtdLimits);
        Assert.Equal("", options.BaseUri);
        Assert.Equal(64, options.MaxDepth);
        Assert.Equal(16 * 1024 * 1024, options.MaxCharactersInDocument);
        Assert.Equal(1024 * 1024, options.MaxCharactersFromEntities);
        Assert.Equal(XmlUnmappedMemberHandling.Skip, options.UnmappedMemberHandling);
        Assert.False(options.UseCollectionPropertyNameAsItemName);
        Assert.False(options.UseXsiTypeDiscriminator);
        Assert.Null(options.TypeDiscriminatorAttribute);
        Assert.Null(options.TypeInfoResolver);
        Assert.Empty(options.Converters);
        Assert.False(new XmlSerializerOptions().IsReadOnly);
    }

    [Fact]
    public void Every_setting_and_retained_converter_view_reject_actual_mutation()
    {
        var options = XmlSerializerOptions.Default;
        Action[] mutations = [
            () => options.WriteIndented = true, () => options.IgnoreNullValues = true,
            () => options.AllowDtd = true, () => options.AllowLatin1AndWindows1252 = true,
            () => options.PropertyNameCaseInsensitive = true, () => options.MaxDepth = 1,
            () => options.XmlEdition = Xml10Edition.Fourth,
            () => options.MaxCharactersInDocument = 1, () => options.MaxCharactersFromEntities = 1,
            () => options.UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
            () => options.DictionaryKeyPolicy = null,
            () => options.PropertyNamingPolicy = null,
            () => options.RespectRequiredConstructorParameters = true,
            () => options.RespectNullableAnnotations = true,
            () => options.IgnoreReferenceCycles = true,
            () => options.DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
            () => options.TypeInfoResolver = TestContext.Default,
            () => options.IndentCharacter = '\t',
            () => options.IndentSize = 0,
            () => options.NewLine = "\r\n",
            () => options.UseCollectionPropertyNameAsItemName = true,
            () => options.UseXsiTypeDiscriminator = true,
            () => options.TypeDiscriminatorAttribute = new("kind"),
            () => options.InferClosedTypePolymorphism = true,
            () => options.PreserveInitOnlyPropertyDefaults = true,
            () => options.DefaultBufferSize = 4096,
            () => options.Namespaces = new XmlSerializerNamespaces(),
            () => options.ApplyDefaultValuesOnRead = true,
            () => options.ReferenceHandler = XmlReferenceHandler.Preserve,
            () => options.XopResolver = new System.Text.Xml.Mtom.XmlInMemoryXopResolver(),
            () => options.MtomThresholdBytes = 1024,
            () => options.AllowAdditionalEncodings = true,
            () => options.EncodingProvider = CodePagesEncodingProvider.Instance,
            () => options.ExternalDtdResolver = null,
            () => options.ExternalDtdLimits = XmlExternalDtdLimits.Default,
            () => options.BaseUri = "file:///doc.xml",
            () => options.XmlVersion = XmlVersion.Xml11
        ];
        Assert.Equal(mutations.Length, typeof(XmlSerializerOptions).GetProperties().Count(p => p.SetMethod is not null));
        foreach (var mutation in mutations) Assert.Throws<InvalidOperationException>(mutation);
        var converters = options.Converters;
        Assert.Same(converters, options.Converters);
        var converter = new UnusedConverter();
        Assert.Throws<InvalidOperationException>(() => converters.Add(converter));
        Assert.Throws<InvalidOperationException>(() => converters.Insert(0, converter));
        Assert.Throws<InvalidOperationException>(() => converters.Clear());
        // Existing Collection<T> permits an absent-item no-op and reports IsReadOnly independently of the owner.
        Assert.False(converters.Remove(converter));
        Assert.Empty(converters);
        Assert.Equal(Xml10Edition.Fifth, options.XmlEdition);
        Assert.Equal(XmlVersion.Xml10, options.XmlVersion);
        Assert.False(options.AllowDtd);
        Assert.Equal(64, options.MaxDepth);
        Assert.Null(options.TypeInfoResolver);
    }

    [Fact]
    public void All_eight_options_routes_match_implicit_fresh_and_generated_contracts()
    {
        var value = new Record { Id = 7, Label = "<&Ω🙂", Numbers = [1, 2], Children = [new Child { Name = "c" }] };
        string expected = Serializer.Serialize(value);
        foreach (var options in new XmlSerializerOptions?[] {
            null, new(), XmlSerializerOptions.Default, new() { TypeInfoResolver = TestContext.Default }
        })
        {
            Assert.Equal(expected, Serializer.Serialize(value, options));
            Assert.Equal(expected, Serializer.Serialize(value, typeof(Record), options));
            byte[] bytes = Serializer.SerializeToUtf8Bytes(value, options);
            Assert.Equal(Encoding.UTF8.GetBytes(expected), bytes);
            using var output = new MemoryStream();
            Serializer.Serialize(output, value, options);
            Assert.True(output.CanWrite);
            Assert.Equal(bytes, output.ToArray());
            Check(Serializer.Deserialize<Record>(expected, options));
            Check(Assert.IsType<Record>(Serializer.Deserialize(expected, typeof(Record), options)));
            using var input = new MemoryStream(bytes);
            Check(Serializer.Deserialize<Record>(input, options));
            Assert.True(input.CanRead);
            Check(Serializer.Deserialize<Record>(bytes.AsSpan(), options));
        }
        Assert.Equal(expected, Serializer.Serialize(value, TestContext.Default));
        Assert.Equal(expected, Serializer.Serialize(Serializer.Deserialize<Record>(expected, TestContext.Default)));

        void Check(Record? result)
        {
            Assert.NotNull(result);
            Assert.Equal(7, result.Id);
            Assert.Equal(value.Label, result.Label);
            Assert.Equal([1, 2], result.Numbers);
            Assert.Equal("c", Assert.Single(result.Children).Name);
            Assert.Equal(expected, Serializer.Serialize(result));
        }
    }

    [Fact]
    public void Implicit_null_and_public_defaults_share_cached_contract_failures_but_fresh_options_do_not()
    {
        var value = new InvalidDefaultContract();
        var implicitFailure = Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(value));
        Assert.Same(implicitFailure, Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(value, (XmlSerializerOptions?)null)));
        Assert.Same(implicitFailure, Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(value, XmlSerializerOptions.Default)));
        Assert.Same(implicitFailure, Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<InvalidDefaultContract>("<r/>", XmlSerializerOptions.Default)));
        Assert.NotSame(implicitFailure, Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(value, new XmlSerializerOptions())));
    }

    [Fact]
    public void Context_and_mutable_options_ownership_are_not_replaced_by_global_defaults()
    {
        var defaults = XmlSerializerOptions.Default;
        var context = new TestContext();
        Assert.NotSame(defaults, context.Options);
        Assert.Same(context, context.Options.TypeInfoResolver);
        Assert.Throws<InvalidOperationException>(() => new TestContext(defaults));
        var supplied = new XmlSerializerOptions { WriteIndented = true };
        var configured = new TestContext(supplied);
        Assert.Same(supplied, configured.Options);
        Assert.Same(configured, supplied.TypeInfoResolver);
        Assert.True(supplied.IsReadOnly);
        Assert.False(defaults.WriteIndented);
        Assert.Null(defaults.TypeInfoResolver);
        var external = new XmlSerializerOptions { TypeInfoResolver = context };
        Assert.Equal("c", Serializer.Deserialize<Child>(Serializer.Serialize(new Child { Name = "c" }, external), external)!.Name);
        Assert.NotSame(external, context.Options);
    }

    [Fact]
    public void Warm_parallel_access_and_use_share_the_frozen_owner()
    {
        var expected = XmlSerializerOptions.Default;
        Parallel.For(0, 64, i =>
        {
            var options = XmlSerializerOptions.Default;
            Assert.Same(expected, options);
            Assert.True(options.IsReadOnly);
            var value = new Child { Name = i.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            Assert.Equal(value.Name, Serializer.Deserialize<Child>(Serializer.Serialize(value, options), options)!.Name);
        });
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public void Both_reader_factories_keep_DTD_and_external_DOCTYPE_prohibition(bool stream, bool external)
    {
        string xml = external ? "<!DOCTYPE r SYSTEM 'file:///not-authorized-must-not-open'><r/>" : "<!DOCTYPE r [<!ENTITY e 'x'>]><r>&e;</r>";
        var failure = Assert.Throws<XmlProcessingException>(() => Drain(xml, stream));
        Assert.Contains("DTD", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public void Both_reader_factories_keep_default_depth_and_document_limits(bool stream, bool document)
    {
        string xml = document ? "<r>" + new string(' ', 16 * 1024 * 1024) + "</r>" : string.Concat(Enumerable.Repeat("<r>", 65)) + string.Concat(Enumerable.Repeat("</r>", 65));
        var failure = Assert.Throws<XmlException>(() => Drain(xml, stream, native: true));
        Assert.Contains(document ? "MaxCharactersInDocument" : "depth", failure.Message, StringComparison.OrdinalIgnoreCase);
        var candidate = Assert.Throws<XmlProcessingException>(() => Drain(xml, stream));
        Assert.IsType<XmlProcessingException>(candidate);
        var cause = Assert.IsType<System.Text.Xml.Internal.Reader.ParserFailure>(candidate.InnerException);
        Assert.Equal(document ? System.Text.Xml.Internal.Reader.ParserErrorCode.DocumentLimit
            : System.Text.Xml.Internal.Reader.ParserErrorCode.ElementNestingLimit, cause.Code);
    }

    [Fact]
    public void Readers_preserve_native_decoding_and_leave_inputs_open_after_success()
    {
        const string xml = "<?xml version='1.0' encoding='utf-16'?><r>Ω🙂</r>";
        using var input = new MemoryStream(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray());
        using (var reader = XmlSerializerOptions.Default.CreateReader(input))
        {
            Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
            Assert.Equal("Ω🙂", reader.ReadElementContentAsString());
            Assert.False(reader.Read());
        }
        Assert.True(input.CanRead);
        using var text = new StringReader(xml);
        using (var reader = XmlSerializerOptions.Default.CreateReader(text))
        {
            Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
            Assert.Equal("Ω🙂", reader.ReadElementContentAsString());
            Assert.False(reader.Read());
        }
        Assert.Equal(-1, text.Peek());
    }

    private static void Drain(string xml, bool stream, bool native = false)
    {
        if (stream)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            try { using var reader = native
                ? HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions(XmlSerializerOptions.Default))
                : XmlSerializerOptions.Default.CreateReader(input); while (reader.Read()) { } }
            finally { Assert.True(input.CanRead); }
        }
        else
        {
            using var input = new StringReader(xml);
            try { using var reader = native
                ? HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions(XmlSerializerOptions.Default))
                : XmlSerializerOptions.Default.CreateReader(input); while (reader.Read()) { } }
            finally { _ = input.Peek(); }
        }
    }

    [XmlRoot("bad:name")]
    public sealed class InvalidDefaultContract;

    private sealed class UnusedConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new NotSupportedException();
    }
}
