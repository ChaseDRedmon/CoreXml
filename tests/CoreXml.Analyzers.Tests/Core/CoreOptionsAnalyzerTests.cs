using CoreXml.Analyzers.Core;
using CoreXml.CodeFixes.Core;
using Microsoft.CodeAnalysis;
using NUnit.Framework;

namespace CoreXml.Analyzers.Tests.Core;

public sealed class CoreOptionsAnalyzerTests
{
    [Test]
    public async Task STX1001_DetectsAndFixesConflictingOptions()
    {
        const string Source = """
            using CoreXml;
            using CoreXml.Serialization;

            public static class Demo
            {
                public static XmlSerializerOptions Create() => new XmlSerializerOptions
                {
                    IgnoreNullValues = true,
                    DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault
                };
            }
            """;

        const string Fixed = """
            using CoreXml;
            using CoreXml.Serialization;

            public static class Demo
            {
                public static XmlSerializerOptions Create() => new XmlSerializerOptions
                {
                    DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault
                };
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.InvalidXmlOptions, Line: 8, Column: 9, Severity: DiagnosticSeverity.Warning, MessageContains: "IgnoreNullValues"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreOptionsAnalyzer, CoreOptionsCodeFixProvider>(Source, Fixed, expected);
    }

    [Test]
    public async Task STX1001_DetectsXml11FourthEditionAndOutOfRangeLiterals()
    {
        const string Source = """
            using CoreXml;
            using CoreXml.Serialization;

            public static class Demo
            {
                public static XmlSerializerOptions Create() => new XmlSerializerOptions
                {
                    XmlVersion = XmlVersion.Xml11,
                    XmlEdition = Xml10Edition.Fourth,
                    MaxDepth = 0,
                    IndentSize = 200,
                    IndentCharacter = 'x',
                    NewLine = "\r",
                    DefaultIgnoreCondition = XmlIgnoreCondition.Always,
                    MaxCharactersInDocument = 0,
                    MaxCharactersFromEntities = -1
                };
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.InvalidXmlOptions, Line: 9, Column: 9, MessageContains: "XmlVersion.Xml11"),
            new(DiagnosticIds.InvalidXmlOptions, Line: 10, Column: 9, MessageContains: "MaxDepth"),
            new(DiagnosticIds.InvalidXmlOptions, Line: 11, Column: 9, MessageContains: "IndentSize"),
            new(DiagnosticIds.InvalidXmlOptions, Line: 12, Column: 9, MessageContains: "IndentCharacter"),
            new(DiagnosticIds.InvalidXmlOptions, Line: 13, Column: 9, MessageContains: "NewLine"),
            new(DiagnosticIds.InvalidXmlOptions, Line: 14, Column: 9, MessageContains: "DefaultIgnoreCondition"),
            new(DiagnosticIds.InvalidXmlOptions, Line: 15, Column: 9, MessageContains: "MaxCharactersInDocument"),
            new(DiagnosticIds.InvalidXmlOptions, Line: 16, Column: 9, MessageContains: "MaxCharactersFromEntities"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(Source, expected);
    }

    [Test]
    public async Task STX1001_NoDiagnosticForValidOptions()
    {
        const string Source = """
            using CoreXml;
            using CoreXml.Serialization;

            public static class Demo
            {
                public static XmlSerializerOptions Create() => new XmlSerializerOptions
                {
                    DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
                    ReferenceHandler = XmlReferenceHandler.IgnoreCycles,
                    MaxDepth = 64,
                    IndentSize = 2,
                    IndentCharacter = ' ',
                    NewLine = "\n"
                };
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(Source, []);
    }

    [Test]
    public async Task STX1002_DetectsMutatingDefaultAndPostFreezeLocal()
    {
        const string Source = """
            using CoreXml;

            public static class Demo
            {
                public static void MutateDefault()
                {
                    XmlSerializerOptions.Default.WriteIndented = true;
                }

                public static void MutateAfterUse()
                {
                    var opts = new XmlSerializerOptions();
                    _ = XmlSerializer.Serialize("hi", opts);
                    opts.WriteIndented = true;
                }

                public static void SafeMutationBeforeFreeze()
                {
                    var opts = new XmlSerializerOptions();
                    opts.WriteIndented = true;
                    opts.MakeReadOnly();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.MutatingFrozenOptions, Line: 7, Column: 9),
            new(DiagnosticIds.MutatingFrozenOptions, Line: 14, Column: 9),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(Source, expected);
    }

    [Test]
    public async Task STX1003_DetectsAsyncDeserializeWithAllowDtdOrConverters()
    {
        const string Source = """
            using System.IO;
            using CoreXml;
            using CoreXml.Serialization;
            using System.Threading.Tasks;

            public static class Demo
            {
                public static async Task RunAsync(Stream s)
                {
                    var dtdOpts = new XmlSerializerOptions { AllowDtd = true };
                    _ = await XmlSerializer.DeserializeAsync<string>(s, dtdOpts);

                    var convOpts = new XmlSerializerOptions();
                    convOpts.Converters.Add(XmlSerializableConverterFactory.CreateAotSafe());
                    _ = await XmlSerializer.DeserializeAsync<string>(s, convOpts);

                    _ = await XmlSerializer.DeserializeAsync<string>(s, new XmlSerializerOptions
                    {
                        Converters = { XmlSerializableConverterFactory.CreateAotSafe() }
                    });
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 10, Column: 50),
            new(DiagnosticIds.IncompatibleAsyncDeserializeOptions, Line: 11, Column: 19, MessageContains: "AllowDtd"),
            new(DiagnosticIds.IncompatibleAsyncDeserializeOptions, Line: 15, Column: 19, MessageContains: "Converters"),
            new(DiagnosticIds.IncompatibleAsyncDeserializeOptions, Line: 17, Column: 19, MessageContains: "Converters"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(Source, expected);
    }

    [Test]
    public async Task STX1004_DetectsDeadExternalDtdResolverAndMissingIncludeBaseUri()
    {
        const string Source = """
            using CoreXml;
            using CoreXml.XInclude;

            public static class Demo
            {
                public static XmlSerializerOptions BadDtd(IXmlExternalResourceResolver resolver) =>
                    new XmlSerializerOptions { ExternalDtdResolver = resolver };

                public static XmlIncludeOptions BadInclude(IXmlIncludeResolver resolver) =>
                    new XmlIncludeOptions { Resolver = resolver };

                public static XmlIncludeOptions GoodInclude(IXmlIncludeResolver resolver) =>
                    new XmlIncludeOptions { Resolver = resolver, BaseUri = "https://example.invalid/doc.xml" };
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 7, Column: 36, MessageContains: "ExternalDtdResolver"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 10, Column: 33, MessageContains: "BaseUri"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(Source, expected);
    }

    [Test]
    public async Task STX1012_DetectsAndFixesNonAotConverterFactoryInAotProject()
    {
        const string Source = """
            using CoreXml.Serialization;

            public static class Demo
            {
                public static XmlSerializableConverterFactory Create() => new XmlSerializableConverterFactory();
            }
            """;

        const string Fixed = """
            using CoreXml.Serialization;

            public static class Demo
            {
                public static XmlSerializableConverterFactory Create() => XmlSerializableConverterFactory.CreateAotSafe();
            }
            """;

        var aotOptions = new Dictionary<string, string>(StringComparer.Ordinal) { ["build_property.PublishAot"] = "true" };
        ExpectedDiagnostic[] expected = [new(DiagnosticIds.NonAotXmlSerializableConverterFactory, Line: 5, Column: 63)];

        // Silent when not AOT/trimmed
        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(Source, []);
        // Warns and fixes under PublishAot=true
        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreOptionsAnalyzer, CoreOptionsCodeFixProvider>(
            Source, Fixed, expected, globalOptions: aotOptions);
    }

    [Test]
    public async Task STX1001_Utf8XmlReaderOptions_VersionEditionConflict_AndLastEntryTrivia()
    {
        const string Source = """
            using CoreXml;

            public static class Demo
            {
                public static Utf8XmlReaderOptions Create() => new Utf8XmlReaderOptions
                {
                    Version = XmlVersion.Xml11,
                    Edition = Xml10Edition.Fourth
                };
            }
            """;

        const string Fixed = """
            using CoreXml;

            public static class Demo
            {
                public static Utf8XmlReaderOptions Create() => new Utf8XmlReaderOptions
                {
                    Version = XmlVersion.Xml11
                };
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.InvalidXmlOptions, Line: 8, Column: 9, MessageContains: "XmlVersion.Xml11"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreOptionsAnalyzer, CoreOptionsCodeFixProvider>(Source, Fixed, expected);
    }

    [Test]
    public async Task STX1002_HandlesBranchesAndReassignmentAccurately()
    {
        const string Source = """
            using CoreXml;

            public static class Demo
            {
                public static void BranchTests(bool flag)
                {
                    var opts = new XmlSerializerOptions();
                    if (flag)
                    {
                        _ = XmlSerializer.Serialize("a", opts);
                    }
                    else
                    {
                        opts.WriteIndented = true;
                    }

                    var opts2 = new XmlSerializerOptions();
                    opts2.MakeReadOnly();
                    if (flag)
                    {
                        opts2.WriteIndented = true;
                    }

                    var opts3 = new XmlSerializerOptions();
                    opts3.MakeReadOnly();
                    opts3 = new XmlSerializerOptions();
                    opts3.WriteIndented = true;
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.MutatingFrozenOptions, Line: 21, Column: 13, MessageContains: "opts2"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(Source, expected);
    }

    [Test]
    public async Task STX1004_DetectsStandaloneResolversAndAllowDtdWithExternalDtdResolver()
    {
        const string Source = """
            using CoreXml;

            public static class Demo
            {
                public static void Configure(IXmlExternalResourceResolver dtdResolver)
                {
                    var both = new XmlSerializerOptions { AllowDtd = true, ExternalDtdResolver = dtdResolver };
                    var opts = new XmlSerializerOptions();
                    opts.ExternalDtdResolver = dtdResolver;
                    opts.ExternalDtdResolver = null;
                    _ = both;
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 7, Column: 47, MessageContains: "AllowDtd"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 7, Column: 64, MessageContains: "ExternalDtdLimits"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 9, Column: 9, MessageContains: "ExternalDtdLimits"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(Source, expected);
    }

    [Test]
    public async Task STX1004_DetectsWeakenedXmlPathConfinementOptions_AndAllowsDisabled()
    {
        const string Source = """
            using CoreXml;

            public static class Demo
            {
                public static (XmlPathConfinementOptions, XmlPathConfinementOptions, XmlPathConfinementOptions) Create()
                {
                    var a = new XmlPathConfinementOptions
                    {
                        AllowDescendantSymlinks = true,
                        AllowAbsolutePathsWithinRoot = true,
                        AllowParentTraversalWithinRoot = true
                    };
                    var b = a with { AllowDescendantSymlinks = true };
                    var safe = new XmlPathConfinementOptions
                    {
                        AllowDescendantSymlinks = false,
                        AllowAbsolutePathsWithinRoot = false,
                        AllowParentTraversalWithinRoot = false
                    };
                    return (a, b, safe);
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 9, MessageContains: "AllowDescendantSymlinks"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 10, MessageContains: "AllowAbsolutePathsWithinRoot"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 11, MessageContains: "AllowParentTraversalWithinRoot"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 13, MessageContains: "AllowDescendantSymlinks"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(Source, expected);
    }

    [Test]
    public async Task STX1004_DetectsUncheckedPathConfinementAndVirtualPathResults_AndAllowsGuardedReads()
    {
        const string Source = """
            using CoreXml;

            public static class Demo
            {
                public static string? BadLocal(string root, string rel)
                {
                    XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(root, rel);
                    return res.CanonicalPath;
                }

                public static string? BadDirect(string root, string rel) =>
                    XmlPathConfinement.ResolvePath(root, rel).CanonicalPath;

                public static string? BadVirtual(string rel)
                {
                    XmlVirtualPathResult res = XmlVirtualPath.Normalize(rel);
                    return res.NormalizedPath;
                }

                public static string? BadAfterReassign(string root, string rel)
                {
                    XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(root, rel);
                    if (!res.IsValid) return null;
                    res = XmlPathConfinement.ResolvePath(root, rel);
                    return res.CanonicalPath;
                }

                public static string? GoodIsValid(string root, string rel)
                {
                    XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(root, rel);
                    return res.IsValid ? res.CanonicalPath : null;
                }

                public static string? GoodStatus(string rel)
                {
                    XmlVirtualPathResult res = XmlVirtualPath.Normalize(rel);
                    if (res.Status != XmlVirtualPathStatus.Ok) return null;
                    return res.NormalizedPath;
                }

                public static string? GoodPattern(string root, string rel)
                {
                    XmlPathConfinementResult res = XmlPathConfinement.ResolvePath(root, rel);
                    if (res is { IsValid: true, CanonicalPath: { } path }) return path;
                    return null;
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 8, MessageContains: "CanonicalPath"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 12, MessageContains: "CanonicalPath"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 17, MessageContains: "NormalizedPath"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 25, MessageContains: "CanonicalPath"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(Source, expected);
    }

    [Test]
    public async Task CXML1004_DetectsDisabledMultipartRejectDuplicateHeaders_AndAllowsEnabledOrDynamic()
    {
        const string Source = """
            using CoreXml.Mtom;

            public sealed class Holder
            {
                public XmlMultipartReaderOptions Multipart { get; } = new();
            }

            public static class Demo
            {
                public static void Configure(bool dynamicFlag)
                {
                    var badInit = new XmlMultipartReaderOptions { RejectDuplicateHeaders = false };
                    var badDefault = new XmlMultipartReaderOptions { RejectDuplicateHeaders = default };
                    var badNested = new Holder { Multipart = { RejectDuplicateHeaders = false } };
                    var badStandalone = new XmlMultipartReaderOptions();
                    badStandalone.RejectDuplicateHeaders = false;

                    var goodDefault = new XmlMultipartReaderOptions();
                    var goodTrue = new XmlMultipartReaderOptions { RejectDuplicateHeaders = true };
                    var goodDynamic = new XmlMultipartReaderOptions { RejectDuplicateHeaders = dynamicFlag };
                    _ = (badInit, badDefault, badNested, goodDefault, goodTrue, goodDynamic);
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 12, MessageContains: "RejectDuplicateHeaders"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 13, MessageContains: "RejectDuplicateHeaders"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 14, MessageContains: "RejectDuplicateHeaders"),
            new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 16, MessageContains: "RejectDuplicateHeaders"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(Source, expected);
    }
}
