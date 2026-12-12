set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
export DOTNET_gcServer=0
ulimit -c 0
run(){
    local key=$1
    shift
    test ! -e "$out/$key.log"
    printf '%s START %s\n' "$(date -Is)" "$key" | tee -a "$out/status"
    printf '%q ' "$@" >> "$out/commands"
    printf '\n' >> "$out/commands"
    "$@" >"$out/$key.log" 2>&1 || { code=$?; echo "$(date -Is) FAIL $key $code" |tee -a "$out/status"; tail -12 "$out/$key.log"; return "$code"; }
    echo "$(date -Is) PASS $key" |tee -a "$out/status"
}
