using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace CoreXml.Analyzers;

/// <summary>
/// Compilation-scoped cache of well-known CoreXml, companion, and legacy System.Xml metadata symbols.
/// Construct once per compilation inside <c>RegisterCompilationStartAction</c> so analyzers incur zero
/// per-node overhead when target packages are not referenced.
/// </summary>
internal sealed class WellKnownSymbols
{
    public WellKnownSymbols(Compilation compilation)
    {
        Compilation = compilation;

        // Core CoreXml
        StxXmlSerializer = compilation.GetTypeByMetadataName("CoreXml.XmlSerializer");
        StxXmlSerializerOptions = compilation.GetTypeByMetadataName("CoreXml.XmlSerializerOptions");
        StxXmlSerializerContext = compilation.GetTypeByMetadataName("CoreXml.Serialization.XmlSerializerContext");
        StxXmlSerializableAttribute = compilation.GetTypeByMetadataName("CoreXml.Serialization.XmlSerializableAttribute");
        StxXmlSourceGenerationOptionsAttribute = compilation.GetTypeByMetadataName("CoreXml.Serialization.XmlSourceGenerationOptionsAttribute");
        StxUtf8XmlReader = compilation.GetTypeByMetadataName("CoreXml.Utf8XmlReader");
        StxUtf8XmlWriter = compilation.GetTypeByMetadataName("CoreXml.Utf8XmlWriter");
        StxUtf8XmlStreamWriter = compilation.GetTypeByMetadataName("CoreXml.Utf8XmlStreamWriter");
        StxDomXmlDocument = compilation.GetTypeByMetadataName("CoreXml.Dom.XmlDocument");
        StxXmlElementView = compilation.GetTypeByMetadataName("CoreXml.Dom.XmlElementView");
        StxXmlAttributeView = compilation.GetTypeByMetadataName("CoreXml.Dom.XmlAttributeView");
        StxXmlNodeView = compilation.GetTypeByMetadataName("CoreXml.Dom.XmlNodeView");
        StxXmlDocumentNode = compilation.GetTypeByMetadataName("CoreXml.Nodes.XmlDocumentNode");
        StxXmlElementNode = compilation.GetTypeByMetadataName("CoreXml.Nodes.XmlElementNode");

        // Companion packages
        StxHttpClientXmlExtensions = compilation.GetTypeByMetadataName("CoreXml.Http.HttpClientXmlExtensions");
        StxHttpContentXmlExtensions = compilation.GetTypeByMetadataName("CoreXml.Http.HttpContentXmlExtensions");
        StxXmlContent = compilation.GetTypeByMetadataName("CoreXml.Http.XmlContent");
        StxAspNetCoreMvcBuilderExtensions = compilation.GetTypeByMetadataName("CoreXml.AspNetCore.CoreXmlMvcBuilderExtensions");
        StxAspNetCoreOptions = compilation.GetTypeByMetadataName("CoreXml.AspNetCore.CoreXmlOptions");
        StxXmlJsonTranscoder = compilation.GetTypeByMetadataName("CoreXml.Json.XmlJsonTranscoder");
        StxFhirDirectoryBridge = compilation.GetTypeByMetadataName("CoreXml.Json.AspNetCore.FhirDirectoryBridge");
        StxZstandardPipeReader = compilation.GetTypeByMetadataName("CoreXml.Compression.ZstandardPipeReader");
        StxZstandardPipeWriter = compilation.GetTypeByMetadataName("CoreXml.Compression.ZstandardPipeWriter");
        StxZstdXmlDirectoryStore = compilation.GetTypeByMetadataName("CoreXml.Compression.ZstdXmlDirectoryStore`1");
        StxUseSystemTextXmlAttribute = compilation.GetTypeByMetadataName("CoreXml.CoreWCF.UseCoreXmlAttribute");
        StxCoreWcfSecurityExtensions = compilation.GetTypeByMetadataName("CoreXml.CoreWCF.Security.CoreXmlCoreWcfSecurityExtensions");
        StxUtf8Canonicalizer = compilation.GetTypeByMetadataName("CoreXml.Cryptography.Utf8Canonicalizer");
        StxXmlEnvelopedSignature = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlEnvelopedSignature");
        StxXmlEncryption = compilation.GetTypeByMetadataName("CoreXml.Cryptography.XmlEncryption");
        StxXmlXPathExpression = compilation.GetTypeByMetadataName("CoreXml.XPath.XmlXPathExpression");
        StxXmlCompiledSchema = compilation.GetTypeByMetadataName("CoreXml.Schema.XmlCompiledSchema");
        StxSchematronSchema = compilation.GetTypeByMetadataName("CoreXml.Schematron.SchematronSchema");

        // Legacy BCL / ecosystem targets (for migration rules)
        BclXmlSerializer = compilation.GetTypeByMetadataName("System.Xml.Serialization.XmlSerializer");
        BclDataContractSerializer = compilation.GetTypeByMetadataName("System.Runtime.Serialization.DataContractSerializer");
        BclXmlDocument = compilation.GetTypeByMetadataName("System.Xml.XmlDocument");
        BclXmlReader = compilation.GetTypeByMetadataName("System.Xml.XmlReader");
        BclXmlWriter = compilation.GetTypeByMetadataName("System.Xml.XmlWriter");
        BclXElement = compilation.GetTypeByMetadataName("System.Xml.Linq.XElement");
        BclXDocument = compilation.GetTypeByMetadataName("System.Xml.Linq.XDocument");
        BclSignedXml = compilation.GetTypeByMetadataName("System.Security.Cryptography.Xml.SignedXml");
        BclEncryptedXml = compilation.GetTypeByMetadataName("System.Security.Cryptography.Xml.EncryptedXml");
        BclXPathExpression = compilation.GetTypeByMetadataName("System.Xml.XPath.XPathExpression");
        BclXmlSchemaSet = compilation.GetTypeByMetadataName("System.Xml.Schema.XmlSchemaSet");
    }

    public Compilation Compilation { get; }

    public INamedTypeSymbol? StxXmlSerializer { get; }
    public INamedTypeSymbol? StxXmlSerializerOptions { get; }
    public INamedTypeSymbol? StxXmlSerializerContext { get; }
    public INamedTypeSymbol? StxXmlSerializableAttribute { get; }
    public INamedTypeSymbol? StxXmlSourceGenerationOptionsAttribute { get; }
    public INamedTypeSymbol? StxUtf8XmlReader { get; }
    public INamedTypeSymbol? StxUtf8XmlWriter { get; }
    public INamedTypeSymbol? StxUtf8XmlStreamWriter { get; }
    public INamedTypeSymbol? StxDomXmlDocument { get; }
    public INamedTypeSymbol? StxXmlElementView { get; }
    public INamedTypeSymbol? StxXmlAttributeView { get; }
    public INamedTypeSymbol? StxXmlNodeView { get; }
    public INamedTypeSymbol? StxXmlDocumentNode { get; }
    public INamedTypeSymbol? StxXmlElementNode { get; }

    public INamedTypeSymbol? StxHttpClientXmlExtensions { get; }
    public INamedTypeSymbol? StxHttpContentXmlExtensions { get; }
    public INamedTypeSymbol? StxXmlContent { get; }
    public INamedTypeSymbol? StxAspNetCoreMvcBuilderExtensions { get; }
    public INamedTypeSymbol? StxAspNetCoreOptions { get; }
    public INamedTypeSymbol? StxXmlJsonTranscoder { get; }
    public INamedTypeSymbol? StxFhirDirectoryBridge { get; }
    public INamedTypeSymbol? StxZstandardPipeReader { get; }
    public INamedTypeSymbol? StxZstandardPipeWriter { get; }
    public INamedTypeSymbol? StxZstdXmlDirectoryStore { get; }
    public INamedTypeSymbol? StxUseSystemTextXmlAttribute { get; }
    public INamedTypeSymbol? StxCoreWcfSecurityExtensions { get; }
    public INamedTypeSymbol? StxUtf8Canonicalizer { get; }
    public INamedTypeSymbol? StxXmlEnvelopedSignature { get; }
    public INamedTypeSymbol? StxXmlEncryption { get; }
    public INamedTypeSymbol? StxXmlXPathExpression { get; }
    public INamedTypeSymbol? StxXmlCompiledSchema { get; }
    public INamedTypeSymbol? StxSchematronSchema { get; }

    public INamedTypeSymbol? BclXmlSerializer { get; }
    public INamedTypeSymbol? BclDataContractSerializer { get; }
    public INamedTypeSymbol? BclXmlDocument { get; }
    public INamedTypeSymbol? BclXmlReader { get; }
    public INamedTypeSymbol? BclXmlWriter { get; }
    public INamedTypeSymbol? BclXElement { get; }
    public INamedTypeSymbol? BclXDocument { get; }
    public INamedTypeSymbol? BclSignedXml { get; }
    public INamedTypeSymbol? BclEncryptedXml { get; }
    public INamedTypeSymbol? BclXPathExpression { get; }
    public INamedTypeSymbol? BclXmlSchemaSet { get; }

    public bool HasCore => StxXmlSerializer is not null;

    public static bool IsAotOrTrimmed(AnalyzerConfigOptionsProvider optionsProvider)
    {
        AnalyzerConfigOptions global = optionsProvider.GlobalOptions;
        return IsTrue(global, "build_property.PublishAot")
            || IsTrue(global, "build_property.IsAotCompatible")
            || IsTrue(global, "build_property.PublishTrimmed")
            || IsTrue(global, "build_property.EnableAotAnalyzer")
            || IsTrue(global, "build_property.EnableTrimAnalyzer");
    }

    private static bool IsTrue(AnalyzerConfigOptions options, string key) =>
        options.TryGetValue(key, out string? value)
        && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
