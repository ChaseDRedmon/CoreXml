using System.Text.Xml.Analyzers.AspNetCore;
using System.Text.Xml.CodeFixes.AspNetCore;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.AspNetCore;

public sealed class AspNetCoreXmlAnalyzerTests
{
    private static readonly MetadataReference[] s_aspNetRefs = [AnalyzerTestHarness.AspNetCoreXmlReference];

    [Fact]
    public async Task STX4020_WrappedSystemTextXmlOptions_UnwrapsToDirectContext()
    {
        const string source = """
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Xml.AspNetCore;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Startup
            {
                public static void Configure(IMvcBuilder mvc)
                {
                    mvc.AddSystemTextXmlFormatters(options: new SystemTextXmlOptions(AppXmlContext.Default));
                }
            }
            """;

        const string expected = """
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Xml.AspNetCore;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Startup
            {
                public static void Configure(IMvcBuilder mvc)
                {
                    mvc.AddSystemTextXmlFormatters(AppXmlContext.Default);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<AspNetCoreXmlAnalyzer, AspNetCoreXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4020", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_aspNetRefs);
    }

    [Fact]
    public async Task STX4021_DuplicateBclAndStxFormatters_RemovesLegacyCall()
    {
        const string source = """
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Xml.AspNetCore;

            public static class Startup
            {
                public static void Configure(IMvcBuilder mvc)
                {
                    mvc.AddXmlSerializerFormatters().AddSystemTextXmlFormatters();
                }
            }
            """;

        const string expected = """
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Xml.AspNetCore;

            public static class Startup
            {
                public static void Configure(IMvcBuilder mvc)
                {
                    mvc.AddSystemTextXmlFormatters();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<AspNetCoreXmlAnalyzer, AspNetCoreXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4021", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_aspNetRefs);
    }

    [Fact]
    public async Task STX4022_And_STX4023_MutatedAndIncompatibleOptions_ReportWarnings()
    {
        const string source = """
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Xml;
            using System.Text.Xml.AspNetCore;

            public static class Startup
            {
                public static void Configure(IMvcBuilder mvc)
                {
                    var opts = new XmlSerializerOptions { AllowDtd = true };
                    mvc.AddSystemTextXmlFormatters(new SystemTextXmlOptions(opts));
                    opts.AllowLatin1AndWindows1252 = true;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<AspNetCoreXmlAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX4023", Severity: DiagnosticSeverity.Warning, MessageContains: "AllowDtd"),
                new ExpectedDiagnostic("STX4022", Severity: DiagnosticSeverity.Warning, MessageContains: "opts"),
            ],
            additionalReferences: s_aspNetRefs);
    }

    [Fact]
    public async Task STX4024_And_STX4025_AllowSynchronousIO_And_InvalidProblemDetailsKeys_Report()
    {
        const string source = """
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Server.Kestrel.Core;

            public static class Startup
            {
                public static void Configure(KestrelServerOptions kestrel, ProblemDetails problem, HttpValidationProblemDetails validation)
                {
                    kestrel.AllowSynchronousIO = true;
                    problem.Extensions["title"] = "dup";
                    problem.Extensions["1bad"] = "invalid";
                    validation.Extensions.Add("errors", "shadow");
                    problem.Extensions["traceId"] = "ok";
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<AspNetCoreXmlAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX4024", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("STX4025", Severity: DiagnosticSeverity.Warning, MessageContains: "title"),
                new ExpectedDiagnostic("STX4025", Severity: DiagnosticSeverity.Warning, MessageContains: "1bad"),
                new ExpectedDiagnostic("STX4025", Severity: DiagnosticSeverity.Warning, MessageContains: "errors"),
            ],
            additionalReferences: s_aspNetRefs);
    }

    [Fact]
    public async Task STX4026_UnregisteredFromBodyModel_And_ReflectionRegistration_ReportAndFix()
    {
        const string source = """
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Xml.AspNetCore;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;

            public sealed class Order { public int Id { get; set; } }
            public sealed class Invoice { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Startup
            {
                public static void Configure(IMvcBuilder mvc)
                {
                    mvc.AddSystemTextXmlFormatters(AppXmlContext.Default);
                }
            }

            public sealed class InvoicesController
            {
                public void Post([FromBody] Invoice invoice) { }
            }
            """;

        const string expected = """
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Xml.AspNetCore;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;

            public sealed class Order { public int Id { get; set; } }
            public sealed class Invoice { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            [XmlSerializable(typeof(Invoice))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Startup
            {
                public static void Configure(IMvcBuilder mvc)
                {
                    mvc.AddSystemTextXmlFormatters(AppXmlContext.Default);
                }
            }

            public sealed class InvoicesController
            {
                public void Post([FromBody] Invoice invoice) { }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<AspNetCoreXmlAnalyzer, AspNetCoreXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4026", Severity: DiagnosticSeverity.Warning, MessageContains: "Invoice")],
            additionalReferences: s_aspNetRefs);
    }

    [Fact]
    public async Task STX4027_MigrateAddXmlSerializerFormatters_RewritesToAddSystemTextXmlFormatters()
    {
        const string source = """
            using Microsoft.Extensions.DependencyInjection;

            public static class Startup
            {
                public static void Configure(IMvcBuilder mvc)
                {
                    mvc.AddXmlSerializerFormatters();
                }
            }
            """;

        const string expected = """
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Xml.AspNetCore;

            public static class Startup
            {
                public static void Configure(IMvcBuilder mvc)
                {
                    mvc.AddSystemTextXmlFormatters();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<AspNetCoreXmlAnalyzer, AspNetCoreXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4027", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_aspNetRefs);
    }
}
