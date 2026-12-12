#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
source_dir=$(cd "${1:?Completed segments/pressure.sh run}" && pwd)
mkdir "${2:?New output directory}"
out=$(cd "$2" && pwd)
cpu=${3:-2}
(cd "$here";sha256sum --check --quiet diagnostics.sha256)
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
ulimit -c 0
cd "$out"
cp -R "$here/Reader" .
dotnet --version >versions
dotnet-trace --version >>versions
dotnet build Reader -c Release >build.log || { tail -12 build.log;exit 1; }
for stage in base candidate;do
    (cd "$source_dir/$stage";sha256sum --check --quiet assemblies.sha256 inputs.sha256)
    cp "$source_dir/$stage/identity.txt" "$stage.txt"
    cp "$source_dir/$stage/assemblies.sha256" "$stage.sha256"
done
cmp "$source_dir/base/inputs.sha256" "$source_dir/candidate/inputs.sha256"
for n in 10 11;do
    for mode in reflection generated;do
        for trial in 1 2;do
            seq="base candidate"
            if [[ $trial = 2 ]];then seq="candidate base";fi
            for stage in $seq;do
                key="$n-$mode-$trial-$stage"
                echo "$key" |tee -a order.txt
                file="$source_dir/$stage/build/bin/Control/release_net$n.0/Control.dll"
                timeout 240 dotnet-trace collect --profile gc-verbose --show-child-io --output "$key.nettrace" -- \
                    env DOTNET_gcServer=0 DOTNET_PROCESSOR_COUNT=1 DOTNET_GCHeapHardLimit=4000000 \
                    taskset -c "$cpu" dotnet "$file" "$mode" kestrel >"$key.log" 2>&1 || { tail -12 "$key.log";exit 1; }
                test "$(grep -c "^$n\..*,$mode,kestrel," "$key.log")" -eq 6
                dotnet Reader/bin/Release/net11.0/Reader.dll "$key.nettrace" >"$key.json"
                (cd "$source_dir/$stage";sha256sum --check --quiet assemblies.sha256)
            done
        done
    done
done
sha256sum *.nettrace *.log *.json >receipts.sha256
