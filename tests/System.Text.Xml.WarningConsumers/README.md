# Actual consumer compiler diagnostics (#14)

These are **compile-only consumers**, not executed serializers or trimming/AOT support tests.
`NegativeConsumer.cs` extends the retained loop23 corrected47-site matrix by appending the
required generic char-span/context overload: one call to each of 42 serializer overloads, plus
six concrete/interface/composed reflection acquisitions (48 sites total). Historical loop23
remains a 47-site, 41-overload fixture; this current extension does not change its evidence. The unit
`WarningConsumerBindingTests` embeds that source and verifies actual Roslyn symbols cover the
entire current public serializer surface once, plus three genuine constructors/Instance getters.
`expected.json` independently fixes each expected diagnostic line, ID and severity.

Use matching, freshly built Release runtime/generator DLLs. Compiler: SDK10.0.300 `csc.dll`,
launched on runtime10.0.8 with roll-forward disabled. Reference every DLL in the installed
10.0.8/net10.0 reference pack and the selected Core. Use cached ILLink10.0.8's
`analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll`; do not install/download dependencies.

Create a fresh response file per case, using absolute paths and these arguments (one per line):

```text
-nologo
-target:library
-langversion:14
-nullable:enable
-warnaserror
-nostdlib+
-out:"<fresh-output>/Consumer.dll"
-errorlog:"<fresh-output>/diagnostics.sarif",version=2.1
-analyzerconfig:"<fixture>/consumer.globalconfig"
-analyzer:"<cached-ILLink>/ILLink.RoslynAnalyzer.dll"
-r:"<each-reference-pack-DLL>"
-r:"<selected-System.Text.Xml.dll>"
"<fixture>/NegativeConsumer.cs"
```

Launch with `dotnet exec --fx-version 10.0.8 --roll-forward Disable <SDK>/Roslyn/bincore/csc.dll
-noconfig @<fresh-response-file>`, under bounded once-only `stx-workflow capture`.
Negative must exit1 with no DLL and exactly48 IL2026 +48 IL3050 errors. Preserve the failed
compile as an intentional diagnostic check, not successful runtime execution.

For positive, select `PositiveConsumer.cs` and also pass the actual selected current XML generator
as `-analyzer:"<selected-generator-DLL>"`. It defines its own generated model/context, with no
test-assembly reference. Interface/manual/composition/generated metadata lookup and reader/freeze
calls must emit no error/warning diagnostics, exit0 and produce a DLL. They do not call the always-
annotated serializer. For the calibration build, compile NegativeConsumer without either analyzer;
expect zero diagnostics/exit0. Warning absence there is not safety.

Validate every SARIF with jq (installed verification tool, not a library dependency):

```sh
rtk proxy jq -e --slurpfile expected <fixture>/expected.json \
  --arg role current --arg uri <absolute-source-SARIF-URI> \
  -f <fixture>/check-consumer.jq <fresh-output>/diagnostics.sarif
```

Roles: `current`, `positive`, `analysis-disabled`. The checker requires the supported SARIF2.1
shape and rejects malformed results, unexpected source URIs, locations, diagnostic IDs/severity
or missing/extra errors. Retain malformed and mismatched-location negative checks; do not infer
acceptance from aggregate counts or compiler stdout alone. Source/PE/tool hashes and generated
response files belong in the capture evidence. Local byte consistency is not authenticated build
attestation. Broader #14 policy/ABI, global reflection-disable and runtime publish-and-run gates
remain separate; no historical #16 comparison is involved.
