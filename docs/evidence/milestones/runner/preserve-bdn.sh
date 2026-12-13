source "$(dirname "$0")/common.sh"
out=$d/$1
cd "$d/$2"
rev=$(git rev-parse HEAD)
test "$rev" = "$(awk 'NR==1{print $1}' "$out/revision.txt")"
test -z "$(git status --porcelain)"
bench=benchmarks/System.Text.Xml.Benchmarks
n=$3
if [[ $n = 10 ]];then
 dirs=("$bench"/bin/Release/net10.0/System.Text.Xml.Benchmarks-Job-*)
 child=${dirs[0]}/bin/Release/net10.0
 entry=$(basename "${dirs[0]}")
 flag=off
 engine=0.15.8
else
 dirs=("$bench"/.bdn/*)
 child=${dirs[0]}/b
 entry=System.Text.Xml.Benchmarks-gen
 flag=on
 engine=0.16.0-preview.2
fi
test "${#dirs[@]}" -eq 1
test -e "$child/System.Text.Xml.dll"
base="$bench/bin/Release/net$n.0"
sha256sum --check --quiet "$out/assemblies.sha256"
for name in BenchmarkDotNet BenchmarkDotNet.Annotations;do cmp "$child/$name.dll" "$base/$name.dll";done
dest="$out/bdn-child"
mkdir "$dest"
printf '%s\n' "$rev" "${dirs[0]}" >"$dest/identity.txt"
cp "$child"/*.dll "$child"/*.deps.json "$child"/*.runtimeconfig.json "$dest/"
test -e "$dest/$entry.dll"
test -e "$dest/$entry.deps.json"
test -e "$dest/$entry.runtimeconfig.json"
(cd "$child";sha256sum *.dll *.runtimeconfig.json *.deps.json) >"$dest/child.sha256"
(cd "$dest";sha256sum --check --quiet child.sha256)
cp "${dirs[0]}"/*.csproj "$dest/"
hash=$(sha256sum "$dest/System.Text.Xml.dll" |cut -d' ' -f1)
grep -q '"BenchmarkDotNet/'"$engine"'"' "$dest/System.Text.Xml.Benchmarks.deps.json"
python3 -I -B "$d/helpers/check-bdn-child.py" "$n" "$entry" "$hash" "$out/bdn.log" "$child"
dotnet run --file "$d/helpers/ReadBenchmarkMetadata.cs" -- "$flag" "$dest"/System.Text.Xml{,.Benchmarks}.dll > "$dest/features.jsonl"
(cd "$dest";sha256sum *.dll *.csproj identity.txt *.json *.jsonl > binaries.sha256)
