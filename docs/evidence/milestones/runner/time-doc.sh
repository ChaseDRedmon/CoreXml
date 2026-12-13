source "$(dirname "$0")/common.sh"
out="$d/$2"
mkdir "$out"
cd "$d/$1"
test "$(git rev-parse HEAD)" = "$3" && test -z "$(git status --porcelain)" || exit 2
git rev-parse HEAD HEAD^{tree} > "$out/revision"
app=benchmarks/System.Text.Xml.DocumentBenchmarks
run build dotnet build "$app" -c Release -m:3
for v in net11.0 net10.0;do
 dll=$app/bin/Release/$v/System.Text.Xml.DocumentBenchmarks.dll
 sha256sum "$app/bin/Release/$v/"*.dll >>"$out/hashes"
 run verify-$v timeout 280 dotnet "$dll" --verify "$out/wire-$v"
done
export DOTNET_gcServer=0 DOTNET_PROCESSOR_COUNT=4
test "$(cat /sys/devices/system/cpu/cpu2/cpufreq/scaling_governor)" = performance
for trial in 1 2 3; do
 order=(net11.0 net10.0);if [[ $trial == 2 ]];then order=(net10.0 net11.0);fi
 for v in "${order[@]}";do
  dll=$app/bin/Release/$v/System.Text.Xml.DocumentBenchmarks.dll
  id=trial-$trial-$v
  run "$id" timeout 540 taskset -c 2-5 dotnet "$dll" --measure "$trial"
  awk -F, 'NF!=16 {exit 1} NR==1 && FNR==1{print} FNR>1{print} END{if(FNR!=25) exit 1}' "$out/$id.log" > "$out/$id.csv"
 done
done
awk 'FNR==1 && NR>1{next} {print}' "$out"/trial-*.csv >"$out/observations.csv"
sha256sum -c --quiet "$out/hashes"
test -z "$(git status --porcelain)"
