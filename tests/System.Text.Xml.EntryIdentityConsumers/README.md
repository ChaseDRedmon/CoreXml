# Packaged entry-identity consumers (#15)

This is a finite **current-analyzer** acceptance fixture, not a historical generator replay.
(Note: while the repository `global.json` pins SDK `11.0.101`, this standalone fixture explicitly
targets the pinned `.NET 10.0.8` / SDK `10.0.300` compiler lane below.)
`Consumer.cs` selects cases through preprocessing; `Lookalikes.cs` defines only the requested
source controls or compiler-input DLLs; `RuntimeWitness.cs` is included only in positive execution
profiles. None is a production dependency or added to the solution as an ordinary consumer project.

`expected.json` enumerates **21 compiler profiles** and **nine runtime profiles**. Each row records
its defines, Core/reference selection, exact error/warning counts, generated source count and
execution eligibility. Add `HAS_CORE` whenever `core` is not `none`.

## Compiler inputs

Build matching Release runtime/analyzer packages first, then extract exactly:

- `System.Text.Xml`: `lib/net10.0/System.Text.Xml.dll`
- `System.Text.Xml.SourceGeneration`: `analyzers/dotnet/cs/System.Text.Xml.SourceGeneration.dll`

Use the installed 167-DLL .NET 10.0.8 reference directory and SDK10.0.300 csc. Every invocation is a
real compiler process, not `GeneratorDriver.RunGeneratorsAndUpdateCompilation`. Execute through
the repository capture tool, with a fresh label/output/generated/SARIF directory per case:

```text
dotnet exec --fx-version 10.0.8 --roll-forward Disable \
  /home/chase/.dotnet/sdk/10.0.300/Roslyn/bincore/csc.dll -noconfig @case.rsp
```

Response-file entries (quote absolute paths; add one `-r:` for each reference DLL):

```text
-nologo
-langversion:14
-nullable:enable
-nostdlib+
-target:library
-out:"FRESH/case.dll"
-errorlog:"FRESH/case.sarif",version=2.1
-generatedfilesout:"FRESH/generated"
-analyzer:"EXTRACTED_ANALYZER_DLL"
-r:"SELECTED_CORE_DLL"
-r:core="SELECTED_CORE_DLL"
-define:HAS_CORE;CASE_DEFINES
"Consumer.cs"
"Lookalikes.cs"
```

Do **not** promote CS0436 to an error: source-shadow controls intentionally expose one compiler
warning. Check exit status, complete SARIF ID/severity counts, generated `*.cs` count and DLL presence
separately. STXG errors prevent actual csc emission, even if an in-process driver's output compilation
could be emitted after separately reporting a generator error.

Prepare four ordinary input DLLs without `/analyzer`, all from `Lookalikes.cs`:

| Input | Defines | Additional references |
|---|---|---|
| `ForeignContracts.dll` | `HAS_CORE;FOREIGN_CONTRACTS` | Core as global/core |
| `Anchor.dll` | `ANCHOR` | none beyond framework |
| `MetadataModels.dll` | `METADATA_MODEL_DEFINITION` | none beyond framework |
| `Forwarder.dll` | `HAS_CORE;FORWARDER` | Core as global/core |

csc accepts one alias per `/reference`; use repeated references to the same file for global and
named availability, rather than a comma-separated alias on one `/reference`.

Case `refs` entries mean: `foreign` uses `-r:foreign="ForeignContracts.dll"`; `anchor` uses the
unused anchor as an extern-alias-only reference; `model` uses global/model aliases for MetadataModels;
`forwarder` uses the forwarder reference; `duplicate` adds a second alias to the **same Core file**.
The missing/incomplete cases omit Core entirely. The extern-alias-only case uses `-r:core=...`
without global availability: generation is expected but global emitted names cannot compile.
For that unsupported profile require CS0234 among compiler errors, no STXG error, no DLL, and retain
the complete observed multiset rather than pretending its preset count is one.

The substitute profile uses a fresh external-bin/obj build of the unchanged Core project with
`-p:AssemblyName=UniqueCompleteXmlRuntime`, and **does not also reference genuine Core**.
It demonstrates documented trusted-reference selection, not publisher authentication or an alternate
supported package. Keep its output isolated from the ordinary build/package.

## Runtime profiles

For rows with `run`, compile as an executable and also include `RuntimeWitness.cs`. Copy only the
selected Core and any needed metadata/control DLLs next to the consumer. Use a net10.0 runtimeconfig
with Microsoft.NETCore.App10.0.8 and `rollForward=Disable`. Execute the actual DLL under the same exact
runtime host with three arguments: selected-Core SHA256, `true` for `configured`/`false` for `general`,
and selected Core assembly name. The driver must also check the reported loaded absolute path.

The witness requires generated metadata association and actual frozen context options, reads literal
XML value17, writes23 and reports loaded Core identity/runtime/configuration. Fake invalid settings
must leave General64/false/false; genuine settings must give23/true/true. Only these positive methods
are executed. Compile-only negatives and foreign base/registration control bodies are not run.

## Maintained check and limits

`EntryConsumerFixtureBindingTests` embeds these sources/manifest and checks the **bound uses** of
source/metadata fake contracts and genuine aliases/FQN, not just their matching display names.
Existing entry tests retain the fuller in-process generator matrix. The external profile's actual
capture argv, generated sources, response files, SARIF, package hashes and runtime outputs are recorded
in the [evidence registry](../../docs/evidence/entry-identity-consumer-proof-summary.json).

No new public API, production fix, parser, performance, broad ABI/IDE/TFM/trim/AOT, or global reflection-
disable claim. #15 remains open for independent acceptance and any residual host/AOT admission.
Historical #16's restricted CS0144 collection comparison is unrelated and must not be replayed here.
