# Immutable pre-move token benchmark

Source-only staging; no SDK, compiler or benchmark was run by the author.
`stage.py` reads **local Git objects only**, never fetches and never cleans up.
It fails if the exact commit, tree, any closure blob, or explicitly supplied fixture
SHA-256 differs. Use a new stage name every time; existing stages cannot be overwritten.

Historical identity:
- Commit: `9429a937b37d82389e94e58e0e46cb966dbdf46f`
- Tree: `be05bb3c04325baf3cee40b9c16777536755753d`
- Blob pins: `BLOBS` in `stage.py`; each is validated both by tree lookup and Git blob hash.
- Implementation closure: historical `CandidateUtf8XmlTokenReader.cs`, its lexical partial,
  `CandidateUtf8XmlWriter.cs`, `CandidateXmlNamespaceScope.cs`, `XmlNameCharacters.cs`.
  The namespace scope/name helper are compile dependencies even with namespace mode off.
  License/provenance are retained too. No stream adapters or general parser are compiled.

## Stage and review (no SDK)

```sh
rtk proxy sha256sum benchmarks/System.Text.Xml.Benchmarks/TokenBenchmarks.cs
# Supply the approved hash from that exact candidate, not a guessed revision.
rtk proxy python3 benchmarks/token-baseline/stage.py stage-UNIQUE --fixture-sha256 APPROVED_SHA256
```

Review `stage-UNIQUE/identity.json`, `bindings.diff`, `TokenBaseline.csproj` and saved
`TokenBenchmarks.original.cs.txt`. The generator snapshots the existing candidate fixture;
it does not edit it. Only three using directives change: two nested-token aliases and
one import replaced by reader/writer aliases. Historical source bytes are unchanged.
The internal historical writer is compiled into this executable, not made public or wrapped.
No production project references, package references or candidate production files exist
in the explicit compile list. A local empty Directory.Build.props/targets prevents inherited
repository build customizations. SDK framework references remain necessary at the later gate.
Missing aliases/dependencies fail compilation; there is no fallback to current Core.

All four operation bodies remain unchanged (labels still say `public`, but those two
operations bind to the historical experimental types). The native operations still bind
to System.Xml. The independent literal fixture, byte/event oracles, limits, result ownership,
warmup, measurement loops and mismatch controls are unchanged. Expected-event JSON uses the
historical Token record (including its NamespaceUri property); compare emitted hashes and
wire identities, not only operation labels. This is a historical implementation comparison,
not public-API equivalence, conformance or backend adoption evidence.

## Later coordinator-authorized gate only

After independent source review, use the same approved SDK/configuration/runtime and
host controls as the candidate. Restore/build are separate coordinator-owned actions:

```sh
# NOT executed here; run only at the authorized gate.
rtk proxy dotnet build benchmarks/token-baseline/stage-UNIQUE/TokenBaseline.csproj -c Release
rtk proxy dotnet benchmarks/token-baseline/stage-UNIQUE/bin/Release/net10.0/TokenBaseline.dll --tokens --verify-only
```

Retain commands, exit codes, raw stdout/stderr, identity.json, complete stage sources,
SDK/runtime/host/settings and resulting binary hashes in new evidence roots. Verify both
implementations' fixture identities and all four operations before measuring. Recheck the
stage input hashes against identity.json before building/running; identity is not protection
against later local tampering or concurrent edits. Do not run a stale pre-existing DLL.

For the **forthcoming calibrated mode**, first obtain the final reviewed candidate
TokenBenchmarks.cs and its approved SHA-256, then create a fresh stage. Pass exactly the
same `--tokens` arguments to candidate and baseline DLLs (the launcher forwards everything
following `--tokens` unchanged). Do not implement a parallel calibration algorithm here.
If the new harness changes these using directives, adds dependencies, or requires another
entry point, staging/build must fail until separately reviewed compatibility work is approved.
The current probe is not calibrated; repeated smoke timings are not a substitute for the
250ms/15-batch/three-process protocol. No timing or runtime readiness claim is made here.
