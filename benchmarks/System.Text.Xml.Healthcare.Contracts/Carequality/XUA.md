# Synthetic XUA assertion coverage

[ITI-40 section 3.40.4.1.2](https://profiles.ihe.net/ITI/TF/Volume2/ITI-40.html) allows repeated statements, attributes and values. The independent input in [XuaValueTests](../../../tests/System.Text.Xml.CoreWCF.Tests/XuaValueTests.cs) exercises the subject display name and organization as direct character data, and the subject role and purpose as single HL7 children. The same role occurs in two statements. One display string deliberately spells out that code. Both default and prefixed CE type names must expand to the HL7 namespace.

This is a selected set of unsigned attribute examples. The loopback SOAP 1.2 operation echoes an application header using a local action. The test inspects XML and the bound object graph. It makes no authentication or authorization decision. Signature verification and claims projection after trust checks belong to [#574](https://github.com/ChaseDRedmon/System.Text.Xml/issues/574).

## Fixture migration

`SamlAssertion.AttributeStatements` retains each statement's ordered attribute and value lists. The new string spelling is `<AttributeValue>text</AttributeValue>`. The former nested `Value` element and single-statement shape survive only in [the compatibility test](../../../tests/System.Text.Xml.Integration.Tests/LegacyXuaContext.cs) with its generated fast-read and fast-write assertions. The synthetic Carequality benchmark still uses its historical NHIN home-community attribute, NPI convention and purpose code. Its new XML bytes differ from the earlier benchmark fixture. Recheck wire size and hashes before comparing timings.

`SamlAttributeValueConverter` handles the mutually exclusive text and element choices on the two System.Text.Xml paths. Generated metadata supplies the converter. The stock path uses System.Xml.Serialization annotations. The test checks character data, expanded names, unqualified coding attributes and local namespace bindings independently in both directions. In both coded examples the element itself uses the CE type namespace. A prefix inherited solely for use in a QName string is outside this witness. This narrow projection has no arbitrary child XML or mixed content support. The first reflection SOAP run exposed an adapter issue. Rebuilding metadata for the message namespace dropped the selected converter and rejected direct text. The adapter now carries type and member converters through that rebuild. The standards fixture supports synchronous reads and async writes. Async reads reject custom converters in the streaming engine. A dedicated test checks this limitation while the original DTO retains segmented reads.

Unknown CE types and nested SAML Value elements are rejected by the converter.

Run from the repository root with the repository's pinned SDK `11.0.101` (`net10.0` default, or `EnableNet11Benchmarks=true` for `net11.0`).

```bash
dotnet test tests/System.Text.Xml.CoreWCF.Tests -c Release --filter 'FullyQualifiedName~XuaValueTests|FullyQualifiedName~CarequalitySoap12Tests|FullyQualifiedName~RebuiltConverterTests'
dotnet test tests/System.Text.Xml.Integration.Tests -c Release --filter FullyQualifiedName~CarequalityHealthcareTests
dotnet run --project benchmarks/System.Text.Xml.IntegrationBenchmarks -c Release -- --e2e-verify --suite carequality
```
