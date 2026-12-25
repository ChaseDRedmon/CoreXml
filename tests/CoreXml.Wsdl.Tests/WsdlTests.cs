using System.Text;
using CoreXml.Catalogs;
using CoreXml.Wsdl;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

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

    [Fact]
    public void Wsdl11_offline_catalog_parses_compiles_xsd_and_emits_compilable_csharp()
    {
        CatalogRestrictedResolver resolver = CreateVirtualResolver();
        Wsdl11Document doc = Wsdl11Document.Parse(RootWsdl11, new WsdlParseOptions { Resolver = resolver });

        Assert.Equal("OrderService", doc.Name);
        Assert.Equal("urn:contoso:orders:service", doc.TargetNamespace);
        Assert.Single(doc.PortTypes);
        Assert.Single(doc.Bindings);
        Assert.Equal(WsdlBindingStyle.Document, doc.Bindings[0].Style);
        Assert.Equal(WsdlSoapVersion.Soap11, doc.Bindings[0].SoapVersion);
        Assert.NotNull(doc.CompiledSchema);

        WsdlGeneratedSource generated = WsdlCodeGenerator.Generate(doc, new WsdlCodeGenerationOptions { Namespace = "Contoso.Orders.Client" });
        Assert.Contains("XmlSerializerContext", generated.SourceCode, StringComparison.Ordinal);
        Assert.Contains("public partial class OrderRequest", generated.SourceCode, StringComparison.Ordinal);
        Assert.Contains("ClassValue", generated.SourceCode, StringComparison.Ordinal); // sanitized keyword enum member
        Assert.Contains("SubmitOrderAsync", generated.SourceCode, StringComparison.Ordinal);

        AssertCompilesWithoutWarnings(generated);
    }

    [Fact]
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

        WsdlException encEx = Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(rpcEncoded));
        Assert.Equal(WsdlFailureKind.RpcEncodedProhibited, encEx.FailureKind);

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
        WsdlException docEncEx = Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(docEncoded));
        Assert.Equal(WsdlFailureKind.RpcEncodedProhibited, docEncEx.FailureKind);

        // No resolver -> external import refused fail-closed
        WsdlException extEx = Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(RootWsdl11));
        Assert.Equal(WsdlFailureKind.ExternalResolutionFailed, extEx.FailureKind);

        // DTD refused
        WsdlException dtdEx = Assert.Throws<WsdlException>(
            () => Wsdl11Document.Parse("<!DOCTYPE defs [<!ENTITY x 'boom'>]><wsdl:definitions xmlns:wsdl=\"http://schemas.xmlsoap.org/wsdl/\"/>"));
        Assert.Equal(WsdlFailureKind.DtdProhibited, dtdEx.FailureKind);
    }

    [Fact]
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

        WsdlException ex = Assert.Throws<WsdlException>(
            () => Wsdl11Document.Parse(cycleWsdl, new WsdlParseOptions { Resolver = resolver }, "http://example.invalid/wsdl/messages.wsdl"));
        Assert.Equal(WsdlFailureKind.CyclicImport, ex.FailureKind);
    }

    [Fact]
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
        Assert.Single(doc.Interfaces);
        Assert.Equal(WsdlSoapVersion.Soap12, doc.Bindings[0].SoapVersion);
        WsdlGeneratedSource generated = WsdlCodeGenerator.Generate(doc);
        AssertCompilesWithoutWarnings(generated);

        const string rpcWsdl20 = """
            <wsdl:description xmlns:wsdl="http://www.w3.org/ns/wsdl" targetNamespace="urn:rpc20">
              <wsdl:interface name="I">
                <wsdl:operation name="Op" style="http://www.w3.org/ns/wsdl/style/rpc"/>
              </wsdl:interface>
            </wsdl:description>
            """;
        WsdlException ex = Assert.Throws<WsdlException>(() => Wsdl20Document.Parse(rpcWsdl20));
        Assert.Equal(WsdlFailureKind.UnsupportedBindingStyle, ex.FailureKind);
    }

    [Fact]
    public void Identifier_sanitizer_blocks_code_injection_and_handles_collisions()
    {
        Assert.Equal("ClassValue", WsdlIdentifierSanitizer.SanitizePascalCase("class"));
        Assert.Equal("_123Name", WsdlIdentifierSanitizer.SanitizePascalCase("123-name"));
        Assert.Equal("EvilSystemDiagnosticsProcessStartCalc", WsdlIdentifierSanitizer.SanitizePascalCase("evil\"); System.Diagnostics.Process.Start(\"calc\"); //"));
        Assert.Equal("\"a\\\"b\\nc\\u202E\"", WsdlIdentifierSanitizer.EscapeStringLiteral("a\"b\nc\u202E"));

        var used = new HashSet<string>(StringComparer.Ordinal);
        Assert.Equal("Item", WsdlIdentifierSanitizer.MakeUnique("Item", used));
        Assert.Equal("Item_2", WsdlIdentifierSanitizer.MakeUnique("Item", used));
        Assert.Equal("OrderMember", WsdlIdentifierSanitizer.MakeUnique("Order", used, enclosingTypeName: "Order"));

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

        var refs = new List<MetadataReference>();
        string trusted = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        foreach (string path in trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (File.Exists(path))
                refs.Add(MetadataReference.CreateFromFile(path));
        }

        var compilation = CSharpCompilation.Create(
            "WsdlGeneratedProbe",
            [tree, stubTree],
            refs,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error));

        using var ms = new MemoryStream();
        EmitResult result = compilation.Emit(ms);
        Assert.True(
            result.Success,
            "Generated WSDL C# failed clean compilation:" + Environment.NewLine +
            string.Join(Environment.NewLine, result.Diagnostics) + Environment.NewLine +
            "--- SOURCE ---" + Environment.NewLine + generated.SourceCode);
    }

    [Fact]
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
        Assert.Equal(WsdlFailureKind.InvalidDocument, Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(dupBinding)).FailureKind);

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
        Assert.Equal(WsdlFailureKind.InvalidDocument, Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(dupOpOverride)).FailureKind);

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
        Assert.Equal(WsdlFailureKind.UnsupportedBindingStyle, Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(opRpcLiteral)).FailureKind);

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
        Assert.Equal(WsdlFailureKind.RpcEncodedProhibited, Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(dupBodyOverride)).FailureKind);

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
        Assert.Equal(WsdlFailureKind.RpcEncodedProhibited, Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(headerEncoded)).FailureKind);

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
        Assert.Equal(WsdlFailureKind.RpcEncodedProhibited, Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(faultEncodingStyle)).FailureKind);

        const string lateRpcBinding = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/" xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/" xmlns:tns="urn:t" targetNamespace="urn:t">
              <wsdl:portType name="P"><wsdl:operation name="Op"/></wsdl:portType>
              <wsdl:binding name="B" type="tns:P">
                <wsdl:operation name="Op"><wsdl:input><soap:body use="literal"/></wsdl:input></wsdl:operation>
                <soap:binding style="rpc" transport="http://schemas.xmlsoap.org/soap/http"/>
              </wsdl:binding>
            </wsdl:definitions>
            """;
        Assert.Equal(WsdlFailureKind.UnsupportedBindingStyle, Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(lateRpcBinding)).FailureKind);
    }

    [Fact]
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
        Assert.NotNull(shadowed.CompiledSchema);
        Assert.Single(shadowed.PortTypes);
        Assert.Equal("RealPT", shadowed.PortTypes[0].Name);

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
        Assert.Equal(4, multi.Schemas.Count);

        // WSDL 2.0 DTD refusal and unknown child skipping.
        Assert.Equal(
            WsdlFailureKind.DtdProhibited,
            Assert.Throws<WsdlException>(() => Wsdl20Document.Parse("<!DOCTYPE d [<!ENTITY x 'y'>]><wsdl:description xmlns:wsdl=\"http://www.w3.org/ns/wsdl\"/>")).FailureKind);

        const string wsdl20WithExt = """
            <wsdl:description xmlns:wsdl="http://www.w3.org/ns/wsdl" xmlns:ext="urn:ext" targetNamespace="urn:v2">
              <ext:Custom><wsdl:interface name="Fake"/></ext:Custom>
              <wsdl:interface name="Real"><wsdl:operation name="Op"/></wsdl:interface>
            </wsdl:description>
            """;
        Wsdl20Document w2 = Wsdl20Document.Parse(wsdl20WithExt);
        Assert.Single(w2.Interfaces);
        Assert.Equal("Real", w2.Interfaces[0].Name);
    }

    [Fact]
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
        WsdlException ex11 = Assert.Throws<WsdlException>(() => Wsdl11Document.ParseFromCatalog("service11.wsdl", resolver));
        Assert.Equal(WsdlFailureKind.ExternalResolutionFailed, ex11.FailureKind);
        Assert.Equal(["missing/s11.wsdl"], requestedKeys);

        // WSDL 1.1 ParseFromCatalog: NotMapped falls through to <system>
        requestedKeys.Clear();
        Wsdl11Document ok11 = Wsdl11Document.ParseFromCatalog("sys-only11.wsdl", resolver);
        Assert.Equal("urn:ok11", ok11.TargetNamespace);
        Assert.Equal(["fallback/ok11.wsdl"], requestedKeys);

        // WSDL 2.0 ParseFromCatalog: MappedNotFound fails closed without <system> or direct ResolveResource fallback
        requestedKeys.Clear();
        WsdlException ex20 = Assert.Throws<WsdlException>(() => Wsdl20Document.ParseFromCatalog("service20.wsdl", resolver));
        Assert.Equal(WsdlFailureKind.ExternalResolutionFailed, ex20.FailureKind);
        Assert.Equal(["missing/s20.wsdl"], requestedKeys);

        // WSDL 2.0 ParseFromCatalog: NotMapped falls through to <system>
        requestedKeys.Clear();
        Wsdl20Document ok20 = Wsdl20Document.ParseFromCatalog("sys-only20.wsdl", resolver);
        Assert.Equal("urn:ok20", ok20.TargetNamespace);
        Assert.Equal(["fallback/ok20.wsdl"], requestedKeys);

        // WSDL 1.1 <wsdl:import>: MappedNotFound fails closed without <system> or direct ResolveResource fallback
        requestedKeys.Clear();
        WsdlException impEx = Assert.Throws<WsdlException>(() =>
            Wsdl11Document.Parse(rootWithImport, new WsdlParseOptions { Resolver = resolver }, "base/root.wsdl"));
        Assert.Equal(WsdlFailureKind.ExternalResolutionFailed, impEx.FailureKind);
        Assert.Equal(["missing/imp.wsdl"], requestedKeys);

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
        WsdlException xsdEx = Assert.Throws<WsdlException>(() =>
            Wsdl11Document.Parse(rootWithMissingSchema, new WsdlParseOptions { Resolver = xsdResolver }));
        Assert.Equal(WsdlFailureKind.SchemaCompilationFailed, xsdEx.FailureKind);
        Assert.DoesNotContain("fallback/x.xsd", xsdRequested, StringComparer.Ordinal);
        Assert.Contains("missing/x.xsd", xsdRequested, StringComparer.Ordinal);
    }

    [Fact]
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

        WsdlException travEx = Assert.Throws<WsdlException>(() =>
            Wsdl11Document.Parse(wsdlWithTraversal, new WsdlParseOptions { Resolver = virtualResolver, CompileSchemas = false }, "sub/service.wsdl"));
        Assert.Equal(WsdlFailureKind.ExternalResolutionFailed, travEx.FailureKind);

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
        WsdlException redefEx = Assert.Throws<WsdlException>(() =>
            Wsdl11Document.Parse(wsdlWithRedefine, new WsdlParseOptions { Resolver = virtualResolver, CompileSchemas = false }));
        Assert.Equal(WsdlFailureKind.SchemaCompilationFailed, redefEx.FailureKind);

        // Also rejected when Resolver is null (default) or MaxImportDepth == 1, across WSDL 1.1 and WSDL 2.0
        Assert.Equal(
            WsdlFailureKind.SchemaCompilationFailed,
            Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(wsdlWithRedefine, new WsdlParseOptions { CompileSchemas = false })).FailureKind);
        Assert.Equal(
            WsdlFailureKind.SchemaCompilationFailed,
            Assert.Throws<WsdlException>(() => Wsdl11Document.Parse(wsdlWithRedefine, new WsdlParseOptions { Resolver = virtualResolver, CompileSchemas = false, MaxImportDepth = 1 })).FailureKind);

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
        Assert.Equal(
            WsdlFailureKind.SchemaCompilationFailed,
            Assert.Throws<WsdlException>(() => Wsdl20Document.Parse(wsdl20WithRedefine, new WsdlParseOptions { CompileSchemas = false })).FailureKind);
    }
}
