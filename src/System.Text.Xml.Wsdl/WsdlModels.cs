using System.Text.Xml.Catalogs;
using System.Text.Xml.Schema;

namespace System.Text.Xml.Wsdl;

/// <summary>Protocol namespace constants for WSDL 1.1, WSDL 2.0, SOAP, and XML Schema.</summary>
public static class WsdlNamespaces
{
    /// <summary>The WSDL 1.1 XML namespace URI.</summary>
    public const string Wsdl11 = "http://schemas.xmlsoap.org/wsdl/";

    /// <summary>The WSDL 1.1 SOAP 1.1 binding namespace URI.</summary>
    public const string Wsdl11Soap11 = "http://schemas.xmlsoap.org/wsdl/soap/";

    /// <summary>The WSDL 1.1 SOAP 1.2 binding namespace URI.</summary>
    public const string Wsdl11Soap12 = "http://schemas.xmlsoap.org/wsdl/soap12/";

    /// <summary>The SOAP 1.1 encoding namespace URI (rejected by default).</summary>
    public const string Soap11Encoding = "http://schemas.xmlsoap.org/soap/encoding/";

    /// <summary>The SOAP 1.1 HTTP transport URI.</summary>
    public const string SoapHttpTransport = "http://schemas.xmlsoap.org/soap/http";

    /// <summary>The SOAP 1.1 envelope namespace URI.</summary>
    public const string Soap11Envelope = "http://schemas.xmlsoap.org/soap/envelope/";

    /// <summary>The SOAP 1.2 envelope namespace URI.</summary>
    public const string Soap12Envelope = "http://www.w3.org/2003/05/soap-envelope";

    /// <summary>The WSDL 2.0 Core XML namespace URI.</summary>
    public const string Wsdl20 = "http://www.w3.org/ns/wsdl";

    /// <summary>The WSDL 2.0 SOAP binding namespace URI.</summary>
    public const string Wsdl20Soap = "http://www.w3.org/ns/wsdl/soap";

    /// <summary>The WSDL 2.0 RPC operation style URI.</summary>
    public const string Wsdl20RpcStyle = "http://www.w3.org/ns/wsdl/style/rpc";

    /// <summary>The W3C XML Schema namespace URI.</summary>
    public const string XmlSchema = "http://www.w3.org/2001/XMLSchema";
}

/// <summary>Categorizes failures produced by WSDL parsers and code generation.</summary>
public enum WsdlFailureKind
{
    /// <summary>No specific failure kind.</summary>
    None = 0,

    /// <summary>Malformed XML or invalid WSDL syntax.</summary>
    SyntaxError = 1,

    /// <summary>A DTD declaration or entity expansion attempt was rejected.</summary>
    DtdProhibited = 2,

    /// <summary>A configured byte, depth, import, or operation limit was exceeded.</summary>
    LimitExceeded = 3,

    /// <summary>External import/include resolution failed or was prohibited because no catalog resolver was provided.</summary>
    ExternalResolutionFailed = 4,

    /// <summary>An RPC/Encoded binding or SOAP encoding style was rejected fail-closed.</summary>
    RpcEncodedProhibited = 5,

    /// <summary>A non-Document/Literal binding style was rejected.</summary>
    UnsupportedBindingStyle = 6,

    /// <summary>A cyclic WSDL import or include was detected.</summary>
    CyclicImport = 7,

    /// <summary>Inline or catalog-resolved XSD schema compilation failed.</summary>
    SchemaCompilationFailed = 8,

    /// <summary>The WSDL structure violated required constraints.</summary>
    InvalidDocument = 9,
}

/// <summary>Exception thrown when parsing, validating, or generating code from WSDL documents fails.</summary>
public sealed class WsdlException : InvalidOperationException
{
    /// <summary>Initializes a new <see cref="WsdlException"/>.</summary>
    public WsdlException(
        string message,
        WsdlFailureKind failureKind = WsdlFailureKind.None,
        string? documentUri = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
        DocumentUri = documentUri;
    }

    /// <summary>Gets the failure category.</summary>
    public WsdlFailureKind FailureKind { get; }

    /// <summary>Gets the URI or virtual key of the WSDL document associated with the error, if known.</summary>
    public string? DocumentUri { get; }
}

/// <summary>Represents a qualified XML name referenced within a WSDL document.</summary>
public readonly record struct WsdlQName(string NamespaceUri, string LocalName)
{
    /// <summary>Gets whether this name is empty.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(LocalName);
}

/// <summary>SOAP version detected on a WSDL binding.</summary>
public enum WsdlSoapVersion
{
    /// <summary>SOAP 1.1.</summary>
    Soap11 = 1,

    /// <summary>SOAP 1.2.</summary>
    Soap12 = 2,
}

/// <summary>WSDL 1.1 binding style.</summary>
public enum WsdlBindingStyle
{
    /// <summary>Document style (default).</summary>
    Document = 0,

    /// <summary>RPC style.</summary>
    Rpc = 1,
}

/// <summary>WSDL 1.1 SOAP body encoding use.</summary>
public enum WsdlBodyUse
{
    /// <summary>Literal XML Schema use (default).</summary>
    Literal = 0,

    /// <summary>SOAP Section 5 encoded use (rejected by default).</summary>
    Encoded = 1,
}

/// <summary>Security and resource options for offline WSDL 1.1 and WSDL 2.0 parsing.</summary>
public sealed class WsdlParseOptions
{
    /// <summary>Gets or sets the optional catalog-restricted resolver used for all imports, includes, and external schemas.</summary>
    public CatalogRestrictedResolver? Resolver { get; set; }

    /// <summary>Gets or sets whether to allow RPC/Encoded bindings during parsing (default <see langword="false"/>; fail-closed).</summary>
    public bool AllowRpcEncoded { get; set; }

    /// <summary>Gets or sets whether to allow RPC/Literal bindings during parsing (default <see langword="false"/>).</summary>
    public bool AllowRpcLiteral { get; set; }

    /// <summary>Gets or sets whether to compile embedded and catalog-resolved XSD 1.0 schemas via <see cref="XmlSchemaSet"/> (default <see langword="true"/>).</summary>
    public bool CompileSchemas { get; set; } = true;

    /// <summary>Gets or sets the maximum byte size of any single WSDL or schema document (default 16 MiB).</summary>
    public long MaxDocumentBytes { get; set; } = 16L * 1024 * 1024;

    /// <summary>Gets or sets the maximum cumulative byte size across imported documents (default 64 MiB).</summary>
    public long MaxTotalBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Gets or sets the maximum XML element depth (default 64).</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum import/include recursion depth (default 16).</summary>
    public int MaxImportDepth { get; set; } = 16;

    /// <summary>Gets or sets the maximum number of WSDL documents parsed per root call (default 64).</summary>
    public int MaxDocuments { get; set; } = 64;

    /// <summary>Gets or sets the maximum number of operations permitted across a WSDL graph (default 1,024).</summary>
    public int MaxOperations { get; set; } = 1_024;

    internal WsdlParseOptions ValidateAndClone()
    {
        if (MaxDocumentBytes <= 0 || MaxTotalBytes <= 0 || MaxDepth <= 0 || MaxImportDepth <= 0 || MaxDocuments <= 0 || MaxOperations <= 0)
            throw new WsdlException("WsdlParseOptions limits must all be positive.", WsdlFailureKind.LimitExceeded);

        return new WsdlParseOptions
        {
            Resolver = Resolver,
            AllowRpcEncoded = AllowRpcEncoded,
            AllowRpcLiteral = AllowRpcLiteral,
            CompileSchemas = CompileSchemas,
            MaxDocumentBytes = MaxDocumentBytes,
            MaxTotalBytes = MaxTotalBytes,
            MaxDepth = MaxDepth,
            MaxImportDepth = MaxImportDepth,
            MaxDocuments = MaxDocuments,
            MaxOperations = MaxOperations,
        };
    }
}

/// <summary>Captures an embedded or catalog-resolved XML Schema document inside a WSDL.</summary>
public sealed class WsdlSchemaDocument
{
    /// <summary>Initializes a new <see cref="WsdlSchemaDocument"/>.</summary>
    public WsdlSchemaDocument(string? targetNamespace, string? sourceUri, ReadOnlyMemory<byte> utf8Xml)
    {
        TargetNamespace = targetNamespace;
        SourceUri = sourceUri;
        Utf8Xml = utf8Xml;
    }

    /// <summary>Gets the schema target namespace, if declared.</summary>
    public string? TargetNamespace { get; }

    /// <summary>Gets the owning document URI or virtual key, if known.</summary>
    public string? SourceUri { get; }

    /// <summary>Gets the standalone UTF-8 XML bytes of the schema.</summary>
    public ReadOnlyMemory<byte> Utf8Xml { get; }
}

/// <summary>WSDL 1.1 <c>import</c> declaration.</summary>
public sealed record Wsdl11Import(string? Namespace, string Location);

/// <summary>WSDL 1.1 message <c>part</c> definition.</summary>
public sealed record Wsdl11MessagePart(string Name, WsdlQName Element, WsdlQName Type);

/// <summary>WSDL 1.1 <c>message</c> definition.</summary>
public sealed record Wsdl11Message(string Name, string NamespaceUri, IReadOnlyList<Wsdl11MessagePart> Parts);

/// <summary>WSDL 1.1 fault message reference on a <c>portType</c> operation.</summary>
public sealed record Wsdl11FaultRef(string Name, WsdlQName Message);

/// <summary>WSDL 1.1 <c>portType</c> operation definition.</summary>
public sealed record Wsdl11Operation(
    string Name,
    WsdlQName InputMessage,
    WsdlQName OutputMessage,
    IReadOnlyList<Wsdl11FaultRef> Faults);

/// <summary>WSDL 1.1 <c>portType</c> definition.</summary>
public sealed record Wsdl11PortType(string Name, string NamespaceUri, IReadOnlyList<Wsdl11Operation> Operations);

/// <summary>WSDL 1.1 bound SOAP operation metadata.</summary>
public sealed record Wsdl11BindingOperation(
    string Name,
    string? SoapAction,
    WsdlBindingStyle Style,
    WsdlBodyUse InputUse,
    WsdlBodyUse OutputUse,
    string? InputEncodingStyle,
    string? OutputEncodingStyle,
    IReadOnlyList<string> FaultNames);

/// <summary>WSDL 1.1 <c>binding</c> definition.</summary>
public sealed record Wsdl11Binding(
    string Name,
    string NamespaceUri,
    WsdlQName PortType,
    WsdlSoapVersion SoapVersion,
    WsdlBindingStyle Style,
    string? Transport,
    IReadOnlyList<Wsdl11BindingOperation> Operations);

/// <summary>WSDL 1.1 service <c>port</c> definition.</summary>
public sealed record Wsdl11Port(string Name, WsdlQName Binding, WsdlSoapVersion SoapVersion, string? Address);

/// <summary>WSDL 1.1 <c>service</c> definition.</summary>
public sealed record Wsdl11Service(string Name, string NamespaceUri, IReadOnlyList<Wsdl11Port> Ports);

/// <summary>Parsed WSDL 1.1 document graph with optional compiled XSD 1.0 schema.</summary>
public sealed class Wsdl11Document
{
    internal Wsdl11Document(
        string? name,
        string targetNamespace,
        string? documentUri,
        IReadOnlyList<Wsdl11Import> imports,
        IReadOnlyList<WsdlSchemaDocument> schemas,
        XmlCompiledSchema? compiledSchema,
        IReadOnlyList<Wsdl11Message> messages,
        IReadOnlyList<Wsdl11PortType> portTypes,
        IReadOnlyList<Wsdl11Binding> bindings,
        IReadOnlyList<Wsdl11Service> services)
    {
        Name = name;
        TargetNamespace = targetNamespace;
        DocumentUri = documentUri;
        Imports = imports;
        Schemas = schemas;
        CompiledSchema = compiledSchema;
        Messages = messages;
        PortTypes = portTypes;
        Bindings = bindings;
        Services = services;
    }

    /// <summary>Gets the optional definitions <c>name</c> attribute.</summary>
    public string? Name { get; }

    /// <summary>Gets the WSDL target namespace.</summary>
    public string TargetNamespace { get; }

    /// <summary>Gets the root document URI or virtual key, if supplied.</summary>
    public string? DocumentUri { get; }

    /// <summary>Gets declared WSDL 1.1 imports.</summary>
    public IReadOnlyList<Wsdl11Import> Imports { get; }

    /// <summary>Gets embedded and catalog-imported XML Schema documents.</summary>
    public IReadOnlyList<WsdlSchemaDocument> Schemas { get; }

    /// <summary>Gets the compiled XSD 1.0 schema when compilation is enabled and schemas are present.</summary>
    public XmlCompiledSchema? CompiledSchema { get; }

    /// <summary>Gets parsed WSDL 1.1 messages.</summary>
    public IReadOnlyList<Wsdl11Message> Messages { get; }

    /// <summary>Gets parsed WSDL 1.1 portTypes.</summary>
    public IReadOnlyList<Wsdl11PortType> PortTypes { get; }

    /// <summary>Gets parsed WSDL 1.1 SOAP bindings.</summary>
    public IReadOnlyList<Wsdl11Binding> Bindings { get; }

    /// <summary>Gets parsed WSDL 1.1 services.</summary>
    public IReadOnlyList<Wsdl11Service> Services { get; }

    /// <summary>Parses a WSDL 1.1 document from UTF-8 bytes using offline-only catalog resolution.</summary>
    public static Wsdl11Document Parse(ReadOnlySpan<byte> utf8Wsdl, WsdlParseOptions? options = null, string? documentUri = null)
        => Wsdl11Parser.Parse(utf8Wsdl, options, documentUri);

    /// <summary>Parses a WSDL 1.1 document from XML text using offline-only catalog resolution.</summary>
    public static Wsdl11Document Parse(string wsdlXml, WsdlParseOptions? options = null, string? documentUri = null)
        => Wsdl11Parser.Parse(wsdlXml, options, documentUri);

    /// <summary>Loads and parses a WSDL 1.1 document directly from a <see cref="CatalogRestrictedResolver"/>.</summary>
    public static Wsdl11Document ParseFromCatalog(string wsdlUri, CatalogRestrictedResolver resolver, WsdlParseOptions? options = null)
        => Wsdl11Parser.ParseFromCatalog(wsdlUri, resolver, options);
}

/// <summary>WSDL 2.0 interface fault definition.</summary>
public sealed record Wsdl20Fault(string Name, WsdlQName Element);

/// <summary>WSDL 2.0 interface operation definition.</summary>
public sealed record Wsdl20Operation(
    string Name,
    string? Pattern,
    string? Style,
    WsdlQName InputElement,
    WsdlQName OutputElement,
    IReadOnlyList<WsdlQName> InFaultRefs,
    IReadOnlyList<WsdlQName> OutFaultRefs);

/// <summary>WSDL 2.0 <c>interface</c> definition.</summary>
public sealed record Wsdl20Interface(
    string Name,
    string NamespaceUri,
    IReadOnlyList<WsdlQName> Extends,
    IReadOnlyList<Wsdl20Fault> Faults,
    IReadOnlyList<Wsdl20Operation> Operations);

/// <summary>WSDL 2.0 bound operation definition.</summary>
public sealed record Wsdl20BindingOperation(WsdlQName OperationRef, string? SoapAction, string? SoapMep);

/// <summary>WSDL 2.0 <c>binding</c> definition.</summary>
public sealed record Wsdl20Binding(
    string Name,
    string NamespaceUri,
    WsdlQName InterfaceRef,
    string? BindingType,
    WsdlSoapVersion SoapVersion,
    string? SoapProtocol,
    IReadOnlyList<Wsdl20BindingOperation> Operations);

/// <summary>WSDL 2.0 service <c>endpoint</c> definition.</summary>
public sealed record Wsdl20Endpoint(string Name, WsdlQName BindingRef, string? Address);

/// <summary>WSDL 2.0 <c>service</c> definition.</summary>
public sealed record Wsdl20Service(string Name, string NamespaceUri, WsdlQName InterfaceRef, IReadOnlyList<Wsdl20Endpoint> Endpoints);

/// <summary>Parsed WSDL 2.0 document graph with optional compiled XSD 1.0 schema.</summary>
public sealed class Wsdl20Document
{
    internal Wsdl20Document(
        string targetNamespace,
        string? documentUri,
        IReadOnlyList<WsdlSchemaDocument> schemas,
        XmlCompiledSchema? compiledSchema,
        IReadOnlyList<Wsdl20Interface> interfaces,
        IReadOnlyList<Wsdl20Binding> bindings,
        IReadOnlyList<Wsdl20Service> services)
    {
        TargetNamespace = targetNamespace;
        DocumentUri = documentUri;
        Schemas = schemas;
        CompiledSchema = compiledSchema;
        Interfaces = interfaces;
        Bindings = bindings;
        Services = services;
    }

    /// <summary>Gets the WSDL 2.0 target namespace.</summary>
    public string TargetNamespace { get; }

    /// <summary>Gets the root document URI or virtual key, if supplied.</summary>
    public string? DocumentUri { get; }

    /// <summary>Gets embedded and catalog-imported XML Schema documents.</summary>
    public IReadOnlyList<WsdlSchemaDocument> Schemas { get; }

    /// <summary>Gets the compiled XSD 1.0 schema when compilation is enabled and schemas are present.</summary>
    public XmlCompiledSchema? CompiledSchema { get; }

    /// <summary>Gets parsed WSDL 2.0 interfaces.</summary>
    public IReadOnlyList<Wsdl20Interface> Interfaces { get; }

    /// <summary>Gets parsed WSDL 2.0 bindings.</summary>
    public IReadOnlyList<Wsdl20Binding> Bindings { get; }

    /// <summary>Gets parsed WSDL 2.0 services.</summary>
    public IReadOnlyList<Wsdl20Service> Services { get; }

    /// <summary>Parses a WSDL 2.0 document from UTF-8 bytes using offline-only catalog resolution.</summary>
    public static Wsdl20Document Parse(ReadOnlySpan<byte> utf8Wsdl, WsdlParseOptions? options = null, string? documentUri = null)
        => Wsdl20Parser.Parse(utf8Wsdl, options, documentUri);

    /// <summary>Parses a WSDL 2.0 document from XML text using offline-only catalog resolution.</summary>
    public static Wsdl20Document Parse(string wsdlXml, WsdlParseOptions? options = null, string? documentUri = null)
        => Wsdl20Parser.Parse(wsdlXml, options, documentUri);

    /// <summary>Loads and parses a WSDL 2.0 document directly from a <see cref="CatalogRestrictedResolver"/>.</summary>
    public static Wsdl20Document ParseFromCatalog(string wsdlUri, CatalogRestrictedResolver resolver, WsdlParseOptions? options = null)
        => Wsdl20Parser.ParseFromCatalog(wsdlUri, resolver, options);
}
