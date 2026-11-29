using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class GenericContextCharSpanTests
{
    // Native resource diagnostics are retired; assert the owned normalized failure and actual parser cause.
    private static void AssertParserFailure(XmlProcessingException error, ParserErrorCode code, string rawMessage)
    {
        var failure = Assert.IsType<ParserFailure>(error.InnerException);
        Assert.Equal(code, failure.Code); Assert.Equal(rawMessage, failure.RawMessage);
        Assert.Contains(rawMessage, error.Message);
    }

    private const string Ruc = "Nested XML contracts may reflect over members removed by trimming.";
    private const string Rdc = "XML collection construction and nested contracts may require runtime code generation.";

    [Fact]
    public void Signature_is_unconstrained_nullable_annotated_and_exactly_warned()
    {
        var method = Assert.Single(typeof(S).GetMethods(BindingFlags.Public | BindingFlags.Static), m => m.Name == nameof(S.Deserialize) && m.IsGenericMethodDefinition &&
            m.GetParameters() is var p && p.Length == 2 && p[0].ParameterType == typeof(ReadOnlySpan<char>) && p[1].ParameterType == typeof(XmlSerializerContext));
        var type = Assert.Single(method.GetGenericArguments());
        Assert.Equal(GenericParameterAttributes.None, type.GenericParameterAttributes); Assert.Empty(type.GetGenericParameterConstraints());
        Assert.Equal(type, method.ReturnType);
        var p = method.GetParameters(); Assert.Equal(new[] { "xml", "context" }, p.Select(x => x.Name));
        Assert.All(p, x => { Assert.False(x.IsOptional); Assert.False(x.HasDefaultValue); });
        Assert.Equal("Xml", p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax);
        var n = new NullabilityInfoContext(); Assert.All(p, x => Assert.Equal(NullabilityState.NotNull, n.Create(x).ReadState));
        Assert.Equal(NullabilityState.Nullable, n.Create(method.ReturnParameter).ReadState);
        Assert.Equal(Ruc, method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal(Rdc, method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => S.Deserialize<int>("<Int32/>".AsSpan(), (XmlSerializerContext)null!)).ParamName);
    }

    [Fact]
    public void Scalars_nullable_nil_collections_empty_and_default_use_context_route()
    {
        var context = new Context(_ => null);
        Assert.Equal(17, S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), context));
        Assert.Equal(17, S.Deserialize<int?>("<Int32>17</Int32>".AsSpan(), context));
        Assert.Null(S.Deserialize<int?>("<Int32 xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>".AsSpan(), context));
        Assert.Equal(new[] { 11, 17 }, S.Deserialize<int[]>("<Array><Item>11</Item><Item>17</Item></Array>".AsSpan(), context));
        char[] selected = "noise<Int32>17</Int32>tail".ToCharArray(), before = (char[])selected.Clone();
        Assert.Equal(17, S.Deserialize<int>(selected.AsSpan(5, 17), context)); Assert.Equal(before, selected);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>(ReadOnlySpan<char>.Empty, context));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>(default(ReadOnlySpan<char>), context));
    }

    [Fact]
    public void Factory_runs_before_owned_copy_and_resolver_mutation_afterward_cannot_change_it()
    {
        foreach (bool mutateInResolver in new[] { false, true })
        {
            char[] source = ("<r><v>17</v></r>" + new string(' ', 200_000)).ToCharArray();
            var info = new XmlTypeInfo(typeof(Model), "r", () => { if (!mutateInResolver) source.AsSpan().Fill('x'); return new Model(); },
                [new XmlPropertyInfo("v", typeof(int), _ => null, (o, v) => ((Model)o).Value = (int)v!)]);
            var options = new XmlSerializerOptions(); var context = new Context(_ => { if (mutateInResolver) source.AsSpan().Fill('x'); return info; },
                () => { source[6] = '1'; source[7] = '1'; return options; });
            // The options factory changes 17 to 11 before the input copy; resolver/model changes happen after it.
            Assert.Equal(11, S.Deserialize<Model>(source, context)!.Value);
            Assert.All(source, c => Assert.Equal('x', c)); Assert.Equal(1, context.FactoryCalls); Assert.Equal(1, context.Queries);
        }
    }

    [Fact]
    public void Supplied_options_are_used_without_factory_and_lazy_factory_fault_is_cached()
    {
        var options = new XmlSerializerOptions(); var supplied = new Context(_ => null, () => throw new Exception("bypassed"), options);
        Assert.Equal(17, S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), supplied));
        Assert.Same(options, supplied.Options); Assert.True(options.IsReadOnly); Assert.Equal(0, supplied.FactoryCalls);
        var fault = new InvalidOperationException("factory"); int calls = 0;
        var failing = new Context(_ => null, () => { calls++; throw fault; });
        Exception first = Assert.Throws<InvalidOperationException>(() => S.Deserialize<int>("<Int32/>".AsSpan(), failing));
        Assert.Same(fault, first); Assert.Same(first, Assert.Throws<InvalidOperationException>(() => S.Deserialize<int>("<Int32/>".AsSpan(), failing)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Converter_gets_actual_options_and_incomplete_consumption_is_rejected()
    {
        var options = new XmlSerializerOptions(); var converter = new IntConverter(); options.Converters.Add(converter);
        var context = new Context(_ => throw new Exception("converter must bypass metadata"), options: options);
        Assert.Equal(17, S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), context));
        Assert.Same(options, converter.Seen); Assert.Equal(1, converter.Reads); Assert.Equal(0, context.Queries);
        var partial = new XmlSerializerOptions(); partial.Converters.Add(new IntConverter { Consume = false });
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), new Context(_ => null, options: partial)));
    }

    [Fact]
    public void Context_selected_metadata_has_no_fallback_and_keeps_resolver_exception_identity()
    {
        var missing = new Context(_ => null);
        Assert.Throws<NotSupportedException>(() => S.Deserialize<Model>("<r/>".AsSpan(), missing)); Assert.Equal(1, missing.Queries);
        var fault = new FormatException("resolver"); int calls = 0;
        var context = new Context(_ => { calls++; throw fault; });
        Exception first = Assert.Throws<FormatException>(() => S.Deserialize<Model>("<r/>".AsSpan(), context));
        Assert.Same(fault, first); Assert.Same(first, Assert.Throws<FormatException>(() => S.Deserialize<Model>("<r/>".AsSpan(), context)));
        Assert.Equal(1, calls);
    }

    [Fact]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Compact_document_controls_keep_malformed_trailing_dtd_external_depth_and_utf16_limits()
    {
        var context = new Context(_ => null);
        foreach (string xml in new[] { "<String>", "<String/>tail", "<String/>" + new string(' ', 200_000) + "<" })
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(xml.AsSpan(), context));
        const string dtd = "<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(dtd.AsSpan(), context));
        Assert.Equal("ok", S.Deserialize<string>(dtd.AsSpan(), new Context(_ => null, options: new XmlSerializerOptions { AllowDtd = true })));
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>("<!DOCTYPE String SYSTEM 'urn:no'><String/>".AsSpan(), new Context(_ => null, options: new XmlSerializerOptions { AllowDtd = true }))), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        const string unicode = "<String>😀é</String>";
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(unicode.AsSpan(), new Context(_ => null, options: new XmlSerializerOptions { MaxCharactersInDocument = unicode.Length - 1 }))), ParserErrorCode.DocumentLimit, "XML document character limit exceeded.");
        Assert.Equal("😀é", S.Deserialize<string>(unicode.AsSpan(), new Context(_ => null, options: new XmlSerializerOptions { MaxCharactersInDocument = unicode.Length })));
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), []);
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>("<r><unknown><deeper/></unknown></r>".AsSpan(), new Context(_ => info, options: new XmlSerializerOptions { MaxDepth = 2 }))), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        Assert.IsType<Model>(S.Deserialize<Model>("<r><unknown><deeper/></unknown></r>".AsSpan(), new Context(_ => info, options: new XmlSerializerOptions { MaxDepth = 8 })));
    }

    [Fact]
    public void Compiler_binds_typed_context_and_sibling_shapes_but_reports_only_untyped_ambiguities()
    {
        const string source = """
            using System; using System.IO; using System.Text.Xml; using System.Text.Xml.Serialization;
            class Probe {
              static void Calls(ReadOnlySpan<char> chars, XmlSerializerContext context, XmlSerializerOptions options, string text, byte[] bytes, Stream stream) {
                XmlSerializer.Deserialize<int>(chars, context); XmlSerializer.Deserialize<int>(chars, options); XmlSerializer.Deserialize<int>(chars);
                XmlSerializer.Deserialize<int>(text, context); XmlSerializer.Deserialize<int>(text, options);
                XmlSerializer.Deserialize<int>(bytes.AsSpan(), context); XmlSerializer.Deserialize<int>(bytes.AsSpan(), options);
                XmlSerializer.Deserialize<int>(stream, context); XmlSerializer.Deserialize<int>(stream, options);
                XmlSerializer.Deserialize<int>(chars, null); XmlSerializer.Deserialize<int>(chars, default); XmlSerializer.Deserialize<int>(chars, new());
              }
            }
            """;
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(S).Assembly.Location)).DistinctBy(reference => reference.Display).ToArray();
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp14));
        var compilation = CSharpCompilation.Create("GenericContextCharSpanBinding", [tree], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var model = compilation.GetSemanticModel(tree); var calls = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
            .Where(call => call.Expression.ToString().StartsWith("XmlSerializer.Deserialize", StringComparison.Ordinal)).ToArray();
        var diagnostics = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Equal(12, calls.Length); Assert.Equal(3, diagnostics.Length); Assert.All(diagnostics, d => Assert.Equal("CS0121", d.Id));
        for (int i = 0; i < 9; i++)
        {
            var symbol = Assert.IsAssignableFrom<IMethodSymbol>(model.GetSymbolInfo(calls[i]).Symbol);
            Assert.Equal(SpecialType.System_Int32, symbol.ReturnType.SpecialType);
            Assert.Equal(i is 0 or 3 or 5 or 7 ? nameof(XmlSerializerContext) : nameof(XmlSerializerOptions), symbol.Parameters[^1].Type.Name);
        }
        Assert.All(calls.Skip(9), call => Assert.Null(model.GetSymbolInfo(call).Symbol));
    }

    private sealed class Model { public int Value; }
    private sealed class Context(Func<Type, XmlTypeInfo?> resolve, Func<XmlSerializerOptions?>? factory = null, XmlSerializerOptions? options = null) : XmlSerializerContext(options)
    {
        internal int FactoryCalls, Queries;
        protected override XmlSerializerOptions? CreateGeneratedOptions() { FactoryCalls++; return factory?.Invoke(); }
        public override XmlTypeInfo? GetTypeInfo(Type type) { Queries++; return resolve(type); }
    }
    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads; internal bool Consume = true; internal XmlSerializerOptions? Seen;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Seen = options; return Consume ? XmlConvert.ToInt32(reader.ReadElementContentAsString()) : 0; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new Exception("no writes");
    }
}
