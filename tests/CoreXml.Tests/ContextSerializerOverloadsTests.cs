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
using Xunit;
using Serializer = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class ContextSerializerOverloadsTests
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location)).ToArray();

    [Fact]
    public void All_eight_context_routes_match_owned_options_with_visible_converter_settings()
    {
        var options = new XmlSerializerOptions { IgnoreNullValues = true, WriteIndented = true };
        options.Converters.Add(new OffsetConverter()); var generated = new OwnedOptionsContext(options);
        XmlSerializerContext context = generated; var value = new ContextOptionsModel { Value = 7, Label = "é😀" };
        string xml = Serializer.Serialize(value, context);
        Assert.Equal(Serializer.Serialize(value, options), xml); Assert.Contains(">107<", xml);
        Assert.Equal(xml, Serializer.Serialize(value, typeof(ContextOptionsModel), context));
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, context); Assert.Equal(Serializer.SerializeToUtf8Bytes(value, options), bytes);
        Assert.Equal((byte)'<', bytes[0]); Assert.Equal(xml, Encoding.UTF8.GetString(bytes));
        using var output = new MemoryStream(); Serializer.Serialize(output, value, context); Assert.True(output.CanWrite); Assert.Equal(bytes, output.ToArray());
        AssertModel(Serializer.Deserialize<ContextOptionsModel>(xml, context));
        AssertModel(Assert.IsType<ContextOptionsModel>(Serializer.Deserialize(xml, typeof(ContextOptionsModel), context)));
        using var input = new MemoryStream(bytes); AssertModel(Serializer.Deserialize<ContextOptionsModel>(input, context)); Assert.True(input.CanRead);
        byte[] saved = bytes.ToArray(); AssertModel(Serializer.Deserialize<ContextOptionsModel>(bytes.AsSpan(), context)); Assert.Equal(saved, bytes);
        Assert.Same(generated.Entry, generated.GetTypeInfo(typeof(ContextOptionsModel)));
        var nullMember = new ContextOptionsModel { Value = 7 };
        Assert.DoesNotContain("Label", Serializer.Serialize(nullMember, context));
        Assert.Contains("nil=", Serializer.Serialize(nullMember, OwnedOptionsContext.Default));
        static void AssertModel(ContextOptionsModel? model) { Assert.NotNull(model); Assert.Equal(7, model.Value); Assert.Equal("é😀", model.Label); }
    }

    [Fact]
    public void Builtin_and_collection_roots_do_not_require_eager_context_registration()
    {
        var context = OwnedOptionsContext.Default;
        Assert.Null(context.GetTypeInfo(typeof(int))); Assert.Null(context.GetTypeInfo(typeof(List<int>)));
        Assert.Equal(4, Serializer.Deserialize<int>(Serializer.Serialize(4, context), context));
        Assert.Null(Serializer.Deserialize<int?>(Serializer.Serialize<int?>(null, context), context));
        Assert.Equal(new[] { 1, 2 }, Serializer.Deserialize<int[]>(Serializer.Serialize(new[] { 1, 2 }, context), context));
        Assert.Equal(new[] { 1, 2 }, Serializer.Deserialize<List<int>>(Serializer.Serialize(new List<int> { 1, 2 }, context), context));
        var dictionary = new Dictionary<string, int>(StringComparer.Ordinal) { ["key"] = 3 };
        Assert.Equal(3, Serializer.Deserialize<Dictionary<string, int>>(Serializer.Serialize(dictionary, context), context)!["key"]);
        var items = new List<ContextOptionsModel> { new() { Value = 5 } };
        Assert.Equal(5, Assert.Single(Serializer.Deserialize<List<ContextOptionsModel>>(Serializer.Serialize(items, context), context)!).Value);
        Assert.Equal(6, Serializer.Deserialize<Dictionary<string, ContextOptionsModel>>(Serializer.Serialize(new Dictionary<string, ContextOptionsModel>(StringComparer.Ordinal) { ["x"] = new() { Value = 6 } }, context), context)!["x"].Value);
    }

    [Fact]
    public void Missing_root_member_and_reached_item_contracts_do_not_fall_back_to_reflection()
    {
        var context = new SelectiveContext(type => type == typeof(ContextOverloadEnvelope) ? ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type) : null);
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new ContextOptionsMissing(), context));
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize<ContextOptionsMissing>("<ContextOptionsMissing/>", context));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new ContextOverloadEnvelope { Child = new() }, context));
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize<ContextOverloadEnvelope>("<ContextOverloadEnvelope><Child/></ContextOverloadEnvelope>", context));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new List<ContextOptionsMissing> { new() }, context));
        Assert.Throws<NotSupportedException>(() => Serializer.Deserialize<List<ContextOptionsMissing>>("<List><Item/></List>", context));
        Assert.Empty(Serializer.Deserialize<List<ContextOptionsMissing>>(Serializer.Serialize(new List<ContextOptionsMissing>(), context), context)!);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Wrong_metadata_type_retains_engine_validation(bool read)
    {
        var context = new SelectiveContext(_ => new XmlTypeInfo(typeof(string), "wrong", null, []));
        if (read) Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<ContextOptionsModel>("<wire/>", context));
        else Assert.Throws<InvalidOperationException>(() => Serializer.Serialize(new ContextOptionsModel(), context));
    }

    [Fact]
    public void Value_type_polymorphism_root_nil_and_converter_consumption_checks_are_not_bypassed()
    {
        var context = OwnedOptionsContext.Default;
        Assert.Throws<ArgumentException>(() => Serializer.Serialize("not an integer", typeof(int), context));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize<ContextOptionsModel>(new ContextOverloadDerived(), context));
        Assert.Throws<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<ContextOptionsModel>("<other/>", context));
        Assert.Null(Serializer.Deserialize<ContextOptionsModel>(Serializer.Serialize<ContextOptionsModel?>(null, context), context));
        Assert.Throws<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<int>("<Int32 xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", context));
        var options = new XmlSerializerOptions(); options.Converters.Add(new NonconsumingConverter());
        Assert.Throws<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<int>("<Int32>1</Int32>", new OwnedOptionsContext(options)));
    }

    [Fact]
    public void Shared_safely_published_context_roundtrips_in_parallel()
    {
        var context = OwnedOptionsContext.Default;
        Parallel.For(0, 32, i => Assert.Equal(i, Serializer.Deserialize<ContextOptionsModel>(Serializer.Serialize(new ContextOptionsModel { Value = i }, context), context)!.Value));
    }

    [Theory]
    [InlineData("dtd")] [InlineData("depth")] [InlineData("document")] [InlineData("entities")] [InlineData("external")] [InlineData("external-subset")]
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
            var error = Assert.Throws<XmlProcessingException>(read);
            Assert.Contains(expected, error.Message);
            ParserErrorCode? code = policy switch { "depth" => ParserErrorCode.ElementNestingLimit, "document" => ParserErrorCode.DocumentLimit, "entities" => ParserErrorCode.EntityLimit, _ => null };
            if (code is { } quota)
            {
                var failure = Assert.IsType<ParserFailure>(error.InnerException);
                Assert.Equal(quota, failure.Code); Assert.Equal(expected, failure.RawMessage);
            }
        }
        var context = new OwnedOptionsContext(options); byte[] bytes = Encoding.UTF8.GetBytes(xml);
        CheckPolicy(() => Serializer.Deserialize<string>(xml, context));
        CheckPolicy(() => Serializer.Deserialize(xml, typeof(string), context));
        using var input = new MemoryStream(bytes);
        CheckPolicy(() => Serializer.Deserialize<string>(input, context)); Assert.True(input.CanRead);
        CheckPolicy(() => Serializer.Deserialize<string>(bytes.AsSpan(), context));
    }

    [Fact]
    public void Stream_failures_leave_callers_open_and_writer_may_leave_partial_output()
    {
        var context = new OwnedOptionsContext(new XmlSerializerOptions { MaxDepth = 1 });
        using var output = new MemoryStream();
        Assert.Throws<CoreXml.XmlProcessingException>(() => Serializer.Serialize(output, new ContextOptionsModel { Value = 1 }, context));
        // WriteElement rejects child depth before layout/start; healthy disposal closes the pending root.
        Assert.True(output.CanWrite); Assert.Equal(Encoding.UTF8.GetBytes("<wire />"), output.ToArray());
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("<wrong/>"));
        Assert.Throws<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<ContextOptionsModel>(input, context)); Assert.True(input.CanRead);
    }

    [Theory]
    [InlineData("utf8")] [InlineData("utf16le")] [InlineData("utf16be")]
    public void Encoding_boms_and_declarations_remain_native_stream_and_span_behavior(string codec)
    {
        Encoding encoding = codec switch { "utf8" => new UTF8Encoding(true, true), "utf16le" => Encoding.Unicode, _ => Encoding.BigEndianUnicode };
        string name = string.Equals(codec, "utf8", StringComparison.Ordinal) ? "utf-8" : "utf-16";
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes("<?xml version='1.0' encoding='" + name + "'?><String>é😀</String>")).ToArray();
        using var stream = new MemoryStream(bytes);
        Assert.Equal("é😀", Serializer.Deserialize<string>(stream, OwnedOptionsContext.Default)); Assert.True(stream.CanRead);
        Assert.Equal("é😀", Serializer.Deserialize<string>(bytes.AsSpan(), OwnedOptionsContext.Default));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void Null_context_for_each_valid_input_is_rejected_with_context_parameter(int route)
    {
        XmlSerializerContext context = null!; var value = new ContextOptionsModel(); using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<wire/>"));
        var error = Assert.Throws<ArgumentNullException>(() =>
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
        Assert.Equal("context", error.ParamName);
    }

    [Fact]
    public void Existing_direct_null_parameters_take_precedence_over_context_validation()
    {
        XmlSerializerContext context = null!;
        Assert.Equal("inputType", Assert.Throws<ArgumentNullException>(() => Serializer.Serialize(new object(), null!, context)).ParamName);
        Assert.Equal("utf8Xml", Assert.Throws<ArgumentNullException>(() => Serializer.Serialize((Stream)null!, 1, context)).ParamName);
        Assert.Equal("xml", Assert.Throws<ArgumentNullException>(() => Serializer.Deserialize<ContextOptionsModel>((string)null!, context)).ParamName);
        Assert.Equal("xml", Assert.Throws<ArgumentNullException>(() => Serializer.Deserialize((string)null!, null!, context)).ParamName);
        Assert.Equal("returnType", Assert.Throws<ArgumentNullException>(() => Serializer.Deserialize("<wire/>", null!, context)).ParamName);
        Assert.Equal("xml", Assert.Throws<ArgumentNullException>(() => Serializer.Deserialize<ContextOptionsModel>((Stream)null!, context)).ParamName);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void Null_default_and_target_typed_new_ambiguities_have_explicit_semantic_preserving_migrations(int route)
    {
        foreach (string argument in new[] { "null", "default", "new() { MaxDepth = 3 }" })
        {
            var (output, run) = Generate(Probe(Call(route, argument) + ";")); Assert.Empty(run.Diagnostics);
            var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.NotEmpty(errors); Assert.All(errors, d => Assert.Equal("CS0121", d.Id));
        }
        foreach (string? argument in new string?[] { null, "context", "options", "(XmlSerializerOptions?)null", "(XmlSerializerContext)null!", "new XmlSerializerOptions { MaxDepth = 3 }" })
        {
            var (output, run) = Generate(Probe(Call(route, argument) + ";")); Valid(output, run);
        }
    }

    [Fact]
    public void Public_api_has_exactly_eight_required_context_overloads_and_keeps_eight_optional_options_forms()
    {
        var (output, run) = Generate(Probe("")); Valid(output, run);
        var methods = output.GetTypeByMetadataName("CoreXml.XmlSerializer")!.GetMembers().OfType<IMethodSymbol>().Where(m => m.DeclaredAccessibility == Accessibility.Public).ToArray();
        string prefix = "M:CoreXml.XmlSerializer.";
        var allContextOverloads = methods.Where(m => string.Equals(m.Parameters.LastOrDefault()?.Type.ToDisplayString(), "CoreXml.Serialization.XmlSerializerContext", StringComparison.Ordinal)).ToArray();
        Assert.Equal(41, allContextOverloads.Length);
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
            var m = Assert.Single(allContextOverloads, candidate => string.Equals(candidate.GetDocumentationCommentId(), prefix + addedId, StringComparison.Ordinal));
            Assert.True(m.IsStatic);
            Assert.All(m.Parameters, p => { Assert.False(p.IsOptional); Assert.False(p.HasExplicitDefaultValue); });
            Assert.DoesNotContain(m.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal));
            Assert.DoesNotContain(m.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal));
        }
        var p7ContextOverloads = allContextOverloads.Where(m => !addedPostP7ContextIds.Select(id => prefix + id).Contains(m.GetDocumentationCommentId(), StringComparer.Ordinal)).ToArray();
        Assert.Equal(18, p7ContextOverloads.Length);
        string[] coreContextIds = [
            "Serialize``1(CoreXml.CoreXmlWriter,``0,CoreXml.Serialization.XmlSerializerContext)",
            "Serialize(CoreXml.CoreXmlWriter,System.Object,System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize``1(CoreXml.CoreXmlReader,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize(CoreXml.CoreXmlReader,System.Type,CoreXml.Serialization.XmlSerializerContext)"
        ];
        foreach (string coreId in coreContextIds)
        {
            var m = Assert.Single(p7ContextOverloads, candidate => string.Equals(candidate.GetDocumentationCommentId(), prefix + coreId, StringComparison.Ordinal));
            Assert.True(m.IsStatic);
            Assert.All(m.Parameters, p => { Assert.False(p.IsOptional); Assert.False(p.HasExplicitDefaultValue); });
            Assert.DoesNotContain(m.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal));
            Assert.DoesNotContain(m.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal));
        }
        var includingGenericContextCharSpan = p7ContextOverloads.Where(m => !coreContextIds.Select(id => prefix + id).Contains(m.GetDocumentationCommentId(), StringComparer.Ordinal)).ToArray();
        Assert.Equal(14, includingGenericContextCharSpan.Length);
        var genericContextCharSpan = Assert.Single(includingGenericContextCharSpan, m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.Deserialize``1(System.ReadOnlySpan{System.Char},CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal));
        Assert.True(genericContextCharSpan.IsStatic); Assert.True(genericContextCharSpan.IsGenericMethod);
        var includingContextCharSpan = includingGenericContextCharSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, genericContextCharSpan)).ToArray();
        Assert.Equal(13, includingContextCharSpan.Length);
        var addedContextCharSpan = Assert.Single(includingContextCharSpan, m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.Deserialize(System.ReadOnlySpan{System.Char},System.Type,CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal));
        Assert.True(addedContextCharSpan.IsStatic); Assert.False(addedContextCharSpan.IsGenericMethod);
        Assert.Equal("object?", addedContextCharSpan.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        Assert.Equal(new[] { "xml", "returnType", "context" }, addedContextCharSpan.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.All(addedContextCharSpan.Parameters, p => { Assert.False(p.IsOptional); Assert.False(p.HasExplicitDefaultValue); Assert.Equal(NullableAnnotation.NotAnnotated, p.NullableAnnotation); });
        Assert.Equal("Xml", Assert.Single(addedContextCharSpan.Parameters[0].GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "StringSyntaxAttribute", StringComparison.Ordinal)).ConstructorArguments[0].Value);
        Assert.DoesNotContain(addedContextCharSpan.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal));
        Assert.DoesNotContain(addedContextCharSpan.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal));
        var includingContextSpan = includingContextCharSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedContextCharSpan)).ToArray();
        Assert.Equal(12, includingContextSpan.Length);
        var addedContextSpan = Assert.Single(includingContextSpan, m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.Deserialize(System.ReadOnlySpan{System.Byte},System.Type,CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal));
        Assert.False(addedContextSpan.IsGenericMethod);
        Assert.Equal("object?", addedContextSpan.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        Assert.Equal(new[] { "utf8Xml", "returnType", "context" }, addedContextSpan.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.All(addedContextSpan.Parameters, p => { Assert.False(p.IsOptional); Assert.False(p.HasExplicitDefaultValue); Assert.Equal(NullableAnnotation.NotAnnotated, p.NullableAnnotation); });
        Assert.DoesNotContain(addedContextSpan.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal));
        Assert.DoesNotContain(addedContextSpan.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal));
        var includingReadContextStream = includingContextSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedContextSpan)).ToArray();
        Assert.Equal(11, includingReadContextStream.Length);
        var addedReadContextStream = Assert.Single(includingReadContextStream, m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.Deserialize(System.IO.Stream,System.Type,CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal));
        Assert.True(addedReadContextStream.IsStatic); Assert.False(addedReadContextStream.IsGenericMethod);
        Assert.Equal(SpecialType.System_Object, addedReadContextStream.ReturnType.SpecialType);
        Assert.Equal(NullableAnnotation.Annotated, addedReadContextStream.ReturnNullableAnnotation);
        Assert.Equal(new[] { "xml", "returnType", "context" }, addedReadContextStream.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.All(addedReadContextStream.Parameters, p => { Assert.False(p.IsOptional); Assert.False(p.HasExplicitDefaultValue); });
        Assert.All(addedReadContextStream.Parameters, p => Assert.Equal(NullableAnnotation.NotAnnotated, p.NullableAnnotation));
        var includingContextStream = includingReadContextStream.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedReadContextStream)).ToArray();
        Assert.Equal(10, includingContextStream.Length);
        var addedContextStream = Assert.Single(includingContextStream, m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.Serialize(System.IO.Stream,System.Object,System.Type,CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal));
        Assert.True(addedContextStream.IsStatic); Assert.False(addedContextStream.IsGenericMethod); Assert.True(addedContextStream.ReturnsVoid);
        Assert.Equal(new[] { "utf8Xml", "value", "inputType", "context" }, addedContextStream.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.All(addedContextStream.Parameters, p => { Assert.False(p.IsOptional); Assert.False(p.HasExplicitDefaultValue); });
        Assert.Equal(new[] { NullableAnnotation.NotAnnotated, NullableAnnotation.Annotated, NullableAnnotation.NotAnnotated, NullableAnnotation.NotAnnotated },
            addedContextStream.Parameters.Select(p => p.NullableAnnotation));
        var allContexts = includingContextStream.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedContextStream)).ToArray();
        Assert.Equal(9, allContexts.Length);
        var addedContext = Assert.Single(allContexts, m => string.Equals(m.GetDocumentationCommentId(), "M:CoreXml.XmlSerializer.SerializeToUtf8Bytes(System.Object,System.Type,CoreXml.Serialization.XmlSerializerContext)", StringComparison.Ordinal));
        Assert.True(addedContext.IsStatic); Assert.False(addedContext.IsGenericMethod);
        var bytes = Assert.IsAssignableFrom<IArrayTypeSymbol>(addedContext.ReturnType);
        Assert.Equal(SpecialType.System_Byte, bytes.ElementType.SpecialType);
        Assert.Equal(NullableAnnotation.NotAnnotated, addedContext.ReturnNullableAnnotation);
        Assert.Equal(new[] { "value", "inputType", "context" }, addedContext.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.All(addedContext.Parameters, p => Assert.False(p.IsOptional));
        Assert.Equal(new[] { NullableAnnotation.Annotated, NullableAnnotation.NotAnnotated, NullableAnnotation.NotAnnotated },
            addedContext.Parameters.Select(p => p.NullableAnnotation));
        var contexts = allContexts.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedContext)).ToArray();
        Assert.Equal(8, contexts.Length); Assert.All(contexts, m => { Assert.True(m.IsStatic); Assert.False(m.Parameters[^1].IsOptional); Assert.Equal("context", m.Parameters[^1].Name); });
        string[] ids = ["Serialize``1(``0,CoreXml.Serialization.XmlSerializerContext)", "Serialize(System.Object,System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "SerializeToUtf8Bytes``1(``0,CoreXml.Serialization.XmlSerializerContext)", "Serialize``1(System.IO.Stream,``0,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize``1(System.String,CoreXml.Serialization.XmlSerializerContext)", "Deserialize(System.String,System.Type,CoreXml.Serialization.XmlSerializerContext)",
            "Deserialize``1(System.IO.Stream,CoreXml.Serialization.XmlSerializerContext)", "Deserialize``1(System.ReadOnlySpan{System.Byte},CoreXml.Serialization.XmlSerializerContext)"];
        Assert.Equal(ids.Select(id => prefix + id).Order(StringComparer.Ordinal), contexts.Select(m => m.GetDocumentationCommentId()).Order(StringComparer.Ordinal));
        var allOptionsOverloads = methods.Where(m => string.Equals(m.Parameters.LastOrDefault()?.Name, "options", StringComparison.Ordinal)).ToArray();
        Assert.Equal(41, allOptionsOverloads.Length);
        foreach (string addedId in addedPostP7ContextIds)
        {
            string optId = prefix + addedId.Replace("CoreXml.Serialization.XmlSerializerContext", "CoreXml.XmlSerializerOptions", StringComparison.Ordinal);
            var m = Assert.Single(allOptionsOverloads, candidate => string.Equals(candidate.GetDocumentationCommentId(), optId, StringComparison.Ordinal));
            Assert.True(m.IsStatic);
            var p = m.Parameters[^1];
            Assert.True(p.IsOptional); Assert.True(p.HasExplicitDefaultValue); Assert.Null(p.ExplicitDefaultValue);
            Assert.Equal(NullableAnnotation.Annotated, p.NullableAnnotation);
            Assert.Contains(m.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal));
            Assert.Contains(m.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal));
        }
        var p7OptionsOverloads = allOptionsOverloads.Where(m => !addedPostP7ContextIds.Select(id => prefix + id.Replace("CoreXml.Serialization.XmlSerializerContext", "CoreXml.XmlSerializerOptions", StringComparison.Ordinal)).Contains(m.GetDocumentationCommentId(), StringComparer.Ordinal)).ToArray();
        Assert.Equal(18, p7OptionsOverloads.Length);
        foreach (string coreId in coreContextIds)
        {
            string optId = prefix + coreId.Replace("CoreXml.Serialization.XmlSerializerContext", "CoreXml.XmlSerializerOptions", StringComparison.Ordinal);
            var m = Assert.Single(p7OptionsOverloads, candidate => string.Equals(candidate.GetDocumentationCommentId(), optId, StringComparison.Ordinal));
            Assert.True(m.IsStatic);
            var p = m.Parameters[^1];
            Assert.True(p.IsOptional); Assert.True(p.HasExplicitDefaultValue); Assert.Null(p.ExplicitDefaultValue);
            Assert.Equal(NullableAnnotation.Annotated, p.NullableAnnotation);
            Assert.Contains(m.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal));
            Assert.Contains(m.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal));
        }
        var includingGenericCharSpan = p7OptionsOverloads.Where(m => !coreContextIds.Select(id => prefix + id.Replace("CoreXml.Serialization.XmlSerializerContext", "CoreXml.XmlSerializerOptions", StringComparison.Ordinal)).Contains(m.GetDocumentationCommentId(), StringComparer.Ordinal)).ToArray();
        Assert.Equal(14, includingGenericCharSpan.Length);
        var addedGenericCharSpan = Assert.Single(includingGenericCharSpan, m => string.Equals(m.GetDocumentationCommentId(), prefix + "Deserialize``1(System.ReadOnlySpan{System.Char},CoreXml.XmlSerializerOptions)", StringComparison.Ordinal));
        Assert.True(addedGenericCharSpan.IsGenericMethod); Assert.True(addedGenericCharSpan.IsStatic);
        Assert.Equal("T?", addedGenericCharSpan.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        Assert.Equal(new[] { "xml", "options" }, addedGenericCharSpan.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.False(addedGenericCharSpan.Parameters[0].IsOptional); Assert.False(addedGenericCharSpan.Parameters[0].HasExplicitDefaultValue);
        Assert.True(addedGenericCharSpan.Parameters[1].IsOptional); Assert.True(addedGenericCharSpan.Parameters[1].HasExplicitDefaultValue);
        Assert.Null(addedGenericCharSpan.Parameters[1].ExplicitDefaultValue); Assert.Equal(NullableAnnotation.Annotated, addedGenericCharSpan.Parameters[1].NullableAnnotation);
        Assert.Equal("Xml", Assert.Single(addedGenericCharSpan.Parameters[0].GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "StringSyntaxAttribute", StringComparison.Ordinal)).ConstructorArguments[0].Value);
        Assert.Contains(addedGenericCharSpan.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal));
        Assert.Contains(addedGenericCharSpan.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal));
        var includingCharSpan = includingGenericCharSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedGenericCharSpan)).ToArray();
        Assert.Equal(13, includingCharSpan.Length);
        var addedCharSpan = Assert.Single(includingCharSpan, m => string.Equals(m.GetDocumentationCommentId(), prefix + "Deserialize(System.ReadOnlySpan{System.Char},System.Type,CoreXml.XmlSerializerOptions)", StringComparison.Ordinal));
        Assert.False(addedCharSpan.IsGenericMethod); Assert.True(addedCharSpan.IsStatic);
        Assert.Equal("object?", addedCharSpan.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        Assert.Equal(new[] { "xml", "returnType", "options" }, addedCharSpan.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.All(addedCharSpan.Parameters.Take(2), p => { Assert.False(p.IsOptional); Assert.False(p.HasExplicitDefaultValue); Assert.Equal(NullableAnnotation.NotAnnotated, p.NullableAnnotation); });
        Assert.True(addedCharSpan.Parameters[^1].IsOptional); Assert.True(addedCharSpan.Parameters[^1].HasExplicitDefaultValue);
        Assert.Null(addedCharSpan.Parameters[^1].ExplicitDefaultValue); Assert.Equal(NullableAnnotation.Annotated, addedCharSpan.Parameters[^1].NullableAnnotation);
        Assert.Equal("Xml", Assert.Single(addedCharSpan.Parameters[0].GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "StringSyntaxAttribute", StringComparison.Ordinal)).ConstructorArguments[0].Value);
        Assert.Contains(addedCharSpan.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresUnreferencedCodeAttribute", StringComparison.Ordinal));
        Assert.Contains(addedCharSpan.GetAttributes(), a => string.Equals(a.AttributeClass?.Name, "RequiresDynamicCodeAttribute", StringComparison.Ordinal));
        var includingReadSpan = includingCharSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedCharSpan)).ToArray();
        Assert.Equal(12, includingReadSpan.Length);
        var addedReadSpan = Assert.Single(includingReadSpan, m => string.Equals(m.GetDocumentationCommentId(), prefix + "Deserialize(System.ReadOnlySpan{System.Byte},System.Type,CoreXml.XmlSerializerOptions)", StringComparison.Ordinal));
        Assert.Equal(new[] { "utf8Xml", "returnType", "options" }, addedReadSpan.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.True(addedReadSpan.IsStatic); Assert.Equal(SpecialType.System_Object, addedReadSpan.ReturnType.SpecialType);
        Assert.Equal(NullableAnnotation.Annotated, addedReadSpan.ReturnNullableAnnotation);
        Assert.False(addedReadSpan.Parameters[0].IsOptional); Assert.False(addedReadSpan.Parameters[1].IsOptional);
        Assert.Equal(NullableAnnotation.Annotated, addedReadSpan.Parameters[^1].NullableAnnotation);
        Assert.True(addedReadSpan.Parameters[^1].IsOptional); Assert.True(addedReadSpan.Parameters[^1].HasExplicitDefaultValue);
        Assert.Null(addedReadSpan.Parameters[^1].ExplicitDefaultValue);
        var includingReadStream = includingReadSpan.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedReadSpan)).ToArray();
        Assert.Equal(11, includingReadStream.Length);
        var addedReadStream = Assert.Single(includingReadStream, m => string.Equals(m.GetDocumentationCommentId(), prefix + "Deserialize(System.IO.Stream,System.Type,CoreXml.XmlSerializerOptions)", StringComparison.Ordinal));
        Assert.Equal(new[] { "xml", "returnType", "options" }, addedReadStream.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.True(addedReadStream.IsStatic); Assert.Equal(SpecialType.System_Object, addedReadStream.ReturnType.SpecialType);
        Assert.Equal(NullableAnnotation.Annotated, addedReadStream.ReturnNullableAnnotation);
        Assert.False(addedReadStream.Parameters[0].IsOptional); Assert.False(addedReadStream.Parameters[1].IsOptional);
        Assert.Equal(NullableAnnotation.Annotated, addedReadStream.Parameters[^1].NullableAnnotation);
        Assert.True(addedReadStream.Parameters[^1].IsOptional); Assert.True(addedReadStream.Parameters[^1].HasExplicitDefaultValue);
        Assert.Null(addedReadStream.Parameters[^1].ExplicitDefaultValue);
        var includingStream = includingReadStream.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedReadStream)).ToArray();
        Assert.Equal(10, includingStream.Length);
        var addedStream = Assert.Single(includingStream, m => string.Equals(m.GetDocumentationCommentId(), prefix + "Serialize(System.IO.Stream,System.Object,System.Type,CoreXml.XmlSerializerOptions)", StringComparison.Ordinal));
        Assert.Equal(new[] { "utf8Xml", "value", "inputType", "options" }, addedStream.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.True(addedStream.IsStatic); Assert.True(addedStream.ReturnsVoid);
        Assert.All(addedStream.Parameters.Take(3), p => Assert.False(p.IsOptional));
        Assert.Equal(NullableAnnotation.Annotated, addedStream.Parameters[^1].NullableAnnotation);
        Assert.True(addedStream.Parameters[^1].IsOptional); Assert.True(addedStream.Parameters[^1].HasExplicitDefaultValue);
        Assert.Null(addedStream.Parameters[^1].ExplicitDefaultValue);
        var allOptions = includingStream.Where(m => !SymbolEqualityComparer.Default.Equals(m, addedStream)).ToArray();
        Assert.Equal(9, allOptions.Length);
        var added = Assert.Single(allOptions, m => string.Equals(m.GetDocumentationCommentId(), prefix + "SerializeToUtf8Bytes(System.Object,System.Type,CoreXml.XmlSerializerOptions)", StringComparison.Ordinal));
        Assert.Equal(new[] { "value", "inputType", "options" }, added.Parameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.Equal(3, added.Parameters.Length); Assert.False(added.Parameters[1].IsOptional);
        Assert.All(allOptions, m => { Assert.True(m.IsStatic); var p = m.Parameters[^1]; Assert.True(p.IsOptional);
            Assert.Equal("XmlSerializerOptions", p.Type.Name); Assert.Equal("CoreXml", p.Type.ContainingNamespace.ToDisplayString());
            Assert.Equal(NullableAnnotation.Annotated, p.NullableAnnotation); Assert.True(p.HasExplicitDefaultValue); Assert.Null(p.ExplicitDefaultValue); });
        var options = allOptions.Where(m => !SymbolEqualityComparer.Default.Equals(m, added)).ToArray(); Assert.Equal(8, options.Length);
        Assert.All(options, m => { Assert.True(m.IsStatic); var p = m.Parameters[^1]; Assert.True(p.IsOptional); Assert.Equal("XmlSerializerOptions", p.Type.Name); Assert.Equal("CoreXml", p.Type.ContainingNamespace.ToDisplayString()); Assert.Equal(NullableAnnotation.Annotated, p.NullableAnnotation); });
        Assert.Equal(ids.Select(id => prefix + id.Replace("CoreXml.Serialization.XmlSerializerContext", "CoreXml.XmlSerializerOptions", StringComparison.Ordinal)).Order(StringComparer.Ordinal), options.Select(m => m.GetDocumentationCommentId()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Emitted_public_consumer_executes_all_routes_with_generated_and_base_typed_contexts()
    {
        string calls = string.Join("\n", Enumerable.Range(0, 8).Select(i => Call(i, "concrete") + ";")) + "\ninput.Position=0; output.SetLength(0); output.Position=0;\n" +
            string.Join("\n", Enumerable.Range(0, 8).Select(i => Call(i, "context") + ";"));
        var (output, run) = Generate(Probe(calls, returnValue: true)); Valid(output, run);
        using var bytes = new MemoryStream(); var emitted = output.Emit(bytes); Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics)); bytes.Position = 0;
        var load = new AssemblyLoadContext("stx-context-overloads-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try { Assert.Equal("ok", load.LoadFromStream(bytes).GetType("Consumer", true)!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)); }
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
        Assert.Empty(run.Diagnostics); Assert.Empty(output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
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
