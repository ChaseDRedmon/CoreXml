#!/usr/bin/env bash
# Run on Linux from the checkout containing the reviewed tests.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
source=$(cd "${1:?Supply source checkout}" && pwd)
mkdir "${2:?Supply a fresh external output folder}"
out=$(cd "$2" && pwd)
cpu=${3:-4-7}
export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0 DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
(cd "$here" && sha256sum --check --quiet probe.sha256)
cd "$source"
test -z "$(git status --porcelain)"
git rev-parse HEAD HEAD^{tree} > "$out/identity.txt"
dotnet --version >> "$out/identity.txt"
echo "$cpu" >> "$out/identity.txt"
cp -R "$here/Pipeline" "$out/"
# The test class uses adapter internals. Retain only its public message, service and operation declarations.
tests=tests/System.Text.Xml.CoreWCF.Tests
grep -qx 'public sealed class TefcaSoap12Tests' "$tests/TefcaSoap12Tests.cs"
sed '/^public sealed class TefcaSoap12Tests$/,$d; /^using Xunit;/d' "$tests/TefcaSoap12Tests.cs" > "$out/Pipeline/Contracts.cs"
sha256sum "$tests"/{TefcaSoap12Tests,XdsWire,XdsGateway}.cs >"$out/sources.sha256"
dotnet build "$out/Pipeline/Pipeline.csproj" -c Release -m:3 -p:NuGetAudit=false -p:Source="$source" \
    --artifacts-path "$out/build" > "$out/build.log"
cd "$out"
for tfm in net10.0 net11.0; do
    path="build/bin/Pipeline/release_$tfm"
    for project in System.Text.Xml System.Text.Xml.CoreWCF; do
        cmp "$path/$project.dll" "build/bin/$project/release_$tfm/$project.dll"
    done
    project=System.Text.Xml.Healthcare.Contracts
    mapfile -t outputs < <(find "build/bin/$project" -name "$project.dll")
    test "${#outputs[@]}" -eq 1
    cmp "$path/$project.dll" "${outputs[0]}"
    sha256sum "$path"/*.dll >> assemblies.sha256
done
modes=(stock reflection generated)
for trial in 1 2 3; do
    for tfm in net10.0 net11.0; do
        for mode in "${modes[@]}"; do
            tag=$tfm-$mode-$trial
            echo "$tag" >>order.txt
            taskset -c "$cpu" timeout 240 dotnet "build/bin/Pipeline/release_$tfm/Pipeline.dll" "$mode" >"$tag.csv" 2>"$tag.log" ||
                { tail -20 "$tag.log"; exit 1; }
        done
    done
    modes=("${modes[1]}" "${modes[2]}" "${modes[0]}")
done
sha256sum --check --quiet assemblies.sha256
sha256sum *.csv net*.log order.txt identity.txt assemblies.sha256 sources.sha256 > samples.sha256
(cd "$source" && sha256sum --check --quiet "$out/sources.sha256")
test -z "$(git -C "$source" status --porcelain)"
