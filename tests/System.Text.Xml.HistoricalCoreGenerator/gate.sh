#!/usr/bin/env bash
# Final, separately authorized compiler/tool gate. Never executes target assemblies.
set -euo pipefail
[[ $# == 6 ]] || { printf 'Usage: gate.sh CURRENT_CHECKOUT EXPECTED_CURRENT_HEAD HISTORICAL_CHECKOUT INTERMEDIATE_CHECKOUT REF_DIRECTORY NEW_EVIDENCE_ROOT\n' >&2; exit 2; }
# Caller provisions all five writable directories; never inspect user profiles.
for name in HOME DOTNET_CLI_HOME TMPDIR TMP TEMP; do
    [[ -n ${!name:-} && -d ${!name} && -w ${!name} ]] || { printf 'Required writable directory: %s\n' "$name" >&2; exit 2; }
done
current=$(rtk proxy realpath "$1")
expected=$2
historical=$(rtk proxy realpath "$3")
intermediate=$(rtk proxy realpath "$4")
refs=$(rtk proxy realpath "$5")
evidence=$(rtk proxy realpath -m "$6")
pin=9cd404fc9dead7583486dcf902e5b2e7995dc0c5
intermediate_pin=daf0fca8399c0e21b9ce43741c9dfe92ae2eabfc
[[ $expected =~ ^[0-9a-f]{40}$ && $current != "$historical" && $current != "$intermediate" && $historical != "$intermediate" && ! -e $evidence ]]
[[ $evidence != "$current"/* && $evidence != "$historical"/* && $evidence != "$intermediate"/* ]]
[[ $(rtk proxy git -C "$current" rev-parse HEAD) == "$expected" ]]
[[ $(rtk proxy git -C "$historical" rev-parse HEAD) == "$pin" ]]
[[ -z $(rtk proxy git -C "$current" status --porcelain=v1 --untracked-files=all) ]]
[[ -z $(rtk proxy git -C "$historical" status --porcelain=v1 --untracked-files=all --ignored) ]]
[[ $(rtk proxy git -C "$intermediate" rev-parse HEAD) == "$intermediate_pin" ]]
[[ -z $(rtk proxy git -C "$intermediate" status --porcelain=v1 --untracked-files=all --ignored) ]]
rtk proxy mkdir -m 700 "$evidence"
exec > >(rtk proxy tee "$evidence/gate.log") 2>&1
trap 'code=$?; printf "exit=%s endUtc=%s\n" "$code" "$(rtk proxy date -u +%Y-%m-%dT%H:%M:%SZ)" > "$evidence/terminal.txt"' EXIT
printf 'startUtc=%s\ncurrent=%s\ncurrentHead=%s\nhistorical=%s\nhistoricalHead=%s\nintermediate=%s\nintermediateHead=%s\nreferenceDirectory=%s\n' "$(rtk proxy date -u +%Y-%m-%dT%H:%M:%SZ)" "$current" "$expected" "$historical" "$pin" "$intermediate" "$intermediate_pin" "$refs"
for root in "$current" "$historical" "$intermediate"; do
    label=current
    [[ $root != "$historical" ]] || label=historical
    [[ $root != "$intermediate" ]] || label=intermediate
    (cd "$root"; rtk proxy git ls-files -z -- src experiments/System.Text.Xml.Reader experiments/System.Text.Xml.Writer Directory.Build.props Directory.Build.targets global.json tests/System.Text.Xml.HistoricalCoreGenerator | rtk proxy xargs -0 sha256sum) > "$evidence/$label-source.sha256"
    rtk proxy git -C "$root" status --porcelain=v1 --untracked-files=all > "$evidence/$label-status.txt"
done
# Disable SDK first-use/telemetry/workload notification side effects; never read profiles.
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
# Resolve exactly the selected SDK; never choose the newest installed compiler.
cd "$current"
sdk=$(rtk proxy dotnet --version)
count=0
sdkroot=
while read -r version directory; do
    if [[ $version == "$sdk" ]]; then
        directory=${directory#[}; directory=${directory%]}
        sdkroot="$directory/$version"
        count=$((count + 1))
    fi
done < <(rtk proxy dotnet --list-sdks)
[[ $count == 1 && -f $sdkroot/Roslyn/bincore/csc.dll ]]
printf 'selectedSdk=%s\nsdkRoot=%s\n' "$sdk" "$sdkroot"
rtk proxy dotnet "$sdkroot/Roslyn/bincore/csc.dll" -version
rtk proxy sha256sum "$sdkroot/Roslyn/bincore/csc.dll" "$sdkroot/Roslyn/bincore/Microsoft.CodeAnalysis.dll" "$sdkroot/Roslyn/bincore/Microsoft.CodeAnalysis.CSharp.dll" > "$evidence/compiler.sha256"
printf '<configuration><packageSources><clear /></packageSources></configuration>\n' > "$evidence/offline.config"
build() {
    local project=$1 label=$2
    shift 2
    rtk proxy dotnet restore "$project" --configfile "$evidence/offline.config" --packages "$evidence/packages-$label" --artifacts-path "$evidence/artifacts-$label" -p:NuGetAudit=false "$@" 2>&1 | rtk proxy tee "$evidence/$label-restore.log"
    rtk proxy dotnet build "$project" -c Release --no-restore --artifacts-path "$evidence/artifacts-$label" --output "$evidence/$label" "$@" 2>&1 | rtk proxy tee "$evidence/$label-build.log"
}
# All three Core DLLs come from these exact unmodified source checkouts, not stubs,
# mutation controls, cached binaries, project-reference substitution or packages.
build "$historical/src/System.Text.Xml/System.Text.Xml.csproj" historical-core
build "$intermediate/src/System.Text.Xml/System.Text.Xml.csproj" intermediate-core
build "$current/src/System.Text.Xml/System.Text.Xml.csproj" current-core
build "$current/src/System.Text.Xml.SourceGeneration/System.Text.Xml.SourceGeneration.csproj" current-generator
generator="$evidence/current-generator/System.Text.Xml.SourceGeneration.dll"
build "$current/tests/System.Text.Xml.HistoricalCoreGenerator/System.Text.Xml.HistoricalCoreGenerator.csproj" host "-p:CurrentGenerator=$generator"
# Prove that the compiler host copies are exactly the selected SDK/compiler and generator.
rtk proxy cmp "$sdkroot/Roslyn/bincore/Microsoft.CodeAnalysis.dll" "$evidence/host/Microsoft.CodeAnalysis.dll"
rtk proxy cmp "$sdkroot/Roslyn/bincore/Microsoft.CodeAnalysis.CSharp.dll" "$evidence/host/Microsoft.CodeAnalysis.CSharp.dll"
rtk proxy cmp "$generator" "$evidence/host/System.Text.Xml.SourceGeneration.dll"
rtk proxy dotnet "$evidence/host/System.Text.Xml.HistoricalCoreGenerator.dll" "$evidence/current-core/System.Text.Xml.dll" "$evidence/historical-core/System.Text.Xml.dll" "$evidence/intermediate-core/System.Text.Xml.dll" "$refs" "$generator" "$evidence/report"
[[ $(rtk proxy git -C "$current" rev-parse HEAD) == "$expected" ]]
[[ $(rtk proxy git -C "$historical" rev-parse HEAD) == "$pin" ]]
[[ -z $(rtk proxy git -C "$current" status --porcelain=v1 --untracked-files=all) ]]
[[ -z $(rtk proxy git -C "$historical" status --porcelain=v1 --untracked-files=all --ignored) ]]
[[ $(rtk proxy git -C "$intermediate" rev-parse HEAD) == "$intermediate_pin" ]]
[[ -z $(rtk proxy git -C "$intermediate" status --porcelain=v1 --untracked-files=all --ignored) ]]
(cd "$current"; rtk proxy sha256sum --check "$evidence/current-source.sha256")
(cd "$historical"; rtk proxy sha256sum --check "$evidence/historical-source.sha256")
(cd "$intermediate"; rtk proxy sha256sum --check "$evidence/intermediate-source.sha256")
printf 'PASS: compile-only historical/current/intermediate generator matrix; no target execution.\n'
