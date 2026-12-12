#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
app=$(cd "${1:?Supply the measured net11.0 bin directory}" && pwd)
csv=$(realpath "${2:?Supply the verified CSV}")
mkdir "${3:?Supply a new evidence directory}"
out=$(cd "$3" && pwd)
cp -R "$here/Trace" "$here/FrameTrace" "$out/"
cd "$out"
export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
dotnet build Trace -c Release
dotnet build FrameTrace -c Release
dotnet FrameTrace/bin/Release/net11.0/FrameTrace.dll "$app" 50000 "$out" > prepare.log
IFS=, read -r n hash <prepare.log
for mode in identity live frames; do
    row=$(awk -F, -v mode="$mode" '$3==1 && $4==50000 && $5==mode {print $6,$26,$7,$27}' "$csv")
    read -r size expected wire digest <<< "$row"
    test "$size,$expected" = "$n,$hash"
    taskset -c "${4:-6-9}" timeout 140 dotnet-trace collect --profile gc-verbose \
        --output "$mode.nettrace" --show-child-io -- \
        dotnet "$app/System.Text.Xml.IntegrationBenchmarks.dll" --zstd-child "$out/bundle-50000.bin" \
        50000 "$size" "$expected" "$mode" "$wire" "$digest" > "$mode.log"
    grep ZSTD_RESULT "$mode.log"
    dotnet Trace/bin/Release/net11.0/Trace.dll "$mode.nettrace" > "$mode.ndjson" 2> "$mode.counts"
done
python3 -I -B "$here/report.py" --stacks "$out"
