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
these are planned work, not implemented support.

This inventory is broad, not yet an API-by-API exhaustive extraction of STJ's ref assembly.

| STJ area | XML equivalent / decision | State | Acceptance |
|---|---|---|---|
| Serialize/Deserialize generic + runtime type | XmlSerializer, root contracts | Implemented | string and runtime-type round trips |
| UTF-8 byte/string/stream | UTF-8 writer, encoding-aware stream reader | Implemented | Unicode/BOM/declaration/ownership tests |
| Async, cancellation, async enumerable | async XML streaming | Open #6 | partial-read and cancellation tests |
| ReadOnlySpan / ReadOnlySequence / incremental state | byte span currently COPIES; no sequence reader | Partial #5 | segmentation/allocation tests |
| Utf8JsonReader/Writer token APIs | Planned Utf8XmlReader/Utf8XmlWriter; current dependency is System.Xml | Open #9 (parent #5) | segmented token/state/conformance tests, measured throughput/allocations |
| Serializer options and cache | frozen options + Lazy contracts + collection shape cache | Implemented | mutation and concurrency tests |
| Naming policies/case-insensitive properties | XML is case-sensitive; naming policy optional future | Open #6 | expanded-name collision tests |
| Custom property names/ignoring | XmlElement, XmlAttribute, XmlText, XmlIgnore | Implemented | reflection/generated equivalence |
| Null/default ignore conditions | xsi:nil; IgnoreNullValues only | Partial #6 | missing vs empty vs nil tests |
| Fields/read-only/populate | properties only; getter-only writes, no populate | Open #6 | explicit supported/rejected cases |
| Property ordering | CLR metadata order, attributes before content | Partial #6 | deterministic order API/tests |
| Required properties | XmlRequired presence, not C# required or nullability | Partial #6 | omitted/duplicate/null tests |
| Constructor/immutable binding | public parameterless classes only | Open #6 | constructor binding and diagnostics |
| Nullable annotations/required constructor params | unsupported; C# required rejected | Open #6 | static/runtime enforcement |
| Scalar built-ins | XML lexical values via XmlConvert; dates, enums, bytes | Implemented subset | invariant lexical boundary tests |
| Collections | arrays, List-compatible IList and common interfaces | Implemented subset | empty/null/nested objects |
| Dictionaries | string keys in Entry key/Value, not element names | Implemented subset | escaped/duplicate keys |
| Object/unknown-type handling | no weakly typed object inference | Open #6 | explicit safe type contracts |
| Polymorphism | explicit converter only, implicit truncation rejected | Open #6 | allowlisted discriminators |
| Reference preservation / IgnoreCycles | cycles rejected; no identity preservation | Open #6 | graph security and identity tests |
| Converter / factory / attributes | element converters only; no factory/attribute selection | Partial #6 | consumption, options, precedence |
| TypeInfo resolver / modifiers / chain | single resolver + immutable metadata | Partial #6 | no silent fallback, composition |
| Serialization callbacks | XML equivalents | Open #6 | callback lifecycle tests |
| Source-generation attributes/context | XmlSerializable/XmlSerializerContext foundation exists; JSON-shaped modes/options/Default/typed metadata planned | Partial #3 | reviewed API parity, context/options isolation and real consumer tests |
| Source generation metadata | incremental generator, typed delegates/construction | Implemented subset | generated consumer + diagnostics |
| Source-generation fast path | generated direct writer handlers | Open #5 | compatibility and benchmark gates |
| Trimming / NativeAOT | reflection collections remain, no blanket guarantee | Open #5/#6 | publish/run real AOT consumer |
| JsonDocument/Element / JsonNode | native XDocument/XElement today; own model absent | Open #6 | lossless mixed content/namespace tests |
| Schema export | XSD semantics, not JSON Schema rename | Open #6 | versioned XSD validation |
| JsonException paths | XmlException line info on binding errors; paths absent | Partial #6 | location/path tests |
| Comments/trailing commas/quoted numbers | XML comments native; other JSON syntax not applicable | Mapped | XML lexical policy tests |
| XML namespaces/attributes/text | no JSON equivalent | Implemented subset | expanded-name and default-reset tests |
| DTD/entities/validation/encodings | no JSON equivalent | Partial #4 | corpus + policy-separated profiles |
| XML1.1 and Namespaces1.1 | no JSON equivalent | Unsupported #4 | independent implementation and corpus |
| Hosting integration | Opt-in ASP.NET Core and CoreWCF serializer/generated-context adapters | Planned #8 | host/negotiation/security/cancellation and external SOAP interop tests |
| Cross-TFM/analyzer packaging/API compat | SDK10/net10 source-project use initially | Open #6 | package consumer + CI matrix |
