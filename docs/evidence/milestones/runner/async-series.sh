# One serial comparison, with each possible order of three compiler modes exactly once.
source "$(dirname "$0")/common.sh"
out="$d/$1"
product=$2
shift 2
test "$#" = 6
declare -A base work
for mode in off core both;do
 base[$mode]=$1
 work[$mode]=$2
 shift 2
 test "$(git -C "$d/${work[$mode]}" rev-parse HEAD)" = "$product"
 test -z "$(git -C "$d/${work[$mode]}" status --porcelain)"
 test ! -e "$d/${work[$mode]}/benchmarks/System.Text.Xml.Benchmarks/.bdn"
done
cd "$d"
mkdir "$out"
echo "$product" >"$out/product"
echo 'f179b398bed6f2f824ef7682b308f1dac69efdaabd6d4aa891a2106b44a16b12  milestone-integration/docs/evidence/p7-p12/post-warm.csv' |sha256sum --check --quiet
reference="$d/milestone-integration/docs/evidence/p7-p12/post-warm.csv"
( cd helpers; echo 'e14d37e7e3fda67b6f6f7befa7cac3643101986601d708030d3f95254dd93a4a  compiler.sha256'|sha256sum --check --quiet;sha256sum --check --quiet compiler.sha256 )
orders=("off core both" "core both off" "both off core" "both core off" "core off both" "off both core")
mkdir "$out/data"
trial=0
for sequence in "${orders[@]}";do
 ((trial+=1))
 for mode in $sequence;do
  echo "$trial $mode" >>"$out/order"
  path="$out/$trial-$mode"
  run "trial-$trial-$mode" bash helpers/selected-job.sh "${path#"$d"/}" "${base[$mode]}" "${work[$mode]}" 11 "$mode" async
  python3 -I -B analysis/micro/capture.py "$path" "$path/generated/1/b" "$reference" "$out/data" combined 11 "$mode" async "$trial" --proof "$path/proof"
 done
done
cd "$out"
sha256sum product order status data/*.jsonl */proof/manifest >final.sha256
