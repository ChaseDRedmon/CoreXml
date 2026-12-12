#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
source=$(cd "${1:?Clean source checkout}" && pwd)
mkdir "${2:?New external evidence directory}"
out=$(cd "$2" && pwd)
cpus=${3:-2-5}
fixture=$(cd "${4:?Clean fixture checkout}" && pwd)
phase=${5:?base or candidate}
test -z "$(git -C "$fixture" status --porcelain)"

export DOTNET_gcServer=0 DOTNET_PROCESSOR_COUNT=4 DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
test -z "$(git -C "$source" status --porcelain)"
(cd "$here" && sha256sum --check --quiet probe.sha256)
cp -R "$here/Probe" "$out/"
cd "$out"
git -C "$source" rev-parse HEAD HEAD^{tree} >identity.txt
dotnet --version >>identity.txt
echo "$cpus" >>identity.txt
git -C "$fixture" rev-parse HEAD >>identity.txt
echo "$phase" >>identity.txt
(cd "$fixture";sha256sum tests/System.Text.Xml.CoreWCF.Tests/SoapInputHost.cs) >fixture.sha256
dotnet build Probe -c Release --artifacts-path "$out/build" -p:Source="$source" -p:Fixture="$fixture" -m:3 > build.log || { tail -20 build.log; exit 1; }
for n in 10 11; do
    path=build/bin/WebProbe/release_net$n.0
    for project in System.Text.Xml System.Text.Xml.CoreWCF;do
        cmp "$path/$project.dll" "build/bin/$project/release_net$n.0/$project.dll"
    done
    sha256sum "$path"/{WebProbe,System.Text.Xml,System.Text.Xml.CoreWCF,CoreWCF.Primitives}.dll >>assemblies.sha256
    taskset -c "$cpus" timeout 1200 dotnet "$path/WebProbe.dll" "$phase" "net$n.jsonl" >net$n.csv 2>net$n.log || { tail -15 "net$n.log"; exit 1; }
    wc -l "net$n.csv"
done
sha256sum --check --quiet assemblies.sha256
sha256sum identity.txt assemblies.sha256 fixture.sha256 net{10,11}.{csv,log,jsonl} >samples.sha256
test -z "$(git -C "$source" status --porcelain)"
diff -u <(head -2 identity.txt) <(git -C "$source" rev-parse HEAD HEAD^{tree})
(cd "$fixture";sha256sum --quiet -c "$out/fixture.sha256")
