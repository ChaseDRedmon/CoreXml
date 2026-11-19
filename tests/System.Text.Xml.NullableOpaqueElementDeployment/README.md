# Nullable opaque Element packaged-generator consumer

D1-A-G-N, criterion [#3/7016185910](https://github.com/ChaseDRedmon/System.Text.Xml/issues/3#issuecomment-7016185910).
Uses only local runtime/analyzer PackageReferences; compile ImportedModels.cs independently against the same Core and pass `-p:ImportedModelPath=/absolute/ImportedModels.dll`. It is excluded from SDK Compile. The actual analyzer must generate two Default/Metadata contexts; no copied generated sources.

Run Release JIT with .NET10.0.8/roll-forward Disable and publish+execute full-trim and NativeAOT separately. The coordinator captures exact commands, inputs, raw warnings, package caches/images and assertions in its fresh external evidence root. Inherits ordinary compiler warnings-as-errors; IL2026/IL3050 and linker warnings remain visible under the existing retention policy, not suppressed or claimed harmless.

Covers declared T? converter authority (not T), nullable null/default/nil/boxing, ordinary/required/readonly/flow/inherited/child/callback/imported models, source+PE metadata, actual options, first converter/copies, independent wires/reads/absence/duplicates, exact owned faults, DTD/quota and borrowed UTF8 streams, and bounded independent concurrent values. No underlying equality/new struct constructor on nullable default checks. No T or T? TypeInfo/typed plan/new runtime API. Limited fixture evidence, not general AOT, clean linker, preservation, conformance or arbitrary converter thread safety.
