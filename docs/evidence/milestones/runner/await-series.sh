source "$(dirname "$0")/common.sh"
name=$1
first=$2
last=$3
ulimit -c 0
cd "$d"
(cd helpers;sha256sum --check --quiet compiler.sha256)
echo 'f179b398bed6f2f824ef7682b308f1dac69efdaabd6d4aa891a2106b44a16b12  milestone-integration/docs/evidence/p7-p12/post-warm.csv' |sha256sum --check --quiet
reference="$d/milestone-integration/docs/evidence/p7-p12/post-warm.csv"
series="$d/$name"
if test "$first" = 0;then
 mkdir "$series"
 mkdir "$series/data"
else
 test -d "$series/data"
fi
# Reverse the order inside each runtime. Invert first runtime for the second pair.
cases=('10 bool 1' '10 enum 1' '11 enum 1' '11 bool 1' '11 bool 2' '11 enum 2' '10 enum 2' '10 bool 2')
for (( i=first; i<last; i++ )); do
 read -r n arm pair <<<"${cases[i]}"
 work=await-$arm-$n
 base=$work-a
 if [[ $arm = bool ]];then
  rev=455eb8ba0467fb7cbd071b701c91100fd97f3f2e
 else
  rev=2d8eb59cc187990a8738171961dec2440981c214
 fi
 test "$(git -C "$d/$work" rev-parse HEAD)" = "$rev"
 test "$(git -C "$d/$work" rev-parse HEAD:benchmarks/System.Text.Xml.Benchmarks)" = 6d7735aac8181b6a22c5812461f14fb747ef881e
 path="$name/$n-$arm-$pair"
 if [[ $n == 10 ]];then mode=off;child=bin/Release/net10.0;else mode=both;child=1/b;fi
 test ! -e "$path"
 echo "$i $n $arm $pair" >> "$series/order"
 bash helpers/await-job.sh "$path" "$base" "$work" "$n" "$mode" async
 python3 -I -B helpers/await-capture.py "$path" "$path/generated/$child" "$reference" "$series/data" "$arm" "$n" "$mode" async "$pair" --proof "$path/proof"
done
if [[ $last == 8 ]];then
 cd "$series"
 test "$(wc -l <order)" -eq 8
 sha256sum order data/*.jsonl */proof/manifest >final.sha256
 sha256sum -c --quiet final.sha256
fi
