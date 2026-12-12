#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
base=$(cd "${1:?Clean base}" && pwd)
candidate=$(cd "${2:?Clean candidate}" && pwd)
mkdir "${3:?New output path}"
out=$(cd "$3" && pwd)
cpus=${4:-2-5}
export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0 DOTNET_TieredPGO=1 DOTNET_TieredCompilation=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
(cd "$here";sha256sum --quiet -c probe.sha256;sha256sum --quiet -c diagnostic.sha256)
cp -R "$here/Trace" "$out/"
cd "$out"
dotnet build Trace -c Release >trace-build.log || { tail -15 trace-build.log;exit 1; }
dotnet --version >versions.txt
dotnet-trace --version >>versions.txt
echo "$cpus" >>versions.txt
for phase in base candidate; do
    source=$base
    if [[ "$phase" == candidate ]];then source=$candidate;fi
    test -z "$(git -C "$source" status --porcelain)"
    mkdir "$out/$phase"
    cd "$out/$phase"
    git -C "$source" rev-parse HEAD HEAD^{tree} >identity.txt
    cp -R "$here"/{Diagnostic,Probe} .
    dotnet build Diagnostic --artifacts-path "$PWD/build" -p:Source="$source" -m:3 -c Release >build.log || { tail -15 build.log;exit 1; }
    binaries=(build/bin/Diagnostic/*/Diagnostic.dll)
    test "${#binaries[@]}" == 1
    bin=$(dirname "${binaries[0]}")
    for project in WebProbe System.Text.Xml System.Text.Xml.AspNetCore;do
        cmp "$bin/$project.dll" "build/bin/$project/release_net11.0/$project.dll"
    done
    sha256sum "$bin"/{Diagnostic,WebProbe,System.Text.Xml,System.Text.Xml.AspNetCore}.dll >assemblies.sha256
    for transport in formatter kestrel;do
        for mode in reflection generated;do
            tag="$transport-$mode"
            taskset -c "$cpus" timeout 180 dotnet "$bin/Diagnostic.dll" "$mode" "$transport" >"$tag.log"
            taskset -c "$cpus" timeout 180 dotnet-trace collect --profile gc-verbose \
                --providers System.Buffers.ArrayPoolEventSource:0xFFFFFFFF:4,XmlMvcIntervals:0xFFFFFFFF:4 \
                --output "$tag.nettrace" --show-child-io -- dotnet "$bin/Diagnostic.dll" "$mode" "$transport" >"$tag.collect" 2>&1
            grep -E '^(sample,|Diagnostic |WebProbe |System.Text.Xml(\.AspNetCore)? )' "$tag.collect" >"$tag.traced"
            dotnet "$out/Trace/bin/Release/net11.0/Trace.dll" "$tag.nettrace" >"$tag.tsv" 2>"$tag.counts" || { tail -8 "$tag.counts";exit 1; }
            sha256sum "$tag.nettrace" >>captures.sha256
            sha256sum "$tag".{log,traced,tsv,counts} >>samples.sha256
        done
    done
    sha256sum identity.txt assemblies.sha256 captures.sha256 >>samples.sha256
    sha256sum --quiet -c assemblies.sha256
    diff -u identity.txt <(git -C "$source" rev-parse HEAD HEAD^{tree})
    test -z "$(git -C "$source" status --porcelain)"
done
