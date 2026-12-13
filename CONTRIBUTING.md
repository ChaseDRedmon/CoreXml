# Contributing to System.Text.Xml

Thank you for your interest in contributing to `System.Text.Xml`!

## Prerequisites

- **.NET 11 SDK** builds both solutions. `global.json` selects `11.0.101` with `latestPatch` roll-forward. Run `dotnet --version` from the checkout to verify the selection.
- Install **.NET 10 SDK 10.0.300** alongside it for the .NET 10 runtime, ASP.NET Core runtime and the pinned `Microsoft.NETCore.App.Ref` 10.0.8 reference pack. Both solutions exercise `net10.0` and `net11.0`. Check `dotnet --list-sdks` and `dotnet --list-runtimes`.
- For the official Linux x64 SDK 10.0.300 reference pack, set `STX_XML_AUDIT_REFERENCE_PROFILE=official-sdk-10.0.300-linux-x64` before running tests, as in CI. Leave it unset for the separately pinned local pack. See the [audit profile instructions](docs/ENGINEERING.md#additive-official-hosted-audit-profile).
- **Rust / Cargo** only if running `tools/stx-workflow` locally (e.g., `fetch-conformance` or `verify-packages`).

## Branching & Pull Requests

We follow **GitHub Flow**:
1. Branch from `main` using a short descriptive name (`feat/...`, `fix/...`, `docs/...`, `chore/...`).
2. Keep changes focused and add unit, conformance, or integration tests covering your changes.
3. Ensure the solution builds with **zero warnings** (`TreatWarningsAsErrors=true` with `Meziantou.Analyzer` and `AnalysisLevel=latest-recommended`).
4. Open a pull request against `main` and wait for CI checks to pass before squash-merging.

## Building & Running Tests

```sh
# Build the main solution (Release & Debug must both pass with 0 warnings)
dotnet build System.Text.Xml.slnx -c Release

# Spec-derived XML 1.0 4e/5e conformance tests (~0.7s, zero external dependencies)
dotnet test tests/System.Text.Xml.Conformance.Tests/System.Text.Xml.Conformance.Tests.csproj -c Release

# Full-pipeline round-trip & two-host ASP.NET Core integration tests (~2s)
dotnet test tests/System.Text.Xml.Integration.Tests/System.Text.Xml.Integration.Tests.csproj -c Release

# ASP.NET Core MVC formatter tests
dotnet test tests/System.Text.Xml.AspNetCore.Tests/System.Text.Xml.AspNetCore.Tests.csproj -c Release

# Unit tests (excluding W3C corpus tests if the local W3C archive is not staged)
dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release --filter "Category!=Corpus"
```

### Running the Full W3C 20130923 Corpus Locally
Because the W3C XML Conformance Test Suite archive is not redistributed in Git, stage it once in gitignored `artifacts/w3c-20130923.zip` and then run `dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release` with zero environment variables:

```sh
mkdir -p artifacts
cargo run --locked --release --manifest-path tools/stx-workflow/Cargo.toml -- \
  --root "$(mktemp -d)" fetch-conformance --keep-archive "$PWD/artifacts/w3c-20130923.zip"
```

## Coding Standards

- **Zero `System.Xml` dependency in core/source-gen:** Do not add `using System.Xml*` to `src/System.Text.Xml`, `src/System.Text.Xml.SourceGeneration`, or generated C#.
- **Zero runtime NuGet dependencies** in packed `System.Text.Xml` and `System.Text.Xml.SourceGeneration` packages.
- **No warnings:** Follow `.editorconfig` and `Meziantou.Analyzer` rules without disabling warnings unless justified.
