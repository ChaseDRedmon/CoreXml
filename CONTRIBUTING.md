# Contributing to System.Text.Xml

Thank you for your interest in contributing to `System.Text.Xml`!

## Prerequisites

- **.NET 10 SDK** pinned in `global.json` (`10.0.300`) for the main solution (`System.Text.Xml.slnx`).
- **.NET 11 SDK** (`11.0.100`) only when building/testing `System.Text.Xml.CoreWCF.slnx` (multi-targets `net10.0;net11.0`).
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
