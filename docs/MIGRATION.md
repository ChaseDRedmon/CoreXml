# Migrating to CoreXml

This guide provides side-by-side **Before / After** patterns for migrating off legacy `System.Xml.Serialization.XmlSerializer`, `DataContractSerializer`, `XDocument` / `XmlDocument` / `XmlReader` / `XmlWriter`, and `System.Security.Cryptography.Xml` (`SignedXml` / `EncryptedXml`).

> **Scope note:** `CoreXml` is pre-1.0 (`0.4.0`) and enforces secure-by-default limits (`AllowDtd = false`, bounded quotas, fail-closed crypto). Intentional differences from legacy `System.Xml` are documented in [`DIV-01`–`DIV-10` in CONFORMANCE.md](CONFORMANCE.md#intentional-security--specification-divergences-div-01div-10). This guide does not claim blanket `System.Xml` parity.

---

## 1. `System.Xml.Serialization.XmlSerializer` → `CoreXml.XmlSerializer`

`CoreXml.XmlSerializer` replaces stateful, instance-per-type `new System.Xml.Serialization.XmlSerializer(typeof(T))` objects with static, thread-safe methods parameterized by frozen `XmlSerializerOptions` or a compile-time `XmlSerializerContext`.

### Basic Serialize / Deserialize

**Before (`System.Xml`):**

```csharp
using System.IO;
using System.Xml.Serialization;

var serializer = new XmlSerializer(typeof(Order));
using var ms = new MemoryStream();
serializer.Serialize(ms, order);

ms.Position = 0;
var copy = (Order?)serializer.Deserialize(ms);
var fromString = (Order?)serializer.Deserialize(new StringReader(xml));
```

**After (`CoreXml` — Reflection or NativeAOT Source Generation):**

```csharp
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;

// UTF-8 directly (no intermediate string or MemoryStream required):
byte[] utf8 = Serializer.SerializeToUtf8Bytes(order, OrderContext.Default);
Order? copy = Serializer.Deserialize<Order>(utf8, OrderContext.Default);

// Stream and string overloads are also static:
Serializer.Serialize(stream, order, OrderContext.Default);
Order? fromString = Serializer.Deserialize<Order>(xml, OrderContext.Default);

[XmlSerializable(typeof(Order))]
public sealed partial class OrderContext : XmlSerializerContext;
```

### Attributes & Ordering

**Before (`System.Xml.Serialization`):**

```csharp
using System.Xml.Serialization;

[XmlRoot(ElementName = "order", Namespace = "urn:orders")]
public sealed class Order
{
    [XmlAttribute(AttributeName = "id")]
    public int Id { get; set; }

    [XmlElement(ElementName = "line", Namespace = "urn:orders", Order = 1)]
    public List<LineItem> Lines { get; set; } = [];
}
```

**After (`CoreXml.Serialization`):**

```csharp
using CoreXml.Serialization;

[XmlRoot("order", Namespace = "urn:orders")]
public sealed class Order
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("line", Namespace = "urn:orders", IsUnwrapped = true)]
    [XmlPropertyOrder(1)]
    public List<LineItem> Lines { get; set; } = [];
}
```

> **Quirks & Differences:**
> - **Child namespaces (`DIV-09`):** Unlike BCL `XmlSerializer`, `[XmlRoot(Namespace = "...")]` does **not** automatically flow onto unattributed child elements. Specify `Namespace` explicitly on qualified child members.
> - **Repeated sibling collections:** Set `IsUnwrapped = true` on `[XmlElement]` when migrating repeated sibling `<line>` elements.
> - **Root primitive names (`DIV-10`):** Standalone primitives use CLR names (`<String>`, `<Int32>`) unless overridden with `XmlRootOverride`.
> - **`XmlAttributeOverrides` (`CXML3003`):** Replace dynamic `XmlAttributeOverrides` with `IXmlTypeInfoResolver.WithAddedModifier` or `XmlRootOverride`.
> - **`IXmlSerializable` (`CXML3005`, `CXML1012`):** Register custom `IXmlSerializable` types explicitly via `XmlSerializableConverterFactory.CreateAotSafe().Register<T>()` (for trim/NativeAOT) or `XmlSerializableConverter<T>`.
> - **`[XmlSerializerAssembly]` / `sgen` (`CXML3014`):** Replace build-time `sgen` assemblies with the `CoreXml.SourceGeneration` Roslyn analyzer and `[XmlSerializable(typeof(T))]` contexts.
> - **Whitespace & `xsi:nil` (`DIV-07`, `DIV-08`):** Pure-whitespace string content is preserved verbatim, and `xsi:nil="true"` binds to `null` for nullable reference types.

---

## 2. `DataContractSerializer` → `DataContractXmlTypeInfoResolver`

`CoreXml` honors `[DataContract]`, `[DataMember]`, `[CollectionDataContract]`, `[IgnoreDataMember]`, `[KnownType]`, `[EnumMember]`, `Order`, `EmitDefaultValue`, and `IsReference` without depending on `System.Runtime.Serialization.Xml`.

### Reflection & Source-Generated `DataContract`

**Before (`DataContractSerializer`):**

```csharp
using System.Runtime.Serialization;

var dcs = new DataContractSerializer(typeof(Invoice));
using var ms = new MemoryStream();
dcs.WriteObject(ms, invoice);
ms.Position = 0;
var copy = (Invoice?)dcs.ReadObject(ms);
```

**After (`CoreXml` — Runtime Resolver):**

```csharp
using CoreXml;
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;

private static readonly XmlSerializerOptions s_dcOptions =
    DataContractXmlTypeInfoResolver.CreateOptions();

byte[] utf8 = Serializer.SerializeToUtf8Bytes(invoice, s_dcOptions);
Invoice? copy = Serializer.Deserialize<Invoice>(utf8, s_dcOptions);
```

**After (`CoreXml` — NativeAOT Source Generation):**

```csharp
using CoreXml.Serialization;

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(Invoice))]
public sealed partial class InvoiceContext : XmlSerializerContext;
```

### Reference Preservation & CoreWCF

| Legacy Option | `CoreXml` Equivalent |
| --- | --- |
| `new DataContractSerializerSettings { PreserveObjectReferences = true }` | `XmlSerializerOptions.ReferenceHandler = XmlReferenceHandler.PreserveDataContract` |
| Honor `[DataContract(IsReference = true)]` only | `XmlSerializerOptions.ReferenceHandler = XmlReferenceHandler.PreserveDataContractIsReference` |
| `CoreWCF` stock `DataContractSerializer` | Add `[UseCoreXml]` (reflection) or `[UseCoreXml(typeof(InvoiceContext))]` (source-generated) on the operation method |

> **Quirks & Exclusions:**
> - **Nullable value-type collections:** Non-`[CollectionDataContract]` collections of `Nullable<T>` (for example `List<int?>` or `int?[]`) emit namespace `http://schemas.datacontract.org/2004/07/System` and root wire name `ArrayOfNullableOf<T>` (matching BCL `DataContractSerializer`; dictionaries stay in `ArraysNamespace`).
> - **Excluded legacy features:** `NetDataContractSerializer` (arbitrary CLR type names on the wire) and `IDataContractSurrogate` are intentionally excluded for security and NativeAOT safety. Use `XmlConverter<T>` and allowlisted `[KnownType]` / `[XmlDerivedType]` instead.

---

## 3. `XDocument` / `XmlDocument` / `XmlReader` / `XmlWriter`

Pick the specialized `CoreXml` type that matches your access pattern instead of using one mutable heap tree for everything:

| Legacy Type | `CoreXml` Replacement | When to Use |
| --- | --- | --- |
| `XmlDocument` (read-only) | `CoreXml.Dom.XmlDocument` (`using var doc = ...`) | Pooled, zero-copy UTF-8 read-only tree with bounded quotas |
| `XElement` / `XDocument` (mutable) | `CoreXml.Nodes.XmlElementNode` / `XmlDocumentNode` | Editable in-memory trees, mixed content, and LINQ-style queries |
| Trivia-preserving patch | `CoreXml.Trivia.XmlTriviaDocument` + `XmlSpanPatcher` | Minimal-diff edits preserving comments, whitespace, and quoting |
| `XmlReader` | `CoreXml.Utf8XmlReader` (`ref struct`) or `CoreXmlReader` | High-throughput streaming pull parsing over spans, `ReadOnlySequence<byte>`, or `PipeReader` |
| `XmlWriter` | `CoreXml.Utf8XmlWriter` or `Utf8XmlStreamWriter` | Direct UTF-8 emission to `IBufferWriter<byte>`, `PipeWriter`, or `Stream` |
| `XPathNavigator` | `CoreXml.XPath` (XPath 1.0) / `CoreXml.XPath2` (XPath 2.0) | Bounded query evaluation over `CoreXml.Dom.XmlDocument` |

### Read-Only Tree (`XmlDocument` → `CoreXml.Dom.XmlDocument`)

**Before:**

```csharp
using System.Xml;

var doc = new XmlDocument { XmlResolver = null };
doc.LoadXml(xml);
string? id = doc.DocumentElement?.GetAttribute("id");
string? local = doc.DocumentElement?.LocalName;
string? ns = doc.DocumentElement?.NamespaceURI;
string? text = doc.DocumentElement?.InnerText;
```

**After:**

```csharp
using CoreXml.Dom;

using var doc = XmlDocument.Parse(xml); // Also accepts ReadOnlySpan<byte> and Stream
string? id = doc.RootElement.GetAttribute("id");
string local = doc.RootElement.LocalName;
string ns = doc.RootElement.NamespaceUri;
string text = doc.RootElement.GetInnerText();
```

### Mutable Nodes (`XElement` / `XNamespace` / `XName` → `CoreXml.Nodes`)

**Before:**

```csharp
using System.Xml.Linq;

XNamespace ns = XNamespace.Get("urn:orders");
XName itemName = XName.Get("item", "urn:orders");
var el = XElement.Parse(xml);
var streamEl = XElement.Load(stream);
string formatted = el.ToString();
```

**After:**

```csharp
using CoreXml;
using CoreXml.Nodes;

XmlNamespace ns = XmlNamespace.Get("urn:orders");
XmlExpandedName itemName = XmlExpandedName.Get("item", "urn:orders");
XmlElementNode el = XmlElementNode.Parse(xml);
XmlElementNode streamEl = XmlElementNode.Parse(stream);
string formatted = el.ToXmlString(); // Note: ToXmlString(), not ToString()
```

### Streaming Pull Reader & Writer (`XmlReader` / `XmlWriter`)

**Before:**

```csharp
using var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
while (reader.Read())
{
    if (reader.NodeType == System.Xml.XmlNodeType.Element && reader.LocalName == "item") { /* ... */ }
}

using var writer = System.Xml.XmlWriter.Create(outStream);
writer.WriteStartElement("order");
writer.WriteEndElement();
```

**After:**

```csharp
using CoreXml;

var reader = new Utf8XmlReader(utf8Span);
while (reader.Read())
{
    if (reader.TokenType == XmlTokenType.StartElement && reader.LocalNameEquals("item"u8)) { /* ... */ }
}

await using var writer = new Utf8XmlStreamWriter(outStream);
await writer.StartElementAsync("order", cancellationToken);
await writer.EndElementAsync(cancellationToken);
await writer.CompleteAsync(cancellationToken); // Always call Complete / CompleteAsync (CXML1009)
```

> **Security Default Differences (`DIV-01`–`DIV-06`):**
> - DTDs and external entities are refused by default across `XmlSerializer`, `Dom.XmlDocument`, `Nodes`, and `Utf8XmlReader` (`AllowDtd = false`, no `XmlUrlResolver`).
> - Default limits are bounded (`MaxDepth = 64`, `MaxCharactersInDocument = 16 MiB`, `MaxCharactersFromEntities = 1 MiB`), whereas legacy `XmlReaderSettings` defaults to unbounded document size and depth.
> - `Utf8XmlReader` strictly rejects UTF-16 BOMs (use `CoreXmlReader` / `XmlSerializer` for UTF-16 inputs) and XML 1.0 Appendix F encoding mismatches.

---

## 4. `SignedXml` & `EncryptedXml` → `CoreXml.Cryptography`

Legacy `SignedXml.CheckSignature()` returns a bare `bool` while leaving callers holding the untrusted mutable `XmlDocument` — a root cause of XML Signature Wrapping (XSW) bugs. `CoreXml.Cryptography` verifies in a streaming pass and returns a disposable `VerifiedXmlSelection` exposing **only** the authenticated canonical bytes.

### Enveloped XMLDSig Signing & Verification

**Before (`SignedXml`):**

```csharp
using System.Security.Cryptography.Xml;
using System.Xml;

var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
doc.LoadXml(signedXmlString);
var signedXml = new SignedXml(doc);
signedXml.LoadXml((XmlElement)doc.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl)[0]!);
bool ok = signedXml.CheckSignature(trustedCert, verifySignatureOnly: true);
if (!ok) throw new CryptographicException("Invalid signature");
// Hazard: caller still reads untrusted doc instead of verified bytes.
```

**After (`CoreXml.Cryptography`):**

```csharp
using CoreXml;
using CoreXml.Cryptography;

var selector = XmlTargetSelector.ForIdentifiedElement(
    new XmlExpandedName("Order", "urn:orders"),
    XmlIdAttributeRule.Id,
    expectedAncestorPath: [new XmlExpandedName("Envelope", "urn:envelope")]);

using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
    signedUtf8,
    selector,
    new PinnedCertificateTrustPolicy([trustedCert], requireDigitalSignatureKeyUsage: true),
    new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1 });

// Safe: only the verified <Order> element bytes are exposed and deserialized.
Order? order = verified.Deserialize<Order>(OrderContext.Default);
```

### Canonicalization & Algorithm URIs

**Before:**

```csharp
var c14n = new XmlDsigExcC14NTransform();
c14n.LoadInput(doc);
using var canonStream = (Stream)c14n.GetOutput(typeof(Stream));
byte[] digest = SHA256.HashData(canonStream);
string alg = SignedXml.XmlDsigRSASHA256Url;
string encAlg = EncryptedXml.XmlEncSHA256Url;
```

**After:**

```csharp
using CoreXml.Cryptography;

byte[] digest = Utf8Canonicalizer.ComputeDigest(utf8Xml, XmlDigestAlgorithm.Sha256);
string alg = XmlSecurityAlgorithmUris.RsaSha256;
string encAlg = XmlSecurityAlgorithmUris.Sha256;
```

### XPath Transform & Encryption

| Legacy `System.Security.Cryptography.Xml` | `CoreXml.Cryptography` |
| --- | --- |
| `XmlDsigXPathTransform` | `XmlDsigXPathFilter2Transform` (W3C XPath Filter 2.0) |
| `EncryptedXml` (`AES-CBC` + `RSA-PKCS1-v1_5`) | `XmlEncryption` (`AES-256-GCM` + `RSA-OAEP-SHA256` or `ECDH-ES+HKDF+AES-KW`) |
| `CheckSignature(cert, verifySignatureOnly: false)` | `X509ChainTrustPolicy` + `X509ChainTrustPolicyOptions` (with `X509OfflineCrlValidator`) |
| Legacy SHA-1 / AES-CBC / RSA-1.5 interop | Isolated opt-in `CoreXml.Cryptography.Legacy` package (never enabled by default) |

> **Security Default Differences:**
> - SHA-1, MD5, AES-CBC (without outer signature), RSA-PKCS1-v1.5 key transport, XSLT transforms, `ds:RetrievalMethod`, external URI fetches, and DTDs are rejected fail-closed in `CoreXml.Cryptography`.
> - Always dispose `VerifiedXmlSelection` and `DecryptedXmlResult` (`CXML6001`) so pooled/plaintext buffers are zeroed promptly, and never re-parse the original untrusted input after verification (`CXML6002`).

---

## 5. Automated Migration with `CoreXml.Analyzers`

You can audit a legacy codebase **before** adding any runtime `CoreXml` dependency by installing the standalone analyzer package:

```xml
<ItemGroup>
  <PackageReference Include="CoreXml.Analyzers" Version="0.4.0" PrivateAssets="all" />
</ItemGroup>
```

Enable strict migration diagnostics in `.editorconfig`:

```ini
[*.cs]
dotnet_analyzer_diagnostic.category-CoreXml.Migration.severity = warning
```

Then preview or apply safe automated fixes across your solution:

```sh
dotnet format analyzers --verify-no-changes
dotnet format analyzers --diagnostics CXML3001 CXML3002 CXML3004 CXML3006 CXML3010 CXML3011 CXML6008
```

### Automated Migration Rules

| Rule | Detects | Automated Fix Scope |
| --- | --- | --- |
| `CXML3001` | `System.Xml.Serialization.XmlSerializer` | Inline `Serialize`/`Deserialize` (incl. `new StringReader(xml)`) and single-block local serializer variables |
| `CXML3002` | Legacy `System.Xml.Serialization.*` attributes | Rewrites compatible attributes to `CoreXml.Serialization.*` (adds `IsUnwrapped = true` / `[XmlPropertyOrder]`) |
| `CXML3004` | `DataContractSerializer` | Inline `WriteObject`/`ReadObject` and single-block local variables using `DataContractXmlTypeInfoResolver.CreateOptions()` |
| `CXML3006` | `System.Xml.Serialization.XmlSerializerNamespaces` | Safe `var` locals to `CoreXml.Serialization.XmlSerializerNamespaces` |
| `CXML3010` | `System.Xml.Linq` (`XElement`, `XDocument`, `XNamespace`, `XName`) | Safe `var` locals for `Parse`/`Load(Stream)`, `XNamespace.Get`, and `XName.Get` |
| `CXML3011` | `System.Xml.XmlDocument` | Safe read-only `var doc = new XmlDocument(); doc.LoadXml/Load(...)` + `doc.DocumentElement` (`GetAttribute`, `LocalName`, `NamespaceURI`, `InnerText`) to `using var doc = CoreXml.Dom.XmlDocument.Parse(...)` |
| `CXML6008` | `SignedXml.XmlDsig*Url`, `EncryptedXml.XmlEnc*Url`, C14N transforms | Rewrites compatible URI constants to `XmlSecurityAlgorithmUris.*` |

See the full [Roslyn Analyzers Guide](analyzers/README.md) for `CXML3003`, `CXML3005`, `CXML3012`–`CXML3014`, `CXML4008`, `CXML4027`, `CXML4045`, `CXML5007`, `CXML5016`, `CXML6009`, `CXML7006`, `CXML7011`, `CXML7016`, `CXML8005`, and `CXML8105`.
