source "$(dirname "$0")/common.sh"
cd "$d/$1"
out=$d/$2
mkdir "$out"
test -z "$(git status --porcelain)"
test "$(git rev-parse HEAD)" = "$3"
git rev-parse HEAD HEAD^{tree} > "$out/revision.txt"
test "$(cat /sys/devices/system/cpu/cpu2/cpufreq/scaling_governor)" = performance
app=benchmarks/System.Text.Xml.Json.Benchmarks
run build dotnet build "$app" -c Release -m:3
run verify dotnet "$app/bin/Release/net10.0/System.Text.Xml.Json.Benchmarks.dll" --verify
sha256sum "$app/bin/Release/net10.0/"*.dll > "$out/assemblies.sha256"
run bench taskset -c 2 dotnet run --project "$app" -c Release --no-build -- --filter '*' --artifacts "$out/artifacts" --warmupCount 16 --iterationCount 20 --iterationTime 250 --outliers DontRemove --exporters json --keepFiles
rg 'executed benchmarks: 16' "$out/bench.log"
test -z "$(git status --porcelain)"
sha256sum --check --quiet "$out/assemblies.sha256"
