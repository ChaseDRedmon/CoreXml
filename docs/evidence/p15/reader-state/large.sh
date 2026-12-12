#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
probe=$(cd "${1:?Encoding evidence folder}" && pwd)
base=$(cd "${2:?Clean pooled baseline}" && pwd)
candidate=$(cd "${3:?Clean streaming candidate}" && pwd)
mkdir "${4:?New output folder}"
out=$(cd "$4" && pwd)
cpu=${5:-2}
(cd "$here";sha256sum -c --quiet large.sha256)
(cd "$probe";sha256sum -c --quiet probe.sha256)
cd "$out"
dotnet --version >host
echo "$cpu" >>host
cp -a "$probe/Probe" .
sed 's/iterations = 8192/iterations = 128/' "$here/intervals.patch" |patch --batch --fuzz=0 -p0
grep -q 'const int iterations = 128;' Probe/Program.cs
sha256sum Probe/* >inputs.sha256
for name in base candidate; do
    source=${!name}
    test -z "$(git -C "$source" status --porcelain)"
    git -C "$source" rev-parse HEAD HEAD^{tree} >"$name.identity"
    dotnet build Probe -m:3 -c Release --artifacts-path "$out/$name" -p:Source="$source" >"$name.build" || { tail -16 "$name.build";exit 1; }
    for n in 10 11;do
        path="$name/bin/EncodingProbe/release_net$n.0"
        for project in System.Text.Xml System.Net.Http.Xml;do
            cmp "$path/$project.dll" "$name/bin/$project/release_net$n.0/$project.dll"
        done
        sha256sum "$path"/*.dll >>assemblies.sha256
    done
done
export DOTNET_PROCESSOR_COUNT=1 DOTNET_gcServer=0 DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
for n in 10 11;do
    for mode in generated reflection;do
        for charset in windows-1252 us-ascii; do
            for operation in read-known read-chunked; do
                for trial in 1 2 3 4;do
                    pair="base candidate"
                    if ((trial % 2 == 0)); then pair="candidate base"; fi
                    for name in $pair; do
                        file="$name/bin/EncodingProbe/release_net$n.0/EncodingProbe.dll"
                        id="$name-$n-$mode-$charset-$operation-$trial"
                        echo "$id" >>order
                        taskset -c "$cpu" timeout 90 dotnet "$file" "$operation" "$charset" "$mode" 1048576 >"$id.log" 2>&1
                        test "$(wc -l <"$id.log")" -eq 10
                    done
                done
            done
        done
    done
done
for name in base candidate; do
    source=${!name}
    test -z "$(git -C "$source" status --porcelain)"
    git -C "$source" rev-parse HEAD HEAD^{tree} |cmp - "$name.identity"
done
sha256sum --quiet -c inputs.sha256
sha256sum --quiet -c assemblies.sha256
sha256sum host order inputs.sha256 assemblies.sha256 *.identity *.log >large-receipts.sha256
python3 -I -B "$here/large.py" "$out" >results.csv
