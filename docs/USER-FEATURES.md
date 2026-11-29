# Features

[Project home](https://github.com/ChaseDRedmon/System.Text.Xml) · [Getting started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md)

System.Text.Xml offers an XML-first, System.Text.Json-inspired serializer for .NET 10. The following describes capabilities on the current development branch within documented profiles, not an exhaustive parity guarantee or a promise that all of them exist in the earlier local preview package.

## Object binding

- Generic and runtime-type serialization/deserialization with cached reflection on JIT.
- Generated contract metadata and explicit typed metadata.
- Ordinary objects, nested objects, scalars and supported arrays, lists, sets, queues, stacks and string-key dictionaries.
- Selected constructor, init-only, required-member, field and mutable-struct contracts.
- Explicit root polymorphism and opt-in cycle-as-nil writing in bounded profiles.

See [detailed contracts](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/CONTRACTS.md#use) for exact types, construction requirements and exclusions.

## XML-specific mappings

- Elements, attributes, text and expanded-name namespace matching.
- XML-escaped values, `xsi:nil` for supported nullable elements and explicit collection structures.
- Property naming, inclusion, omission, custom element converters and converter factories within supported mappings.
- Indentation, whitespace-sensitive layout and XML-aware formatting.
- Framework reader/writer contracts and selected DOM interoperability.

Mapping attributes are specific to this library. Wire compatibility with the original `System.Xml.Serialization.XmlSerializer` is not automatic. Object binding is not a lossless XML document model.

## I/O and streaming

- Strings, UTF-8 byte arrays and borrowed streams.
- Selected asynchronous built-in scalar reads, scalar-list streaming and flat scalar-object writes.
- Independent public `Utf8XmlReader`, `Utf8XmlWriter` and stream adapters for bounded token processing.
- DTD processing disabled by default, external resource resolution denied, document/entity/depth limits and explicit ownership rules.

Async coverage is not arbitrary object streaming. The default synchronous reader uses the P3 production parser. Byte streams support strict UTF-8 and UTF-16. A `TextReader` supplies already-decoded characters. Set `UseNativeReader` before first use to select the platform `System.Xml` compatibility reader explicitly. Public reader factories still expose `System.Xml.XmlReader`. For serializer-owned synchronous stream and text writers, the library selects its Fifth Edition writer when the converter list is empty and the platform writer when converters are registered.

Enable `AllowDtd` for bounded internal-DTD processing. Use `CreateEventReader` to observe events and `ValidateInternalDtd` for explicit whole-document validity checks. Ordinary deserialization needs complete values. The P3 gate recorded 28/28 supported normative validity agreements and separately verified denial for seven external-resource cases. [P3 results](https://github.com/ChaseDRedmon/System.Text.Xml/issues/148#issuecomment-7250345340)

The direct UTF-8 token APIs have their own transport and ownership rules. See [UTF-8 tokens](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/UTF8-TOKENS.md) and [async boundaries](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/CONTRACTS.md#p2-bounded-async-streaming-and-deployment).

## Deployment and performance

- Runtime and generator are separate packages; source generation is explicit.
- The November 29, 2026 (UTC) P3 receipt covers 15 local deployment configurations across JIT, full trimming and NativeAOT. Thirteen passed the strict matrix. The EverydayTyped full-trim and NativeAOT runs each passed all 14 runtime markers with identified diagnostics retained as warnings (55 and 104 respectively). This evidence covers the exercised fixture paths on the local machine. [Deployment evidence](https://github.com/ChaseDRedmon/System.Text.Xml/issues/148#issuecomment-7250345340)
- Reflection discovery may be disabled via the library's process-latched runtime switch; see [deployment details](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/CONTRACTS.md#p2-bounded-async-streaming-and-deployment).
- Controlled BenchmarkDotNet comparisons against System.Xml are [tracked development work](https://github.com/ChaseDRedmon/System.Text.Xml/milestone/6), not a performance claim.

## Still in development

Complete XML edition conformance, further independence from framework XML types, broader generated fast paths, HTTP/SOAP integrations, expanded parity and .NET 11 support. Historical/experimental evidence is not a certification or a shipping feature.

For exact scope and acceptance evidence see the [engineering feature matrix](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURES.md), [conformance](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/CONFORMANCE.md) and [roadmap](https://github.com/ChaseDRedmon/System.Text.Xml/milestones).
