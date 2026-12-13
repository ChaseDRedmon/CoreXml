# Usage: bash helpers/order-selection.sh <output> <fixed 10/11 pairs for corrected, first and second>
source "$(dirname "$0")/common.sh"
ulimit -c 0
out=$d/$1
mkdir "$out"
shift
test "$#" = 6
export DOTNET_PROCESSOR_COUNT=1 DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x8000000 LC_ALL=C
adapter=System.Text.Xml.CoreWCF.dll
client=System.Text.Xml.IntegrationBenchmarks
cd "$d"
(cd soap-int-d;sha256sum -c --quiet manifest)
for label in reference initial revised;do
 for n in 10 11;do
  host=$d/$1
  shift
  (cd "$host";sha256sum -c --quiet manifest;cd tree;sha256sum -c --quiet ../assemblies.sha256)
  test "$(sed -n '4,5p' "$host/identity"|xargs)" = "fixed $n"
  src="$d/soap-int-d/net$n"
  (cd "$src/bin-release";sha256sum -c --quiet ../assemblies)
  path="$out/$label-$n"
  mkdir "$path"
  cp -r "$src/bin-release" "$path/host"
  cp "$host/identity" "$path/"
  cp "$host/tree/benchmarks/$client/bin/Release/net$n.0/$adapter" "$path/host/$adapter"
  (cd "$path/host";sha256sum *.dll *.json >../binary;grep -v "  $adapter$" ../binary > ../other)
  cmp "$out/reference-$n/other" "$path/other"
 done
done
for n in 10 11;do
 test "$(grep -h "  $adapter$" "$out/"*-"$n"/binary|sort -u|wc -l)" = 3
done
cd "$out"
trial=0
runtimes=(11 10)
for order in "reference initial revised" "initial revised reference" "revised reference initial" "revised initial reference" "initial reference revised" "reference revised initial";do
 ((trial+=1))
 for n in "${runtimes[@]}";do
  for label in $order;do
   tag=$trial-$n-$label
   bin=$out/$label-$n/host
   run "$tag" taskset -c 3 dotnet "$bin/System.Text.Xml.CoreWCF.Tests.dll" finite
   test "$(grep -cE "^$n\." "$tag.log")" = 9
   test "$(head -n1 "$tag.log"|cut -d' ' -f2|tr A-F a-f)" = "$(sha256sum "$bin/$adapter"|cut -d' ' -f1)"
  done
 done
 runtimes=("${runtimes[1]}" "${runtimes[0]}")
done
for path in */host;do (cd "$path";sha256sum -c --quiet ../binary);done
sha256sum status commands *.log */binary */identity */other >manifest
sha256sum manifest
