using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using CoreXml.Serialization;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DefaultOptionsTests
{
    [Test]
    public void Public_getter_exposes_frozen_baseline_with_accessor_warnings()
    {
        var property = typeof(XmlSerializerOptions).GetProperty(nameof(XmlSerializerOptions.Default))!;
        property.PropertyType.ShouldBe(typeof(XmlSerializerOptions));
        property.SetMethod.ShouldBeNull();
        var getter = property.GetMethod!;
        (getter.IsPublic && getter.IsStatic).ShouldBeTrue();
        getter.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message.ShouldNotBeEmpty();
        getter.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message.ShouldNotBeEmpty();
        property.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldBeNull();
        property.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldBeNull();

        var options = XmlSerializerOptions.Default;
        XmlSerializerOptions.Default.ShouldBeSameAs(options);
        options.IsReadOnly.ShouldBeTrue();
        options.WriteIndented.ShouldBeFalse();
        options.IgnoreNullValues.ShouldBeFalse();
        typeof(XmlSerializerOptions).GetProperty("UseNativeReader").ShouldBeNull();
        options.IgnoreReferenceCycles.ShouldBeFalse();
        options.AllowLatin1AndWindows1252.ShouldBeFalse();
        options.AllowAdditionalEncodings.ShouldBeFalse();
        options.EncodingProvider.ShouldBeNull();
        options.XmlEdition.ShouldBe(Xml10Edition.Fifth);
        options.XmlVersion.ShouldBe(XmlVersion.Xml10);
        options.AllowDtd.ShouldBeFalse();
        options.ExternalDtdResolver.ShouldBeNull();
        options.ExternalDtdLimits.ShouldBeSameAs(XmlExternalDtdLimits.Default);
        options.BaseUri.ShouldBe("");
        options.MaxDepth.ShouldBe(64);
        options.MaxCharactersInDocument.ShouldBe(16 * 1024 * 1024);
        options.MaxCharactersFromEntities.ShouldBe(1024 * 1024);
        options.UnmappedMemberHandling.ShouldBe(XmlUnmappedMemberHandling.Skip);
        options.UseCollectionPropertyNameAsItemName.ShouldBeFalse();
        options.UseXsiTypeDiscriminator.ShouldBeFalse();
        options.TypeDiscriminatorAttribute.ShouldBeNull();
        options.TypeInfoResolver.ShouldBeNull();
        options.Converters.ShouldBeEmpty();
        new XmlSerializerOptions().IsReadOnly.ShouldBeFalse();
    }

    [Test]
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
            () => options.XopResolver = new CoreXml.Mtom.XmlInMemoryXopResolver(),
            () => options.MtomThresholdBytes = 1024,
            () => options.AllowAdditionalEncodings = true,
            () => options.EncodingProvider = CodePagesEncodingProvider.Instance,
            () => options.ExternalDtdResolver = null,
            () => options.ExternalDtdLimits = XmlExternalDtdLimits.Default,
            () => options.BaseUri = "file:///doc.xml",
            () => options.XmlVersion = XmlVersion.Xml11,
            () => options.OmitXmlDeclaration = false,
            () => options.RejectProcessingInstructions = true,
            () => options.MaxAttributes = 128,
            () => options.MaxNameLength = 2048,
            () => options.MaxNamespaceDeclarations = 1024
        ];
        typeof(XmlSerializerOptions).GetProperties().Count(p => p.SetMethod is not null).ShouldBe(mutations.Length);
        foreach (var mutation in mutations) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(mutation);
        var converters = options.Converters;
        options.Converters.ShouldBeSameAs(converters);
        var converter = new UnusedConverter();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => converters.Add(converter));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => converters.Insert(0, converter));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => converters.Clear());
        // Existing Collection<T> permits an absent-item no-op and reports IsReadOnly independently of the owner.
        converters.Remove(converter).ShouldBeFalse();
        converters.ShouldBeEmpty();
        options.XmlEdition.ShouldBe(Xml10Edition.Fifth);
        options.XmlVersion.ShouldBe(XmlVersion.Xml10);
        options.AllowDtd.ShouldBeFalse();
        options.MaxDepth.ShouldBe(64);
        options.TypeInfoResolver.ShouldBeNull();
    }

    [Test]
    public void All_eight_options_routes_match_implicit_fresh_and_generated_contracts()
    {
        var value = new Record { Id = 7, Label = "<&Ω🙂", Numbers = [1, 2], Children = [new Child { Name = "c" }] };
        string expected = Serializer.Serialize(value);
        foreach (var options in new XmlSerializerOptions?[] {
            null, new(), XmlSerializerOptions.Default, new() { TypeInfoResolver = TestContext.Default }
        })
        {
            Serializer.Serialize(value, options).ShouldBe(expected);
            Serializer.Serialize(value, typeof(Record), options).ShouldBe(expected);
            byte[] bytes = Serializer.SerializeToUtf8Bytes(value, options);
            bytes.ShouldBe(Encoding.UTF8.GetBytes(expected));
            using var output = new MemoryStream();
            Serializer.Serialize(output, value, options);
            output.CanWrite.ShouldBeTrue();
            output.ToArray().ShouldBe(bytes);
            Check(Serializer.Deserialize<Record>(expected, options));
            Check(Serializer.Deserialize(expected, typeof(Record), options).ShouldBeOfType<Record>());
            using var input = new MemoryStream(bytes);
            Check(Serializer.Deserialize<Record>(input, options));
            input.CanRead.ShouldBeTrue();
            Check(Serializer.Deserialize<Record>(bytes.AsSpan(), options));
        }
        Serializer.Serialize(value, TestContext.Default).ShouldBe(expected);
        Serializer.Serialize(Serializer.Deserialize<Record>(expected, TestContext.Default)).ShouldBe(expected);

        void Check(Record? result)
        {
            result.ShouldNotBeNull();
            result.Id.ShouldBe(7);
            result.Label.ShouldBe(value.Label);
            result.Numbers.ShouldBe([1, 2]);
            result.Children.ShouldHaveSingleItem().Name.ShouldBe("c");
            Serializer.Serialize(result).ShouldBe(expected);
        }
    }

    [Test]
    public void Implicit_null_and_public_defaults_share_cached_contract_failures_but_fresh_options_do_not()
    {
        var value = new InvalidDefaultContract();
        var implicitFailure = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(value));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(value, (XmlSerializerOptions?)null)).ShouldBeSameAs(implicitFailure);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(value, XmlSerializerOptions.Default)).ShouldBeSameAs(implicitFailure);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<InvalidDefaultContract>("<r/>", XmlSerializerOptions.Default)).ShouldBeSameAs(implicitFailure);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(value, new XmlSerializerOptions())).ShouldNotBeSameAs(implicitFailure);
    }

    [Test]
    public void Context_and_mutable_options_ownership_are_not_replaced_by_global_defaults()
    {
        var defaults = XmlSerializerOptions.Default;
        var context = new TestContext();
        context.Options.ShouldNotBeSameAs(defaults);
        context.Options.TypeInfoResolver.ShouldBeSameAs(context);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new TestContext(defaults));
        var supplied = new XmlSerializerOptions { WriteIndented = true };
        var configured = new TestContext(supplied);
        configured.Options.ShouldBeSameAs(supplied);
        supplied.TypeInfoResolver.ShouldBeSameAs(configured);
        supplied.IsReadOnly.ShouldBeTrue();
        defaults.WriteIndented.ShouldBeFalse();
        defaults.TypeInfoResolver.ShouldBeNull();
        var external = new XmlSerializerOptions { TypeInfoResolver = context };
        Serializer.Deserialize<Child>(Serializer.Serialize(new Child { Name = "c" }, external), external)!.Name.ShouldBe("c");
        context.Options.ShouldNotBeSameAs(external);
    }

    [Test]
    public void Warm_parallel_access_and_use_share_the_frozen_owner()
    {
        var expected = XmlSerializerOptions.Default;
        Parallel.For(0, 64, i =>
        {
            var options = XmlSerializerOptions.Default;
            options.ShouldBeSameAs(expected);
            options.IsReadOnly.ShouldBeTrue();
            var value = new Child { Name = i.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            Serializer.Deserialize<Child>(Serializer.Serialize(value, options), options)!.Name.ShouldBe(value.Name);
        });
    }
    [TestCase(false,false)] [TestCase(true,false)]
    [TestCase(false,true)] [TestCase(true,true)]
    public void Both_reader_factories_keep_DTD_and_external_DOCTYPE_prohibition(bool stream, bool external)
    {
        string xml = external ? "<!DOCTYPE r SYSTEM 'file:///not-authorized-must-not-open'><r/>" : "<!DOCTYPE r [<!ENTITY e 'x'>]><r>&e;</r>";
        var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Drain(xml, stream));
        failure.Message.ShouldContain("DTD",Shouldly.Case.Insensitive);
    }
    [TestCase(false,false)] [TestCase(true,false)]
    [TestCase(false,true)] [TestCase(true,true)]
    public void Both_reader_factories_keep_default_depth_and_document_limits(bool stream, bool document)
    {
        string xml = document ? "<r>" + new string(' ', 16 * 1024 * 1024) + "</r>" : string.Concat(Enumerable.Repeat("<r>", 65)) + string.Concat(Enumerable.Repeat("</r>", 65));
        var failure = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Drain(xml, stream, native: true));
        failure.Message.ShouldContain(document ? "MaxCharactersInDocument" : "depth",Shouldly.Case.Insensitive);
        var candidate = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Drain(xml, stream));
        candidate.ShouldBeOfType<XmlProcessingException>();
        var cause = candidate.InnerException.ShouldBeOfType<CoreXml.Internal.Reader.ParserFailure>();
        cause.Code.ShouldBe(document ? CoreXml.Internal.Reader.ParserErrorCode.DocumentLimit
            : CoreXml.Internal.Reader.ParserErrorCode.ElementNestingLimit);
    }

    [Test]
    public void Readers_preserve_native_decoding_and_leave_inputs_open_after_success()
    {
        const string xml = "<?xml version='1.0' encoding='utf-16'?><r>Ω🙂</r>";
        using var input = new MemoryStream(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray());
        using (var reader = XmlSerializerOptions.Default.CreateReader(input))
        {
            reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            reader.ReadElementContentAsString().ShouldBe("Ω🙂");
            reader.Read().ShouldBeFalse();
        }
        input.CanRead.ShouldBeTrue();
        using var text = new StringReader(xml);
        using (var reader = XmlSerializerOptions.Default.CreateReader(text))
        {
            reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            reader.ReadElementContentAsString().ShouldBe("Ω🙂");
            reader.Read().ShouldBeFalse();
        }
        text.Peek().ShouldBe(-1);
    }

    private static void Drain(string xml, bool stream, bool native = false)
    {
        if (stream)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            try { using var reader = native
                ? HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions(XmlSerializerOptions.Default))
                : XmlSerializerOptions.Default.CreateReader(input); while (reader.Read()) { } }
            finally { input.CanRead.ShouldBeTrue(); }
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
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new NotSupportedException();
    }
}
