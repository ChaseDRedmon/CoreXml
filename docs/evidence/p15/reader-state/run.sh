#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
probe=$(cd "${1:?Encoding evidence folder}" && pwd)
source=$(cd "${2:?Clean checkout under test}" && pwd)
mkdir "${3:?New output folder}"
out=$(cd "$3" && pwd)
cpu=${4:-2}
test -z "$(git -C "$source" status --porcelain)"
(cd "$here";sha256sum -c --quiet source.sha256)
(cd "$probe";sha256sum -c --quiet probe.sha256)
cd "$out"
git -C "$source" rev-parse HEAD HEAD^{tree} >identity
dotnet --version >>identity
dotnet-trace --version >>identity
echo "$cpu" >>identity
ulimit -c 0
cp -a "$here/Events" "$probe/Probe" .
patch --batch --fuzz=0 -p0 < "$here/intervals.patch"
sha256sum Probe/* Events/* >inputs.sha256
dotnet build Events -c Release >events.log || { tail -12 events.log;exit 1; }
dotnet build Probe -m:3 -c Release --artifacts-path "$out/build" -p:Source="$source" >build.log || { tail -16 build.log;exit 1; }
for n in 10 11;do
    path=build/bin/EncodingProbe/release_net$n.0
    for project in System.Text.Xml System.Net.Http.Xml;do
        cmp "$path/$project.dll" "build/bin/$project/release_net$n.0/$project.dll"
    done
    project=System.Text.Xml.Healthcare.Contracts
    mapfile -t outputs < <(find "build/bin/$project" -name "$project.dll")
    test "${#outputs[@]}" -eq 1
    cmp "$path/$project.dll" "${outputs[0]}"
    sha256sum "$path"/*.dll >>assemblies.sha256
done
export DOTNET_PROCESSOR_COUNT=1 DOTNET_gcServer=0 DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
for phase in time trace;do
    for n in 10 11;do
        file=build/bin/EncodingProbe/release_net$n.0/EncodingProbe.dll
        for mode in reflection generated;do
            for charset in utf-8 iso-8859-1 windows-1252 us-ascii utf-16le utf-16be utf-16;do
                if [[ $phase = trace && $charset != utf-8 && $charset != iso-8859-1 && $charset != utf-16le ]];then continue;fi
                key=$phase-$n-$mode-$charset
                echo "$key" | tee -a order
                run=(taskset -c "$cpu" dotnet "$file" read-chunked "$charset" "$mode" 4096)
                if [[ $phase = time ]];then
                    timeout 180 "${run[@]}" >"$key.log" 2>&1 || { tail -12 "$key.log";exit 1; }
                else
                    timeout 180 dotnet-trace collect --profile gc-verbose --show-child-io --output "$key.nettrace" -- "${run[@]}" \
                        >"$key.log" 2>&1 || { tail -12 "$key.log";exit 1; }
                    dotnet Events/bin/Release/net11.0/Events.dll "$key.nettrace" >"$key.json"
                fi
                test "$(grep -c "^$n\..*,read-chunked,$mode,4096,$charset," "$key.log")" = 5
                sha256sum --check --quiet assemblies.sha256
            done
        done
    done
done
sha256sum --check --quiet inputs.sha256
test -z "$(git -C "$source" status --porcelain)"
git -C "$source" rev-parse HEAD HEAD^{tree} |cmp - <(head -2 identity)
sha256sum identity order inputs.sha256 assemblies.sha256 time-*.log trace-*.log *.json *.nettrace >receipts.sha256
