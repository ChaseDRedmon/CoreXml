source "$(dirname "$0")/common.sh"
out=$d/$1
base=$d/$2
cd "$d/$3"
n=$4
mode=$5
scope=$6
source "$d/helpers/async-env.sh"
test -z "$(git status --porcelain)"
test "$(git rev-parse HEAD)" = "$(awk 'NR==1{print $1}' "$base/revision.txt")"
test "$(git rev-parse HEAD^{tree})" = "$(awk 'NR==1{print $2}' "$base/revision.txt")"
test "$(cat /sys/devices/system/cpu/cpu2/cpufreq/scaling_governor)" = performance
if test -e "$base/mode";then
 test "$(cat "$base/mode")" = "$n $mode $core $host"
else
 test "$n $mode" = '10 off' || test "$n $mode" = '11 both'
fi
sha256sum --check --quiet "$base/assemblies.sha256"
mkdir "$out"
cp "$base"/{revision.txt,assemblies.sha256} "$out/"
bench=benchmarks/System.Text.Xml.Benchmarks
bin="$bench/bin/Release/net$n.0"
app="$bin/System.Text.Xml.Benchmarks.dll"
if [[ "$n" == 11 ]];then
 test ! -e "$bench/.bdn"
else
 test ! -e "$bin/System.Text.Xml.Benchmarks-DefaultJob-1"
fi
test "$n $mode $scope" = '11 both mixed'
filters=('P4Performance.MixedNamespaceBench.*')
extra=(--warmupCount 24 --iterationCount 24 --iterationTime 250 --outliers DontRemove)
run bdn taskset -c 2 dotnet "$app" --bdn --filter "${filters[@]}" --noOverwrite --keepFiles --buildTimeout 600 --artifacts "$out/bdn" "${extra[@]}"
test -z "$(git status --porcelain)"
sha256sum --check --quiet "$out/assemblies.sha256"
bash "$d/helpers/archive-mixed.sh" "$1" "$1" "$3" "$n" "$mode" "$scope"
