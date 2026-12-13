#!/usr/bin/env bash
set -euo pipefail
source_dir=$(cd "$(dirname "$0")" && pwd)
mkdir "${1:?Supply a new output directory}"
out=$(cd "$1" && pwd)
cpu=${2:-2}
mkdir "$out/feed" "$out/probe"
cp "$source_dir/"*.{cs,csproj} "$out/probe/"
cd "$source_dir/../../../.."
export DOTNET_PROCESSOR_COUNT=1 DOTNET_gcServer=0
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
for lib in System.Text.Xml System.Text.Xml.Compression; do
    dotnet pack "src/$lib/$lib.csproj" -c Release -m:3 --artifacts-path "$out/build" -p:Version=0.1.0-featuretest -o "$out/feed"
done
dotnet build "$out/probe/FrameCost.csproj" -c Release -p:RestoreSources="$out/feed%3B$HOME/.nuget/packages" -p:RestorePackagesPath="$out/cache"
for lib in System.Text.Xml System.Text.Xml.Compression; do
    unzip -p "$out/feed/$lib.0.1.0-featuretest.nupkg" "lib/net11.0/$lib.dll" |
        cmp - "$out/probe/bin/Release/net11.0/$lib.dll"
done
strings "$out/probe/bin/Release/net11.0/System.Text.Xml.Compression.dll" > "$out/types"
for method in ReadAsync TransferAsync; do grep -q "<$method>d__" "$out/types"; done
taskset -c "$cpu" dotnet "$out/probe/bin/Release/net11.0/FrameCost.dll" "$out/frames" > "$out/results.csv"
cd "$out/frames"
for profile in standard trained dcz; do
    options=()
    if [[ $profile != standard ]]; then options=(-D "$profile.dict"); fi
    zstd -dc "${options[@]}" "$profile.zst" | cmp - expected.xml
done
sha256sum * > "$out/frames.sha256"
awk -F, 'NR > 1 && ($6 != 0 || NF != 9) {exit 1} END {if (NR != 25) exit 1}' "$out/results.csv"
