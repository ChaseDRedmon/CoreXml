using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ContextSerializerOverloadsTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.Full;

    [Test]
    public void All_eight_context_routes_match_owned_options_with_visible_converter_settings()
    {
        var options = new XmlSerializerOptions { IgnoreNullValues = true, WriteIndented = true };
        options.Converters.Add(new OffsetConverter()); var generated = new OwnedOptionsContext(options);
        XmlSerializerContext context = generated; var value = new ContextOptionsModel { Value = 7, Label = "é😀" };
        string xml = Serializer.Serialize(value, context);
        xml.ShouldBe(Serializer.Serialize(value, options)); xml.ShouldContain(">107<",Shouldly.Case.Sensitive);
        Serializer.Serialize(value, typeof(ContextOptionsModel), context).ShouldBe(xml);
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, context); bytes.ShouldBe(Serializer.SerializeToUtf8Bytes(value, options));
        bytes[0].ShouldBe((byte)'<'); Encoding.UTF8.GetString(bytes).ShouldBe(xml);
        using var output = new MemoryStream(); Serializer.Serialize(output, value, context); output.CanWrite.ShouldBeTrue(); output.ToArray().ShouldBe(bytes);
        AssertModel(Serializer.Deserialize<ContextOptionsModel>(xml, context));
        AssertModel(Serializer.Deserialize(xml, typeof(ContextOptionsModel), context).ShouldBeOfType<ContextOptionsModel>());
        using var input = new MemoryStream(bytes); AssertModel(Serializer.Deserialize<ContextOptionsModel>(input, context)); input.CanRead.ShouldBeTrue();
        byte[] saved = bytes.ToArray(); AssertModel(Serializer.Deserialize<ContextOptionsModel>(bytes.AsSpan(), context)); bytes.ShouldBe(saved);
        generated.GetTypeInfo(typeof(ContextOptionsModel)).ShouldBeSameAs(generated.Entry);
        var nullMember = new ContextOptionsModel { Value = 7 };
        Serializer.Serialize(nullMember, context).ShouldNotContain("Label",Shouldly.Case.Sensitive);
        Serializer.Serialize(nullMember, OwnedOptionsContext.Default).ShouldContain("nil=", Shouldly.Case.Sensitive);
        static void AssertModel(ContextOptionsModel? model) { model.ShouldNotBeNull(); model.Value.ShouldBe(7); model.Label.ShouldBe("é😀"); }
    }

    [Test]
    public void Builtin_and_collection_roots_do_not_require_eager_context_registration()
    {
        var context = OwnedOptionsContext.Default;
        context.GetTypeInfo(typeof(int)).ShouldBeNull(); context.GetTypeInfo(typeof(List<int>)).ShouldBeNull();
        Serializer.Deserialize<int>(Serializer.Serialize(4, context), context).ShouldBe(4);
        Serializer.Deserialize<int?>(Serializer.Serialize<int?>(null, context), context).ShouldBeNull();
        Serializer.Deserialize<int[]>(Serializer.Serialize(new[] { 1, 2 }, context), context).ShouldBe(new[] { 1, 2 });
        Serializer.Deserialize<List<int>>(Serializer.Serialize(new List<int> { 1, 2 }, context), context).ShouldBe(new[] { 1, 2 });
        var dictionary = new Dictionary<string, int>(StringComparer.Ordinal) { ["key"] = 3 };
        Serializer.Deserialize<Dictionary<string, int>>(Serializer.Serialize(dictionary, context), context)!["key"].ShouldBe(3);
        var items = new List<ContextOptionsModel> { new() { Value = 5 } };
        (Serializer.Deserialize<List<ContextOptionsModel>>(Serializer.Serialize(items, context), context)!).ShouldHaveSingleItem().Value.ShouldBe(5);
        Serializer.Deserialize<Dictionary<string, ContextOptionsModel>>(Serializer.Serialize(new Dictionary<string, ContextOptionsModel>(StringComparer.Ordinal) { ["x"] = new() { Value = 6 } }, context), context)!["x"].Value.ShouldBe(6);
    }

    [Test]
    public void Missing_root_member_and_reached_item_contracts_do_not_fall_back_to_reflection()
    {
        var context = new SelectiveContext(type => type == typeof(ContextOverloadEnvelope) ? ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type) : null);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), context));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize<ContextOptionsMissing>("<ContextOptionsMissing/>", context));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new ContextOverloadEnvelope { Child = new() }, context));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize<ContextOverloadEnvelope>("<ContextOverloadEnvelope><Child/></ContextOverloadEnvelope>", context));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new List<ContextOptionsMissing> { new() }, context));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize<List<ContextOptionsMissing>>("<List><Item/></List>", context));
        (Serializer.Deserialize<List<ContextOptionsMissing>>(Serializer.Serialize(new List<ContextOptionsMissing>(), context), context)!).ShouldBeEmpty();
    }
    [TestCase(false)] [TestCase(true)]
    public void Wrong_metadata_type_retains_engine_validation(bool read)
    {
        var context = new SelectiveContext(_ => new XmlTypeInfo(typeof(string), "wrong", null, []));
        if (read) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<ContextOptionsModel>("<wire/>", context));
        else ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(new ContextOptionsModel(), context));
    }

    [Test]
    public void Value_type_polymorphism_root_nil_and_converter_consumption_checks_are_not_bypassed()
    {
        var context = OwnedOptionsContext.Default;
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Serializer.Serialize("not an integer", typeof(int), context));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize<ContextOptionsModel>(new ContextOverloadDerived(), context));
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<ContextOptionsModel>("<other/>", context));
        Serializer.Deserialize<ContextOptionsModel>(Serializer.Serialize<ContextOptionsModel?>(null, context), context).ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<int>("<Int32 xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", context));
        var options = new XmlSerializerOptions(); options.Converters.Add(new NonconsumingConverter());
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<int>("<Int32>1</Int32>", new OwnedOptionsContext(options)));
    }

    [Test]
    public void Shared_safely_published_context_roundtrips_in_parallel()
    {
        var context = OwnedOptionsContext.Default;
        Parallel.For(0, 32, i => Serializer.Deserialize<ContextOptionsModel>(Serializer.Serialize(new ContextOptionsModel { Value = i }, context), context)!.Value.ShouldBe(i));
    }
    [TestCase("dtd")] [TestCase("depth")] [TestCase("document")] [TestCase("entities")] [TestCase("external")] [TestCase("external-subset")]
    public void Context_deserialization_preserves_reader_policy_on_every_input_route(string policy)
    {
        var options = new XmlSerializerOptions(); string xml, expected;
        switch (policy)
        {
            case "dtd": xml = "<!DOCTYPE String [<!ENTITY x 'value'>]><String>&x;</String>"; expected = "DTD"; break;
            case "depth": options.MaxDepth = 1; xml = "<String><child/></String>"; expected = "XML element nesting limit exceeded."; break;
            case "document": options.MaxCharactersInDocument = 32; xml = "<String>" + new string('x', 64) + "</String>"; expected = "XML document character limit exceeded."; break;
            case "entities": options.AllowDtd = true; options.MaxCharactersFromEntities = 4; xml = "<!DOCTYPE String [<!ENTITY x '12345'>]><String>&x;</String>"; expected = "XML expanded entity character limit exceeded."; break;
            case "external": options.AllowDtd = true; xml = "<!DOCTYPE String [<!ENTITY x SYSTEM 'urn:stx:blocked'>]><String>&x;</String>"; expected = "External XML entities and DTDs are not permitted."; break;
            default: options.AllowDtd = true; xml = "<!DOCTYPE String SYSTEM 'urn:stx:blocked'><String/>"; expected = "External XML entities and DTDs are not permitted."; break;
        }
        void CheckPolicy(Action read)
        {
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(read);
            error.Message.ShouldContain(expected,Shouldly.Case.Sensitive);
            ParserErrorCode? code = policy switch { "depth" => ParserErrorCode.ElementNestingLimit, "document" => ParserErrorCode.DocumentLimit, "entities" => ParserErrorCode.EntityLimit, _ => null };
            if (code is { } quota)
            {
                var failure = error.InnerException.ShouldBeOfType<ParserFailure>();
                failure.Code.ShouldBe(quota); failure.RawMessage.ShouldBe(expected);
            }
        }
        var context = new OwnedOptionsContext(options); byte[] bytes = Encoding.UTF8.GetBytes(xml);
        CheckPolicy(() => Serializer.Deserialize<string>(xml, context));
        CheckPolicy(() => Serializer.Deserialize(xml, typeof(string), context));
        using var input = new MemoryStream(bytes);
        CheckPolicy(() => Serializer.Deserialize<string>(input, context)); input.CanRead.ShouldBeTrue();
        CheckPolicy(() => Serializer.Deserialize<string>(bytes.AsSpan(), context));
    }

    [Test]
    public void Stream_failures_leave_callers_open_and_writer_may_leave_partial_output()
    {
        var context = new OwnedOptionsContext(new XmlSerializerOptions { MaxDepth = 1 });
        using var output = new MemoryStream();
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Serialize(output, new ContextOptionsModel { Value = 1 }, context));
        // WriteElement rejects child depth before layout/start; healthy disposal closes the pending root.
        output.CanWrite.ShouldBeTrue(); output.ToArray().ShouldBe(Encoding.UTF8.GetBytes("<wire />"));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("<wrong/>"));
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<ContextOptionsModel>(input, context)); input.CanRead.ShouldBeTrue();
    }
    [TestCase("utf8")] [TestCase("utf16le")] [TestCase("utf16be")]
    public void Encoding_boms_and_declarations_remain_native_stream_and_span_behavior(string codec)
    {
        Encoding encoding = codec switch { "utf8" => new UTF8Encoding(true, true), "utf16le" => Encoding.Unicode, _ => Encoding.BigEndianUnicode };
        string name = string.Equals(codec, "utf8", StringComparison.Ordinal) ? "utf-8" : "utf-16";
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes("<?xml version='1.0' encoding='" + name + "'?><String>é😀</String>")).ToArray();
        using var stream = new MemoryStream(bytes);
        Serializer.Deserialize<string>(stream, OwnedOptionsContext.Default).ShouldBe("é😀"); stream.CanRead.ShouldBeTrue();
        Serializer.Deserialize<string>(bytes.AsSpan(), OwnedOptionsContext.Default).ShouldBe("é😀");
    }
    [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)] [TestCase(4)] [TestCase(5)] [TestCase(6)] [TestCase(7)]
    public void Null_context_for_each_valid_input_is_rejected_with_context_parameter(int route)
    {
        XmlSerializerContext context = null!; var value = new ContextOptionsModel(); using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<wire/>"));
        var error = ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() =>
        {
            switch (route)
            {
                case 0: Serializer.Serialize(value, context); break;
                case 1: Serializer.Serialize(value, typeof(ContextOptionsModel), context); break;
                case 2: Serializer.SerializeToUtf8Bytes(value, context); break;
                case 3: Serializer.Serialize(stream, value, context); break;
                case 4: Serializer.Deserialize<ContextOptionsModel>("<wire/>", context); break;
                case 5: Serializer.Deserialize("<wire/>", typeof(ContextOptionsModel), context); break;
                case 6: Serializer.Deserialize<ContextOptionsModel>(stream, context); break;
                default: Serializer.Deserialize<ContextOptionsModel>(new byte[] { 1 }.AsSpan(), context); break;
            }
        });
        error.ParamName.ShouldBe("context");
    }

    [Test]
    public void Existing_direct_null_parameters_take_precedence_over_context_validation()
    {
        XmlSerializerContext context = null!;
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Serializer.Serialize(new object(), null!, context)).ParamName.ShouldBe("inputType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Serializer.Serialize((Stream)null!, 1, context)).ParamName.ShouldBe("utf8Xml");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Serializer.Deserialize<ContextOptionsModel>((string)null!, context)).ParamName.ShouldBe("xml");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Serializer.Deserialize((string)null!, null!, context)).ParamName.ShouldBe("xml");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Serializer.Deserialize("<wire/>", null!, context)).ParamName.ShouldBe("returnType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Serializer.Deserialize<ContextOptionsModel>((Stream)null!, context)).ParamName.ShouldBe("xml");
    }
    [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)] [TestCase(4)] [TestCase(5)] [TestCase(6)] [TestCase(7)]
    public void Null_default_and_target_typed_new_ambiguities_have_explicit_semantic_preserving_migrations(int route)
    {
        foreach (string argument in new[] { "null", "default", "new() { MaxDepth = 3 }" })
        {
            var (output, run) = Generate(Probe(Call(route, argument) + ";")); run.Diagnostics.ShouldBeEmpty();
            var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            errors.ShouldNotBeEmpty(); errors.ShouldAllMatch(d => d.Id.ShouldBe("CS0121"));
        }
        foreach (string? argument in new string?[] { null, "context", "options", "(XmlSerializerOptions?)null", "(XmlSerializerContext)null!", "new XmlSerializerOptions { MaxDepth = 3 }" })
        {
            var (output, run) = Generate(Probe(Call(route, argument) + ";")); Valid(output, run);
        }
    }

    [Test]
    public void Public_api_has_exactly_eight_required_context_overloads_and_keeps_eight_optional_options_forms()
    {
        var (output, run) = Generate(Probe("")); Valid(output, run);
        var methods = output.GetTypeByMetadataName("CoreXml.XmlSerializer")!.GetMembers().OfType<IMethodSymbol>().Where(m => m.DeclaredAccessibility == Accessibility.Public).ToArray();
        string prefix = "M:CoreXml.XmlSerializer.";
        var allContextOverloads = methods.Where(m => string.Equals(m.Parameters.LastOrDefault()?.Type.ToDisplayString(), "CoreXml.Serialization.XmlSerializerContext", StringComparison.Ordinal)).ToArray();
        allContextOverloads.Length.ShouldBe(41);
        string[] addedPostP7ContextIds = [
            "Serialize``1(System.Buffers.IBufferWriter{System.Byte},``0,CoreXml.Serialization.XmlSerializerContext)",
            "Serialize(System.Buffers.IBufferWriter{System.Byte},System.Object,System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "CanSerialize(System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "CanSerialize(System.Type,System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "CanDeserialize(System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "CanDeserializeAsync(System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "SerializeToNode``1(``0,CoreXml.Serialization.XmlSerializerContext)",
            "SerializeToNode(System.Object,System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "SerializeToNode``1(``0,CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Serialize``1(CoreXml.CoreXmlWriter,``0,CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Serialize(CoreXml.CoreXmlWriter,System.Object,System.Type,CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Serialize``1(System.Buffers.IBufferWriter{System.Byte},``0,CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Serialize(System.Buffers.IBufferWriter{System.Byte},System.Object,System.Type,CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Serialize``1(``0,CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize``1(CoreXml.CoreXmlReader,CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize(CoreXml.CoreXmlReader,System.Type,CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize``1(System.ReadOnlySpan{System.Byte},CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize(System.ReadOnlySpan{System.Byte},System.Type,CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize``1(System.String,CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize``1(System.Buffers.ReadOnlySequence{System.Byte},CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize(System.Buffers.ReadOnlySequence{System.Byte},System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize``1(System.Buffers.ReadOnlySequence{System.Byte},CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize(System.Buffers.ReadOnlySequence{System.Byte},System.Type,CoreXml.XmlRootOverride,CoreXml.Serialization.XmlSerializerContext)"
        ];
        foreach (string addedId in addedPostP7ContextIds)
        {
            var m = allContextOverloads.Where(candidate => string.Equals(candidate.GetDocumentationCommentId(), prefix + addedId, StringComparison.Ordinal)).ShouldHaveSingleItem();
            m.IsStatic.ShouldBeTrue();
            m.Parameters.ShouldAllMatch(p => { p.IsOptional.ShouldBeFalse(); p.HasExplicitDefaultValue.ShouldBeFalse(); });
            m.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal)).ShouldBeFalse();
            m.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal)).ShouldBeFalse();
        }
        var p7ContextOverloads = allContextOverloads.Where(m => !addedPostP7ContextIds.Select(id => prefix + id).Contains(m.GetDocumentationCommentId(), StringComparer.Ordinal)).ToArray();
        p7ContextOverloads.Length.ShouldBe(18);
        string[] coreContextIds = [
            "Serialize``1(CoreXml.CoreXmlWriter,``0,CoreXml.Serialization.XmlSerializerContext)",
            "Serialize(CoreXml.CoreXmlWriter,System.Object,System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize``1(CoreXml.CoreXmlReader,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize(CoreXml.CoreXmlReader,System.Type,CoreXml.Serialization.XmlSerializerContext)"
        ];
        foreach (string coreId in coreContextIds)
        {
            var m = p7ContextOverloads.Where(candidate => string.Equals(candidate.GetDocumentationCommentId(), prefix + coreId, StringComparison.Ordinal)).ShouldHaveSingleItem();
            m.IsStatic.ShouldBeTrue();
            m.Parameters.ShouldAllMatch(p => { p.IsOptional.ShouldBeFalse(); p.HasExplicitDefaultValue.ShouldBeFalse(); });
            m.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal)).ShouldBeFalse();
            m.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal)).ShouldBeFalse();
        }
        var includingGenericContextCharSpan = p7ContextOverloads.Where(m => !coreContextIds.Select(id => prefix + id).Contains(m.GetDocumentationCommentId(), StringComparer.Ordinal)).ToArray();
        includingGenericContextCharSpan.Length.ShouldBe(14);
        var genericContextCharSpan = includingGenericContextCharSpan.Where(m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.Deserialize``1(System.ReadOnlySpan{System.Char},CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        genericContextCharSpan.IsStatic.ShouldBeTrue(); genericContextCharSpan.IsGenericMethod.ShouldBeTrue();
        var includingContextCharSpan = includingGenericContextCharSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, genericContextCharSpan)).ToArray();
        includingContextCharSpan.Length.ShouldBe(13);
        var addedContextCharSpan = includingContextCharSpan.Where(m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.Deserialize(System.ReadOnlySpan{System.Char},System.Type,CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        addedContextCharSpan.IsStatic.ShouldBeTrue(); addedContextCharSpan.IsGenericMethod.ShouldBeFalse();
        addedContextCharSpan.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat).ShouldBe("object?");
        NUnit.Framework.Assert.That(addedContextCharSpan.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "xml", "returnType", "context" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        addedContextCharSpan.Parameters.ShouldAllMatch(p => { p.IsOptional.ShouldBeFalse(); p.HasExplicitDefaultValue.ShouldBeFalse(); p.NullableAnnotation.ShouldBe(NullableAnnotation.NotAnnotated); });
        addedContextCharSpan.Parameters[0].GetAttributes().Where(a => string.Equals(a.AttributeClass?.Name, "StringSyntaxAttribute", StringComparison.Ordinal)).ShouldHaveSingleItem().ConstructorArguments[0].Value.ShouldBe("Xml");
        addedContextCharSpan.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal)).ShouldBeFalse();
        addedContextCharSpan.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal)).ShouldBeFalse();
        var includingContextSpan = includingContextCharSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedContextCharSpan)).ToArray();
        includingContextSpan.Length.ShouldBe(12);
        var addedContextSpan = includingContextSpan.Where(m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.Deserialize(System.ReadOnlySpan{System.Byte},System.Type,CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        addedContextSpan.IsGenericMethod.ShouldBeFalse();
        addedContextSpan.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat).ShouldBe("object?");
        NUnit.Framework.Assert.That(addedContextSpan.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "utf8Xml", "returnType", "context" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        addedContextSpan.Parameters.ShouldAllMatch(p => { p.IsOptional.ShouldBeFalse(); p.HasExplicitDefaultValue.ShouldBeFalse(); p.NullableAnnotation.ShouldBe(NullableAnnotation.NotAnnotated); });
        addedContextSpan.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal)).ShouldBeFalse();
        addedContextSpan.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal)).ShouldBeFalse();
        var includingReadContextStream = includingContextSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedContextSpan)).ToArray();
        includingReadContextStream.Length.ShouldBe(11);
        var addedReadContextStream = includingReadContextStream.Where(m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.Deserialize(System.IO.Stream,System.Type,CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        addedReadContextStream.IsStatic.ShouldBeTrue(); addedReadContextStream.IsGenericMethod.ShouldBeFalse();
        addedReadContextStream.ReturnType.SpecialType.ShouldBe(SpecialType.System_Object);
        addedReadContextStream.ReturnNullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
        NUnit.Framework.Assert.That(addedReadContextStream.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "xml", "returnType", "context" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        addedReadContextStream.Parameters.ShouldAllMatch(p => { p.IsOptional.ShouldBeFalse(); p.HasExplicitDefaultValue.ShouldBeFalse(); });
        addedReadContextStream.Parameters.ShouldAllMatch(p => p.NullableAnnotation.ShouldBe(NullableAnnotation.NotAnnotated));
        var includingContextStream = includingReadContextStream.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedReadContextStream)).ToArray();
        includingContextStream.Length.ShouldBe(10);
        var addedContextStream = includingContextStream.Where(m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.Serialize(System.IO.Stream,System.Object,System.Type,CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        addedContextStream.IsStatic.ShouldBeTrue(); addedContextStream.IsGenericMethod.ShouldBeFalse(); addedContextStream.ReturnsVoid.ShouldBeTrue();
        NUnit.Framework.Assert.That(addedContextStream.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "utf8Xml", "value", "inputType", "context" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        addedContextStream.Parameters.ShouldAllMatch(p => { p.IsOptional.ShouldBeFalse(); p.HasExplicitDefaultValue.ShouldBeFalse(); });
        addedContextStream.Parameters.Select(p => p.NullableAnnotation).ShouldBe(new[] { NullableAnnotation.NotAnnotated, NullableAnnotation.Annotated, NullableAnnotation.NotAnnotated, NullableAnnotation.NotAnnotated });
        var allContexts = includingContextStream.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedContextStream)).ToArray();
        allContexts.Length.ShouldBe(9);
        var addedContext = allContexts.Where(m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.SerializeToUtf8Bytes(System.Object,System.Type,CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        addedContext.IsStatic.ShouldBeTrue(); addedContext.IsGenericMethod.ShouldBeFalse();
        var bytes = addedContext.ReturnType.ShouldBeAssignableTo<IArrayTypeSymbol>();
        bytes.ElementType.SpecialType.ShouldBe(SpecialType.System_Byte);
        addedContext.ReturnNullableAnnotation.ShouldBe(NullableAnnotation.NotAnnotated);
        NUnit.Framework.Assert.That(addedContext.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "value", "inputType", "context" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        addedContext.Parameters.ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
        addedContext.Parameters.Select(p => p.NullableAnnotation).ShouldBe(new[] { NullableAnnotation.Annotated, NullableAnnotation.NotAnnotated, NullableAnnotation.NotAnnotated });
        var contexts = allContexts.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedContext)).ToArray();
        contexts.Length.ShouldBe(8); contexts.ShouldAllMatch(m => { m.IsStatic.ShouldBeTrue(); m.Parameters[^1].IsOptional.ShouldBeFalse(); m.Parameters[^1].Name.ShouldBe("context"); });
        string[] ids = ["Serialize``1(``0,CoreXml.Serialization.XmlSerializerContext)", "Serialize(System.Object,System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "SerializeToUtf8Bytes``1(``0,CoreXml.Serialization.XmlSerializerContext)", "Serialize``1(System.IO.Stream,``0,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize``1(System.String,CoreXml.Serialization.XmlSerializerContext)", "Deserialize(System.String,System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize``1(System.IO.Stream,CoreXml.Serialization.XmlSerializerContext)", "Deserialize``1(System.ReadOnlySpan{System.Byte},CoreXml.Serialization.XmlSerializerContext)"];
        contexts.Select(m => m.GetDocumentationCommentId()).Order(StringComparer.Ordinal).ShouldBe(ids.Select(id => prefix + id).Order(StringComparer.Ordinal));
        var allOptionsOverloads = methods.Where(m => string.Equals(m.Parameters.LastOrDefault()?.Name, "options", StringComparison.Ordinal)).ToArray();
        allOptionsOverloads.Length.ShouldBe(41);
        foreach (string addedId in addedPostP7ContextIds)
        {
            string optId = prefix + addedId.Replace("CoreXml.Serialization.XmlSerializerContext", "CoreXml.XmlSerializerOptions", StringComparison.Ordinal);
            var m = allOptionsOverloads.Where(candidate => string.Equals(candidate.GetDocumentationCommentId(), optId, StringComparison.Ordinal)).ShouldHaveSingleItem();
            m.IsStatic.ShouldBeTrue();
            var p = m.Parameters[^1];
            p.IsOptional.ShouldBeTrue(); p.HasExplicitDefaultValue.ShouldBeTrue(); p.ExplicitDefaultValue.ShouldBeNull();
            p.NullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
            m.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal)).ShouldBeTrue();
            m.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal)).ShouldBeTrue();
        }
        var p7OptionsOverloads = allOptionsOverloads.Where(m => !addedPostP7ContextIds.Select(id => prefix + id.Replace("CoreXml.Serialization.XmlSerializerContext", "CoreXml.XmlSerializerOptions", StringComparison.Ordinal)).Contains(m.GetDocumentationCommentId(), StringComparer.Ordinal)).ToArray();
        p7OptionsOverloads.Length.ShouldBe(18);
        foreach (string coreId in coreContextIds)
        {
            string optId = prefix + coreId.Replace("CoreXml.Serialization.XmlSerializerContext", "CoreXml.XmlSerializerOptions", StringComparison.Ordinal);
            var m = p7OptionsOverloads.Where(candidate => string.Equals(candidate.GetDocumentationCommentId(), optId, StringComparison.Ordinal)).ShouldHaveSingleItem();
            m.IsStatic.ShouldBeTrue();
            var p = m.Parameters[^1];
            p.IsOptional.ShouldBeTrue(); p.HasExplicitDefaultValue.ShouldBeTrue(); p.ExplicitDefaultValue.ShouldBeNull();
            p.NullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
            m.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal)).ShouldBeTrue();
            m.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal)).ShouldBeTrue();
        }
        var includingGenericCharSpan = p7OptionsOverloads.Where(m => !coreContextIds.Select(id => prefix + id.Replace("CoreXml.Serialization.XmlSerializerContext", "CoreXml.XmlSerializerOptions", StringComparison.Ordinal)).Contains(m.GetDocumentationCommentId(), StringComparer.Ordinal)).ToArray();
        includingGenericCharSpan.Length.ShouldBe(14);
        var addedGenericCharSpan = includingGenericCharSpan.Where(m => string.Equals(m.GetDocumentationCommentId(), prefix + "Deserialize``1(System.ReadOnlySpan{System.Char},CoreXml.XmlSerializerOptions)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        addedGenericCharSpan.IsGenericMethod.ShouldBeTrue(); addedGenericCharSpan.IsStatic.ShouldBeTrue();
        addedGenericCharSpan.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat).ShouldBe("T?");
        NUnit.Framework.Assert.That(addedGenericCharSpan.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "xml", "options" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        addedGenericCharSpan.Parameters[0].IsOptional.ShouldBeFalse(); addedGenericCharSpan.Parameters[0].HasExplicitDefaultValue.ShouldBeFalse();
        addedGenericCharSpan.Parameters[1].IsOptional.ShouldBeTrue(); addedGenericCharSpan.Parameters[1].HasExplicitDefaultValue.ShouldBeTrue();
        addedGenericCharSpan.Parameters[1].ExplicitDefaultValue.ShouldBeNull(); addedGenericCharSpan.Parameters[1].NullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
        addedGenericCharSpan.Parameters[0].GetAttributes().Where(a => string.Equals(a.AttributeClass?.Name, "StringSyntaxAttribute", StringComparison.Ordinal)).ShouldHaveSingleItem().ConstructorArguments[0].Value.ShouldBe("Xml");
        addedGenericCharSpan.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal)).ShouldBeTrue();
        addedGenericCharSpan.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal)).ShouldBeTrue();
        var includingCharSpan = includingGenericCharSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedGenericCharSpan)).ToArray();
        includingCharSpan.Length.ShouldBe(13);
        var addedCharSpan = includingCharSpan.Where(m => string.Equals(m.GetDocumentationCommentId(), prefix + "Deserialize(System.ReadOnlySpan{System.Char},System.Type,CoreXml.XmlSerializerOptions)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        addedCharSpan.IsGenericMethod.ShouldBeFalse(); addedCharSpan.IsStatic.ShouldBeTrue();
        addedCharSpan.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat).ShouldBe("object?");
        NUnit.Framework.Assert.That(addedCharSpan.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "xml", "returnType", "options" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        addedCharSpan.Parameters.Take(2).ShouldAllMatch(p => { p.IsOptional.ShouldBeFalse(); p.HasExplicitDefaultValue.ShouldBeFalse(); p.NullableAnnotation.ShouldBe(NullableAnnotation.NotAnnotated); });
        addedCharSpan.Parameters[^1].IsOptional.ShouldBeTrue(); addedCharSpan.Parameters[^1].HasExplicitDefaultValue.ShouldBeTrue();
        addedCharSpan.Parameters[^1].ExplicitDefaultValue.ShouldBeNull(); addedCharSpan.Parameters[^1].NullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
        addedCharSpan.Parameters[0].GetAttributes().Where(a => string.Equals(a.AttributeClass?.Name, "StringSyntaxAttribute", StringComparison.Ordinal)).ShouldHaveSingleItem().ConstructorArguments[0].Value.ShouldBe("Xml");
        addedCharSpan.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal)).ShouldBeTrue();
        addedCharSpan.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal)).ShouldBeTrue();
        var includingReadSpan = includingCharSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedCharSpan)).ToArray();
        includingReadSpan.Length.ShouldBe(12);
        var addedReadSpan = includingReadSpan.Where(m => string.Equals(m.GetDocumentationCommentId(), prefix + "Deserialize(System.ReadOnlySpan{System.Byte},System.Type,CoreXml.XmlSerializerOptions)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        NUnit.Framework.Assert.That(addedReadSpan.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "utf8Xml", "returnType", "options" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        addedReadSpan.IsStatic.ShouldBeTrue(); addedReadSpan.ReturnType.SpecialType.ShouldBe(SpecialType.System_Object);
        addedReadSpan.ReturnNullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
        addedReadSpan.Parameters[0].IsOptional.ShouldBeFalse(); addedReadSpan.Parameters[1].IsOptional.ShouldBeFalse();
        addedReadSpan.Parameters[^1].NullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
        addedReadSpan.Parameters[^1].IsOptional.ShouldBeTrue(); addedReadSpan.Parameters[^1].HasExplicitDefaultValue.ShouldBeTrue();
        addedReadSpan.Parameters[^1].ExplicitDefaultValue.ShouldBeNull();
        var includingReadStream = includingReadSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedReadSpan)).ToArray();
        includingReadStream.Length.ShouldBe(11);
        var addedReadStream = includingReadStream.Where(m => string.Equals(m.GetDocumentationCommentId(), prefix + "Deserialize(System.IO.Stream,System.Type,CoreXml.XmlSerializerOptions)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        NUnit.Framework.Assert.That(addedReadStream.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "xml", "returnType", "options" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        addedReadStream.IsStatic.ShouldBeTrue(); addedReadStream.ReturnType.SpecialType.ShouldBe(SpecialType.System_Object);
        addedReadStream.ReturnNullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
        addedReadStream.Parameters[0].IsOptional.ShouldBeFalse(); addedReadStream.Parameters[1].IsOptional.ShouldBeFalse();
        addedReadStream.Parameters[^1].NullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
        addedReadStream.Parameters[^1].IsOptional.ShouldBeTrue(); addedReadStream.Parameters[^1].HasExplicitDefaultValue.ShouldBeTrue();
        addedReadStream.Parameters[^1].ExplicitDefaultValue.ShouldBeNull();
        var includingStream = includingReadStream.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedReadStream)).ToArray();
        includingStream.Length.ShouldBe(10);
        var addedStream = includingStream.Where(m => string.Equals(m.GetDocumentationCommentId(), prefix + "Serialize(System.IO.Stream,System.Object,System.Type,CoreXml.XmlSerializerOptions)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        NUnit.Framework.Assert.That(addedStream.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "utf8Xml", "value", "inputType", "options" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        addedStream.IsStatic.ShouldBeTrue(); addedStream.ReturnsVoid.ShouldBeTrue();
        addedStream.Parameters.Take(3).ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
        addedStream.Parameters[^1].NullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
        addedStream.Parameters[^1].IsOptional.ShouldBeTrue(); addedStream.Parameters[^1].HasExplicitDefaultValue.ShouldBeTrue();
        addedStream.Parameters[^1].ExplicitDefaultValue.ShouldBeNull();
        var allOptions = includingStream.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedStream)).ToArray();
        allOptions.Length.ShouldBe(9);
        var added = allOptions.Where(m => string.Equals(m.GetDocumentationCommentId(), prefix + "SerializeToUtf8Bytes(System.Object,System.Type,CoreXml.XmlSerializerOptions)", StringComparison.Ordinal)).ShouldHaveSingleItem();
        NUnit.Framework.Assert.That(added.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "value", "inputType", "options" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        added.Parameters.Length.ShouldBe(3); added.Parameters[1].IsOptional.ShouldBeFalse();
        allOptions.ShouldAllMatch(m => { m.IsStatic.ShouldBeTrue(); var p = m.Parameters[^1]; p.IsOptional.ShouldBeTrue();
            p.Type.Name.ShouldBe("XmlSerializerOptions"); p.Type.ContainingNamespace.ToDisplayString().ShouldBe("CoreXml");
            p.NullableAnnotation.ShouldBe(NullableAnnotation.Annotated); p.HasExplicitDefaultValue.ShouldBeTrue(); p.ExplicitDefaultValue.ShouldBeNull(); });
        var options = allOptions.Where(m => !SymbolEqualityComparer.Default.Equals(m, added)).ToArray(); options.Length.ShouldBe(8);
        options.ShouldAllMatch(m => { m.IsStatic.ShouldBeTrue(); var p = m.Parameters[^1]; p.IsOptional.ShouldBeTrue(); p.Type.Name.ShouldBe("XmlSerializerOptions"); p.Type.ContainingNamespace.ToDisplayString().ShouldBe("CoreXml"); p.NullableAnnotation.ShouldBe(NullableAnnotation.Annotated); });
        options.Select(m => m.GetDocumentationCommentId()).Order(StringComparer.Ordinal).ShouldBe(ids.Select(id => prefix + id.Replace("CoreXml.Serialization.XmlSerializerContext", "CoreXml.XmlSerializerOptions", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [Test]
    public void Emitted_public_consumer_executes_all_routes_with_generated_and_base_typed_contexts()
    {
        string calls = string.Join("\n", Enumerable.Range(0, 8).Select(i => Call(i, "concrete") + ";")) + "\ninput.Position=0; output.SetLength(0); output.Position=0;\n" +
            string.Join("\n", Enumerable.Range(0, 8).Select(i => Call(i, "context") + ";"));
        var (output, run) = Generate(Probe(calls, returnValue: true)); Valid(output, run);
        using var bytes = new MemoryStream(); var emitted = output.Emit(bytes); emitted.Success.ShouldBeTrue(string.Join('\n', emitted.Diagnostics)); bytes.Position = 0;
        var load = new AssemblyLoadContext("stx-context-overloads-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try { load.LoadFromStream(bytes).GetType("Consumer", true)!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null).ShouldBe("ok"); }
        finally { load.Unload(); }
    }

    private static string Call(int route, string? argument)
    {
        string tail = argument is null ? "" : ", " + argument;
        return route switch { 0 => "XmlSerializer.Serialize(model" + tail + ")", 1 => "XmlSerializer.Serialize(model,typeof(Model)" + tail + ")",
            2 => "XmlSerializer.SerializeToUtf8Bytes(model" + tail + ")", 3 => "XmlSerializer.Serialize(output,model" + tail + ")",
            4 => "XmlSerializer.Deserialize<Model>(xml" + tail + ")", 5 => "XmlSerializer.Deserialize(xml,typeof(Model)" + tail + ")",
            6 => "XmlSerializer.Deserialize<Model>(input" + tail + ")", _ => "XmlSerializer.Deserialize<Model>(span" + tail + ")" };
    }
    private static string Probe(string calls, bool returnValue = false) => """
        public class Model {}
        [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext {}
        public static class Consumer {
        """ + (returnValue ? "public static string Run() {" : "public static void Probe() {") + """
            var model=new Model(); string xml="<Model/>"; using var output=new System.IO.MemoryStream();
            byte[] bytes=System.Text.Encoding.UTF8.GetBytes(xml); using var input=new System.IO.MemoryStream(bytes);
            ReadOnlySpan<byte> span=bytes; XmlSerializerOptions? options=null; Context concrete=Context.Default; XmlSerializerContext context=concrete;
            _=options; _=context;
        """ + calls + (returnValue ? "return \"ok\";" : "") + "}}";
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(string source)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
        var compilation = CSharpCompilation.Create("ContextOverloadsConsumer_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText("#nullable enable\nusing System;using CoreXml;using CoreXml.Serialization;\n" + source, parse)],
            References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _); return (output, driver.GetRunResult());
    }
    private static void Valid(Compilation output, GeneratorDriverRunResult run)
    {
        run.Diagnostics.ShouldBeEmpty(); output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
    }
    private sealed class SelectiveContext(Func<Type, XmlTypeInfo?> resolve) : XmlSerializerContext
    {
        public override XmlTypeInfo? GetTypeInfo(Type type) => resolve(type);
    }
    private sealed class OffsetConverter : XmlConverter<int>
    {
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }
    private sealed class NonconsumingConverter : XmlConverter<int>
    {
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => 1;
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
}
public class ContextOverloadDerived : ContextOptionsModel;
public class ContextOverloadEnvelope {public ContextOptionsMissing? Child{get;set;}}
