using System.Text;
using CoreXml.Catalogs;
using CoreXml.Wsdl;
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
                  <soap:operation soapAction="urn:evil&quot;); /* */"/>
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
        CSharpSyntaxTree tree = (CSharpSyntaxTree)CSharpSyntaxTree.ParseText(
            generated.SourceCode,
            new CSharpParseOptions(LanguageVersion.Latest));

        // Provide the Default static singleton and GetTypeInfo override that CoreXml.SourceGeneration emits on the partial context.
        string contextStub = $$"""
            #nullable enable
            using System;
            using CoreXml.Serialization.Metadata;
            namespace {{generated.Namespace}};
            public sealed partial class {{generated.ContextTypeName}}
            {
                public static {{generated.ContextTypeName}} Default { get; } = null!;
                public override XmlTypeInfo? GetTypeInfo(Type type) => null;
            }
            """;
        CSharpSyntaxTree stubTree = (CSharpSyntaxTree)CSharpSyntaxTree.ParseText(
            contextStub,
            new CSharpParseOptions(LanguageVersion.Latest));

        var compilation = CSharpCompilation.Create(
            "WsdlGeneratedProbe",
            [tree, stubTree],
            RoslynTestReferences.Full,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error));

        using var ms = new MemoryStream();
        EmitResult result = compilation.Emit(ms);
        result.Success.ShouldBeTrue(            "Generated WSDL C# failed clean compilation:" + Environment.NewLine +
            string.Join(Environment.NewLine, result.Diagnostics) + Environment.NewLine +
            "--- SOURCE ---" + Environment.NewLine + generated.SourceCode);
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
}
