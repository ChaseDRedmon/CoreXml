# Run exactly one measurement set in a fresh directory. Call only when the host is otherwise idle.
source "$(dirname "$0")/common.sh"
ulimit -c 0
cd "$d/$1"
work=$PWD
out="$d/$2"
rev=$3
scope=$4
base="$work/docs/evidence"
unset EnableNet11Benchmarks UseRuntimeAsync CustomBeforeMicrosoftCommonProps
test -z "$(git status --porcelain)"
test "$(git rev-parse HEAD)" = "$rev"
test "$(dotnet --version)" = 11.0.101
test "$(cat /sys/devices/system/cpu/cpu2/cpufreq/scaling_governor)" = performance
mkdir "$out"
git rev-parse HEAD HEAD^{tree} > "$out/identity"
printf '%s\n' "$scope" >"$out/scope"
reference(){
 test -z "$(git -C "$d/$1" status --porcelain)"
 test "$(git -C "$d/$1" rev-parse HEAD)" = "$2"
 git -C "$d/$1" rev-parse HEAD HEAD^{tree} > "$out/prior"
 prior="$d/$1"
}
study="$out/study"
case "$scope" in
 frames)
  run frames timeout 1200 bash "$base/p10/FrameCost/measure.sh" "$study" 2
  cmp "$study/frames.sha256" "$base/p10/FrameCost/frames.sha256"
  sha256sum "$study/probe/bin/Release/net11.0/"*.dll "$study/feed/"*.nupkg >"$out/artifacts"
  cp "$study/results.csv" "$out/summary.csv"
  count=24;;
 pipes)
  run pipes timeout 2000 bash "$base/p10/pipes/measure.sh" "$study" 2
  (cd "$study";sha256sum -c --quiet assemblies.sha256)
  cp "$study/assemblies.sha256" "$out/artifacts"
  cp "$study/pairs.csv" "$out/summary.csv"
  count=60;;
 stream)
  run streaming timeout 4800 bash "$base/p13/streaming/measure.sh" "$study" 2-5
  cmp "$out/identity" "$study/revision"
  sha256sum -c --quiet "$study/assemblies.sha256"
  cp "$study/assemblies.sha256" "$out/artifacts"
  cp "$study/report/matrix.csv" "$out/summary.csv"
  count=36;;
 interop)
  tool="$base/p15/interop"
  mkdir "$study"
  for order in first reverse;do
   run "$order" timeout 3000 bash "$tool/run.sh" "$work" "$study/$order" 2-5 "$order"
   cmp "$out/identity" <(head -2 "$study/$order/identity.txt")
   (cd "$study/$order";sha256sum -c --quiet assemblies.sha256)
   sha256sum "$study/$order"/{assemblies,fixture,samples}.sha256 >>"$out/artifacts"
  done
  python3 -I -B "$tool/report.py" "$study" >"$out/summary.csv"
  count=64;;
 mvc)
  reference p15-http-write 6886f6183e07a16044ca901ca066e39a55807505
  tool="$base/p15/mvc"
  for trial in 1 2 3 4;do
   mkdir -p "$study/$trial"
   order=(base candidate)
   if ((trial % 2 == 0));then order=(candidate base);fi
   for phase in "${order[@]}";do
    src=$work
    if [[ $phase = base ]];then src=$prior;fi
    folder="$study/$trial/$phase"
    run "$trial-$phase" timeout 2800 bash "$tool/run.sh" "$src" "$folder" 2-5 "$phase"
    git -C "$src" rev-parse HEAD HEAD^{tree} |cmp - <(head -2 "$folder/identity.txt")
    (cd "$folder";sha256sum --quiet -c assemblies.sha256)
    sha256sum "$folder/samples.sha256" >>"$out/artifacts"
   done
  done
  python3 -I -B "$tool/combine.py" "$study" >"$out/summary.csv"
  count=72;;
 core|read|write|pressure)
  case "$scope" in
   core) reference before f11b2b47c57c547773fb96b993651ffe81dc36b8; count=80;;
   read) reference p12-read 2700259e03b7e5249808c1904925bc8e0b1df56d; count=252;;
   write) reference p12-write b070f45b3cf88cceec92ad87d080202a980e2ce5; count=224;;
   pressure) reference p15-mvc 00b42f18577075bbb9bc726929b36f092f219f25; count=32;;
  esac
  if [[ $scope = pressure ]];then
   run pressure timeout 3600 bash "$base/p15/segments/pressure.sh" "$prior" "$work" "$study" 2
   python3 -I -B "$base/p15/segments/pressure.py" "$study" >"$out/summary.csv"
  else
   if [[ $scope = write ]];then
    run pair timeout 3600 python3 -I -B "$d/helpers/write-pair.py" "$prior" "$work" "$study" 2
    sha256sum "$out/write-fixture/probe.sha256" "$study"/{base,candidate}/wires.csv >>"$out/artifacts"
   else
    run pair timeout 3600 bash "$base/p15/encoding/pair.sh" "$scope" "$prior" "$work" "$study" 2
   fi
   python3 -I -B "$base/p15/encoding/summary.py" "$scope" "$study" "$out/summary.csv"
  fi
  cmp "$out/identity" <(head -2 "$study/candidate/identity.txt")
  cmp "$out/prior" <(head -2 "$study/base/identity.txt")
  for phase in base candidate;do
   (cd "$study/$phase";sha256sum --quiet -c assemblies.sha256)
   sha256sum "$study/$phase/assemblies.sha256" >>"$out/artifacts"
  done;;
 mhd)
  # Generate fresh synthetic MHD inputs for timing. See the validation
  # instructions in the project for the separate profile checks.
  tools="$out/mhd-preparation"
  mkdir "$tools"
  python3 -I -B tools/MhdRetrieval/fixtures.py "$tools/fixtures"
  dotnet build tools/MhdRetrieval -c Release -m:3
  sha256sum tools/MhdRetrieval/bin/Release/net*/*.dll >"$tools/assemblies.sha256"
  sha256sum "$tools/fixtures/"* >"$tools/fixtures.sha256"
  mkdir "$study"
  export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0
  sha256sum tools/MhdRetrieval/bin/Release/net*/*.dll "$tools/fixtures/"* >"$out/artifacts"
  (
   cd tools/MhdRetrieval
   for tfm in net10.0 net11.0;do
    run "measure-$tfm" timeout 380 unshare --user --map-root-user --net bash -ec 'ip link set lo up;exec "$@"' bash \
      taskset -c 2-5 dotnet "bin/Release/$tfm/MhdRetrieval.dll" --measure "$tools/fixtures" "$study/$tfm.csv"
    test "$(wc -l < "$study/$tfm.csv")" = 13
   done
  )
  sha256sum -c --quiet "$tools/assemblies.sha256" "$tools/fixtures.sha256" "$out/artifacts"
  awk 'FNR==1 && NR>1{next} {print}' "$study"/net*.csv >"$out/summary.csv"
  count=24;;
 *) exit 2;;
esac
test -z "$(git status --porcelain)"
test "$(git rev-parse HEAD)" = "$rev"
cd "$out"
test "$(wc -l <summary.csv)" -eq "$((count + 1))"
if test -f prior;then sha256sum prior >>artifacts;fi
sha256sum identity scope status commands *.log artifacts summary.csv >receipt.sha256
printf 'PASS %s %s rows\n' "$scope" "$count"
