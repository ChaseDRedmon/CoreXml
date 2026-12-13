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
extra=()
case "$scope" in
 async)
    test "$n" = 11
    filters=('P4Performance.*Async*Bench.*' 'P4Performance.SuspendedToken*Bench.*')
    extra=(--warmupCount 24 --iterationCount 24 --iterationTime 250 --outliers DontRemove);;
 dry)
    test "$n" = 11
    filters=(P4Performance.FlatBench.GeneratedDefaultWrite P4Performance.AsyncFlatWriteBench.GeneratedDefaultWriteAsync P4Performance.SuspendedAsyncScalarReadBench.Read)
    extra=(--job Dry);;
 default) filters=('P4Performance.FlatBench.*' 'P4Performance.BorrowedFlatBench.*');;
 flat) filters=('P4Performance.FlatBench.*');;
 borrowed) filters=('P4Performance.BorrowedFlatBench.*');;
 *) exit 2;;
esac
run bdn taskset -c 2 dotnet "$app" --bdn --filter "${filters[@]}" --noOverwrite --keepFiles --buildTimeout 600 --artifacts "$out/bdn" "${extra[@]}"
test -z "$(git status --porcelain)"
sha256sum --check --quiet "$out/assemblies.sha256"
bash "$d/helpers/archive-selected.sh" "$1" "$1" "$3" "$n" "$mode" "$scope"
