set -euo pipefail
d=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
test -f "$d/milestone-integration/docs/evidence/p7-p12/post-warm.csv"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
run(){
 local key=$1
 shift
 test ! -e "$out/$key.log"
 printf '%s START %s\n' "$(date -Is)" "$key" | tee -a "$out/status"
 printf '%q ' "$@" >> "$out/commands"
 printf '\n' >> "$out/commands"
 "$@" >"$out/$key.log" 2>&1 || { code=$?; echo "$(date -Is) FAIL $key $code" |tee -a "$out/status"; tail -25 "$out/$key.log"; return "$code"; }
 echo "$(date -Is) PASS $key" | tee -a "$out/status"
}
