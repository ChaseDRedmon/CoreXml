# Everyday typed package witness (source only)

Candidate: `e1dc6cbfdbe5055ce9344fd8ec95ab5226ea9371`. Core and analyzer are both exact NuGet range `[0.0.0-local]`, both `PrivateAssets=all`. Target/runtime: net10.0 / 10.0.8, no runtime roll-forward. No ProjectReference, solution entry, manual model metadata, model converter rescue, reflection fallback, or blanket preservation roots.

## Finite contract

Exactly ONE argv: `jit`, `disabled`, `trim`, `aot`, or `reflection`. Invalid argv, failed oracle, wrong runtime, or managed execution labelled aot fails nonzero. Success ends with exactly one `EVERYDAY PASS profile=... markers=N` line. Exceptions are not swallowed.

Generated builds run seven oracle groups in each of Default and Metadata: **14 PASS markers + one terminal marker**. The seven groups are #123 retained box (two independent setters, literal read, literal write); #122 annotated scalar field and ignored unannotated field (literal read/write); #117 source-only unmarked actual public-zero NoSets model with mapped INIT `Revision` and public C# `required` ordinary SET `Name` (no `XmlRequired` or `SetsRequiredMembers`), missing-name preactivation rejection, absent revision typed default zero despite initializer 17, present revision 9, both assignments before OnDeserializing and exactly once with no replay (literal read/write); #119 existing List<int> identity and append (literal read/write); #121 genuinely generated base/derived contracts decorated only with public WithDerivedTypes registration (literal read, independent expanded-name/value output oracle, unknown-token rejection); #120 active self-cycle nil plus #118 frozen-options converter factory caching (independent output oracle and literal read); configured unregistered-model miss (no fallback). Four exact string write oracles: struct, field, required, populate. Multi-property struct and required output ordering is pinned with explicit `XmlPropertyOrder`. Derived and cycle output use two independent XElement oracles because namespace prefixes are not canonical. Total per mode: six read/write oracle pairs plus one no-fallback group. No roundtrip-only oracle.

The separately compiled reflection JIT build runs **five PASS markers + one terminal marker**: fields read/write, populate read/write/identity, same #117 `Required` model rejected with `NotSupportedException` before activation (`reflection-required-zero-rejected`), not required-model success, allowlisted derived read/write, and cycle/factory read/write. Reflection code is preprocessor-excluded from all default builds; no reflection metadata discovery on the trim/AOT path. StructuralStruct is an explicit generated-only opt-in, not claimed reflection parity. Reflection does not use generated-model fallback. Generated #117 emits `required-zero-init-set` once per mode; reflection deliberately rejects that identical source-only contract.

## Isolated recipes (not executed)

Coordinator supplies an approved SDK/compiler host, matching locally packed candidate Core/analyzer, offline framework/compiler/linker/native packs and a local-only NuGet.Config. Do not obtain packages from public feeds. Before running, record SDK/compiler versions, both nupkg SHA256s, source commit, restored assets and generated source/PE hashes. Source commit is a required external pin, not inferred from package version.

For EACH profile create a fresh, never-reused absolute root `$R`, copy this directory to `$R/src` (outside the repository and its Directory.Build props), and prepopulate `$R/feed` with approved packages. The profile's config must clear all package sources and fallback folders and list only `$R/feed`. Use separate roots for `jit`, `disabled`, `trim`, `aot`, and `reflection`; never reuse bin/obj/cache or overwrite a failed root.

Common shell environment (recipes only; use RTK wrappers):

```sh
export DOTNET_CLI_HOME="$R/home" NUGET_PACKAGES="$R/packages" TMPDIR="$R/tmp"
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
# Create the named directories before use. Record complete stdout/stderr and exit codes.
rtk proxy dotnet restore "$R/src/EverydayTypedDeployment.csproj" --configfile "$R/NuGet.Config" -r linux-x64
```

JIT: `rtk proxy dotnet run --project "$R/src/EverydayTypedDeployment.csproj" -c Release --no-restore -- jit`.
Reflection JIT: restore and run with `-p:WitnessReflection=true`, argv `reflection`; never enable this property for publishing.

Trim: restore with `-p:PublishTrimmed=true -p:TrimMode=full --self-contained true`; then separately `rtk proxy dotnet publish "$R/src/EverydayTypedDeployment.csproj" -c Release -r linux-x64 --self-contained true -p:PublishTrimmed=true -p:TrimMode=full --no-restore -o "$R/publish"`; execute `rtk proxy "$R/publish/EverydayTypedDeployment" trim`.

AOT: restore with `-p:PublishAot=true --self-contained true`; separately publish with `-p:PublishAot=true` instead of the trim properties above; execute the native binary with argv `aot`. Capture actual warnings; do not suppress, waive, or reinterpret a failed warnings-as-errors gate.

`disabled` is reserved for a coordinator-authenticated reflection-disabled configuration and runs the same generated oracles. **This candidate exposes no documented global reflection-disable switch; argv alone does NOT disable reflection.** No disabled-profile acceptance is claimed until the coordinator supplies and verifies an applicable mechanism. Explicit generated contexts and miss rejection are the source witness, not proof of process-wide reflection prohibition.

## Gaps / acceptance boundary

No SDK, restore, compile, runtime, diagnostics, trim, AOT, or package-consumption check has been run by the author. Package hashes/restore closure and generated PE identity must be pinned at the authorized gate. Finite source coverage is not deployment readiness, clean-linker assurance, general polymorphism/struct/populate support, arbitrary converter-family support, universal AOT safety, warning-route closure, or issue acceptance. Old Programs remain untouched. Fresh independent source review and coordinator-controlled regression-before-build gate remain required.
