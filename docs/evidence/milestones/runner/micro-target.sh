source "$(dirname "$0")/common.sh"
out=$d/$1
cd "$d/$2"
rev=$(git rev-parse HEAD)
test "$rev" = "$3"
test -z "$(git status --porcelain)"
test "$rev $(git rev-parse HEAD^{tree})" = "$(cut -d' ' -f1,2 "$out/revision.txt"|head -n1)"
sha256sum -c --quiet "$out/assemblies.sha256"
n=$4
unset EnableNet11Benchmarks UseRuntimeAsync STX_BENCHMARK_PACKAGE_VERSION
framework=()
if [[ $n = 11 ]];then
 export EnableNet11Benchmarks=true
 framework=(--framework net11.0)
else
 test "$n" = 10
fi
mb=benchmarks/System.Text.Xml.Benchmarks
app="$mb/bin/Release/net$n.0/System.Text.Xml.Benchmarks.dll"
test "$(cat /sys/devices/system/cpu/cpu2/cpufreq/scaling_governor)" = performance
if [[ ${5:-all} = all ]]; then
 for probe in cold-flat cold-nested nested-retention token-peak-memory;do
   run "$probe" taskset -c 2 python3 -I -B "$mb/run-$probe.py" "${framework[@]}" --output "$out/$probe"
 done
 for flag in --write-cost --generated-write-cost --tokens;do
   run "${flag#--}-verify" taskset -c 2 dotnet "$app" "$flag" --verify-only
 done
 run equivalent-string taskset -c 2 dotnet "$app" 1000
 run tokens taskset -c 2 dotnet "$app" --tokens 100
 for rep in 1 2 3;do
   for name in write-cost generated-write-cost;do
     run "$name-$rep" taskset -c 2 timeout 180 dotnet "$app" "--$name"
   done
   for size in tiny medium large;do
     ops=(native-write public-write native-read public-read)
     for ((i=0; i<4; i++));do
       op=${ops[$(((rep-1+i)%4))]}
       run "tc-$rep-$size-$op" taskset -c 2 timeout 180 dotnet "$app" --tokens --calibrated "$size" "$op"
     done
   done
 done
fi
test -z "$(git status --porcelain)"
sha256sum -c --quiet "$out/assemblies.sha256"
test ! -e "$out/bdn"
run bdn taskset -c 2 dotnet "$app" --bdn --filter '*' --noOverwrite --keepFiles --buildTimeout 600 --artifacts "$out/bdn" --warmupCount 24 --iterationCount 24 --iterationTime 250 --outliers DontRemove
test -z "$(git status --porcelain)"
bash "$d/helpers/preserve-bdn.sh" "$1" "$2" "$n"
