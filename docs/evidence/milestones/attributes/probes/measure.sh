# Run from a fresh scratch directory with the four verified fixed-driver hosts.
# The arguments are the output directory, then original .NET 10, original
# .NET 11, patched .NET 10 and patched .NET 11 host directories.
set -euo pipefail
ulimit -c 0
test "$#" = 5
export DOTNET_PROCESSOR_COUNT=1 DOTNET_gcServer=0 DOTNET_GCHeapHardLimit=0x8000000
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 LC_ALL=C
base[10]=$(realpath "$2")
base[11]=$(realpath "$3")
patch[10]=$(realpath "$4")
patch[11]=$(realpath "$5")
src=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
mkdir "$1"
root=$(realpath "$1")
cd "$root"
test "$(dotnet --version)" = 11.0.101
cp -r "$src/Trace" Trace
dotnet build Trace -c Release
for study in parts numbers;do
 if [[ "$study" = parts ]];then
  lines=12
  reference=System.Text.Xml.Healthcare.Contracts
 else
  lines=9
  reference=System.Text.Xml.IntegrationBenchmarks
 fi
 for side in base patch;do
  out="$root/$study-$side"
  mkdir "$out"
  for n in 11 10;do
   for folder in "${base[$n]}" "${patch[$n]}";do
    cd "$folder"
    sha256sum -c --quiet manifest
    test "$(sed -n '4p' identity)" = fixed
    test "$(sed -n '5p' identity)" = "$n"
    cd tree
    sha256sum -c --quiet ../assemblies.sha256 ../sources.sha256
   done
   rel="tree/benchmarks/System.Text.Xml.IntegrationBenchmarks/bin/Release/net$n.0"
   dir="${base[$n]}/$rel"
   target="$out/net$n"
   mkdir "$target"
   cd "$target"
   cp "$src/$study/"{Program.cs,Probe.csproj} .
   sha256sum Program.cs Probe.csproj >inputs
   dotnet build -c Release -p:ProbeFramework=net$n.0 -p:Probe="$dir" -o "$target/bin-release"
   cd "$target/bin-release"
   for lib in System.Text.Xml System.Text.Xml.CoreWCF "$reference" CoreWCF.Primitives;do
    cmp "$lib.dll" "$dir/$lib.dll"
   done
   if [[ "$side" = patch ]];then cp "${patch[$n]}/$rel/System.Text.Xml.CoreWCF.dll" .;fi
   sha256sum *.dll >../assemblies
   dll=$PWD/System.Text.Xml.CoreWCF.Tests.dll
   for mode in finite control control finite;do
    tag="$n-$mode"
    if test -f "$out/$tag.log";then tag="$tag-2";fi
    taskset -c 3 dotnet "$dll" "$mode" >"$out/$tag.log" 2>&1
    grep -E "^$n\." "$out/$tag.log" >"$out/$tag.csv"
    test "$(wc -l <"$out/$tag.csv")" = "$lines"
   done
   if [[ "$n" = 11 ]];then
    for mode in finite control;do
     tag="trace-$n-$mode"
     taskset -c 2-5 dotnet-trace collect --profile gc-verbose --output "$out/$tag.nettrace" --show-child-io -- dotnet "$dll" "$mode" >"$out/$tag.log" 2>&1
     test "$(grep -cE "^$n\." "$out/$tag.log")" = "$lines"
     dotnet "$root/Trace/bin/Release/net11.0/Trace.dll" "$out/$tag.nettrace" >"$out/$tag.ndjson" 2>"$out/$tag.counts"
    done
   fi
   sha256sum -c --quiet ../assemblies
  done
  cd "$out"
  sha256sum *.log *.csv *.counts *.nettrace *.ndjson net*/assemblies net*/inputs >manifest
 done
done
