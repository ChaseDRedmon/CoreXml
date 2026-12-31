# CoreXml.BuildTools

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Minimal-diff, fail-closed, NativeAOT-compatible (`IsAotCompatible=true`) static editors and repository path-containment validation for build-system XML formats, built on `CoreXml` and `CoreXml.Trivia`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.Trivia` (zero external runtime NuGet packages, zero `System.Xml` runtime usage, zero reflection)

## Features

- **`MsBuildProjectEditor`:** Minimal-diff editor for `.csproj`, `.props`, `.targets`, and `Directory.Packages.props` preserving `Condition`, `$(Property)` expressions, evaluation/import order, comments, quoting, and untouched bytes.
- **`SlnxDocument`:** Minimal-diff `.slnx` editor with repository path containment checks.
- **`NuspecDocument`:** Supports `http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd` and unnamespaced `.nuspec` files with path-checked `<file src>` entries.
- **`MavenPomEditor` & `MavenPropertyInterpolator`:** Consumer (`4.0.0`) and build (`4.1.0`) POM editors plus a bounded read-only `${property}` interpolator with cycle, depth, expansion-count, and output-length limits.
- **`BuildPathContainmentPolicy`:** Confines `<Import>`, `<ProjectReference>`, `<relativePath>`, `<module>`, and `<file src>` entries to a repository root, blocking `..`, UNC, absolute paths, drive-relative paths, URI schemes, control characters, unresolved property expressions, and symlinks/reparse points.
- **Fail-closed security:** DTD/XXE payloads are unconditionally rejected; MSBuild tasks/targets and Maven plugins are never executed.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/CoreXml)
