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
    cp "$here"/Consumer/*.{cs,csproj} "$probe/"
    for project in System.Text.Xml System.Text.Xml.SourceGeneration; do
        dotnet pack "src/$project/$project.csproj" --artifacts-path "$out/$config-products" \
            -c "$config" -m:2 -p:Version=0.1.0-featuretest -o "$feed"
    done
    args=(--source "$feed" --source https://api.nuget.org/v3/index.json -p:RestorePackagesPath="$out/$config-cache")
    dotnet build "$probe/Consumer.csproj" -c "$config" "${args[@]}"
    for tfm in net10.0 net11.0; do
        project=System.Text.Xml
        unzip -p "$feed/$project.0.1.0-featuretest.nupkg" "lib/$tfm/$project.dll" |
            cmp - "$probe/bin/$config/$tfm/$project.dll"
        test ! -f "$probe/bin/$config/$tfm/System.Text.Xml.SourceGeneration.dll"
        dotnet "$probe/bin/$config/$tfm/Consumer.dll"
    done
done
for tfm in net10.0 net11.0; do
    for kind in trim aot; do
        flags=(-p:PublishTrimmed=true -p:TrimMode=full)
        if [[ $kind == aot ]]; then flags=(-p:PublishAot=true); fi
        dotnet publish "$probe/Consumer.csproj" -c Release -f "$tfm" -r linux-x64 --self-contained true \
            "${flags[@]}" "${args[@]}" -m:2 --artifacts-path "$out/$tfm-$kind-artifacts" -o "$out/$tfm-$kind-run"
        "$out/$tfm-$kind-run/Consumer"
    done
done
