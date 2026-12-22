# Contributing to System.Text.Xml

Thank you for your interest in contributing to `System.Text.Xml`!

## Prerequisites

- **.NET 11 SDK** builds all three solutions. `global.json` selects `11.0.101` with `latestPatch` roll-forward. Run `dotnet --version` from the checkout to verify the selection.
- Install **.NET 10 SDK 10.0.405** alongside it for the .NET 10 runtime, ASP.NET Core runtime (`10.0.16`) and the pinned `Microsoft.NETCore.App.Ref` 10.0.16 reference pack. All three solutions exercise `net10.0` and `net11.0`. Check `dotnet --list-sdks` and `dotnet --list-runtimes`.
- For the official Linux x64 SDK 10.0.405 reference pack, set `STX_XML_AUDIT_REFERENCE_PROFILE=official-sdk-10.0.405-linux-x64` before running tests, as in CI. Leave it unset for the separately pinned local pack. See the [audit profile instructions](docs/ENGINEERING.md#additive-official-hosted-audit-profile).
- **Rust / Cargo** only if running `tools/stx-workflow` locally (e.g., `fetch-conformance` or `verify-packages`).

## Branching & Pull Requests

We follow **GitHub Flow**:
1. Branch from `main` using a short descriptive name (`feat/...`, `fix/...`, `docs/...`, `chore/...`).
2. Keep changes focused and add unit, conformance, or integration tests covering your changes.
3. Ensure the solution builds with **zero warnings** (`TreatWarningsAsErrors=true` with `Meziantou.Analyzer` and `AnalysisLevel=latest-recommended`).
4. Open a pull request against `main` and wait for CI checks to pass before squash-merging.

## Building & Running Tests

```sh
# Build all three solutions (Release & Debug must pass with 0 warnings)
dotnet build System.Text.Xml.slnx -c Release
dotnet build System.Text.Xml.CoreWCF.slnx -c Release
dotnet build System.Text.Xml.Benchmarks.slnx -c Release

# Core unit, spec conformance, HTTP, integration, and analyzer suites
dotnet test tests/System.Text.Xml.Conformance.Tests/System.Text.Xml.Conformance.Tests.csproj -c Release
dotnet test tests/System.Net.Http.Xml.Tests/System.Net.Http.Xml.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Integration.Tests/System.Text.Xml.Integration.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Analyzers.Tests/System.Text.Xml.Analyzers.Tests.csproj -c Release

# Remaining companion suites (55 active test suites total: 54 dual-TFM + Compression.Tests net11.0-only, 0 warnings)
dotnet test tests/System.Text.Xml.AspNetCore.Tests/System.Text.Xml.AspNetCore.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.CoreWCF.Tests/System.Text.Xml.CoreWCF.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.CoreWCF.Security.Tests/System.Text.Xml.CoreWCF.Security.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Cryptography.Tests/System.Text.Xml.Cryptography.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Compression.Tests/System.Text.Xml.Compression.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Json.Tests/System.Text.Xml.Json.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Json.AspNetCore.Tests/System.Text.Xml.Json.AspNetCore.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.XPath.Tests/System.Text.Xml.XPath.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Schema.Tests/System.Text.Xml.Schema.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.Schematron.Tests/System.Text.Xml.Schematron.Tests.csproj -c Release
dotnet test tests/System.Text.Xml.FSharp.Tests/System.Text.Xml.FSharp.Tests.fsproj -c Release

# Permanent fuzz regressions & isolated BCL parity harness
dotnet test tests/System.Text.Xml.FuzzRegressions/System.Text.Xml.FuzzRegressions.csproj -c Release
dotnet test tests/System.Text.Xml.BclParity.Tests/System.Text.Xml.BclParity.Tests.csproj -c Release

# Unit tests (excluding W3C corpus tests if the local W3C archive is not staged)
dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release --filter "Category!=Corpus"
```

See [docs/ENGINEERING.md](docs/ENGINEERING.md#fuzzing-and-security-audit-runbook) for running the 7-target fuzzing harness (`tools/System.Text.Xml.Fuzzing`) and [docs/CONFORMANCE.md](docs/CONFORMANCE.md#bcl-systemxml-parity-and-intentional-divergences) for the BCL parity triage ledger.

### Running the Full W3C 20130923 Corpus Locally
Because the W3C XML Conformance Test Suite archive is not redistributed in Git, stage it once in gitignored `corpus/w3c-20130923/original.zip` (extracted read-only at `corpus/w3c-20130923/xmlconf`, pointed to by `STX_XML5_CORPUS_ROOT`) or `artifacts/w3c-20130923.zip` for the embedded test assembly fixture:

```sh
mkdir -p artifacts
cargo run --locked --release --manifest-path tools/stx-workflow/Cargo.toml -- \
  --root "$(mktemp -d)" fetch-conformance --keep-archive "$PWD/artifacts/w3c-20130923.zip"
```

## Coding Standards

- **Owned XML engines (no `System.Xml.XmlReader`/`XmlWriter` in core engines or generated C#):** Core parsing, writing, and Roslyn-generated code must use `System.Text.Xml`'s owned UTF-8/UTF-16 engines (isolated opt-in BCL contract/interop adapters such as `IXmlSerializable`, `XElement` extension data, `XmlQualifiedName`, and `XmlSerializerNamespaces` live in dedicated adapter files only).
- **Zero runtime NuGet dependencies** in packed `System.Text.Xml` and `System.Text.Xml.SourceGeneration` packages.
- **No `#if NET*` in `src/`:** Use `.net10.cs` / `.net11.cs` file-suffixed partials per [docs/ENGINEERING.md](docs/ENGINEERING.md).
- **No warnings:** Follow `.editorconfig` and `Meziantou.Analyzer` rules without disabling warnings unless justified.
