# External UTF-8 token package consumer (#155)

Standalone, non-packable net10.0 executable. Its only dependency is the exact
`System.Text.Xml` Core PackageReference selected by `CorePackageVersion` (no
analyzer, project reference, source inclusion, serializer calls or internals).
It is deliberately absent from the production solution and package projects.

The executable checks all four public types: Utf8XmlWriter, Utf8XmlReader,
Utf8XmlStreamWriter and Utf8XmlStreamReader. Checks compare output with literal
UTF-8 bytes and ordered tokens including namespace URIs, declaration, PI,
comment, CDATA, escaping and non-ASCII text. The sequence has one-byte segments;
the stream reader uses one-byte reads from a nonzero initial position. Stream
completion/EOF and borrowed streams remaining open are checked. Failure throws
and exits nonzero; success prints one PASS line.

## Coordinator-authorized offline run (not executed during source authorship)

Prerequisites: provisioned .NET 10 SDK/runtime/reference packs, an authenticated
stamped Core nupkg from the intended candidate in an offline feed, and its exact
version. Package version alone does not authenticate provenance: retain package
hash, nuspec stamp/repository identity and source/head linkage separately.
No pack, SDK acquisition or production build is part of this recipe.

Copy outside the repository to avoid ancestor build props/targets, solutions,
source trees and caches. Use a fresh empty directory and cache for each run.
Replace the three absolute paths and version below; do not use an old cache or
an unrelated same-version package. The explicit local source plus cleared
sources/fallback folders and disabled audit prevent network feed fallback.

```sh
fixture=/absolute/checkout/samples/Utf8TokenPackageConsumer
feed=/absolute/authenticated-offline-feed
run=/absolute/new-external-consumer-directory
version=EXACT-STAMPED-CORE-VERSION
rtk proxy mkdir "$run"
rtk proxy cp "$fixture/Utf8TokenPackageConsumer.csproj" "$fixture/Program.cs" "$fixture/NuGet.Config" "$run/"
cd "$run"
rtk proxy dotnet restore Utf8TokenPackageConsumer.csproj \
  --configfile NuGet.Config --source "$feed" --packages "$run/packages" \
  -p:CorePackageVersion="$version"
rtk proxy dotnet run --project Utf8TokenPackageConsumer.csproj -c Release \
  --no-restore -p:CorePackageVersion="$version"
```

The last command compiles and executes only the external consumer; it must await
coordinator gate authorization. Retain exact commands, UTC times, exit codes,
stdout/stderr, SDK identity, nupkg hash/stamp, `obj/project.assets.json` and
resolved package DLL hash. Confirm the assets contain only the selected Core
package and framework references, with no project/source/analyzer substitution.
A printed PASS is behavioral evidence only for these finite operations; it is
not package provenance, serializer adoption, replacement-backend readiness,
XML certification, performance, trimming or AOT evidence.

Source authorship does not establish compilation or runtime success. Fresh
independent source review and the authorized matching stamped-package execution
remain required. Existing production regression/build/package gates are owned
by the coordinator; this fixture changes none of their old oracles.
