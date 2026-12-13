#!/usr/bin/env bash
set -euo pipefail
# Pass the dotnet-svcutil executable, an export directory, a new output directory and configuration.
tool=$(realpath "$1")
exports=$(realpath "$2")
out=$(realpath -m "$3")
config=$4
root=$(dirname "$(realpath "$0")")
mkdir "$out"
export DOTNET_SVCUTIL_TELEMETRY_OPTOUT=1
test "$(dotnet --version)" = 11.0.101
for mode in saved stock reflection generated; do
    metadata=$exports/$mode/saved
    if [[ "$mode" == saved ]]; then metadata=$root/metadata; fi
    # Keep generation outside the project so the tool never adds references to it.
    dir=$out/$mode
    mkdir "$dir"
    (
        cd "$dir"
        "$tool" "$metadata/delivery.wsdl" --noTypeReuse --serializer XmlSerializer \
            --namespace '*,Wire' --messageContract --outputDir "$dir/source" --outputFile Reference.cs > generate.log 2>&1
    )
    grep -F 'Microsoft.Tools.ServiceModel.Svcutil, Version 8.0.0' "$dir/generate.log"
    proxy=$dir/source/Reference.cs
    sha256sum "$proxy"
    if [[ "$mode" != saved ]]; then cmp "$out/saved/source/Reference.cs" "$proxy"; fi
    dotnet build "$root/Client/Client.csproj" -c "$config" -o "$dir/bin" --artifacts-path "$dir/obj" \
        -p:Proxy="$proxy" -p:NuGetAudit=false
    test ! -e "$dir/bin/Host.dll"
    test ! -e "$dir/bin/CoreWCF.Primitives.dll"
done
