#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
bins=$(cd "${1:?Staged reflection writer bins}" && pwd)
mkdir "${2:?New output directory}"
out=$(cd "$2" && pwd)
(cd "$here";sha256sum --check --quiet warm.sha256)
test -s "$bins/complete"
cd "$out"
ulimit -c 0
cp -a "$here/Host" .
dotnet build Host -c Release -m:3 >build.log || { tail -14 build.log; exit 1; }
export DOTNET_gcServer=0 DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
for n in 10 11;do
  tfm=net$n.0
  for stage in binding after;do
    folder=$stage-$n
    cp -a "$bins/$stage/$tfm" "$folder"
    cp "$bins/$stage/$tfm.sha256" "$folder.sha256"
    test ! -e "$folder/Host.dll"
    cp "Host/bin/Release/$tfm/Host.dll" "$folder/"
    sha256sum "$folder/Host.dll" "$folder.sha256" >>build.sha256
    (cd "$folder";sha256sum --check --quiet "../$folder.sha256")
  done
  for trial in 1 2 3 4 5 6;do
    stages='binding after'
    if ((trial % 2 == 0));then stages='after binding';fi
    for stage in $stages;do
      folder=$stage-$n
      key=$n-$trial-$stage
      echo "$key" | tee -a order
      (
        cd "$folder"
        exe=System.Text.Xml.IntegrationBenchmarks
        timeout 240 dotnet exec --runtimeconfig "$exe.runtimeconfig.json" --depsfile "$exe.deps.json" Host.dll "../$folder.sha256" \
            >"../$key.json" 2>"../$key.err" || { tail -8 "../$key.err";exit 1; }
        test ! -s "../$key.err"
        sha256sum --check --quiet "../$folder.sha256"
      )
      sha256sum --check --quiet build.sha256
    done
  done
done
sha256sum order *.json build.sha256 >samples.sha256
