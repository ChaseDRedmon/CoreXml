# Converter-owned default comparison (D1-A-C)

## Current-ABI semantic witness

PackageReference-only XML runtime/analyzer consumer. `CurrentCollisionConverter.cs`
is compiled with this app against the current packages; its model/effects preserve
asymmetric default-left equality, the public `IsDefaultValue(object)` name collision
and literal read/write behavior. It is not the historical converter PE and provides
no evidence of current binary compatibility with that PE. `LegacyConverters.cs`
remains excluded from Compile items. There is no old PE Reference;
`LegacyConverterPath` is rejected rather than accepted or silently ignored.

The current entry point takes exactly five arguments: `profile inputCore sha
libraryCommit report`. It checks the supplied Core SHA-256, linked informational
version and runtime. It has no legacy PE input/hash or `legacyInputSha256` report
field. The report scopes results to current-ABI semantics, not old-PE loading.

For a separately authorized gate, publish and execute JIT/fulltrim/NativeAOT using
SDK10.0.300, cleared local-only feed/private caches and runtime10.0.8. The prediction
remains **37 cases / 220 assertions** per image: old-constructor metadata (no
member-owned plan), six genuine comparer shapes, contrary actual options, typed
accessor/predicate/read/required/Text/parallel controls, absent converter/invalid
getter/known scalar and the current-ABI public-name collision witness. The other
36 cases and their inputs/controls are unchanged; the renamed collision case keeps
the same literal checks and effects. This is integrated Core dispatch, NOT research
virtual-interface feasibility. No general AOT, clean-linker, preservation or
arbitrary comparer thread-safety claim; retain warnings. These are predicted counts,
not new execution results. This source-only disposition runs no build, tests,
publish, runtime or PE compilation.

## Historical fixture and ABI disposition

`LegacyConverters.cs` is restored byte-for-byte from actual Git source at
`fee27a6a8b0d8c9f3912dd8eae21b462bf56331d` (also identical at
`9cd404fc9dead7583486dcf902e5b2e7995dc0c5`). Its SHA-256 is
`fa8ec59dfcce55463f481a1cf5e7b76f159c275da8eadfb4c4f032b8934a66ef`.
Its original comment describes the historical procedure: compile independently
against the actual pre-change Core (net10.0/ref10.0.8), AssemblyName
LegacyConverters, retain source/reference/DLL pins and argv, and supply the PE to
the then-current package consumer. That is historical context, not an instruction
to rebuild or inject it into this current project.

The historical overrides use `System.Xml.XmlReader` and `System.Xml.XmlWriter`;
the current `XmlConverter<T>` contract uses `CoreXmlReader` and `CoreXmlWriter`.
This is an intentional source/binary ABI migration, not a type alias or evidence
that an old converter PE loads against current Core. No historical PE is rebuilt,
modified or relabeled. An actual isolated old-loader negative gate is **held and
not executed**; no exact runtime exception is predicted here.

Original deployment evidence remains historical and unchanged: see
[`converter-default-summary.json`](../../docs/evidence/converter-default-summary.json)
and its retained evidence root
`/var/tmp/stx-converter-default-comparison-implementation-next19-epoch1`.
Those original package/old-PE receipts are not replayed, overwritten or promoted
to current-ABI acceptance. The current semantic witness replaces only that case's
purpose in future current-package runs; it does not supersede the historical ABI
contract or its original evidence.
