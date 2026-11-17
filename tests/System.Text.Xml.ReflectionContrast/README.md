# Paired caller-preservation witness (#14)

One source graph, two compilations: `StxPreserveGraph=false|true`. The only source conditionals
change the printed marker and five caller `DynamicDependency` roots. There is no XML source-generator
or generated metadata reference. The preserved graph is finite: Envelope, Leaf and its exact
List/Dictionary/array types. This is neither arbitrary-graph support nor global reflection disable.

Build the selected Core first. For every variant/profile supply the same absolute
`StxRuntimeAssembly`, and separate fresh absolute `BaseIntermediateOutputPath`, `OutputPath`
and `PublishDir` outside the source tree. Record source and selected-DLL hashes before/after;
producer consistency is not authenticated source-to-native attestation.

Use an explicit NuGet.Config with `<packageSources><clear /></packageSources>`, NuGetAudit=false
and cached .NET10.0.8 dependencies only. A missing dependency is a profile blocker, not permission
to download/install or switch runtimes. Disable telemetry/workload notifications and first-run
certificate generation. ILLink's servicing-prerelease host may need tool-only
DOTNET_ROLL_FORWARD=LatestPatch; never edit cached tools. Consumer launches separately pin10.0.8
and assert dynamic-code mode. These SDK controls are not OS-level network isolation.

For each variant restore then publish with identical properties and `--no-restore` on publish:

| Profile | Properties | Launch |
|---|---|---|
| JIT | RuntimeIdentifier=linux-x64, SelfContained=false | `dotnet --fx-version 10.0.8 --roll-forward Disable <publish>/System.Text.Xml.ReflectionContrast.dll jit ROUTE` |
| full-trimmed | RuntimeIdentifier=linux-x64, SelfContained=true, PublishTrimmed=true, TrimMode=full | `<publish>/System.Text.Xml.ReflectionContrast jit ROUTE` |
| NativeAOT | RuntimeIdentifier=linux-x64, SelfContained=true, PublishAot=true | `<publish>/System.Text.Xml.ReflectionContrast aot ROUTE` |

Use once-only bounded `stx-workflow capture` labels for restores, publishes and **each execution**.
Run seven routes per image: `reflection-new`, `reflection-instance`, `reflection-interface-new`,
`reflection-interface-instance`, `reflection-composed-new`, `reflection-composed-instance`,
`missing-contract`. Six images mean42 processes, not42 xUnit identities. A successful publish is
not an executed test. Each process checks metadata, factories, independent literal XML, values
and rewrite before printing PASS. Exit1 is a failure and remains a failure, even for an explicitly
unsupported unpreserved image. Do not predict or relabel the outcome based on variant name.

`missing-contract` only proves that an explicitly configured empty resolver does not gain implicit
object reflection fallback. It accepts only the exact expected Envelope missing-contract error,
not arbitrary NotSupportedException. It does not disable reflective collection construction or
all XML/global reflection. Warnings remain visible; their allowance is not clean linker acceptance.

Any A/B difference explains **this** newly controlled graph only. Historical V2's six NativeAOT
failures and loop57's twelve object/eighteen collection successes are different source/producer
and preservation epochs. Preserve their raw failures and do not claim that this contrast proves
the historical cause. No production change, package compatibility, full conformance or performance
claim is made by this fixture.
