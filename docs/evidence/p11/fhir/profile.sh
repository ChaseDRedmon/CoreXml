#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
app=$(cd "${1:?Pass an absolute or relative path to the measured net10.0 bin directory}" && pwd)
mkdir "${2:?Pass an unused external output directory}"
out=$(cd "$2" && pwd)
cpu=${3:-6}
cp -R "$here"/{Hot,Trace,Stream} "$out/"
cd "$out"
export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
for name in Trace Hot Stream; do
    dotnet build "$name" -c Release -p:AppDir="$app"
    if [[ $name != Trace ]]; then
        for asm in System.Text.Xml System.Text.Xml.Json System.Text.Xml.Healthcare.Contracts; do
            cmp "$app/$asm.dll" "$name/bin/Release/net10.0/$asm.dll"
        done
    fi
done
dll=Hot/bin/Release/net10.0/Hot.dll
for k in span stream; do
    taskset -c "$cpu" dotnet-trace collect --profile dotnet-common,dotnet-sampled-thread-time \
        --output "$out/$k.nettrace" --show-child-io -- dotnet "$dll" 500 "$k" 480 1048576
    dotnet-trace report "$out/$k.nettrace" topN -n 32 > "$k-cpu.txt"
    taskset -c "$cpu" dotnet-trace collect --profile gc-verbose --output "$out/gc-$k.nettrace" \
        --show-child-io -- dotnet "$dll" 500 "$k" 100 1048576
    dotnet Trace/bin/Release/net11.0/Trace.dll "$out/gc-$k.nettrace" > "$k.ndjson" 2> "$k.counts"
done
python3 -I -B "$here/profile.py" "$out" "$out/profile.json"
for limit in 65536 1048576; do
    for k in stream span; do
        taskset -c "$cpu" dotnet "$dll" 500 "$k" 120 "$limit" | tee -a controls.txt
    done
done
for count in 500 50; do
    for trial in 1 2 3; do
        sizes=(4096 8192 16384 32768 65536)
        for j in 0 1 2 3 4; do
            size=${sizes[$(((2*trial+j)%5))]}
            taskset -c "$cpu" dotnet Stream/bin/Release/net10.0/Stream.dll "$count" "$size" 120 1048576 |
                sed "s/^/$trial /" | tee -a stream-options.txt
        done
    done
done
