# Automatic flat scalar constructor roots (C0-A)

Partial #6/#3/#1/#14. [Criterion and explicit old-oracle migration](https://github.com/ChaseDRedmon/System.Text.Xml/issues/6#issuecomment-6986706804).
No new public API or `XmlConstructorAttribute` is introduced. Existing C0 metadata/factory/storage is reused.

```csharp
using System.Text.Xml;
using System.Text.Xml.Serialization;
using S = System.Text.Xml.XmlSerializer;

Report? reflected = S.Deserialize<Report>("<report count='42'/>");
Report? generated = S.Deserialize<Report>("<report count='42'/>", ReportContext.Default);

[XmlRoot("report")]
public sealed record Report([property: XmlAttribute("count")] int Count);
[XmlSerializable(typeof(Report))]
public partial class ReportContext : XmlSerializerContext;
```

## Contract

- Existing public parameterless construction wins; its callbacks, optional get-only behavior and
  reflection invocation wrapping remain. Explicit zero-argument factories are not rediscovered.
- Otherwise the automatic profile requires a public visible nonnested nongeneric concrete ordinary
  class/record-class deriving directly from object, with exactly one public constructor and 1–32
  by-value arguments. No optional/default/params/ref/in/out/vararg parameters or obsolete-error
  constructor, C# required members, fields, inheritance, nonscalar or unassociated members.
- Every mapped public readable nonstatic/nonindexer/nonignored property is a built-in scalar and
  maps once to a parameter by **OrdinalIgnoreCase CLR property name and exact CLR type**. An XML
  alias/namespace/output Order/case option does not supply CLR identity. Multiple matches reject;
  no first-wins or best-match constructor selection. Foreign serializer attributes do not opt in.
- All bound setters are suppressed, including public setters. Associated get-only and positional
  record init properties are supported. Missing arguments use true `default(T)`; explicit nil,
  empty/text and `XmlRequired` occurrence retain existing codecs/presence. Reference annotations
  are not enforced and optional constructor defaults are not inferred.
- Reflection uses one cached `ConstructorInvoker` for the selected definition and its explicit
  Span overload; generated Default/Metadata contexts emit a typed closed constructor call through
  the existing C0 metadata overload. A new profile requires that exact callable Core signature and
  global type bindings. Missing/shadowed surfaces reject STXG002, not reflection rescue.
- Existing options/context routes now accept the selected **document-root** parameterized definition;
  explicit root definitions still take precedence. Converter-first paths do not discover an unselected
  constructor. Root lookup already validates/caches the definition before argument conversion.
- Nested constructor plans are **not enabled**. Generated constructor-bound ordinary/collection
  descendants reject STXG002. Reflection/manual legacy parents may have effects before encountering
  an unsupported child; this is not A48 C1 graph-wide preflight or rollback.
- The shared one-pass reader gathers/validates required presence before one constructor attempt,
  result check, OnDeserializing and OnDeserialized. Exact user constructor exceptions are not newly
  wrapped; constructor stack frames can be inlined/omitted by the BCL invoker. Successful hooks may
  precede a later document/host error. No retry, alternate constructor or implicit value disposal.
- C0's fresh unpooled argument arrays and 32-slot caps remain. Raw metadata enumeration, transitive
  memory/work, arbitrary callbacks/converters/default captures and total process memory are not
  bounded or sandboxed. No general thread-safety, performance, async/cancellation or physical budget claim.

The full A48 C1 proposal, XmlConstructor, optional/default/nullable parameter DTOs, nested/remaining-member
plans and recursive graph/frame/stage-byte budgets remain deferred. Production uses System.Xml.
Pinned .NET10 inventory sentinels are not rewritten. Existing PR68 manual fixture Program/project remain
unchanged; one historical resolver-root negative Fact is deliberately migrated under the linked criterion,
with exact-span recovery of its whole previous fixture and no identity retirement.

## Package-only executable

`Program.cs` consumes matching local Core/analyzer packages, uses generated-only Default and Metadata
contexts, and reports **16 inner cases per process** (not xUnit identities). It exercises read-first scalar
roots/CLR aliases, records/init/text, options/context/metadata/transports, independent expanded-name wire,
missing/default/nil/required, duplicate-before-converter, malformed/DTD/unknown, owned constructor/source
faults and borrowed streams. Model initializers or blanket caller preservation attributes are not used
to rescue missing generated construction. Closed typed constructor/type references are intended rooting
inputs, not preservation necessity/sufficiency or general reflection-disable proof. Reflection discovery's
common-profile claim is JIT only, verified separately; no reflection trim/AOT preservation guarantee.

Use a fresh external feed/cache/output for each profile and the repository SDK10.0.300. Restore the
project against an explicit local-only feed containing both verified packages and the installed10.0.8
runtime/linker/compiler archives. Restore and publish with the same properties; publish without restore.
For JIT, set RuntimeIdentifier=linux-x64 and SelfContained=false, then run:

```sh
dotnet exec --fx-version 10.0.8 --roll-forward Disable /absolute/fresh/AutomaticConstructorDeployment.dll jit /absolute/package/System.Text.Xml.dll INPUT_CORE_SHA256 PACKAGE_COMMIT /absolute/fresh/report.json
```

Full trimming uses SelfContained=true, PublishTrimmed=true, TrimMode=full. NativeAOT also sets
PublishAot=true. Execute those apphosts directly with the same five arguments and `fulltrim`/`aot`
profile name. Each verifies runtime10.0.8, package Core input hash and linked informational commit,
and reports actual dynamic-code flags and failures. Retain raw publish warnings; passing these finite
images is not clean-linker/general AOT/host/ABI acceptance. Do not replay an existing producer/output.
Actual verification belongs to the matching committed-tree/package captures linked from the PR/issue,
not this runnable recipe or a historical different package. No publication is performed.
