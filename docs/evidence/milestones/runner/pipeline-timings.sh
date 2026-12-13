source "$(dirname "$0")/common.sh"
out="$d/$1"
product=$2
shift 2
test "$#" = 6
labels=(fixed10 fixed11 current10 current11 core11 off11)
declare -A inputs
mkdir "$out"
i=0
for input in "$@";do
 label=${labels[i]}
 inputs[$label]="$d/$input"
 printf '%s %s\n' "$label" "$input" >>"$out/hosts"
 ((i+=1))
done
unset EnableNet11Benchmarks UseRuntimeAsync CustomBeforeMicrosoftCommonProps
app=System.Text.Xml.IntegrationBenchmarks
bench="benchmarks/$app"
select_host(){
 local key=$1
 folder=${inputs[$key]}
 cd "$folder"
 sha256sum --check --quiet manifest
 mapfile -t record <identity
 test "${record[0]}" = "$product"
 n=${key: -2}
 test "$n" = "${record[4]}"
 case "$key" in
   current*|core*|off*) test "${record[3]}" = current;;
   *) test "${record[3]}" = fixed;;
 esac
 case "$key" in
   *10|off11) test "${record[5]}" = off;;
   core11) test "${record[5]}" = core;;
   *) test "${record[5]}" = both;;
 esac
 test "$(cat /sys/devices/system/cpu/cpu2/cpufreq/scaling_governor)" = performance
 cd tree
 sha256sum --check --quiet "$folder/assemblies.sha256" "$folder/sources.sha256"
 dll="$bench/bin/Release/net$n.0/$app.dll"
}
for label in "${labels[@]}";do
 select_host "$label"
 mkdir "$out/$label"
 cp "$folder"/{identity,manifest,assemblies.sha256,projects.csv,metadata.log,source-trees} "$out/$label/"
done
one_trial(){
 local key=$1 trial=$2 suite name where expected
 select_host "$key"
 for suite in healthcare aspnetcore corewcf;do
  name=e2e-$n-$trial-$suite
  where="$out/$key/$name.csv"
  test ! -e "$where"
  run "$key-$name" timeout 750 dotnet "$dll" --run-all --suite "$suite" --commit "${product:0:7}" --csv "$where"
  case "$suite" in
   healthcare) expected=69;;
   aspnetcore) expected=30;;
   corewcf) expected=15;;
  esac
  test "$(wc -l <"$where")" -eq "$((expected+1))"
  sha256sum --check --quiet "$folder/assemblies.sha256"
 done
}
for label in fixed10 fixed11 current10;do
 for trial in 1 2 3;do one_trial "$label" "$trial";done
done
for trial in 1 2 3;do
 case $trial in
   1) order=(current11 core11 off11);;
   2) order=(core11 off11 current11);;
   3) order=(off11 current11 core11);;
 esac
 for label in "${order[@]}";do one_trial "$label" "$trial";done
done
for label in "${labels[@]}";do select_host "$label";done
(cd "$out";sha256sum hosts commands status *.log */*.csv */manifest >final.sha256)
