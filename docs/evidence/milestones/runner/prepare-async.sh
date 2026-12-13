source "$(dirname "$0")/common.sh"
out=$d/$1
cd "$d/$2"
test "$(git rev-parse HEAD)" = "$3"
test -z "$(git status --porcelain)"
n=$4
mode=$5
source "$d/helpers/async-env.sh"
test "$(cat /sys/devices/system/cpu/cpu2/cpufreq/scaling_governor)" = performance
test -z "$(git status --short)"
mkdir "$out"
echo "$n $mode $core $host" >"$out/mode"
{ git show -s --format='%H %T %as'; dotnet --version; dotnet --list-runtimes; uname -srmo; lscpu|grep -E 'Model name|CPU\(s\):'; cat /sys/devices/system/cpu/cpu2/cpufreq/scaling_governor; } >"$out/revision.txt"
mb=benchmarks/System.Text.Xml.Benchmarks
bin="$mb/bin/Release/net$n.0"
if [[ $n == 11 ]]; then test ! -d "$mb/.bdn";else test ! -d "$bin" || test "$(find "$bin" -maxdepth 1 -name '*-Job-*' 2>/dev/null|wc -l)" -eq 0;fi
run build-micro dotnet build "$mb" -c Release -m:4
cmp "$bin/System.Text.Xml.dll" "src/System.Text.Xml/bin/Release/net$n.0/System.Text.Xml.dll"
for flag in verify-only verify-generated-utf8 bdn-verify cold-flat-verify cold-nested-verify nested-retention-verify token-peak-verify; do
 run "$flag" dotnet "$bin/System.Text.Xml.Benchmarks.dll" "--$flag"
done
sha256sum "$bin"/{System.Text.Xml*,BenchmarkDotNet*}.dll > "$out/assemblies.sha256"
test -z "$(git status --porcelain)"

dotnet run --file "$d/helpers/ReadBenchmarkMetadata.cs" -- "$core" "$mb/bin/Release/net$n.0/System.Text.Xml.dll" > "$out/core.jsonl"
dotnet run --file "$d/helpers/ReadBenchmarkMetadata.cs" -- "$host" "$mb/bin/Release/net$n.0/System.Text.Xml.Benchmarks.dll" > "$out/host.jsonl"
test -z "$(git status --porcelain)"
