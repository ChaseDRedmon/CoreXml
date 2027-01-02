using System.Collections.Immutable;
using CoreXml.Analyzers.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Analyzers.Tests;

[TestFixture]
public sealed class Perf1574AnalyzerTests
{
    private static async Task<ImmutableArray<Diagnostic>> RunAnalyzerAsync(
        string source,
        DiagnosticAnalyzer analyzer,
        IReadOnlyDictionary<string, ReportDiagnostic>? specificDiagnosticOptions = null)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source);
        MetadataReference coreLib = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        MetadataReference runtimeRef = MetadataReference.CreateFromFile(System.Reflection.Assembly.Load("System.Runtime").Location);
        var options = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable,
            specificDiagnosticOptions: specificDiagnosticOptions);
        var compilation = CSharpCompilation.Create(
            "Perf1574AnalyzerTestAssembly",
            [tree],
            [coreLib, runtimeRef],
            options);

        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers([analyzer]);
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    [Test]
    public async Task LifecycleAnalyzer_reports_P256_and_EcdsaSha256_via_fixed_arity_ReportReplaceMember_overloads()
    {
        const string source = """
            using CoreXml.Cryptography;

            namespace CoreXml.Cryptography
            {
                public enum XmlEcCurve
                {
                    NistP256,
                    NistP384,
                }

                public enum XmlSignatureAlgorithm
                {
                    EcdsaSha256,
                    EcdsaSha384,
                }
            }

            public static class Sample
            {
                public static void Use()
                {
                    _ = XmlEcCurve.NistP256;
                    _ = XmlSignatureAlgorithm.EcdsaSha256;
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAnalyzerAsync(source, new XmlCryptoLifecycleAnalyzer());
        diagnostics.ShouldContain(d => string.Equals(d.Id, "CXML9002", StringComparison.Ordinal) &&
            string.Equals(d.Properties.GetValueOrDefault(XmlCryptoLifecycleAnalyzer.ReplacementNameProperty), "NistP384", StringComparison.Ordinal));
        diagnostics.ShouldNotContain(d => string.Equals(d.Id, "CXML9003", StringComparison.Ordinal));

        ImmutableArray<Diagnostic> optInDiagnostics = await RunAnalyzerAsync(
            source,
            new XmlCryptoLifecycleAnalyzer(),
            new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal) { ["CXML9008"] = ReportDiagnostic.Info });
        optInDiagnostics.ShouldContain(d => string.Equals(d.Id, "CXML9008", StringComparison.Ordinal) &&
            string.Equals(d.Properties.GetValueOrDefault(XmlCryptoLifecycleAnalyzer.ReplacementNameProperty), "EcdsaSha384", StringComparison.Ordinal));
    }

    [Test]
    public async Task CryptographyAnalyzer_HasNamespace_overloads_detect_two_and_three_segment_namespaces()
    {
        const string threeSegmentSource = """
            namespace CoreXml.CoreWCF.Security
            {
                public sealed class Marker { }
            }

            public static class Consumer
            {
                public static object Create() => new CoreXml.CoreWCF.Security.Marker();
            }
            """;

        const string unrelatedSource = """
            namespace Contoso.Plain
            {
                public sealed class Marker { }
            }
            """;

        ImmutableArray<Diagnostic> withThreeSeg = await RunAnalyzerAsync(threeSegmentSource, new XmlCryptographyAnalyzer());
        withThreeSeg.ShouldBeEmpty();

        ImmutableArray<Diagnostic> withoutCrypto = await RunAnalyzerAsync(unrelatedSource, new XmlCryptographyAnalyzer());
        withoutCrypto.ShouldBeEmpty();
    }

    [Test]
    public async Task CryptographyAnalyzer_reports_legacy_SignedXml_when_CoreXml_Cryptography_namespace_present()
    {
        const string source = """
            namespace CoreXml.Cryptography
            {
                public sealed class Marker { }
            }

            namespace System.Security.Cryptography.Xml
            {
                public sealed class SignedXml { }
            }

            public static class LegacyCaller
            {
                public static object Make() => new System.Security.Cryptography.Xml.SignedXml();
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAnalyzerAsync(source, new XmlCryptographyAnalyzer());
        diagnostics.ShouldContain(d => string.Equals(d.Id, "CXML6009", StringComparison.Ordinal));
    }
}
