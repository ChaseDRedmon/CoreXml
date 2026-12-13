source "$(dirname "$0")/common.sh"
src=$d/$1
out=$d/$2
cd "$d/$3"
test "$(git rev-parse HEAD)" = "$(awk 'NR==1{print $1}' "$src/revision.txt")"
test -z "$(git status --porcelain)"
n=$4
mode=$5
scope=$6
source "$d/helpers/async-env.sh"
sha256sum --check --quiet "$src/assemblies.sha256"
bench=benchmarks/System.Text.Xml.Benchmarks
bin="$bench/bin/Release/net$n.0"
log="$src/bdn.log"
test -s "$log"
if [[ $n == 10 ]];then
 test "$scope" = default || test "$scope" = flat || test "$scope" = borrowed
 entry=System.Text.Xml.Benchmarks-DefaultJob-1
 generated="$bin/$entry"
 child="$generated/bin/Release/net10.0"
 engine=0.15.8
else
 generated="$bench/.bdn"
 test "$(ls -A "$generated")" = 1
 child="$generated/1/b"
 entry=System.Text.Xml.Benchmarks-gen
 engine=0.16.0-preview.2
fi
test ! -L "$generated"
test -z "$(git ls-files -- "$generated")"
test -f "$child/$entry.dll"
test -f "$child/$entry.runtimeconfig.json"
test -f "$child/$entry.deps.json"
test -z "$(git ls-files --others --exclude-standard -- "$generated")"
grep -q '"BenchmarkDotNet/'"$engine"'"' "$child/System.Text.Xml.Benchmarks.deps.json"
for dep in BenchmarkDotNet BenchmarkDotNet.Annotations;do cmp "$bin/$dep.dll" "$child/$dep.dll";done
case "$scope" in
  full) count=$7;;
  async) count=20;;
  dry) count=3;;
  default) count=16;;
  flat|borrowed) count=8;;
  *) exit 2;;
esac
test "$(grep -c '^// Benchmark Process [0-9]* has exited with code 0\.' "$log")" -eq "$count"
digest=$(sha256sum "$child/System.Text.Xml.dll"|cut -d ' ' -f1)
test ! -e "$out/generated"
mkdir -p "$out"
mkdir "$out/proof"
dest=$out/proof
python3 -I -B "$d/helpers/check-bdn-child.py" "$n" "$entry" "$digest" "$log" "$child" > "$dest/passed"
for role in core host entry;do
 case "$role" in
   core) file=System.Text.Xml; expected=$core;;
   host) file=System.Text.Xml.Benchmarks;expected=$host;;
   entry) file=$entry;expected=$host;;
 esac
 dotnet run --file "$d/helpers/ReadBenchmarkMetadata.cs" -- "$expected" "$child/$file.dll" > "$dest/$role.jsonl"
done
realpath -- "$child" > "$dest/original.path"
printf '%s %s %s %s %s %s\n' "$n" "$mode" "$core" "$host" "$scope" "$count" > "$dest/mode"
(cd "$child";sha256sum *.dll *.deps.json *.runtimeconfig.json) > "$dest/child.sha256"
(cd "$src";sha256sum revision.txt assemblies.sha256 bdn.log;find bdn -type f -print0 |LC_ALL=C sort -z|xargs -0 sha256sum) > "$dest/results.sha256"
(cd "$dest";sha256sum *.jsonl passed mode original.path *.sha256 > manifest)
# Preserve the complete ignored child build before the next invocation can reuse the folder.
mv -T -- "$generated" "$out/generated"
part=${child#"$generated"/}
(cd "$out/generated/$part";sha256sum --check --quiet "$dest/child.sha256")
sha256sum --check --quiet "$src/assemblies.sha256"
test -z "$(git status --porcelain)"
cat "$dest/mode" "$dest/passed"
