# Packaged immutable-interface read-first deployment witness

This standalone package-only net10 application is intentionally outside the solution. It runs **50 independent cases per process**: Default/Metadata × IImmutableList/Queue/Stack/Set/Dictionary<string,T> × int/string?/int?/Leaf/nested IImmutableList<int>. Each literal activates one of25 properties; all others start null. There are no caller immutable initializers, direct CreateRange/Create/Empty/ToImmutable/builder calls, or private-helper preservation roots. Deserialize is the first operation; existing generated dependency helpers are never invoked by the fixture.

Each case checks string/UTF8span/borrowedStream and runtime-Type declared-root reads, genuine native result shape, independent logical values/order or multiset, namespace reset/Item/Entry-key/Value/nil oracles, string/byte/stream writes and independent second-fold expectations. Stack wire1,2,3 becomes3,2,1 and reads back1,2,3; it is not an order-preserving adapter. Set equal-payload Leaf/inner-list references stay distinct. Missing/nil/both-empty, malformed/DTD/wrong structural namespace rejection, owned-source I/O and duplicate-before-second-converter controls are included.

Cases report independently and the process fails if any case fails. The original new-fixture source-I/O control used an empty MemoryStream and produced Root element is missing instead of the injected exception (all3profiles40PASS10FAIL). Its source/images/1565-file compiled archive remain preserved. Only the testdouble changed to a plain nonseekable Stream with throwing Read overrides; every other assertion/oracle and project stayed identical. This was not a product bug or a reason to change production.

## Reproduce using local packages

Use repository global.json/SDK10.0.300, runtime10.0.8, Linux x64 and installed clang/lld/native prerequisites. Prepare an isolated NuGet.Config clearing all feeds/fallbacks and pointing only to local runtime/analyzer 0.0.0-local packages plus needed cached10.0.8 runtime/ILLink/ILCompiler/NativeAOT runtime archives. No project references or dependency downloads/installs are implied.

For every profile create new external HOME/CLIHOME/TMP/output/intermediate/private NuGet cache paths. Use env-i with explicit PATH/DOTNET_ROOT; disable telemetry, ASP.NET certificate generation, workload notifications and inherited global-tool injection. Set matching Configuration=Release, RuntimeIdentifier=linux-x64, BaseIntermediateOutputPath, MSBuildProjectExtensionsPath, OutputPath, PublishDir, RestorePackagesPath and RestoreConfigFile for restore and publish. Keep NuGetAudit=false, DisableImplicitLibraryPacksFolder=true and DisableImplicitNuGetFallbackFolder=true. Restore locally, then publish --no-restore:

| Profile | SelfContained | PublishTrimmed | PublishAot | TrimMode |
|---|---|---|---|---|
| jit | false | false | false | full |
| fulltrim | true | true | false | full |
| aot | true | true | true | full |

Execute JIT via `dotnet exec --fx-version 10.0.8 --roll-forward Disable <published>/ImmutableDeployment.dll`. Execute the trimmed apphost and NativeAOT executable directly. Pass five arguments:

```
<profile> <unmodified-input-package-Core.dll> <Core-SHA256> <package-producing-commit> <new-report.json>
```

Extract Core.dll from the selected runtime nupkg. The application checks its hash, linked informational commit, runtime and dynamic-code flags (false only for AOT). Capture all commands/environment/cwd/raw streams/exits/warnings and image/cache/package/tool hashes. Reports use CreateNew; preserve failed sources/images before correction and never replay old producers in place. See tools/stx-workflow/README.md for the capture and package verifier.

The initial corrected fixture passed50/50 per profile against the unchanged PR66 package. Exact final-head results belong to delivery PR/issue receipts; see [bounded evidence](../../docs/evidence/immutable-interface-deployment-summary.json). Three app executions/150 inner cases are not150 xUnit cases/processes. Warnings remain visible. Generated constructor/factory helpers, typed interface references and ordinary model metadata remain explicit rooting inputs: this is not a whole-IL callgraph, preservation necessity/sufficiency theorem, clean-linker acceptance or general trim/AOT/reflection-disable/provenance/conformance/performance guarantee. Production still uses System.Xml.
