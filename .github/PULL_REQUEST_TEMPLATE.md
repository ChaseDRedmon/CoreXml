## Summary
<!-- Describe what changed and why. Reference any related issues (e.g., Closes #123). -->

## Changes
-

## Verification
- [ ] `dotnet build CoreXml.slnx -c Release` (`0 Warning(s), 0 Error(s)`)
- [ ] `dotnet test tests/CoreXml.Conformance.Tests`
- [ ] `dotnet test tests/CoreXml.Integration.Tests`
- [ ] `dotnet test tests/CoreXml.Tests` (or targeted filter noted below)
- [ ] Adapter tests (`AspNetCore` / `CoreWCF`) if affected
- [ ] Zero `using System.Xml*` introduced in `src/CoreXml` or `src/CoreXml.SourceGeneration`
