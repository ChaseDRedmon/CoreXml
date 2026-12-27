using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class GenericContextCharSpanTests
{

    [Test]
    public void Signature_is_unconstrained_nullable_annotated_and_exactly_warned()
    {
        var method = typeof(S).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => string.Equals(m.Name, nameof(S.Deserialize), StringComparison.Ordinal) && m.IsGenericMethodDefinition &&
            m.GetParameters() is var p && p.Length == 2 && p[0].ParameterType == typeof(ReadOnlySpan<char>) && p[1].ParameterType == typeof(XmlSerializerContext)).ShouldHaveSingleItem();
        var type = method.GetGenericArguments().ShouldHaveSingleItem();
        type.GenericParameterAttributes.ShouldBe(GenericParameterAttributes.None); type.GetGenericParameterConstraints().ShouldBeEmpty();
        method.ReturnType.ShouldBe(type);
        var p = method.GetParameters(); NUnit.Framework.Assert.That(p.Select(x => x.Name), Is.EqualTo(new[] { "xml", "context" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        p.ShouldAllMatch(x => { x.IsOptional.ShouldBeFalse(); x.HasDefaultValue.ShouldBeFalse(); });
        p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax.ShouldBe("Xml");
        var n = new NullabilityInfoContext(); p.ShouldAllMatch(x => n.Create(x).ReadState.ShouldBe(NullabilityState.NotNull));
        n.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldBeNull();
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize<int>("<Int32/>".AsSpan(), (XmlSerializerContext)null!)).ParamName.ShouldBe("context");
    }

    [Test]
    public void Scalars_nullable_nil_collections_empty_and_default_use_context_route()
    {
        var context = new Context(_ => null);
        S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), context).ShouldBe(17);
        S.Deserialize<int?>("<Int32>17</Int32>".AsSpan(), context).ShouldBe(17);
        S.Deserialize<int?>("<Int32 xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>".AsSpan(), context).ShouldBeNull();
        S.Deserialize<int[]>("<Array><Item>11</Item><Item>17</Item></Array>".AsSpan(), context).ShouldBe(new[] { 11, 17 });
        char[] selected = "noise<Int32>17</Int32>tail".ToCharArray(), before = (char[])selected.Clone();
        S.Deserialize<int>(selected.AsSpan(5, 17), context).ShouldBe(17); selected.ShouldBe(before);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>(ReadOnlySpan<char>.Empty, context));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>(default(ReadOnlySpan<char>), context));
    }

    [Test]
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
            S.Deserialize<Model>(source, context)!.Value.ShouldBe(11);
            source.ShouldAllMatch(c => c.ShouldBe('x')); context.FactoryCalls.ShouldBe(1); context.Queries.ShouldBe(1);
        }
    }

    [Test]
    public void Supplied_options_are_used_without_factory_and_lazy_factory_fault_is_cached()
    {
        var options = new XmlSerializerOptions(); var supplied = new Context(_ => null, () => throw new Exception("bypassed"), options);
        S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), supplied).ShouldBe(17);
        supplied.Options.ShouldBeSameAs(options); options.IsReadOnly.ShouldBeTrue(); supplied.FactoryCalls.ShouldBe(0);
        var fault = new InvalidOperationException("factory"); int calls = 0;
        var failing = new Context(_ => null, () => { calls++; throw fault; });
        Exception first = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize<int>("<Int32/>".AsSpan(), failing));
        first.ShouldBeSameAs(fault); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize<int>("<Int32/>".AsSpan(), failing)).ShouldBeSameAs(first);
        calls.ShouldBe(1);
    }

    [Test]
    public void Converter_gets_actual_options_and_incomplete_consumption_is_rejected()
    {
        var options = new XmlSerializerOptions(); var converter = new IntConverter(); options.Converters.Add(converter);
        var context = new Context(_ => throw new Exception("converter must bypass metadata"), options: options);
        S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), context).ShouldBe(17);
        converter.Seen.ShouldBeSameAs(options); converter.Reads.ShouldBe(1); context.Queries.ShouldBe(0);
        var partial = new XmlSerializerOptions(); partial.Converters.Add(new IntConverter { Consume = false });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), new Context(_ => null, options: partial)));
    }

    [Test]
    public void Context_selected_metadata_has_no_fallback_and_keeps_resolver_exception_identity()
    {
        var missing = new Context(_ => null);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<Model>("<r/>".AsSpan(), missing)); missing.Queries.ShouldBe(1);
        var fault = new FormatException("resolver"); int calls = 0;
        var context = new Context(_ => { calls++; throw fault; });
        Exception first = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<Model>("<r/>".AsSpan(), context));
        first.ShouldBeSameAs(fault); ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<Model>("<r/>".AsSpan(), context)).ShouldBeSameAs(first);
        calls.ShouldBe(1);
    }

    [Test]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Compact_document_controls_keep_malformed_trailing_dtd_external_depth_and_utf16_limits()
    {
        var context = new Context(_ => null);
        foreach (string xml in new[] { "<String>", "<String/>tail", "<String/>" + new string(' ', 200_000) + "<" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(xml.AsSpan(), context));
        const string dtd = "<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(dtd.AsSpan(), context));
        S.Deserialize<string>(dtd.AsSpan(), new Context(_ => null, options: new XmlSerializerOptions { AllowDtd = true })).ShouldBe("ok");
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>("<!DOCTYPE String SYSTEM 'urn:no'><String/>".AsSpan(), new Context(_ => null, options: new XmlSerializerOptions { AllowDtd = true }))), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        const string unicode = "<String>😀é</String>";
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(unicode.AsSpan(), new Context(_ => null, options: new XmlSerializerOptions { MaxCharactersInDocument = unicode.Length - 1 }))), ParserErrorCode.DocumentLimit, "XML document character limit exceeded.");
        S.Deserialize<string>(unicode.AsSpan(), new Context(_ => null, options: new XmlSerializerOptions { MaxCharactersInDocument = unicode.Length })).ShouldBe("😀é");
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), []);
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>("<r><unknown><deeper/></unknown></r>".AsSpan(), new Context(_ => info, options: new XmlSerializerOptions { MaxDepth = 2 }))), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        S.Deserialize<Model>("<r><unknown><deeper/></unknown></r>".AsSpan(), new Context(_ => info, options: new XmlSerializerOptions { MaxDepth = 8 })).ShouldBeOfType<Model>();
    }

    [Test]
    public void Compiler_binds_typed_context_and_sibling_shapes_but_reports_only_untyped_ambiguities()
    {
        const string source = """
            using System; using System.IO; using CoreXml; using CoreXml.Serialization;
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
        var refs = CoreXml.TestSupport.RoslynTestReferences.Full;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp14));
        var compilation = CSharpCompilation.Create("GenericContextCharSpanBinding", [tree], refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var model = compilation.GetSemanticModel(tree); var calls = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
            .Where(call => call.Expression.ToString().StartsWith("XmlSerializer.Deserialize", StringComparison.Ordinal)).ToArray();
        var diagnostics = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        calls.Length.ShouldBe(12); diagnostics.Length.ShouldBe(3); diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CS0121"));
        for (int i = 0; i < 9; i++)
        {
            var symbol = model.GetSymbolInfo(calls[i]).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
            symbol.ReturnType.SpecialType.ShouldBe(SpecialType.System_Int32);
            symbol.Parameters[^1].Type.Name.ShouldBe(i is 0 or 3 or 5 or 7 ? nameof(XmlSerializerContext) : nameof(XmlSerializerOptions));
        }
        calls.Skip(9).ShouldAllMatch(call => model.GetSymbolInfo(call).Symbol.ShouldBeNull());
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
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new Exception("no writes");
    }
}
