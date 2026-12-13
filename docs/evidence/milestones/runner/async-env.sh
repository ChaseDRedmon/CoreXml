unset EnableNet11Benchmarks STX_BENCHMARK_PACKAGE_VERSION UseRuntimeAsync CustomBeforeMicrosoftCommonProps
core=off
host=off
if [[ "$n" == 11 ]];then
 export EnableNet11Benchmarks=true
 case "$mode" in
   both) core=on;host=on;;
   core) core=on;export UseRuntimeAsync=false CustomBeforeMicrosoftCommonProps="$d/helpers/core-async.props";;
   off) export UseRuntimeAsync=false;;
   *) exit 2;;
 esac
else
 test "$n" = 10
 test "$mode" = off
fi
