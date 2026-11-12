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

Successful cases print `RUNTIME 10.0.8 jit|aot` and `PASS CASE`. Failures, including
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
and already cached .NET 10.0.8 dependencies. An unresolved package is a profile blocker, not
permission to download, install, change runtimes, or use .NET 11. Example profile properties:

| Profile | Restore and build/publish properties | Execute |
|---|---|---|
| JIT | `RuntimeIdentifier=linux-x64`, `SelfContained=false` | `dotnet --fx-version 10.0.8 --roll-forward Disable OUTPUT/System.Text.Xml.PublishSmoke.dll jit CASE` |
| Trimmed | `RuntimeIdentifier=linux-x64`, `SelfContained=true`, `PublishTrimmed=true`, `TrimMode=full` | `OUTPUT/System.Text.Xml.PublishSmoke jit CASE` |
| NativeAOT | `RuntimeIdentifier=linux-x64`, `PublishAot=true` | `OUTPUT/System.Text.Xml.PublishSmoke aot CASE` |

Use the same properties and `BaseIntermediateOutputPath` for a profile's restore and subsequent
`--no-restore` build/publish. Set `OutputPath` and publish `--output` outside the source tree.
No restore/publish is performed by this project merely existing.

For offline SDK launches, explicitly set `DOTNET_CLI_TELEMETRY_OPTOUT=1`,
`DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true`, and `NuGetAudit=false`; isolate CLI home
and disable first-run certificate generation. These are SDK controls, not OS network isolation.
ILLink 10.0.8 requests a servicing-prerelease tool runtime. A tool-only
`DOTNET_ROLL_FORWARD=LatestPatch` permits the installed stable 10.0.8 without the tool's
broader default major roll-forward; first verify the installed 10.0 patch set. Do not edit
cached tool configuration. Keep exact-version/Disable consumer launch checks separate.

Intentional RUC/RDC compiler warnings remain visible instead of becoming errors. Linker/AOT
warnings also remain visible so the runtime outcomes can be investigated; their presence is
not clean analyzer acceptance or AOT safety. Other C# warnings retain warnings-as-errors.
Do not add fixture preservation roots or suppressions to make unsupported cases appear supported.

There is no verified general XML/global reflection-disable profile here. Generated/manual
metadata and a missing-contract check are not substitutes; neither are System.Text.Json
feature switches or disabling the NativeAOT reflection scanner. Issue #14 AC4 and broader
#3/#6 trim/AOT support remain open until the required independent actual evidence exists.
