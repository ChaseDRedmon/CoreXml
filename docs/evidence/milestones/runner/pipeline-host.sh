source "$(dirname "$0")/common.sh"
out="$d/$1"
work="$d/$2"
product=$3
source_id=$4
n=$5
mode=$6
test "$(git -C "$work" rev-parse HEAD)" = "$product"
test -z "$(git -C "$work" status --porcelain)"
tree=$(git -C "$work" rev-parse HEAD^{tree})
app=System.Text.Xml.IntegrationBenchmarks
contracts=System.Text.Xml.Healthcare.Contracts
bench=benchmarks/$app
source "$d/helpers/async-env.sh"
case "$source_id" in
 current) fixture=$product ;;
 fixed)
  fixture=df6ece1cd9d5a7ffae69a9cf0503b0abcdfe8cdf
  test "$(git -C "$work" rev-parse "$fixture^{tree}")" = 93d1f06bb8628384b75532f3dae9df3101fbf0a0
  # Match the original .NET 11 retargeting exactly.
  unset EnableNet11Benchmarks ;;
 *) exit 2 ;;
esac
mkdir "$out"
mkdir "$out/tree"
printf '%s\n' "$product" "$tree" "$fixture" "$source_id" "$n" "$mode" >"$out/identity"
cd "$out/tree"
git -C "$work" archive "$product" src Directory.Build.props Directory.Build.targets .editorconfig global.json |tar -xf -
git -C "$work" archive "$fixture" "$bench" "benchmarks/$contracts" |tar -xf -
git -C "$work" rev-parse "$product:src" "$fixture:$bench" "$fixture:benchmarks/$contracts" > "$out/source-trees"
if [[ $n = 11 && "$source_id" == fixed ]];then
 for file in "$bench/$app.csproj" "benchmarks/$contracts/$contracts.csproj";do
  test "$(grep -c '<TargetFramework>net10.0</TargetFramework>' "$file")" = 1
  sed -i 's|<TargetFramework>net10.0</TargetFramework>|<TargetFramework>net11.0</TargetFramework>\n    <Features>$(Features);runtime-async=on</Features>|' "$file"
 done
fi
find . -type f -print0 | LC_ALL=C sort -z |xargs -0 sha256sum >"$out/sources.sha256"
dotnet --version >"$out/sdk"
test "$(cat "$out/sdk")" = 11.0.101
run build timeout 780 dotnet build "$bench" -m:4 -c Release
dir="$bench/bin/Release/net$n.0"
dll="$dir/$app.dll"
run metadata dotnet run --file "$d/helpers/HostMetadata.cs" -- "$dir"/System.Text.Xml*.dll "$dir"/System.Net.Http.Xml.dll
run validate python3 -I -B "$d/helpers/pipeline-check.py" "$out"
sha256sum "$dir"/*.dll "$dir"/*.runtimeconfig.json "$dir"/*.deps.json > "$out/assemblies.sha256"
run preflight timeout 960 dotnet "$dll" --e2e-verify
grep -Fq '[e2e-verify] ALL PASSED' "$out/preflight.log"
if [[ "$source_id" == current ]];then
 run verify-bridge timeout 600 dotnet "$dll" --fhir-transcode --verify
 if [[ $n == 11 ]];then run verify-zstd python3 -I -B "$bench/verify_zstd.py" --log "$out/preflight.log";fi
fi
sha256sum -c --quiet "$out/sources.sha256" "$out/assemblies.sha256"
(cd "$out"; sha256sum identity source-trees sdk *.log projects.csv sources.sha256 assemblies.sha256 >manifest)
test "$(git -C "$work" rev-parse HEAD)" = "$product"
test -z "$(git -C "$work" status --porcelain)"
