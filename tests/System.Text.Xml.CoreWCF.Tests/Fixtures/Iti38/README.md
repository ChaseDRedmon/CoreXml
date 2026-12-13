# ITI-38 ObjectRef coverage

The five synthetic XML bodies in this folder are authored independently of the serializers. They use a query response in `urn:oasis:names:tc:ebxml-regrep:xsd:query:3.0`, error details in `urn:oasis:names:tc:ebxml-regrep:xsd:rs:3.0` and registry identities in `urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0`. The `id`, `home`, `status` and registry error attributes are unqualified.

[ITI-38 section 3.38.4](https://profiles.ihe.net/ITI/TF/Volume2/ITI-38.html) and [ITI-18](https://profiles.ihe.net/ITI/TF/Volume2/ITI-18.html) distinguish responding community routing from the initiating gateway's consolidated result. `TwoReferences` shows two results from a gateway serving two synthetic communities. `Consolidated` represents the XDS Affinity Domain Option combining those results with an error in a third community. Use the exact IHE PartialSuccess URI in [TF-3 section 4.2.4.2](https://profiles.ihe.net/ITI/TF/Volume3/ch-4.2.html). `Failure` contains only errors and an empty list. `Empty` is a successful query with zero matches.

[OASIS ebRIM 3.0](https://docs.oasis-open.org/regrep/v3.0/schema/rim.xsd) requires the identity and makes `home` optional in the XML type. Optional slots and `createReplica` are outside this projection. [The query schema](https://docs.oasis-open.org/regrep/v3.0/schema/query.xsd) requires the list even when it has no children. `NoHome` binds the missing value as null. The gateway simulation reports `XDSMissingHomeCommunityId` to its initiator, with the offending element and responding gateway in the context. Its error location is the independently known sending community. The test's choice to discard partial invalid results is local policy.

The SOAP witness sends the independent consolidated response as an inbound SOAP 1.2 message with the ITI-38 response action. The receiving test operation echoes it with a local action to expose exactly what survived dispatch. There is no production federation or callback implementation. The fixture also checks the existing LeafClass default alongside explicit ObjectRef requests.

```bash
dotnet test tests/System.Text.Xml.CoreWCF.Tests -c Release --filter FullyQualifiedName~Iti38RoutingTests
```

To check XML independently, place `query.xsd`, `rim.xsd` and `rs.xsd` from the linked [OASIS release](https://docs.oasis-open.org/regrep/v3.0/schema/rs.xsd) and the [W3C XML namespace schema](https://www.w3.org/2001/xml.xsd) in a directory. The offline verifier checks SHA-256 before compiling the schemas. Run with Python, lxml and that directory as the only argument.

```bash
python3 -I -B tests/System.Text.Xml.CoreWCF.Tests/Fixtures/Iti38/verify.py "$schemas"
```
