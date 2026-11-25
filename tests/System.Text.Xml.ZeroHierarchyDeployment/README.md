# #107 finite generated zero-prefix hierarchy witness (P1 / D1)

SOURCE ONLY; not restored, compiled, tested, published or executed. Outside the
solution. Exact package references `[0.0.0-local]`: System.Text.Xml and
System.Text.Xml.SourceGeneration (PrivateAssets=all). No ProjectReference,
assembly-reference substitute, reflection resolver, manual metadata, caller
model initializer or blanket model/preservation roots. Both actual generated
Default/Metadata context types supply their typed properties to public APIs.

The read-first literal wire is independent of output. Source-known public
non-hiding chains exercise INIT only in a base, only in a derived root, and
at three levels. The actual unmarked public root zero constructor invokes a
protected base argument constructor normally. The multilevel logical vector
is Alpha/Middle/Zeta (wire aliases a/m/z), globally Ordinal, deliberately unlike
base traversal, input order and configured output order. Missing INIT overwrites
seeds with 0/null; missing ordinary SET preserves constructor/callback state.
All INIT runs before OnDeserializing; ordinary SET follows wire order; then
OnDeserialized. Malformed/scalar/duplicate/DTD faults precede construction;
owned INIT/constructor exceptions retain identity and partial effects. No
reflection discovery trim/AOT claim is made.

## Coordinator-only future runs

Use a fresh physical external copy of this directory per profile, outside all
checkouts and inherited Directory.Build/Packages configuration. Qualify SDK
10.0.300, runtime/ref pack 10.0.8 and Linux x64 tools independently. Define X as
that absolute copy and DOTNET as the qualified absolute executable. Run in X.
Place only matching qualified Core/analyzer nupkgs plus necessary independently
qualified offline runtime/ILLink/AOT support packages in X/feed. Supply a local
NuGet.Config clearing all sources and fallback folders, with only X/feed.
Never silently use remote sources, a global package cache or version fallback.

Use a coordinator-approved scrubbed environment: private HOME,
DOTNET_CLI_HOME, TMPDIR, NUGET_PACKAGES=X/packages, NUGET_HTTP_CACHE_PATH and
NUGET_PLUGINS_CACHE_PATH; qualified PATH/DOTNET_ROOT; disable telemetry,
first-time experience, workload update checks, global tool path addition and
ASP.NET certificate generation. Keep complete separate stdout/stderr and exit
receipts for every command. These recipes are not execution authorization.

JIT (fresh copy):

```sh
rtk proxy "$DOTNET" restore ZeroHierarchyDeployment.csproj --configfile NuGet.Config -p:Configuration=Release
rtk proxy "$DOTNET" build ZeroHierarchyDeployment.csproj -c Release --no-restore
rtk proxy "$DOTNET" bin/Release/ZeroHierarchyDeployment.dll jit "$CORE" "$CORE_SHA256" "$COMMIT" "$X/report.json"
```

Full trim / NativeAOT (separate fresh copy each): set PROFILE=fulltrim and
PROP=PublishTrimmed, or PROFILE=aot and PROP=PublishAot. Restore and publish
properties must match. Publish AND execute, not compilation alone:

```sh
rtk proxy "$DOTNET" restore ZeroHierarchyDeployment.csproj --configfile NuGet.Config -r linux-x64 -p:Configuration=Release -p:SelfContained=true -p:$PROP=true -p:TrimMode=full
rtk proxy "$DOTNET" publish ZeroHierarchyDeployment.csproj -c Release -r linux-x64 --self-contained true --no-restore -p:$PROP=true -p:TrimMode=full -o "$X/publish"
rtk proxy "$X/publish/ZeroHierarchyDeployment" "$PROFILE" "$CORE" "$CORE_SHA256" "$COMMIT" "$X/report.json"
```

CORE is the retained, unlinked input Core DLL; CORE_SHA256 is its independently
pinned lowercase SHA256; COMMIT is the exact candidate informational-version
commit suffix. The process checks those bytes, linked Core version suffix and
runtime 10.0.8. AOT also requires both dynamic-code flags false. These checks do
not authenticate package provenance or distinguish fulltrim from untrimmed JIT;
retain actual command/image/output evidence separately. No environment/identity
introspection is needed by this program.

## Independently predicted success oracle (not observed)

For each mode in order `default`, `metadata`, expect exactly eight whole lines:
`PASS zero-hierarchy/<mode>/<case>` with cases in this order:

1. metadata
2. read-first
3. defaults
4. transports
5. independent-output
6. base-derived-only
7. precreation-faults
8. owned-faults

Then exactly `zero-hierarchy: passed=16; failed=0`, exit 0. JSON must contain
verdict PASS, passedCases 16, failedCases 0, completedAssertions 84, failures [],
matching profile/runtime/input SHA/version and observed dynamic-code flags.
Each mode contributes 42 assertions (5+5+2+7+6+5+6+6); do not derive expectations from run output.
Normal trace: base,middle,root,Alpha,Middle,Zeta,before:4,5,9,Second,First,after.
Empty trace: base,middle,root,Alpha,Middle,Zeta,before:0,0,0,after; values
0/0/0/71/82. INIT fault trace: base,middle,root,Alpha,Middle only.
Output element names/values: z,m,a,first,second / 9,5,4,1,2.

Retain source hashes, exact external-copy membership, Core/analyzer nupkg
SHA256/nuspec/payload pins, generated sources, compiler/PE/PDB bytes, package
cache inputs, SDK/runtime/ref/deployment tool/image and approved environment
pins, commands, raw warnings and reports. Never overwrite failed/completed
roots. Preserve all old #102/#106/preview Programs and their independent gates.
Finite success is not general AOT safety, clean-linker status, reflection-disable,
preservation necessity/sufficiency, parity, conformance, performance or release
approval. Fresh independent source review and coordinator gates remain required.
