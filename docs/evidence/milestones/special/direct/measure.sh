#!/usr/bin/env bash
# Run in a new directory with the archived probes. Keep the checkout untouched.
set -euo pipefail
export LC_ALL=C.UTF-8 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0
export DOTNET_ReadyToRun=1 DOTNET_TieredCompilation=1
# The reference graph is historical. The independent restore audit uses live data.
export NuGetAudit=false
here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "${1:?Repository with the combined history}" && pwd)
product=${2:?Combined commit}
post=df6ece1cd9d5a7ffae69a9cf0503b0abcdfe8cdf
mkdir "${3:?Fresh directory}"
out=$(cd "$3" && pwd)
(cd "$here" && sha256sum --check --quiet inputs.sha256)
cd "$out"
test "$(dotnet --version)" = 11.0.101
test "$(cat /sys/devices/system/cpu/cpu2/cpufreq/scaling_governor)" = performance
test "$(git -C "$repo" rev-parse "$product^{commit}")" = "$product"
test "$(git -C "$repo" rev-parse "$post^{tree}")" = 93d1f06bb8628384b75532f3dae9df3101fbf0a0
git -C "$repo" merge-base --is-ancestor "$post" "$product"
mkdir logs
cp -R "$here"/{probe,text,mvc,soap,measure.sh} .
cp "$here/inputs.sha256" logs/
sha256sum --check --quiet logs/inputs.sha256
# Check the product copies that each driver will use.
library=System.Text.Xml
driver=$library.CoreWCF.Tests
for stage in post combined; do
    head=$product
    if [[ "$stage" == post ]]; then head=$post; fi
    git -C "$repo" rev-parse "$head" "$head^{tree}" >"logs/$stage.identity"
    mkdir "$stage"
    git -C "$repo" archive "$head" src Directory.Build.props Directory.Build.targets .editorconfig global.json |
        tar -xf - -C "$stage"
    core="$out/$stage-direct"
    dotnet build probe/Probe.csproj -c Release -p:Tree="$out/$stage" --artifacts-path "$core" -m:3 >"$stage-direct.log"
    dotnet build text/Probe.csproj -c Release -p:Cores="$core" --artifacts-path "$out/$stage-text" -m:3 >"$stage-text.log"
    dotnet build mvc/Loopback.csproj -c Release -p:Components="$core/bin/Probe" --artifacts-path "$out/$stage-mvc" -m:3 >"$stage-mvc.log"
    for n in 10 11; do
        target=release_net$n.0
        direct=$stage-direct/bin/Probe/$target
        text=$stage-text/bin/Probe/$target
        loop=$stage-mvc/bin/Loopback/$target
        for module in "$library" "$library.CoreWCF" "$library.AspNetCore"; do
            cmp "$core/bin/$module/$target/$module.dll" "$direct/$module.dll"
        done
        cmp "$direct/$library.dll" "$text/$library.dll"
        cmp "$direct/$library.dll" "$loop/$library.dll"
        cmp "$direct/$library.AspNetCore.dll" "$loop/$library.AspNetCore.dll"
        sha256sum "$direct/"*.dll "$text/"*.dll "$loop/"*.dll >>logs/assemblies.sha256
    done
done
# PartInfo is internal. The new optional parameters change its IL signature.
# Compile the identical caller separately against each set of implementation assemblies.
for stage in post combined; do
    cp -R soap "$stage-body"
    dotnet build "$stage-body/Soap.csproj" -c Release -p:Probe="$out/$stage-direct/bin/Probe/release_net11.0" >"$stage-body.log"
    cp -R "$stage-direct/bin/Probe/release_net11.0" "$stage-soap"
    cp "$stage-body/bin/Release/net11.0/$driver.dll" "$stage-soap/"
    cmp "$stage-soap/$driver.dll" "$stage-body/bin/Release/net11.0/$driver.dll"
    sha256sum "$stage-soap/"*.dll >>logs/assemblies.sha256
done
sha256sum --check --quiet logs/assemblies.sha256
export DOTNET_TieredCompilation=0 DOTNET_PROCESSOR_COUNT=6
for n in 10 11; do
    target=release_net$n.0
    for job in post-a combined-a combined-b post-b; do
        stage=${job%-*}
        echo "$job-$n" >>logs/order
        taskset -c 2 dotnet "$stage-direct/bin/Probe/$target/$driver.dll" >"logs/direct-$job-$n.log"
        taskset -c 3 dotnet "$stage-text/bin/Probe/$target/$library.Tests.dll" --screen >"text-$job-$n.log"
        # Keep the binary hash and version on the Core line. Omit the local path.
        sed -E 's#^Core .*System.Text.Xml.dll #Core System.Text.Xml.dll #' "text-$job-$n.log" >"logs/text-$job-$n.log"
        taskset -c 0,1,3,5 dotnet "$stage-mvc/bin/Loopback/$target/Loopback.dll" >"logs/mvc-$job-$n.log"
    done
done
export DOTNET_TieredCompilation=1 DOTNET_PROCESSOR_COUNT=1 DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=8000000
for job in post-a combined-a combined-b post-b; do
    stage=${job%-*}
    echo "soap-$job" >>logs/order
    taskset -c 10 dotnet "$stage-soap/$driver.dll" >"logs/soap-$job.log"
done
sha256sum --check --quiet logs/assemblies.sha256
(cd logs; sha256sum *.log *.identity *.sha256 order >receipts)
python3 -I -B "$here/verify.py" "$out/logs" "$out/tables"
