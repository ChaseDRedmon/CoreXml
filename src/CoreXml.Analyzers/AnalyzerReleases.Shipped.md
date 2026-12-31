## Release 0.2.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
CXML1001 | CoreXml.Usage | Warning | Invalid or mutually exclusive XML options configuration
CXML1002 | CoreXml.Usage | Warning | Do not mutate frozen or in-use XmlSerializerOptions
CXML1003 | CoreXml.Usage | Warning | Incompatible XmlSerializerOptions passed to async deserialization
CXML1004 | CoreXml.Security | Warning | Review DTD or external resource processing opt-in
CXML1005 | CoreXml.Usage | Warning | System.Xml.Serialization attribute is ignored by CoreXml
CXML1006 | CoreXml.Usage | Warning | Invalid CoreXml serialization attribute or XML NCName
CXML1007 | CoreXml.Usage | Warning | Dispose pooled or owned CoreXml resource
CXML1008 | CoreXml.Usage | Warning | Do not escape XmlDocument view past using scope
CXML1009 | CoreXml.Usage | Warning | Complete CoreXml streaming writer before disposing
CXML1010 | CoreXml.Usage | Warning | Unsafe Utf8XmlReader span access on segmented or escaped input
CXML1011 | CoreXml.Usage | Warning | Do not enumerate DeserializeAsyncEnumerable more than once
CXML1012 | CoreXml.AOT | Warning | Use XmlSerializableConverterFactory.CreateAotSafe in AOT or trimmed projects
CXML1013 | CoreXml.Security | Warning | Review unbounded or excessive CoreXml resource quota
CXML1014 | CoreXml.Security | Warning | Review disabled pooled buffer zeroing opt-out
CXML2001 | CoreXml.Performance | Warning | Cache and reuse XmlSerializerOptions instances
CXML2002 | CoreXml.AOT | Info | Prefer XmlSerializerContext overload over reflection serialization
CXML2003 | CoreXml.AOT | Warning | Pass XmlSerializerContext directly instead of wrapping in XmlSerializerOptions.TypeInfoResolver
CXML2004 | CoreXml.Performance | Info | Use XmlSerializer.SerializeToUtf8Bytes instead of Encoding.UTF8.GetBytes
CXML2005 | CoreXml.Performance | Info | Parse or deserialize UTF-8 bytes directly instead of decoding to string first
CXML2006 | CoreXml.Performance | Info | Use allocation-free UTF-8 equality helpers instead of string properties
CXML2007 | CoreXml.Performance | Info | Avoid repeated UTF-16 string tag encoding in Utf8XmlWriter loops
CXML2008 | CoreXml.Performance | Info | Reuse Utf8XmlWriter or Utf8XmlStreamWriter across loop iterations via Reset
CXML2009 | CoreXml.Performance | Info | Consider pooled read-only Dom.XmlDocument.Parse when tree is never mutated
CXML2010 | CoreXml.Performance | Info | Prefer HttpRequest.BodyReader or HttpResponse.BodyWriter pipes over Body streams
CXML2050 | CoreXml.Usage | Warning | Type passed to XmlSerializerContext is not registered via [XmlSerializable]
CXML2051 | CoreXml.Performance | Warning | XmlSourceGenerationMode.Metadata disables generated fast serialization handlers
CXML2052 | CoreXml.Usage | Warning | XmlSourceGenerationOptions applied without any [XmlSerializable] registrations
CXML2053 | CoreXml.Usage | Warning | PreserveObjectReferences requires UseDataContractAttributes = true
CXML2054 | CoreXml.Usage | Warning | XmlSerializerContext has no generated Default property; reference CoreXml.SourceGeneration
CXML2055 | CoreXml.Performance | Warning | Defining System.Globalization.CultureInfo disables generated fast-write handlers
CXML3001 | CoreXml.Migration | Info | Migrate System.Xml.Serialization.XmlSerializer to CoreXml.XmlSerializer
CXML3002 | CoreXml.Migration | Info | Migrate System.Xml.Serialization attribute to CoreXml.Serialization
CXML3003 | CoreXml.Migration | Info | Migrate XmlAttributeOverrides to IXmlTypeInfoResolver.WithAddedModifier or XmlRootOverride
CXML3004 | CoreXml.Migration | Info | Migrate DataContractSerializer to CoreXml with DataContractXmlTypeInfoResolver
CXML3005 | CoreXml.Migration | Info | Register IXmlSerializable types with XmlSerializableConverterFactory for CoreXml
CXML3006 | CoreXml.Migration | Info | Migrate System.Xml.Serialization.XmlSerializerNamespaces to CoreXml.Serialization
CXML3010 | CoreXml.Migration | Info | Migrate System.Xml.Linq types to CoreXml.Nodes or Dom.XmlDocument
CXML3011 | CoreXml.Migration | Info | Migrate System.Xml.XmlDocument to Dom.XmlDocument or Nodes.XmlDocumentNode
CXML3012 | CoreXml.Migration | Info | Migrate System.Xml.XmlReader to Utf8XmlReader or CoreXmlReader
CXML3013 | CoreXml.Migration | Info | Migrate System.Xml.XmlWriter to Utf8XmlWriter or Utf8XmlStreamWriter
CXML3014 | CoreXml.Migration | Info | Migrate XmlSerializerAssembly or sgen to CoreXml.SourceGeneration
CXML4001 | CoreXml.Performance | Info | Use PostAsXmlAsync/PutAsXmlAsync/PatchAsXmlAsync or XmlContent.Create instead of StringContent
CXML4002 | CoreXml.Performance | Info | Use streaming ReadFromXmlAsync or GetFromXmlAsync instead of buffering string or byte[]
CXML4003 | CoreXml.Performance | Info | Consider GetFromXmlAsAsyncEnumerable for streaming XML collection enumeration
CXML4004 | CoreXml.AOT | Info | Prefer XmlSerializerContext overload on HTTP XML extension methods and XmlContent.Create
CXML4005 | CoreXml.Usage | Warning | Type passed to HTTP XML helper is not registered on XmlSerializerContext
CXML4006 | CoreXml.Usage | Warning | Dispose HttpResponseMessage or standalone XmlContent
CXML4007 | CoreXml.Usage | Info | Forward CancellationToken to HTTP XML helper method
CXML4008 | CoreXml.Migration | Info | Migrate manual HttpClient + System.Xml.Serialization.XmlSerializer to CoreXml.Http
CXML4020 | CoreXml.AOT | Warning | Pass XmlSerializerContext directly instead of wrapping in CoreXmlOptions
CXML4021 | CoreXml.Usage | Warning | Do not register both BCL XML formatters and CoreXml formatters
CXML4022 | CoreXml.Usage | Warning | Do not mutate XmlSerializerOptions after passing to CoreXml.AspNetCore
CXML4023 | CoreXml.Usage | Warning | Incompatible XmlSerializerOptions passed to CoreXml.AspNetCore formatter
CXML4024 | CoreXml.Performance | Info | Avoid enabling AllowSynchronousIO when using CoreXml.AspNetCore
CXML4025 | CoreXml.Usage | Warning | Invalid or reserved XML key written to ProblemDetails.Extensions
CXML4026 | CoreXml.AOT | Info | Use XmlSerializerContext and register [FromBody] models in CoreXml.AspNetCore
CXML4027 | CoreXml.Migration | Info | Migrate Microsoft.AspNetCore.Mvc.Formatters.Xml to CoreXml.AspNetCore
CXML4040 | CoreXml.Performance | Warning | Cache and reuse XmlJsonTranscoder and FhirDirectoryBridge instances
CXML4041 | CoreXml.Usage | Warning | Invalid XmlJsonTranscodeOptions configuration
CXML4042 | CoreXml.AOT | Info | Prefer XmlJsonTranscoder.FromContext over FromOptions when XmlSerializerContext is available
CXML4043 | CoreXml.Usage | Warning | Unsupported or incomplete model configuration for XmlJsonTranscoder
CXML4044 | CoreXml.Performance | Info | Consider streaming XmlJsonTranscoder instead of deserializing and re-serializing POCO
CXML4045 | CoreXml.Migration | Info | Migrate Newtonsoft.Json XML/JSON conversion to streaming CoreXml.Json
CXML4060 | CoreXml.Security | Warning | Specify a finite maxDecompressedBytes limit on ZstandardPipeReader
CXML4061 | CoreXml.Usage | Warning | Dispose ZstandardPipeReader, ZstandardPipeWriter, or ZstdXmlDirectory resource properly
CXML4062 | CoreXml.Usage | Warning | Complete ZstandardPipeWriter before disposing after direct XmlSerializer.SerializeAsync
CXML4063 | CoreXml.AOT | Info | Prefer XmlSerializerContext overload on ZstandardPipeWriter.SerializeAsync
CXML4064 | CoreXml.Usage | Warning | Check the boolean return value of ZstdXmlDirectoryStore.TryWriteHttpAsync
CXML4065 | CoreXml.Security | Warning | Review ZstdXmlDictionary HTTP negotiation and RFC 9842 authorization requirements
CXML4066 | CoreXml.Performance | Warning | Build ZstdXmlDirectoryBuilder off the ASP.NET Core request path
CXML5001 | CoreXml.Usage | Warning | UseCoreXml is not supported with RPC, SOAP-encoded, or MessageVersion.None contracts
CXML5002 | CoreXml.Usage | Warning | Invalid SerializerContextType passed to UseCoreXml
CXML5003 | CoreXml.Usage | Warning | Unsupported operation signature or MessageContract shape for UseCoreXml
CXML5004 | CoreXml.Usage | Warning | Invalid PreserveObjectReferences or missing OperationContract with UseCoreXml
CXML5005 | CoreXml.Usage | Warning | Potential WSDL-to-wire attribute drift on XmlSerializerFormat DTO
CXML5006 | CoreXml.Performance | Info | Pass XmlSerializerContext type or enable FormatFaults on UseCoreXml
CXML5007 | CoreXml.Migration | Info | Migrate stock CoreWCF XML, MTOM, fault, or WS-Addressing usage to CoreXml.CoreWCF
CXML5010 | CoreXml.Security | Warning | Register CoreXml.CoreWCF.Security middleware before UseServiceModel
CXML5011 | CoreXml.Security | Warning | Dispose ValidatedSoapEnvelope, ValidatedSoapAttachmentPackage, or VerifiedSoapAttachment
CXML5012 | CoreXml.Usage | Warning | Invalid or incomplete CoreXml.CoreWCF.Security configuration
CXML5013 | CoreXml.Security | Warning | Configure a shared ReplayCache for SOAP security validation options
CXML5014 | CoreXml.Security | Warning | Review SOAP security trust policy and body-protection scope
CXML5015 | CoreXml.Security | Info | Use WsTrustSerializer.ExtractIssuedSaml2AssertionUtf8 instead of reparsing with DOM
CXML5016 | CoreXml.Migration | Info | Migrate stock CoreWCF message security or manual SAML validation to CoreXml.CoreWCF.Security
CXML6001 | CoreXml.Security | Warning | Dispose CoreXml.Cryptography verified/decrypted result or admission resource
CXML6002 | CoreXml.Security | Warning | Consume VerifiedXmlSelection or DecryptedXmlResult instead of original untrusted XML bytes
CXML6003 | CoreXml.Security | Warning | Review weakened XML cryptography trust policy, key fallback, or broad WholeDocument selector
CXML6004 | CoreXml.Usage | Warning | Invalid CoreXml.Cryptography profile, selector, ID rule, limits, or key ownership
CXML6005 | CoreXml.AOT | Info | Prefer XmlSerializerContext overload on CoreXml.Cryptography serialization APIs
CXML6006 | CoreXml.Performance | Warning | Use streaming ComputeDigest instead of CanonicalizeToUtf8Bytes or ApplyToUtf8Bytes plus HashData
CXML6007 | CoreXml.Performance | Info | Prefer async streaming, fused serialize+sign/encrypt, or precompiled XPath filters
CXML6008 | CoreXml.Migration | Info | Migrate XmlDsigExcC14NTransform or legacy algorithm URIs to CoreXml.Cryptography
CXML6009 | CoreXml.Migration | Info | Migrate SignedXml, EncryptedXml, or XmlDsigXPathTransform to CoreXml.Cryptography
CXML7001 | CoreXml.Usage | Warning | Invalid XmlNamespaceContext mutation, reserved prefix, or XPath budget/options
CXML7002 | CoreXml.Usage | Warning | Invalid XPath 1.0 syntax, undeclared namespace prefix, or scalar AsNodeSet misuse
CXML7003 | CoreXml.Usage | Warning | Do not escape XmlXPathDocument or XmlXPathNode past using Dom.XmlDocument scope
CXML7004 | CoreXml.Performance | Warning | Cache compiled XmlXPathExpression or reuse XmlXPathDocument across queries
CXML7005 | CoreXml.Performance | Info | Use typed EvaluateString/Boolean/Number/NodeSet or SelectSingleNode instead of intermediate wrappers
CXML7006 | CoreXml.Migration | Info | Migrate System.Xml.XPath to CoreXml.XPath
CXML7007 | CoreXml.Usage | Warning | Check XmlSchemaValidationResult.IsValid and use valid schema set/options
CXML7008 | CoreXml.Security | Warning | Review disabled XSD validation checks or unvalidated IXmlSchemaResolver I/O
CXML7009 | CoreXml.Performance | Warning | Cache compiled XmlCompiledSchema and avoid per-call default XmlSchemaValidationOptions
CXML7010 | CoreXml.Performance | Info | Pass UTF-8 bytes directly or use ValidateAsync inside async methods
CXML7011 | CoreXml.Migration | Info | Migrate System.Xml.Schema validation to CoreXml.Schema.XmlCompiledSchema
CXML7013 | CoreXml.Usage | Warning | Check SchematronReport.IsValid, inspect Truncated, and use valid Schematron options
CXML7014 | CoreXml.Security | Warning | Review unvalidated ISchematronIncludeResolver I/O or forward CancellationToken
CXML7015 | CoreXml.Performance | Warning | Cache compiled SchematronSchema and reuse Dom.XmlDocument across validations
CXML7016 | CoreXml.Migration | Info | Migrate XslCompiledTransform-based Schematron to native CoreXml.Schematron
CXML7020 | CoreXml.Performance | Warning | Cache compiled XmlXPath2Expression instead of recompiling or calling extension helpers inside loops
CXML7021 | CoreXml.Performance | Info | Prefer typed EvaluateBoolean/Decimal/Double/String/Nodes over Evaluate(...).EffectiveBooleanValue() or AsNodes()
CXML7022 | CoreXml.Security | Warning | Review unsafe RegexMatchTimeout or unjailed XPath 2.0 / RELAX NG resolver I/O
CXML7023 | CoreXml.Usage | Warning | Check RelaxNgValidationResult.IsValid or NvdlValidationResult.IsValid and inspect Truncated
CXML7024 | CoreXml.Performance | Warning | Cache compiled RelaxNgSchema/NvdlSchema and prefer UTF-8 spans or ValidateAsync in async methods
CXML8001 | CoreXml.Security | Warning | Review dangerous ZIP/OPC security opt-ins and unbounded zip-bomb limits
CXML8002 | CoreXml.Usage | Warning | Invalid stored-first entry ordering or overlapping part stream/writer on ZIP/OPC writer
CXML8003 | CoreXml.Usage | Warning | Call Finish() on ZIP/OPC writer or use await using and CompleteAsync() for async XmlZipXmlPartWriter
CXML8004 | CoreXml.Performance | Info | Prefer streaming OpenPartXmlReader/OpenPartXmlWriter over full-part buffering or UTF-16 decoding
CXML8005 | CoreXml.Migration | Info | Migrate System.IO.Packaging.Package or ZipArchive with XML APIs to CoreXml.Packaging.Zip
CXML8010 | CoreXml.Security | Warning | Weakened SvgSanitizerOptions policy or high-risk SVG allowlist entry
CXML8011 | CoreXml.Performance | Warning | Cache SvgSanitizer instance and avoid UTF-8 string decode before Sanitize
CXML8020 | CoreXml.Security | Warning | Avoid raw XML injection or disabled escaping in patcher and localization APIs
CXML8021 | CoreXml.Usage | Warning | Emit output from XmlSpanPatcher instead of original XmlTriviaDocument or discarding edits
CXML8022 | CoreXml.Performance | Info | Pass UTF-8 bytes directly to XmlTriviaDocument.Parse and use UTF-8 GetAttribute in loops
CXML8030 | CoreXml.Security | Warning | Review unsafe SSRF, DTD, or path-disclosure opt-in in Catalogs, Linking, or DtdInfoset
CXML8031 | CoreXml.Security | Warning | Handle CatalogResolutionStatus.MappedNotFound and avoid unjailed externalCatalogLoader I/O
CXML8032 | CoreXml.Performance | Warning | Cache XmlCatalog, parse XLinkGraph from UTF-8 bytes, and avoid UTF-8 string decoding
CXML8100 | CoreXml.Security | Warning | Do not call XadesTimestampCodec.CreateSyntheticTimestampToken outside test projects
CXML8101 | CoreXml.Security | Warning | Incomplete XAdES/ASiC configuration, verification order, or ignored IsValid
CXML8102 | CoreXml.Security | Warning | Weakened SAML 2.0 verification or unverified metadata parsing
CXML8103 | CoreXml.Security | Warning | Weakened AS4 / ebMS 3.0 replay cache, P-Mode, or GZip decompression limits
CXML8104 | CoreXml.Security | Warning | Ignored ISO 20022 LAU/validation result or disabled envelope compliance check
CXML8105 | CoreXml.Migration | Info | Migrate manual SignedXml or Microsoft.IdentityModel.Tokens.Saml2 code to CoreXml.Saml2 or XAdES
CXML8200 | CoreXml.Usage | Warning | Check vertical validation, delivery, and path-containment results
CXML8201 | CoreXml.Security | Warning | Review weakened vertical security, DTD, network, privacy, or compliance opt-ins
CXML8202 | CoreXml.Security | Warning | Validate build-file paths with BuildPathContainmentPolicy
CXML8203 | CoreXml.Performance | Warning | Cache compiled vertical assets and prefer UTF-8 fast paths
CXML9001 | CoreXml.Security | Warning | Deprecated Stage-2 XML security profile preset; migrate to strict classical replacement
CXML9002 | CoreXml.Security | Warning | Classical RSA or elliptic-curve key below strict classical floor (RSA-3072 / P-384)
CXML9003 | CoreXml.Security | Warning | Deprecated or weak classical XML cryptographic algorithm enum usage
CXML9004 | CoreXml.Security | Info | Dependency on CoreXml.Cryptography.Legacy or LegacyCompat security tier API
CXML9005 | CoreXml.Security | Info | Prefer RSA-PSS or ECDSA P-384+ over RSASSA-PKCS1-v1_5 signature algorithms
CXML9006 | CoreXml.Security | Warning | Unauthenticated legacy AES-CBC encryption used without outer-signature guard
CXML9007 | CoreXml.Security | Warning | Deprecated legacy cryptography API scheduled for removal from Legacy
CXML9008 | CoreXml.Security | Disabled | Post-quantum or transition preset available for active classical preset
CXML9009 | CoreXml.Security | Warning | Evicted legacy algorithm URI passed outside CoreXml.Cryptography.Legacy

## Release 0.4.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
CXML1015 | CoreXml.Security | Info | CoreSecurityQuotaAnalyzer
CXML6010 | CoreXml.Security | Warning | XmlCryptographyAnalyzer
