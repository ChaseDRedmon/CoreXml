using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.Xml.Serialization;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class WarningConsumerBindingTests
{
    [Fact]
    public void Negative_consumer_binds_each_public_serializer_overload_and_genuine_reflection_acquisition()
    {
        using var input = typeof(WarningConsumerBindingTests).Assembly.GetManifestResourceStream("WarningConsumers.Negative.cs")!;
        using var reader = new StreamReader(input);
        var tree = CSharpSyntaxTree.ParseText(reader.ReadToEnd(), new CSharpParseOptions(LanguageVersion.CSharp14));
        var paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(XmlSerializerContext).Assembly.Location).Distinct(StringComparer.Ordinal);
        var compilation = CSharpCompilation.Create("WarningBindings", [tree],
            paths.Select(p => MetadataReference.CreateFromFile(p)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var model = compilation.GetSemanticModel(tree);
        var serializer = compilation.GetTypeByMetadataName("System.Text.Xml.XmlSerializer")!;
        var reflection = compilation.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.ReflectionXmlTypeInfoResolver")!;
        var root = tree.GetRoot();
        var declared = serializer.GetMembers().OfType<IMethodSymbol>()
            .Where(m => m.DeclaredAccessibility == Accessibility.Public && m.IsStatic && m.MethodKind == MethodKind.Ordinary)
            .Select(m => m.GetDocumentationCommentId()!).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var bound = root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select(n => model.GetSymbolInfo(n).Symbol).OfType<IMethodSymbol>()
            .Where(m => SymbolEqualityComparer.Default.Equals(m.ContainingType, serializer))
            .Select(m => m.OriginalDefinition.GetDocumentationCommentId()!).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Assert.Equal(42, declared.Length);
        Assert.Equal(declared, bound); // Exact equality also rejects duplicate/omitted overloads.
        Assert.Equal(42, bound.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(3, root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .Select(n => model.GetSymbolInfo(n).Symbol).OfType<IMethodSymbol>()
            .Count(m => m.MethodKind == MethodKind.Constructor && SymbolEqualityComparer.Default.Equals(m.ContainingType, reflection)));
        Assert.Equal(3, root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Select(n => model.GetSymbolInfo(n).Symbol).OfType<IPropertySymbol>()
            .Count(p => p.Name == "Instance" && SymbolEqualityComparer.Default.Equals(p.ContainingType, reflection)));
    }
}
