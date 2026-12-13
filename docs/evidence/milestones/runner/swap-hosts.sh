# Supply an output name followed by pairs of verified fixed hosts, 10 then 11, per revision.
source "$(dirname "$0")/common.sh"
ulimit -c 0
mkdir "$1"
out=$(realpath "$1")
shift
test "$#" = 4 || test "$#" = 6
arms=(base attributes)
orders=("base attributes" "attributes base" "attributes base" "base attributes" "base attributes" "attributes base")
if [[ "$#" = 6 ]];then
 arms+=(numbers)
 orders=("base attributes numbers" "attributes numbers base" "numbers base attributes" "numbers attributes base" "attributes base numbers" "base numbers attributes")
fi
app=System.Text.Xml.IntegrationBenchmarks
adapter=System.Text.Xml.CoreWCF.dll
declare -A folders rev
for arm in "${arms[@]}";do
 for n in 10 11;do
  folders[$arm-$n]=$(realpath "$1")
  shift
 done
done
cp -r "$d/helpers/Loader" "$out/Loader"
run loader dotnet build "$out/Loader" -c Release
tool=$out/Loader/bin/Release/net11.0/Loader.dll
for n in 11 10;do
 rel="tree/benchmarks/$app/bin/Release/net$n.0"
 for arm in "${arms[@]}";do
  folder=${folders[$arm-$n]}
  cd "$folder"
  sha256sum -c --quiet manifest
  mapfile -t identity <identity
  test "${identity[2]}" = df6ece1cd9d5a7ffae69a9cf0503b0abcdfe8cdf
  test "${identity[3]}" = fixed
  test "${identity[4]}" = "$n"
  if [[ "$n" = 10 ]];then test "${identity[5]}" = off;else test "${identity[5]}" = both;fi
  rev[$arm-$n]=${identity[0]}
  cd tree
  sha256sum -c --quiet ../assemblies.sha256 ../sources.sha256
  target="$out/$arm-$n"
  mkdir "$target"
  cp "$folder/identity" "$target/"
  cp -R "${folders[base-$n]}/$rel" "$target/host"
  cp "$folder/$rel/$adapter" "$target/host/$adapter"
  cd "$target/host"
  sha256sum *.dll *.json >../binary.sha256
  grep -Fv "  $adapter" ../binary.sha256 >../other.sha256
  cmp ../other.sha256 "$out/base-$n/other.sha256"
  key="load-$arm-$n"
  run "$key" timeout 600 dotnet-trace collect --providers Microsoft-Windows-DotNETRuntime:0x8:4 --show-child-io --output "$out/$key.nettrace" -- dotnet "$app.dll" --e2e-verify
  grep -Fq '[e2e-verify] ALL PASSED' "$out/$key.log"
  run "$key-reader" dotnet "$tool" "$out/$key.nettrace" "$PWD"
  grep -Fq "\"System.Text.Xml.CoreWCF\":\"$(sha256sum "$adapter"|cut -d' ' -f1)\"" "$out/$key-reader.log"
  sha256sum -c --quiet ../binary.sha256
 done
done
trial=0
for order in "${orders[@]}";do
 ((trial+=1))
 targets=(11 10)
 if ((trial%2==0));then targets=(10 11);fi
 for n in "${targets[@]}";do
  for arm in $order;do
   cd "$out/$arm-$n/host"
   hash=${rev[$arm-$n]}
   for suite in healthcare corewcf;do
    test "$(cat /sys/devices/system/cpu/cpu2/cpufreq/scaling_governor)" = performance
    key="$n-$trial-$arm-$suite"
    test ! -e "$out/$key.csv"
    run "$key" timeout 750 dotnet "$app.dll" --run-all --suite "$suite" --commit "${hash:0:7}" --csv "$out/$key.csv"
    lines=70
    if [[ $suite = corewcf ]];then lines=16;fi
    test "$(wc -l < "$out/$key.csv")" = "$lines"
    sha256sum -c --quiet ../binary.sha256
   done
  done
 done
done
cd "$out"
sha256sum *.log *.csv *.nettrace commands status */identity */binary.sha256 */other.sha256 >matched.sha256
sha256sum matched.sha256
