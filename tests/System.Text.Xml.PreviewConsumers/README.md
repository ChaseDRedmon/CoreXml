# Preview consumer source (#113)

SOURCE ONLY. Nothing here has been compiled, restored, published or executed.
SDK **10.0.300**, net10.0, runtime **10.0.8**, Linux x64 only. Exact package
versions: **[0.1.0-preview.1]**. Reflection references only Core; Generated also
references the analyzer with PrivateAssets=all. Shared source links stay inside
this fixture tree. No project or candidate assembly references.

## Future coordinator gate (not executed)

Use a fresh physical copy of this entire directory outside every candidate
checkout **for each** profile below. Do not run from this repository: its parent
build configuration is not part of this fixture. Let `X` be the absolute fresh
copy and `DOTNET` the qualified absolute SDK10.0.300 dotnet executable. Verify
runtime10.0.8, ref pack, SDK and deployment tools independently. Do not infer
those versions from global.json alone.

Place only the exact qualified Core/generator preview nupkgs in `X/feed`;
deployment profiles may additionally use explicitly qualified offline runtime,
ILLink and NativeAOT support packages. Preserve package SHA256/nuspec/payload
pins and candidate provenance. NuGet.Config clears remote sources and fallback
folders. The copied tree owns private packages, per-project obj/bin/generated,
and feed directories. For every invocation use a scrubbed coordinator-approved
environment with private HOME, DOTNET_CLI_HOME, TMPDIR, NUGET_PACKAGES=`X/packages`,
NUGET_HTTP_CACHE_PATH, NUGET_PLUGINS_CACHE_PATH; qualified PATH/DOTNET_ROOT;
DOTNET_CLI_TELEMETRY_OPTOUT=1, DOTNET_GENERATE_ASPNET_CERTIFICATE=false,
DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true, DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false,
DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1. No credentials, inherited tools or network.
Run from X. Capture full stdout/stderr and exits independently for each command.

JIT (fresh copies for Reflection and Generated; substitute P accordingly):

```sh
rtk proxy "$DOTNET" restore "$P/$P.csproj" --configfile NuGet.Config -p:Configuration=Release
rtk proxy "$DOTNET" build "$P/$P.csproj" -c Release --no-restore
rtk proxy "$DOTNET" "artifacts/$P/bin/Release/net10.0/$P.dll"
```

Finite generated deployment (fresh copy per mode, P=Generated):

```sh
# Full trim: MODE=trim, PROP=PublishTrimmed
# NativeAOT: MODE=aot, PROP=PublishAot
rtk proxy "$DOTNET" restore Generated/Generated.csproj --configfile NuGet.Config -r linux-x64 -p:Configuration=Release -p:SelfContained=true -p:$PROP=true -p:TrimMode=full
rtk proxy "$DOTNET" publish Generated/Generated.csproj -c Release -r linux-x64 --self-contained true --no-restore -p:$PROP=true -p:TrimMode=full -o "$X/publish-$MODE"
rtk proxy "$X/publish-$MODE/Generated"
```

Keep restore and publish properties identical. Never reuse a completed/failed
copy or overwrite evidence. Actual deployment warnings must be retained, not
predicted or suppressed. Confirm assets select exact preview versions, Core
runtime asset and generator analyzer asset; retain genuine emitted contexts,
all source, PE/PDB, runtimeconfig/deps, support package/tool hashes and raw receipts.
Both contexts run in each Generated execution; no reflection rescue exists.

## Forecast oracle, not observed output

Nine case names are authored in WireChecks.Run: string, utf8, borrowed-success,
optional-empty, optional-nil, borrowed-read-failure, borrowed-write-failure,
dtd-default, depth. Each successful case emits exactly
`PREVIEW113:{profile}:{case}:PASS`. Reflection forecasts nine markers for
`reflection-jit`; Generated forecasts eighteen for `generated-default` and
`generated-metadata`. Each fulltrim/AOT execution forecasts the same eighteen,
not extra serializer behaviors. Exceptions produce a nonzero process exit;
there is no success footer to disguise partial completion.

The independently authored literal is read before any serialized output is read.
Output is checked using expanded XML names and literal values, not prefixes,
indentation or declaration spelling. Sequence and explicit member order are
checked; dictionary enumeration order is not promised. Missing optional text
retains `seed`, empty text becomes empty, xsi:nil becomes null. Write-fault and
malformed-input tests require borrowed streams to remain open; partial output,
input consumption and user effects are not rolled back. DTD defaults prohibit
DTD processing; MaxDepth=2 rejects the admitted deeper literal. This is not an
external-I/O instrument or exhaustive reader security suite.

Reflection is JIT-only. Generated fulltrim/AOT is a finite future
publish-and-execute witness for these public-settable models, not general AOT
safety. No async/segmented input, polymorphism/reference preservation,
XmlSerializer compatibility, lossless XML, replacement backend, complete XML
conformance or performance claim. Local unsigned preview only; licensing and
public publication remain separate holds.
