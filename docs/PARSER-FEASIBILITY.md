# Parser extraction feasibility checkpoint

Issue [#7](https://github.com/ChaseDRedmon/System.Text.Xml/issues/7), following80416d1.
**Result: the unchanged four-file seed is not a standalone public-XmlReader implementation.**
No replacement parser was adopted; the runtime library is unchanged.

## Follow-up: controlled adaptation milestone2 — EntityValue and markup

Extended the isolated [candidate](../experiments/System.Text.Xml.Reader/PROVENANCE.md), without changing
production reader factories:
- Decimal/hexadecimal CharRefs decode once with overflow/scalar checks; general references are retained
  verbatim, including predefined/forward references. Source CR/CRLF normalization remains distinct
  from CharRef-produced CR, including when declarations/comments/PIs are supplied by internal PEs.
- Internal-subset declarations reject PE references per XML §2.8, including declarations in internal
  PE frames. Top-level boundaries provide §4.4.8 separation for supported complete tokens without
  allocating/charging padding. Empty/nested/reused/adjacent PEs use existing budgets and cycle checks.
- Comments and PIs have real scanners, delimiter/character checks and optional callbacks after completion.
  PI targets follow the namespace-aware ASCII profile and reject case-insensitive xml.
  Apparent references are literal in comment/PI data. Source and markup callbacks share fail-closed
  reentrancy handling; ordinary callback exceptions are preserved. Events identify the opening '<'.

**Gate:278 tests passed (152 candidate cases); separate Release solution build0 warnings/errors.**
94 cases added and four obsolete unsupported expectations retired (net+90); percent references inside
values now have explicit malformed classification, not an unsupported-feature exemption.
Independent source/security and acceptance reviews found no material findings in this scope.
[Retained evidence](evidence/dtd-references-summary.json) records hashes, outcomes and limitations.
Production corpus remains **1398 pass /320 mismatch /867 not-run /0 harness-error**, exit1, all2585 results
identical; the unchanged-seed audit still fails with736 errors/12 warnings/9 hidden diagnostics.

This is not a full DTD or document reader, general-entity expansion engine, Stream decoder or new W3C
profile. Missing PEs remain strict profile errors; standalone/origin/validity distinctions are unimplemented.
Next bounded adaptation: nonvalidating DTD model with declaration-origin metadata and ATTLIST
type/default normalization, before full reader events, Stream decoding and production integration gates.
Do not infer general conformance, performance or AOT safety from these lexical tests.

## Historical follow-up: controlled adaptation milestone1

Implemented an isolated [experimental input/DTD slice](../experiments/System.Text.Xml.Reader/PROVENANCE.md):
- Incremental caller-owned decoded TextReader input with bounded root buffering and a one-excess-character
  quota probe; no Stream decoder or XML encoding switching.
- Explicit entity frames/end boundaries, parent-state restoration, logical recursion checks and eager
  atomic charging of replacement syntax against both document/entity limits.
- Local structured failures using public framework XmlException, terminal fault cleanup, source-callback
  reentrancy rejection and unconditional external denial without resolver/URI I/O.
- A runnable internal-subset lexical consumer: quoted internal ENTITY declarations and top-level references
  to already declared parameter entities; first declaration wins. ASCII NCName namespace-aware profile,
  character-checked values, explicit exclusions—NOT the full DTD grammar.

**Gate:188 tests passed (62 new candidate cases); separate Release solution build0 warnings/errors.**
Independent correctness/security reviews completed; the new assembly has internal types only, is nonpackable
and is referenced only by tests. No public framework XML types or full internal adapter with stub callbacks
were imported. Adapted state/accounting concepts retain upstream MIT attribution/notice and a change log.

[Retained evidence](evidence/controlled-reader-summary.json) distinguishes this compilable component from
the unchanged four-file seed, which still fails with736 errors.
Production reader factories and AllowDtd=true behavior remain native and unchanged:
overlaid corpus **1398 pass /320 mismatch /867 not-run /0 harness-error**, exit1, identical per-case results.
The candidate is not exposed as a full XmlReader, document parser, DOM adapter or conformance profile.

The original next task (EntityValue rules and comment/PI callbacks) is delivered by milestone2 above.
The nonvalidating DTD model/ATTLIST normalization/defaults and full reader events remain pending.
Stream decoding, Fifth Edition names and remaining syntax/security gates stay open.
Do not wire this limited slice into production or silently delegate its unsupported syntax to a second parser.

## Original unchanged-seed experiment (historical)

From the repository with SDK10.0.300 and its Microsoft.NETCore.App.Ref10.0.8 pack installed:

```sh
# Set this to your installation's actual reference directory:
REFS="$DOTNET_ROOT/packs/Microsoft.NETCore.App.Ref/10.0.8/ref/net10.0"
dotnet run --project tools/XmlParserAudit -c Release -- \
  artifacts/parser-sources "$REFS" artifacts/parser-audit.json --fetch
# Later runs are offline; omit --fetch:
dotnet run --project tools/XmlParserAudit -c Release --no-build -- \
  artifacts/parser-sources "$REFS" artifacts/parser-audit-repeat.json
```

--fetch is explicit network permission for seven public raw.githubusercontent.com GETs if files are missing.
Existing sources must match their pins; the fetcher never intentionally replaces them.
Downloads reject redirects, enforce a1MiB/file ceiling, verify SHA-256 and apply a30s/file cancellation
deadline through response-body reads. Interrupted filesystem writes can leave a file that subsequent
runs reject; no automatic deletion/repair is attempted. Sources and full reports remain gitignored.

The tool parses only four unchanged C# files: XmlTextReaderImpl, its synchronous Helpers partial,
DtdParser and XmlCharType, totaling18,426 lines. License/notices/project context are hash-checked but
not compiled. It emits into a disposable memory stream and NEVER loads or executes candidate code.
No public System.Xml types, runtime-internal reflection, stubs or source transformations are used.

Source identities are pinned to runtime commit b82454cad0aaaae3db2cf18fbf2cccc36e201ccc in
[the source manifest](../tools/XmlParserAudit/source-pins.json).
All167 approved public reference DLLs and FrameworkList.xml are pinned separately in
[the reference manifest](../tools/XmlParserAudit/reference-pins.json), including markerless facades.
Extra DLLs, substituted bytes or a different pack are rejected; there is no runtime-assembly fallback.
This deliberately supports one exact installed pack, not arbitrary SDK/reference versions.
Source/reference/output directories must be trusted and stable: the tool is not a filesystem sandbox.
Reports cannot lexically reside under either input directory; symlink/hardlink races are not prevented.

Exit0 means warning-free seed emission, NOT conformance; exit1 records compiler errors/warnings;
exit2 is an input/download/usage failure and does not produce a fresh report.
Report includes every compiler/emit diagnostic reduced to ID, severity, primary location and message,
deduplicated on those fields, plus compiler hashes, reference/source pins and compilation options.
It does not collect arbitrary analyzers, additional diagnostic locations or upstream runtime-build settings.

## Observed results

[Retained summary](evidence/parser-feasibility-summary.json):
Roslyn5.6.0.0 / .NET10.0.8 / C#14 / unsafe enabled / Release / nullable enabled /
no defines, resources or transformations. Emission failed with **736 errors,12 warnings,9 hidden diagnostics**.
The fetched run and offline repeat produced JSON-identical reports and exit1.
These are cascading diagnostics, NOT736 independent required changes or a full dependency graph.

Concrete examples against public reference assemblies:

| Boundary | Pinned source location | Observed result |
|---|---|---|
| Internal base hooks | XmlTextReaderImpl:9054,9166 | CS0115: DtdInfo / NamespaceManager have no public override target. |
| Internal settings | XmlTextReaderImpl:586,851 | GetXmlResolver / ReadOnly unavailable. |
| Internal reader helpers | XmlTextReaderImpl:1620,2867 | CanReadContentAs / CalcBufferSize unavailable. |
| Exception internals | XmlTextReaderImpl:2514; DtdParser:1383 | XmlException.ResString unavailable. |
| Diagnostics | Reader/DTD methods |260 references to missing SR resource accessor. |
| DTD/schema model | Reader Helpers and DtdParser | IDtdParserAdapter, SchemaEntity, ParticleContentValidator and other helpers absent. |

The upstream project also includes async partials, platform helpers, DTD interfaces and schema machinery;
its whole file list is NOT the restricted reader's dependency closure. Its embedded XHTML resources were
not established as necessary for this profile. No blind import of the entire System.Private.Xml project.

## Whole-library names and interoperability

The executable separately probes native VerifyNCName, XmlReader, XmlWriter and this library's
root/member metadata constructors. ASCII r succeeds everywhere; invalid space/U+037E controls fail.
**All five paths reject each sampled legal Fifth Edition name**:
U+02FE, U+037F, U+200C, U+10000 and U+EFFFF.
Thus changing the reader alone will not enable whole-library Fifth Edition names.
These are representative probes, not an exhaustive Unicode proof.
The generator also calls native VerifyNCName; its broader-name support was not separately exercised here.

A new regression check confirms that the existing wrapped public-reader boundary gives both XDocument
and XmlDocument internal-DTD entity content and normalized default NMTOKENS attributes.
This establishes that narrow current behavior, not equivalence of an extracted reader or every DOM/DTD hook.

## License/provenance boundary

The four source headers and pinned root LICENSE.TXT specify the .NET Foundation MIT license.
Copying covered code requires preserving copyright/permission notices and the warranty disclaimer.
The pinned THIRD-PARTY-NOTICES.TXT additionally lists Unicode data and W3C notices; applicability to
each chosen helper/table/resource must be checked before redistribution.
This is a bounded text/provenance audit, not legal advice or clearance of the full dependency closure.
No upstream parser source or generated assembly is tracked/distributed by this checkpoint.
Downloaded W3C corpus licensing remains a separate unresolved redistribution question.

## Decision and next implementation gate

Reject the unchanged four-file drop-in route. Retain the public XmlReader factory seam; pursue a
**deliberately adapted synchronous Stream/TextReader reader plus internal-DTD implementation** in an
isolated candidate, rather than shadowing framework public XML types or replacing System.Private.Xml.
No new native package/dependency or permissive fallback is selected.

Original next task (partially delivered by milestones1–2 above): port the necessary private reader/DTD contracts and synchronous helpers, replace
internal base/settings/exception plumbing with explicit local state and public XmlException diagnostics,
and record every adaptation plus notices. A DTD-prohibited compile milestone may precede DTD support,
but MUST NOT replace today's AllowDtd=true behavior or count as that profile's implementation.
Keep URI-opening constructors, legacy compatibility, validation integration and parser contexts outside
this first candidate; retain syntax/default normalization/entity safety when the internal-DTD stage lands.

Before integration require: zero unresolved symbols/type conflicts; framework XmlReader identity;
character/document/entity/depth quota boundaries; unconditional external-resource denial (not null-resolver
empty expansion); fault state and input ownership; entity nesting and DTD normalization/defaults;
all targeted 1.x/name/encoding cases; both native DOM traces; then differential corpus/fuzz checks.
Writer and contract/generator name grammar require coordinated work before enabling broader names.
A working fork, complete source closure, full conformance and general performance remain unproven.
