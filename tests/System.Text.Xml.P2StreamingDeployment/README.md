# P2 streaming deployment oracle

The original fixture source pin is `159286d1e69fe9d2344c5877024d1d21947118ed`;
the documentation handoff base is `3910f2d`. Historical source-only status is
superseded by the finite executions below, not by general deployment approval.

## Observed executions

JIT/fulltrim/AOT × absent/true/false each executed **exactly 21 ordered markers**
(189 total). Raw warning records per cell: **JIT 0, fulltrim 91, AOT 176**.
These are raw counts, not unique warnings or warning-clean publishing.

JIT absent is retained in `/var/tmp/stx-p2-deploy04/diagnostic-jit-absent`;
JIT true/false in `/var/tmp/stx-p2-deploy05`. Fulltrim absent executed the
retained publication in `/var/tmp/stx-p2-trimexec01`; fulltrim true/false and
AOT absent/true executed in `/var/tmp/stx-p2-deploy07`. AOT false executed
the retained image in `/var/tmp/stx-p2-aotexec01`. Execute-only continuations
did not rebuild. Earlier failed epochs and pre-execution guard stops remain
separate failures; see the [exact handoff](../../docs/VERIFICATION.md#p2-streaming-and-deployment-handoff).

This is finite Linux x64/runtime 10.0.8 generated-contract evidence, not general
reflection/trim/AOT safety. Hosted verification is PRIVATE, pending authorization;
M4 closure and public distribution are not approved. The recipe below requires
fresh coordinator authority; this documentation update ran no SDK commands.
PackageReference-only consumer; Core is not PrivateAssets, analyzer is private.
No warning exemptions, suppressions, project references or preservation attributes.

## Oracle

Nine fresh processes: JIT/fulltrim/AOT × absent/true/false reflection switch.
Each requires 21 ordered PASS markers (189 total); no existing marker is removed.
Default and Metadata cover literal nested child/enum/list/dictionary/array XML,
explicit metadata, configured/context misses, async scalar reads/enumeration,
flat-object writes, borrowed streams and options ownership/freezing.
The miss marker additionally asserts constructor/accessor and stream counters:
unsupported async object read/enumeration/nested-object write, configured write
misses and supported pre-canceled reads/enumeration/writes must leave model and
transport untouched and the borrowed stream undisposed. Synchronous configured
misses use strings; this does NOT claim synchronous stream pre-I/O admission.

JIT alone requires full positive reflection metadata and actual reflection
serialize/deserialize. Trim/AOT enabled policy instead queries `typeof(object)`,
a deterministic unsupported reflection contract: NotSupportedException establishes
that policy permitted entry; disabled must throw InvalidOperationException first.
Direct, interface, composed, implicit and post-switch-latch queries use this same
contrast. No trimmed/AOT reflection-success requirement is inferred.

## Coordinator-authorized runner

Only Linux x64 is admitted. Example (NOT execution authorization):

```sh
rtk proxy python3 tests/System.Text.Xml.P2StreamingDeployment/run.py \
  --root /var/tmp/p2-NEW-EVIDENCE \
  --support /ABS/APPROVED-SUPPORT --approval /ABS/approval.json --rid linux-x64
```

Approval JSON must be independently authenticated by the coordinator. It contains:
- `files`: complete relative-file-path → SHA256 mapping of the support directory;
- `dotnet`: relative host file path;
- `sdkVersion`: exact approved SDK version (no roll-forward);
- `sdk`, `compiler`, `runtime`: selected SDK directory, its Roslyn/bincore/csc.dll,
  and shared/Microsoft.NETCore.App/10.0.8 directory;
- `feed`: offline directory containing matching candidate 0.0.0-local packages AND
  the approved complete restore/runtime/AOT support packages;
- `nativeBin`: approved native compiler/linker/tool directory (sole PATH entry).

All files, including selected SDK/compiler/runtime/native tool bytes, are checked
against that inventory before use; symlinks and inventory differences reject.
Root must be new, canonical, external to the repository/support closure with an
existing parent. Each cell gets only the two consumer sources, pinned global.json,
explicit local-only NuGet config with cleared fallback sources/folders, private
HOME/CLI home/temp/package/HTTP/plugin caches. Child environments are constructed
from scratch: no inherited SDK, MSBuild, NuGet, startup hooks, compiler overrides,
PATH or runtime policy. Shared compilation is disabled. No feed/cache mutation
outside the fresh root is intended.

Raw stdout/stderr, exact argv/environment, UTC start/end and exit or timeout/error
receipts are retained. Root failure/end receipts survive validation/run failures;
preflight rejection occurs before root creation. Evidence is never replayed.
Warning identities are a census only: raw repetitions, locations and IL2026/IL3050
versus generator/compiler/linker/native diagnostics require independent review.

## Separate mandatory coordinator custody gate

This standalone script is NOT a sandbox or complete custody verifier. Before any
SDK run, coordinator must authenticate approval and candidate provenance, fence
ancestor MSBuild imports/configuration and all SDK-resolved imports, verify selected
SDK/compiler/runtime use from actual build evidence, capture generated source/PE/
PDB/application/dependency closure, approve OS/native libraries and tool execution,
provide network denial for genuinely offline operation, and prevent concurrent
input mutation (or independently reconcile complete pre/post inventories). The
runner's local-source configuration alone does not enforce network isolation.
Coordinator must also supervise descendant-process settlement on timeout (Python
only terminates its direct child), retain partial evidence, and independently
review warnings and published binaries/runtime policy before accepting results.
No source receipt or exit-zero substitutes for these gates. General reflection,
trim/AOT safety, hosted async I/O, parity, release and publication remain excluded.
