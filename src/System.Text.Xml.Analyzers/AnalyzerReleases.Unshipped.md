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
