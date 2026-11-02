# Delivery plan and evidence policy

Goal: an XML-first equivalent of the .NET 10 System.Text.Json feature set, not a textual JSON-to-XML rename.
Baseline: dotnet/runtime v10.0.8, commit b82454cad0aaaae3db2cf18fbf2cccc36e201ccc.
GitHub issues are the authoritative work tracker. This file explains gates, not a second backlog.

## Stages
1. Research and contract/security decisions; feature mapping and source citations.
2. M1: stream-based object/scalar/collection serialization, frozen options/caches, generated object metadata.
3. Final M1 gate: independent correctness/security review, write tests, run tests, build separately,
   measure warm/cold paths; report exact gaps. Only then commit/push and update issue evidence.
4. [Next design stage](NEXT-DESIGN-STAGE.md): like-for-like JSON-shaped XML source-generation attributes/context (#3),
   ASP.NET Core/CoreWCF adapters (#8), and Utf8XmlWriter/Utf8XmlReader (#9). Review APIs, security,
   compatibility, dependencies and acceptance cases before each implementation; all remain planned.
5. Subsequent parity: async/segmented input, document model and lossless mixed content, constructors,
   polymorphism/references, converter factories, required/nullability contracts, AOT fast paths, schema/DTD policy.
6. Version-scoped W3C conformance harness and full corpus classification; XML1.1 requires its own implementation.
7. Differential/fuzz tests, benchmark regression gates, cross-platform/TFM packaging and compatibility.

## Rules
- No full-spec or high-performance claim from a handful of tests or from using System.Xml.
- Secure default: no DTDs, no resolver, bounded document/entity expansion/depth.
- DTD enablement is explicit and never permits network/file resolution.
- Object binding is not a lossless XML document model.
- No NuGet release, public publication, or paid resources authorized.
- dotnet test/build deferred until functional batch and independent review are complete.
- Tests are runnable offline with installed SDK; downloaded W3C corpus remains unvendored pending license review.
