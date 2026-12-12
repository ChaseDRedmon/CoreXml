#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
input=$(cd "${1:?Input from pair.sh}" && pwd)
mkdir "${2:?New external output path}"
out=$(cd "$2" && pwd)
cpu=${3:-2}
export DOTNET_PROCESSOR_COUNT=1 DOTNET_gcServer=0 DOTNET_TieredPGO=1 DOTNET_TieredCompilation=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
(cd "$here" && sha256sum --check --quiet probe.sha256 && sha256sum --check --quiet trace.sha256)
cp -R "$here/Trace" "$out/"
cd "$out"
dotnet build Trace -c Release > trace-build.log
for phase in base candidate; do
    source="$input/$phase"
    (cd "$source" && sha256sum --check --quiet samples.sha256 && sha256sum --check --quiet assemblies.sha256)
    mkdir "$out/$phase"
    cd "$out/$phase"
    cp "$source/"{identity.txt,samples.sha256,assemblies.sha256} .
    read -r kind original_cpu < <(tail -1 identity.txt)
    test "$original_cpu" = "$cpu"
    # One distinct process per selected row, exactly the same DLL and arguments.
    while IFS=, read -r runtime operation mode size charset sample; do
        [[ $sample == 0 ]] || continue
        case "$kind" in
            read)
                [[ $size == 1048576 && ( $operation == read-chunked || $operation == bounded-chunked ||
                    $operation == enumerate-chunked || $operation == decoder ) ]] || continue
                [[ $mode != reflection ]] || continue ;;
            write)
                [[ $size == 500 || ( $size == 1048576 && $charset == iso-8859-1 ) ]] || continue ;;
            *) exit 2 ;;
        esac
        tag="$runtime-$operation-$mode-$size-$charset"
        bin="$source/build/bin/EncodingProbe/release_net${runtime%%.*}.0/EncodingProbe.dll"
        echo "$phase $tag" >> "$out/commands"
        taskset -c "$cpu" timeout 240 dotnet-trace collect --profile gc-verbose --output "$tag.nettrace" \
            --show-child-io -- dotnet "$bin" "$operation" "$charset" "$mode" "$size" > "$tag.log" 2>&1
        test "$(grep -Fc "$runtime,$operation,$mode,$size,$charset," "$tag.log")" -eq 5
        dotnet "$out/Trace/bin/Release/net11.0/Trace.dll" "$tag.nettrace" > "$tag.ndjson" 2> "$tag.counts"
        sha256sum "$tag.nettrace" "$tag.ndjson" "$tag.counts" "$tag.log" >> trace-hashes
    done < <(cut -d, -f1-5,7 "$source/runs.csv")
    sha256sum --check --quiet trace-hashes
    (cd "$source" && sha256sum --check --quiet assemblies.sha256)
done
