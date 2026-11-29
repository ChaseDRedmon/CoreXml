# Delivery plan and evidence policy

Goal: an XML-first equivalent of the .NET 10 System.Text.Json feature set, not a textual JSON-to-XML rename.
Baseline: dotnet/runtime v10.0.8, commit b82454cad0aaaae3db2cf18fbf2cccc36e201ccc.
GitHub issues and milestones are the authoritative work tracker. This file explains dependencies and gates, not a second backlog.

## Usable baseline and milestone boundaries

The library has a .NET 10 serializer with reflection and generated metadata, frozen options, scalar/collection contracts and XML namespace/attribute/text semantics. P3 [PR #262](https://github.com/ChaseDRedmon/System.Text.Xml/pull/262) adopted the bounded candidate backend and verified the supported Fifth Edition profile. Framework XML contracts, helpers and explicit/residual native processing paths remain; this is not complete backend independence. Use [README](../README.md) for the consumer contract, [FEATURES](FEATURES.md) for member coverage, [RESEARCH](RESEARCH.md) and [NEXT-DESIGN-STAGE](NEXT-DESIGN-STAGE.md) for architecture decisions, and [VERIFICATION](VERIFICATION.md) for evidence and applicability.

[Live M1: verified streaming serialization and generated contracts](https://github.com/ChaseDRedmon/System.Text.Xml/milestone/1) requires **initial usable library, explicit security policy, source-generated object contracts, conformance smoke tests AND measured baseline**. All five are closure criteria. **X1 is conformance smoke coverage**, not full W3C corpus/certification; **B1 is an actual measured baseline**, not a performance target or benchmark verify-only run without timings. Full corpus adjudication and controlled performance goals remain separate #4/#7 and #5 obligations. Deliver the usable supported serializer scope as matching local Core/analyzer packages. Acceptance is actual independent clean-source verification, V1 regression then separate Release build, G1 source/PE Default and Metadata (including excluded contracts), P1 external packaged consumer, W1 exact warning routes and D1 publish-and-execute for the finite generated profiles. Test literal XML and ownership/failure behavior, and qualify all warnings and exclusions. Reflection discovery is JIT-only. #102 was delivered and verified; #106/#107 extend bounded construction, not a new serializer foundation. V1/G1/P1/W1/D1 witnesses do not replace X1 smoke or B1 measured-baseline evidence or establish all five criteria satisfied. M1 and [#1](https://github.com/ChaseDRedmon/System.Text.Xml/issues/1)/[#3](https://github.com/ChaseDRedmon/System.Text.Xml/issues/3) remain OPEN; this is not total parity or general AOT support.

### P0: consumable local preview (current delivery priority)

[P0 — 0.1.0-preview.1](https://github.com/ChaseDRedmon/System.Text.Xml/milestone/2)
is a bounded user-facing release-candidate milestone on the existing System.Xml
backend. The [#106](https://github.com/ChaseDRedmon/System.Text.Xml/issues/106)
integration dependency is verified and merged in [PR #115](https://github.com/ChaseDRedmon/System.Text.Xml/pull/115).
[#113](https://github.com/ChaseDRedmon/System.Text.Xml/issues/113) requires
matching versioned Core/analyzer packages, private/offline
external reflection and explicit generated consumers, independent literal XML
and typed values, namespace/attribute/escaping/nil/string/UTF-8/stream behavior,
regression and package validation, exact warning routes, finite generated
publish-and-execute profiles and documented limits. Acceptance uses actual
matching candidate evidence, not source review or forecast markers. See the
README and verification matrix for scope and consumer instructions. #107 is not
an automatic prerequisite; admit only demonstrated preview blockers. This
milestone neither closes nor weakens M1's five criteria (including X1/B1),
and does not require complete parity, native backend replacement, broader
conformance, hosted async integrations or performance targets. No public
publication or release authorization is implied.

## Complete Core XML independence and dual-edition interoperability (#7 / #4 / #9)

The next backend contract is complete independence of the shipping Core, analyzer and generated application code from `System.Xml` XML types and processing. The framework remains an independent comparison implementation in tests and interoperating applications. P3's verified bounded adoption is historical; this is an additional feature, not a reinterpretation of P3's closing evidence.

Implement in dependency order:

- Remove internal framework lexical/name/namespace and schema-output processing wherever an existing owned or non-XML BCL primitive preserves the contract. Replace generated formatter bindings and analyzer name checks as separate reviewed changes. Preserve exact supported wire semantics, culture independence, diagnostics and ownership; do not change parsers to hide errors.
- Introduce the minimal Core-owned reader, writer, expanded-name, exception and event/state contracts needed by the public factories, converters and serializer. Migrate the existing parser/writer rather than create a second parser. Public signature changes are a real source/binary migration, not a type alias. No framework XML types or native fallback in independent Core. Add a separate optional adapter only for a demonstrated compatibility requirement, with dependencies pointing toward Core.
- Replace inherited framework collectors, native converter/residual writer and reader paths, async helpers, schema projection and remaining scalar conversions. Keep security defaults, external-resource denial, resource bounds, actual metadata ownership and terminal-failure behavior intact.
- Pin the XML 1.0 Fourth Edition normative grammar/rule inventory and compare it with Fifth Edition. Both use the `1.0` declaration; use explicit operation-stable edition selection, not engine choice or guessing. Separate XML and Namespaces edition policy. Default to Fifth for current compatibility; thread selected rules through names, declarations, metadata, generators, reading and writing, then adjudicate all applicable original cases. Do not claim a Fourth mode from the native implementation's behavior or use current Unicode categories as its historical name grammar. Existing external-resource policy stays denied; optional external-resource support requires its separate approved contract (#259).
- Prove independence from actual shipped assembly metadata, public signatures and generated consumer outputs, not merely package references. Run distinct System.Text.Xml and direct System.Xml applications that exchange real XML over bytes in both directions, for each admitted edition, with common legal vocabulary, namespace/scalar/collection contracts and independent value/event oracles. Edition-only names have separate normative tests; one library cannot be required to accept a name forbidden by its selected edition. Retain original corpus/diagnostic/canonical comparison outcomes and explicit unsupported scopes. Full edition compliance requires normative evidence beyond regression counts; never rewrite corpus goldens to gain acceptance.

The initial conversion and edition-selection slices are followed by the public ABI migration. `XmlTypeInfo.RootName` now uses the immutable Core `XmlExpandedName` value in place of `System.Xml.XmlQualifiedName`; unchanged `Name` and `Namespace` access remains source-compatible, but consumers compiled against the old property type must recompile and migrate explicit type usage. Names compare ordinally, without prefix identity; metadata and selected operations retain their existing validation. Framework reader QName results remain a separate transitional dependency until the reader contract is replaced. This API change does not itself establish complete independence. For each coherent functional slice, independent source review precedes fixture authorship and actual applicable regression, build, package/generator and deployment verification. Future completion requires zero unexpected shipping System.Xml dependency references plus the explicitly scoped, independently verified edition and interoperability gates. GitHub issues #7/#4/#9 remain authoritative; no duplicate backlog or unrestricted conformance claim.

## Dependency order

| Outcomes | Dependencies and acceptance |
|---|---|
| Serializer and source generation (#1, #3, #6, #15, #16; current #106, #107) | Settle individual XML contracts/member dispositions; preserve current backend. Admit concrete source/PE/reflection/metadata behaviors and exclusions before production edits; verify generated, reflection and package routes as applicable. #106 and #107 share generator ownership, not a product dependency. Recheck #15/#16 remaining gates rather than treating historical issue descriptions as unimplemented replacements. |
| Warning and deployment policy (#14) | Exact per-route diagnostics and finite actual published consumer executions; preserve warning annotations and do not equate successful finite AOT witnesses with arbitrary reflection safety. |
| Web/HTTP/SOAP integration (#8, #10) | Existing serializer foundation first; settle true async I/O, cancellation, encoding/content-type, resource ownership, byte/character limits, hosted lifetime and SOAP interop. No synchronous-host workaround or speculative carrier. Accept with actual hosted/client consumer tests. |
| Token API and backend (#9, #7) | Separate incremental UTF-8 API and native backend evaluation; define reader and writer semantics, ownership and migration before adopting. Candidate reader-only work does not establish a complete backend. |
| XML conformance (#4, #7) | Edition-scoped rule coverage, W3C corpus adjudication, reader/writer/DTD policy and verified backend. XML 1.1 needs separate implementation. Regression counts alone are not certification. |
| Performance (#5) | Equivalent-XML, fixed inputs and versions; warm/cold, repeated measured bytes/latency/allocations, raw samples and noise policy. Characterize current backend independently; optimize only demonstrated hot paths and remeasure the correct behavior. |

Maintain two disjoint implementation owners when contracts allow, plus 2–3 researched ready cases. Otherwise use the second lane for contract resolution or applicable verification, not overlapping writes. Fresh independent reviewer checks exact candidate source and matching acceptance evidence. Parent owns one merge queue; expected-head normal merges only and postmerge confirmation of the tested tree. Persist resumable worktree/head/issue/gate evidence in the active checkpoint and update the authoritative issue; retain failures and useful troubleshooting. No duplicate task tracker.

## Authoritative integration holds (not new backlog)

- **#8 server:** [A13 S2/S5/S8](https://github.com/ChaseDRedmon/System.Text.Xml/issues/8#issuecomment-6603165559) and [A17 S2/S3/S6/S8](https://github.com/ChaseDRedmon/System.Text.Xml/issues/8#issuecomment-6606686810) retain actual serializer-owner identity, exact context.Options, explicit metadata/root/self/dependency authority and direction-specific admission before effects. Configured misses/wrong types do not authorize reflection fallback or a different owner. Require genuine asynchronous hosted XML I/O, propagated cancellation, bounded backpressure and same-body/writer exclusion. Release owned buffers, decoder state, leases and linked cancellation resources only after all work quiesces; borrowed host streams/pipes remain open and uncompleted. Cancellation is not settlement.
- [Real Kestrel result](https://github.com/ChaseDRedmon/System.Text.Xml/issues/8#issuecomment-6959972376): synchronous Core request read and response write/flush reject with synchronous host I/O disabled. An async delegate/native transport control is not an async XML engine; synchronous wrappers are observably insufficient. These finite binary-input observations are not adapter acceptance, source-build authentication or JSON behavior verification. Media/encoding, quotas, failure attribution, generated-host/trim/AOT, supported-version and SOAP wire/WSDL/security/interoperability gates remain.
- **#10 client is separate:** [A12-H](https://github.com/ChaseDRedmon/System.Text.Xml/issues/10#issuecomment-6602636564), [upload/cached-copy evidence](https://github.com/ChaseDRedmon/System.Text.Xml/issues/10#issuecomment-6744617173) and [integration HOLD](https://github.com/ChaseDRedmon/System.Text.Xml/issues/10#issuecomment-6937879393) keep POST/PUT/PATCH early-response/HTTP2–3 duplex upload and cached-copy **HOLD**. Prove both upload and cached-copy quiescence, late-result/error observation, stable actual cached length and request/content/token/timer ownership before releasing borrowed resources. Response arrival, cancellation or zero active serialization overrides is not settlement.
- [Direct-content ownership](https://github.com/ChaseDRedmon/System.Text.Xml/issues/10#issuecomment-6700958007) is an independent read-side boundary: supplied HttpContent remains caller-owned; acquired readable stream/owned wrappers require terminal cleanup, potentially closing a shared cached stream. No replay, independent acquisitions or global exactly-once disposal promise. Specify who awaits/owns late acquisition success/fault before releasing state; never abandon pending acquisition on timeout/cancellation. Non-cooperative content may delay safe cleanup. Preserve per-family body/enumeration deadlines, raw/decoded limits and supported-TFM gated async tests.
- No Task.Run, enabling synchronous I/O, whole-document buffering workaround, forced protocol downgrade or native JSON behavior changes resolves these holds. #8 acceptance never discharges #10 lifecycle holds.

## Remaining parity and release obligations

[#1 inventory/status](https://github.com/ChaseDRedmon/System.Text.Xml/issues/1), [#6](https://github.com/ChaseDRedmon/System.Text.Xml/issues/6) and [#3](https://github.com/ChaseDRedmon/System.Text.Xml/issues/3) retain the pinned **1,086-declaration NotAssessed snapshot plus one separate forwarder**. Bounded implementation and architecture/source mappings do not reclassify it or establish exhaustive member parity. Retain broader member/overload/converter/collection/construction dispositions, genuine async/segmented stream/pipe and continuation obligations, immutable/mutable DOM ownership/fidelity and XML schema/XSD scope. Token/backend adoption remains separate from the usable System.Xml baseline.

Retain complete generator/import/dependency/emitted-application closure, compiler-host/IDE/MSBuild and supported-TFM/OS matrices, packed external consumers and finite reflection-disabled/trimmed/NativeAOT publish-and-execute evidence. The [actual compiler-host finding](https://github.com/ChaseDRedmon/System.Text.Xml/issues/3#issuecomment-6963828635) distinguishes SDK10.0.300/Roslyn5.6 acceptance from SDK10.0.108/Roslyn5.0 analyzer rejection; it is not a universal compiler minimum or cross-TFM/IDE certification. [Broader generator/async closure holds](https://github.com/ChaseDRedmon/System.Text.Xml/issues/3#issuecomment-6647748084) remain. Full conformance, controlled performance, licensing/provenance, supported-version and release/publication obligations remain separately evidenced and authorized; finite witnesses/local packages do not close them.

## Rules
- No full-spec or high-performance claim from a handful of tests or from using System.Xml.
- Secure default: no DTDs, no resolver, bounded document/entity expansion/depth.
- DTD enablement is explicit and never permits network/file resolution.
- Object binding is not a lossless XML document model.
- No NuGet release, public publication, or paid resources authorized.
- dotnet test/build deferred until functional batch and independent review are complete.
- Tests are runnable offline with installed SDK; downloaded W3C corpus remains unvendored pending license review.
