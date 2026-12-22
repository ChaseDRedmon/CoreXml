### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
STX1001 | System.Text.Xml.Usage | Warning | Invalid or mutually exclusive XML options configuration
STX1002 | System.Text.Xml.Usage | Warning | Do not mutate frozen or in-use XmlSerializerOptions
STX1003 | System.Text.Xml.Usage | Warning | Incompatible XmlSerializerOptions passed to async deserialization
STX1004 | System.Text.Xml.Security | Warning | Review DTD or external resource processing opt-in
STX1005 | System.Text.Xml.Usage | Warning | System.Xml.Serialization attribute is ignored by System.Text.Xml
STX1006 | System.Text.Xml.Usage | Warning | Invalid System.Text.Xml serialization attribute or XML NCName
STX1007 | System.Text.Xml.Usage | Warning | Dispose pooled or owned System.Text.Xml resource
STX1008 | System.Text.Xml.Usage | Warning | Do not escape XmlDocument view past using scope
STX1009 | System.Text.Xml.Usage | Warning | Complete System.Text.Xml streaming writer before disposing
STX1010 | System.Text.Xml.Usage | Warning | Unsafe Utf8XmlReader span access on segmented or escaped input
STX1011 | System.Text.Xml.Usage | Warning | Do not enumerate DeserializeAsyncEnumerable more than once
STX1012 | System.Text.Xml.AOT | Warning | Use XmlSerializableConverterFactory.CreateAotSafe in AOT or trimmed projects
STX2001 | System.Text.Xml.Performance | Warning | Cache and reuse XmlSerializerOptions instances
STX2002 | System.Text.Xml.AOT | Info | Prefer XmlSerializerContext overload over reflection serialization
STX2003 | System.Text.Xml.AOT | Warning | Pass XmlSerializerContext directly instead of wrapping in XmlSerializerOptions.TypeInfoResolver
STX2004 | System.Text.Xml.Performance | Info | Use XmlSerializer.SerializeToUtf8Bytes instead of Encoding.UTF8.GetBytes
STX2005 | System.Text.Xml.Performance | Info | Parse or deserialize UTF-8 bytes directly instead of decoding to string first
STX2006 | System.Text.Xml.Performance | Info | Use allocation-free UTF-8 equality helpers instead of string properties
STX2007 | System.Text.Xml.Performance | Info | Avoid repeated UTF-16 string tag encoding in Utf8XmlWriter loops
STX2008 | System.Text.Xml.Performance | Info | Reuse Utf8XmlWriter or Utf8XmlStreamWriter across loop iterations via Reset
STX2009 | System.Text.Xml.Performance | Info | Consider pooled read-only Dom.XmlDocument.Parse when tree is never mutated
STX2010 | System.Text.Xml.Performance | Info | Prefer HttpRequest.BodyReader or HttpResponse.BodyWriter pipes over Body streams
STX2050 | System.Text.Xml.Usage | Warning | Type passed to XmlSerializerContext is not registered via [XmlSerializable]
STX2051 | System.Text.Xml.Performance | Warning | XmlSourceGenerationMode.Metadata disables generated fast serialization handlers
STX2052 | System.Text.Xml.Usage | Warning | XmlSourceGenerationOptions applied without any [XmlSerializable] registrations
STX2053 | System.Text.Xml.Usage | Warning | PreserveObjectReferences requires UseDataContractAttributes = true
STX2054 | System.Text.Xml.Usage | Warning | XmlSerializerContext has no generated Default property; reference System.Text.Xml.SourceGeneration
STX2055 | System.Text.Xml.Performance | Warning | Defining System.Globalization.CultureInfo disables generated fast-write handlers
STX3001 | System.Text.Xml.Migration | Info | Migrate System.Xml.Serialization.XmlSerializer to System.Text.Xml.XmlSerializer
STX3002 | System.Text.Xml.Migration | Info | Migrate System.Xml.Serialization attribute to System.Text.Xml.Serialization
STX3003 | System.Text.Xml.Migration | Info | Migrate XmlAttributeOverrides to IXmlTypeInfoResolver.WithAddedModifier or XmlRootOverride
STX3004 | System.Text.Xml.Migration | Info | Migrate DataContractSerializer to System.Text.Xml with DataContractXmlTypeInfoResolver
STX3005 | System.Text.Xml.Migration | Info | Register IXmlSerializable types with XmlSerializableConverterFactory for System.Text.Xml
STX3006 | System.Text.Xml.Migration | Info | Migrate System.Xml.Serialization.XmlSerializerNamespaces to System.Text.Xml.Serialization
STX3010 | System.Text.Xml.Migration | Info | Migrate System.Xml.Linq types to System.Text.Xml.Nodes or Dom.XmlDocument
STX3011 | System.Text.Xml.Migration | Info | Migrate System.Xml.XmlDocument to Dom.XmlDocument or Nodes.XmlDocumentNode
STX3012 | System.Text.Xml.Migration | Info | Migrate System.Xml.XmlReader to Utf8XmlReader or CoreXmlReader
STX3013 | System.Text.Xml.Migration | Info | Migrate System.Xml.XmlWriter to Utf8XmlWriter or Utf8XmlStreamWriter
STX3014 | System.Text.Xml.Migration | Info | Migrate XmlSerializerAssembly or sgen to System.Text.Xml.SourceGeneration
STX4001 | System.Text.Xml.Performance | Info | Use PostAsXmlAsync/PutAsXmlAsync/PatchAsXmlAsync or XmlContent.Create instead of StringContent
STX4002 | System.Text.Xml.Performance | Info | Use streaming ReadFromXmlAsync or GetFromXmlAsync instead of buffering string or byte[]
STX4003 | System.Text.Xml.Performance | Info | Consider GetFromXmlAsAsyncEnumerable for streaming XML collection enumeration
STX4004 | System.Text.Xml.AOT | Info | Prefer XmlSerializerContext overload on HTTP XML extension methods and XmlContent.Create
STX4005 | System.Text.Xml.Usage | Warning | Type passed to HTTP XML helper is not registered on XmlSerializerContext
STX4006 | System.Text.Xml.Usage | Warning | Dispose HttpResponseMessage or standalone XmlContent
STX4007 | System.Text.Xml.Usage | Info | Forward CancellationToken to HTTP XML helper method
STX4008 | System.Text.Xml.Migration | Info | Migrate manual HttpClient + System.Xml.Serialization.XmlSerializer to System.Net.Http.Xml
STX4020 | System.Text.Xml.AOT | Warning | Pass XmlSerializerContext directly instead of wrapping in SystemTextXmlOptions
STX4021 | System.Text.Xml.Usage | Warning | Do not register both BCL XML formatters and System.Text.Xml formatters
STX4022 | System.Text.Xml.Usage | Warning | Do not mutate XmlSerializerOptions after passing to System.Text.Xml.AspNetCore
STX4023 | System.Text.Xml.Usage | Warning | Incompatible XmlSerializerOptions passed to System.Text.Xml.AspNetCore formatter
STX4024 | System.Text.Xml.Performance | Info | Avoid enabling AllowSynchronousIO when using System.Text.Xml.AspNetCore
STX4025 | System.Text.Xml.Usage | Warning | Invalid or reserved XML key written to ProblemDetails.Extensions
STX4026 | System.Text.Xml.AOT | Info | Use XmlSerializerContext and register [FromBody] models in System.Text.Xml.AspNetCore
STX4027 | System.Text.Xml.Migration | Info | Migrate Microsoft.AspNetCore.Mvc.Formatters.Xml to System.Text.Xml.AspNetCore
STX4040 | System.Text.Xml.Performance | Warning | Cache and reuse XmlJsonTranscoder and FhirDirectoryBridge instances
STX4041 | System.Text.Xml.Usage | Warning | Invalid XmlJsonTranscodeOptions configuration
STX4042 | System.Text.Xml.AOT | Info | Prefer XmlJsonTranscoder.FromContext over FromOptions when XmlSerializerContext is available
STX4043 | System.Text.Xml.Usage | Warning | Unsupported or incomplete model configuration for XmlJsonTranscoder
STX4044 | System.Text.Xml.Performance | Info | Consider streaming XmlJsonTranscoder instead of deserializing and re-serializing POCO
STX4045 | System.Text.Xml.Migration | Info | Migrate Newtonsoft.Json XML/JSON conversion to streaming System.Text.Xml.Json
STX4060 | System.Text.Xml.Security | Warning | Specify a finite maxDecompressedBytes limit on ZstandardPipeReader
STX4061 | System.Text.Xml.Usage | Warning | Dispose ZstandardPipeReader, ZstandardPipeWriter, or ZstdXmlDirectory resource properly
STX4062 | System.Text.Xml.Usage | Warning | Complete ZstandardPipeWriter before disposing after direct XmlSerializer.SerializeAsync
STX4063 | System.Text.Xml.AOT | Info | Prefer XmlSerializerContext overload on ZstandardPipeWriter.SerializeAsync
STX4064 | System.Text.Xml.Usage | Warning | Check the boolean return value of ZstdXmlDirectoryStore.TryWriteHttpAsync
STX4065 | System.Text.Xml.Security | Warning | Review ZstdXmlDictionary HTTP negotiation and RFC 9842 authorization requirements
STX4066 | System.Text.Xml.Performance | Warning | Build ZstdXmlDirectoryBuilder off the ASP.NET Core request path
STX5001 | System.Text.Xml.Usage | Warning | UseSystemTextXml is not supported with RPC, SOAP-encoded, or MessageVersion.None contracts
STX5002 | System.Text.Xml.Usage | Warning | Invalid SerializerContextType passed to UseSystemTextXml
STX5003 | System.Text.Xml.Usage | Warning | Unsupported operation signature or MessageContract shape for UseSystemTextXml
STX5004 | System.Text.Xml.Usage | Warning | Invalid PreserveObjectReferences or missing OperationContract with UseSystemTextXml
STX5005 | System.Text.Xml.Usage | Warning | Potential WSDL-to-wire attribute drift on XmlSerializerFormat DTO
STX5006 | System.Text.Xml.Performance | Info | Pass XmlSerializerContext type or enable FormatFaults on UseSystemTextXml
STX5007 | System.Text.Xml.Migration | Info | Migrate stock CoreWCF XML, MTOM, fault, or WS-Addressing usage to System.Text.Xml.CoreWCF
STX5010 | System.Text.Xml.Security | Warning | Register System.Text.Xml.CoreWCF.Security middleware before UseServiceModel
STX5011 | System.Text.Xml.Security | Warning | Dispose ValidatedSoapEnvelope, ValidatedSoapAttachmentPackage, or VerifiedSoapAttachment
STX5012 | System.Text.Xml.Usage | Warning | Invalid or incomplete System.Text.Xml.CoreWCF.Security configuration
STX5013 | System.Text.Xml.Security | Warning | Configure a shared ReplayCache for SOAP security validation options
STX5014 | System.Text.Xml.Security | Warning | Review SOAP security trust policy and body-protection scope
STX5015 | System.Text.Xml.Security | Info | Use WsTrustSerializer.ExtractIssuedSaml2AssertionUtf8 instead of reparsing with DOM
STX5016 | System.Text.Xml.Migration | Info | Migrate stock CoreWCF message security or manual SAML validation to System.Text.Xml.CoreWCF.Security
STX6001 | System.Text.Xml.Security | Warning | Dispose System.Text.Xml.Cryptography verified/decrypted result or admission resource
STX6002 | System.Text.Xml.Security | Warning | Consume VerifiedXmlSelection or DecryptedXmlResult instead of original untrusted XML bytes
STX6003 | System.Text.Xml.Security | Warning | Review weakened XML cryptography trust policy, key fallback, or broad WholeDocument selector
STX6004 | System.Text.Xml.Usage | Warning | Invalid System.Text.Xml.Cryptography profile, selector, ID rule, limits, or key ownership
STX6005 | System.Text.Xml.AOT | Info | Prefer XmlSerializerContext overload on System.Text.Xml.Cryptography serialization APIs
STX6006 | System.Text.Xml.Performance | Warning | Use streaming ComputeDigest instead of CanonicalizeToUtf8Bytes or ApplyToUtf8Bytes plus HashData
STX6007 | System.Text.Xml.Performance | Info | Prefer async streaming, fused serialize+sign/encrypt, or precompiled XPath filters
STX6008 | System.Text.Xml.Migration | Info | Migrate XmlDsigExcC14NTransform or legacy algorithm URIs to System.Text.Xml.Cryptography
STX6009 | System.Text.Xml.Migration | Info | Migrate SignedXml, EncryptedXml, or XmlDsigXPathTransform to System.Text.Xml.Cryptography
STX7001 | System.Text.Xml.Usage | Warning | Invalid XmlNamespaceContext mutation, reserved prefix, or XPath budget/options
STX7002 | System.Text.Xml.Usage | Warning | Invalid XPath 1.0 syntax, undeclared namespace prefix, or scalar AsNodeSet misuse
STX7003 | System.Text.Xml.Usage | Warning | Do not escape XmlXPathDocument or XmlXPathNode past using Dom.XmlDocument scope
STX7004 | System.Text.Xml.Performance | Warning | Cache compiled XmlXPathExpression or reuse XmlXPathDocument across queries
STX7005 | System.Text.Xml.Performance | Info | Use typed EvaluateString/Boolean/Number/NodeSet or SelectSingleNode instead of intermediate wrappers
STX7006 | System.Text.Xml.Migration | Info | Migrate System.Xml.XPath to System.Text.Xml.XPath
STX7007 | System.Text.Xml.Usage | Warning | Check XmlSchemaValidationResult.IsValid and use valid schema set/options
STX7008 | System.Text.Xml.Security | Warning | Review disabled XSD validation checks or unvalidated IXmlSchemaResolver I/O
STX7009 | System.Text.Xml.Performance | Warning | Cache compiled XmlCompiledSchema and avoid per-call default XmlSchemaValidationOptions
STX7010 | System.Text.Xml.Performance | Info | Pass UTF-8 bytes directly or use ValidateAsync inside async methods
STX7011 | System.Text.Xml.Migration | Info | Migrate System.Xml.Schema validation to System.Text.Xml.Schema.XmlCompiledSchema
STX7013 | System.Text.Xml.Usage | Warning | Check SchematronReport.IsValid, inspect Truncated, and use valid Schematron options
STX7014 | System.Text.Xml.Security | Warning | Review unvalidated ISchematronIncludeResolver I/O or forward CancellationToken
STX7015 | System.Text.Xml.Performance | Warning | Cache compiled SchematronSchema and reuse Dom.XmlDocument across validations
STX7016 | System.Text.Xml.Migration | Info | Migrate XslCompiledTransform-based Schematron to native System.Text.Xml.Schematron
STX7020 | System.Text.Xml.Performance | Warning | Cache compiled XmlXPath2Expression instead of recompiling or calling extension helpers inside loops
STX7021 | System.Text.Xml.Performance | Info | Prefer typed EvaluateBoolean/Decimal/Double/String/Nodes over Evaluate(...).EffectiveBooleanValue() or AsNodes()
STX7022 | System.Text.Xml.Security | Warning | Review unsafe RegexMatchTimeout or unjailed XPath 2.0 / RELAX NG resolver I/O
STX7023 | System.Text.Xml.Usage | Warning | Check RelaxNgValidationResult.IsValid or NvdlValidationResult.IsValid and inspect Truncated
STX7024 | System.Text.Xml.Performance | Warning | Cache compiled RelaxNgSchema/NvdlSchema and prefer UTF-8 spans or ValidateAsync in async methods
STX8001 | System.Text.Xml.Security | Warning | Review dangerous ZIP/OPC security opt-ins and unbounded zip-bomb limits
STX8002 | System.Text.Xml.Usage | Warning | Invalid stored-first entry ordering or overlapping part stream/writer on ZIP/OPC writer
STX8003 | System.Text.Xml.Usage | Warning | Call Finish() on ZIP/OPC writer or use await using and CompleteAsync() for async XmlZipXmlPartWriter
STX8004 | System.Text.Xml.Performance | Info | Prefer streaming OpenPartXmlReader/OpenPartXmlWriter over full-part buffering or UTF-16 decoding
STX8005 | System.Text.Xml.Migration | Info | Migrate System.IO.Packaging.Package or ZipArchive with XML APIs to System.Text.Xml.Packaging.Zip
STX8010 | System.Text.Xml.Security | Warning | Weakened SvgSanitizerOptions policy or high-risk SVG allowlist entry
STX8011 | System.Text.Xml.Performance | Warning | Cache SvgSanitizer instance and avoid UTF-8 string decode before Sanitize
STX8020 | System.Text.Xml.Security | Warning | Avoid raw XML injection or disabled escaping in patcher and localization APIs
STX8021 | System.Text.Xml.Usage | Warning | Emit output from XmlSpanPatcher instead of original XmlTriviaDocument or discarding edits
STX8022 | System.Text.Xml.Performance | Info | Pass UTF-8 bytes directly to XmlTriviaDocument.Parse and use UTF-8 GetAttribute in loops
STX8030 | System.Text.Xml.Security | Warning | Review unsafe SSRF, DTD, or path-disclosure opt-in in Catalogs, Linking, or DtdInfoset
STX8031 | System.Text.Xml.Security | Warning | Handle CatalogResolutionStatus.MappedNotFound and avoid unjailed externalCatalogLoader I/O
STX8032 | System.Text.Xml.Performance | Warning | Cache XmlCatalog, parse XLinkGraph from UTF-8 bytes, and avoid UTF-8 string decoding
STX8100 | System.Text.Xml.Security | Warning | Do not call XadesTimestampCodec.CreateSyntheticTimestampToken outside test projects
STX8101 | System.Text.Xml.Security | Warning | Incomplete XAdES/ASiC configuration, verification order, or ignored IsValid
STX8102 | System.Text.Xml.Security | Warning | Weakened SAML 2.0 verification or unverified metadata parsing
STX8103 | System.Text.Xml.Security | Warning | Weakened AS4 / ebMS 3.0 replay cache, P-Mode, or GZip decompression limits
STX8104 | System.Text.Xml.Security | Warning | Ignored ISO 20022 LAU/validation result or disabled envelope compliance check
STX8105 | System.Text.Xml.Migration | Info | Migrate manual SignedXml or Microsoft.IdentityModel.Tokens.Saml2 code to System.Text.Xml.Saml2 or XAdES
STX8200 | System.Text.Xml.Usage | Warning | Check vertical validation, delivery, and path-containment results
STX8201 | System.Text.Xml.Security | Warning | Review weakened vertical security, DTD, network, privacy, or compliance opt-ins
STX8202 | System.Text.Xml.Security | Warning | Validate build-file paths with BuildPathContainmentPolicy
STX8203 | System.Text.Xml.Performance | Warning | Cache compiled vertical assets and prefer UTF-8 fast paths
STX9001 | System.Text.Xml.Security | Warning | Deprecated Stage-2 XML security profile preset; migrate to strict classical replacement
STX9002 | System.Text.Xml.Security | Warning | Classical RSA or elliptic-curve key below strict classical floor (RSA-3072 / P-384)
STX9003 | System.Text.Xml.Security | Warning | Deprecated or weak classical XML cryptographic algorithm enum usage
STX9004 | System.Text.Xml.Security | Info | Dependency on System.Text.Xml.Cryptography.Legacy or LegacyCompat security tier API
STX9005 | System.Text.Xml.Security | Info | Prefer RSA-PSS or ECDSA P-384+ over RSASSA-PKCS1-v1_5 signature algorithms
STX9006 | System.Text.Xml.Security | Warning | Unauthenticated legacy AES-CBC encryption used without outer-signature guard
STX9007 | System.Text.Xml.Security | Warning | Deprecated legacy cryptography API scheduled for removal from Legacy
STX9008 | System.Text.Xml.Security | Disabled | Post-quantum or transition preset available for active classical preset
STX9009 | System.Text.Xml.Security | Warning | Evicted legacy algorithm URI passed outside System.Text.Xml.Cryptography.Legacy
