# P2 streaming deployment oracle — SOURCE ONLY

Owned files: Program.cs, P2StreamingDeployment.csproj, run.py, README.md.
Base: `159286d1e69fe9d2344c5877024d1d21947118ed`. No SDK execution authorized.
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
