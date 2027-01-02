using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using CoreXml.Catalogs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Wsdl.Tests;

public sealed class WsdlTests
{
    private const string CatalogXml = """
        <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
          <uri name="http://example.invalid/wsdl/messages.wsdl" uri="wsdl/messages.wsdl"/>
          <uri name="http://example.invalid/xsd/order.xsd" uri="xsd/order.xsd"/>
          <uri name="http://example.invalid/wsdl20/common.wsdl" uri="wsdl20/common.wsdl"/>
        </catalog>
        """;

    private const string OrderXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:contoso:orders"
                   xmlns:ord="urn:contoso:orders"
                   elementFormDefault="qualified">
          <xs:simpleType name="OrderStatus">
            <xs:restriction base="xs:string">
              <xs:enumeration value="Pending"/>
              <xs:enumeration value="Approved"/>
              <xs:enumeration value="class"/>
            </xs:restriction>
          </xs:simpleType>
          <xs:complexType name="OrderRequest">
            <xs:sequence>
              <xs:element name="order-id" type="xs:string"/>
              <xs:element name="amount" type="xs:decimal"/>
              <xs:element name="status" type="ord:OrderStatus"/>
              <xs:element name="note" type="xs:string" minOccurs="0"/>
              <xs:element name="tags" type="xs:string" minOccurs="0" maxOccurs="unbounded"/>
            </xs:sequence>
            <xs:attribute name="version" type="xs:int" use="required"/>
          </xs:complexType>
          <xs:complexType name="OrderResponse">
            <xs:sequence>
              <xs:element name="confirmation-code" type="xs:string"/>
              <xs:element name="accepted" type="xs:boolean"/>
            </xs:sequence>
          </xs:complexType>
          <xs:element name="SubmitOrder" type="ord:OrderRequest"/>
          <xs:element name="SubmitOrderResponse" type="ord:OrderResponse"/>
        </xs:schema>
        """;

    private const string MessagesWsdl11 = """
        <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                          xmlns:ord="urn:contoso:orders"
                          xmlns:xs="http://www.w3.org/2001/XMLSchema"
                          targetNamespace="urn:contoso:orders:service">
          <wsdl:types>
            <xs:schema targetNamespace="urn:contoso:orders:wrapper">
              <xs:import namespace="urn:contoso:orders" schemaLocation="http://example.invalid/xsd/order.xsd"/>
            </xs:schema>
          </wsdl:types>
          <wsdl:message name="SubmitOrderInput">
            <wsdl:part name="parameters" element="ord:SubmitOrder"/>
          </wsdl:message>
          <wsdl:message name="SubmitOrderOutput">
            <wsdl:part name="parameters" element="ord:SubmitOrderResponse"/>
          </wsdl:message>
        </wsdl:definitions>
        """;

    private const string RootWsdl11 = """
        <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                          xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/"
                          xmlns:tns="urn:contoso:orders:service"
                          name="OrderService"
                          targetNamespace="urn:contoso:orders:service">
          <wsdl:import namespace="urn:contoso:orders:service" location="http://example.invalid/wsdl/messages.wsdl"/>
          <wsdl:portType name="OrderPortType">
            <wsdl:operation name="SubmitOrder">
              <wsdl:input message="tns:SubmitOrderInput"/>
              <wsdl:output message="tns:SubmitOrderOutput"/>
            </wsdl:operation>
          </wsdl:portType>
          <wsdl:binding name="OrderSoapBinding" type="tns:OrderPortType">
            <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
            <wsdl:operation name="SubmitOrder">
              <soap:operation soapAction="urn:contoso:orders/SubmitOrder"/>
              <wsdl:input><soap:body use="literal"/></wsdl:input>
              <wsdl:output><soap:body use="literal"/></wsdl:output>
            </wsdl:operation>
          </wsdl:binding>
          <wsdl:service name="OrderService">
            <wsdl:port name="OrderPort" binding="tns:OrderSoapBinding">
              <soap:address location="https://orders.example.invalid/soap"/>
            </wsdl:port>
          </wsdl:service>
        </wsdl:definitions>
        """;

    private static CatalogRestrictedResolver CreateVirtualResolver(Dictionary<string, byte[]>? extra = null)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["wsdl/messages.wsdl"] = Encoding.UTF8.GetBytes(MessagesWsdl11),
            ["xsd/order.xsd"] = Encoding.UTF8.GetBytes(OrderXsd),
        };
        if (extra is not null)
        {
            foreach (KeyValuePair<string, byte[]> kvp in extra)
                files[kvp.Key] = kvp.Value;
        }

        XmlCatalog catalog = XmlCatalog.Parse(CatalogXml);
        return new CatalogRestrictedResolver(catalog, key => files.TryGetValue(key, out byte[]? b) ? (ReadOnlyMemory<byte>?)b : null);
    }

    [Test]
    public void Wsdl11_offline_catalog_parses_compiles_xsd_and_emits_compilable_csharp()
    {
        CatalogRestrictedResolver resolver = CreateVirtualResolver();
        Wsdl11Document doc = Wsdl11Document.Parse(RootWsdl11, new WsdlParseOptions { Resolver = resolver });

        doc.Name.ShouldBe("OrderService");
        doc.TargetNamespace.ShouldBe("urn:contoso:orders:service");
        doc.PortTypes.ShouldHaveSingleItem();
        doc.Bindings.ShouldHaveSingleItem();
        doc.Bindings[0].Style.ShouldBe(WsdlBindingStyle.Document);
        doc.Bindings[0].SoapVersion.ShouldBe(WsdlSoapVersion.Soap11);
        doc.CompiledSchema.ShouldNotBeNull();

        WsdlGeneratedSource generated = WsdlCodeGenerator.Generate(doc, new WsdlCodeGenerationOptions { Namespace = "Contoso.Orders.Client" });
        generated.SourceCode.ShouldContain("XmlSerializerContext",Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldContain("public partial class OrderRequest",Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldContain("ClassValue",Shouldly.Case.Sensitive); // sanitized keyword enum member
        generated.SourceCode.ShouldContain("SubmitOrderAsync",Shouldly.Case.Sensitive);

        AssertCompilesWithoutWarnings(generated);
    }

    [Test]
    public void Wsdl11_rejects_rpc_encoded_and_rpc_literal_and_missing_resolver_and_dtd()
    {
        const string rpcEncoded = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                              xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/"
                              xmlns:tns="urn:rpc"
                              targetNamespace="urn:rpc">
              <wsdl:portType name="P"><wsdl:operation name="Op"/></wsdl:portType>
              <wsdl:binding name="B" type="tns:P">
                <soap:binding style="rpc" transport="http://schemas.xmlsoap.org/soap/http"/>
                <wsdl:operation name="Op">
                  <soap:operation soapAction="urn:rpc/Op"/>
                  <wsdl:input><soap:body use="encoded" encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"/></wsdl:input>
                  <wsdl:output><soap:body use="encoded"/></wsdl:output>
                </wsdl:operation>
              </wsdl:binding>
            </wsdl:definitions>
            """;

        WsdlException encEx = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(rpcEncoded));
        encEx.FailureKind.ShouldBe(WsdlFailureKind.RpcEncodedProhibited);

        const string docEncoded = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                              xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/"
                              xmlns:tns="urn:rpc"
                              targetNamespace="urn:rpc">
              <wsdl:portType name="P"><wsdl:operation name="Op"/></wsdl:portType>
              <wsdl:binding name="B" type="tns:P">
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <wsdl:operation name="Op">
                  <wsdl:input><soap:body use="encoded"/></wsdl:input>
                </wsdl:operation>
              </wsdl:binding>
            </wsdl:definitions>
            """;
        WsdlException docEncEx = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(docEncoded));
        docEncEx.FailureKind.ShouldBe(WsdlFailureKind.RpcEncodedProhibited);

        // No resolver -> external import refused fail-closed
        WsdlException extEx = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(RootWsdl11));
        extEx.FailureKind.ShouldBe(WsdlFailureKind.ExternalResolutionFailed);

        // DTD refused
        WsdlException dtdEx = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(            () => Wsdl11Document.Parse("<!DOCTYPE defs [<!ENTITY x 'boom'>]><wsdl:definitions xmlns:wsdl=\"http://schemas.xmlsoap.org/wsdl/\"/>"));
        dtdEx.FailureKind.ShouldBe(WsdlFailureKind.DtdProhibited);
    }

    [Test]
    public void Wsdl11_detects_cyclic_imports()
    {
        const string cycleWsdl = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" targetNamespace="urn:cycle">
              <wsdl:import namespace="urn:cycle" location="http://example.invalid/wsdl/messages.wsdl"/>
            </wsdl:definitions>
            """;

        CatalogRestrictedResolver resolver = CreateVirtualResolver(new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["wsdl/messages.wsdl"] = Encoding.UTF8.GetBytes(cycleWsdl),
        });

        WsdlException ex = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(            () => Wsdl11Document.Parse(cycleWsdl, new WsdlParseOptions { Resolver = resolver }, "http://example.invalid/wsdl/messages.wsdl"));
        ex.FailureKind.ShouldBe(WsdlFailureKind.CyclicImport);
    }

    [Test]
    public void Wsdl20_parses_document_literal_and_rejects_rpc_style_and_emits_compilable_csharp()
    {
        const string wsdl20 = """
            <wsdl:description xmlns:wsdl="http://www.w3.org/ns/wsdl"
                              xmlns:wsoap="http://www.w3.org/ns/wsdl/soap"
                              xmlns:xs="http://www.w3.org/2001/XMLSchema"
                              xmlns:tns="urn:contoso:v2"
                              targetNamespace="urn:contoso:v2">
              <wsdl:types>
                <xs:schema targetNamespace="urn:contoso:v2" elementFormDefault="qualified">
                  <xs:element name="Ping">
                    <xs:complexType>
                      <xs:sequence>
                        <xs:element name="payload" type="xs:string"/>
                      </xs:sequence>
                    </xs:complexType>
                  </xs:element>
                  <xs:element name="Pong">
                    <xs:complexType>
                      <xs:sequence>
                        <xs:element name="echo" type="xs:string"/>
                      </xs:sequence>
                    </xs:complexType>
                  </xs:element>
                </xs:schema>
              </wsdl:types>
              <wsdl:interface name="EchoInterface">
                <wsdl:operation name="Echo" pattern="http://www.w3.org/ns/wsdl/in-out">
                  <wsdl:input element="tns:Ping"/>
                  <wsdl:output element="tns:Pong"/>
                </wsdl:operation>
              </wsdl:interface>
              <wsdl:binding name="EchoSoap" interface="tns:EchoInterface" type="http://www.w3.org/ns/wsdl/soap" wsoap:version="1.2">
                <wsdl:operation ref="tns:Echo" wsoap:action="urn:contoso:v2/Echo"/>
              </wsdl:binding>
              <wsdl:service name="EchoService" interface="tns:EchoInterface">
                <wsdl:endpoint name="EchoEndpoint" binding="tns:EchoSoap" address="https://echo.example.invalid/v2"/>
              </wsdl:service>
            </wsdl:description>
            """;

        Wsdl20Document doc = Wsdl20Document.Parse(wsdl20);
        doc.Interfaces.ShouldHaveSingleItem();
        doc.Bindings[0].SoapVersion.ShouldBe(WsdlSoapVersion.Soap12);
        WsdlGeneratedSource generated = WsdlCodeGenerator.Generate(doc);
        AssertCompilesWithoutWarnings(generated);

        const string rpcWsdl20 = """
            <wsdl:description xmlns:wsdl="http://www.w3.org/ns/wsdl" targetNamespace="urn:rpc20">
              <wsdl:interface name="I">
                <wsdl:operation name="Op" style="http://www.w3.org/ns/wsdl/style/rpc"/>
              </wsdl:interface>
            </wsdl:description>
            """;
        WsdlException ex = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl20Document.Parse(rpcWsdl20));
        ex.FailureKind.ShouldBe(WsdlFailureKind.UnsupportedBindingStyle);
    }

    [Test]
    public void Identifier_sanitizer_blocks_code_injection_and_handles_collisions()
    {
        WsdlIdentifierSanitizer.SanitizePascalCase("class").ShouldBe("ClassValue");
        WsdlIdentifierSanitizer.SanitizePascalCase("123-name").ShouldBe("_123Name");
        WsdlIdentifierSanitizer.SanitizePascalCase("evil\"); System.Diagnostics.Process.Start(\"calc\"); //").ShouldBe("EvilSystemDiagnosticsProcessStartCalc");
        WsdlIdentifierSanitizer.EscapeStringLiteral("a\"b\nc\u202E").ShouldBe("\"a\\\"b\\nc\\u202E\"");

        var used = new HashSet<string>(StringComparer.Ordinal);
        WsdlIdentifierSanitizer.MakeUnique("Item", used).ShouldBe("Item");
        WsdlIdentifierSanitizer.MakeUnique("Item", used).ShouldBe("Item_2");
        WsdlIdentifierSanitizer.MakeUnique("Order", used, enclosingTypeName: "Order").ShouldBe("OrderMember");

        // Verify adversarial WSDL with injection payloads still emits clean, warning-free C#
        const string hostileWsdl = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                              xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/"
                              xmlns:xs="http://www.w3.org/2001/XMLSchema"
                              xmlns:tns="urn:hostile"
                              name="class; } System.Environment.Exit(1); //&quot;"
                              targetNamespace="urn:hostile">
              <wsdl:types>
                <xs:schema targetNamespace="urn:hostile">
                  <xs:element name="void">
                    <xs:complexType>
                      <xs:sequence>
                        <xs:element name="namespace" type="xs:string"/>
                        <xs:element name="123-item" type="xs:string"/>
                        <xs:element name="123.item" type="xs:string"/>
                      </xs:sequence>
                    </xs:complexType>
                  </xs:element>
                </xs:schema>
              </wsdl:types>
              <wsdl:message name="Req"><wsdl:part name="p" element="tns:void"/></wsdl:message>
              <wsdl:message name="Resp"><wsdl:part name="p" element="tns:void"/></wsdl:message>
              <wsdl:portType name="PT">
                <wsdl:operation name="return &quot;); //">
                  <wsdl:input message="tns:Req"/>
                  <wsdl:output message="tns:Resp"/>
                </wsdl:operation>
              </wsdl:portType>
              <wsdl:binding name="B" type="tns:PT">
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <wsdl:operation name="return &quot;); //">
                  <soap:operation soapAction="urn:evil); /* */"/>
                  <wsdl:input><soap:body use="literal"/></wsdl:input>
                  <wsdl:output><soap:body use="literal"/></wsdl:output>
                </wsdl:operation>
              </wsdl:binding>
            </wsdl:definitions>
            """;

        Wsdl11Document hostileDoc = Wsdl11Document.Parse(hostileWsdl);
        WsdlGeneratedSource hostileGen = WsdlCodeGenerator.Generate(hostileDoc);
        AssertCompilesWithoutWarnings(hostileGen);
    }

    private static void AssertCompilesWithoutWarnings(WsdlGeneratedSource generated)
    {
        _ = CompileGeneratedBytes(generated, LanguageVersion.CSharp10);
        _ = CompileGeneratedBytes(generated, LanguageVersion.Latest);
    }

    private static byte[] CompileGeneratedBytes(WsdlGeneratedSource generated, LanguageVersion languageVersion)
    {
        var parseOptions = new CSharpParseOptions(languageVersion);
        CSharpSyntaxTree tree = (CSharpSyntaxTree)CSharpSyntaxTree.ParseText(generated.SourceCode, parseOptions);

        // Provide the Default static singleton and GetTypeInfo override that CoreXml.SourceGeneration emits on the partial context.
        string contextStub = $$"""
            #nullable enable
            using System;
            using CoreXml.Serialization.Metadata;
            namespace {{generated.Namespace}};
            public sealed partial class {{generated.ContextTypeName}}
            {
                public static {{generated.ContextTypeName}} Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(Type type) => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type);
            }
            """;
        CSharpSyntaxTree stubTree = (CSharpSyntaxTree)CSharpSyntaxTree.ParseText(contextStub, parseOptions);

        var compilation = CSharpCompilation.Create(
            $"WsdlGeneratedProbe_{languageVersion}_{Guid.NewGuid():N}",
            [tree, stubTree],
            RoslynTestReferences.Full,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error));

        using var ms = new MemoryStream();
        EmitResult result = compilation.Emit(ms);
        result.Success.ShouldBeTrue(
            $"Generated WSDL C# failed clean compilation under {languageVersion}:" + Environment.NewLine +
            string.Join(Environment.NewLine, result.Diagnostics) + Environment.NewLine +
            "--- SOURCE ---" + Environment.NewLine + generated.SourceCode);
        return ms.ToArray();
    }

    [Test]
    public void Wsdl11_blocks_duplicate_soap_elements_header_encoding_fault_encoding_and_late_rpc_binding()
    {
        const string dupBinding = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <wsdl:portType name="P"><wsdl:operation name="Op"/></wsdl:portType>
              <wsdl:binding name="B" type="tns:P">
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
              </wsdl:binding>
            </wsdl:definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(dupBinding)).FailureKind.ShouldBe(WsdlFailureKind.InvalidDocument);

        const string dupOpOverride = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <wsdl:portType name="P"><wsdl:operation name="Op"/></wsdl:portType>
              <wsdl:binding name="B" type="tns:P">
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <wsdl:operation name="Op">
                  <soap:operation style="rpc" soapAction="urn:a"/>
                  <soap:operation style="document" soapAction="urn:b"/>
                </wsdl:operation>
              </wsdl:binding>
            </wsdl:definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(dupOpOverride)).FailureKind.ShouldBe(WsdlFailureKind.InvalidDocument);

        const string opRpcLiteral = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <wsdl:portType name="P"><wsdl:operation name="Op"/></wsdl:portType>
              <wsdl:binding name="B" type="tns:P">
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <wsdl:operation name="Op">
                  <soap:operation style="rpc" soapAction="urn:a"/>
                </wsdl:operation>
              </wsdl:binding>
            </wsdl:definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(opRpcLiteral)).FailureKind.ShouldBe(WsdlFailureKind.UnsupportedBindingStyle);

        const string dupBodyOverride = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <wsdl:portType name="P"><wsdl:operation name="Op"/></wsdl:portType>
              <wsdl:binding name="B" type="tns:P">
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <wsdl:operation name="Op">
                  <wsdl:input>
                    <soap:body use="literal" encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"/>
                    <soap:body use="literal"/>
                  </wsdl:input>
                </wsdl:operation>
              </wsdl:binding>
            </wsdl:definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(dupBodyOverride)).FailureKind.ShouldBe(WsdlFailureKind.RpcEncodedProhibited);

        const string headerEncoded = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <wsdl:portType name="P"><wsdl:operation name="Op"/></wsdl:portType>
              <wsdl:binding name="B" type="tns:P">
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <wsdl:operation name="Op">
                  <wsdl:input>
                    <soap:header message="tns:H" part="h" use="encoded"/>
                    <soap:body use="literal"/>
                  </wsdl:input>
                </wsdl:operation>
              </wsdl:binding>
            </wsdl:definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(headerEncoded)).FailureKind.ShouldBe(WsdlFailureKind.RpcEncodedProhibited);

        const string faultEncodingStyle = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <wsdl:portType name="P"><wsdl:operation name="Op"/></wsdl:portType>
              <wsdl:binding name="B" type="tns:P">
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <wsdl:operation name="Op">
                  <wsdl:fault name="F">
                    <soap:fault name="F" use="literal" encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"/>
                  </wsdl:fault>
                </wsdl:operation>
              </wsdl:binding>
            </wsdl:definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(faultEncodingStyle)).FailureKind.ShouldBe(WsdlFailureKind.RpcEncodedProhibited);

        const string lateRpcBinding = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <wsdl:portType name="P"><wsdl:operation name="Op"/></wsdl:portType>
              <wsdl:binding name="B" type="tns:P">
                <wsdl:operation name="Op"><wsdl:input><soap:body use="literal"/></wsdl:input></wsdl:operation>
                <soap:binding style="rpc" transport="http://schemas.xmlsoap.org/soap/http"/>
              </wsdl:binding>
            </wsdl:definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(lateRpcBinding)).FailureKind.ShouldBe(WsdlFailureKind.UnsupportedBindingStyle);
    }

    [Test]
    public void Wsdl_preserves_shadowed_inner_namespaces_skips_extensions_and_dedups_relative_paths()
    {
        // Shadowed namespace prefix: inner binding on <wsdl:types> must win over outer binding on <wsdl:definitions>.
        const string shadowedNsWsdl = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                              xmlns:xs="http://www.w3.org/2001/XMLSchema"
                              xmlns:p="urn:outer"
                              xmlns:ext="urn:test:ext"
                              targetNamespace="urn:inner">
              <ext:Meta><wsdl:portType name="Ignored"/></ext:Meta>
              <wsdl:types xmlns:p="urn:inner">
                <xs:schema targetNamespace="urn:inner" elementFormDefault="qualified">
                  <xs:complexType name="InnerType"><xs:sequence><xs:element name="val" type="xs:string"/></xs:sequence></xs:complexType>
                  <xs:element name="InnerElem" type="p:InnerType"/>
                </xs:schema>
              </wsdl:types>
              <wsdl:portType name="RealPT"><wsdl:operation name="RealOp"/></wsdl:portType>
            </wsdl:definitions>
            """;
        Wsdl11Document shadowed = Wsdl11Document.Parse(shadowedNsWsdl);
        shadowed.CompiledSchema.ShouldNotBeNull();
        shadowed.PortTypes.ShouldHaveSingleItem();
        shadowed.PortTypes[0].Name.ShouldBe("RealPT");

        // Two WSDLs in different directories importing relative sibling 'common.xsd' must both load distinctly.
        const string xsdA = "<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" targetNamespace=\"urn:a\"><xs:element name=\"A\" type=\"xs:string\"/></xs:schema>";
        const string xsdB = "<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" targetNamespace=\"urn:b\"><xs:element name=\"B\" type=\"xs:string\"/></xs:schema>";
        const string wsdlB = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:b">
              <wsdl:types><xs:schema targetNamespace="urn:b:w"><xs:import namespace="urn:b" schemaLocation="common.xsd"/></xs:schema></wsdl:types>
            </wsdl:definitions>
            """;
        const string wsdlA = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:a">
              <wsdl:import namespace="urn:b" location="sub/service.wsdl"/>
              <wsdl:types><xs:schema targetNamespace="urn:a:w"><xs:import namespace="urn:a" schemaLocation="common.xsd"/></xs:schema></wsdl:types>
            </wsdl:definitions>
            """;
        var vfs = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["a/common.xsd"] = Encoding.UTF8.GetBytes(xsdA),
            ["a/sub/common.xsd"] = Encoding.UTF8.GetBytes(xsdB),
            ["a/sub/service.wsdl"] = Encoding.UTF8.GetBytes(wsdlB),
        };
        var resolver = new CatalogRestrictedResolver(XmlCatalog.Empty, key => vfs.TryGetValue(key, out byte[]? b) ? (ReadOnlyMemory<byte>?)b : null);
        Wsdl11Document multi = Wsdl11Document.Parse(wsdlA, new WsdlParseOptions { Resolver = resolver }, "a/service.wsdl");
        multi.Schemas.Count.ShouldBe(4);

        // WSDL 2.0 DTD refusal and unknown child skipping.
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl20Document.Parse("<!DOCTYPE d [<!ENTITY x 'y'>]><wsdl:description xmlns:wsdl=\"http://www.w3.org/ns/wsdl\"/>")).FailureKind.ShouldBe(            WsdlFailureKind.DtdProhibited);

        const string wsdl20WithExt = """
            <wsdl:description xmlns:wsdl="http://www.w3.org/ns/wsdl" xmlns:ext="urn:ext" targetNamespace="urn:v2">
              <ext:Custom><wsdl:interface name="Fake"/></ext:Custom>
              <wsdl:interface name="Real"><wsdl:operation name="Op"/></wsdl:interface>
            </wsdl:description>
            """;
        Wsdl20Document w2 = Wsdl20Document.Parse(wsdl20WithExt);
        w2.Interfaces.ShouldHaveSingleItem();
        w2.Interfaces[0].Name.ShouldBe("Real");
    }

    [Test]
    public void Wsdl_MappedNotFound_FailsClosed_WithoutSystemOrDirectFallback()
    {
        const string emptyWsdl11 = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" targetNamespace="urn:ok11"/>
            """;
        const string emptyWsdl20 = """
            <wsdl:description xmlns:wsdl="http://www.w3.org/ns/wsdl" targetNamespace="urn:ok20"/>
            """;
        const string rootWithImport = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" targetNamespace="urn:root">
              <wsdl:import namespace="urn:imp" location="imported.wsdl"/>
            </wsdl:definitions>
            """;

        XmlCatalog catalog = XmlCatalog.Parse("""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="service11.wsdl" uri="missing/s11.wsdl"/>
              <system systemId="service11.wsdl" uri="fallback/ok11.wsdl"/>
              <system systemId="sys-only11.wsdl" uri="fallback/ok11.wsdl"/>
              <uri name="service20.wsdl" uri="missing/s20.wsdl"/>
              <system systemId="service20.wsdl" uri="fallback/ok20.wsdl"/>
              <system systemId="sys-only20.wsdl" uri="fallback/ok20.wsdl"/>
              <uri name="imported.wsdl" uri="missing/imp.wsdl"/>
              <system systemId="imported.wsdl" uri="fallback/ok11.wsdl"/>
            </catalog>
            """);

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["service11.wsdl"] = Encoding.UTF8.GetBytes(emptyWsdl11),
            ["service20.wsdl"] = Encoding.UTF8.GetBytes(emptyWsdl20),
            ["imported.wsdl"] = Encoding.UTF8.GetBytes(emptyWsdl11),
            ["base/imported.wsdl"] = Encoding.UTF8.GetBytes(emptyWsdl11),
            ["fallback/ok11.wsdl"] = Encoding.UTF8.GetBytes(emptyWsdl11),
            ["fallback/ok20.wsdl"] = Encoding.UTF8.GetBytes(emptyWsdl20),
        };

        var requestedKeys = new List<string>();
        var resolver = new CatalogRestrictedResolver(
            catalog,
            key =>
            {
                requestedKeys.Add(key);
                return files.TryGetValue(key, out byte[]? b) ? (ReadOnlyMemory<byte>?)b : null;
            });

        // WSDL 1.1 ParseFromCatalog: MappedNotFound fails closed without <system> or direct ResolveResource fallback
        requestedKeys.Clear();
        WsdlException ex11 = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.ParseFromCatalog("service11.wsdl", resolver));
        ex11.FailureKind.ShouldBe(WsdlFailureKind.ExternalResolutionFailed);
        requestedKeys.ShouldBe(["missing/s11.wsdl"]);

        // WSDL 1.1 ParseFromCatalog: NotMapped falls through to <system>
        requestedKeys.Clear();
        Wsdl11Document ok11 = Wsdl11Document.ParseFromCatalog("sys-only11.wsdl", resolver);
        ok11.TargetNamespace.ShouldBe("urn:ok11");
        requestedKeys.ShouldBe(["fallback/ok11.wsdl"]);

        // WSDL 2.0 ParseFromCatalog: MappedNotFound fails closed without <system> or direct ResolveResource fallback
        requestedKeys.Clear();
        WsdlException ex20 = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl20Document.ParseFromCatalog("service20.wsdl", resolver));
        ex20.FailureKind.ShouldBe(WsdlFailureKind.ExternalResolutionFailed);
        requestedKeys.ShouldBe(["missing/s20.wsdl"]);

        // WSDL 2.0 ParseFromCatalog: NotMapped falls through to <system>
        requestedKeys.Clear();
        Wsdl20Document ok20 = Wsdl20Document.ParseFromCatalog("sys-only20.wsdl", resolver);
        ok20.TargetNamespace.ShouldBe("urn:ok20");
        requestedKeys.ShouldBe(["fallback/ok20.wsdl"]);

        // WSDL 1.1 <wsdl:import>: MappedNotFound fails closed without <system> or direct ResolveResource fallback
        requestedKeys.Clear();
        WsdlException impEx = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() =>
            Wsdl11Document.Parse(rootWithImport, new WsdlParseOptions { Resolver = resolver }, "base/root.wsdl"));
        impEx.FailureKind.ShouldBe(WsdlFailureKind.ExternalResolutionFailed);
        requestedKeys.ShouldBe(["missing/imp.wsdl"]);

        // WSDL 1.1 inline <xs:import schemaLocation>: MappedNotFound fails closed across CollectReferencedSchemas and CompileSchemas
        const string rootWithMissingSchema = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                              xmlns:xs="http://www.w3.org/2001/XMLSchema"
                              xmlns:x="urn:x"
                              targetNamespace="urn:root">
              <wsdl:types>
                <xs:schema targetNamespace="urn:root">
                  <xs:import namespace="urn:x" schemaLocation="http://example.invalid/x.xsd"/>
                  <xs:element name="UseX" type="x:MissingType"/>
                </xs:schema>
              </wsdl:types>
            </wsdl:definitions>
            """;
        const string fallbackXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:x">
              <xs:simpleType name="MissingType"><xs:restriction base="xs:string"/></xs:simpleType>
            </xs:schema>
            """;
        var xsdCatalog = XmlCatalog.Parse("""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/x.xsd" uri="missing/x.xsd"/>
              <system systemId="http://example.invalid/x.xsd" uri="fallback/x.xsd"/>
              <uri name="urn:x" uri="fallback/x.xsd"/>
            </catalog>
            """);
        var xsdRequested = new List<string>();
        var xsdResolver = new CatalogRestrictedResolver(
            xsdCatalog,
            key =>
            {
                xsdRequested.Add(key);
                return string.Equals(key, "fallback/x.xsd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(fallbackXsd) : null;
            });
        WsdlException xsdEx = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() =>
            Wsdl11Document.Parse(rootWithMissingSchema, new WsdlParseOptions { Resolver = xsdResolver }));
        xsdEx.FailureKind.ShouldBe(WsdlFailureKind.SchemaCompilationFailed);
        xsdRequested.Contains("fallback/x.xsd", StringComparer.Ordinal).ShouldBeFalse();
        xsdRequested.Contains("missing/x.xsd", StringComparer.Ordinal).ShouldBeTrue();
    }

    [Test]
    public void Wsdl_SchemaPathTraversal_And_XsRedefine_FailClosedEvenWhenCompileSchemasFalse()
    {
        const string wsdlWithTraversal = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                              xmlns:xs="http://www.w3.org/2001/XMLSchema"
                              targetNamespace="urn:trav">
              <wsdl:types>
                <xs:schema targetNamespace="urn:trav">
                  <xs:include schemaLocation="../../etc/passwd"/>
                </xs:schema>
              </wsdl:types>
            </wsdl:definitions>
            """;
        var emptyCatalog = XmlCatalog.Empty;
        var virtualResolver = new CatalogRestrictedResolver(emptyCatalog, static _ => null);

        WsdlException travEx = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() =>
            Wsdl11Document.Parse(wsdlWithTraversal, new WsdlParseOptions { Resolver = virtualResolver, CompileSchemas = false }, "sub/service.wsdl"));
        travEx.FailureKind.ShouldBe(WsdlFailureKind.ExternalResolutionFailed);

        const string wsdlWithRedefine = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                              xmlns:xs="http://www.w3.org/2001/XMLSchema"
                              targetNamespace="urn:redef">
              <wsdl:types>
                <xs:schema targetNamespace="urn:redef">
                  <xs:redefine schemaLocation="base.xsd"/>
                </xs:schema>
              </wsdl:types>
            </wsdl:definitions>
            """;
        WsdlException redefEx = ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() =>
            Wsdl11Document.Parse(wsdlWithRedefine, new WsdlParseOptions { Resolver = virtualResolver, CompileSchemas = false }));
        redefEx.FailureKind.ShouldBe(WsdlFailureKind.SchemaCompilationFailed);

        // Also rejected when Resolver is null (default) or MaxImportDepth == 1, across WSDL 1.1 and WSDL 2.0
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(wsdlWithRedefine, new WsdlParseOptions { CompileSchemas = false })).FailureKind.ShouldBe(            WsdlFailureKind.SchemaCompilationFailed);
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(wsdlWithRedefine, new WsdlParseOptions { Resolver = virtualResolver, CompileSchemas = false, MaxImportDepth = 1 })).FailureKind.ShouldBe(            WsdlFailureKind.SchemaCompilationFailed);

        const string wsdl20WithRedefine = """
            <wsdl:description xmlns:wsdl="http://www.w3.org/ns/wsdl"
                              xmlns:xs="http://www.w3.org/2001/XMLSchema"
                              targetNamespace="urn:redef20">
              <wsdl:types>
                <xs:schema targetNamespace="urn:redef20">
                  <xs:redefine schemaLocation="base.xsd"/>
                </xs:schema>
              </wsdl:types>
            </wsdl:description>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl20Document.Parse(wsdl20WithRedefine, new WsdlParseOptions { CompileSchemas = false })).FailureKind.ShouldBe(            WsdlFailureKind.SchemaCompilationFailed);
    }

    [Test]
    public void Wsdl11_self_declared_namespaces_enforce_security_and_parse_all_elements()
    {
        // Self-declared xmlns on SOAP binding/operation/body/header/headerfault/fault must NOT bypass RPC or encoding checks.
        const string selfDeclRpcBinding = """
            <definitions xmlns="http://schemas.xmlsoap.org/wsdl/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <portType name="P"><operation name="Op"/></portType>
              <binding name="B" type="tns:P">
                <binding xmlns="http://schemas.xmlsoap.org/wsdl/soap/" style="rpc" transport="http://schemas.xmlsoap.org/soap/http"/>
              </binding>
            </definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(selfDeclRpcBinding))
            .FailureKind.ShouldBe(WsdlFailureKind.UnsupportedBindingStyle);

        const string selfDeclPrefixedRpcOp = """
            <definitions xmlns="http://schemas.xmlsoap.org/wsdl/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <portType name="P"><operation name="Op"/></portType>
              <binding name="B" type="tns:P">
                <s:binding xmlns:s="http://schemas.xmlsoap.org/wsdl/soap/" style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <operation name="Op">
                  <s:operation xmlns:s="http://schemas.xmlsoap.org/wsdl/soap/" style="rpc" soapAction="urn:a"/>
                </operation>
              </binding>
            </definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(selfDeclPrefixedRpcOp))
            .FailureKind.ShouldBe(WsdlFailureKind.UnsupportedBindingStyle);

        const string selfDeclEncodedBody = """
            <definitions xmlns="http://schemas.xmlsoap.org/wsdl/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <portType name="P"><operation name="Op"/></portType>
              <binding name="B" type="tns:P">
                <s:binding xmlns:s="http://schemas.xmlsoap.org/wsdl/soap/" style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <operation name="Op">
                  <input><body xmlns="http://schemas.xmlsoap.org/wsdl/soap/" use="encoded"/></input>
                </operation>
              </binding>
            </definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(selfDeclEncodedBody))
            .FailureKind.ShouldBe(WsdlFailureKind.RpcEncodedProhibited);

        const string selfDeclEncodedHeader = """
            <definitions xmlns="http://schemas.xmlsoap.org/wsdl/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <portType name="P"><operation name="Op"/></portType>
              <binding name="B" type="tns:P">
                <s:binding xmlns:s="http://schemas.xmlsoap.org/wsdl/soap/" style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <operation name="Op">
                  <input>
                    <header xmlns="http://schemas.xmlsoap.org/wsdl/soap/" message="tns:H" part="h" use="encoded"/>
                    <body xmlns="http://schemas.xmlsoap.org/wsdl/soap/" use="literal"/>
                  </input>
                </operation>
              </binding>
            </definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(selfDeclEncodedHeader))
            .FailureKind.ShouldBe(WsdlFailureKind.RpcEncodedProhibited);

        const string selfDeclEncodedHeaderFault = """
            <definitions xmlns="http://schemas.xmlsoap.org/wsdl/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <portType name="P"><operation name="Op"/></portType>
              <binding name="B" type="tns:P">
                <s:binding xmlns:s="http://schemas.xmlsoap.org/wsdl/soap/" style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <operation name="Op">
                  <input>
                    <header xmlns="http://schemas.xmlsoap.org/wsdl/soap/" message="tns:H" part="h" use="literal">
                      <s2:headerfault xmlns:s2="http://schemas.xmlsoap.org/wsdl/soap/" message="tns:HF" part="hf" use="encoded"/>
                    </header>
                    <body xmlns="http://schemas.xmlsoap.org/wsdl/soap/" use="literal"/>
                  </input>
                </operation>
              </binding>
            </definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(selfDeclEncodedHeaderFault))
            .FailureKind.ShouldBe(WsdlFailureKind.RpcEncodedProhibited);

        const string selfDeclEncodedFault = """
            <definitions xmlns="http://schemas.xmlsoap.org/wsdl/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <portType name="P"><operation name="Op"/></portType>
              <binding name="B" type="tns:P">
                <s:binding xmlns:s="http://schemas.xmlsoap.org/wsdl/soap/" style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <operation name="Op">
                  <fault name="F">
                    <fault xmlns="http://schemas.xmlsoap.org/wsdl/soap/" name="F" use="encoded"/>
                  </fault>
                </operation>
              </binding>
            </definitions>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl11Document.Parse(selfDeclEncodedFault))
            .FailureKind.ShouldBe(WsdlFailureKind.RpcEncodedProhibited);

        // Full document where every WSDL, XSD, and SOAP element self-declares its namespace, plus foreign-namespace shadowing elements.
        const string importedSelfDecl = """
            <w:definitions xmlns:w="http://schemas.xmlsoap.org/wsdl/" targetNamespace="urn:self">
              <types xmlns="http://schemas.xmlsoap.org/wsdl/">
                <schema xmlns="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:self" elementFormDefault="qualified">
                  <element name="Ping" type="string"/>
                  <element name="Pong" type="string"/>
                </schema>
              </types>
            </w:definitions>
            """;
        const string mainSelfDecl = """
            <w:definitions xmlns:w="http://schemas.xmlsoap.org/wsdl/" xmlns:tns="urn:self" name="SelfService" targetNamespace="urn:self">
              <import xmlns="http://schemas.xmlsoap.org/wsdl/" namespace="urn:self" location="imported.wsdl"/>
              <portType xmlns="urn:other" name="ShadowedFake"><operation name="FakeOp"/></portType>
              <message xmlns="http://schemas.xmlsoap.org/wsdl/" name="InMsg">
                <part xmlns="http://schemas.xmlsoap.org/wsdl/" name="p" element="tns:Ping"/>
              </message>
              <message xmlns="http://schemas.xmlsoap.org/wsdl/" name="OutMsg">
                <part xmlns="http://schemas.xmlsoap.org/wsdl/" name="p" element="tns:Pong"/>
              </message>
              <portType xmlns="http://schemas.xmlsoap.org/wsdl/" name="RealPT">
                <operation xmlns="http://schemas.xmlsoap.org/wsdl/" name="Echo">
                  <input xmlns="http://schemas.xmlsoap.org/wsdl/" message="tns:InMsg"/>
                  <output xmlns="http://schemas.xmlsoap.org/wsdl/" message="tns:OutMsg"/>
                </operation>
              </portType>
              <binding xmlns="http://schemas.xmlsoap.org/wsdl/" name="RealBinding" type="tns:RealPT">
                <binding xmlns="urn:other" style="rpc"/>
                <binding xmlns="http://schemas.xmlsoap.org/wsdl/soap12/" style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <operation xmlns="http://schemas.xmlsoap.org/wsdl/" name="Echo">
                  <operation xmlns="http://schemas.xmlsoap.org/wsdl/soap12/" soapAction="urn:self/Echo"/>
                  <input xmlns="http://schemas.xmlsoap.org/wsdl/"><body xmlns="http://schemas.xmlsoap.org/wsdl/soap12/" use="literal"/></input>
                  <output xmlns="http://schemas.xmlsoap.org/wsdl/"><body xmlns="http://schemas.xmlsoap.org/wsdl/soap12/" use="literal"/></output>
                  <fault xmlns="http://schemas.xmlsoap.org/wsdl/" name="Err"><fault xmlns="http://schemas.xmlsoap.org/wsdl/soap12/" name="Err" use="literal"/></fault>
                </operation>
              </binding>
              <service xmlns="http://schemas.xmlsoap.org/wsdl/" name="SelfService">
                <port xmlns="http://schemas.xmlsoap.org/wsdl/" name="SelfPort" binding="tns:RealBinding">
                  <address xmlns="http://schemas.xmlsoap.org/wsdl/soap12/" location="https://self.example.invalid/soap"/>
                </port>
              </service>
            </w:definitions>
            """;

        var vfs = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["imported.wsdl"] = Encoding.UTF8.GetBytes(importedSelfDecl),
        };
        var resolver = new CatalogRestrictedResolver(XmlCatalog.Empty, key => vfs.TryGetValue(key, out byte[]? b) ? (ReadOnlyMemory<byte>?)b : null);
        Wsdl11Document parsed = Wsdl11Document.Parse(mainSelfDecl, new WsdlParseOptions { Resolver = resolver });

        parsed.Schemas.ShouldHaveSingleItem();
        parsed.CompiledSchema.ShouldNotBeNull();
        parsed.Messages.Count.ShouldBe(2);
        parsed.Messages[0].Parts.ShouldHaveSingleItem();
        parsed.PortTypes.ShouldHaveSingleItem();
        parsed.PortTypes[0].Name.ShouldBe("RealPT");
        parsed.PortTypes[0].Operations.ShouldHaveSingleItem();
        parsed.Bindings.ShouldHaveSingleItem();
        parsed.Bindings[0].SoapVersion.ShouldBe(WsdlSoapVersion.Soap12);
        parsed.Bindings[0].Operations.ShouldHaveSingleItem();
        parsed.Bindings[0].Operations[0].SoapAction.ShouldBe("urn:self/Echo");
        parsed.Bindings[0].Operations[0].FaultNames.ShouldBe(["Err"]);
        parsed.Services.ShouldHaveSingleItem();
        parsed.Services[0].Ports.ShouldHaveSingleItem();
        parsed.Services[0].Ports[0].SoapVersion.ShouldBe(WsdlSoapVersion.Soap12);
        parsed.Services[0].Ports[0].Address.ShouldBe("https://self.example.invalid/soap");
    }

    [Test]
    public void Wsdl20_self_declared_namespaces_attribute_order_and_unprefixed_soap_attributes()
    {
        // Self-declared xmlns on WSDL 2.0 elements + wsoap:* attributes appearing BEFORE xmlns:wsoap.
        const string attrOrderWsdl20 = """
            <w:description xmlns:w="http://www.w3.org/ns/wsdl" xmlns:tns="urn:v2:order" targetNamespace="urn:v2:order">
              <types xmlns="http://www.w3.org/ns/wsdl">
                <schema xmlns="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:v2:order" elementFormDefault="qualified">
                  <element name="Req" type="string"/>
                  <element name="Resp" type="string"/>
                  <element name="FaultInfo" type="string"/>
                </schema>
              </types>
              <interface xmlns="http://www.w3.org/ns/wsdl" name="OrderIface">
                <fault xmlns="http://www.w3.org/ns/wsdl" name="BadInput" element="tns:FaultInfo"/>
                <operation xmlns="http://www.w3.org/ns/wsdl" name="Run" pattern="http://www.w3.org/ns/wsdl/in-out">
                  <input xmlns="http://www.w3.org/ns/wsdl" element="tns:Req"/>
                  <output xmlns="http://www.w3.org/ns/wsdl" element="tns:Resp"/>
                </operation>
              </interface>
              <binding xmlns="http://www.w3.org/ns/wsdl"
                       name="Soap11Binding"
                       interface="tns:OrderIface"
                       type="http://www.w3.org/ns/wsdl/soap"
                       wsoap:version="1.1"
                       wsoap:protocol="http://www.w3.org/2003/05/soap/bindings/HTTP/"
                       xmlns:wsoap="http://www.w3.org/ns/wsdl/soap">
                <operation xmlns="http://www.w3.org/ns/wsdl"
                           ref="tns:Run"
                           wsoap:action="urn:v2:order/Run"
                           wsoap:mep="http://www.w3.org/2003/05/soap/mep/request-response"
                           xmlns:wsoap="http://www.w3.org/ns/wsdl/soap"/>
              </binding>
              <service xmlns="http://www.w3.org/ns/wsdl" name="OrderSvc" interface="tns:OrderIface">
                <endpoint xmlns="http://www.w3.org/ns/wsdl" name="OrderEp" binding="tns:Soap11Binding" address="https://v2.example.invalid/run"/>
              </service>
            </w:description>
            """;

        Wsdl20Document doc = Wsdl20Document.Parse(attrOrderWsdl20);
        doc.Schemas.ShouldHaveSingleItem();
        doc.CompiledSchema.ShouldNotBeNull();
        doc.Interfaces.ShouldHaveSingleItem();
        doc.Interfaces[0].Faults.ShouldHaveSingleItem();
        doc.Interfaces[0].Operations.ShouldHaveSingleItem();
        doc.Bindings.ShouldHaveSingleItem();
        doc.Bindings[0].SoapVersion.ShouldBe(WsdlSoapVersion.Soap11);
        doc.Bindings[0].SoapProtocol.ShouldBe("http://www.w3.org/2003/05/soap/bindings/HTTP/");
        doc.Bindings[0].Operations.ShouldHaveSingleItem();
        doc.Bindings[0].Operations[0].SoapAction.ShouldBe("urn:v2:order/Run");
        doc.Bindings[0].Operations[0].SoapMep.ShouldBe("http://www.w3.org/2003/05/soap/mep/request-response");
        doc.Services.ShouldHaveSingleItem();
        doc.Services[0].Endpoints.ShouldHaveSingleItem();
        doc.Services[0].Endpoints[0].Address.ShouldBe("https://v2.example.invalid/run");

        // Unprefixed version/action attributes under default xmlns="http://www.w3.org/ns/wsdl/soap" must NOT match wsoap:* attributes.
        const string unprefixedSoapAttrWsdl20 = """
            <w:description xmlns:w="http://www.w3.org/ns/wsdl" xmlns:tns="urn:v2:unpref" targetNamespace="urn:v2:unpref">
              <w:interface name="I"><w:operation name="Op"/></w:interface>
              <w:binding xmlns="http://www.w3.org/ns/wsdl/soap" name="B" interface="tns:I" type="http://www.w3.org/ns/wsdl/soap" version="1.1" protocol="urn:spoofed">
                <w:operation xmlns="http://www.w3.org/ns/wsdl/soap" ref="tns:Op" action="urn:spoofed/act" mep="urn:spoofed/mep"/>
              </w:binding>
            </w:description>
            """;
        Wsdl20Document unpref = Wsdl20Document.Parse(unprefixedSoapAttrWsdl20);
        unpref.Bindings.ShouldHaveSingleItem();
        unpref.Bindings[0].SoapVersion.ShouldBe(WsdlSoapVersion.Soap12);
        unpref.Bindings[0].SoapProtocol.ShouldBeNull();
        unpref.Bindings[0].Operations.ShouldHaveSingleItem();
        unpref.Bindings[0].Operations[0].SoapAction.ShouldBeNull();
        unpref.Bindings[0].Operations[0].SoapMep.ShouldBeNull();

        // Self-declared xmlns on WSDL 2.0 RPC operation must still fail closed.
        const string selfDeclRpc20 = """
            <w:description xmlns:w="http://www.w3.org/ns/wsdl" targetNamespace="urn:v2:rpc">
              <interface xmlns="http://www.w3.org/ns/wsdl" name="I">
                <operation xmlns="http://www.w3.org/ns/wsdl" name="Op" style="http://www.w3.org/ns/wsdl/style/rpc"/>
              </interface>
            </w:description>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => Wsdl20Document.Parse(selfDeclRpc20))
            .FailureKind.ShouldBe(WsdlFailureKind.UnsupportedBindingStyle);
    }

    [Test]
    public void WsdlCodeGenerator_xsd_extraction_enforces_namespace_skips_annotations_and_isolates_scopes()
    {
        const string wsdlWithAnnotationsAndForeign = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                              xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/"
                              xmlns:tns="urn:contoso:xsdcheck"
                              targetNamespace="urn:contoso:xsdcheck">
              <wsdl:types>
                <schema xmlns="http://www.w3.org/2001/XMLSchema"
                        xmlns:ext="urn:foreign:ext"
                        xmlns:tns="urn:contoso:xsdcheck"
                        targetNamespace="urn:contoso:xsdcheck"
                        elementFormDefault="qualified">
                  <ext:complexType name="ForeignType">
                    <ext:element name="ForeignProp" type="string"/>
                  </ext:complexType>
                  <simpleType xmlns="http://www.w3.org/2001/XMLSchema" name="StatusKind">
                    <annotation>
                      <appinfo>
                        <enumeration value="InjectedEnumFromAppInfo"/>
                      </appinfo>
                    </annotation>
                    <restriction base="string">
                      <enumeration xmlns="http://www.w3.org/2001/XMLSchema" value="Open"/>
                      <ext:enumeration value="ForeignEnum"/>
                      <enumeration value="Closed"/>
                    </restriction>
                  </simpleType>
                  <complexType xmlns="http://www.w3.org/2001/XMLSchema" name="ItemPayload">
                    <annotation>
                      <appinfo>
                        <element name="InjectedFromAppInfo" type="string"/>
                      </appinfo>
                    </annotation>
                    <sequence>
                      <element xmlns="http://www.w3.org/2001/XMLSchema" xmlns:p="urn:contoso:xsdcheck" name="status" type="p:StatusKind"/>
                      <element name="fallbackStatus" type="p:StatusKind"/>
                      <ext:element name="ForeignField" type="string"/>
                    </sequence>
                    <attribute xmlns="http://www.w3.org/2001/XMLSchema" name="code" type="int" use="required"/>
                  </complexType>
                  <element xmlns="http://www.w3.org/2001/XMLSchema" name="CheckReq" type="tns:ItemPayload"/>
                  <element name="CheckResp">
                    <annotation><appinfo><complexType><sequence><element name="BogusInline" type="string"/></sequence></complexType></appinfo></annotation>
                    <complexType xmlns="http://www.w3.org/2001/XMLSchema">
                      <sequence>
                        <element name="ok" type="boolean"/>
                      </sequence>
                    </complexType>
                  </element>
                </schema>
              </wsdl:types>
              <wsdl:message name="In"><wsdl:part name="p" element="tns:CheckReq"/></wsdl:message>
              <wsdl:message name="Out"><wsdl:part name="p" element="tns:CheckResp"/></wsdl:message>
              <wsdl:portType name="CheckPT">
                <wsdl:operation name="Check">
                  <wsdl:input message="tns:In"/>
                  <wsdl:output message="tns:Out"/>
                </wsdl:operation>
              </wsdl:portType>
              <wsdl:binding name="CheckBinding" type="tns:CheckPT">
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <wsdl:operation name="Check">
                  <soap:operation soapAction="urn:contoso:xsdcheck/Check"/>
                  <wsdl:input><soap:body use="literal"/></wsdl:input>
                  <wsdl:output><soap:body use="literal"/></wsdl:output>
                </wsdl:operation>
              </wsdl:binding>
            </wsdl:definitions>
            """;

        Wsdl11Document doc = Wsdl11Document.Parse(wsdlWithAnnotationsAndForeign, new WsdlParseOptions { CompileSchemas = false });
        WsdlGeneratedSource generated = WsdlCodeGenerator.Generate(doc, new WsdlCodeGenerationOptions { Namespace = "Contoso.XsdCheck" });

        generated.SourceCode.ShouldContain("public enum StatusKind", Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldContain("Open,", Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldContain("Closed,", Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldNotContain("InjectedEnumFromAppInfo", Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldNotContain("ForeignEnum", Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldNotContain("ForeignType", Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldNotContain("ForeignField", Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldNotContain("InjectedFromAppInfo", Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldNotContain("BogusInline", Shouldly.Case.Sensitive);

        // Sibling scope isolation: `status` declared xmlns:p="urn:contoso:xsdcheck" so resolves to StatusKind;
        // `fallbackStatus` did not declare xmlns:p so `p` must NOT leak from `status` (falls back to targetNs -> StatusKind only if same ns,
        // so let's also verify cross-namespace non-leakage below).
        generated.SourceCode.ShouldContain("public StatusKind Status { get; set; }", Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldContain("public int Code { get; set; }", Shouldly.Case.Sensitive);
        generated.SourceCode.ShouldContain("public bool Ok { get; set; }", Shouldly.Case.Sensitive);
        AssertCompilesWithoutWarnings(generated);

        // Explicit cross-namespace sibling non-leakage test: xmlns:alt="http://www.w3.org/2001/XMLSchema" on first element must not leak to second.
        const string siblingLeakWsdl = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                              xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/"
                              xmlns:tns="urn:contoso:leak"
                              targetNamespace="urn:contoso:leak">
              <wsdl:types>
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:contoso:leak">
                  <xs:complexType name="LeakProbe">
                    <xs:sequence>
                      <xs:element xmlns:alt="http://www.w3.org/2001/XMLSchema" name="first" type="alt:int"/>
                      <xs:element name="second" type="alt:int"/>
                    </xs:sequence>
                  </xs:complexType>
                </xs:schema>
              </wsdl:types>
            </wsdl:definitions>
            """;
        Wsdl11Document leakDoc = Wsdl11Document.Parse(siblingLeakWsdl, new WsdlParseOptions { CompileSchemas = false });
        WsdlGeneratedSource leakGen = WsdlCodeGenerator.Generate(leakDoc, new WsdlCodeGenerationOptions { EmitClientStub = false });
        leakGen.SourceCode.ShouldContain("public int First { get; set; }", Shouldly.Case.Sensitive);
        leakGen.SourceCode.ShouldContain("public string Second { get; set; }", Shouldly.Case.Sensitive);
    }

    [TestCase("urn:bad&quot;quote")]
    [TestCase("urn:bad\\backslash")]
    [TestCase("urn:bad&#x0D;cr")]
    [TestCase("urn:bad&#x0A;lf")]
    [TestCase("urn:bad&#x09;tab")]
    [TestCase("urn:bad&#x7F;del")]
    [TestCase("urn:bad/non-ascii-\u00E9")]
    [TestCase("urn:bad/bidi-\u202E")]
    public void WsdlCodeGenerator_rejects_prohibited_soap_action_characters(string xmlEncodedSoapAction)
    {
        string wsdl11 = $$"""
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                              xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/"
                              xmlns:xs="http://www.w3.org/2001/XMLSchema"
                              xmlns:tns="urn:act11"
                              targetNamespace="urn:act11">
              <wsdl:types>
                <xs:schema targetNamespace="urn:act11">
                  <xs:element name="Req" type="xs:string"/>
                  <xs:element name="Resp" type="xs:string"/>
                </xs:schema>
              </wsdl:types>
              <wsdl:message name="In"><wsdl:part name="p" element="tns:Req"/></wsdl:message>
              <wsdl:message name="Out"><wsdl:part name="p" element="tns:Resp"/></wsdl:message>
              <wsdl:portType name="PT">
                <wsdl:operation name="DoIt">
                  <wsdl:input message="tns:In"/>
                  <wsdl:output message="tns:Out"/>
                </wsdl:operation>
              </wsdl:portType>
              <wsdl:binding name="B" type="tns:PT">
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <wsdl:operation name="DoIt">
                  <soap:operation soapAction="{{xmlEncodedSoapAction}}"/>
                  <wsdl:input><soap:body use="literal"/></wsdl:input>
                  <wsdl:output><soap:body use="literal"/></wsdl:output>
                </wsdl:operation>
              </wsdl:binding>
            </wsdl:definitions>
            """;

        Wsdl11Document doc11 = Wsdl11Document.Parse(wsdl11);
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => WsdlCodeGenerator.Generate(doc11))
            .FailureKind.ShouldBe(WsdlFailureKind.InvalidDocument);

        string wsdl20 = $$"""
            <wsdl:description xmlns:wsdl="http://www.w3.org/ns/wsdl"
                              xmlns:wsoap="http://www.w3.org/ns/wsdl/soap"
                              xmlns:xs="http://www.w3.org/2001/XMLSchema"
                              xmlns:tns="urn:act20"
                              targetNamespace="urn:act20">
              <wsdl:types>
                <xs:schema targetNamespace="urn:act20">
                  <xs:element name="Req" type="xs:string"/>
                  <xs:element name="Resp" type="xs:string"/>
                </xs:schema>
              </wsdl:types>
              <wsdl:interface name="I">
                <wsdl:operation name="DoIt" pattern="http://www.w3.org/ns/wsdl/in-out">
                  <wsdl:input element="tns:Req"/>
                  <wsdl:output element="tns:Resp"/>
                </wsdl:operation>
              </wsdl:interface>
              <wsdl:binding name="B" interface="tns:I" type="http://www.w3.org/ns/wsdl/soap" wsoap:version="1.2">
                <wsdl:operation ref="tns:DoIt" wsoap:action="{{xmlEncodedSoapAction}}"/>
              </wsdl:binding>
            </wsdl:description>
            """;

        Wsdl20Document doc20 = Wsdl20Document.Parse(wsdl20);
        ShouldlyTestExtensions.ShouldThrowExact<WsdlException>(() => WsdlCodeGenerator.Generate(doc20))
            .FailureKind.ShouldBe(WsdlFailureKind.InvalidDocument);
    }

    [Test]
    public async Task WsdlCodeGenerator_generated_soap11_and_soap12_clients_enforce_runtime_hardening()
    {
        // Compile & execute SOAP 1.1 client (from RootWsdl11)
        CatalogRestrictedResolver resolver = CreateVirtualResolver();
        Wsdl11Document doc11 = Wsdl11Document.Parse(RootWsdl11, new WsdlParseOptions { Resolver = resolver });
        WsdlGeneratedSource gen11 = WsdlCodeGenerator.Generate(doc11, new WsdlCodeGenerationOptions { Namespace = "Contoso.Runtime.Soap11" });
        byte[] asm11Bytes = CompileGeneratedBytes(gen11, LanguageVersion.CSharp10);
        _ = CompileGeneratedBytes(gen11, LanguageVersion.Latest);

        // Compile & execute SOAP 1.2 client (from WSDL 2.0)
        const string wsdl20 = """
            <wsdl:description xmlns:wsdl="http://www.w3.org/ns/wsdl"
                              xmlns:wsoap="http://www.w3.org/ns/wsdl/soap"
                              xmlns:xs="http://www.w3.org/2001/XMLSchema"
                              xmlns:tns="urn:contoso:v2"
                              targetNamespace="urn:contoso:v2">
              <wsdl:types>
                <xs:schema targetNamespace="urn:contoso:v2" elementFormDefault="qualified">
                  <xs:element name="Ping">
                    <xs:complexType>
                      <xs:sequence>
                        <xs:element name="payload" type="xs:string"/>
                      </xs:sequence>
                    </xs:complexType>
                  </xs:element>
                  <xs:element name="Pong">
                    <xs:complexType>
                      <xs:sequence>
                        <xs:element name="echo" type="xs:string"/>
                      </xs:sequence>
                    </xs:complexType>
                  </xs:element>
                </xs:schema>
              </wsdl:types>
              <wsdl:interface name="EchoInterface">
                <wsdl:operation name="Echo" pattern="http://www.w3.org/ns/wsdl/in-out">
                  <wsdl:input element="tns:Ping"/>
                  <wsdl:output element="tns:Pong"/>
                </wsdl:operation>
              </wsdl:interface>
              <wsdl:binding name="EchoSoap" interface="tns:EchoInterface" type="http://www.w3.org/ns/wsdl/soap" wsoap:version="1.2">
                <wsdl:operation ref="tns:Echo" wsoap:action="urn:contoso:v2/Echo"/>
              </wsdl:binding>
              <wsdl:service name="EchoService" interface="tns:EchoInterface">
                <wsdl:endpoint name="EchoEndpoint" binding="tns:EchoSoap" address="https://echo.example.invalid/v2"/>
              </wsdl:service>
            </wsdl:description>
            """;
        Wsdl20Document doc20 = Wsdl20Document.Parse(wsdl20);
        WsdlGeneratedSource gen12 = WsdlCodeGenerator.Generate(doc20, new WsdlCodeGenerationOptions { Namespace = "Contoso.Runtime.Soap12" });
        byte[] asm12Bytes = CompileGeneratedBytes(gen12, LanguageVersion.CSharp10);
        _ = CompileGeneratedBytes(gen12, LanguageVersion.Latest);

        var alc = new AssemblyLoadContext("WsdlGeneratedClientRuntimeTests", isCollectible: true);
        try
        {
            using var ms11 = new MemoryStream(asm11Bytes);
            Assembly asm11 = alc.LoadFromStream(ms11);
            Type client11Type = asm11.GetType("Contoso.Runtime.Soap11.OrderServiceClient", throwOnError: true)!;
            Type req11Type = asm11.GetType("Contoso.Runtime.Soap11.OrderRequest", throwOnError: true)!;
            MethodInfo submitMethod = client11Type.GetMethod("SubmitOrderAsync")!;

            object req11 = Activator.CreateInstance(req11Type)!;
            req11Type.GetProperty("OrderId")!.SetValue(req11, "ORD-1");
            req11Type.GetProperty("Amount")!.SetValue(req11, 42.5m);
            req11Type.GetProperty("Version")!.SetValue(req11, 1);

            // Non-positive maxResponseBytes throws ArgumentOutOfRangeException.
            using (var dummyHttp = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))))
            {
                TargetInvocationException ctorEx = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(
                    () => Activator.CreateInstance(client11Type, dummyHttp, null, null, 0));
                ctorEx.InnerException.ShouldBeOfType<ArgumentOutOfRangeException>();
            }

            // (a) SOAP 1.1 round-trip with inherited namespaces declared on <s:Envelope> and <s:Body>, plus mustUnderstand="0" and unprefixed mustUnderstand="1".
            const string validSoap11 = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:ord="urn:contoso:orders">
                  <s:Header>
                    <ext:Opt1 xmlns:ext="urn:ext" s:mustUnderstand=" 0 "/>
                    <ext:Opt2 xmlns:ext="urn:ext" xmlns="http://schemas.xmlsoap.org/soap/envelope/" mustUnderstand="1"/>
                  </s:Header>
                  <s:Body>
                    <ord:SubmitOrderResponse>
                      <ord:confirmation-code>CONF-123</ord:confirmation-code>
                      <ord:accepted>true</ord:accepted>
                    </ord:SubmitOrderResponse>
                  </s:Body>
                </s:Envelope>
                """;
            object resp11 = await InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateXmlResponse(validSoap11, "text/xml"));
            resp11.GetType().GetProperty("ConfirmationCode")!.GetValue(resp11).ShouldBe("CONF-123");
            resp11.GetType().GetProperty("Accepted")!.GetValue(resp11).ShouldBe(true);

            // (b) Response exceeding maxResponseBytes (Content-Length header AND chunked/unknown length).
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateXmlResponse(validSoap11, "text/xml"), maxResponseBytes: 64));
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateChunkedXmlResponse(validSoap11, "text/xml"), maxResponseBytes: 64));

            // (c) Wrong Envelope namespace, wrong Body namespace, duplicate Body, duplicate Header, Header after Body, empty Body.
            const string soap12SentToSoap11 = """
                <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:ord="urn:contoso:orders">
                  <s:Body><ord:SubmitOrderResponse><ord:confirmation-code>X</ord:confirmation-code><ord:accepted>true</ord:accepted></ord:SubmitOrderResponse></s:Body>
                </s:Envelope>
                """;
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateXmlResponse(soap12SentToSoap11, "text/xml")));

            const string wrongBodyNs = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:other="urn:evil" xmlns:ord="urn:contoso:orders">
                  <other:Body><ord:SubmitOrderResponse><ord:confirmation-code>X</ord:confirmation-code><ord:accepted>true</ord:accepted></ord:SubmitOrderResponse></other:Body>
                </s:Envelope>
                """;
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateXmlResponse(wrongBodyNs, "text/xml")));

            const string duplicateBody = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:ord="urn:contoso:orders">
                  <s:Body><ord:SubmitOrderResponse><ord:confirmation-code>X</ord:confirmation-code><ord:accepted>true</ord:accepted></ord:SubmitOrderResponse></s:Body>
                  <s:Body><ord:SubmitOrderResponse><ord:confirmation-code>Y</ord:confirmation-code><ord:accepted>false</ord:accepted></ord:SubmitOrderResponse></s:Body>
                </s:Envelope>
                """;
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateXmlResponse(duplicateBody, "text/xml")));

            const string duplicateHeader = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:ord="urn:contoso:orders">
                  <s:Header/>
                  <s:Header/>
                  <s:Body><ord:SubmitOrderResponse><ord:confirmation-code>X</ord:confirmation-code><ord:accepted>true</ord:accepted></ord:SubmitOrderResponse></s:Body>
                </s:Envelope>
                """;
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateXmlResponse(duplicateHeader, "text/xml")));

            const string headerAfterBody = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:ord="urn:contoso:orders">
                  <s:Body><ord:SubmitOrderResponse><ord:confirmation-code>X</ord:confirmation-code><ord:accepted>true</ord:accepted></ord:SubmitOrderResponse></s:Body>
                  <s:Header/>
                </s:Envelope>
                """;
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateXmlResponse(headerAfterBody, "text/xml")));

            // (d) SOAP 1.1 mustUnderstand="1" (including when attribute precedes xmlns:s) and mustUnderstand="false" (invalid in SOAP 1.1) rejected.
            const string mustUnderstandAttrOrder11 = """
                <Envelope xmlns="http://schemas.xmlsoap.org/soap/envelope/" xmlns:ord="urn:contoso:orders">
                  <Header>
                    <ext:Auth xmlns:ext="urn:ext" s:mustUnderstand="1" xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"/>
                  </Header>
                  <Body><ord:SubmitOrderResponse><ord:confirmation-code>X</ord:confirmation-code><ord:accepted>true</ord:accepted></ord:SubmitOrderResponse></Body>
                </Envelope>
                """;
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateXmlResponse(mustUnderstandAttrOrder11, "text/xml")));

            const string mustUnderstandFalseInSoap11 = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" xmlns:ord="urn:contoso:orders">
                  <s:Header><ext:Auth xmlns:ext="urn:ext" s:mustUnderstand="false"/></s:Header>
                  <s:Body><ord:SubmitOrderResponse><ord:confirmation-code>X</ord:confirmation-code><ord:accepted>true</ord:accepted></ord:SubmitOrderResponse></s:Body>
                </s:Envelope>
                """;
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateXmlResponse(mustUnderstandFalseInSoap11, "text/xml")));

            // (e) HTTP 200 SOAP Fault throws InvalidOperationException; HTTP 500 throws HttpRequestException.
            const string soap11Fault = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
                  <s:Body><s:Fault><faultcode>s:Server</faultcode><faultstring>Boom</faultstring></s:Fault></s:Body>
                </s:Envelope>
                """;
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateXmlResponse(soap11Fault, "text/xml", HttpStatusCode.OK)));
            await Should.ThrowAsync<HttpRequestException>(() =>
                InvokeClientAsync(client11Type, submitMethod, req11, _ => CreateXmlResponse(soap11Fault, "text/xml", HttpStatusCode.InternalServerError)));

            // SOAP 1.2 runtime checks
            using var ms12 = new MemoryStream(asm12Bytes);
            Assembly asm12 = alc.LoadFromStream(ms12);
            Type client12Type = asm12.GetType("Contoso.Runtime.Soap12.EchoServiceClient", throwOnError: true)!;
            Type req12Type = asm12.GetType("Contoso.Runtime.Soap12.Ping", throwOnError: true)!;
            MethodInfo echoMethod = client12Type.GetMethod("EchoAsync")!;

            object req12 = Activator.CreateInstance(req12Type)!;
            req12Type.GetProperty("Payload")!.SetValue(req12, "hello");

            // Valid SOAP 1.2 with inherited namespace on <s:Body> and mustUnderstand="false" / "0"
            const string validSoap12 = """
                <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope">
                  <s:Header>
                    <ext:OptA xmlns:ext="urn:ext" s:mustUnderstand="false"/>
                    <ext:OptB xmlns:ext="urn:ext" s:mustUnderstand="0"/>
                    <ext:OptC xmlns:ext="urn:ext" xmlns="http://www.w3.org/2003/05/soap-envelope" mustUnderstand="true"/>
                  </s:Header>
                  <s:Body xmlns:v2="urn:contoso:v2">
                    <v2:Pong><v2:echo>hello-back</v2:echo></v2:Pong>
                  </s:Body>
                </s:Envelope>
                """;
            object resp12 = await InvokeClientAsync(client12Type, echoMethod, req12, _ => CreateXmlResponse(validSoap12, "application/soap+xml"));
            resp12.GetType().GetProperty("Echo")!.GetValue(resp12).ShouldBe("hello-back");

            // SOAP 1.2 mustUnderstand="true" (appearing before xmlns:s) rejected
            const string mustUnderstandTrue12 = """
                <Envelope xmlns="http://www.w3.org/2003/05/soap-envelope">
                  <Header>
                    <ext:Must xmlns:ext="urn:ext" s:mustUnderstand="true" xmlns:s="http://www.w3.org/2003/05/soap-envelope"/>
                  </Header>
                  <Body xmlns:v2="urn:contoso:v2"><v2:Pong><v2:echo>nope</v2:echo></v2:Pong></Body>
                </Envelope>
                """;
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client12Type, echoMethod, req12, _ => CreateXmlResponse(mustUnderstandTrue12, "application/soap+xml")));

            // SOAP 1.2 HTTP 200 Fault rejected
            const string soap12Fault = """
                <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope">
                  <s:Body><s:Fault><s:Code><s:Value>s:Receiver</s:Value></s:Code></s:Fault></s:Body>
                </s:Envelope>
                """;
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client12Type, echoMethod, req12, _ => CreateXmlResponse(soap12Fault, "application/soap+xml", HttpStatusCode.OK)));

            // SOAP 1.2 chunked oversized response rejected
            await Should.ThrowAsync<InvalidOperationException>(() =>
                InvokeClientAsync(client12Type, echoMethod, req12, _ => CreateChunkedXmlResponse(validSoap12, "application/soap+xml"), maxResponseBytes: 64));
        }
        finally
        {
            alc.Unload();
        }
    }

    private static async Task<object> InvokeClientAsync(
        Type clientType,
        MethodInfo method,
        object request,
        Func<HttpRequestMessage, HttpResponseMessage> responder,
        int? maxResponseBytes = null)
    {
        using var handler = new StubHttpMessageHandler(responder);
        using var httpClient = new HttpClient(handler);
        object client = maxResponseBytes is int limit
            ? Activator.CreateInstance(clientType, httpClient, null, null, limit)!
            : Activator.CreateInstance(clientType, httpClient, null, null, 16 * 1024 * 1024)!;

        Task task = (Task)method.Invoke(client, [request, CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    private static HttpResponseMessage CreateXmlResponse(string xml, string mediaType, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(statusCode)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(xml)),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType) { CharSet = "utf-8" };
        return response;
    }

    private static HttpResponseMessage CreateChunkedXmlResponse(string xml, string mediaType)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new NonSeekableMemoryStream(Encoding.UTF8.GetBytes(xml))),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType) { CharSet = "utf-8" };
        return response;
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class NonSeekableMemoryStream(byte[] data) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int remaining = data.Length - _pos;
            if (remaining <= 0)
                return 0;
            int toCopy = Math.Min(remaining, Math.Min(count, 17));
            Buffer.BlockCopy(data, _pos, buffer, offset, toCopy);
            _pos += toCopy;
            return toCopy;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
