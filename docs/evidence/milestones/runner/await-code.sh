#!/usr/bin/env bash
# Compare optimized serializer listings without adding diagnostics to the timed jobs.
set -euo pipefail
box=$(cd "${1:?Scratch directory containing the four await host checkouts}" && pwd)
series=$(cd "${2:?Directory created by await-series.sh}" && pwd)
(cd "$series" && sha256sum --quiet -c final.sha256)
mkdir "${3:?A fresh output directory}"
out=$(cd "$3" && pwd)
ulimit -c 0
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_TieredCompilation=0 DOTNET_ReadyToRun=1
# A broad '*' dump interleaved listings from different JIT workers.
# Match the three changed source methods observed in preflight and their compiler state machines.
methods='System.Text.Xml.XmlSerializer:WriteFlatRootAsync System.Text.Xml.XmlSerializer:ReadAsyncScalar System.Text.Xml.Utf8XmlStreamWriter:AwaitFlushAsync'
states='System.Text.Xml.XmlSerializer+<WriteFlatRootAsync>d__*:MoveNext System.Text.Xml.XmlSerializer+<ReadAsyncScalar>d__*:MoveNext System.Text.Xml.Utf8XmlStreamWriter+<AwaitFlushAsync>d__*:MoveNext'
export DOTNET_JitDisasm="$methods $states" DOTNET_JitDisasmDiffable=1
for n in 10 11; do
  runtime=10.0.8
  order=(bool-1 enum-1 enum-2 bool-2)
  if [[ $n == 11 ]]; then runtime=11.0.1;order=(enum-1 bool-1 bool-2 enum-2);fi
  for job in "${order[@]}"; do
    arm=${job%-*}
    work="await-$arm-$n"
    cd "$box/$work"
    host="$box/$work-a"
    if [[ "$arm" == bool ]]; then
      head=455eb8ba0467fb7cbd071b701c91100fd97f3f2e
    else
      head=2d8eb59cc187990a8738171961dec2440981c214
    fi
    test "$(git rev-parse HEAD)" = "$head"
    test -z "$(git status --porcelain)"
    sha256sum --quiet -c "$host/assemblies.sha256"
    dest="$out/$n-$job"
    mkdir "$dest"
    git rev-parse HEAD HEAD^{tree} > "$dest/source.txt"
    case_dir="$series/$n-$job"
    bin="$case_dir/generated/bin/Release/net10.0"
    if [[ $n == 11 ]];then bin="$case_dir/generated/1/b";fi
    (cd "$case_dir/proof" && sha256sum --quiet -c manifest)
    (cd "$bin" && sha256sum --quiet -c "$case_dir/proof/child.sha256")
    (cd "$bin" && sha256sum System.Text.Xml{,.Benchmarks}.dll) > "$dest/binaries.sha256"
    printf '%s\n' "$runtime" > "$dest/runtime.txt"
    DOTNET_JitStdOutFile="$dest/methods.asm" timeout 300 taskset -c 2 \
      dotnet exec --fx-version "$runtime" --roll-forward Disable "$bin/System.Text.Xml.Benchmarks.dll" --bdn-verify >"$dest/preflight.txt"
    # The parent preflight used a different core build. Require the child's
    # own hash on all 63 lines and exact equality of every other output byte.
    core=$(awk '$2 == "System.Text.Xml.dll" { print toupper($1) }' "$dest/binaries.sha256")
    parent=$(awk '$2 ~ /\/System[.]Text[.]Xml[.]dll$/ { print toupper($1) }' "$host/assemblies.sha256")
    [[ "$core" =~ ^[A-F0-9]{64}$ && "$parent" =~ ^[A-F0-9]{64}$ ]]
    test "$(grep -Fc "coreSha256=$core" "$dest/preflight.txt")" = 63
    test "$(grep -Fc "coreSha256=$parent" "$host/bdn-verify.log")" = 63
    sed "s/coreSha256=$core/coreSha256=$parent/g" "$dest/preflight.txt" | cmp - "$host/bdn-verify.log"
    (cd "$bin" && sha256sum --quiet -c "$case_dir/proof/child.sha256")
    sha256sum --quiet -c "$host/assemblies.sha256"
    test -s "$dest/methods.asm"
    expected=6
    if [[ $n == 11 ]];then expected=5;fi
    test "$(grep -c '^; Assembly listing for method System[.]Text[.]Xml[.].* (FullOpts)$' "$dest/methods.asm")" = "$expected"
    test "$(grep -c '^; Total bytes of code [0-9][0-9]*$' "$dest/methods.asm")" = "$expected"
    (cd "$dest" && sha256sum runtime.txt source.txt binaries.sha256 preflight.txt methods.asm >receipt)
    printf '%s completed %s\n' "$(date -Is)" "$n-$job"
  done
done
(cd "$out" && sha256sum */receipt >receipts && sha256sum receipts)
(cd "$series" && sha256sum --quiet -c final.sha256)
