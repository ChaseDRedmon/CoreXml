#!/usr/bin/env bash
# Run from a Linux checkout with the pinned .NET 11 SDK, .NET 10 runtime and Native AOT toolchain.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
mkdir "${1:?Supply a new output directory outside the checkout}"
out=$(cd "$1" && pwd)
cd "$here/../../../.."
for config in Debug Release; do
    feed="$out/$config-feed"
    probe="$out/$config-client"
    mkdir "$feed" "$probe"
    cp "$here"/FhirConsumer/*.{cs,csproj} "$probe/"
    for project in System.Text.Xml System.Text.Xml.Json System.Text.Xml.Json.AspNetCore System.Text.Xml.SourceGeneration; do
        dotnet pack "src/$project/$project.csproj" --artifacts-path "$out/$config-products" \
            -c "$config" -m:2 -p:Version=0.1.0-featuretest -o "$feed"
    done
    args=(--source "$feed" --source https://api.nuget.org/v3/index.json -p:RestorePackagesPath="$out/$config-cache")
    dotnet build "$probe/FhirConsumer.csproj" -c "$config" "${args[@]}"
    for project in System.Text.Xml System.Text.Xml.Json System.Text.Xml.Json.AspNetCore; do
        unzip -p "$feed/$project.0.1.0-featuretest.nupkg" "lib/net10.0/$project.dll" |
            cmp - "$probe/bin/$config/net10.0/$project.dll"
    done
    test ! -f "$probe/bin/$config/net10.0/System.Text.Xml.SourceGeneration.dll"
    dotnet "$probe/bin/$config/net10.0/FhirConsumer.dll"
done
for kind in trim aot; do
    flags=(-p:PublishTrimmed=true -p:TrimMode=full)
    if [[ $kind == aot ]]; then flags=(-p:PublishAot=true); fi
    dotnet publish "$probe/FhirConsumer.csproj" -c Release -r linux-x64 --self-contained true \
        "${flags[@]}" "${args[@]}" -m:2 --artifacts-path "$out/$kind-artifacts" -o "$out/$kind-run"
    "$out/$kind-run/FhirConsumer"
done
