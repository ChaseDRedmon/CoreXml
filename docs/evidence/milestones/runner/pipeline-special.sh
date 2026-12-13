source "$(dirname "$0")/common.sh"
out="$d/$1"
product=$2
mkdir "$out"
export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0
unset EnableNet11Benchmarks UseRuntimeAsync CustomBeforeMicrosoftCommonProps
test "$(cat /sys/devices/system/cpu/cpu2/cpufreq/scaling_governor)" = performance
for n in 10 11;do
 if [[ $n == 10 ]];then folder="$d/$3";mode=off;else folder="$d/$4";mode=both;fi
 cd "$folder"
 sha256sum --check --quiet manifest
 mapfile -t record <identity
 test "${record[0]}" = "$product"
 test "${record[3]} ${record[4]} ${record[5]}" = "current $n $mode"
 cd tree
 app=System.Text.Xml.IntegrationBenchmarks
 dll="benchmarks/$app/bin/Release/net$n.0/$app.dll"
 sha256sum --check --quiet "$folder/assemblies.sha256" "$folder/sources.sha256"
 run bridge-$n-verify timeout 600 dotnet "$dll" --fhir-transcode --verify
 run bridge-$n taskset -c 2-5 timeout 900 dotnet "$dll" --fhir-transcode --csv "$out/bridge-$n.csv" --commit "$product"
 test "$(wc -l <"$out/bridge-$n.csv")" = 25
 if [[ $n == 11 ]];then
   run zstd-verify timeout 1500 dotnet "$dll" --e2e-verify --suite zstd
   run zstd taskset -c 2-5 timeout 3600 dotnet "$dll" --run-all --suite zstd --csv "$out/zstd.csv" --commit "$product"
   run zstd-control python3 -I -B "benchmarks/$app/verify_zstd.py" --log "$out/zstd.log" --csv "$out/zstd.csv"
 fi
 sha256sum --check --quiet "$folder/assemblies.sha256" "$folder/sources.sha256"
done
(cd "$out";sha256sum status commands *.csv *.log >final.sha256)
