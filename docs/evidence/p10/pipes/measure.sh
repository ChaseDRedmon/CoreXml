#!/usr/bin/env bash
# Run at the repository root with Linux taskset and an unused output path outside the repository.
set -euo pipefail
out=$(realpath -m "$1")
cpu=$2
here=$(dirname "$(realpath "$0")")
mkdir "$out"
mkdir "$out"/{feed,app,alternate}
version=0.1.0-featuretest
lib=System.Text.Xml.Compression
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1
export DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
for p in System.Text.Xml "$lib" System.Text.Xml.SourceGeneration; do
    dotnet pack "src/$p/$p.csproj" -c Release --artifacts-path "$out/build-default" -p:Version="$version" -o "$out/feed"
done
cp "$here"/PipeMemory/*.{cs,csproj} "$out/app/"
dotnet build "$out/app/PipeMemory.csproj" -c Release --source "$out/feed" --source https://api.nuget.org/v3/index.json \
    -p:RestorePackagesPath="$out/cache" -o "$out/compiler"
dotnet pack "src/$lib/$lib.csproj" -c Release --artifacts-path "$out/build-runtime" -p:Version="$version" -p:UseRuntimeAsync=true -o "$out/alternate"
cp -R "$out/compiler" "$out/runtime"
unzip -p "$out/alternate/"*.nupkg "lib/net11.0/$lib.dll" > "$out/runtime/$lib.dll"
cd "$out"
for assembly in compiler/*.dll; do
    if [[ "${assembly##*/}" != "$lib.dll" ]]; then cmp "$assembly" "runtime/${assembly##*/}"; fi
done
if cmp -s "compiler/$lib.dll" "runtime/$lib.dll"; then echo "Both variants are identical" >&2; exit 1; fi
# A changed build root can itself affect a DLL hash. Check the expected lowering too.
for variant in compiler runtime; do strings "$variant/$lib.dll" > "$variant.types"; done
for method in ReadAsync TransferAsync; do
    grep -q "<$method>d__" compiler.types
    if grep -q "<$method>d__" runtime.types; then echo "Unexpected $method state machine" >&2; exit 1; fi
done
sha256sum compiler/*.dll runtime/*.dll > assemblies.sha256
export DOTNET_GCHeapHardLimit=8000000 DOTNET_PROCESSOR_COUNT=1 DOTNET_gcServer=0
printf '%s\n' 'trial,variant,mode,runtime,path,mib,ops,xml_bytes,largest_read,wire_peak_rentals,wire_live_rentals,peak_rss_bytes,allocated_B_op,gen0,gen1,gen2,ms_op' > pairs.csv
for trial in {1..6}; do
    order=(compiler runtime)
    if ((trial % 2 == 0)); then order=(runtime compiler); fi
    for spec in stream:2:8 stream:8:8 stream:64:4 graph:2:8 graph:8:8; do
        IFS=: read -r mode size ops <<< "$spec"
        for variant in "${order[@]}"; do
            timeout 130 taskset -c "$cpu" dotnet "$variant/PipeMemory.dll" "$mode" "$size" "$ops" |
                awk -F, -v t="$trial" -v v="$variant" 'NF!=15 || $9!=0 {exit 1} {print t "," v "," $0}' >> pairs.csv
        done
    done
done
test "$(wc -l < pairs.csv)" -eq 61
sha256sum --check --quiet assemblies.sha256
