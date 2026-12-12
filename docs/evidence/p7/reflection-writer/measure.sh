#!/usr/bin/env bash
source "$(dirname "$0")/common.sh"
bins=$(cd "${1:?Staged binaries}" && pwd)
mkdir "${2:?New output directory}"
out=$(cd "$2" && pwd)
cpu=${3:-2}
test -s "$bins/complete"
cd "$out"
ulimit -c 0
app=System.Text.Xml.IntegrationBenchmarks.dll
export DOTNET_gcServer=0
check() {
 (cd "$bins/$1/$2";sha256sum -c --quiet "../$2.sha256")
}
select_hashes(){
 export STX_EXPECT_CORE=$(awk '$2=="System.Text.Xml.dll"{print $1}' "$bins/$1/probe-net$2.0.sha256")
 export STX_EXPECT_CONTRACTS=$(awk '$2=="System.Text.Xml.Healthcare.Contracts.dll"{print $1}' "$bins/$1/probe-net$2.0.sha256")
 test "${#STX_EXPECT_CORE}" = 64 && test "${#STX_EXPECT_CONTRACTS}" = 64 || exit 1
}
for n in 10 11;do
 for mode in before binding after;do
  check "$mode" "net$n.0"
  run "verify-$n-$mode" dotnet "$bins/$mode/net$n.0/$app" --e2e-verify --suite fhir
  grep -q 'ALL PASSED' "verify-$n-$mode.log"
 done
 for order in forward reverse;do
  seq="before binding after"
  if [[ "$order" == reverse ]];then seq="after binding before";fi
  for mode in $seq;do
   tag="direct-$n-$order-$mode"
   rev=$(cat "$bins/$mode.sha")
   check "$mode" "probe-net$n.0"
   select_hashes "$mode" "$n"
   run "$tag" env DOTNET_PROCESSOR_COUNT=1 taskset -c "$cpu" timeout 540 dotnet "$bins/$mode/probe-net$n.0/Probe.dll" "$rev" "$order"
   test "$(wc -l < "$tag.log")" -eq 33
   cp "$tag.log" "$tag.csv"
   check "$mode" "probe-net$n.0"
  done
 done
done
for n in 10 11;do
 # Rotate every permutation so each phase occurs twice in every position.
 trial=0
 for seq in "before binding after" "after binding before" "binding after before" "before after binding" "after before binding" "binding before after";do
  trial=$((trial+1))
  for mode in $seq;do
   rev=$(cat "$bins/$mode.sha")
   tag="kestrel-$n-$trial-$mode"
   check "$mode" "net$n.0"
   run "$tag" timeout 650 dotnet "$bins/$mode/net$n.0/$app" --run-all --suite fhir --commit "${rev:0:7}" --csv "$out/$tag.csv"
   test "$(wc -l < "$tag.csv")" -eq 22
   check "$mode" "net$n.0"
  done
 done
done
sha256sum *.csv >timed.sha256
echo "Timing complete"

for n in 10 11;do
 for mode in before binding after;do
  rev=$(cat "$bins/$mode.sha")
  tag="trace-$n-$mode"
  check "$mode" "net$n.0"
  run "$tag" timeout 650 dotnet-trace collect --profile gc-verbose --output "$out/$tag.nettrace" --show-child-io -- dotnet "$bins/$mode/net$n.0/$app" --run-all --suite fhir --commit "${rev:0:7}" --csv "$out/$tag.csv"
  test "$(wc -l < "$tag.csv")" -eq 22
  run "read-$tag" dotnet "$bins/Trace/bin/Release/net11.0/Trace.dll" "$out/$tag.nettrace"
  cp "read-$tag.log" "$tag.json"
  select_hashes "$mode" "$n"
  run "control-$tag" env DOTNET_PROCESSOR_COUNT=1 taskset -c "$cpu" timeout 540 dotnet-trace collect --profile gc-verbose --output "$out/control-$tag.nettrace" --show-child-io -- dotnet "$bins/$mode/probe-net$n.0/Probe.dll" "$rev" forward
  run "read-control-$tag" dotnet "$bins/Trace/bin/Release/net11.0/Trace.dll" "$out/control-$tag.nettrace"
  cp "read-control-$tag.log" "control-$tag.json"
  python3 -I -B -c 'import json,sys; d=json.load(open(sys.argv[1]));assert d["writing"]>0 and d["EventsLost"]==0' "control-$tag.json"
  check "$mode" "net$n.0"
 done
done
sha256sum *.json *.nettrace >traces.sha256
sha256sum --check --quiet timed.sha256
date -Is > complete
