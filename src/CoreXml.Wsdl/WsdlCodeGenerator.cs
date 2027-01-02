using System.Globalization;
using System.Text;

namespace CoreXml.Wsdl;

/// <summary>Configuration options for emitting AOT-ready C# DTOs, <c>XmlSerializerContext</c>, and client stubs from WSDL documents.</summary>
public sealed class WsdlCodeGenerationOptions
{
    /// <summary>Gets or sets the target C# namespace (derived from WSDL <c>targetNamespace</c> when <see langword="null"/>).</summary>
    public string? Namespace { get; set; }

    /// <summary>Gets or sets the base prefix for the generated <c>XmlSerializerContext</c> class name (optional).</summary>
    public string? ContextName { get; set; }

    /// <summary>Gets or sets whether to emit an <see cref="HttpClient"/>-backed SOAP client stub (default <see langword="true"/>).</summary>
    public bool EmitClientStub { get; set; } = true;
}

/// <summary>Generated C# source artifact produced by <see cref="WsdlCodeGenerator"/>.</summary>
public sealed class WsdlGeneratedSource
{
    /// <summary>Initializes a new <see cref="WsdlGeneratedSource"/>.</summary>
    public WsdlGeneratedSource(
        string sourceCode,
        string @namespace,
        string contextTypeName,
        IReadOnlyList<string> generatedTypes,
        IReadOnlyList<string> warnings)
    {
        SourceCode = sourceCode;
        Namespace = @namespace;
        ContextTypeName = contextTypeName;
        GeneratedTypes = generatedTypes;
        Warnings = warnings;
    }

    /// <summary>Gets the emitted C# source code.</summary>
    public string SourceCode { get; }

    /// <summary>Gets the sanitized C# namespace.</summary>
    public string Namespace { get; }

    /// <summary>Gets the emitted partial <c>XmlSerializerContext</c> class name.</summary>
    public string ContextTypeName { get; }

    /// <summary>Gets the sanitized DTO and enum type names emitted.</summary>
    public IReadOnlyList<string> GeneratedTypes { get; }

    /// <summary>Gets any non-fatal diagnostics recorded during code generation.</summary>
    public IReadOnlyList<string> Warnings { get; }
}

/// <summary>
/// Emits warning-free, NativeAOT-friendly C# DTOs, <c>XmlSerializerContext</c> registrations, and
/// Document/Literal <c>HttpClient</c> SOAP client stubs using <c>CoreXml.Serialization</c>,
/// <c>Utf8XmlWriter</c>, and <c>Utf8XmlReader</c>. Strictly sanitizes identifiers and escapes literals.
/// </summary>
public static class WsdlCodeGenerator
{
    /// <summary>Generates C# source code for a Document/Literal <see cref="Wsdl11Document"/>.</summary>
    public static WsdlGeneratedSource Generate(Wsdl11Document document, WsdlCodeGenerationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        WsdlCodeGenerationOptions opts = options ?? new WsdlCodeGenerationOptions();

        for (int b = 0; b < document.Bindings.Count; b++)
        {
            Wsdl11Binding binding = document.Bindings[b];
            if (binding.Style != WsdlBindingStyle.Document)
                throw new WsdlException($"Code generation supports Document/Literal bindings only; binding '{binding.Name}' uses style '{binding.Style}'.", WsdlFailureKind.UnsupportedBindingStyle, document.DocumentUri);

            for (int o = 0; o < binding.Operations.Count; o++)
            {
                Wsdl11BindingOperation op = binding.Operations[o];
                if (op.InputUse == WsdlBodyUse.Encoded || op.OutputUse == WsdlBodyUse.Encoded ||
                    !string.IsNullOrEmpty(op.InputEncodingStyle) || !string.IsNullOrEmpty(op.OutputEncodingStyle))
                {
                    throw new WsdlException($"Code generation refuses RPC/Encoded operation '{op.Name}'.", WsdlFailureKind.RpcEncodedProhibited, document.DocumentUri);
                }
                if (op.Style != WsdlBindingStyle.Document)
                    throw new WsdlException($"Code generation supports Document/Literal operations only; operation '{op.Name}' uses style '{op.Style}'.", WsdlFailureKind.UnsupportedBindingStyle, document.DocumentUri);
            }
        }

        string targetNs = opts.Namespace is not null
            ? WsdlIdentifierSanitizer.SanitizeNamespace(opts.Namespace, "GeneratedWsdl")
            : WsdlIdentifierSanitizer.SanitizeNamespace(document.TargetNamespace, "GeneratedWsdl");

        var msgByQName = new Dictionary<WsdlQName, Wsdl11Message>();
        foreach (Wsdl11Message m in document.Messages)
            msgByQName[new WsdlQName(m.NamespaceUri, m.Name)] = m;

        var ops = new List<ClientOp>();
        WsdlSoapVersion soapVer = document.Bindings.Count > 0 ? document.Bindings[0].SoapVersion : WsdlSoapVersion.Soap11;
        string? defaultEndpoint = null;
        string serviceBaseName = document.Services.Count > 0
            ? document.Services[0].Name
            : document.Name ?? (document.PortTypes.Count > 0 ? document.PortTypes[0].Name : "WsdlService");

        if (document.Services.Count > 0 && document.Services[0].Ports.Count > 0)
            defaultEndpoint = document.Services[0].Ports[0].Address;

        foreach (Wsdl11PortType pt in document.PortTypes)
        {
            Wsdl11Binding? matchedBinding = FindBinding(document.Bindings, pt);
            foreach (Wsdl11Operation op in pt.Operations)
            {
                Wsdl11BindingOperation? bop = FindBindingOp(matchedBinding, op.Name);
                WsdlQName reqElem = ResolveMessageElement(msgByQName, op.InputMessage);
                WsdlQName respElem = ResolveMessageElement(msgByQName, op.OutputMessage);
                ops.Add(new ClientOp(op.Name, bop?.SoapAction ?? string.Empty, reqElem, respElem));
            }
        }

        return Emit(
            targetNs,
            opts.ContextName ?? (WsdlIdentifierSanitizer.SanitizePascalCase(serviceBaseName, "WsdlService") + "XmlContext"),
            serviceBaseName,
            soapVer,
            defaultEndpoint,
            document.Schemas,
            ops,
            opts.EmitClientStub);
    }

    /// <summary>Generates C# source code for a Document/Literal <see cref="Wsdl20Document"/>.</summary>
    public static WsdlGeneratedSource Generate(Wsdl20Document document, WsdlCodeGenerationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        WsdlCodeGenerationOptions opts = options ?? new WsdlCodeGenerationOptions();

        string targetNs = opts.Namespace is not null
            ? WsdlIdentifierSanitizer.SanitizeNamespace(opts.Namespace, "GeneratedWsdl")
            : WsdlIdentifierSanitizer.SanitizeNamespace(document.TargetNamespace, "GeneratedWsdl");

        WsdlSoapVersion soapVer = document.Bindings.Count > 0 ? document.Bindings[0].SoapVersion : WsdlSoapVersion.Soap12;
        string? defaultEndpoint = null;
        string serviceBaseName = document.Services.Count > 0
            ? document.Services[0].Name
            : document.Interfaces.Count > 0 ? document.Interfaces[0].Name : "Wsdl20Service";

        if (document.Services.Count > 0 && document.Services[0].Endpoints.Count > 0)
            defaultEndpoint = document.Services[0].Endpoints[0].Address;

        var ops = new List<ClientOp>();
        foreach (Wsdl20Interface iface in document.Interfaces)
        {
            foreach (Wsdl20Operation op in iface.Operations)
            {
                if (op.Style is not null && op.Style.Contains(WsdlNamespaces.Wsdl20RpcStyle, StringComparison.OrdinalIgnoreCase))
                    throw new WsdlException($"Code generation supports Document/Literal operations only; WSDL 2.0 operation '{op.Name}' uses RPC style.", WsdlFailureKind.UnsupportedBindingStyle, document.DocumentUri);

                string action = FindWsdl20Action(document.Bindings, iface, op.Name);
                ops.Add(new ClientOp(op.Name, action, op.InputElement, op.OutputElement));
            }
        }

        return Emit(
            targetNs,
            opts.ContextName ?? (WsdlIdentifierSanitizer.SanitizePascalCase(serviceBaseName, "WsdlService") + "XmlContext"),
            serviceBaseName,
            soapVer,
            defaultEndpoint,
            document.Schemas,
            ops,
            opts.EmitClientStub);
    }

    private sealed record ClientOp(string RawName, string SoapAction, WsdlQName RequestElement, WsdlQName ResponseElement);

    private sealed class SchemaMember
    {
        internal required string RawName { get; init; }
        internal required WsdlQName TypeName { get; init; }
        internal required bool IsAttribute { get; init; }
        internal required bool IsCollection { get; init; }
        internal required bool IsOptional { get; init; }
        internal required bool IsNullable { get; init; }
        internal required string NamespaceUri { get; init; }
    }

    private sealed class SchemaComplexType
    {
        internal required WsdlQName QName { get; init; }
        internal string? RootElementName { get; set; }
        internal string? RootElementNamespace { get; set; }
        internal WsdlQName BaseType { get; set; }
        internal List<SchemaMember> Members { get; } = [];
    }

    private sealed class SchemaEnumType
    {
        internal required WsdlQName QName { get; init; }
        internal List<string> Values { get; } = [];
    }

    private sealed class SchemaModel
    {
        internal Dictionary<WsdlQName, SchemaComplexType> ComplexTypes { get; } = [];
        internal Dictionary<WsdlQName, SchemaEnumType> EnumTypes { get; } = [];
        internal Dictionary<WsdlQName, WsdlQName> GlobalElementTypes { get; } = [];
        internal Dictionary<WsdlQName, SchemaComplexType> GlobalElementInlineTypes { get; } = [];
    }

    private static WsdlGeneratedSource Emit(
        string targetNs,
        string rawContextName,
        string rawServiceName,
        WsdlSoapVersion soapVersion,
        string? defaultEndpoint,
        IReadOnlyList<WsdlSchemaDocument> schemas,
        List<ClientOp> ops,
        bool emitClientStub)
    {
        SchemaModel model = ExtractSchemaModel(schemas);
        var warnings = new List<string>();
        var usedTypeNames = new HashSet<string>(StringComparer.Ordinal);
        var generatedTypes = new List<string>();

        string contextName = WsdlIdentifierSanitizer.MakeUnique(
            WsdlIdentifierSanitizer.SanitizePascalCase(rawContextName, "WsdlXmlContext"),
            usedTypeNames);

        var enumTypeMap = new Dictionary<WsdlQName, string>();
        foreach (SchemaEnumType en in model.EnumTypes.Values)
        {
            string csName = WsdlIdentifierSanitizer.MakeUnique(
                WsdlIdentifierSanitizer.SanitizePascalCase(en.QName.LocalName, "EnumType"),
                usedTypeNames);
            enumTypeMap[en.QName] = csName;
            generatedTypes.Add(csName);
        }

        var complexTypeMap = new Dictionary<WsdlQName, string>();
        foreach (SchemaComplexType ct in model.ComplexTypes.Values)
        {
            string csName = WsdlIdentifierSanitizer.MakeUnique(
                WsdlIdentifierSanitizer.SanitizePascalCase(ct.QName.LocalName, "DtoType"),
                usedTypeNames);
            complexTypeMap[ct.QName] = csName;
            generatedTypes.Add(csName);
        }

        var sb = new StringBuilder(4096);
        sb.AppendLine("// <auto-generated />");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using System.Net.Http;");
        sb.AppendLine("using System.Net.Http.Headers;");
        sb.AppendLine("using System.Text;");
        sb.AppendLine("using CoreXml;");
        sb.AppendLine("using CoreXml.Serialization;");
        sb.AppendLine("using System.Threading;");
        sb.AppendLine("using System.Threading.Tasks;");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"namespace {targetNs};");
        sb.AppendLine();

        // Emit enums
        foreach (SchemaEnumType en in model.EnumTypes.Values)
        {
            string csName = enumTypeMap[en.QName];
            sb.AppendLine(CultureInfo.InvariantCulture, $"public enum {csName}");
            sb.AppendLine("{");
            var usedEnumMembers = new HashSet<string>(StringComparer.Ordinal);
            foreach (string rawVal in en.Values)
            {
                string memberName = WsdlIdentifierSanitizer.MakeUnique(
                    WsdlIdentifierSanitizer.SanitizePascalCase(rawVal, "Value"),
                    usedEnumMembers,
                    csName);
                sb.AppendLine(CultureInfo.InvariantCulture, $"    {memberName},");
            }
            sb.AppendLine("}");
            sb.AppendLine();
        }

        // Emit complex DTOs
        foreach (SchemaComplexType ct in model.ComplexTypes.Values)
        {
            string csName = complexTypeMap[ct.QName];
            string rootName = ct.RootElementName ?? ct.QName.LocalName;
            string rootNs = ct.RootElementNamespace ?? ct.QName.NamespaceUri;
            sb.AppendLine(CultureInfo.InvariantCulture, $"[XmlRoot({WsdlIdentifierSanitizer.EscapeStringLiteral(rootName)}, Namespace = {WsdlIdentifierSanitizer.EscapeStringLiteral(rootNs)})]");

            string baseClause = string.Empty;
            if (!ct.BaseType.IsEmpty && complexTypeMap.TryGetValue(ct.BaseType, out string? baseCsName))
                baseClause = $" : {baseCsName}";

            sb.AppendLine(CultureInfo.InvariantCulture, $"public partial class {csName}{baseClause}");
            sb.AppendLine("{");
            var usedMembers = new HashSet<string>(StringComparer.Ordinal);
            int elementOrder = 0;
            for (int i = 0; i < ct.Members.Count; i++)
            {
                SchemaMember member = ct.Members[i];
                string propName = WsdlIdentifierSanitizer.MakeUnique(
                    WsdlIdentifierSanitizer.SanitizePascalCase(member.RawName, "Field"),
                    usedMembers,
                    csName);
                string propType = MapCsType(member.TypeName, member.IsCollection, member.IsOptional || member.IsNullable, complexTypeMap, enumTypeMap, out bool isRefType, out bool isString);

                if (member.IsAttribute)
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"    [XmlAttribute({WsdlIdentifierSanitizer.EscapeStringLiteral(member.RawName)})]");
                }
                else
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"    [XmlElement({WsdlIdentifierSanitizer.EscapeStringLiteral(member.RawName)}, Namespace = {WsdlIdentifierSanitizer.EscapeStringLiteral(member.NamespaceUri)})]");
                    sb.AppendLine(CultureInfo.InvariantCulture, $"    [XmlPropertyOrder({elementOrder++})]");
                }

                if (member.IsOptional && !member.IsNullable && !member.IsCollection)
                    sb.AppendLine("    [XmlIgnore(Condition = XmlIgnoreCondition.WhenWritingNull)]");

                string init = member.IsCollection
                    ? " = new();"
                    : isString && !member.IsOptional && !member.IsNullable
                        ? " = string.Empty;"
                        : isRefType && !member.IsOptional && !member.IsNullable
                            ? " = default!;"
                            : string.Empty;

                sb.AppendLine(CultureInfo.InvariantCulture, $"    public {propType} {propName} {{ get; set; }}{init}");
                sb.AppendLine();
            }
            sb.AppendLine("}");
            sb.AppendLine();
        }

        // Emit XmlSerializerContext
        foreach (string typeName in complexTypeMap.Values)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"[XmlSerializable(typeof({typeName}))]");
        }
        sb.AppendLine(CultureInfo.InvariantCulture, $"public sealed partial class {contextName} : XmlSerializerContext");
        sb.AppendLine("{");
        sb.AppendLine("}");
        sb.AppendLine();

        // Emit client interface & AOT-ready HttpClient SOAP client stub
        if (emitClientStub && ops.Count > 0)
        {
            string baseService = WsdlIdentifierSanitizer.SanitizePascalCase(rawServiceName, "SoapService");
            string ifaceName = WsdlIdentifierSanitizer.MakeUnique("I" + baseService + "Client", usedTypeNames);
            string clientName = WsdlIdentifierSanitizer.MakeUnique(baseService + "Client", usedTypeNames);
            var usedOpNames = new HashSet<string>(StringComparer.Ordinal);
            var resolvedOps = new List<(string MethodName, string SoapAction, string ReqType, string RespType)>(ops.Count);

            foreach (ClientOp op in ops)
            {
                ValidateSoapAction(op.RawName, op.SoapAction);

                string methodName = WsdlIdentifierSanitizer.MakeUnique(
                    WsdlIdentifierSanitizer.SanitizePascalCase(op.RawName, "Invoke") + "Async",
                    usedOpNames,
                    clientName);
                string reqType = ResolveElementCsType(op.RequestElement, model, complexTypeMap, enumTypeMap, warnings, op.RawName);
                string respType = ResolveElementCsType(op.ResponseElement, model, complexTypeMap, enumTypeMap, warnings, op.RawName);
                resolvedOps.Add((methodName, op.SoapAction, reqType, respType));
            }

            sb.AppendLine(CultureInfo.InvariantCulture, $"public interface {ifaceName}");
            sb.AppendLine("{");
            foreach (var (MethodName, _, ReqType, RespType) in resolvedOps)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"    Task<{RespType}> {MethodName}({ReqType} request, CancellationToken cancellationToken = default);");
            }
            sb.AppendLine("}");
            sb.AppendLine();

            string envelopeNs = soapVersion == WsdlSoapVersion.Soap12 ? WsdlNamespaces.Soap12Envelope : WsdlNamespaces.Soap11Envelope;
            string mediaType = soapVersion == WsdlSoapVersion.Soap12 ? "application/soap+xml" : "text/xml";

            sb.AppendLine(CultureInfo.InvariantCulture, $"public sealed class {clientName} : {ifaceName}");
            sb.AppendLine("{");
            sb.AppendLine("    public const int DefaultMaxResponseBytes = 16 * 1024 * 1024;");
            sb.AppendLine(CultureInfo.InvariantCulture, $"    private const string EnvelopeNamespace = {WsdlIdentifierSanitizer.EscapeStringLiteral(envelopeNs)};");
            sb.AppendLine("    private static readonly byte[] s_envelopeNsUtf8 = Encoding.UTF8.GetBytes(EnvelopeNamespace);");
            sb.AppendLine("    private static readonly byte[] s_mustUnderstandUtf8 = Encoding.UTF8.GetBytes(\"mustUnderstand\");");
            sb.AppendLine();
            sb.AppendLine("    private readonly HttpClient _httpClient;");
            sb.AppendLine("    private readonly Uri _endpoint;");
            sb.AppendLine(CultureInfo.InvariantCulture, $"    private readonly {contextName} _context;");
            sb.AppendLine("    private readonly int _maxResponseBytes;");
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"    public {clientName}(HttpClient httpClient, Uri? endpoint = null, {contextName}? context = null, int maxResponseBytes = DefaultMaxResponseBytes)");
            sb.AppendLine("    {");
            sb.AppendLine("        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));");
            string defaultUriExpr = !string.IsNullOrEmpty(defaultEndpoint)
                ? $"new Uri({WsdlIdentifierSanitizer.EscapeStringLiteral(defaultEndpoint)})"
                : "throw new ArgumentNullException(nameof(endpoint))";
            sb.AppendLine(CultureInfo.InvariantCulture, $"        _endpoint = endpoint ?? {defaultUriExpr};");
            sb.AppendLine(CultureInfo.InvariantCulture, $"        _context = context ?? {contextName}.Default;");
            sb.AppendLine("        if (maxResponseBytes <= 0)");
            sb.AppendLine("            throw new ArgumentOutOfRangeException(nameof(maxResponseBytes), \"Maximum response size must be positive.\");");
            sb.AppendLine("        _maxResponseBytes = maxResponseBytes;");
            sb.AppendLine("    }");
            sb.AppendLine();

            foreach (var (MethodName, SoapAction, ReqType, RespType) in resolvedOps)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"    public async Task<{RespType}> {MethodName}({ReqType} request, CancellationToken cancellationToken = default)");
                sb.AppendLine("    {");
                sb.AppendLine("        ArgumentNullException.ThrowIfNull(request);");
                sb.AppendLine("        byte[] bodyBytes = CoreXml.XmlSerializer.SerializeToUtf8Bytes(request, _context);");
                sb.AppendLine("        byte[] envelope = WrapSoapEnvelope(bodyBytes);");
                sb.AppendLine("        using var message = new HttpRequestMessage(HttpMethod.Post, _endpoint);");
                sb.AppendLine("        message.Content = new ByteArrayContent(envelope);");
                sb.AppendLine(CultureInfo.InvariantCulture, $"        message.Content.Headers.ContentType = new MediaTypeHeaderValue({WsdlIdentifierSanitizer.EscapeStringLiteral(mediaType)}) {{ CharSet = \"utf-8\" }};");
                if (soapVersion == WsdlSoapVersion.Soap11)
                    sb.AppendLine(CultureInfo.InvariantCulture, $"        message.Headers.TryAddWithoutValidation(\"SOAPAction\", {WsdlIdentifierSanitizer.EscapeStringLiteral("\"" + SoapAction + "\"")});");
                else if (!string.IsNullOrEmpty(SoapAction))
                    sb.AppendLine(CultureInfo.InvariantCulture, $"        message.Content.Headers.ContentType.Parameters.Add(new NameValueHeaderValue(\"action\", {WsdlIdentifierSanitizer.EscapeStringLiteral("\"" + SoapAction + "\"")}));");
                sb.AppendLine("        using HttpResponseMessage response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);");
                sb.AppendLine("        response.EnsureSuccessStatusCode();");
                sb.AppendLine("        if (response.Content.Headers.ContentLength is long contentLength && contentLength > _maxResponseBytes)");
                sb.AppendLine("            throw new InvalidOperationException(\"SOAP response exceeds configured maximum byte limit.\");");
                sb.AppendLine("        using var responseBuffer = new XmlPooledBufferWriter(Math.Min(4096, _maxResponseBytes), zeroBuffersOnDispose: true, maxBytes: _maxResponseBytes);");
                sb.AppendLine("        using (var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))");
                sb.AppendLine("        {");
                sb.AppendLine("            if (!await responseBuffer.TryReadFromAsync(responseStream, cancellationToken).ConfigureAwait(false))");
                sb.AppendLine("                throw new InvalidOperationException(\"SOAP response exceeds configured maximum byte limit.\");");
                sb.AppendLine("        }");
                sb.AppendLine(CultureInfo.InvariantCulture, $"        return DeserializeSoapResponse<{RespType}>(responseBuffer);");
                sb.AppendLine("    }");
                sb.AppendLine();
            }

            sb.AppendLine("    private static byte[] WrapSoapEnvelope(ReadOnlySpan<byte> bodyUtf8)");
            sb.AppendLine("    {");
            sb.AppendLine("        using var buffer = new XmlPooledBufferWriter(bodyUtf8.Length + 256);");
            sb.AppendLine("        using var writer = new Utf8XmlWriter(buffer, new XmlWriterOptions { NamespaceMode = true });");
            sb.AppendLine("        writer.StartElement(\"s:Envelope\");");
            sb.AppendLine("        writer.Attribute(\"xmlns:s\", EnvelopeNamespace);");
            sb.AppendLine("        writer.StartElement(\"s:Body\");");
            sb.AppendLine("        writer.WriteRawUtf8(bodyUtf8);");
            sb.AppendLine("        writer.EndElement();");
            sb.AppendLine("        writer.EndElement();");
            sb.AppendLine("        writer.Complete();");
            sb.AppendLine("        return buffer.WrittenSpan.ToArray();");
            sb.AppendLine("    }");
            sb.AppendLine();

            sb.AppendLine("    private T DeserializeSoapResponse<T>(XmlPooledBufferWriter responseBuffer)");
            sb.AppendLine("    {");
            sb.AppendLine("        int payloadMaxBytes = _maxResponseBytes <= int.MaxValue - 8192 ? _maxResponseBytes + 8192 : int.MaxValue;");
            sb.AppendLine("        using var payloadBuffer = new XmlPooledBufferWriter(Math.Min(4096, payloadMaxBytes), zeroBuffersOnDispose: true, maxBytes: payloadMaxBytes);");
            sb.AppendLine("        ExtractSoapBodyPayload(responseBuffer.WrittenSpan, payloadBuffer, payloadMaxBytes);");
            sb.AppendLine("        T? value = CoreXml.XmlSerializer.Deserialize<T>(payloadBuffer.WrittenSpan, _context);");
            sb.AppendLine("        if (value is null)");
            sb.AppendLine("            throw new InvalidOperationException(\"Empty SOAP response body.\");");
            sb.AppendLine("        return value;");
            sb.AppendLine("    }");
            sb.AppendLine();

            sb.AppendLine("    private void ExtractSoapBodyPayload(ReadOnlySpan<byte> envelopeUtf8, XmlPooledBufferWriter payloadBuffer, int payloadMaxBytes)");
            sb.AppendLine("    {");
            sb.AppendLine("        using var ns = new Utf8XmlNamespaceResolver();");
            sb.AppendLine("        using var startTag = new Utf8XmlStartTag(maxBytes: _maxResponseBytes);");
            sb.AppendLine("        var reader = new Utf8XmlReader(envelopeUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { SkipWhitespace = false, SkipComments = true, SkipProcessingInstructions = true, MaxDepth = 64 }));");
            sb.AppendLine("        bool hasCurrent = reader.Read();");
            sb.AppendLine("        while (hasCurrent && reader.TokenType != XmlTokenType.StartElement)");
            sb.AppendLine("            hasCurrent = reader.Read();");
            sb.AppendLine("        if (!hasCurrent || !startTag.TryReadStartTag(ref reader, ns, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: true))");
            sb.AppendLine("            throw new InvalidOperationException(\"Response root element is not a valid SOAP Envelope.\");");
            sb.AppendLine("        bool seenHeader = false;");
            sb.AppendLine("        bool seenBody = false;");
            sb.AppendLine("        bool hasPayload = false;");
            sb.AppendLine("        bool sawEnvelopeEnd = false;");
            sb.AppendLine("        try");
            sb.AppendLine("        {");
            sb.AppendLine("            if (!startTag.ElementNamespaceEquals(EnvelopeNamespace) || !startTag.ElementLocalNameEquals(\"Envelope\"))");
            sb.AppendLine("                throw new InvalidOperationException(\"Response root element is not a valid SOAP Envelope.\");");
            sb.AppendLine("            while (hasCurrent)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (reader.TokenType == XmlTokenType.EndElement)");
            sb.AppendLine("                {");
            sb.AppendLine("                    sawEnvelopeEnd = true;");
            sb.AppendLine("                    hasCurrent = reader.Read();");
            sb.AppendLine("                    break;");
            sb.AppendLine("                }");
            sb.AppendLine("                if (reader.TokenType != XmlTokenType.StartElement)");
            sb.AppendLine("                {");
            sb.AppendLine("                    hasCurrent = reader.Read();");
            sb.AppendLine("                    continue;");
            sb.AppendLine("                }");
            sb.AppendLine("                if (!startTag.TryReadStartTag(ref reader, ns, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: true))");
            sb.AppendLine("                    throw new InvalidOperationException(\"Malformed SOAP envelope.\");");
            sb.AppendLine("                try");
            sb.AppendLine("                {");
            sb.AppendLine("                    if (startTag.ElementNamespaceEquals(EnvelopeNamespace) && startTag.ElementLocalNameEquals(\"Header\"))");
            sb.AppendLine("                    {");
            sb.AppendLine("                        if (seenHeader)");
            sb.AppendLine("                            throw new InvalidOperationException(\"SOAP envelope contains duplicate Header elements.\");");
            sb.AppendLine("                        if (seenBody)");
            sb.AppendLine("                            throw new InvalidOperationException(\"SOAP Header must precede SOAP Body.\");");
            sb.AppendLine("                        seenHeader = true;");
            sb.AppendLine("                        while (hasCurrent)");
            sb.AppendLine("                        {");
            sb.AppendLine("                            if (reader.TokenType == XmlTokenType.EndElement)");
            sb.AppendLine("                            {");
            sb.AppendLine("                                hasCurrent = reader.Read();");
            sb.AppendLine("                                break;");
            sb.AppendLine("                            }");
            sb.AppendLine("                            if (reader.TokenType != XmlTokenType.StartElement)");
            sb.AppendLine("                            {");
            sb.AppendLine("                                hasCurrent = reader.Read();");
            sb.AppendLine("                                continue;");
            sb.AppendLine("                            }");
            sb.AppendLine("                            if (!startTag.TryReadStartTag(ref reader, ns, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: true))");
            sb.AppendLine("                                throw new InvalidOperationException(\"Malformed SOAP Header block.\");");
            sb.AppendLine("                            try");
            sb.AppendLine("                            {");
            sb.AppendLine("                                if (startTag.TryGetAttributeValue(s_envelopeNsUtf8, s_mustUnderstandUtf8, out ReadOnlySpan<byte> muVal))");
            sb.AppendLine("                                {");
            sb.AppendLine("                                    ReadOnlySpan<byte> trimmed = XmlWhitespace.Trim(muVal);");
            sb.AppendLine("                                    if (!IsMustUnderstandFalse(trimmed))");
            sb.AppendLine("                                        throw new InvalidOperationException(\"SOAP response contains an unsupported mustUnderstand header.\");");
            sb.AppendLine("                                }");
            sb.AppendLine("                                SkipElementBody(ref reader, ref hasCurrent);");
            sb.AppendLine("                            }");
            sb.AppendLine("                            finally");
            sb.AppendLine("                            {");
            sb.AppendLine("                                ns.PopScope();");
            sb.AppendLine("                            }");
            sb.AppendLine("                        }");
            sb.AppendLine("                    }");
            sb.AppendLine("                    else if (startTag.ElementNamespaceEquals(EnvelopeNamespace) && startTag.ElementLocalNameEquals(\"Body\"))");
            sb.AppendLine("                    {");
            sb.AppendLine("                        if (seenBody)");
            sb.AppendLine("                            throw new InvalidOperationException(\"SOAP envelope contains duplicate Body elements.\");");
            sb.AppendLine("                        seenBody = true;");
            sb.AppendLine("                        while (hasCurrent)");
            sb.AppendLine("                        {");
            sb.AppendLine("                            if (reader.TokenType == XmlTokenType.EndElement)");
            sb.AppendLine("                            {");
            sb.AppendLine("                                hasCurrent = reader.Read();");
            sb.AppendLine("                                break;");
            sb.AppendLine("                            }");
            sb.AppendLine("                            if (reader.TokenType != XmlTokenType.StartElement)");
            sb.AppendLine("                            {");
            sb.AppendLine("                                hasCurrent = reader.Read();");
            sb.AppendLine("                                continue;");
            sb.AppendLine("                            }");
            sb.AppendLine("                            if (!startTag.TryReadStartTag(ref reader, ns, stageNamespaceDeclarations: true, checkDuplicateExpandedAttributes: true))");
            sb.AppendLine("                                throw new InvalidOperationException(\"Malformed SOAP Body payload.\");");
            sb.AppendLine("                            try");
            sb.AppendLine("                            {");
            sb.AppendLine("                                if (startTag.ElementNamespaceEquals(EnvelopeNamespace) && startTag.ElementLocalNameEquals(\"Fault\"))");
            sb.AppendLine("                                    throw new InvalidOperationException(\"SOAP response returned a Fault.\");");
            sb.AppendLine("                                if (hasPayload)");
            sb.AppendLine("                                    throw new InvalidOperationException(\"SOAP Body contains multiple payload elements.\");");
            sb.AppendLine("                                hasPayload = true;");
            sb.AppendLine("                                CopyPayloadSubtree(startTag, ref reader, ref hasCurrent, ns, payloadBuffer, payloadMaxBytes);");
            sb.AppendLine("                            }");
            sb.AppendLine("                            finally");
            sb.AppendLine("                            {");
            sb.AppendLine("                                ns.PopScope();");
            sb.AppendLine("                            }");
            sb.AppendLine("                        }");
            sb.AppendLine("                    }");
            sb.AppendLine("                    else");
            sb.AppendLine("                    {");
            sb.AppendLine("                        SkipElementBody(ref reader, ref hasCurrent);");
            sb.AppendLine("                    }");
            sb.AppendLine("                }");
            sb.AppendLine("                finally");
            sb.AppendLine("                {");
            sb.AppendLine("                    ns.PopScope();");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine("        finally");
            sb.AppendLine("        {");
            sb.AppendLine("            ns.PopScope();");
            sb.AppendLine("        }");
            sb.AppendLine("        while (hasCurrent)");
            sb.AppendLine("            hasCurrent = reader.Read();");
            sb.AppendLine("        if (!sawEnvelopeEnd || !seenBody || !hasPayload)");
            sb.AppendLine("            throw new InvalidOperationException(\"SOAP envelope does not contain a Body payload element.\");");
            sb.AppendLine("    }");
            sb.AppendLine();

            if (soapVersion == WsdlSoapVersion.Soap12)
            {
                sb.AppendLine("    private static bool IsMustUnderstandFalse(ReadOnlySpan<byte> trimmed) =>");
                sb.AppendLine("        (trimmed.Length == 1 && trimmed[0] == (byte)'0') ||");
                sb.AppendLine("        (trimmed.Length == 5 && trimmed[0] == (byte)'f' && trimmed[1] == (byte)'a' && trimmed[2] == (byte)'l' && trimmed[3] == (byte)'s' && trimmed[4] == (byte)'e');");
            }
            else
            {
                sb.AppendLine("    private static bool IsMustUnderstandFalse(ReadOnlySpan<byte> trimmed) =>");
                sb.AppendLine("        trimmed.Length == 1 && trimmed[0] == (byte)'0';");
            }
            sb.AppendLine();

            sb.AppendLine("    private static void CopyPayloadSubtree(Utf8XmlStartTag startTag, ref Utf8XmlReader reader, ref bool hasCurrent, Utf8XmlNamespaceResolver ns, XmlPooledBufferWriter payloadBuffer, int payloadMaxBytes)");
            sb.AppendLine("    {");
            sb.AppendLine("        var declaredOnPayload = new HashSet<string>(StringComparer.Ordinal);");
            sb.AppendLine("        for (int i = 0; i < startTag.AttributeCount; i++)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (!startTag.GetAttributeIsNamespaceDeclaration(i))");
            sb.AppendLine("                continue;");
            sb.AppendLine("            ReadOnlySpan<byte> attrPrefix = startTag.GetAttributePrefixUtf8(i);");
            sb.AppendLine("            string declaredPrefix = attrPrefix.IsEmpty ? string.Empty : Encoding.UTF8.GetString(startTag.GetAttributeLocalNameUtf8(i));");
            sb.AppendLine("            declaredOnPayload.Add(declaredPrefix);");
            sb.AppendLine("        }");
            sb.AppendLine("        using var writer = new Utf8XmlWriter(payloadBuffer, new XmlWriterOptions { NamespaceMode = true, MaxDepth = 64, MaxDocumentBytes = payloadMaxBytes });");
            sb.AppendLine("        writer.StartElementUtf8(startTag.ElementNameUtf8);");
            sb.AppendLine("        int payloadDepth = ns.CurrentDepth;");
            sb.AppendLine("        for (int i = ns.BindingCount - 1; i >= 0; i--)");
            sb.AppendLine("        {");
            sb.AppendLine("            ns.GetBinding(i, out int bindingDepth, out ReadOnlySpan<byte> pUtf8, out ReadOnlySpan<byte> uUtf8);");
            sb.AppendLine("            if (bindingDepth >= payloadDepth)");
            sb.AppendLine("                continue;");
            sb.AppendLine("            string prefix = pUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(pUtf8);");
            sb.AppendLine("            if (!declaredOnPayload.Add(prefix))");
            sb.AppendLine("                continue;");
            sb.AppendLine("            string declName = prefix.Length == 0 ? \"xmlns\" : \"xmlns:\" + prefix;");
            sb.AppendLine("            writer.Attribute(declName, Encoding.UTF8.GetString(uUtf8));");
            sb.AppendLine("        }");
            sb.AppendLine("        for (int i = 0; i < startTag.AttributeCount; i++)");
            sb.AppendLine("            writer.AttributeUtf8(startTag.GetAttributeNameUtf8(i), startTag.GetAttributeValueUtf8(i));");
            sb.AppendLine("        int depth = 1;");
            sb.AppendLine("        while (depth > 0 && hasCurrent)");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (reader.TokenType)");
            sb.AppendLine("            {");
            sb.AppendLine("                case XmlTokenType.StartElement:");
            sb.AppendLine("                    writer.StartElement(reader.GetName());");
            sb.AppendLine("                    depth++;");
            sb.AppendLine("                    while ((hasCurrent = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)");
            sb.AppendLine("                        writer.Attribute(reader.GetName(), reader.GetString());");
            sb.AppendLine("                    continue;");
            sb.AppendLine("                case XmlTokenType.EndElement:");
            sb.AppendLine("                    writer.EndElement();");
            sb.AppendLine("                    depth--;");
            sb.AppendLine("                    break;");
            sb.AppendLine("                case XmlTokenType.Text:");
            sb.AppendLine("                case XmlTokenType.Whitespace:");
            sb.AppendLine("                case XmlTokenType.CData:");
            sb.AppendLine("                    writer.Text(reader.GetString());");
            sb.AppendLine("                    break;");
            sb.AppendLine("            }");
            sb.AppendLine("            hasCurrent = reader.Read();");
            sb.AppendLine("        }");
            sb.AppendLine("        writer.Complete();");
            sb.AppendLine("    }");
            sb.AppendLine();

            sb.AppendLine("    private static void SkipElementBody(ref Utf8XmlReader reader, ref bool hasCurrent)");
            sb.AppendLine("    {");
            sb.AppendLine("        int depth = 1;");
            sb.AppendLine("        while (depth > 0 && hasCurrent)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (reader.TokenType == XmlTokenType.StartElement)");
            sb.AppendLine("                depth++;");
            sb.AppendLine("            else if (reader.TokenType == XmlTokenType.EndElement)");
            sb.AppendLine("                depth--;");
            sb.AppendLine("            hasCurrent = reader.Read();");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
        }

        return new WsdlGeneratedSource(sb.ToString(), targetNs, contextName, [.. generatedTypes], [.. warnings]);
    }

    private static string ResolveElementCsType(
        WsdlQName elementName,
        SchemaModel model,
        Dictionary<WsdlQName, string> complexTypeMap,
        Dictionary<WsdlQName, string> enumTypeMap,
        List<string> warnings,
        string opName)
    {
        if (model.GlobalElementInlineTypes.TryGetValue(elementName, out SchemaComplexType? inline) &&
            complexTypeMap.TryGetValue(inline.QName, out string? inlineName))
        {
            return inlineName;
        }

        if (model.GlobalElementTypes.TryGetValue(elementName, out WsdlQName typeQName))
        {
            return MapCsType(typeQName, isCollection: false, isNullable: false, complexTypeMap, enumTypeMap, out _, out _);
        }

        if (!elementName.IsEmpty && complexTypeMap.TryGetValue(elementName, out string? direct))
            return direct;

        warnings.Add($"Operation '{opName}' references unresolved schema element '{elementName.LocalName}'; defaulting to string.");
        return "string";
    }

    private static string MapCsType(
        WsdlQName typeQName,
        bool isCollection,
        bool isNullable,
        Dictionary<WsdlQName, string> complexTypeMap,
        Dictionary<WsdlQName, string> enumTypeMap,
        out bool isRefType,
        out bool isString)
    {
        isString = false;
        isRefType = false;
        string core;

        if (string.Equals(typeQName.NamespaceUri, WsdlNamespaces.XmlSchema, StringComparison.Ordinal))
        {
            switch (typeQName.LocalName)
            {
                case "int": core = "int"; break;
                case "long":
                case "integer": core = "long"; break;
                case "short": core = "short"; break;
                case "byte": core = "sbyte"; break;
                case "unsignedInt": core = "uint"; break;
                case "unsignedLong": core = "ulong"; break;
                case "unsignedShort": core = "ushort"; break;
                case "unsignedByte": core = "byte"; break;
                case "decimal": core = "decimal"; break;
                case "double": core = "double"; break;
                case "float": core = "float"; break;
                case "boolean": core = "bool"; break;
                case "dateTime": core = "DateTimeOffset"; break;
                case "date": core = "DateOnly"; break;
                case "time": core = "TimeOnly"; break;
                case "base64Binary": core = "byte[]"; isRefType = true; break;
                default: core = "string"; isRefType = true; isString = true; break;
            }
        }
        else if (complexTypeMap.TryGetValue(typeQName, out string? ctName))
        {
            core = ctName;
            isRefType = true;
        }
        else if (enumTypeMap.TryGetValue(typeQName, out string? enName))
        {
            core = enName;
        }
        else
        {
            core = "string";
            isRefType = true;
            isString = true;
        }

        if (isCollection)
        {
            isRefType = true;
            isString = false;
            return $"List<{core}>";
        }

        return isNullable ? core + "?" : core;
    }

    private static Wsdl11Binding? FindBinding(IReadOnlyList<Wsdl11Binding> bindings, Wsdl11PortType pt)
    {
        for (int i = 0; i < bindings.Count; i++)
        {
            if (string.Equals(bindings[i].PortType.LocalName, pt.Name, StringComparison.Ordinal) &&
                string.Equals(bindings[i].PortType.NamespaceUri, pt.NamespaceUri, StringComparison.Ordinal))
            {
                return bindings[i];
            }
        }

        return bindings.Count > 0 ? bindings[0] : null;
    }

    private static Wsdl11BindingOperation? FindBindingOp(Wsdl11Binding? binding, string opName)
    {
        if (binding is null)
            return null;

        for (int i = 0; i < binding.Operations.Count; i++)
        {
            if (string.Equals(binding.Operations[i].Name, opName, StringComparison.Ordinal))
                return binding.Operations[i];
        }

        return null;
    }

    private static WsdlQName ResolveMessageElement(Dictionary<WsdlQName, Wsdl11Message> messages, WsdlQName msgQName)
    {
        if (messages.TryGetValue(msgQName, out Wsdl11Message? msg) && msg.Parts.Count > 0)
            return msg.Parts[0].Element.IsEmpty ? msg.Parts[0].Type : msg.Parts[0].Element;
        return default;
    }

    private static string FindWsdl20Action(IReadOnlyList<Wsdl20Binding> bindings, Wsdl20Interface iface, string opName)
    {
        for (int b = 0; b < bindings.Count; b++)
        {
            Wsdl20Binding binding = bindings[b];
            if (!string.Equals(binding.InterfaceRef.LocalName, iface.Name, StringComparison.Ordinal))
                continue;

            for (int o = 0; o < binding.Operations.Count; o++)
            {
                if (string.Equals(binding.Operations[o].OperationRef.LocalName, opName, StringComparison.Ordinal))
                    return binding.Operations[o].SoapAction ?? string.Empty;
            }
        }

        return string.Empty;
    }

    private static SchemaModel ExtractSchemaModel(IReadOnlyList<WsdlSchemaDocument> schemas)
    {
        var model = new SchemaModel();
        for (int i = 0; i < schemas.Count; i++)
            ExtractSingleSchema(schemas[i].Utf8Xml.Span, schemas[i].TargetNamespace ?? string.Empty, schemas[i].SourceUri, model);
        return model;
    }

    private static void ExtractSingleSchema(ReadOnlySpan<byte> utf8Xsd, string defaultTargetNs, string? sourceUri, SchemaModel model)
    {
        try
        {
            ExtractSingleSchemaCore(utf8Xsd, defaultTargetNs, model);
        }
        catch (WsdlException)
        {
            throw;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new WsdlException("DTD declarations are prohibited in WSDL schema documents.", WsdlFailureKind.DtdProhibited, sourceUri, ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxSizeExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
        {
            throw new WsdlException("WSDL schema document exceeded configured XML limits.", WsdlFailureKind.LimitExceeded, sourceUri, ex);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
        {
            throw new WsdlException("Malformed XSD schema in WSDL document.", WsdlFailureKind.SyntaxError, sourceUri, ex);
        }
    }

    private static void ValidateSoapAction(string rawOpName, string soapAction)
    {
        for (int i = 0; i < soapAction.Length; i++)
        {
            char ch = soapAction[i];
            if (ch < 0x20 || ch >= 0x7F || ch == '"' || ch == '\\')
            {
                throw new WsdlException(
                    $"Operation '{rawOpName}' contains prohibited characters in SOAPAction.",
                    WsdlFailureKind.InvalidDocument);
            }
        }
    }

    private static void ExtractSingleSchemaCore(ReadOnlySpan<byte> utf8Xsd, string defaultTargetNs, SchemaModel model)
    {
        using var ns = new Utf8XmlNamespaceResolver();
        using var startTag = new Utf8XmlStartTag(maxBytes: (int)Math.Min(Math.Max(utf8Xsd.Length * 2L, 65_536L), int.MaxValue));
        var reader = new Utf8XmlReader(utf8Xsd, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { SkipWhitespace = true, SkipComments = true }));
        bool hasCurrent = reader.Read();
        while (hasCurrent && reader.TokenType != XmlTokenType.StartElement)
            hasCurrent = reader.Read();

        if (!hasCurrent)
            return;

        if (!startTag.TryReadStartTag(ref reader, ns, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: true))
            return;

        try
        {
            if (!startTag.ElementNamespaceUriUtf8.SequenceEqual(WsdlParsingSupport.XmlSchemaNsUtf8) ||
                !startTag.ElementLocalNameUtf8.SequenceEqual("schema"u8))
            {
                return;
            }

            string targetNs = startTag.TryGetAttributeString(default, "targetNamespace"u8, out string? tns)
                ? tns
                : defaultTargetNs;
            bool elemQualified = startTag.TryGetAttributeValue(default, "elementFormDefault"u8, out ReadOnlySpan<byte> formVal) &&
                                 formVal.SequenceEqual("qualified"u8);
            string memberNs = elemQualified ? targetNs : string.Empty;

            while (hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement)
                    break;
                if (reader.TokenType != XmlTokenType.StartElement)
                {
                    hasCurrent = reader.Read();
                    continue;
                }

                if (!startTag.TryReadStartTag(ref reader, ns, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: true))
                    break;

                try
                {
                    if (!startTag.ElementNamespaceUriUtf8.SequenceEqual(WsdlParsingSupport.XmlSchemaNsUtf8))
                    {
                        SkipBody(ref reader, ref hasCurrent);
                        continue;
                    }

                    ReadOnlySpan<byte> local = startTag.ElementLocalNameUtf8;
                    if (local.SequenceEqual("complexType"u8))
                    {
                        _ = startTag.TryGetAttributeString(default, "name"u8, out string? name);
                        if (!string.IsNullOrEmpty(name))
                        {
                            var qname = new WsdlQName(targetNs, name);
                            var ct = new SchemaComplexType { QName = qname };
                            ParseComplexTypeBody(ref reader, ref hasCurrent, ns, startTag, targetNs, memberNs, ct);
                            model.ComplexTypes[qname] = ct;
                        }
                        else
                        {
                            SkipBody(ref reader, ref hasCurrent);
                        }
                    }
                    else if (local.SequenceEqual("simpleType"u8))
                    {
                        _ = startTag.TryGetAttributeString(default, "name"u8, out string? name);
                        var vals = new List<string>();
                        ParseSimpleTypeEnums(ref reader, ref hasCurrent, ns, startTag, vals);
                        if (!string.IsNullOrEmpty(name) && vals.Count > 0)
                        {
                            var qname = new WsdlQName(targetNs, name);
                            var en = new SchemaEnumType { QName = qname };
                            en.Values.AddRange(vals);
                            model.EnumTypes[qname] = en;
                        }
                    }
                    else if (local.SequenceEqual("element"u8))
                    {
                        _ = startTag.TryGetAttributeString(default, "name"u8, out string? name);
                        _ = startTag.TryGetAttributeString(default, "type"u8, out string? typeAttr);
                        if (!string.IsNullOrEmpty(name))
                        {
                            var elemQName = new WsdlQName(targetNs, name);
                            if (typeAttr is not null)
                            {
                                WsdlQName typeQName = WsdlParsingSupport.ParseQName(typeAttr, ns, targetNs);
                                model.GlobalElementTypes[elemQName] = typeQName;
                                if (model.ComplexTypes.TryGetValue(typeQName, out SchemaComplexType? targetCt))
                                {
                                    targetCt.RootElementName ??= name;
                                    targetCt.RootElementNamespace ??= targetNs;
                                }
                                SkipBody(ref reader, ref hasCurrent);
                            }
                            else
                            {
                                SchemaComplexType? inline = null;
                                while (hasCurrent)
                                {
                                    if (reader.TokenType == XmlTokenType.EndElement)
                                    {
                                        hasCurrent = reader.Read();
                                        break;
                                    }

                                    if (reader.TokenType != XmlTokenType.StartElement)
                                    {
                                        hasCurrent = reader.Read();
                                        continue;
                                    }

                                    if (!startTag.TryReadStartTag(ref reader, ns, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: true))
                                    {
                                        hasCurrent = false;
                                        break;
                                    }

                                    try
                                    {
                                        if (startTag.ElementNamespaceUriUtf8.SequenceEqual(WsdlParsingSupport.XmlSchemaNsUtf8) &&
                                            startTag.ElementLocalNameUtf8.SequenceEqual("complexType"u8))
                                        {
                                            inline = new SchemaComplexType
                                            {
                                                QName = elemQName,
                                                RootElementName = name,
                                                RootElementNamespace = targetNs,
                                            };
                                            ParseComplexTypeBody(ref reader, ref hasCurrent, ns, startTag, targetNs, memberNs, inline);
                                        }
                                        else
                                        {
                                            SkipBody(ref reader, ref hasCurrent);
                                        }
                                    }
                                    finally
                                    {
                                        ns.PopScope();
                                    }
                                }

                                if (inline is not null)
                                {
                                    model.ComplexTypes[elemQName] = inline;
                                    model.GlobalElementInlineTypes[elemQName] = inline;
                                }
                            }
                        }
                        else
                        {
                            SkipBody(ref reader, ref hasCurrent);
                        }
                    }
                    else
                    {
                        SkipBody(ref reader, ref hasCurrent);
                    }
                }
                finally
                {
                    ns.PopScope();
                }
            }
        }
        finally
        {
            ns.PopScope();
        }
    }

    private static void ParseComplexTypeBody(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        Utf8XmlStartTag startTag,
        string targetNs,
        string memberNs,
        SchemaComplexType target)
    {
        int depth = 1;
        try
        {
            while (depth > 0 && hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    depth--;
                    if (depth > 0)
                        ns.PopScope();
                    hasCurrent = reader.Read();
                    continue;
                }

                if (reader.TokenType != XmlTokenType.StartElement)
                {
                    hasCurrent = reader.Read();
                    continue;
                }

                if (!startTag.TryReadStartTag(ref reader, ns, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: true))
                {
                    hasCurrent = false;
                    break;
                }

                depth++;
                if (!startTag.ElementNamespaceUriUtf8.SequenceEqual(WsdlParsingSupport.XmlSchemaNsUtf8))
                {
                    SkipBody(ref reader, ref hasCurrent);
                    depth--;
                    ns.PopScope();
                    continue;
                }

                ReadOnlySpan<byte> local = startTag.ElementLocalNameUtf8;
                if (local.SequenceEqual("annotation"u8))
                {
                    SkipBody(ref reader, ref hasCurrent);
                    depth--;
                    ns.PopScope();
                }
                else if (local.SequenceEqual("element"u8))
                {
                    _ = startTag.TryGetAttributeString(default, "name"u8, out string? name);
                    _ = startTag.TryGetAttributeString(default, "type"u8, out string? typeAttr);
                    _ = startTag.TryGetAttributeString(default, "minOccurs"u8, out string? minOccurs);
                    _ = startTag.TryGetAttributeString(default, "maxOccurs"u8, out string? maxOccurs);
                    bool nillable = startTag.TryGetAttributeValue(default, "nillable"u8, out ReadOnlySpan<byte> nilVal) &&
                                    (nilVal.SequenceEqual("true"u8) || nilVal.SequenceEqual("1"u8));

                    if (!string.IsNullOrEmpty(name))
                    {
                        bool isCollection = string.Equals(maxOccurs, "unbounded", StringComparison.OrdinalIgnoreCase) ||
                            (int.TryParse(maxOccurs, NumberStyles.None, CultureInfo.InvariantCulture, out int maxVal) && maxVal > 1);
                        bool isOptional = string.Equals(minOccurs, "0", StringComparison.Ordinal);
                        WsdlQName typeQName = typeAttr is not null
                            ? WsdlParsingSupport.ParseQName(typeAttr, ns, targetNs)
                            : new WsdlQName(WsdlNamespaces.XmlSchema, "string");
                        target.Members.Add(new SchemaMember
                        {
                            RawName = name,
                            TypeName = typeQName,
                            IsAttribute = false,
                            IsCollection = isCollection,
                            IsOptional = isOptional,
                            IsNullable = nillable,
                            NamespaceUri = memberNs,
                        });
                    }

                    SkipBody(ref reader, ref hasCurrent);
                    depth--;
                    ns.PopScope();
                }
                else if (local.SequenceEqual("attribute"u8))
                {
                    _ = startTag.TryGetAttributeString(default, "name"u8, out string? name);
                    _ = startTag.TryGetAttributeString(default, "type"u8, out string? typeAttr);
                    _ = startTag.TryGetAttributeString(default, "use"u8, out string? use);

                    if (!string.IsNullOrEmpty(name))
                    {
                        WsdlQName typeQName = typeAttr is not null
                            ? WsdlParsingSupport.ParseQName(typeAttr, ns, targetNs)
                            : new WsdlQName(WsdlNamespaces.XmlSchema, "string");
                        target.Members.Add(new SchemaMember
                        {
                            RawName = name,
                            TypeName = typeQName,
                            IsAttribute = true,
                            IsCollection = false,
                            IsOptional = !string.Equals(use, "required", StringComparison.Ordinal),
                            IsNullable = false,
                            NamespaceUri = string.Empty,
                        });
                    }

                    SkipBody(ref reader, ref hasCurrent);
                    depth--;
                    ns.PopScope();
                }
                else if (local.SequenceEqual("extension"u8))
                {
                    if (startTag.TryGetAttributeString(default, "base"u8, out string? baseAttr))
                        target.BaseType = WsdlParsingSupport.ParseQName(baseAttr, ns, targetNs);
                }
            }
        }
        finally
        {
            while (depth > 1)
            {
                ns.PopScope();
                depth--;
            }
        }
    }

    private static void ParseSimpleTypeEnums(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        Utf8XmlStartTag startTag,
        List<string> values)
    {
        int depth = 1;
        try
        {
            while (depth > 0 && hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    depth--;
                    if (depth > 0)
                        ns.PopScope();
                    hasCurrent = reader.Read();
                    continue;
                }

                if (reader.TokenType != XmlTokenType.StartElement)
                {
                    hasCurrent = reader.Read();
                    continue;
                }

                if (!startTag.TryReadStartTag(ref reader, ns, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: true))
                {
                    hasCurrent = false;
                    break;
                }

                depth++;
                if (!startTag.ElementNamespaceUriUtf8.SequenceEqual(WsdlParsingSupport.XmlSchemaNsUtf8))
                {
                    SkipBody(ref reader, ref hasCurrent);
                    depth--;
                    ns.PopScope();
                    continue;
                }

                ReadOnlySpan<byte> local = startTag.ElementLocalNameUtf8;
                if (local.SequenceEqual("annotation"u8))
                {
                    SkipBody(ref reader, ref hasCurrent);
                    depth--;
                    ns.PopScope();
                }
                else if (local.SequenceEqual("enumeration"u8))
                {
                    if (startTag.TryGetAttributeString(default, "value"u8, out string? enumVal))
                        values.Add(enumVal);

                    SkipBody(ref reader, ref hasCurrent);
                    depth--;
                    ns.PopScope();
                }
            }
        }
        finally
        {
            while (depth > 1)
            {
                ns.PopScope();
                depth--;
            }
        }
    }

    private static void SkipBody(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        int depth = 1;
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement)
                depth++;
            else if (reader.TokenType == XmlTokenType.EndElement)
                depth--;
            hasCurrent = reader.Read();
        }
    }
}
