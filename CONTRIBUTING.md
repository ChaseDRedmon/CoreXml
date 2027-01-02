# Contributing to CoreXml

Thank you for your interest in contributing to `CoreXml`!

## Prerequisites

- **.NET 11 SDK** builds all five solutions (`CoreXml.Libraries.slnx`, `CoreXml.slnx`, `CoreXml.CoreWCF.slnx`, `CoreXml.Benchmarks.slnx`, and `CoreXml.Samples.slnx`). `global.json` selects `11.0.101` with `latestPatch` roll-forward. Run `dotnet --version` from the checkout to verify the selection.
- Install **.NET 10 SDK 10.0.405** alongside it for the .NET 10 runtime, ASP.NET Core runtime (`10.0.16`) and the pinned `Microsoft.NETCore.App.Ref` 10.0.16 reference pack. All five solutions exercise `net10.0` and `net11.0`. Check `dotnet --list-sdks` and `dotnet --list-runtimes`.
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
# Build solutions (Release & Debug must pass with 0 warnings)
dotnet build CoreXml.Libraries.slnx -c Release     # libraries only
dotnet build CoreXml.slnx -c Release
dotnet build CoreXml.CoreWCF.slnx -c Release
dotnet build CoreXml.Benchmarks.slnx -c Release
dotnet build CoreXml.Samples.slnx -c Release

# Core, serialization, source-generation, conformance, HTTP, integration, and analyzer suites (NUnit 5 + MTP)
dotnet test --project tests/CoreXml.Tests/CoreXml.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Serialization.Tests/CoreXml.Serialization.Tests.csproj -c Release
dotnet test --project tests/CoreXml.SourceGeneration.Tests/CoreXml.SourceGeneration.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Conformance.Tests/CoreXml.Conformance.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Http.Tests/CoreXml.Http.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Integration.Tests/CoreXml.Integration.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Analyzers.Tests/CoreXml.Analyzers.Tests.csproj -c Release

# Remaining companion suites (59 active test suites total: 58 dual-TFM + Compression.Tests net11.0-only, 0 warnings)
dotnet test --project tests/CoreXml.AspNetCore.Tests/CoreXml.AspNetCore.Tests.csproj -c Release
dotnet test --project tests/CoreXml.CoreWCF.Tests/CoreXml.CoreWCF.Tests.csproj -c Release
dotnet test --project tests/CoreXml.CoreWCF.Security.Tests/CoreXml.CoreWCF.Security.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Interop.Tests/CoreXml.Interop.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Cryptography.Tests/CoreXml.Cryptography.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Compression.Tests/CoreXml.Compression.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Json.Tests/CoreXml.Json.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Json.AspNetCore.Tests/CoreXml.Json.AspNetCore.Tests.csproj -c Release
dotnet test --project tests/CoreXml.XPath.Tests/CoreXml.XPath.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Schema.Tests/CoreXml.Schema.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Schematron.Tests/CoreXml.Schematron.Tests.csproj -c Release
dotnet test --project tests/CoreXml.FSharp.Tests/CoreXml.FSharp.Tests.fsproj -c Release

# Permanent fuzz regressions, W3C corpus suite, isolated BCL parity harness & Python tooling tests
dotnet test --project tests/CoreXml.FuzzRegressions/CoreXml.FuzzRegressions.csproj -c Release
dotnet test --project tests/CoreXml.BclParity.Tests/CoreXml.BclParity.Tests.csproj -c Release
dotnet test --project tests/CoreXml.Corpus.Tests/CoreXml.Corpus.Tests.csproj -c Release
python3 -I -B -m unittest discover -s tools/stx-workflow -p 'test_*.py' -v
python3 -I -B -m unittest discover -s tools/benchmarks -p 'test_*.py' -v
```

See [docs/ENGINEERING.md](docs/ENGINEERING.md#fuzzing-and-security-audit-runbook) for running the 11-target / 8-corpus fuzzing harness (`tools/CoreXml.Fuzzing`), [docs/CONFORMANCE.md](docs/CONFORMANCE.md#bcl-systemxml-parity-and-intentional-divergences) for the BCL parity triage ledger, and [docs/RELEASE-CHECKLIST.md](docs/RELEASE-CHECKLIST.md) for the full pre-deployment release verification checklist.

### Running the Full W3C 20130923 Corpus Locally
Because the W3C XML Conformance Test Suite archive is not redistributed in Git, stage it once in gitignored `corpus/w3c-20130923/original.zip` (extracted read-only at `corpus/w3c-20130923/xmlconf`, pointed to by `STX_XML5_CORPUS_ROOT`) or `artifacts/w3c-20130923.zip` for the embedded test assembly fixture:

```sh
mkdir -p artifacts
cargo run --locked --release --manifest-path tools/stx-workflow/Cargo.toml -- \
  --root "$(mktemp -d)" fetch-conformance --keep-archive "$PWD/artifacts/w3c-20130923.zip"
```

## Coding Standards

- **Owned XML engines (no `System.Xml.XmlReader`/`XmlWriter` in core engines or generated C#):** Core parsing, writing, and Roslyn-generated code must use `CoreXml`'s owned UTF-8/UTF-16 engines (isolated opt-in BCL contract/interop adapters such as `IXmlSerializable`, `XElement` extension data, `XmlQualifiedName`, and `XmlSerializerNamespaces` live in dedicated adapter files only).
- **Zero runtime NuGet dependencies** in packed `CoreXml` and `CoreXml.SourceGeneration` packages.
- **No `#if NET*` in `src/`:** Use `.net10.cs` / `.net11.cs` file-suffixed partials per [docs/ENGINEERING.md](docs/ENGINEERING.md).
- **No warnings:** Follow `.editorconfig` and `Meziantou.Analyzer` rules without disabling warnings unless justified.
