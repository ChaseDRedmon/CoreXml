# Next design stage: source generation, hosting and UTF-8 token APIs

Status: **design/backlog, not implemented or approved as a final API**.
This stage precedes new public API/adapter implementation; it does not reset the existing conformance blocker.
GitHub issues remain the authoritative implementation tracker, not this document.

| Workstream | Tracker | Outcome of design review |
|---|---|---|
| Like-for-like source-generation attributes/context | [#3](https://github.com/ChaseDRedmon/System.Text.Xml/issues/3), API inventory [#1](https://github.com/ChaseDRedmon/System.Text.Xml/issues/1) | Reviewed XML counterpart API, compatibility/migration rules and runnable consumer acceptance cases. |
| ASP.NET Core and CoreWCF integration | [#8](https://github.com/ChaseDRedmon/System.Text.Xml/issues/8) | Supported host/contract matrix, verified extension points and opt-in adapter design. |
| Utf8XmlWriter and Utf8XmlReader | [#9](https://github.com/ChaseDRedmon/System.Text.Xml/issues/9), performance parent [#5](https://github.com/ChaseDRedmon/System.Text.Xml/issues/5) | XML-native token/state API, parser interoperability/security contract and measurable performance targets. |

## 1. Like-for-like source-generation attributes and context

Adopt the System.Text.Json developer model: attribute-register types on a partial context deriving from
a serializer-context base; expose generated metadata and context-based serializer entry points.
For XML the counterparts are **XmlSerializableAttribute and XmlSerializerContext**, in
System.Text.Xml.Serialization. These already exist as a minimal foundation; extend them rather than
create a second generator or registration mechanism.

“Like-for-like” means XML-named counterparts with equivalent applicable semantics. It does **not**
mean aliasing the actual JsonSerializableAttribute, deriving XmlSerializerContext from the framework's
JsonSerializerContext, or routing XML through JSON metadata/serialization. XML namespaces, attributes,
text and document-order rules remain XML-specific.

### Existing foundation versus target

| JSON pattern | XML target | Current state / design work |
|---|---|---|
| JsonSerializableAttribute(Type), multiple registrations | XmlSerializableAttribute(Type) | Exists, plus an XML Type getter; preserve compatibility and inventory deliberate surface differences. |
| TypeInfoPropertyName and GenerationMode | Corresponding XML attribute properties / generation-mode enum | Missing; define collision handling, precedence and metadata versus serialization-fast-path modes. TypeInfoPropertyName names a CLR metadata property, not an XML wire element. |
| JsonSourceGenerationOptionsAttribute | XmlSourceGenerationOptionsAttribute | Missing; map applicable settings, generated defaults and per-type overrides; explicitly classify JSON-only options instead of inventing XML trailing-comma/number-handling semantics. |
| JsonSerializerContext.Options, constructors and generated default options | XmlSerializerContext options ownership and generated options | Base currently has only GetTypeInfo(Type); design freezing, options compatibility, lifetime and safe concurrent use. |
| Generated Context.Default and JsonTypeInfo<T> properties | Generated Context.Default and XmlTypeInfo<T> properties | Missing; runtime metadata is currently sealed/nongeneric XmlTypeInfo. Review migration and per-context/options cache isolation before implementation. |
| Context/type-info serializer overloads | XML context/typed-metadata Serialize/Deserialize overloads | Missing; current integration is XmlSerializerOptions.TypeInfoResolver = new Context(). Review generic/runtime-type and string/UTF-8/stream entry points and resolver miss behavior. |

Proposed usage shape only — **not currently compilable** (Order is an application model):

```csharp
[XmlSerializable(typeof(Order), TypeInfoPropertyName = "Order")]
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class OrderContext : XmlSerializerContext;

string xml = XmlSerializer.Serialize(order, OrderContext.Default.Order);
Order? copy = XmlSerializer.Deserialize(xml, OrderContext.Default.Order);
```

Design exit requirements:
- Complete the applicable .NET10 attribute/context/serializer-overload inventory under #1/#3; record
  supported, XML-specific, inapplicable and deferred members. Decide context declaration shapes and
  migration from the existing public/nonnested/nongeneric M1 restriction.
- Specify generated Default/typed properties/constructors/options binding, metadata publication and
  immutability. Do not reuse options-specific contracts across incompatible contexts or silently
  introduce reflection fallback when an explicit context lacks a type.
- Define metadata/serialization/default generation modes, diagnostics and unsupported-setting behavior.
  Generated direct handlers must honor the same converters, names, namespaces, nulls and quotas as
  metadata-driven serialization; fallback is explicit and cannot silently ignore options.
- Keep XML wire names/mappings separate from generated C# member names. Diagnose property-name
  collisions and cover inherited, nullable, collection and transitive contracts without claiming
  currently unsupported required/init/constructor semantics are solved.
- Approve consumer/API snapshots and behavioral tests for default/custom options, overload selection,
  missing registrations, concurrency, collisions and reflection/generated equivalence.
- Require an external analyzer-package consumer and real trimmed/NativeAOT publish/run evidence before
  advertising those capabilities. Current reflection-backed collections are still a limitation.

## 2. ASP.NET Core and CoreWCF integration

Implement opt-in platform adapters so both platforms can use System.Text.Xml methods and generated
contracts. Keep hosting dependencies outside the core serializer; proposed package/project boundaries
are subject to review. Do not silently replace default JSON handling or claim compatibility with the
BCL XmlSerializer/DataContractSerializer attribute and wire contracts.

Design/research outputs, followed by implementation acceptance in #8:
- Pin supported ASP.NET Core/CoreWCF versions and TFMs; inspect authoritative source/docs for supported
  extension points before naming concrete adapter APIs.
- ASP.NET Core: DI/options registration, MVC XML input/output formatters, and Minimal API XML request
  binding/results. Specify generated-context/metadata selection, media types, charset/encoding,
  content negotiation and configured 400/415/406 behavior.
- CoreWCF: choose supported SOAP body-serialization extension points. Define bindings/SOAP versions,
  actions, headers, operation wrappers, namespaces, faults and WSDL/XSD contract mapping. Explicitly
  classify MTOM/binary XML and unsupported contracts; preserve platform message/security validation.
- Preserve asynchronous streaming, cancellation/backpressure and host-owned stream lifetimes.
  Use the async work in #6; do not enable synchronous host I/O or disguise blocking calls with Task.Run.
- Apply both host/message quotas and serializer limits, secure DTD defaults and external-resource
  denial; no adapter-specific escape hatch. Avoid leaking stack traces/internal payloads in errors.
- Test reflection and generated contexts in real in-process hosts, concurrent services/options,
  cancellation and hostile/oversized inputs. CoreWCF acceptance needs representative external SOAP-client
  interoperability, not only serialization self-round-trips.

Design can proceed now; asynchronous implementation and broader contract support depend on #6.
All version/extension-point and wire-compatibility claims need evidence before integration is called complete.

## 3. Utf8XmlWriter and Utf8XmlReader

Deliver **System.Text.Xml.Utf8XmlWriter and Utf8XmlReader**, inspired by Utf8JsonWriter/Utf8JsonReader,
with XML-native operations rather than renamed JSON tokens. Evaluate suitable existing implementations
first; reuse/adapt/build is an explicit licensing, correctness and performance decision.

Design/research outputs, followed by implementation acceptance in #9:
- Writer: direct UTF-8 output to IBufferWriter<byte> and stream adapters; buffering, flush/disposal,
  ownership and async adapters. Avoid whole-document UTF-16 intermediates; validate actual allocations.
- Reader: ReadOnlySpan<byte>/ReadOnlySequence<byte>, resumable state, final-block and consumed-position
  semantics, token/input lifetimes and bounded carry buffers/pools. Decide ref-struct/class shape and
  supporting state/options types during API review, not by assuming a JSON reader is a class.
- Define start/end elements, attributes, namespace/prefix scopes, text, comments, CDATA, PIs and
  declarations; XML name/character validation, escaping and line-ending/attribute normalization.
  No unvalidated raw-output bypass by default.
- Define UTF-8/BOM/declaration consistency. Preserve the existing general stream APIs' non-UTF-8
  behavior through an explicit bounded compatibility strategy; never silently misdecode bytes or
  retry parsers after syntax errors to improve corpus counts.
- Coordinate with the parser boundary in #7, not a second untracked parser implementation. Preserve
  document/entity/depth quotas, DTD policy and external-resource denial. Label supported profiles;
  a DTD-prohibited milestone is not implementation of the current internal-DTD profile.
- Plan serializer/generated-direct-handler integration and compatibility with existing native
  XmlReader/XmlWriter converters and DOM consumers. No silent wire/grammar/ownership changes.
- Test representative inputs at every byte split (UTF-8 scalars, names, references and markup),
  incomplete final input, namespace scopes and malicious UTF-8/entity/depth cases. Run relevant
  W3C, differential and fuzz checks with failures and policy exclusions visible.
- Establish throughput/allocation targets before optimization; benchmark equivalent XML bytes/contracts
  across sizes/Unicode/collections against the existing paths. JSON performance is an architecture
  reference, not an equivalent-wire benchmark. Zero-copy, speedup and AOT claims require measurements.

Current UTF-8 stream output and copying span deserialization do not implement these token APIs.
[Parser feasibility](PARSER-FEASIBILITY.md) already shows reader-only changes cannot provide whole-library
Fifth Edition name support; native writers and metadata validation also need coordinated work.

## Stage review and delivery boundary

Review the API inventory, options/security/concurrency/stream-lifetime rules, version/wire compatibility,
performance measurement plan and acceptance tests before implementing each workstream.
Research and design may run in parallel; this is not a promise that all three implementations ship together.
Implementation retains independent review → behavioral tests → separate Release build, and the existing
conformance blocker remains open. This document/backlog update changes no runtime APIs, adds no packages,
runs no hosted workflows and authorizes no publication or paid resources.

### Pinned source references

Comparison baseline: dotnet/runtime v10.0.8, b82454cad0aaaae3db2cf18fbf2cccc36e201ccc.
These inspected files establish the attribute/context baseline, not an exhaustive API inventory:
- [JsonSerializableAttribute](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Text.Json/Common/JsonSerializableAttribute.cs)
- [JsonSourceGenerationOptionsAttribute](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Text.Json/Common/JsonSourceGenerationOptionsAttribute.cs)
- [JsonSerializerContext](https://github.com/dotnet/runtime/blob/b82454cad0aaaae3db2cf18fbf2cccc36e201ccc/src/libraries/System.Text.Json/src/System/Text/Json/Serialization/JsonSerializerContext.cs)

Current implementation: [attributes/context](../src/System.Text.Xml/Serialization/Attributes.cs),
[generator](../src/System.Text.Xml.SourceGeneration/XmlSerializerGenerator.cs),
[metadata](../src/System.Text.Xml/Serialization/Metadata/XmlTypeInfo.cs) and
[M1 implementation contract](implementation-contract.md).
