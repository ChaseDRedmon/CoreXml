#!/usr/bin/env bash
# Use a fresh folder outside the checkout. The two benchmark-only projects
# normally target .NET 10. Retarget only the isolated .NET 11 copy.
set -euo pipefail
src=$(git -C "$(dirname "$0")" rev-parse --show-toplevel)
out=$(realpath -m "${1:?Provide a fresh output directory}")
mkdir "$out"
rev=$(git -C "$src" rev-parse "${2:-885657763fef1bd4b7a18862fa36d26d0f3d9e45}^{commit}")
app=System.Text.Xml.IntegrationBenchmarks
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1
export DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
for n in 10 11; do
    mkdir "$out/net$n"
    cd "$out/net$n"
    git -C "$src" archive "$rev" src benchmarks Directory.Build.props Directory.Build.targets .editorconfig global.json |
        tar -xf -
    if [[ $n == 11 ]]; then
        for project in benchmarks/{$app,System.Text.Xml.Healthcare.Contracts}/*.csproj; do
            grep -q '<TargetFramework>net10.0</TargetFramework>' "$project"
            sed -i 's|<TargetFramework>net10.0</TargetFramework>|<TargetFramework>net11.0</TargetFramework>\n    <Features>$(Features);runtime-async=on</Features>|' "$project"
        done
    fi
    dotnet build "benchmarks/$app" -c Release
    folder=benchmarks/$app/bin/Release/net$n.0
    sha256sum "$folder"/{System.Text.Xml*,System.Net.Http.Xml}.dll > "$out/assemblies-$n.sha256"
    dotnet "$folder/$app.dll" --e2e-verify --suite fhir
    for trial in 1 2 3; do
        csv="$out/${rev:0:7}-$n-$trial.csv"
        dotnet "$folder/$app.dll" --run-all --suite fhir --csv "$csv" --commit "${rev:0:7}"
        test "$(wc -l < "$csv")" -eq 22
        sha256sum --quiet --check "$out/assemblies-$n.sha256"
    done
done
