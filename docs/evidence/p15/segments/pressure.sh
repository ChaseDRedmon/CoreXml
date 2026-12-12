#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
base=$(cd "${1:?Clean base}" && pwd)
candidate=$(cd "${2:?Clean candidate}" && pwd)
mkdir "${3:?New output directory}"
out=$(cd "$3" && pwd)
cpu=${4:-2}
export DOTNET_gcServer=0 DOTNET_TieredPGO=1 DOTNET_TieredCompilation=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
(cd "$here";sha256sum --quiet -c pressure.sha256)
dotnet --version >"$out/version.txt"
echo "$cpu" >>"$out/version.txt"
probe=docs/evidence/p15/mvc
for phase in base candidate;do
    source=$base
    if [[ $phase == candidate ]];then source=$candidate;fi
    mkdir "$out/$phase"
    cd "$out/$phase"
    test -z "$(git -C "$source" status --porcelain)"
    git -C "$source" rev-parse HEAD HEAD^{tree} >identity.txt
    (cd "$source/$probe";sha256sum --quiet -c probe.sha256)
    cp -R "$source/$probe/Probe" "$here/Control" .
    sha256sum Probe/* >inputs.sha256
    dotnet build Control -c Release --artifacts-path "$PWD/build" -p:Source="$source" -m:3 >build.log || { tail -16 build.log;exit 1; }
    for n in 10 11;do
        path=build/bin/Control/release_net$n.0
        for project in WebProbe System.Text.Xml System.Text.Xml.AspNetCore;do
            cmp "$path/$project.dll" "build/bin/$project/release_net$n.0/$project.dll"
        done
        sha256sum "$path"/{Control,WebProbe,System.Text.Xml,System.Text.Xml.AspNetCore}.dll >>assemblies.sha256
    done
done
cmp "$out/base/inputs.sha256" "$out/candidate/inputs.sha256"
export DOTNET_PROCESSOR_COUNT=1 DOTNET_GCHeapHardLimit=4000000
for n in 10 11;do
    for kind in plain escaped partial kestrel;do
        for mode in reflection generated;do
            for trial in 1 2 3 4;do
                order="base candidate"
                if ((trial % 2 == 0));then order="candidate base";fi
                for phase in $order;do
                    cd "$out/$phase"
                    key="$n-$kind-$mode-$trial"
                    echo "$phase $key" >>"$out/order.txt"
                    taskset -c "$cpu" timeout 180 dotnet "build/bin/Control/release_net$n.0/Control.dll" "$mode" "$kind" \
                        >"$key.csv" 2>"$key.log" || { tail -8 "$key.log";exit 1; }
                done
            done
        done
    done
done
for phase in base candidate;do
    cd "$out/$phase"
    source=$base
    if [[ $phase == candidate ]];then source=$candidate;fi
    test -z "$(git -C "$source" status --porcelain)"
    diff -u identity.txt <(git -C "$source" rev-parse HEAD HEAD^{tree})
    sha256sum --quiet -c assemblies.sha256
    sha256sum identity.txt inputs.sha256 assemblies.sha256 1*-*.{csv,log} >samples.sha256
done
cd "$out";sha256sum order.txt version.txt */samples.sha256 >roots.sha256
