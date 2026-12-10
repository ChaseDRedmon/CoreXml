## Summary
<!-- Describe what changed and why. Reference any related issues (e.g., Closes #123). -->

## Changes
-

## Verification
- [ ] `dotnet build System.Text.Xml.slnx -c Release` (`0 Warning(s), 0 Error(s)`)
- [ ] `dotnet test tests/System.Text.Xml.Conformance.Tests`
- [ ] `dotnet test tests/System.Text.Xml.Integration.Tests`
- [ ] `dotnet test tests/System.Text.Xml.Tests` (or targeted filter noted below)
- [ ] Adapter tests (`AspNetCore` / `CoreWCF`) if affected
- [ ] Zero `using System.Xml*` introduced in `src/System.Text.Xml` or `src/System.Text.Xml.SourceGeneration`
