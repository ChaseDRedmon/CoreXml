# Explicit scalar constructor metadata (C0)

Partial #6, related #3/#1/#14. [Settled criterion](https://github.com/ChaseDRedmon/System.Text.Xml/issues/6#issuecomment-6984499622).
This fixture exercises explicit metadata. The [C0-A extension](../System.Text.Xml.AutomaticConstructorDeployment/README.md)
adds bounded automatic discovery and resolver-selected document roots; no `XmlConstructorAttribute`.

```csharp
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using S = System.Text.Xml.XmlSerializer;

var count = new XmlPropertyInfo("count", typeof(int), o => ((Report)o).Count, null, XmlMemberKind.Attribute);
var info = new XmlTypeInfo<Report>("report", null, [count], "", null, null, null, null, null,
    a => new Report((int)a[0]!), [count], [0]);
Report? result = S.Deserialize<Report>("<report count='42'/>", new XmlSerializerOptions(), info);

public sealed class Report(int count) { public int Count { get; } = count; }
```

The long existing `XmlTypeInfo`/`XmlTypeInfo<T>` constructor gains a separate overload appending
`createObjectWithArgs`, `constructorParameters`, `constructorParameterDefaults`. Pass null for the
old zero-argument creator. Old signatures and zero-argument behavior remain. Readonly
`CreateObjectWithArgs`/`ConstructorParameters`/`ConstructorParameterDefaults` describe the active
factory/argument associations; legacy definitions expose null/empty lists.

- The model must be a public visible nonnested nongeneric concrete ordinary class/record-class,
  with 1–32 built-in scalar mapped members and exactly one argument for each member.
- Arguments identify the **same XmlPropertyInfo instances** in the definition, in argument order.
  This is not inference from XML names, CLR property/parameter names, or output `Order` sorting.
  Duplicate/foreign/missing associations and incorrectly typed defaults reject at definition creation.
- Supply typed defaults explicitly. Null is accepted only for reference/nullable members. Missing
  uses that default; present nil/empty/text use existing scalar rules. `XmlRequired` still demands
  occurrence, even when a default exists. No C# nullable/required/optional-constructor facts are inferred.
- Deserialization accepts this exact explicit root definition or the **document-root** definition
  selected by options/resolver/context. Nested constructor plans are unsupported. Legacy
  enclosing-object effects can occur before an unsupported nested plan; no graph-wide preflight.
- Shared XML lookup, expanded names, codecs/converters, unknown/duplicate policies, DTD denial,
  quotas and borrowed-stream ownership remain. Duplicate elements reject before another conversion.
  There is one pass, not reparsing, a DOM or whole-document buffering.
- Complete the object container and required checks, then call the creator once, validate a compatible
  nonnull result, then OnDeserializing and OnDeserialized. **No member setters run.** Writes only use
  ordinary getters/write callbacks; they do not invoke the creator.
- A creator/callback/converter failure is terminal: no alternative constructor, retry or implicit
  disposal of arbitrary values. Earlier converter effects and completed object callbacks can survive
  later document/host failure; this is not transactional rollback or universal exception precedence.
- Each read owns fresh value/seen/argument arrays; a creator can retain its argument array even when
  throwing. It is never pooled, cleared or reused. Sequence structure is snapshotted, but referenced
  defaults and callback state are shallow caller-owned objects and may be shared/mutable.
- The 32-member cap bounds library-owned **slot counts**, not transitive bytes, converter/iterator
  work, total process memory, CPU, output size, sandboxing or thread safety. Existing document quotas
  do not supply those guarantees.

The separate C0-A profile admits automatic lone-public scalar constructor roots and associated
get-only/init properties. Marker attributes, optional/default parameter metadata, fields, inherited/
struct/nested models, remaining setters, populate/reference identity and general trim/AOT remain
excluded. A48's broader C1 proposal is not retrospectively accepted.

## Package-only executable fixture

`ConstructorDeployment.csproj` consumes only the local runtime/analyzer packages (version
`0.0.0-local`), not project references. `Program.cs` defines 16 independently reported inner cases:
explicit typed/untyped string, character/UTF8 spans, borrowed stream, independent expanded-name
wire checks, int/string/bool/nullable/enum/bytes defaults/presence, nil/empty, required/duplicate/
converter/malformed/DTD/unknown failures, retained throwing arrays, callbacks, and owned source IO.
The first model creation is a read through the supplied closed typed factory, not a caller model
initializer or blanket preservation workaround. Those typed delegate/type references are still
rooting inputs, not evidence of preservation necessity/sufficiency for arbitrary graphs.

Use a fresh external output/cache/feed per profile. From this repository (SDK 10.0.300), restore
against an explicit local-only feed containing both verified packages and the installed 10.0.8
runtime/linker/compiler archives, then publish without restore:

```sh
dotnet restore tests/System.Text.Xml.ConstructorDeployment/ConstructorDeployment.csproj --configfile /absolute/local-only/NuGet.Config -r linux-x64
dotnet publish tests/System.Text.Xml.ConstructorDeployment/ConstructorDeployment.csproj --no-restore -c Release -r linux-x64 --self-contained false -o /absolute/fresh/jit
dotnet exec --fx-version 10.0.8 --roll-forward Disable /absolute/fresh/jit/ConstructorDeployment.dll jit /absolute/package/System.Text.Xml.dll INPUT_CORE_SHA256 PACKAGE_COMMIT /absolute/fresh/report.json
```

For full trimming use self-contained `PublishTrimmed=true`, `TrimMode=full`; for NativeAOT add
`PublishAot=true`. Restore with the same properties and use fresh outputs; execute each produced
apphost directly with the same five arguments (`fulltrim` or `aot` profile name). Execution verifies
runtime 10.0.8 and package Core hash/informational commit, and reports actual dynamic-code flags.
Do not reuse a failed producer/output directory. Raw linker/native warnings are evidence, not
clean-linker approval. The fixture is 16 inner cases per process, not 16 additional xUnit tests.
Actual acceptance belongs to the matching PR/issue's captured committed-package runs, not this
runnable recipe or historical different images. No package publication is performed.
