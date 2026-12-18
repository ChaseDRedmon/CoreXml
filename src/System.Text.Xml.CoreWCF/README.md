# System.Text.Xml.CoreWCF

SOAP operation serialization for [CoreWCF](https://github.com/CoreWCF/CoreWCF) that uses
[System.Text.Xml](https://github.com/ChaseDRedmon/System.Text.Xml) as the XML serializer.

The adapter integrates through CoreWCF's public extension points only — it does **not**
fork CoreWCF, does not use private reflection, and does not duplicate the core serializer.
The stock `XmlSerializerOperationFormatter` is internal, so this package builds its own
`OperationFormatter` and installs it via an `IOperationBehavior`.

**Status:** prerelease (`0.1.0-preview.1`), aligned with the reserved `System.Text.Xml` family version (see [Backlog & Next Steps](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/BACKLOG-AND-NEXT-STEPS.md) for remaining pre-1.0 publication and CI gates). Upstream CoreWCF 1.9.2 uses reflection/emit dispatch, so `IsAotCompatible` is intentionally omitted on this package while trim and AOT analyzers remain enabled (`EnableTrimAnalyzer=true`, `EnableAotAnalyzer=true`).

## Requirements

- CoreWCF 1.9.2 (`CoreWCF.Primitives` + `CoreWCF.Http`)
- System.Text.Xml 0.1.0-preview.1
- .NET 10 or .NET 11

The adapter package requires Microsoft.AspNetCore.WebUtilities 2.3.15 and
Microsoft.Bcl.Cryptography 10.0.16 for .NET 10 or 11.0.1 for .NET 11. These minimums
address the affected CoreWCF 1.9.2 transitive dependencies in
[GHSA-6527-9fp8-r4x6](https://github.com/advisories/GHSA-6527-9fp8-r4x6) and
[GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).
ASP.NET Core applications can obtain WebUtilities from their shared framework.
Keep that framework serviced and check the final application dependency graph
if you manage package versions centrally.

## Opt-in

The adapter is opted in per operation. There is no service registration: `[UseSystemTextXml]`
is the sole opt-in. You only need to register CoreWCF itself (`AddServiceModelServices()`);
the adapter is discovered through the operation behavior attribute.

### Opt in per operation

Apply `[UseSystemTextXml]` to each operation method that should use the STX serializer.
CoreWCF discovers `IOperationBehavior` attributes on the **operation method**, not on the
contract, so the attribute is applied per operation. It supports both `[XmlSerializerFormat]`
operations and DataContract (`[DataContractFormat]` or default) operations:

```csharp
using System.Text.Xml.CoreWCF;
using CoreWCF;

// XmlSerializerFormat operation
[ServiceContract(Namespace = "http://tempuri.org/")]
[XmlSerializerFormat]
public interface IHeaderService
{
    [UseSystemTextXml]
    [OperationContract] HeaderResponse EchoHeader(HeaderRequest req);
}

// DataContract (default / [DataContractFormat]) operation
[ServiceContract(Namespace = "http://tempuri.org/")]
public interface IOrderService
{
    [UseSystemTextXml(PreserveObjectReferences = true)]
    [OperationContract] Order GetOrder(int id);
}
```

Operations decorated with `[XmlSerializerFormat]` use XML serializer semantics; operations without
it (or decorated with `[DataContractFormat]`) use DataContract semantics. On DataContract
operations, set `PreserveObjectReferences = true` to preserve object references across all
reference types with `z:Id`/`z:Ref` attributes (defaults to `false`, preserving only
`[DataContract(IsReference = true)]` types). Pass a concrete `XmlSerializerContext` type to
`[UseSystemTextXml(typeof(MyXmlContext))]` to use source-generated contracts.

## Example: sending and receiving a header

```csharp
// Server contract (CoreWCF + adapter opt-in)
[MessageContract]
public class HeaderRequest
{
    [MessageBodyMember] public string Text { get; set; }
    [MessageHeader(Name = "DevKey", Namespace = "http://EchoNamespace.org/Echo")] public string APIKey { get; set; }
}

[MessageContract]
public class HeaderResponse
{
    [MessageBodyMember] public string Text { get; set; }
    [MessageHeader(Name = "EchoKey", Namespace = "http://EchoNamespace.org/Echo")] public string EchoKey { get; set; }
}
```

The client is the standard `System.ServiceModel` client:

```csharp
var req = new HeaderRequest { Text = "hello", APIKey = "secret" };
var resp = client.EchoHeader(req);
// resp.Text    == "hello"   (body)
// resp.EchoKey == "secret"  (header, echoed by the service)
```

## Supported header settings

A single declared application header can carry SOAP processing attributes.

```csharp
[MessageHeader(Name = "Route", Namespace = "urn:example:directory",
    Actor = "urn:example:receiver", MustUnderstand = true, Relay = true)]
public RouteHeader Route { get; set; }
```

The binding writes the attributes and owns addressing and protocol faults. The behavior does not implement an intermediary. Setting `MustUnderstand` controls processing of a header that is present. Applications must check whether required data was supplied.

| Binding | Target and forwarding attributes | Addressing |
|---|---|---|
| BasicHttpBinding with [SOAP 1.1](https://www.w3.org/TR/soap11/#_Toc478383497) | `actor` and `mustUnderstand`. The encoder omits `Relay`. | HTTP SOAPAction |
| Text [SOAP 1.2](https://www.w3.org/TR/soap12-part1/#targetting) with [WS-Addressing 1.0](https://www.w3.org/TR/ws-addr-soap/) | `role`, `mustUnderstand` and `relay` | Addressing headers including MessageID and RelatesTo |

An explicit role is compared ordinally. Omitted SOAP 1.2 roles and `ultimateReceiver` are equivalent. A default declaration looks for the ultimate recipient before the binding's `next` role. The formatter consumes only the selected QName and role after successful deserialization. A duplicate for the selected slot raises CoreWCF's `MessageHeaderException`. CoreWCF 1.9.2 [dispatch](https://github.com/CoreWCF/CoreWCF/blob/v1.9.2/src/CoreWCF.Primitives/src/CoreWCF/Dispatcher/DispatchOperationRuntime.cs#L534-L545) checks all remaining mandatory headers. A foreign mandatory header left for another recipient can therefore still cause a fault at the endpoint. Use a separate intermediary for forwarding.

The adapter rejects repeated or catch-all headers, per-instance `MessageHeader<T>` processing attributes, relative actors, the non-receiving SOAP 1.2 role and application declarations in the WS-Addressing namespaces. For existing default headers the deserialization error path is unchanged. Malformed headers with explicit processing options follow the stock communication-error path.

For the tested HTTP bindings on CoreWCF 1.9.2, configure protocol faults at the service host. The [loopback example](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/tests/System.Text.Xml.CoreWCF.Tests/TargetedHeaderTests.cs) registers `services.AddSingleton<IServiceBehavior, ProtocolFaultBehavior>()`. This behavior adds an `IErrorHandler` to each dispatcher. If no fault has been supplied, it calls [the public, version-specific converter](https://github.com/CoreWCF/CoreWCF/blob/v1.9.2/src/CoreWCF.Primitives/src/CoreWCF/Channels/FaultConverter.cs#L228-L234). This allows a mandatory unknown header to produce a SOAP `MustUnderstand` fault with a QName-bearing `NotUnderstood` header on SOAP 1.2. The unconfigured control checks that the operation is skipped even when CoreWCF emits a generic dispatcher fault. The adapter does not install any global handler.

See the [binding comparison and synthetic captures](https://github.com/ChaseDRedmon/System.Text.Xml/tree/main/docs/evidence/p13/headers) for the tested request and reply headers.

Run `dotnet test tests/System.Text.Xml.CoreWCF.Tests -c Release --filter FullyQualifiedName~TargetedHeaderTests --logger trx` for the raw-wire, stock, reflection, and generated comparisons. The test log contains synthetic request and response envelopes. Compare expanded fault codes and relationships instead of localized reason text. Three former startup checks have explicit replacements in #573. The MustUnderstand and Relay rejection tests now verify acceptance, while the live startup rejection uses a relative actor alongside MustUnderstand. The existing relative-actor and repeated-header rejection tests remain in place.

## Known limitations

- Body/header serialization is not thread-cached across operations; the serializer options
  are cached per part type.

## Supported service operation layouts

Use `[XmlSerializerFormat(Style = OperationFormatStyle.Document, Use = OperationFormatUse.Literal)]`
(or its defaults) or DataContract (`[DataContractFormat]` / default) operations. CoreWCF owns transport, envelope and addressing. The adapter formats the
operation payload and its declared application headers. The following combinations were
exercised with CoreWCF 1.9.2, a text encoder over HTTP, and a single bare document.

| `MessageVersion` envelope | No addressing | WS-Addressing 1.0 | WS-Addressing August 2004 |
| --- | --- | --- | --- |
| SOAP 1.1 | `Soap11` | `Soap11WSAddressing10` | `Soap11WSAddressingAugust2004` |
| SOAP 1.2 | `Soap12` | `Soap12WSAddressing10` | `Soap12WSAddressingAugust2004` |

Each cell includes UTF-8, UTF-16LE and UTF-16BE requests and replies using
`TextMessageEncodingBindingElement`. See [the text encoding rule](https://docs.oasis-open.org/ws-brsp/BasicProfile/v2.0/cs01/BasicProfile-v2.0-cs01.html#R1012)
and the [Kestrel results](https://github.com/ChaseDRedmon/System.Text.Xml/pull/639).
This demonstrates specific CoreWCF exchanges. It does not establish profile certification,
support for arbitrary bindings or NativeAOT compatibility.

| Contract shape | Behavior at validation or dispatch setup |
| --- | --- |
| Wrapped operation or `MessageContract(IsWrapped = true)` | Named literal body parts and the supported headers above. |
| Bare `MessageContract(IsWrapped = false)` | Zero or one body part in each direction, excluding a void return. Wrap multiple members. See [R2201 and R2210](https://ws-i.org/Profiles/BasicProfile-1.1.html#R2201). |
| Single body member of exactly `System.IO.Stream` | CoreWCF's [StreamFormatter](https://github.com/CoreWCF/CoreWCF/blob/v1.9.2/src/CoreWCF.Primitives/src/CoreWCF/Dispatcher/StreamFormatter.cs#L186-L209) handles it. Configure [transport streaming](https://learn.microsoft.com/en-us/dotnet/framework/wcf/feature-details/how-to-enable-streaming) separately. |
| Repeated body part, mixed streams, derived stream, untyped `Message` or stream/message header | Rejected. Use stock formatting for untyped operations. |
| Encoded use or RPC style | Rejected, including RPC/literal because [R2735](https://ws-i.org/Profiles/BasicProfile-1.1.html#R2735) requires unqualified accessors. |
| `MessageVersion.None` | Rejected when the service dispatcher exposes the binding version. Keep Web HTTP endpoints on their own formatter. Operation metadata and client behavior alone cannot determine the channel version. |

Run `dotnet test tests/System.Text.Xml.CoreWCF.Tests -c Release --filter FullyQualifiedName~SoapLayoutTests`
for startup validation, raw envelopes, addressing correlation and non-ASCII body checks.

## Request faults and limits

Malformed values in a declared request body, such as an overflowing integer, an
unknown enum name or a nil non-nullable part, produce
[SOAP 1.1 Client](https://www.w3.org/TR/2000/NOTE-SOAP-20000508/#_Toc478383510)
or [SOAP 1.2 Sender](https://www.w3.org/TR/soap12-part1/#faultcodes)
with a `DeserializationFailed` subcode on SOAP 1.2. CoreWCF 1.9.2 writes the
[first subcode](https://github.com/CoreWCF/CoreWCF/blob/v1.9.2/src/CoreWCF.Primitives/src/CoreWCF/Channels/MessageFault.cs#L324-L359)
as the SOAP 1.1 fault code, so the adapter omits that subcode there.
The formatter supplies a generic reason. Leave exception details disabled and
avoid logging request contents. The transport, protocol headers, service code
and response formatting have separate failure paths. A custom converter throwing
a recognized input exception during deserialization can also produce a client fault.

Configure request size on the transport and finite `ReaderQuotas` on the encoding
binding element. They protect the envelope and the dictionary reader. For example,
on a `TextMessageEncodingBindingElement`, set `ReaderQuotas.MaxArrayLength`
to the largest allowed decoded binary value in bytes. This applies across
Base64 chunks, including nested values. Size text and binary limits separately.

When an operation supplies an `XmlSerializerContext`, the adapter applies its
`MaxDepth` and `MaxCharactersInDocument` per serialized part. The part root
counts as the first level. Character accounting covers exposed text in UTF-16
code units and attributes visited by the reader bridge. It cannot recover the
original encoded length, skipped text, markup or entity spellings from an
already parsed SOAP message. It can reject a value after the dictionary reader
materializes it. `MaxCharactersFromEntities` travels with the options.
The adapter does not enable DTD processing or reparse the message.

Converters writing SOAP parts must use element, attribute, text and binary
methods. The bridge rejects document boundaries, DTDs, processing instructions,
entity references and unchecked raw markup. This enforces a conservative
[SOAP 1.1](https://www.w3.org/TR/2000/NOTE-SOAP-20000508/#_Toc478383494)
and [SOAP 1.2](https://www.w3.org/TR/soap12-part1/#soapenv) subset.

Run `dotnet test tests/System.Text.Xml.CoreWCF.Tests -c Release --filter FullyQualifiedName~SoapInputTests`
to check the HTTP fault codes and reader and writer boundaries.

## Contract differences to check before opting in

CoreWCF exports the service metadata. The adapter changes the request and reply
formatter. For the XML serializer, annotate the exported DTOs with
`System.Xml.Serialization` attributes as well as the corresponding
`System.Text.Xml.Serialization` attributes. Compare the actual WSDL and the
emitted XML. Matching names alone do not guarantee a compatible null policy.

| Case | CoreWCF 1.9.2 stock XML formatter | This adapter |
| --- | --- | --- |
| Null string parameter, result or string message header in the tested contracts | Omits the part. | Emits an explicit empty element with `xsi:nil="true"`. |
| Null `int?` parameter or result | Emits `xsi:nil="true"`. | Same, with `nillable="true"` in the schema. |
| Omitted earlier string with a later count | Accepted. | Accepted. An absent part takes its default value. |
| Reordered parameters or an unknown extra part inside a wrapped operation | Accepted by the tested formatter. | Rejected before dispatch. Use the declared sequence, qualified names and namespaces. |

The exported string parameter and result in this example allow omission
(`minOccurs="0"`) and disallow nil. The global header declaration also disallows
nil. The adapter's explicit nil form **fails XSD validation for these
declarations**. The [XSD rule](https://www.w3.org/TR/xmlschema-1/#cvc-elt)
applies even if the receiver accepts nil. Use stock formatting for operations
that require omission, or design and validate a nillable contract before
deploying both peers. An empty string, an absent part and explicit nil can
produce different application values. The older stock WCF client tests also
cover a separate empty-element mapping. The adapter retains its established
explicit-nil behavior for existing consumers.

### Typed faults and metadata

By default (`FormatFaults = false`), CoreWCF's [fault formatter](https://github.com/CoreWCF/CoreWCF/blob/v1.9.2/src/CoreWCF.Primitives/src/CoreWCF/Description/XmlSerializerOperationBehavior.cs#L119-L176)
owns `FaultException<TDetail>`. To serialize typed SOAP 1.1 `<detail>` and SOAP 1.2 `<Detail>`
payloads with `System.Text.Xml` on dispatch, opt in per operation with
`[UseSystemTextXml(FormatFaults = true)]`:

```csharp
[UseSystemTextXml(FormatFaults = true)]
[FaultContract(typeof(OrderFault), Name = "OrderFault", Namespace = "urn:example:faults")]
[OperationContract]
Order GetOrder(int id);
```

For programmatic fault creation and deserialization outside CoreWCF's dispatch fault formatter,
use `StxSoapFaultSerializer` (`CreateFaultMessage<TDetail>`, `TryReadFaultDetail<TDetail>`) or
`StxXmlObjectSerializer` (an `XmlObjectSerializer` adapter backed by `System.Text.Xml`, supporting
both XML serializer and DataContract modes as well as source-generated `XmlSerializerContext`):

```csharp
Message faultMessage = StxSoapFaultSerializer.CreateFaultMessage(
    MessageVersion.Soap12WSAddressing10,
    new OrderFault { Code = "NOT_FOUND" },
    reason: "Order not found");
```

CoreWCF still exports WSDL metadata, so keep `[DataContract]`/`[DataMember]` (or
`System.Xml.Serialization` attributes with `[XmlSerializerFormat(SupportFaults = true)]`) aligned
with your exported fault schema. A typed application fault is independent of a malformed request.

## Streaming MTOM/XOP

`StxMtomMessageEncodingBindingElement` provides a streaming MTOM/XOP
`MessageEncodingBindingElement` backed by `System.Text.Xml.Mtom` (`XmlMultipartReader` and
`XmlPooledBufferWriter` upstream primitives in `System.Text.Xml`, with zero-copy pooled MTOM writes
and zero residual `XmlConvert` calls in P27/P29). Binary and `Stream` payloads
above `MtomThresholdBytes` (default: 768 bytes) are externalized into MIME `multipart/related`
attachments with bounded spill/resource controls (`Limits` / `XmlXopLimits`) and `ReaderQuotas`:

```csharp
using System.Text;
using System.Text.Xml.CoreWCF;
using CoreWCF.Channels;

var mtom = new StxMtomMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8)
{
    MtomThresholdBytes = 1024,
};
var binding = new CustomBinding(mtom, new HttpTransportBindingElement());
```

## WS-Addressing 1.0

`WsAddressingHeaders`, `WsAddressingEndpointReference`, `WsAddressingRelatesTo`, `WsAddressing10`,
and `WsAddressingCoreWcfExtensions` provide typed W3C WS-Addressing 1.0 header reading,
validation, correlation, and reply/fault/deferred-callback header construction over CoreWCF
`MessageHeaders`:

```csharp
using System.Text.Xml.CoreWCF;
using CoreWCF;

WsAddressingHeaders incoming = OperationContext.Current.IncomingMessageHeaders.ReadWsAddressingHeaders();
incoming.Validate(requireAction: true, requireMessageId: true);

WsAddressingHeaders reply = incoming.CreateReplyHeaders("urn:example:EchoResponse");
OperationContext.Current.OutgoingMessageHeaders.ApplyWsAddressingHeaders(reply);
```

### Binary sessions

The bridge retains up to 2,048 distinct name and namespace atoms in a shared
process cache. Uncached names can still travel literally. The
[binary encoder](https://github.com/CoreWCF/CoreWCF/blob/v1.9.2/src/CoreWCF.Primitives/src/CoreWCF/Channels/BinaryMessageEncoderFactory.cs#L866-L925)
manages per-session keys separately. `MaxSessionSize` limits the byte budget
for new table entries, including their length prefixes. The tested sender
falls back to literal names as the budget runs out. Use a matching,
stateful encoder at each end. The binary message tests exercise buffered
encoding and decoding only. They do not cover Net.TCP framing or negotiation.

Run `dotnet test tests/System.Text.Xml.CoreWCF.Tests -c Release --filter "FullyQualifiedName~SoapBoundaryTests|FullyQualifiedName~BinarySessionTests"`
for both HTTP SOAP versions, the published WSDL, null wire forms, typed faults,
body ordering, binary sessions and cache saturation.

## Measured performance

Post-P22 CoreWCF SOAP 1.1 (`2.85×` rate / `-13.98%` managed B/req on `.NET 11.0.1`, 3-trial medians) and SOAP 1.2 healthcare (`1.35×` rate / `-39.77%` managed B/req on `.NET 11.0.1`; `1.61×` / `-39.99%` on `.NET 10.0.8`) benchmark numbers and reproduction commands are recorded in [docs/evidence/p22/p22-simd-qualification.md](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/evidence/p22/p22-simd-qualification.md), with overall performance evidence summarized in [docs/PERFORMANCE.md](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/PERFORMANCE.md).
