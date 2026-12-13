source "$(dirname "$0")/common.sh"
out="$d/$1"
product=$2
shift 2
test "$#" = 6
mkdir "$out"
unset EnableNet11Benchmarks UseRuntimeAsync CustomBeforeMicrosoftCommonProps
cp -r "$d/helpers/Loader" "$out/"
cd "$out"
run build dotnet build Loader -c Release
tool="$out/Loader/bin/Release/net11.0/Loader.dll"
labels=(fixed10 fixed11 current10 current11 core11 off11)
app=System.Text.Xml.IntegrationBenchmarks
i=0
for input in "$@";do
 label=${labels[i]}
 folder="$d/$input"
 cd "$folder"
 sha256sum --check --quiet manifest
 mapfile -t record <identity
 test "${record[0]}" = "$product"
 n=${label: -2}
 test "$n" = "${record[4]}"
 mkdir "$out/$label"
 cp identity manifest projects.csv assemblies.sha256 "$out/$label/"
 cd tree
 sha256sum --check --quiet "$folder/assemblies.sha256" "$folder/sources.sha256"
 dir="benchmarks/$app/bin/Release/net$n.0"
 for name in e2e bridge;do
  key="$label-$name"
  if [[ $name == bridge ]];then
   [[ ${record[3]} == current ]] || continue
   options=(--fhir-transcode --verify)
  else
   options=(--e2e-verify)
  fi
  run "$key" timeout 1200 dotnet-trace collect --providers Microsoft-Windows-DotNETRuntime:0x8:4 --show-child-io --output "$out/$key.nettrace" -- dotnet "$dir/$app.dll" "${options[@]}"
  if [[ $name == bridge ]];then
   test "$(grep -Fc '[fhir-json] Verified ' "$out/$key.log")" = 8
  else
   grep -Fq '[e2e-verify] ALL PASSED' "$out/$key.log"
  fi
  run "$key-reader" dotnet "$tool" "$out/$key.nettrace" "$dir"
 done
 sha256sum --check --quiet "$folder/assemblies.sha256" "$folder/sources.sha256"
 ((i+=1))
done
cd "$out"
sha256sum *.nettrace >traces.sha256
python3 -I -B "$d/helpers/pipeline-load.py" "$out" "$product" >loaded.csv
sha256sum traces.sha256 */identity */manifest */projects.csv */assemblies.sha256 status commands *.log loaded.csv >final.sha256
