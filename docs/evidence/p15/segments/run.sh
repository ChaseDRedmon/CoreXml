#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
source=$(cd "${1:?Clean source checkout}" && pwd)
mkdir "${2:?New external evidence directory}"
out=$(cd "$2" && pwd)
cpus=${3:-2-5}
phase=${4:?base or candidate}
[[ $phase == base || $phase == candidate ]]
export DOTNET_gcServer=0 DOTNET_PROCESSOR_COUNT=4 DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
test -z "$(git -C "$source" status --porcelain)"
(cd "$here" && sha256sum --check --quiet probe.sha256)
cp -R "$here/Probe" "$out/"
cd "$out"
git -C "$source" rev-parse HEAD HEAD^{tree} >identity.txt
dotnet --version >>identity.txt
echo "$cpus $phase" >>identity.txt
dotnet build Probe -c Release --artifacts-path "$out/build" -p:Source="$source" -m:3 > build.log || { tail -20 build.log; exit 1; }
for n in 10 11; do
    path=build/bin/Segmented/release_net$n.0
    for project in System.Text.Xml;do
        cmp "$path/$project.dll" "build/bin/$project/release_net$n.0/$project.dll"
    done
    sha256sum "$path"/{Segmented,System.Text.Xml}.dll >>assemblies.sha256
    for mode in timing rentals;do
        taskset -c "$cpus" timeout 1200 dotnet "$path/Segmented.dll" "$mode" >"net$n-$mode.csv" 2>"net$n-$mode.log" || { tail -15 "net$n-$mode.log"; exit 1; }
        wc -l "net$n-$mode.csv"
    done
done
sha256sum --check --quiet assemblies.sha256
sha256sum identity.txt assemblies.sha256 net{10,11}-{timing,rentals}.{csv,log} >samples.sha256
test -z "$(git -C "$source" status --porcelain)"
diff -u <(head -2 identity.txt) <(git -C "$source" rev-parse HEAD HEAD^{tree})
