# Verification checkpoint

Environment: SDK 10.0.300 selected by global.json from the repository directory;
runtime .NET10.0.8, Linux x64.

## Checkpoint5: EntityValue/PE rules and comment/PI callbacks

- Full xUnit gate: **278 passed,0 failed,0 skipped**;152 candidate cases.
  Compared with checkpoint4,94 added cases and four obsolete unsupported expectations retired (net+90).
  Separate Release solution build: **0 warnings,0 errors**.
- Independent source/security review preceded acceptance-test changes; source/test review preceded
  execution. Editor diagnostics consulted for all changed C# files: hints/style information only,
  not behavioral proof. No remaining material review findings within declared scope.
- References: decimal/hex, leading zeros, supplementary/noncharacter XML scalars, invalid/overflow
  references, semicolon and frame/quote boundaries, general-reference bypass and no same-pass rescanning.
- Normalization: literal CR/CRLF versus CharRef-produced CR, including already-normalized internal PEs.
  Entity values, comments and PI data share character/surrogate checks; no cross-frame completion.
- Real comment/PI values compared with native event tuples across five root buffer sizes; four native
  entity-content fixtures checked separately. This is not full-grammar/corpus differential validation.
- Actual PE integration covers empty/nested/adjacent/reused expansions, eager entity-quota rejection,
  accounting without synthetic padding, cycles, value origins and declaration-internal PE rejection.
- Source and both markup callback kinds exercise peek/read/push/pop/close/nested callback operations,
  propagated/swallowed failures, arbitrary exceptions, post-terminator publication and ownership.
- Production overlaid corpus rerun: **1398 pass /320 mismatch /867 not-run /0 harness-error**, exit1.
  Full report JSON-identical to checkpoint4, all2585 case results retained.
- Original unchanged-seed audit: **736 errors /12 warnings /9 hidden**, emission unsuccessful/exit1;
  JSON-identical to original. This is separate from the successful candidate/solution build.
- Retained artifacts: test-results/dtd-references.trx, dtd-references-tests.log,
  dtd-references-build.log, conformance-dtd-references.json and parser-audit-dtd-references.json,
  under gitignored artifacts/. Summary: evidence/dtd-references-summary.json.
- Limits: no full DTD/model/ATTLIST/defaults, standalone/origin rules, general parsed-entity markup,
  external contexts, Stream decoding, document events, candidate W3C profile or production wiring.
  No fuzz/performance/AOT claim. Actual lexer PE document/depth-quota integration remains narrower
  than the existing input-level policy tests. Line-counter overflow still lacks a dedicated case.
  No hosted workflow, package publication or paid-resource change.

## Historical checkpoint4: controlled decoded-input/DTD adaptation

- Full xUnit gate: **188 passed,0 failed,0 skipped**;62 new candidate cases. Separate Release solution
  build: **0 warnings,0 errors**. SDK10.0.300 / runtime10.0.8, repository global.json.
- Actual isolated candidate source compiles; all types internal, project nonpackable/test-only.
  It is a decoded-input/entity-budget component and narrow lexical consumer, NOT a complete XmlReader.
- Independent source/security review, focused re-review and final source/test/evidence review found
  no remaining material defect within that declared scope.
- Tests cover atomic long-overflow-safe quotas, eager nested syntax accounting, bounded admission,
  source read-ahead, entity/frame/CRLF restoration, logical cycles/depth, explicit boundary truncation,
  source/unsupported/policy faults, reentrant callbacks (including swallowed errors), input ownership,
  ASCII-name profile and XML-character/surrogate checks, immutable declarations and assembly isolation.
- One supported lexical fixture is compared with native parsing across five buffer sizes.
  This is not broad grammar, encoding or W3C validation of the experimental component.
- Native production overlaid corpus rerun: **1398 pass /320 mismatch /867 not-run /0 harness-error**,
  exit1, all per-case results unchanged from checkpoint3.
- Original seed audit repeated unchanged: **736 errors /12 warnings /9 hidden diagnostics**, exit1;
  report JSON-identical to the original. It is NOT the new component's build result.
- Retained logs/reports (gitignored): artifacts/test-results/controlled-reader-final.trx,
  artifacts/controlled-reader-tests.log, artifacts/controlled-reader-build.log, artifacts/conformance-controlled-reader.json and
  artifacts/parser-audit-controlled-reader.json.
- Editor diagnostics for ParserInput.cs were consulted; not behavioral proof.
- Review limits: no candidate Stream decoder/full DTD/full document parser, no fuzz campaign,
  no general performance/AOT claim. Dedicated Peek reentrancy, line-counter overflow (distinct from
  tested column overflow) and lone-CR normalization (distinct from CRLF) were not separate test cases.
- See experiments/System.Text.Xml.Reader/PROVENANCE.md, its upstream MIT notice,
  PARSER-FEASIBILITY.md and evidence/controlled-reader-summary.json.
  No production reader wiring, hosted workflow, publication or paid-resource change.

## Checkpoint3: parser extraction feasibility

- Current xUnit gate: **126 passed, 0 failed, 0 skipped**; separate Release solution build: **0 warnings/errors**.
  Local retained logs: artifacts/parser-feasibility-tests.log, artifacts/parser-feasibility-build.log and
  artifacts/test-results/parser-feasibility.trx (gitignored).
- Independent read-only dependency/license investigation, correctness/security review and focused re-review.
- Actual end-to-end opt-in fetch verified all seven pinned source/context files; four unchanged C# files
  audited against167 pinned public net10.0.8 reference assemblies, with no candidate-code execution.
- Seed emission intentionally fails: **736 errors /12 warnings /9 hidden diagnostics**, audit CLI exit1.
  This is NOT a failure to build the library/audit tool; nor is it a working replacement parser.
- Offline repeat report is JSON-identical to the first fetched run.
- CLI report-inside-input rejection: exit2; verified no report was written there.
- Added tests cover source hash/size, reference inventory/substitution/manifest checks, diagnostic retention,
  native/metadata probe controls, path separation and internal-DTD behavior through both native DOMs.
- Overlaid W3C rerun: **1398 pass /320 mismatch /867 not-run /0 harness-error**, exit1.
  Per-case results exactly equal checkpoint2; runtime library source is unchanged.
- First gate encountered xUnit2031 analyzer errors in new assertions; changed them to Assert.Single's
  predicate overload, then tests and separate build passed.
- See PARSER-FEASIBILITY.md and evidence/parser-feasibility-summary.json for concrete blockers, scope and
  the next controlled adaptation gate. Negative HTTP timeout/redirect/server-error paths were inspected,
  not exercised with a controlled server. No hosted workflow, package publication or new paid service.

## Checkpoint2: reader guards and explicit catalog overlay

- SDK10.0.300; dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release:
  **118 passed, 0 failed, 0 skipped**, zero build warnings.
- Separate dotnet build System.Text.Xml.slnx -c Release --no-restore: **0 errors, 0 warnings**.
- Editor diagnostics for DepthLimitedXmlReader.cs: no reported diagnostics; not behavioral proof.
- Current raw corpus: **1390 pass / 319 mismatch / 867 not-run / 9 harness-error**, exit1.
- Current explicit overlay: **1398 pass / 320 mismatch / 867 not-run / 0 harness-error**, exit1.
- Supplemental misc catalog: **8 pass / 1 mismatch**, exit1.
- Verified exactly four previous mismatch IDs became passes; only newly runnable hst-lhs-007 adds a mismatch.
- Root catalog SHA-256 unchanged after runs:
  a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52.
- Independent read-only correctness/security review completed before test gate.
- New tests cover full VersionNum tokens, namespace prefix guards, Skip/converter paths, error states,
  opt-in in-memory overlay behavior, hash/path/link/JSON rejection and unchanged input bytes.
- Benchmark probe rerun; provisional results and caveats remain in PERFORMANCE.md.
- Full conformance, parser-fork feasibility, XML1.1, AOT and remaining parity remain open.
  No hosted workflows, package publication, deployment or paid services were run.

## Initial cf44593 completed checks

- dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release:
  **81 passed, 0 failed, 0 skipped**, zero build warnings.
- Separate dotnet build System.Text.Xml.slnx -c Release --no-restore:
  **0 errors, 0 warnings** (runtime, generator, test, benchmark and conformance projects).
- python3 tools/fetch-conformance.py --self-test: archive path checks passed.
- Local W3C primary corpus run: exits1, **1386 pass / 323 mismatch / 867 not-run / 9 harness-error**.
- Supplemental misc catalog: exits1, **8 pass / 1 mismatch**.
- Allocation/timing probe completed; see PERFORMANCE.md.
- Independent read-only runtime, generator and corpus/security reviews performed before final gates.
  Fixes include namespace reset for dictionary entries, reserved xsi:nil mappings, strict nil attributes,
  nullable text semantics, C# required rejection, inherited ignore/mapping attributes, typed nullable
  generated setters, generator diagnostics, catalog validation and policy rejection classification.
- C# editor diagnostics were consulted during implementation; they were not treated as behavioral proof.
- No hosted workflow, package publication, deployment, NativeAOT validation or production access performed.

## Failures encountered and corrected

- First test command was launched from the parent directory, selecting preview SDK11 rather than the
  repository's pinned SDK10. It failed to compile malformed test-context attribute placement.
  Corrected the model declaration and reran all subsequent gates from this repository with SDK10.
- Generated nullable dictionary setters initially produced CS8619; generated cast types now preserve
  nullable annotations separately from typeof expressions.
- One invalid-character writer assertion expected XmlException, but System.Xml correctly throws
  ArgumentException; the test now verifies that actual documented error surface.
- Conformance failures are NOT corrected/hidden: full specification conformance remains blocked in #7.

## Test boundaries

The xUnit suite checks runtime binding, scalar lexical forms, namespace mapping, arrays/lists/dictionaries,
unknown/duplicate/required/null behavior, encoding and ownership, limits, DTD/XXE, cycles, converters,
frozen-option concurrency, real generated consumers, generator diagnostics, and corpus-harness safeguards.
It is not an exhaustive System.Text.Json API suite, full XML rule suite, fuzz campaign, or AOT test.
The fetcher network/download/digest/extraction paths have not been exercised end-to-end via the script:
the archive was downloaded separately, hash-checked, path-checked and extracted for the corpus run.
