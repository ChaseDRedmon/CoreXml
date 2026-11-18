# Packaged dictionary deployment witness

A standalone package-only application, intentionally outside the solution. It exercises **30 independent cases per process**: Default/Metadata × IDictionary/IReadOnlyDictionary/IImmutableDictionary string-key roots × int/string?/int?/Leaf/nested generic-only dictionary. Only one model property is active per case. Each case checks string, UTF-8 bytes, a borrowed stream, declared-interface root, independent XML names/order/nil/value oracles, true generic Current-once counters, native peer and opaque converter controls. Cases report independently; any failure makes the process fail.

Do not add caller preservation roots for private library methods. The same fixture exposed PR65's missing `GenericDictionaryEntries<int>`/`<int?>` native code: JIT/full-trim 30/30 each, NativeAOT 12/30. This is a finite regression witness, not general AOT certification. Ordinary graph constructors and generated collection helpers are explicit rooting inputs, not evidence that preservation was unnecessary.

## Run against local packages

Use repository `global.json` (SDK10.0.300), .NET10.0.8, Linux x64 and the installed native toolchain. Obtain **local, unmodified** `System.Text.Xml` and analyzer `0.0.0-local` packages with the repository package verifier; do not use project references. Prepare a NuGet.Config with only the local feed, cleared sources/fallbacks, cached10.0.8 runtime/ILLink/ILCompiler/NativeAOT runtime archives as required. No dependency download/install is implicit authorization.

For each profile use a new external output/intermediate/cache/HOME/CLIHOME/TMP directory. Run through `env -i` with explicit PATH/DOTNET_ROOT, `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `DOTNET_GENERATE_ASPNET_CERTIFICATE=false`, `DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true`, `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1`, explicit runtime selection, and no inherited global tools. Capture full stdout/stderr/exits and package/tool/image hashes. Configure `BaseIntermediateOutputPath`, `MSBuildProjectExtensionsPath`, `OutputPath`, `PublishDir` and `RestorePackagesPath` outside the source tree, consistently for restore and publish.

Common restore/publish properties: `Configuration=Release`, `RuntimeIdentifier=linux-x64`, `NuGetAudit=false`, `DisableImplicitLibraryPacksFolder=true`, `DisableImplicitNuGetFallbackFolder=true`. Restore with the isolated config, then publish `--no-restore` with matching properties:

| Profile argument | SelfContained | PublishTrimmed | PublishAot | TrimMode |
|---|---|---|---|---|
| jit | false | false | false | full |
| fulltrim | true | true | false | full |
| aot | true | true | true | full |

Execute the JIT image using `dotnet exec --fx-version 10.0.8 --roll-forward Disable <published>/DictionaryDeployment.dll`; execute the full-trim and AOT native apphosts directly. All receive five arguments:

```
<profile> <unmodified-input-package-Core.dll> <input-Core-SHA256> <package-producing-commit> <new-report.json>
```

Extract the input Core DLL from the selected nupkg. The application checks its hash, the linked assembly's informational commit, runtime10.0.8, and dynamic-code status (false only for AOT). This finite association is not publisher authentication or a source-to-native provenance theorem. A report file must not already exist. Preserve failed inputs/images/logs before correction; use new execution roots, never rerun old producers in place.

Warnings are intentionally visible. Passing finite profiles is not clean-linker acceptance, arbitrary metadata/reflection-disable support, sandboxing, concurrency, rollback, deep-freeze or performance evidence. Expected output: one process per profile, 30 reported cases per process—not30 xUnit tests or processes. Exact delivered results and warning counts belong to the reviewed PR/issue receipts; see [scope](../../docs/evidence/generic-dictionary-deployment-summary.json).
