# System.Text.Json → XML feature map

Status: **initial implementation, not feature parity**. 'Implemented' means code exists; see
VERIFICATION.md for actual test/build evidence. Issues are authoritative:
[research #1](https://github.com/ChaseDRedmon/System.Text.Xml/issues/1),
[runtime #2](https://github.com/ChaseDRedmon/System.Text.Xml/issues/2),
[generation #3](https://github.com/ChaseDRedmon/System.Text.Xml/issues/3),
[conformance #4](https://github.com/ChaseDRedmon/System.Text.Xml/issues/4),
[performance #5](https://github.com/ChaseDRedmon/System.Text.Xml/issues/5),
[advanced parity #6](https://github.com/ChaseDRedmon/System.Text.Xml/issues/6),
[hosting adapters #8](https://github.com/ChaseDRedmon/System.Text.Xml/issues/8),
[UTF-8 token APIs #9](https://github.com/ChaseDRedmon/System.Text.Xml/issues/9).
The [next design stage](NEXT-DESIGN-STAGE.md) defines the requested source-generation/hosting/token-API gates;
named typed metadata, lazy Context.Default, context-owned frozen Options, context-taking serializer overloads and bounded generated options constructors are implemented; remaining gates are planned, not supported.

The table below is a broad feature-area map, not an API-by-API parity assessment.
A separate [pinned .NET10.0.8 declared API inventory](evidence/json-api-inventory-net10.json) now enumerates
1086 public/protected declarations and one type forwarder under its [Roslyn metadata profile](RESEARCH.md).
Every declaration remains **NotAssessed** for XML parity; inherited duplicates, custom attributes/raw ABI
and private explicit-interface implementations are outside that profile. Issue#1 remains open.

| STJ area | XML equivalent / decision | State | Acceptance |
|---|---|---|---|
| Serialize/Deserialize generic + runtime type | XmlSerializer, root contracts and eight context-taking entry points; runtime-Type roots validated before preparation/context defaults | Implemented subset | owned-options delegation; representable-root/null-priority/round-trip checks; [validation scope](NEXT-DESIGN-STAGE.md#runtime-type-root-validation-6-a7-t1) and source migrations |
| UTF-8 byte/string/stream | UTF-8 writer, encoding-aware stream reader | Implemented | Unicode/BOM/declaration/ownership tests |
| Async, cancellation, async enumerable | async XML streaming | Open #6 | partial-read and cancellation tests |
| ReadOnlySpan / ReadOnlySequence / incremental state | byte span currently COPIES; no sequence reader | Partial #5 | segmentation/allocation tests |
| Utf8JsonReader/Writer token APIs | Planned Utf8XmlReader/Utf8XmlWriter; current dependency is System.Xml | Open #9 (parent #5) | segmented token/state/conformance tests, measured throughput/allocations |
| Serializer options and cache | frozen options + shared XmlSerializerOptions.Default + mutable configuration copies + public non-generic GetTypeInfo/TryGetTypeInfo definition lookup | Implemented subset #6 | shared query/serializer success, normal-absence and fault cache; early guards, conditional-null output, context/copy isolation and selected security/compiler checks ([Try scope](NEXT-DESIGN-STAGE.md#try-definition-query-6-a4-o37o045), [Get scope](NEXT-DESIGN-STAGE.md#public-definition-query-6-a4-o34o041), [copy contract](NEXT-DESIGN-STAGE.md#mutable-configuration-copies-6-a4-o03)); collaborators remain shallow-shared; generic queries, owner binding and mutable-chain migration deferred |
| Unmapped ordinary object input | immutable nullable XmlTypeInfo.UnmappedMemberHandling plus declared-only class XmlUnmappedMemberHandlingAttribute discovery in reflection/current generator | Partial #6 | null fallback/contract isolation/security/converter checks ([metadata](NEXT-DESIGN-STAGE.md#immutable-object-binding-unmapped-policy-6--3-a7-p153t1p4), [discovery](NEXT-DESIGN-STAGE.md#declared-unmapped-attribute-discovery-6--3-a8-p054p055a4)); nil/scalar/collection/structural hosts retain global options; collection/converter execution does not force object metadata; fields/struct policy/capture/all-host parity deferred |
| Naming policies/case-insensitive properties | Runtime PropertyNameCaseInsensitive, default false, folds ordinary-object member local names only; naming policies remain planned | Partial #6 | ordinal namespace/kind isolation, selected-contract collisions before local factory/hooks, alias duplicate rejection and unchanged writes/structural XML names ([scope](NEXT-DESIGN-STAGE.md#case-insensitive-ordinary-member-binding-6-a4-o22o024)); generated-default opt-in uses the same engine and requires the matching current generator, not broader XML case-insensitivity |
| Custom property names/ignoring | XmlElement, XmlAttribute, XmlText, XmlIgnore | Implemented | reflection/generated equivalence |
| Null/default ignore conditions | xsi:nil; IgnoreNullValues; immutable metadata ShouldSerialize write predicates, required suppression rejects | Partial #6 | missing/empty/nil, getter-before-predicate, read-side independence and required/null policies ([scope](NEXT-DESIGN-STAGE.md#immutable-member-write-predicates-6--3-a7-p114p2)); broader ignore conditions deferred |
| Fields/read-only/populate | properties only; getter-only writes, no populate | Open #6 | explicit supported/rejected cases |
| Property ordering | property-only XmlPropertyOrderAttribute and immutable XmlPropertyInfo.Order; shared stable signed ordering in owned definitions within attribute/content phases; manual list order breaks ties | Partial #6 | extrema/ties/constructor compatibility/snapshot/getter order/inheritance/reflection/generated/any-order reads ([attribute scope](NEXT-DESIGN-STAGE.md#property-only-output-ordering-6--3-a8-p047p048), [metadata scope](NEXT-DESIGN-STAGE.md#immutable-member-output-order-6--3-a7-p111p2)); fields/mutable metadata ordering deferred |
| Required properties | XmlRequired presence, not C# required or nullability; conflicting XmlIgnore rejected at contract admission | Partial #6 | omitted/duplicate/nil/ignore/inheritance tests ([scope](NEXT-DESIGN-STAGE.md#ignore-required-contract-conflicts-12)) |
| Constructor/immutable binding | public parameterless classes only | Open #6 | constructor binding and diagnostics |
| Nullable annotations/required constructor params | unsupported; C# required rejected | Open #6 | static/runtime enforcement |
| Scalar built-ins | XML lexical values via XmlConvert; dates, enums, bytes | Implemented subset | invariant lexical boundary tests |
| Collections | arrays, List-compatible IList and common interfaces | Implemented subset | empty/null/nested objects |
| Dictionaries | string keys in Entry key/Value, not element names; structural Entry rejects xsi:nil in both modes | Implemented subset | escaped/duplicate keys and host-specific protocol attributes ([scope](NEXT-DESIGN-STAGE.md#host-specific-protocol-attributes-13)) |
| Object/unknown-type handling | no weakly typed object inference | Open #6 | explicit safe type contracts |
| Polymorphism | explicit converter only, implicit truncation rejected | Open #6 | allowlisted discriminators |
| Reference preservation / IgnoreCycles | cycles rejected; no identity preservation | Open #6 | graph security and identity tests |
| Converter / factory / attributes | element converters only; no factory/attribute selection | Partial #6 | consumption, options, precedence |
| TypeInfo resolver / modifiers / chain | immutable metadata + ordered array/span Combine + Func-based immutable WithAddedModifier replacements; no mutable metadata/chain | Partial #6 | snapshotted registrations, order/identity/type/failure checks, external consumers and existing per-options cache; [modifier scope](NEXT-DESIGN-STAGE.md#immutable-contract-replacement-modifiers-6-a7-t1) |
| Serialization callbacks | four IXmlOn* interfaces discovered into immutable XmlTypeInfo actions for non-scalar, non-enumerable class contracts; one shared engine with object-local completion | Partial #6 | exact CLR interface dispatch/reflection-generated slots/replacement authority/faults/owner isolation ([metadata](NEXT-DESIGN-STAGE.md#immutable-object-lifecycle-metadata-6--3-a7-p139p142t3), [discovery](NEXT-DESIGN-STAGE.md#object-lifecycle-interface-discovery-6--3-a8-c1)); struct/collection hooks deferred |
| Source-generation attributes/context | TypeInfoPropertyName, typed metadata, lazy Default, frozen Options, context-taking serialization, generated options constructors, optional lazy CreateGeneratedOptions factory, eight real generated runtime settings (including PropertyNameCaseInsensitive), Default/Metadata mode requests and six explicit-options generic typed-metadata routes (string, byte output, Stream, copying span input) plus six non-generic metadata.Type routes across the same string/byte/Stream/copying-span transports; presets, optimized-writing modes and ref-reader metadata routes pending | Partial #3 | public consumers, ownership/rejection/collision diagnostics, options/metadata isolation and explicit overload migrations; primary-constructor contexts retain legacy generation ([scope](NEXT-DESIGN-STAGE.md)); not full parity |
| Source generation metadata | incremental generator, typed metadata association/factory binding and delegates | Implemented subset #3 | generated public consumer + STXG001/002/003/004/005 diagnostics; [scope/migration](NEXT-DESIGN-STAGE.md) |
| Source-generation fast path | generated direct writer handlers | Open #5 | compatibility and benchmark gates |
| Trimming / NativeAOT | reflection collections remain, no blanket guarantee | Open #5/#6 | publish/run real AOT consumer |
| JsonDocument/Element / JsonNode | native XDocument/XElement today; own model absent | Open #6 | lossless mixed content/namespace tests |
| Schema export | XSD semantics, not JSON Schema rename | Open #6 | versioned XSD validation |
| JsonException paths | XmlException line info on binding errors; paths absent | Partial #6 | location/path tests |
| Comments/trailing commas/quoted numbers | XML comments native; other JSON syntax not applicable | Mapped | XML lexical policy tests |
| XML namespaces/attributes/text | no JSON equivalent | Implemented subset | expanded-name and default-reset tests |
| DTD/entities/validation/encodings | no JSON equivalent | Partial #4/#7 | experimental declaration/default model and context-aware references; standalone=yes with admitted PEs explicitly unsupported pending inclusion provenance; not full WFC enforcement, E13 acceptance or adoption ([scope](PARSER-FEASIBILITY.md)) |
| XML1.1 and Namespaces1.1 | no JSON equivalent | Unsupported #4 | independent implementation and corpus |
| Hosting integration | Opt-in ASP.NET Core and CoreWCF serializer/generated-context adapters | Planned #8 | host/negotiation/security/cancellation and external SOAP interop tests |
| Cross-TFM/analyzer packaging/API compat | SDK10/net10 source-project use plus separate local runtime/analyzer packages; broader host/TFM/API acceptance remains open | Partial #3/#6 | runnable offline local package consumer (`tools/verify-packages.py`), including generated case-default alias reads and contrary supplied/explicit-options authority ([checkpoint 60](VERIFICATION.md#checkpoint-60-generated-case-defaults-in-the-packed-consumer-3)) and native readme metadata/canonical payload bytes ([checkpoint 61](VERIFICATION.md#checkpoint-61-native-package-readmes-3)); canonical repository labels and meaningful package descriptions ([checkpoint 62](VERIFICATION.md#checkpoint-62-descriptive-package-metadata-3)); Release/Debug package inputs with Release consumers ([checkpoint 63](VERIFICATION.md#checkpoint-63-release-and-debug-package-inputs-3)), extended to independent Release/Debug consumers and full tests in both configurations ([checkpoint 64](VERIFICATION.md#checkpoint-64-independent-release-and-debug-consumers-3)); rendering/full release metadata/compiler/IDE/TFM/CI/trim/AOT matrix still required |
