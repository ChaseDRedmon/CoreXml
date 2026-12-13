#!/usr/bin/env bash
# Run on the .NET SDK and framework versions from the study.
set -euo pipefail
ulimit -c 0
out=${1:?New output path}
src=${2:?Parent of the release_net10.0 and release_net11.0 directories}
expected=${3:?Expected exit status of each probe}
[[ "$expected" == 0 || "$expected" == 1 ]]
mkdir "$out"
cp "$(dirname "$0")/CheckName.cs" "$out"
sdk=$(dotnet --list-sdks | awk '$1 == "11.0.101" {print substr($2,2,length($2)-2)}')
csc="$sdk/11.0.101/Roslyn/bincore/csc.dll"
for runtime in 10.0.8 11.0.1;do
 n=${runtime%%.*}
 dir="$out/$n"
 root="$src/release_net$n.0"
 mkdir "$dir"
 refs=()
 for dll in "$sdk"/../shared/Microsoft.NETCore.App/$runtime/*.dll "$sdk"/../shared/Microsoft.AspNetCore.App/$runtime/*.dll;do refs+=("-r:$dll");done
 for mod in System.Text.Xml System.Text.Xml.Healthcare.Contracts;do
  cp "$root/$mod.dll" "$dir/"
  refs+=("-r:$dir/$mod.dll")
 done
 cp "$root/Sequence.runtimeconfig.json" "$dir/CheckName.runtimeconfig.json"
 dotnet "$csc" -noconfig -nostdlib -nologo -langversion:latest -t:exe -out:"$dir/CheckName.dll" "${refs[@]}" "$out/CheckName.cs"
 result=0
 dotnet "$dir/CheckName.dll" >"$dir/output.txt" 2>&1 || result=$?
 cat "$dir/output.txt"
 test "$result" = "$expected"
 grep -Fqx "$runtime nullFlavor=UNK parts=$(if [[ "$result" == 0 ]];then echo 0;else echo null;fi)" "$dir/output.txt"
 for mode in reflection generated;do
  if [[ "$result" == 0 ]]; then
   grep -Fq "$mode PASS " "$dir/output.txt"
  else
   grep -Fq "$mode NullReferenceException at System.Text.Xml.Healthcare.Contracts.Tefca.XcpdNameConverter.Write" "$dir/output.txt"
  fi
 done
done
(cd "$out";sha256sum CheckName.cs */* >receipt;sha256sum receipt)
