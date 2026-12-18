using System.Text.Xml.Analyzers.Http;
using System.Text.Xml.CodeFixes.Http;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.Http;

public sealed class HttpXmlAnalyzerTests
{
    private static readonly MetadataReference[] s_httpRefs = [AnalyzerTestHarness.HttpXmlReference];

    [Fact]
    public async Task STX4001_PostAsyncStringContent_RewritesToPostAsXmlAsync()
    {
        const string source = """
            using System.Net.Http;
            using System.Text;
            using System.Threading;
            using System.Threading.Tasks;
            using System.Text.Xml;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Task<HttpResponseMessage> SendAsync(HttpClient client, Order order, CancellationToken ct)
                {
                    return client.PostAsync("/orders", new StringContent(XmlSerializer.Serialize(order), Encoding.UTF8, "application/xml"), ct);
                }
            }
            """;

        const string expected = """
            using System.Net.Http;
            using System.Text;
            using System.Threading;
            using System.Threading.Tasks;
            using System.Text.Xml;
            using System.Net.Http.Xml;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Task<HttpResponseMessage> SendAsync(HttpClient client, Order order, CancellationToken ct)
                {
                    return client.PostAsXmlAsync("/orders", order, cancellationToken: ct);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<HttpXmlAnalyzer, HttpXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4001", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_httpRefs);
    }

    [Fact]
    public async Task STX4002_ReadAsStringThenDeserialize_RewritesToReadFromXmlAsync()
    {
        const string source = """
            using System.Net.Http;
            using System.Threading;
            using System.Threading.Tasks;
            using System.Text.Xml;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task<Order?> ReadAsync(HttpContent content, CancellationToken ct)
                {
                    var xml = await content.ReadAsStringAsync(ct);
                    return XmlSerializer.Deserialize<Order>(xml);
                }
            }
            """;

        const string expected = """
            using System.Net.Http;
            using System.Threading;
            using System.Threading.Tasks;
            using System.Text.Xml;
            using System.Net.Http.Xml;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task<Order?> ReadAsync(HttpContent content, CancellationToken ct)
                {
                    return await content.ReadFromXmlAsync<Order>(cancellationToken: ct);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<HttpXmlAnalyzer, HttpXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4002", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_httpRefs);
    }

    [Fact]
    public async Task STX4003_GetFromXmlAsyncListEnumeratedInForEach_SuggestsAsyncEnumerable()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Net.Http;
            using System.Net.Http.Xml;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task ProcessAsync(HttpClient client)
                {
                    var orders = await client.GetFromXmlAsync<List<Order>>("/orders");
                    foreach (var order in orders!)
                    {
                        _ = order.Id;
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<HttpXmlAnalyzer>(
            source,
            [new ExpectedDiagnostic("STX4003", Severity: DiagnosticSeverity.Info, MessageContains: "GetFromXmlAsAsyncEnumerable<Order>")],
            additionalReferences: s_httpRefs);
    }

    [Fact]
    public async Task STX4004_XmlContentCreate_SwapsMediaTypeAndContextParameterOrder()
    {
        const string source = """
            using System.Net.Http.Headers;
            using System.Net.Http.Xml;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static XmlContent Create(Order order)
                {
                    return XmlContent.Create(order, new MediaTypeHeaderValue("application/xml"));
                }
            }
            """;

        const string expected = """
            using System.Net.Http.Headers;
            using System.Net.Http.Xml;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static XmlContent Create(Order order)
                {
                    return XmlContent.Create(order, AppXmlContext.Default, new MediaTypeHeaderValue("application/xml"));
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<HttpXmlAnalyzer, HttpXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4004", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_httpRefs,
            globalOptions: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["build_property.PublishAot"] = "true" });
    }

    [Fact]
    public async Task STX4005_UnregisteredHttpType_AddsXmlSerializableAttribute()
    {
        const string source = """
            using System.Net.Http;
            using System.Net.Http.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }
            public sealed class Invoice { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static Task<Invoice?> FetchAsync(HttpClient client) =>
                    client.GetFromXmlAsync<Invoice>("/invoices/1", AppXmlContext.Default);
            }
            """;

        const string expected = """
            using System.Net.Http;
            using System.Net.Http.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }
            public sealed class Invoice { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            [XmlSerializable(typeof(Invoice))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static Task<Invoice?> FetchAsync(HttpClient client) =>
                    client.GetFromXmlAsync<Invoice>("/invoices/1", AppXmlContext.Default);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<HttpXmlAnalyzer, HttpXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4005", Severity: DiagnosticSeverity.Warning, MessageContains: "Invoice")],
            additionalReferences: s_httpRefs);
    }

    [Fact]
    public async Task STX4006_UndisposedHttpResponseMessage_AddsUsingDeclaration()
    {
        const string source = """
            using System.Net.Http;
            using System.Net.Http.Xml;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task PostAsync(HttpClient client, Order order)
                {
                    var response = await client.PostAsXmlAsync("/orders", order);
                    response.EnsureSuccessStatusCode();
                }
            }
            """;

        const string expected = """
            using System.Net.Http;
            using System.Net.Http.Xml;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task PostAsync(HttpClient client, Order order)
                {
                    using var response = await client.PostAsXmlAsync("/orders", order);
                    response.EnsureSuccessStatusCode();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<HttpXmlAnalyzer, HttpXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4006", Severity: DiagnosticSeverity.Warning, MessageContains: "HttpResponseMessage")],
            additionalReferences: s_httpRefs);
    }

    [Fact]
    public async Task STX4007_MissingCancellationTokenForwarding_AppendsCancellationToken()
    {
        const string source = """
            using System.Net.Http;
            using System.Net.Http.Xml;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Task<Order?> FetchAsync(HttpClient client, CancellationToken ct)
                {
                    return client.GetFromXmlAsync<Order>("/orders/1");
                }
            }
            """;

        const string expected = """
            using System.Net.Http;
            using System.Net.Http.Xml;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Task<Order?> FetchAsync(HttpClient client, CancellationToken ct)
                {
                    return client.GetFromXmlAsync<Order>("/orders/1", cancellationToken: ct);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<HttpXmlAnalyzer, HttpXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4007", Severity: DiagnosticSeverity.Info, MessageContains: "ct")],
            additionalReferences: s_httpRefs);
    }

    [Fact]
    public async Task STX4008_ManualHttpBclXmlDeserialize_RewritesToReadFromXmlAsync()
    {
        const string source = """
            using System.Net.Http;
            using System.Threading.Tasks;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task<Order?> ReadAsync(HttpContent content)
                {
                    using var stream = await content.ReadAsStreamAsync();
                    return (Order?)new XmlSerializer(typeof(Order)).Deserialize(stream);
                }
            }
            """;

        const string expected = """
            using System.Net.Http;
            using System.Threading.Tasks;
            using System.Xml.Serialization;
            using System.Net.Http.Xml;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task<Order?> ReadAsync(HttpContent content)
                {
                    return await content.ReadFromXmlAsync<Order>();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<HttpXmlAnalyzer, HttpXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4008", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_httpRefs);
    }

    [Fact]
    public async Task STX4004_NullOptionsWithCancellationToken_And_STX4007_StaticLambda_AreCompileSafe()
    {
        const string source = """
            using System;
            using System.Net.Http;
            using System.Net.Http.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static Task<Order?> FetchAsync(HttpClient client, CancellationToken ct)
                {
                    Func<HttpClient, Task<Order?>> staticCall = static c => c.GetFromXmlAsync<Order>("/a", AppXmlContext.Default);
                    _ = staticCall;
                    return client.GetFromXmlAsync<Order>("/orders/1", options: null, ct);
                }
            }
            """;

        const string expected = """
            using System;
            using System.Net.Http;
            using System.Net.Http.Xml;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static Task<Order?> FetchAsync(HttpClient client, CancellationToken ct)
                {
                    Func<HttpClient, Task<Order?>> staticCall = static c => c.GetFromXmlAsync<Order>("/a", AppXmlContext.Default);
                    _ = staticCall;
                    return client.GetFromXmlAsync<Order>("/orders/1", AppXmlContext.Default, ct);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<HttpXmlAnalyzer, HttpXmlCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4004", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_httpRefs);
    }
}
