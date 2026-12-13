# Combined revision checks

The [measured product](../micro/product.txt) includes the reviewed pull requests
and the changes needed where they meet. Each pull request keeps its own base.
For example, the segmented reader includes the work from its parent pull request.
Counting the whole stack as new changes at each step would count those changes
more than once.

## Git history

Run this in the repository root with the full integration history available.

```bash
python3 -I -B docs/evidence/milestones/verification/changes.py
```

[Inputs](inputs.csv) identifies the original base, tip and patch SHA-256 for
each submission, followed by the commit, tree and patch seen on the integration
branch. The [overlap list](overlap.csv) records the four file states when an
incoming patch did not apply byte for byte. Each state includes the file mode and
blob ID. A dash means the path was absent.

- `automatic` identifies changes that Git combined with earlier work.
- `resolved` identifies files with explicit conflict resolutions.
- `removed-intermediate` covers the temporary HTTP decoder in #597 that #636
  superseded. Both endpoints of #636 lack that file.
- `already-present` covers the HTTP content test file whose incoming state had
  already been reached.

The verifier checks both the complete and path-specific patch digests, the
parents, the continuity of each file's history and the final difference from
`f11b2b4`. The recorded resolution digest comes from the transient Git auto-merge
tree. The portable check verifies the resulting files and commits. It does not
reconstruct that temporary tree or prove behavioral equivalence.

### Why a fresh clone may print different patch hashes

Git can choose longer object names as the repository grows. The original
review diffs printed seven hexadecimal digits in text file index lines
and all 40 for binary patches. A fresh clone printed eight for text
files. The [patch reader](patch.py) requests full IDs, restores the
original width only in text index headers and leaves patch contents
intact. The checks use full commit, tree and blob IDs for file identity.
The recorded SHA-256 values are unchanged.

## Changes that needed combined tests

- The directory workloads now include entries that belong in a search result
  as well as referenced entries. The integration, FHIR conversion and Zstandard
  drivers must use the same graph. [`3d73742`](https://github.com/ChaseDRedmon/System.Text.Xml/commit/3d737424a059ae3a9a17b57489dcbaf23dc64e19)
  tests that graph and connects the solution builds.
- [`ed183ca`](https://github.com/ChaseDRedmon/System.Text.Xml/commit/ed183ca671826df0e078ddd7c7abbf36b364c101)
  includes the wide attribute-list input and product hashes in the benchmark
  preflight.
- Narrative namespace accounting and order must survive split UTF-16 input.
  The status of required binary members must also survive the new buffering
  strategy. [`623d0d3`](https://github.com/ChaseDRedmon/System.Text.Xml/commit/623d0d36224b17b4c485733dde17c9c76e9d38a6)
  exercises those combinations.
- Optional direct writers must still honor omission settings, while required
  defaults must remain on the wire. [`c0cf6fb`](https://github.com/ChaseDRedmon/System.Text.Xml/commit/c0cf6fb6c636d5f2aea649ea8e5eaad587b79e6a)
  checks the interaction of #638 and #649.

## CoreWCF package dependencies

The [dependency graph](corewcf-dependencies.csv) covers the adapter on #599
(`24154d4`) and the package change in [#653](https://github.com/ChaseDRedmon/System.Text.Xml/pull/653)
(`6fb6cb4`). The two revisions use the same SDK. The original restore reported
NU1902 for [WebUtilities](https://github.com/advisories/GHSA-6527-9fp8-r4x6)
and NU1903 for [Bcl.Cryptography](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).
The adapter now sets package minimums including both fixes. The core serializer
did not acquire those dependencies. The adapter references WebUtilities 2.3.15
on both targets and Bcl.Cryptography 10.0.16 on .NET 10 or 11.0.1 on .NET 11.
A web host can satisfy the WebUtilities dependency through its shared framework.

To inspect the current advisories in a clean checkout, run the following
separately from the timing hosts. Results depend on the advisory feed, SDK,
target frameworks and installed packages.

```bash
dotnet restore System.Text.Xml.CoreWCF.slnx --force-evaluate -p:NuGetAudit=true -p:NuGetAuditMode=all
dotnet package list --project System.Text.Xml.CoreWCF.slnx --vulnerable --include-transitive --no-restore
```

The adapter audit on `6fb6cb4` listed no vulnerable packages. Both configurations
passed the package-only checks, including separate console and CoreWCF web
consumers for each target. The [package verifier](../../../../tests/System.Text.Xml.PublishSmoke/verify_packages.py)
checks the two dependency groups, local package identities and deployed assets
and runs a loopback SOAP exchange. These checks do not establish that all runtime
components are serviced. The .NET 10.0.8 installation is a comparison point.

The standalone Release solution at `6fb6cb4` retained the cross-configuration
problem from [#598](https://github.com/ChaseDRedmon/System.Text.Xml/issues/598).
The Release tests and packages used direct Release builds. The combined
revision includes [#600](https://github.com/ChaseDRedmon/System.Text.Xml/pull/600).

The [combined dependency graph](combined-dependencies.csv) covers 12 project and target
combinations. We repeated the restore with audit enabled after removing the four
remaining host exceptions in [`dbc7158`](https://github.com/ChaseDRedmon/System.Text.Xml/commit/dbc715828def88c081fa8aa0a2c192eadd700d8b).
The adapter resolves WebUtilities from the package. The web SDK hosts resolve it from
the shared framework. Their assets files reported no NU19xx codes in this check.

The final reader follow-up in [#654](https://github.com/ChaseDRedmon/System.Text.Xml/pull/654)
stores the parser in the leased workspace. The combined reader keeps the namespace
arrays and QName offsets used by ordered XML content. [`d25e273`](https://github.com/ChaseDRedmon/System.Text.Xml/commit/d25e27326e29f620d59e539082aafdebcd29565f)
aligns the node reader with that struct and avoids copying its state to read the
pending offset. [Split UTF-16 tests](../../../../tests/System.Text.Xml.Tests/CombinedReaderContractTests.cs)
alternate an exact namespace budget and a budget one character short. They verify
both byte orders and both binding modes.

## Regression and integration evidence

All counts here refer to the [combined product](../micro/product.txt). Repeating a test in
a second configuration, on another runtime or through a different adapter counts as
another execution. The [test runs](tests.csv) identify each TRX file by its SHA-256.
The [command list](checks.csv) records the interval of each command and the digest of
its local log. The [manifest digests](manifests.csv) identify the original evidence
sets. Raw traces, build outputs, generated clients and external validators stay outside
the repository. A digest alone cannot reproduce a result.

Independent review covered 47 PRs and seven follow-up commits. The verifier found
65 instances where the applied change to a file differed from the individual
submission. Git combined 53 automatically and ten needed explicit resolutions. The remaining two
reflect an already-present file and the removal of an interim decoder.
Counting both sides of a move separately gives 1,786 changed paths.

| Configuration | Main, .NET 10 | Main, .NET 11 | CoreWCF, .NET 10 | CoreWCF, .NET 11 | Passed | Failed or skipped |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Release | 9,957 | 9,865 | 264 | 264 | 20,350 | 0 |
| Debug | 9,968 | 9,876 | 264 | 264 | 20,372 | 0 |
| Total | 19,925 | 19,741 | 528 | 528 | 40,722 | 0 |

All four builds had zero warnings and errors. Each configuration passed seven
serializer checks including 63 fixture and input combinations in the BenchmarkDotNet
preflight. Two generated UTF-8 cases check semantic equality only. Passing a
preflight does not supply timings. The Release pipeline checks and the FHIR CLI
report also passed.

Both solutions were restored before testing. Debug and Release regression runs
preceded separate builds, the serializer preflight and the live pipeline checks.
We used the project's [single pinned XML archive](../../../CONFORMANCE.md).
The CoreWCF solution check covers 18 project and target pairs in each configuration.
The build log must show the requested configuration on each path. Each of the
[28 adapter and dependency copies per configuration](solution-copies.csv) must
match the corresponding built assembly. The [runtime loader checks](../pipelines/loaded.csv)
cover separate benchmark hosts and look at the assemblies actually loaded.

### Wire, schema and package checks

The solution tests wrote 660 synthetic captures over both configurations and
runtimes. We checked the following cases with their own schemas and controls.

| Study | Observations |
| --- | --- |
| [Synchronous ITI-55](../../p15/xcpd/README.md) | 96 SOAP messages |
| [Deferred ITI-55](../../p14/deferred/README.md) | 168 exchanges, 336 messages |
| [XUA](../../p15/xua/README.md) | 72 envelopes, 36 headers and 144 rejected mutations |
| [Document exchange](../../p15/metadata/README.md) | 96 request and response pairs |
| [FHIR R4 Directory](../../p15/directory/README.md) | 60 records and 264 negative checks |

The 96 document exchanges have fresh hashes. The [replay](metadata.py) starts
with the original ITI-38, ITI-39 and ITI-80 captures. It replaces only the
loopback port, matched WS-Addressing message and correlation IDs, MIME response
boundary UUID and XOP attachment identifier suffix. It reconstructs all 192
HTTP entities and checks the original and new lengths and hashes against the
[original](../../p15/metadata/wire.csv) and [combined](metadata.csv) inventories. During collection it also compared every
reconstructed entity and content type directly with the corresponding live
capture. The document payload digests are unchanged.

The FHIR wire records matched the [initial inventory](../../p15/directory/wire.csv)
byte for byte. The HL7 validator produced the same [diagnostic counts](../../p15/directory/issues.csv)
with zero errors or fatal findings. Across repeated inputs there were 3,804
warnings and 2,748 informational findings. These include terminology and optional
narrative warnings.

An earlier [WSDL exercise](../../../../tools/WsdlInterop/README.md) on
`d25e273` passed all 24 Release calls. Its output comparison then failed on four
hashes. [#641](https://github.com/ChaseDRedmon/System.Text.Xml/pull/641) changed
the two invalid request types on both opt-in paths from a generic service fault
to a SOAP 1.1 `Client` fault. We retained the [old expectation](https://github.com/ChaseDRedmon/System.Text.Xml/blob/7ca6a34033fc7d72e4a721f1998707861eccdc43/docs/evidence/p13/wsdl/results.json)
and [updated those four response hashes](../../p13/wsdl/results.json).
The new checks accepted all 24 recorded exchanges and rejected 16 altered or old
faults. The next tool run stopped during a Debug build with exit 143. Its partial
results are excluded. A fresh run completed both configurations with identical
reports for all 48 exchanges, including the 24 generated-client calls.

On the same run, each configuration accepted six signed XUA requests and rejected
36 controls. The C-CDA sample retained its 34 expected warnings. The MHD validator
checked 131 files and reported zero errors, 488 warnings and 488 informational
findings.

- The [WSDL exercise](../../../../tools/WsdlInterop/README.md) generates clients
  from exported metadata and runs them against the live endpoints. The
  [XUA fixture check](../../../../tools/XuaVerification/README.md) verifies signatures
  independently of the serializer and checks the SOAP transport.
- The [C-CDA checks](../../../../tools/CcdaValidation/README.md) include schema, rules
  and field equivalence with known warnings. [MHD](../../../../tools/MhdRetrieval/README.md)
  tests ITI-67 search and byte-preserving ITI-68 retrieval. These exercises cover
  selected fixtures. They do not certify implementations or establish network eligibility.
- We ran package-only clients for [JSON conversion](../../p11/transcode/README.md),
  [FHIR over HTTP](../../p11/fhir/README.md), [ordered content](../../p13/narrative/README.md)
  and [compression over pipes](../../p10/pipes/README.md). The additional clients
  check restored assemblies and package contents in isolation from the working tree.

### Package and deployment checks

All ten primary package builds and twelve package-only consumer runs passed.
Four of the latter were CoreWCF web clients and servers exchanging SOAP on
loopback. We ran the four producer and consumer configuration combinations in
the repository's package verifier. The diagnostic checks covered three compile
outcomes and five checker rejection cases without launching their targets.

The [publish smoke program](../../../../tests/System.Text.Xml.PublishSmoke/README.md)
ran as a self-contained, fully trimmed JIT application and a Native AOT
application on Linux x64 using each target runtime. Its checks cover selected
core, HTTP and ASP.NET Core paths. They do not establish general trim or
Native AOT compatibility. The four additional package exercises built 24
packages across isolated feeds and executed ten more trimmed or AOT binaries.
Package counts include the same library packed in more than one test feed.

The pinned smoke runs used .NET 10.0.8 and .NET 11.0.1, matching the
measurements. The additional self-contained consumers targeting .NET 10
resolved 10.0.16. Their execution results are separate from the .NET 10.0.8
benchmark numbers.
