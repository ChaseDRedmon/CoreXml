# Publish-and-run smoke consumer

This standalone, non-packable consumer uses **existing selected library/generator DLLs**
(`StxLibraryConfiguration=Release` by default). It neither rebuilds those projects nor
falls back to another configuration. It is intentionally outside the solution/unit suite.

Run every case separately with exactly two arguments: `jit|aot CASE`.

- `generated`, `manual`, `converter`: exact wire, list/dictionary/array/scalar values,
  read-back and rewrite; manual root/nested metadata and converter dispatch counts.
- `generated-interfaces`: read-first nested list/dictionary interface fallbacks, concrete types,
  values and exact rewrite; no direct fixture calls to their parameterless constructors.
- `missing-contract`: a configured generated resolver must not gain implicit object-contract
  reflection fallback. This does **not** disable collection reflection or global reflection.
- `reflection-new`, `reflection-instance`, `reflection-interface-new`,
  `reflection-interface-instance`, `reflection-composed-new`, `reflection-composed-instance`:
  concrete/interface/composed acquisition and lookup, then nested round-trip.

Successful cases print `RUNTIME 10.0.16 jit|aot` and `PASS CASE`. Failures, including
unsupported trimming/AOT behavior, print the exception and exit 1; never count them as passes.
Runtime version and dynamic-code mode are checked. Publishing alone is not execution evidence.

Publish a second, isolated image with `-p:StxGetterOnly=true` and run only `jit|aot typed-getter`.
This excludes `Program.cs` and its generated graphs. It obtains typed root metadata directly,
deserializes scalar list/dictionary interfaces before writing, and uses a resolver override
that throws on any lookup. No fixture calls the concrete parameterless collection constructors.
Generated dependencies preserve only exact supported closed collection constructors; they
do not make arbitrary manual/reflection graphs or global reflection-disabled execution safe.

## Isolated final gate

Finish all code/review first. Use fresh absolute output/intermediate directories per profile,
finite timeouts, and the repository's Rust `capture` command for each restore, build/publish,
and individual execution. Do not reuse an exclusive attempt or automatically retry a failure.

Restore only with an explicit NuGet.Config containing `<packageSources><clear /></packageSources>`
and already cached .NET 10.0.16 dependencies. An unresolved package is a profile blocker, not
permission to download, install, change runtimes, or use .NET 11. Example profile properties:

| Profile | Restore and build/publish properties | Execute |
|---|---|---|
| JIT | `RuntimeIdentifier=linux-x64`, `SelfContained=false` | `dotnet --fx-version 10.0.16 --roll-forward Disable OUTPUT/System.Text.Xml.PublishSmoke.dll jit CASE` |
| Trimmed | `RuntimeIdentifier=linux-x64`, `SelfContained=true`, `PublishTrimmed=true`, `TrimMode=full` | `OUTPUT/System.Text.Xml.PublishSmoke jit CASE` |
| NativeAOT | `RuntimeIdentifier=linux-x64`, `PublishAot=true` | `OUTPUT/System.Text.Xml.PublishSmoke aot CASE` |

Use the same properties and `BaseIntermediateOutputPath` for a profile's restore and subsequent
`--no-restore` build/publish. Set `OutputPath` and publish `--output` outside the source tree.
No restore/publish is performed by this project merely existing.

For offline SDK launches, explicitly set `DOTNET_CLI_TELEMETRY_OPTOUT=1`,
`DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true`, and `NuGetAudit=false`; isolate CLI home
and disable first-run certificate generation. These are SDK controls, not OS network isolation.
ILLink 10.0.16 requests a servicing-prerelease tool runtime. A tool-only
`DOTNET_ROLL_FORWARD=LatestPatch` permits the installed stable 10.0.16 without the tool's
broader default major roll-forward; first verify the installed 10.0 patch set. Do not edit
cached tool configuration. Keep exact-version/Disable consumer launch checks separate.

Intentional RUC/RDC compiler warnings remain visible instead of becoming errors. Linker/AOT
warnings also remain visible so the runtime outcomes can be investigated; their presence is
not clean analyzer acceptance or AOT safety. Other C# warnings retain warnings-as-errors.
Do not add preservation roots to unpreserved controls or suppress warnings to manufacture support. The separately named caller-preserved reflection fixtures below explicitly declare their finite graphs.

There is no verified general XML/global reflection-disable profile here. Generated/manual
metadata and a missing-contract check are not substitutes; neither are System.Text.Json
feature switches or disabling the NativeAOT reflection scanner. Broader global reflection-disable and
trim/AOT support remain open until the required independent actual evidence exists.

## Isolated smoke fixtures

`IsolatedSmoke.csproj` adds four separate consumer compilations selected by
`StxSmokeCase=generated|manual|converter|reflection`, plus the separate
`reflection-collections` witness. It compiles exactly one
`Cases/<case>.cs`; only `generated` references the analyzer. Models are defined independently
in each source file, with no shared cross-profile objects or preservation roots. The reflection
fixture explicitly preserves its own model types as described below. The legacy project
excludes `Cases/**/*.cs` and remains otherwise unchanged. These fixtures are
not called by the existing workflow, solution, or unit suite.

Each isolated executable requires exactly `jit|aot CASE`, checks
`Environment.Version == new Version(10, 0, 16)` and dynamic-code support against the requested
mode, validates its case arguments, and prints the runtime marker before contract/value assertions. Only completed assertions
print `PASS CASE`; an exception is a nonzero failure, never a substitute pass.

- `generated` and `reflection`: exact root/type and ordered member metadata (wire name,
  declared type, kind, namespace, required flag), inherited attribute, ignored property,
  namespaced required elements, and a nested child contract. Independent expected wire,
  readback values and rewrite are checked for root and child. Missing required root and
  nested members must throw. A legitimate empty class has exact metadata, write, read and
  rewrite checks.
- `manual`: explicit typed root metadata for `id` and `name`, exact
  `<record id="7"><name>Ada</name></record>` wire, readback and rewrite, with a resolver
  that throws on any unexpected contract lookup.
- `converter`: an `XmlConverter<Value>` handles the root itself with no object metadata.
  A rejecting resolver detects any unexpected contract resolution. The default converter
  root is `Value`, not an attribute-derived lowercase name: exact wire is
  `<Value>17</Value>` for model value 7 (+10/-10). The read callback consumes its bounded
  subtree to EOF; readback, rewrite and one read/two write calls are asserted.

The reflection profile calls a reachable helper with
`DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(T))` separately for
`Record`, `Base`, `Child` and `Empty`. This is caller preservation of this finite
declared-type graph only. Preservation does not recursively guarantee arbitrary runtime-discovered
types or every reflection dependency. Incomplete preservation is unsupported and cannot be
universally auto-detected. There is no empty-property heuristic or production resolver change.
These four object profiles exclude collections. The separate `reflection-collections` case
preserves `SmokeEnvelope`, `SmokeLeaf`, `List<SmokeLeaf>`, `Dictionary<string, SmokeLeaf>` and
`SmokeLeaf[]`. It asserts exact root/leaf metadata and factories, then list/dictionary/array/scalar
wire values 11–15, readback and rewrite for each of the six `reflection-*` routes listed above.
Run each route separately against the reflection-only image; these are six processes sharing
one explicit preserved graph per mode, not six separately isolated route images.
For this case, replace the template's final CASE argument with one of those route names.
The generated analyzer is absent from both reflection cases. Neither preserved witness proves
the cause of historical unpreserved failures, and the legacy cases remain separate.

For any caller-preserved graph, preserve mapping attributes, accessor metadata, required/init-only
validation facts, lifecycle callbacks, read constructors, nested contracts and exact closed
collection types/constructors. Root preservation alone is insufficient. Partial stripping cannot
generally be detected; valid empty/all-ignored contracts must not be rejected by a heuristic.
Collection reflection and conservative warnings remain; this is not global reflection-disable
or arbitrary graph support.

### Selected producer provenance

`IsolatedSmoke.csproj` accepts optional `StxRuntimeAssembly` and `StxGeneratorAssembly`
MSBuild properties. Defaults resolve to the same exact in-tree
`src/System.Text.Xml/bin/$(StxLibraryConfiguration)/net10.0/System.Text.Xml.dll` and
`src/System.Text.Xml.SourceGeneration/bin/$(StxLibraryConfiguration)/net10.0/System.Text.Xml.SourceGeneration.dll`
paths (`Release` by default). Existing DLLs alone do not prove source provenance.
The reference/analyzer and `RequireSelectedBinaries` use these same selected properties;
a missing selected DLL fails rather than falling back to another path or configuration.
The generator is required and attached only for `StxSmokeCase=generated`. This does not
change the legacy project.

For the separately authorized final gate, the coordinator may build both producers from
the reviewed source in an isolated fresh root, with distinct absolute intermediate/output
paths outside the checkout and the same offline/capture controls. Retain the source revision,
working-tree diff, exact producer commands/logs and SHA-256 hashes of both resulting DLLs.
Pass their exact absolute paths as `-p:StxRuntimeAssembly=...` and
`-p:StxGeneratorAssembly=...` on **both restore and publish**, unchanged for every consumer
using those producers. Record and verify the selected DLL hashes before and after the gate;
a missing file, hash mismatch or failed producer build is a blocker, with no fallback to
in-tree binaries or other builds. The consumer does not build the producers itself.

### Explicit isolated paths and offline capture

The project does not invent safe paths: SDK defaults still exist unless overridden. For
**every case and profile**, explicitly pass distinct **absolute** `BaseIntermediateOutputPath`,
`OutputPath` and `PublishDir`, outside the source tree. All three directories must differ
from one another and from every other image's directories. Do not rely on `--output` alone:
it selects publish output, not isolated restore intermediates. Pass the same properties on
restore and publish, including configuration, RID, self-contained mode, trim/AOT settings,
and selected library configuration. Use `--no-restore` for publish.

The following Bash template is an example, **not a record of commands run or tests passed**. It requires an already available Rust workflow
executable, selected runtime/generator DLLs, cached dependencies, an approved explicit
offline config, and a fresh evidence root. Do not install/build prerequisites or retry failures
automatically. Stop on any failed command; retain all attempts, stdout/stderr, warnings and
timeouts. Unresolved packages are blockers, not permission to use network sources.

The offline config must contain `<configuration><packageSources><clear /></packageSources></configuration>`
and be supplied explicitly with `--configfile`. Apply the offline SDK environment controls
above before launching this template, including `DOTNET_GENERATE_ASPNET_CERTIFICATE=false`,
an isolated `DOTNET_CLI_HOME`, and `NuGetAudit=false` on both operations. These controls
do not provide OS network isolation.

```bash
set -euo pipefail
CASE=generated
PROFILE=jit  # jit, trimmed, or aot; change CASE and PROFILE for every image
ROOT="/tmp/stx-smoke/$CASE-$PROFILE"  # fresh, absolute, outside the checkout
OBJ="$ROOT/obj/"
OUT="$ROOT/build/"
PUB="$ROOT/publish/"
EVIDENCE="$ROOT/evidence"
CONFIG="/absolute/path/to/offline/NuGet.Config"
PROJECT=tests/System.Text.Xml.PublishSmoke/IsolatedSmoke.csproj
CAPTURE=tools/stx-workflow/target/release/stx-workflow
RUNTIME_DLL="/absolute/fresh-producer-root/runtime/System.Text.Xml.dll"
GENERATOR_DLL="/absolute/fresh-producer-root/generator/System.Text.Xml.SourceGeneration.dll"
# Retain SHA-256 hashes of these exact files with the producer and consumer evidence.

props=(-p:StxSmokeCase="$CASE" -p:StxLibraryConfiguration=Release -p:Configuration=Release
       -p:StxRuntimeAssembly="$RUNTIME_DLL" -p:StxGeneratorAssembly="$GENERATOR_DLL"
       -p:RuntimeIdentifier=linux-x64 -p:NuGetAudit=false
       -p:BaseIntermediateOutputPath="$OBJ" -p:OutputPath="$OUT" -p:PublishDir="$PUB")
case "$PROFILE" in
  jit)     props+=(-p:SelfContained=false); MODE=jit ;;
  trimmed) props+=(-p:SelfContained=true -p:PublishTrimmed=true -p:TrimMode=full); MODE=jit ;;
  aot)     props+=(-p:SelfContained=true -p:PublishAot=true); MODE=aot ;;
  *) exit 1 ;;
esac
"$CAPTURE" capture "$EVIDENCE" restore 120 -- \
  dotnet restore "$PROJECT" --configfile "$CONFIG" "${props[@]}"
"$CAPTURE" capture "$EVIDENCE" publish 300 -- \
  dotnet publish "$PROJECT" --no-restore "${props[@]}"
if [ "$PROFILE" = jit ]; then
  "$CAPTURE" capture "$EVIDENCE" run 60 -- \
    dotnet --fx-version 10.0.16 --roll-forward Disable "$PUB/IsolatedSmoke.dll" "$MODE" "$CASE"
else
  "$CAPTURE" capture "$EVIDENCE" run 60 -- "$PUB/IsolatedSmoke" "$MODE" "$CASE"
fi
```

Keep intentional IL2026/IL3050, linker/AOT and other C# diagnostics visible; the existing
warning-as-error policy for other C# warnings is unchanged. Do not add suppressions, global
reflection-disable claims, scanner switches or extra preservation roots to manufacture success.
Any tool-only roll-forward requires separate approval and installed-runtime checks, without
changing the consumer runtime pin or cached tool configuration. Publication and execution
are separate evidence. Broader global reflection-disable and trim/AOT acceptance remain open.

## End-to-End Trim & NativeAOT Gate (`AotGate.csproj`)

`AotGate.csproj` (`Cases/aot-gate.cs` and `Cases/aot-gate-*.cs`) is a strict zero-warning (`TreatWarningsAsErrors=true`,
`EnableTrimAnalyzer=true`, `EnableAotAnalyzer=true`, `ILLinkTreatWarningsAsErrors=true`,
`IlcTreatWarningsAsErrors=true`) consumer exercising all AOT-compatible packages across `net10.0`
and `net11.0` (the core, HTTP, ASP.NET Core, JSON, Schema, Schematron, XPath, Cryptography, and
S1–S4 companion packages — `45` runtime assemblies on `net10.0`, `46` including
`System.Text.Xml.Compression` on `net11.0`, plus `System.Text.Xml.SourceGeneration` and
`System.Text.Xml.Analyzers`; `System.Text.Xml.CoreWCF` and `System.Text.Xml.CoreWCF.Security` are
verified separately):

- Sync (`string`, `ReadOnlySpan<char>`, `UTF-8 byte[]`, `ReadOnlySpan<byte>`, `Stream`) and async
  (`PipeWriter`, `PipeReader`, `Stream`) round-trips covering wrapped and unwrapped collections
  (`List<T>`, `int[]`, `HashSet<string>`, `Dictionary<string, T>`), namespaces, attributes,
  plain and `[Flags]` enums, Base64 `byte[]`, polymorphism (`WithDerivedTypes`), custom
  `XmlConverter<T>`, and C# 15 unions / closed hierarchies on `net11.0`.
- `System.Net.Http.Xml` context overloads (`XmlContent.Create`, `ReadFromXmlAsync`,
  `ReadFromXmlAsAsyncEnumerable`, `GetFromXmlAsAsyncEnumerable`, `GetFromXmlAsync`,
  `PostAsXmlAsync`, `PutAsXmlAsync`, `PatchAsXmlAsync`, `DeleteFromXmlAsync`).
- `System.Text.Xml.AspNetCore` context formatters (`SystemTextXmlInputFormatter(context)`,
  `SystemTextXmlOutputFormatter(context)`, `AddSystemTextXmlFormatters(context)`).
- `System.Text.Xml.XPath`, `System.Text.Xml.Schema`, and `System.Text.Xml.Schematron` compilation and evaluation.
- `System.Text.Xml.Cryptography` (`Utf8Canonicalizer`, `XmlSecurityPreflight`, `XmlEnvelopedSignature`, `XmlEncryption`).
- `System.Text.Xml.Json` (`XmlJsonTranscoder.FromContext<T>`, `ForFhirR4Directory`) and `System.Text.Xml.Json.AspNetCore` (`FhirDirectoryBridge`).
- `System.Text.Xml.Compression` (`net11.0` only: `ZstandardPipeWriter`, `ZstandardPipeReader`, `ZstdXmlDirectoryBuilder<TKey>`, `ZstdXmlDirectoryStore<TKey>`).

After the Release solution builds, publish and run both profiles on each framework using fresh output directories. All `net10.0` profiles (`AotGate.csproj`, `PublishSmoke`, `verify_packages.py`, CI, and `stx-workflow`) target host SDK `10.0.405` / runtime `10.0.16`, remediating `GHSA-p3jp-9v83-76w9` (`NU1903`) without `-p:NuGetAudit=false`.

```bash
set -e
evidence=$(mktemp -d)
for tfm in net10.0 net11.0; do
  for mode in jit aot; do
    dir="$evidence/$tfm-$mode"
    properties=(-p:PublishTrimmed=true -p:TrimMode=full)
    if [[ $mode == aot ]]; then properties=(-p:PublishAot=true); fi
    dotnet publish tests/System.Text.Xml.PublishSmoke/AotGate.csproj \
      -c Release -f "$tfm" -r linux-x64 --self-contained true "${properties[@]}" \
      --artifacts-path "$dir/artifacts" -o "$dir/run"
    "$dir/run/AotGate" "$mode"
  done
done
```

## Local package consumers on both SDKs

Use Python 3.11 or later and the Linux x64 SDKs listed in [CONTRIBUTING.md](../../CONTRIBUTING.md). After regression and separate builds of **both** solutions, run the following from the repository root. Supply a local NuGet source containing the restored CoreWCF dependency graph, such as a populated global package cache. Each attempt needs a new directory outside the checkout.

```sh
evidence=$(mktemp -d)
python3 -I -B tests/System.Text.Xml.PublishSmoke/verify_packages.py "$evidence/release" "$HOME/.nuget/packages"
python3 -I -B tests/System.Text.Xml.PublishSmoke/verify_packages.py "$evidence/debug" "$HOME/.nuget/packages" -c Debug
```

The script packs already built binaries for all 51 packable packages (`49` runtime packages, `System.Text.Xml.SourceGeneration`, and `System.Text.Xml.Analyzers`) into a local feed. It checks DLL paths, SHA-256 digests, symbol packages (`.snupkg`, on all 49 runtime packages), packed `README.md` metadata (including zero relative markdown links), `DevelopmentDependency=true` on `System.Text.Xml.SourceGeneration` and `System.Text.Xml.Analyzers`, `DOTNET-LICENSE.txt` on `System.Text.Xml` and `System.Text.Xml.CoreWCF`, and serviced dependency groups on `System.Text.Xml.CoreWCF` and `System.Text.Xml.CoreWCF.Security` before restoring a separate consumer per SDK (`49` packages on `net10.0`, `50` including `net11.0`-only `System.Text.Xml.Compression` on `net11.0`, with standalone `System.Text.Xml.Analyzers` verified separately on both TFMs alongside bundled analyzer activation) with an empty package cache and a source map restricted to local files. The generator belongs only in the analyzer directory. Every runtime assembly in each output must match the selected framework assets. Each consumer compiles the shared `Cases/aot-gate.cs` and `Cases/aot-gate-*.cs` sources with package references, binds `System.Text.Xml.CoreWCF` and `System.Text.Xml.CoreWCF.Security`, and runs all cases under the expected JIT runtime. Use the separate CoreWCF solution for full transport tests.

The verifier also checks the CoreWCF package dependency groups, then restores
two additional consumers per SDK from empty caches. A plain SDK application
round-trips XML and binds the adapter. The other runs the existing CoreWCF sample
server and stock WCF client over loopback and checks both the SOAP body and header.
The verifier checks the dependency DLLs against their package hashes and verifies
that the ASP.NET Core application gets WebUtilities from the shared framework.
Keep the sample's System.ServiceModel dependencies in the local source as well.

The offline consumer runs check package resolution. Run an audited restore separately
with access to a current NuGet advisory feed.

```sh
dotnet restore System.Text.Xml.CoreWCF.slnx --force-evaluate -p:NuGetAudit=true -p:NuGetAuditMode=all
```

Keep the logs, feed and hash manifest. A failed attempt leaves them available for inspection. The Rust `verify-packages` checks, including the negative consumer diagnostics, and the self-contained trimmed and NativeAOT executions of `AotGate.csproj` are separate gates. No package is uploaded.
