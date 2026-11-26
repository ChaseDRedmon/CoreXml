# Decision requested: explicit decoded-reader opt-in

Status: **proposal, not accepted or shipped**. Source baseline:
`68af628842e4ed7b56331c5739f08e65ab19b77a`; live issues read 2026-11-26 UTC.
This is a decision input for existing #7 / #148 / #9, not another backlog.
Production remains System.Xml. No default replacement, release permission,
whole-library Fifth Edition claim or closure of those issues is proposed.

## Owner question

**Authorize design of a public experimental DTD-free reader factory returning
System.Xml.XmlReader, with internal implementation, explicit per-call selection,
caller-controlled document/depth limits and unchanged serializer routing, subject
to separate API/package promotion gates; or retain tool-only status?**

Recommended answer: authorize that bounded design direction **subject to the gates
below**. Approval is pending; this document records no owner authorization.
Silence retains tool-only status. The public factory/internal implementation split
is part of this binary choice, not a further visibility question. Final API naming
and signatures require separate API review; design authorization is not permission
to implement, execute, package or publish.

| Alternative | Smallest change and consequence |
|---|---|
| Retain internal/tool-only (safe default) | No new API or packaging. Continue explicit `--engine decoded` investigations. Cannot offer an ordinary package consumer a reader opt-in. |
| Explicit public reader-only factory (recommended direction) | Keep implementation internal; expose one clearly experimental factory family with Stream and TextReader inputs and a small explicit limits contract. Return framework XmlReader, not a second public reader hierarchy. Package closure and public compatibility obligations apply. No serializer switch. |
| Internal serializer pilot | Requires deliberate Core integration and a separate contract for metadata names, converters, defaults, unresolved values and refusal before effects. Not a consumer opt-in and not approved by the question above. |
| Backend option/default replacement | Much wider migration across reader, writer, helpers, metadata/generator and integrations. Defer under existing issues; not justified by reader corpus results. |

### Proposed placement and controls (not an approved API)

Keep the implementation and proposed factory in
`experiments/System.Text.Xml.Reader/`, assembly
`System.Text.Xml.Reader.Experimental`, namespace `System.Text.Xml.Experimental.Reader`.
Keep `CandidateXmlReader` and parser/decoder helpers internal; propose a separately
named public experimental factory with Stream and TextReader overloads returning
framework XmlReader. Do not move or source-link the parser into Core, add a Core
reference, or change `XmlSerializerOptions.CreateReader` / serializer routing.
Keep `IsPackable=false` until separate API/package promotion approval and evidence.

Expose caller-controllable positive finite `documentLimit` (UTF-16 units, default
16 Mi) and `elementDepthLimit` (1–1024, default 64). Reject zero/unlimited limits.
Fix `allowDtd=false`; do not expose a DTD switch, resolver or DTD quota knobs.
Retain internal fixed `entityLimit=1 Mi`, `entityDepthLimit=64` and
`contentModelDepthLimit=64`: these DTD-expansion limits are inactive in this
DTD-free surface, not caller-configurable protections or permission for DTD use.
Keep refill size 4096 internal; document/depth controls are not byte, memory, CPU
or time bounds. The internal DTD tooling profile remains separate and unchanged.

A reader-only factory avoids a misleading `XmlSerializerOptions` boolean: all
serializer overloads would otherwise appear to support the new backend. Do not
add reflection access, friend access for consumers, resolver injection, automatic
fallback/retry after parsing starts, or a second competing parser.

## What actually exists

- `experiments/System.Text.Xml.Reader/System.Text.Xml.Reader.csproj` builds
  `System.Text.Xml.Reader.Experimental`, net10.0, `IsPackable=false`.
  `CandidateXmlReader` is internal. Only tests and XmlConformance receive friend
  access; both projects reference the experiment. Core does not reference it.
- `tools/XmlConformance/Program.cs` dispatches edition matrix, canonical/DTD and
  selected-diagnostic commands. `EditionMatrix.EvaluateDecoded` constructs the
  candidate over original snapshot bytes in a MemoryStream: **decoded is an
  engine name, not a pre-decoded UTF-8-only transport**. It is separate from
  the `experimental` UTF-8 token engine and `production` engine.
- `XmlSerializerOptions.CreateReader(Stream/TextReader)` freezes options and
  constructs native XmlReader plus DepthLimitedXmlReader; Stream adds
  BomObservingStream. `XmlSerializer.cs` string/character/byte/Stream routes
  ultimately use the production factory/shared ReadRoot; ReadRoot requires the
  depth-limited wrapper. Merely deriving from XmlReader is not serializer admission.
- Public Core Utf8XmlReader/Writer and stream wrappers already exist. The older
  #9 issue-body statement that they are unimplemented is historical, not current
  source truth. They do not establish candidate DTD-reader adoption, resumable
  backend parity, general async support or a replacement serializer.

## Advertisable boundary if approved

The first opt-in would be synchronous, single-owner, namespace-aware,
nonvalidating XML 1.0 Fifth Edition / Namespaces 1.0 Third Edition **targeted**
reading, initially DTD-free. Do not advertise complete edition conformance.
XML 1.1, historical edition modes, namespace-disabled mode, validation/XSD,
external resources, async/cancellation, pipes, segmented/nonfinal token state,
zero-copy and general DOM/converter compatibility remain outside this choice.

| Axis | Actual candidate / incompatibility to retain |
|---|---|
| Stream | Strict owned decoder bridge over borrowed source. UTF-8, UTF-16 LE/BE, UTF-32 LE/BE, Latin-1 and ASCII allowlist only; no provider discovery or transport encoding override. Generic UTF-16 requires matching BOM; UTF-32 requires declaration even with BOM. Unsupported encodings are policy refusals, malformed bytes/contradictions are encoding errors. Not native encoding parity. |
| TextReader | Already-decoded UTF-16; declaration encoding is syntax metadata, cannot change decoding or prove original bytes. Test independently; do not transcode byte fixtures and call it transport acceptance. |
| Quotas | Constructor defaults: 16 Mi UTF-16 document units, 1 Mi expanded entity units, element/entity/content-model depths 64, refill buffer 4096. Element limit range 1–1024. Document/entity limits must be positive (no native-style zero/unlimited mapping). Root refill admits at most one excess unit to detect overflow; replacements charge document and entity budgets atomically, including intermediate syntax. These are not raw-byte, total-memory, CPU or wall-clock bounds. |
| Production/matrix differences | Production matrix uses element depth 1024; decoded uses 64. Token matrix uses byte/output/name/attribute limits, not interchangeable character budgets. Harness snapshot/file/report/work reservations are tooling guards, not limits automatically supplied to a public factory. Keep explicit quota units and errors; do not copy every XmlSerializerOptions setting or claim identical boundaries. |
| Ownership/failure | Candidate construction does not read/seek/dispose borrowed source. Close is idempotent and leaves source open; owned decoder state is cleared. Faults are terminal, no resumed input/publication. Reentry guards are not concurrent thread safety or a hostile-source sandbox. Partial events/effects are not rolled back. |
| XmlReader surface | Attributes/defaults, namespace resolver and materialized-value ReadValueChunk exist. CanResolveEntity=false; ResolveEntity is unsupported. Binary/async/navigation compatibility must be qualified by actual tests, not inherited API shape. |

## DTD/PE and serializer refusal are hard boundaries

Initial public opt-in must keep `allowDtd=false`. Existing internal DTD research
remains available only through its explicitly selected tooling profile; allowing
DTD later is a separate owner decision, not a hidden factory default.

The current internal profile allows bounded internal declarations/defaults and
inert external identifiers, but never external resolution. Missing PEs remain
strict profile errors. For standalone omitted/no, a missing general binding may
be preserved only after a successfully admitted preceding internal PE; a later
PE cannot legalize an earlier default. Content exposes EntityReference with empty
Value, and attribute/default values retain immutable text/reference segments.
Unresolved namespace/xml:lang/xml:space values refuse before binding. EOF with
such references is not a complete-value or normative syntax pass.

For standalone=yes, admitted PE history is restricted to effective internal empty
PE bindings. Nonempty/whitespace/external effective bindings remain unsupported.
The [owner P3 decision](https://github.com/ChaseDRedmon/System.Text.Xml/issues/7#issuecomment-7178641748)
supersedes the prior A3-P preference only for this restricted experimental profile:
check raw syntactic general references against final bindings before DTD
publication, including unused/losing declarations; do not rescan CharRef-produced
ampersands. Actual inclusion remains context-sensitive. Preserve old A3-P controls
separately. This is not a definitive W3C ruling or general validity classifier.

**No serializer opt-in is included.** Today DepthLimitedXmlReader rejects
EntityReference in content and scans attribute-value segments before exposing an
element, preventing unresolved literal spellings from silently becoming typed
values. Any later integration must preserve that refusal, terminal state,
quotas and borrowed ownership for reflection/generated/custom-converter routes.
Never erase references, concatenate them into ordinary strings, resolve externally
or retry native parsing after candidate effects. Reader-only approval cannot
waive these constraints or authorize bypassing the wrapper/ReadRoot invariant.

## Evidence and promotion gates (existing issues, not new tickets)

1. **Owner decision (#7/#9):** record authorize-design or retain-tool-only for the
   complete proposal above. No authorization is recorded here. API review and
   package promotion remain separate gates; public API source authorship is not
   execution approval, and internal-only is not packaged adoption.
2. **Source/security and notice closure (#7):** review the proposed experiment-only
   implementation home; keep candidate types internal and no public framework shadow types/private
   reflection. Audit all source-linked helpers, conditional namespaces, assembly
   identity/friend access and dependency closure. `PROVENANCE.md` pins upstream
   runtime v10.0.8 and selective adaptations; the experiment retains MIT notice,
   and Core packs its own DOTNET-LICENSE.txt. That does not prove a future package
   contains the entire required notice/source closure. Inspect exact nupkg contents
   and licenses for the proposed experiment-only placement; no new dependency or
   publication is authorized here.
3. **Exact candidate review then authorized verification (#148/#7):** independent
   source review first; preserve old fixtures/oracles and failures. Coordinator
   schedules relevant regression, then separate build, never this document task.
   Require literal events/values/namespaces/locations, EOF/trailing failures,
   quota edges, malformed and unsupported encodings, BOM/declaration combinations,
   Stream/TextReader buffer 1/7/64 and borrowed ownership/fault/reentry checks.
   Retain native and token lanes unchanged. Package promotion additionally needs
   actual external reader consumption, API/PE and applicable warning/trim/AOT
   checks; a successful build or source review is not that evidence.
4. **Profile acceptance (#148):** pin original corpus bytes and selected engine,
   recommendation/applicability/transport/limits. Zero unexpected mismatch or
   harness error for the advertised finite scope; account for every exclusion,
   unverified and not-run row. Inspect canonical OUTPUT/OUTPUT3 and diagnostic
   obligations separately. A DTD-free opt-in does not close DTD-wide #148.
5. **Broader integration (#7/#9):** only a later accepted contract may coordinate
   writer/helper/metadata/generator name grammar, DOM/default/entity semantics,
   serializer converters and transport parity. No reader-only round-trip claim
   while native writers/contracts reject some Fifth Edition names. Hosted/client
   true-async ownership and lifecycle holds remain separate.

Live evidence is bounded: #7 comments
[7180455907](https://github.com/ChaseDRedmon/System.Text.Xml/issues/7#issuecomment-7180455907)
and [7180557711](https://github.com/ChaseDRedmon/System.Text.Xml/issues/7#issuecomment-7180557711)
record original-byte matrix and finite differential observations. #148
[7181196303](https://github.com/ChaseDRedmon/System.Text.Xml/issues/148#issuecomment-7181196303)
attributes nine undeclared-reference cells with structured WFC evidence; E13
remains unverified and eleven external exclusions unchanged. These newer scoped
observations supersede neither historical failures nor broader closure gates.
An exit 0, syntax observation for an `invalid` case, four diagnostic witnesses or
selected canonical outputs cannot establish full conformance. See
[processing profiles](XML-PROCESSING-PROFILES.md),
[edition profiles](XML-EDITION-PROFILES.md), [verification](VERIFICATION.md),
[plan](PLAN.md), [features](FEATURES.md) and [design](NEXT-DESIGN-STAGE.md).

## Rollback / stop

Until gates pass, keep tool-only. After a future explicit opt-in ships, stop new
promotion on security, ownership, quota, unresolved-value or compatibility
regression; retain exact failed artifacts and return callers explicitly to the
native route before a new operation. Never silently switch an in-flight reader.
An internal experiment can be unwired; a public API cannot simply be deleted
without a compatibility decision. Default/native behavior and all old evidence
remain intact. No issue closure, SDK run, commit, package publication or default
change is authorized by this proposal.
