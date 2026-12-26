using CoreXml.Analyzers.CoreWCF;
using CoreXml.CodeFixes.CoreWCF;
using Microsoft.CodeAnalysis;
using NUnit.Framework;

namespace CoreXml.Analyzers.Tests.CoreWCF;

public sealed class CoreWcfXmlAnalyzerTests
{
    private const string CoreWcfStubs = """
        namespace CoreWCF
        {
            public enum OperationFormatStyle { Document = 0, Rpc = 1 }
            public enum OperationFormatUse { Literal = 0, Encoded = 1 }
            public enum SecurityMode { None = 0, Transport = 1, Message = 2 }
            [System.AttributeUsage(System.AttributeTargets.Method)]
            public sealed class OperationContractAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Interface | System.AttributeTargets.Method)]
            public sealed class XmlSerializerFormatAttribute : System.Attribute
            {
                public OperationFormatStyle Style { get; set; }
                public OperationFormatUse Use { get; set; }
            }
            [System.AttributeUsage(System.AttributeTargets.Method, AllowMultiple = true)]
            public sealed class FaultContractAttribute : System.Attribute
            {
                public FaultContractAttribute(System.Type detailType) { }
            }
            [System.AttributeUsage(System.AttributeTargets.Class)]
            public sealed class MessageContractAttribute : System.Attribute { public bool IsWrapped { get; set; } = true; }
            [System.AttributeUsage(System.AttributeTargets.Property | System.AttributeTargets.Field)]
            public sealed class MessageBodyMemberAttribute : System.Attribute { }
        }
        namespace CoreWCF.Channels
        {
            public abstract class Message { }
            public sealed class MtomMessageEncodingBindingElement { }
            public sealed class MessageHeaders
            {
                public int FindHeader(string name, string ns) => -1;
            }
        }
        namespace CoreXml.CoreWCF
        {
            [System.AttributeUsage(System.AttributeTargets.Method)]
            public sealed class UseCoreXmlAttribute : System.Attribute
            {
                public UseCoreXmlAttribute() { }
                public UseCoreXmlAttribute(System.Type serializerContextType) { SerializerContextType = serializerContextType; }
                public System.Type? SerializerContextType { get; set; }
                public bool PreserveObjectReferences { get; set; }
                public bool FormatFaults { get; set; }
            }
            public sealed class CoreXmlMtomMessageEncodingBindingElement { }
        }
        namespace CoreXml.CoreWCF.Security
        {
            using Microsoft.AspNetCore.Builder;
            public enum WsTrustVersion { WsTrust13 = 0, WsTrust14 = 1 }
            public sealed class ValidatedSoapEnvelope : System.IDisposable { public void Dispose() { } }
            public sealed class XuaSamlValidationOptions
            {
                public System.Collections.Generic.IReadOnlyList<string> ProtectedPathPrefixes { get; init; } = [];
                public System.TimeSpan ClockSkew { get; init; }
                public object? ReplayCache { get; init; }
            }
            public sealed class WsTrustRequestSecurityToken
            {
                public WsTrustVersion Version { get; set; }
                public System.ReadOnlyMemory<byte> ActAsRawXmlUtf8 { get; set; }
            }
            public static class CoreXmlCoreWcfSecurityExtensions
            {
                public static IApplicationBuilder UseCoreXmlXuaSecurity(this IApplicationBuilder app, XuaSamlValidationOptions options) => app;
                public static IApplicationBuilder UseCoreXmlWsSecurity(this IApplicationBuilder app, object options) => app;
            }
        }
        namespace CoreWCF.Configuration
        {
            using Microsoft.AspNetCore.Builder;
            public static class ServiceModelApplicationBuilderExtensions
            {
                public static IApplicationBuilder UseServiceModel(this IApplicationBuilder app, System.Action<object> configure) => app;
            }
        }
        """;

    [Test]
    public async Task STX5001_STX5002_STX5003_ContractValidation_ReportsWarnings()
    {
        string source = """
            using CoreWCF;
            using CoreWCF.Channels;
            using CoreXml.CoreWCF;

            public sealed class NotAContext { }

            [MessageContract(IsWrapped = false)]
            public sealed class BadBareMessage
            {
                [MessageBodyMember] public int A { get; set; }
                [MessageBodyMember] public int B { get; set; }
            }

            public interface IBrokenService
            {
                [OperationContract]
                [XmlSerializerFormat(Style = OperationFormatStyle.Rpc)]
                [UseCoreXml(typeof(NotAContext))]
                void RpcOp(Message msg);

                [OperationContract]
                [UseCoreXml]
                void BareOp(BadBareMessage req);
            }
            """ + "\n" + CoreWcfStubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreWcfXmlAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML5001", Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("CXML5002", Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("CXML5003", Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("CXML5003", Severity: DiagnosticSeverity.Warning),
            ]);
    }

    [Test]
    public async Task STX5004_PreserveObjectReferencesWithXmlSerializerFormat_RemovesProperty()
    {
        string source = """
            using CoreWCF;
            using CoreXml.CoreWCF;

            public interface IOrderService
            {
                [OperationContract]
                [XmlSerializerFormat]
                [UseCoreXml(PreserveObjectReferences = true)]
                int Ping(int x);
            }
            """ + "\n" + CoreWcfStubs;

        string expected = """
            using CoreWCF;
            using CoreXml.CoreWCF;

            public interface IOrderService
            {
                [OperationContract]
                [XmlSerializerFormat]
                [UseCoreXml]
                int Ping(int x);
            }
            """ + "\n" + CoreWcfStubs;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreWcfXmlAnalyzer, CoreWcfCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML5004", Severity: DiagnosticSeverity.Warning)]);
    }

    [Test]
    public async Task STX5005_STX5006_STX5007_WsdlDriftContextAndMtomMigration_ReportAndFix()
    {
        string source = """
            using CoreWCF;
            using CoreWCF.Channels;
            using CoreXml.CoreWCF;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;

            [XmlRoot("order")]
            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public interface IOrderService
            {
                [OperationContract]
                [XmlSerializerFormat]
                [UseCoreXml]
                [FaultContract(typeof(string))]
                Order Echo(Order o);
            }

            public static class BindingFactory
            {
                public static object CreateMtom() => new MtomMessageEncodingBindingElement();
            }
            """ + "\n" + CoreWcfStubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreWcfXmlAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML5005", Severity: DiagnosticSeverity.Warning, MessageContains: "Order"),
                new ExpectedDiagnostic("CXML5006", Severity: DiagnosticSeverity.Info, MessageContains: "typeof(AppXmlContext)"),
                new ExpectedDiagnostic("CXML5006", Severity: DiagnosticSeverity.Info, MessageContains: "FormatFaults = true"),
                new ExpectedDiagnostic("CXML5007", Severity: DiagnosticSeverity.Info, MessageContains: "CoreXmlMtomMessageEncodingBindingElement"),
            ]);
    }

    [Test]
    public async Task STX5010_SecurityMiddlewareAfterUseServiceModel_ReordersBeforeUseServiceModel()
    {
        string source = """
            using CoreWCF.Configuration;
            using Microsoft.AspNetCore.Builder;
            using CoreXml.CoreWCF.Security;

            public static class Startup
            {
                public static void Configure(IApplicationBuilder app, object wsOpts)
                {
                    app.UseServiceModel(_ => { });
                    app.UseCoreXmlWsSecurity(wsOpts);
                }
            }
            """ + "\n" + CoreWcfStubs;

        string expected = """
            using CoreWCF.Configuration;
            using Microsoft.AspNetCore.Builder;
            using CoreXml.CoreWCF.Security;

            public static class Startup
            {
                public static void Configure(IApplicationBuilder app, object wsOpts)
                {
                    app.UseCoreXmlWsSecurity(wsOpts);
                    app.UseServiceModel(_ => { });
                }
            }
            """ + "\n" + CoreWcfStubs;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreWcfSecurityAnalyzer, CoreWcfCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML5010", Severity: DiagnosticSeverity.Warning)]);
    }

    [Test]
    public async Task STX5011_STX5012_STX5013_STX5016_SecurityDiagnosticsAndWsTrust14Fix()
    {
        string source = """
            using CoreWCF;
            using System;
            using CoreXml.CoreWCF.Security;

            public static class Demo
            {
                public static void Run(ReadOnlyMemory<byte> actAs)
                {
                    var env = new ValidatedSoapEnvelope();
                    _ = env;
                    var opts = new XuaSamlValidationOptions { ProtectedPathPrefixes = ["soap"], ClockSkew = TimeSpan.FromMinutes(30) };
                    _ = opts;
                    var rst = new WsTrustRequestSecurityToken { ActAsRawXmlUtf8 = actAs };
                    _ = rst;
                    _ = SecurityMode.Message;
                }
            }
            """ + "\n" + CoreWcfStubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreWcfSecurityAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML5011", Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("CXML5013", Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("CXML5012", Severity: DiagnosticSeverity.Warning, MessageContains: "ProtectedPathPrefixes"),
                new ExpectedDiagnostic("CXML5012", Severity: DiagnosticSeverity.Warning, MessageContains: "ClockSkew"),
                new ExpectedDiagnostic("CXML5012", Severity: DiagnosticSeverity.Warning, MessageContains: "WsTrust14"),
                new ExpectedDiagnostic("CXML5016", Severity: DiagnosticSeverity.Info),
            ]);
    }

    [Test]
    public async Task STX5010_FluentChainedUseSystemTextXmlWsSecurityAfterUseServiceModel_Reports()
    {
        string source = """
            using CoreWCF.Configuration;
            using Microsoft.AspNetCore.Builder;
            using CoreXml.CoreWCF.Security;

            public static class Startup
            {
                public static void Configure(IApplicationBuilder app, object wsOpts)
                {
                    app.UseServiceModel(_ => { }).UseCoreXmlWsSecurity(wsOpts);
                }
            }
            """ + "\n" + CoreWcfStubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreWcfSecurityAnalyzer>(
            source,
            [new ExpectedDiagnostic("CXML5010", Severity: DiagnosticSeverity.Warning)]);
    }

    [Test]
    public async Task STX5012_STX5014_SenderVouchesAndSignThenEncrypt_DetectViaOperationSymbols()
    {
        const string source = """
            namespace CoreXml.CoreWCF.Security
            {
                public enum SamlSubjectConfirmationMethods { HolderOfKey = 1, SenderVouches = 4 }
                public enum WsSecurityMessageProfile { SignedOnly = 0, SignThenEncrypt = 1 }
                public sealed class XuaSamlValidationOptions
                {
                    public SamlSubjectConfirmationMethods AllowedSubjectConfirmationMethods { get; init; }
                    public object? SenderVouchesAttestingEntityTrustPolicy { get; init; }
                    public object? ReplayCache { get; init; }
                }
                public sealed class WsSecuritySoapValidationOptions
                {
                    public WsSecurityMessageProfile Profile { get; init; }
                    public object? DecryptionKeyResolver { get; init; }
                    public object? ReplayCache { get; init; }
                }
                public static class Demo
                {
                    private static readonly object s_cache = new();
                    public static void Run(SamlSubjectConfirmationMethods extra)
                    {
                        var xua = new XuaSamlValidationOptions
                        {
                            AllowedSubjectConfirmationMethods = SamlSubjectConfirmationMethods.SenderVouches | extra,
                            ReplayCache = s_cache,
                        };
                        var ws = new WsSecuritySoapValidationOptions
                        {
                            Profile = WsSecurityMessageProfile.SignThenEncrypt,
                            ReplayCache = s_cache,
                        };
                        _ = xua;
                        _ = ws;
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreWcfSecurityAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML5014", Severity: DiagnosticSeverity.Warning, MessageContains: "SenderVouches"),
                new ExpectedDiagnostic("CXML5012", Severity: DiagnosticSeverity.Warning, MessageContains: "SignThenEncrypt"),
            ]);
    }

    [Test]
    public async Task STX5013_STX5014_ExplicitNullAndWeakenedBoolOptions_ReportWarnings()
    {
        const string source = """
            namespace CoreXml.CoreWCF.Security
            {
                public enum SamlSubjectConfirmationMethods { HolderOfKey = 1, SenderVouches = 4 }
                public sealed class XuaSamlValidationOptions
                {
                    public SamlSubjectConfirmationMethods AllowedSubjectConfirmationMethods { get; init; }
                    public object? SenderVouchesAttestingEntityTrustPolicy { get; init; }
                    public object? ReplayCache { get; init; }
                    public bool RequireMustUnderstand { get; init; } = true;
                }
                public sealed class WsSecuritySoapValidationOptions
                {
                    public object? ReplayCache { get; init; }
                    public bool RequireHttpContentTypeActionMatch { get; init; } = true;
                }
                public static class Demo
                {
                    private static readonly object s_cache = new();
                    public static void Run()
                    {
                        var xua = new XuaSamlValidationOptions
                        {
                            AllowedSubjectConfirmationMethods = SamlSubjectConfirmationMethods.SenderVouches,
                            SenderVouchesAttestingEntityTrustPolicy = null,
                            ReplayCache = null,
                            RequireMustUnderstand = false,
                        };
                        var ws = new WsSecuritySoapValidationOptions
                        {
                            ReplayCache = null,
                            RequireHttpContentTypeActionMatch = false,
                        };
                        var safe = new XuaSamlValidationOptions
                        {
                            AllowedSubjectConfirmationMethods = SamlSubjectConfirmationMethods.SenderVouches,
                            SenderVouchesAttestingEntityTrustPolicy = s_cache,
                            ReplayCache = s_cache,
                            RequireMustUnderstand = true,
                        };
                        _ = xua;
                        _ = ws;
                        _ = safe;
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreWcfSecurityAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML5013", Line: 21, Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("CXML5014", Line: 23, Severity: DiagnosticSeverity.Warning, MessageContains: "SenderVouches"),
                new ExpectedDiagnostic("CXML5014", Line: 26, Severity: DiagnosticSeverity.Warning, MessageContains: "RequireMustUnderstand"),
                new ExpectedDiagnostic("CXML5013", Line: 28, Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("CXML5014", Line: 31, Severity: DiagnosticSeverity.Warning, MessageContains: "RequireHttpContentTypeActionMatch"),
            ]);
    }
}
