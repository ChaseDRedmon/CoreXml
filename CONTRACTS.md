# System.Text.Xml contracts (historical README)

> **Historical document.** This file preserves the complete former root README verbatim, with all
> relative links intact and historical evidence labeled. It is retained for its engineering
> contracts, branch scopes and evidence anchors; several inbound documentation links still point at
> the section headings preserved below.
>
> The current consumer-facing entry point is [README.md](README.md); user guides live in
> [docs/GETTING-STARTED.md](docs/GETTING-STARTED.md) and [docs/FEATURE-GUIDE.md](docs/FEATURE-GUIDE.md).

<!-- Anchor-preservation note: headings below keep their original text so links such as
../README.md#p2-bounded-async-streaming-and-deployment continue to resolve against this file. -->

---

# System.Text.Xml

**Experimental, independent .NET library. Not a Microsoft product, and not a complete
System.Text.Json-for-XML implementation yet.** The requested full parity/conformance goal is
tracked in [GitHub issues](https://github.com/ChaseDRedmon/System.Text.Xml/issues).

Implemented foundation: string/UTF-8/stream serialization, XML scalar values, public-property
contracts, namespace-aware elements/attributes, text-only contracts, arrays/lists/linked-lists/sets/queues/stacks/concurrent-queues/concurrent-stacks/string-key
dictionaries, custom element converters, cached frozen options and generated object metadata.

`WriteIndented` adds layout only inside serializer-known element-only content. `IndentCharacter`
accepts space/tab, `IndentSize` accepts 0–127, and `NewLine` accepts LF/CRLF (not null); defaults are
space, 2 and `Environment.NewLine`. Width zero still adds newlines. Runtime setters validate even
in compact mode, with frozen-options rejection first. Generated defaults support the same controls;
omitted settings emit nothing, and explicit invalid/null constants report STXG005.
Layout respects effective `xml:space="preserve"` and does not format inside converters, scalar/nil
or Text hosts. Converters receive the owned `CoreXmlWriter` with `Settings.Indent=false`; actual
operation options control layout. Caller-data escaping is unchanged. This is not arbitrary
mixed-content pretty-printing.

Core, its reader and writer, and source-generated application code use owned XML contracts and
engines rather than Microsoft `System.Xml`. `XmlSerializerOptions.XmlEdition` selects XML 1.0
Fourth or Fifth Edition (Fifth is the default). External XML resources remain unsupported;
this is a bounded profile, not full-spec conformance. The historical System.Xml comparison and
W3C corpus observations remain in [conformance](docs/CONFORMANCE.md). See the
[independence and qualification tracker](https://github.com/ChaseDRedmon/System.Text.Xml/issues/4).

[Bounded UTF-8 token APIs](docs/UTF8-TOKENS.md) are implemented in Core and exercised by a
[package-only consumer](samples/Utf8TokenPackageConsumer/). Their separate API surface,
ownership/security contracts and a proposed performance protocol (95%/1.20×/80% are targets,
not acceptance promises) do not replace serializer transport.

## P2: bounded async streaming and deployment

P2 adds async scalar reads, pull-based scalar-list enumeration and flat-object
writes, now using the owned XML engines. For example, with caller-owned streams and token:

```csharp
using Serializer = System.Text.Xml.XmlSerializer;

int value = await Serializer.DeserializeAsync<int>(scalarInput, cancellationToken: token);
await foreach (var item in Serializer.DeserializeAsyncEnumerable<int>(
    listInput, cancellationToken: token))
    Console.WriteLine(item);
await Serializer.SerializeAsync(output, new Message { Id = 42, Text = "Tea & coffee" },
    cancellationToken: token);

public sealed class Message
{
    public int Id { get; set; }
    public string? Text { get; set; }
}
```

Reads accept built-in scalars only, without custom converters; enumeration reads
one List document, not arbitrary XML fragments. Both require DTDs disabled and
positive finite document/entity character quotas. Writes accept ordinary flat class
contracts with string, int, bool and nullable int/bool members; no nested objects,
collections, custom converters or polymorphic dispatch. An explicit write overload
takes actual options plus `XmlTypeInfo<T>`; no context async overload is provided.
Actual operation options remain authoritative and freeze on preparation; explicit
root metadata does not transfer ownership of its source context's options.
Unsupported async contracts reject before model/transport effects, but preparation
can freeze options; pre-canceled calls do not promise unchanged options.

Streams remain open at their current, possibly read-ahead offsets. Enumeration is
cold, single-use and rejects overlapping operations; full completion validates EOF,
but early disposal does not drain or validate the tail. Cancellation awaits pending
transport work, including transports that ignore cancellation; it is not immediate
interruption. Transport async implementations determine nonblocking behavior.
Failure/cancellation can retain model effects or partial output; there is no rollback,
source-byte/total-memory bound, concurrent-stream safety or hosted HTTP/SOAP adapter.

Set `System.Text.Xml.Serialization.EnableReflectionContractDiscovery` through
runtime configuration or `AppContext.SetSwitch` **before the first built-in
reflection-discovery policy use**. Absent/true permits discovery; false rejects it.
The value is process-latched at that first policy use, not reset per options or
operation. It covers implicit discovery and direct/interface/composed built-in
reflection resolver paths, not all reflection in the process. Generated/explicit
metadata remains usable; configured misses do not fall back to reflection.

Historical P2 local evidence: 4,150 tests (53 new), separate Release build 0 warnings/0 errors;
nine finite JIT/full-trim/NativeAOT switch-profile executions, exactly 21 markers
each. Raw warning records per profile are 0/91/176 respectively: **not warning-clean
or general trim/AOT support**. See the [exact handoff](docs/VERIFICATION.md#p2-streaming-and-deployment-handoff).
This historical P2 evidence does not describe final independence qualification or public distribution.

## Build and verify

Run from this repository, so global.json selects SDK 10.0.300:

```sh
dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release
dotnet build System.Text.Xml.slnx -c Release
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- 100000
```

Runtime and generator have no added NuGet dependencies. Tests use xUnit and the SDK's Roslyn assemblies.
Target: net10.0. The generator requires a compatible compiler host, not merely a .NET 10 SDK.
In the [retained local-package compiler probe](https://github.com/ChaseDRedmon/System.Text.Xml/issues/3#issuecomment-6963828635),
Roslyn 5.6 from SDK 10.0.300 accepted the analyzer and the generated consumer ran; Roslyn 5.0
from SDK 10.0.108 rejected that analyzer with CS9057. Both compiler binaries ran explicitly on
runtime 10.0.8. These direct compiler probes establish neither an exact minimum nor normal
SDK/MSBuild/IDE-host certification.

Source-project references and local runtime/analyzer packages are supported within the recorded
verification scope; broader compiler/IDE-host, cross-TFM, trimming and NativeAOT qualification
and public publication remain open.
GitHub verification is manual-dispatch only; no hosted workflows or paid services were run.

## Local .NET 10 preview candidate

The [P0 milestone](https://github.com/ChaseDRedmon/System.Text.Xml/milestone/2)
aims to deliver matching local packages `System.Text.Xml` and
`System.Text.Xml.SourceGeneration` at **0.1.0-preview.1**. This version is reserved
for private, unsigned release-candidate artifacts. Use only matching artifacts with
actual package and external-consumer acceptance evidence in
[#113](https://github.com/ChaseDRedmon/System.Text.Xml/issues/113).
It is not a published NuGet release.

To prepare the candidate from reviewed source, use SDK 10.0.300. Restore/build
both production projects for Release with the same
`-p:Version=0.1.0-preview.1 -p:PackageVersion=0.1.0-preview.1` properties,
then pass `--package-version 0.1.0-preview.1` to the existing
`verify-packages` workflow. See the [workflow instructions](tools/stx-workflow/README.md)
for the clean build, local feed, and package configuration checks. Do not
pack an image previously compiled at another version.

For an external net10.0 console app (no project references), copy the actual
matching packages into a private local feed and configure NuGet explicitly:

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="preview-local" value="/absolute/path/to/local-feed" />
  </packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
</configuration>
```

Use `System.Text.Xml` alone for cached reflection on JIT. Add the matching
analyzer only when using generated contracts:

```xml
<ItemGroup>
  <PackageReference Include="System.Text.Xml" Version="[0.1.0-preview.1]" />
  <!-- Explicit source generation only: -->
  <PackageReference Include="System.Text.Xml.SourceGeneration"
                    Version="[0.1.0-preview.1]" PrivateAssets="all" />
</ItemGroup>
```

Restore with `dotnet restore --configfile NuGet.Config --packages /absolute/path/to/fresh-cache`.
Using the `Order` model and `OrderContext` below, reflection and explicit generation are
separate entry routes (omit the context declaration and reference in a reflection-only app):

```csharp
// Reflection (JIT), Core only:
string xml = Serializer.Serialize(new Order { Id = 42, Product = "Tea & coffee" });
Order? order = Serializer.Deserialize<Order>(xml);

// Generated contract (Core + analyzer):
Order? generated = Serializer.Deserialize<Order>(xml, OrderContext.Default);
string generatedXml = Serializer.Serialize(generated, OrderContext.Default);
```

Supported preview scope is synchronous typed object binding: ordinary
public-settable objects, nested object values, supported collections, string,
UTF-8 and borrowed-stream input/output, explicit namespace-aware mappings,
and XML escaping. Namespaces are matched by expanded name; collection Items
and dictionary Entry/Value are structural XML names. Missing ordinary members
retain constructor state, present empty strings are empty, and supported
nullable elements use `xsi:nil`. Borrowed streams remain open; partial I/O
and user effects are not rolled back. DTD processing is disabled by default
and external resolution is not enabled; see the documented security policy.

Document-byte reads use UTF-8/UTF-16 by default. For documents declaring
ISO-8859-1 or Windows-1252, opt in with the same frozen options used by the
reader and serializer:

```csharp
var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
using var reader = options.CreateReader(inputStream);
```

The additional declaration names are `iso-8859-1`, `latin1`, `windows-1252`
and `cp1252` (case-insensitive). This setting applies to document-byte reads,
not decoded text, UTF-8 token APIs or the writer; it does not enable arbitrary
encoding providers or change resource admission or quotas.

Use the [external consumer fixtures](tests/System.Text.Xml.PreviewConsumers/README.md)
for independent XML literals, namespaces, attributes, collections, nulls and
failure/ownership checks. The preview verification profile is SDK 10.0.300,
net10.0/runtime 10.0.8, Linux x64, with finite explicit generated Default and
Metadata JIT/full-trim/NativeAOT execution; actual results are recorded in #113. Reflection discovery is JIT-only.
Successful finite deployment checks do not imply general trim/AOT safety or
warning-free publishing. Other compiler/IDE/TFM/OS combinations are unqualified.

Not part of P0: genuine async/segmented streaming and hosted HTTP/SOAP adapters,
weakly typed/polymorphic and reference-preserving graphs, lossless XML or
System.Xml.Serialization wire compatibility, full XML edition conformance,
System.Xml backend replacement, or performance targets. The separately tracked
capabilities and broader contract exclusions below remain open. Distribution
license, public signing and publication require separate authorization.

## Local package verification

Requires Rust 1.93 or newer, a Unix host, and the repository-pinned .NET SDK. Build the reusable
workflow tool once; it invokes `dotnet` directly, without Python or RTK. Rust dependencies are
locked separately from the .NET projects; neither library package gains a NuGet dependency.

After the Release build, verify the two packages without publishing them:

```sh
cargo test --locked --release --manifest-path tools/stx-workflow/Cargo.toml
tools/stx-workflow/target/release/stx-workflow verify-packages artifacts/package-check
```

The evidence directory must not already exist. The check packs existing outputs from the selected
configuration (Release by default) with `--no-build --no-restore`, using verification-only version `0.0.0-local` by default. It restores a separate consumer
outside the checkout from a local feed into a fresh package cache, runs generated/reflection and security
checks plus generated case-insensitive defaults against contrary supplied/explicit options, and verifies
missing-analyzer and generator-diagnostic controls. Outputs are retained, not deleted.
This is local SDK 10.0.300/net10.0 acceptance, not a minimum compiler/IDE-host or AOT guarantee.
Verification consumer apps pin runtime 10.0.8 with roll-forward disabled; package users' runtime policy
is unchanged. The manual workflow is configured for both package configurations and both consumer
configurations; this configuration is not hosted-CI execution or acceptance.

To check Debug package DLLs, build those outputs first and use a separate evidence directory:

```sh
dotnet build System.Text.Xml.slnx -c Debug --no-restore
tools/stx-workflow/target/release/stx-workflow verify-packages artifacts/package-check-debug --configuration Debug
```

`--configuration` selects package inputs; `--consumer-configuration` independently selects the external
consumer build/run configuration. Both accept only Release or Debug and default to Release. To also run
a Debug consumer, append `--consumer-configuration Debug`. The check never builds or falls back to other package DLLs.

Both packages embed this file through NuGet's native readme metadata. The check requires exactly one
root `README.md` with bytes equal to this file, not rendered-link or complete release-metadata approval.

See [workflow tools](tools/stx-workflow/README.md) for reusable capture, corpus download, inventory,
and historical-source archival commands. Historical verification records are not rewritten or replayed
by the tooling migration; archive relocation does not recertify their original results.

The consumer uses both package references (configure the local feed explicitly):

```xml
<PackageReference Include="System.Text.Xml" Version="0.0.0-local" />
<PackageReference Include="System.Text.Xml.SourceGeneration" Version="0.0.0-local" PrivateAssets="all" />
```

The runtime package supplies `lib/net10.0`; the separate generator package's only executable asset is
its analyzer DLL under `analyzers/dotnet/cs`. It does not bundle Roslyn or add a runtime dependency. The generator
must be referenced explicitly; the runtime package alone does not enable source generation.

Generator entry contracts come from the unique referenced assembly defining the public
`System.Text.Xml.XmlSerializer` API. Registration/settings attributes and the direct context base
must match that assembly's symbols, not just their names. Source-owned shadows and forwarding
facades are not anchors. Missing contracts or multiple defining anchors disable generation for the
compilation, even if an additional anchor is unused. References are trusted dependencies, not
cryptographically authenticated publishers; a unique complete unsigned substitute is not detected.
C# aliases and fully qualified genuine contracts are supported. Core must also be globally available
because emitted runtime names use `global::System.Text.Xml`; extern-alias-only Core is not supported.
[Generated binding preflight](docs/evidence/generated-core-binding-summary.json) rejects misbound model,
metadata and emitted lifecycle-interface names with STXG002 before producing that context's source.
Misbound generated options/default-policy names use STXG001. Unused hiders and healthy sibling contexts
remain supported; this does not authenticate dependencies or guarantee arbitrary consumer compilation.

Supported generic collection definitions are matched by symbol identity against the consumer's
referenced assemblies, excluding source declarations—not displayed type names. Core reference assemblies
can omit private framework dependencies, so this lookup is independent of Core's bound dependencies.
Forwarders to the same public non-error definition are deduplicated; missing or multiple distinct
definitions do not confer collection identity. An unused foreign duplicate also denies genuine collection
recognition. References are trusted inputs, not authenticated publishers; a unique substitute without the
genuine definition is not detected. The closed collection whitelist includes direct declared
HashSet<T>/ISet<T>/SortedSet<T>/Queue<T>/Stack<T>/ConcurrentQueue<T>/ConcurrentStack<T>/LinkedList<T> and generated members declared as System.Collections.ObjectModel.Collection<T> or System.Collections.ObjectModel.ObservableCollection<T>; string-key dictionary and genuine enumerable guards remain.
Ordinary genuine aliases/FQN remain supported. A recognized collection's emitted declared type and
closed concrete preservation target must bind to the expected symbols in the consumer compilation.
Unavailable or rebound global names (including genuine interfaces combined with source-owned List/Dictionary
shadows) reject the entire context with STXG002; preservation is never silently omitted or redirected.
Extern-alias-only framework-name emission is not supported.

## P1 / M3 branch contracts (source and test source)

At `ffeed018`, the following bounded contracts exist on this branch. They are
**not P0 package promises**. Separate P1 package and deployment checks cover the finite models below; their warnings and exclusions are recorded in the verification checkpoint.
See [verification](docs/VERIFICATION.md) and the
[source-only consumer witness](tests/System.Text.Xml.EverydayTypedDeployment/README.md).

- **#107:** unmarked actual public-zero scalar INIT hierarchies, 1–32 total mapped
  public writable scalars and at least one INIT; public nonnested nongeneric
  non-hiding class chains, no C# required members. Generated Default/Metadata
  requires every nonobject class source-backed; reflection is JIT-only.
  INIT slots run in global Ordinal CLR-name order with typed defaults before
  OnDeserializing; missing ordinary setters retain state. Overrides/hiders,
  marked-zero INIT and imported generated hierarchies remain excluded.
- **#117:** flat source-only NoSets actual-public-zero INIT plans additionally
  admit mapped public C# required ordinary SET members. Required presence is checked
  before activation; INIT and required SET run once in the creator suffix before
  OnDeserializing, without setter replay. Optional ordinary setters remain
  present-only after that callback. No reflection/PE required-zero or required hierarchy.
- **#118:** register `XmlConverterFactory` in `options.Converters`; first matching
  registration wins for the exact declared type. CreateConverter receives actual
  frozen options and must return a nonfactory converter for that exact type.
  Null/wrong/factory results reject without fallback; failures retry. Concurrent cold
  lookups may invoke factories more than once, publishing one winner per options/type.
  Copies share registrations, not results; no automatic Nullable adaptation.
- **#119:** `[XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)]` on a
  `List<int>` Element property appends into an existing exact list, including
  getter-only properties. Ordinary reference owners with parameterless activation
  only; no gathered constructor plan or selected list converter. Missing/empty adds
  nothing; nil/null backing rejects. Partial appends survive failure; no rollback.
- **#120:** `new XmlSerializerOptions { IgnoreReferenceCycles = true }` writes
  active-path reference cycles as `xsi:nil`, not omission. Default is rejection.
  Shared noncyclic references serialize again; no IDs, identity preservation,
  read-side graph reconstruction, depth bypass or converter-internal graph handling.
- **#121:** decorate explicit base metadata with
  `baseInfo.WithDerivedTypes([new("dog", dogInfo)])` for root-only allowlisted
  dispatch. The base root name is retained; the discriminator is attribute
  `{urn:system-text-xml:polymorphism:v1}type`, e.g.
  `<animal xmlns:p="urn:system-text-xml:polymorphism:v1" p:type="dog"><age>8</age></animal>`.
  Unknown tokens/unregistered runtime types reject; no CLR-name loading, nested
  dispatch, implicit derived truncation or selected-derived-converter fallback.
- **#122:** `[XmlElement("n")] public int Number;` opts a field into flat ordinary
  parameterless class contracts in reflection/current generation. Only declared
  public writable nonvolatile nonrequired scalar fields; unannotated fields stay
  ignored. No field Attribute/Text, collection fields, inherited-field or constructor binding.
- **#123:** `[XmlSerializable(typeof(Point), StructuralStruct = true)]` explicitly
  generates a public top-level mutable nongeneric struct with implicit construction
  and ordinary public read/write scalar properties. Setters mutate one retained box,
  so multiple assignments survive. No reflection parity, record/readonly/ref-like
  structs, custom constructors, mapped fields, INIT/required/populate, callbacks,
  nested/collection property graphs or general struct/AOT admission.
  This is separate from converter-owned opaque struct leaves.

## Use

Alternatively, reference src/System.Text.Xml/System.Text.Xml.csproj. To enable generation, also add:

```xml
<ProjectReference Include="path/to/System.Text.Xml.SourceGeneration.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

```csharp
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Serializer = System.Text.Xml.XmlSerializer;

var options = new XmlSerializerOptions { TypeInfoResolver = new OrderContext() };
string xml = Serializer.Serialize(new Order { Id = 42, Product = "Tea & coffee" }, options);
Order? order = Serializer.Deserialize<Order>(xml, options);

// Without TypeInfoResolver, the default is cached reflection contracts.
byte[] utf8 = Serializer.SerializeToUtf8Bytes(order, options);

[XmlRoot("order", Namespace = "urn:orders")]
public class Order
{
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("product", Namespace = "urn:orders")] public string Product { get; set; } = "";
}

[XmlSerializable(typeof(Order))]
public partial class OrderContext : XmlSerializerContext;
```

Own mapping attributes live in System.Text.Xml.Serialization; they are NOT
System.Xml.Serialization attributes and do not imply compatibility with that serializer's wire format.
Element namespaces default to empty, not to the root namespace.

Explicit root metadata can create a scalar immutable object through one argument-array factory:
see [the bounded constructor contract and example](tests/System.Text.Xml.ConstructorDeployment/README.md).
This C0 subset requires a public nonnested nongeneric ordinary class and 1–32 scalar members,
explicitly associated with factory arguments/defaults or remaining writable scalar members.
Required presence is checked before creation; bound setters never run. The [C0-R extension](tests/System.Text.Xml.RemainingConstructorDeployment/README.md)
assigns present unbound members in read order after creation and OnDeserializing; absent members retain constructor state. The [C0-A discovery subset](tests/System.Text.Xml.AutomaticConstructorDeployment/README.md)
also supports normal reflection/generated reads for flat roots with a lone public by-value constructor,
scalar arguments matched by CLR name and exact type; remaining scalar properties require ordinary public setters. The [C0-D extension](tests/System.Text.Xml.OptionalConstructorDeployment/README.md)
adds declared optional scalar defaults, preserving typed enum/decimal/floating values; absent is not nil/empty
and XmlRequired still requires occurrence. Optional-without-default and nonoptional CLR default metadata
are outside the common profile. Public parameterless construction still wins unless a genuine
[XmlConstructor](tests/System.Text.Xml.ConstructorMarkerDeployment/README.md) selects another public instance
constructor. Argument constructors still require the flat scalar profile; invalid/nonpublic/conflicting
markers fail without fallback. The [C0-H hierarchy subset](tests/System.Text.Xml.InheritedConstructorDeployment/README.md)
adds non-hiding public nongeneric class chains with inherited scalar properties. Generated inherited
argument plans require source-backed symbols for every class; PE-only inherited roots/bases and
property overrides/hiders remain unsupported. Legacy public0 and flat imported models are unchanged.
The [C0-I initializer subset](tests/System.Text.Xml.InitOnlyConstructorDeployment/README.md) appends public
init-only scalar members to the existing logical creator vector. Initializers run in Ordinal CLR-name
order before OnDeserializing, using typed default(T) on absence (overwriting model seeds); ordinary
remaining setters retain present-only/read-order behavior after the callback. C0-I adds no metadata
API or public-zero admission. The [#102 zero-real-prefix extension](docs/evidence/zero-prefix-init-summary.json)
extends the existing creator to root-only unmarked actual public-zero scalar INIT plans without
C# required members: public nonnested nongeneric flat classes, 1–32 mapped scalars, all publicly
writable by SET/INIT and at least one INIT. Source and flat imported models are supported;
public zero wins over unmarked argument overloads. [PR111](https://github.com/ChaseDRedmon/System.Text.Xml/pull/111)
delivered this bounded profile, including finite generated JIT/full-trim/NativeAOT publish-and-execute
acceptance; see [verification](docs/VERIFICATION.md) for warning qualifications.
Marked zero stays legacy, including INIT rejection; #102 adds no required-member, hierarchy or
nested-plan expansion. Reflection discovery remains JIT-only; no general trim/AOT support is implied.
The [#106 source-only NoSets extension](https://github.com/ChaseDRedmon/System.Text.Xml/issues/106)
adds required INIT to that flat 1–32-scalar actual-zero profile in generated Default/Metadata only.
Every C# required member must be an included public-get/public-INIT scalar; selected genuine or
foreign same-full-name SetsRequiredMembers markers exclude this new route. Reflection/imported-PE
required-zero, required fields, hierarchy and marked-zero expansion stay excluded; current P1 #117 separately admits source-only flat required ordinary SET.
It reuses whole IsRequired (keyword OR genuine XmlRequired), exact-owned Ordinal CLR-name INIT
slots, typed default(T) on absence and an empty RequiredConstructorParameters subset. Shared reads
gather/check presence before creation, then constructor → INIT → OnDeserializing → present ordinary
setters in encounter order → OnDeserialized. Optional INIT defaults overwrite seeds; absent ordinary
setters retain state. #106 was verified and merged through PR115 within that flat INIT-only profile;
its evidence does not qualify the separate P1 extensions above.
The [C0-S required-member subset](tests/System.Text.Xml.RequiredConstructorDeployment/README.md) admits
mapped scalar C# required properties only when the selected argument constructor carries genuine
framework SetsRequiredMembers. Keyword alone is not XML presence or nullable enforcement; explicit
XmlRequired remains authoritative. Bound required setters never replay, and C0-I initializer defaults/
phases remain. Required fields, ignored/unmapped members, public0 and nested plans stay excluded.
The [C0-U source-only extension](tests/System.Text.Xml.NoSetsConstructorDeployment/README.md) admits flat
source-defined argument roots whose C# required members are all unbound public init-only scalars,
without SetsRequiredMembers. Generated Default/Metadata map those keywords to the whole existing XML
IsRequired flag: missing rejects before creation and required null Elements still write nil under
IgnoreNullValues. Reflection/PE-only NoSets and bound required members remain unsupported; ordinary
required setters are covered only by the separate C0-US extension below. No obsolete-error waiver,
new API or nullable enforcement is added; see the
[bounded mapping](docs/evidence/no-sets-constructor-summary.json). The
[C0-UH hierarchy extension](tests/System.Text.Xml.RequiredHierarchyDeployment/README.md) permits the
same NoSets required-init plan across non-hiding public nongeneric class chains only when EVERY
nonobject class is source-backed. It reuses the same global Ordinal init order and whole IsRequired;
base-only required properties are recognized even without a derived CLR required-member marker.
Reflection/PE-only or partially imported chains and property overrides/hiders stay unsupported.
The [C0-US required-setter extension](tests/System.Text.Xml.RequiredSetterDeployment/README.md) adds
unbound public C# required ordinary setters to the same complete-source NoSets creator suffix,
combined with init-only members in global Ordinal CLR-name order before OnDeserializing. Nonnull
Set metadata does not replay those members afterward. Genuine selected SetsRequiredMembers,
optional ordinary setters and non-keyword XmlRequired ordinary setters retain their existing
post-callback/input-order behavior. No engine/API change or reflection/PE admission is implied;
see [the bounded mapping](docs/evidence/required-setter-constructor-summary.json).
The [C0-RP input-presence option](tests/System.Text.Xml.RequiredParameterDeployment/README.md)
adds default-false `RespectRequiredConstructorParameters` to runtime and generated settings.
Enabled reads require the selected definition's immutable `RequiredConstructorParameters` subset
before any constructor/initializer/callback. Automatic plans declare only non-defaulted real
constructor-prefix members, not INIT/required-SET suffixes; nullable nil/zero/false are present
and empty XmlText is always present. This input-only subset does not promote whole IsRequired
or change IgnoreNullValues/write predicates. Old metadata overloads declare an empty subset;
new base14/typed13 overloads let opaque factory owners declare exact argument-member requirements.
No factory reflection or options ownership is inferred. Reflection uses actual HasDefaultValue,
generation uses Roslyn HasExplicitDefaultValue; the existing source/PE-symbol vs CLR
DefaultParameterValue discrepancy is retained, not advertised as equivalent metadata facts
([mapping](docs/evidence/required-parameter-presence-summary.json)).
The [C0-N nullable option](tests/System.Text.Xml.NullableAnnotationDeployment/README.md) adds
`RespectNullableAnnotations` (default false) and immutable member `IsGetNullable`/`IsSetNullable`.
Enabled reads reject present null member results before assignment/creation; writes reject null
getter results after existing omissions/predicates. Missing/default values are not postconditions
or required occurrences. Automatic metadata uses effective getter/setter facts, with the selected
actual constructor prefix supplying input annotations; logical initializer suffixes keep setter facts.
Generated source and PE flow attributes follow the bounded reflection-equivalent policy rather than
native JSON generator gaps. Old explicit property constructors remain type-permissive; owners can
use the additive 11-argument overload. Optional null attributes still omit, nullable string Text null
is still unrepresentable, and required reference Element nil remains allowed when metadata permits.
Root null, collection-element annotations, generic-declaring annotations and broader A48 remain out
of scope ([mapping](docs/evidence/nullable-annotations-summary.json)).

Lists use an enclosing member element with unqualified Item children. Dictionaries use
unqualified Entry elements with a key attribute and one Value element.

`Int128` and `UInt128` are built-in scalars in roots, members and collection values. They use
invariant decimal text, accepting an optional sign and surrounding XML whitespace within CLR bounds.
Malformed integers throw `FormatException`; out-of-range integers throw `OverflowException`.
Generated object members use the same codecs; generated scalar-root registrations remain unsupported.

`Version` is a built-in dotted-text scalar using `Version.Parse` and `Version.ToString`.
Input accepts two to four invariant nonnegative Int32 components, allowing plus signs, signed zero,
leading zeros and component-surrounding XML whitespace; output preserves component count, not lexical spelling.
Invalid values retain the platform parsing exception categories. Nil represents null; empty text does not.
This replaces the former Version object-property wire format. Generated contexts no longer implicitly
register nested Version object metadata; explicitly register Version when its root metadata is needed.

`Half` is a built-in scalar with the existing `XmlConvert.ToSingle` lexical admission policy and
invariant direct-to-binary16 numeric rounding. Overflow rounds to signed infinity; underflow retains
signed zero/subnormals. Output uses XML float formatting after exact widening, including `INF`, `-INF`,
`NaN` and `-0`; finite spelling need not be Half-shortest. NaN payload/sign bits are not preserved.
Generated object members use the same codec; generated struct-root metadata remains unsupported.

`Memory<byte>` and `ReadOnlyMemory<byte>` are Base64 scalars using the existing `byte[]` Convert
profile, not byte-item collections, raw XML, or strict XSD Base64 validation. Writes honor slices;
reads wrap owned decoded arrays without an extra payload copy. Default/empty means empty bytes,
not nil; nonnullable memory rejects nil, while nullable memory can represent it. Backing identity
is not transported. Keep caller backing valid and stable during synchronous writes; readonly memory
is not a lease or freeze, and custom manager callbacks remain trusted caller code.
Empty nullable text still reads as null. Present nullable values formatting empty now reject on write
instead of silently losing presence; use element mappings to distinguish empty payload from nil.
Document/entity quotas bound input before decoding, not total process memory or output allocation.
Generated scalar global names must bind to the recognized symbols; rebinding rejects with STXG002.
Generated struct roots remain unsupported. Arbitrary Memory<T> has no built-in scalar codec;
the bounded closed-generic opaque Element profile below can use an exact declared converter.

The declared `IReadOnlyDictionary<string,T>` interface is supported for roots and members; reads
create `Dictionary<string,T>`. Writing uses an actual non-generic `IDictionary` when supplied;
generic-only assignable values now use their true `IEnumerable<KeyValuePair<string,T>>` enumeration
without Count/lookup/materialization. The same fallback supports declared `IDictionary<string,T>`
and `IImmutableDictionary<string,T>`; it adds no custom concrete construction. Generic null keys
reject before policy/Entry, empty keys are legal. Existing legacy IDictionary invalid-key behavior
and foreach-disposal masking are unchanged; no snapshot/rollback/general trim-AOT promise. See
[bounded generic-only writing](docs/evidence/generic-dictionary-writing-summary.json). Its private
adapter now binds existing generic interface/KVP accessors once per write via MethodInvoker,
with Current once per pair, instead of creating a new private generic method at runtime.
Production preservation declarations retain the specific BCL interface and KVP accessor metadata.
The [packaged deployment witness](tests/System.Text.Xml.DictionaryDeployment/README.md) and
[finite scope](docs/evidence/generic-dictionary-deployment-summary.json) retain PR65's observed
NativeAOT counterexample and separate corrected-profile acceptance from general AOT claims.
Dictionary reads reject a repeated key after Entry attribute validation and before its Value is
processed. This intentionally suppresses repeated-value effects that older versions allowed;
prior effects are not rolled back. See the [bounded scope](docs/NEXT-DESIGN-STAGE.md#declared-read-only-dictionary-interface-6-a33).

Direct declared `LinkedList<T>` uses root `LinkedList` and unqualified `Item` children. Reads
create an exact new list and append each completely converted value once with `AddLast(T value)`;
forward order, duplicate values and nullable/reference nil positions remain. This is value insertion,
not transfer of supplied LinkedListNode instances. Writes use the supplied ordinary enumeration
without draining, reversing or copying. Keep topology and mutable item graphs quiescent; native
version checks are not snapshot isolation or universal mutation detection. Missing/nil/empty and
converter/getter-only/security/error rules remain shared, with no rollback of earlier effects.
Generated ordinary containers root the exact closed constructor and AddLast metadata, plus a
never-invoked named-value call selecting the value overload. Node identity/links, arbitrary derived
construction, generic generated roots, populate/custom creators and general trim/AOT guarantees
are not promised. See [bounded evidence](docs/evidence/linked-list-collections-summary.json).

Generated ordinary containers also support direct genuine `System.Collections.ObjectModel.Collection<T>`
members. Their closed constructor and preserved type remain Collection, not its internal List backing.
This extends generator recognition only: runtime factory/non-generic IList insertion, ordered Item
children, duplicates, nil/missing/empty, converters and reader safeguards are unchanged. Runtime
parameterless derived/custom IList-compatible collections may already work; generator admission
remains exact/direct. Read-only backing is not transported: ordinary reads create a fresh default
mutable Collection. Generic generated roots, populate/custom collection creators, subscriber/event
transport and general trim/AOT guarantees remain outside this slice. Keep source enumeration
quiescent; failures do not roll back earlier effects. See [scope/evidence](docs/evidence/objectmodel-collection-generator-summary.json).

Generated ordinary containers also support direct genuine `SortedDictionary<string,T>` members,
retaining the closed sorted constructor and nested value metadata rather than Dictionary backing.
The existing runtime constructs a fresh default-comparer target; comparer-equal keys are duplicates
before repeated Value conversion. Key attribute values are not XML names: native string comparison
can equate different code-unit strings. Writes use the source comparer order; no comparer/culture
transport, populate, generic/derived generated roots or general trim/AOT promise is made.
See [bounded evidence](docs/evidence/sorted-dictionary-generator-summary.json).

Generated ordinary containers also support direct genuine `SortedList<string,T>` members, keeping
the closed sorted-list constructor and nested value metadata rather than Dictionary substitution.
The existing runtime creates a default-comparer target; comparer-equal keys reject before repeated
Value conversion. Writes preserve source order, not comparer/culture identity. Native binary-search
comparison failures need not expose a user comparer exception directly. Generic/derived generated
roots, populate/custom creators and general trim/AOT remain excluded.
See [bounded evidence](docs/evidence/sorted-list-generator-summary.json).

Generated ordinary containers also support genuine direct `ConcurrentDictionary<string,T>` members,
keeping the closed concurrent constructor and nested value metadata instead of Dictionary backing.
The existing runtime uses default ordinal/case-sensitive string equality and native **weakly consistent,
unordered enumeration—not a moment-in-time snapshot**. It does not call ToArray or add the queue/stack
exact-runtime guard. Mutable values, policies and converters need caller coordination for coherent
logical documents. Contains-before-Value and Add-after-conversion are not a global atomic transaction.
No comparer transport, generic/derived generated roots, populate or general trim/AOT promise.
See [bounded evidence](docs/evidence/concurrent-dictionary-generator-summary.json).

Exact declared `ImmutableList<T>` uses root `ImmutableList` and unqualified `Item` children.
Reads stage completely converted items in an operation-owned `List<T>`, then call genuine native
`ImmutableList.CreateRange<T>` after the collection container completes. Results are immutable lists,
not mutable list substitutes; wire order, duplicates and nullable positions remain. Missing members
retain defaults, nil collections are null, and both empty container spellings complete to native empty
(shared `Empty` identity is allowed). Getter-only population remains unsupported. Generated ordinary
containers preserve closed builder constructors and static factory code edges with recursive item
metadata; generic generated roots, immutable interfaces, custom creators and general trim/AOT acceptance
remain outside this slice. Immutable topology does not deep-freeze referenced items or make the whole
document transactional: prior callbacks or completed-child assignments can survive a later failure.
Existing reader security, quotas and borrowed-stream ownership remain. See the
[bounded evidence](docs/evidence/immutable-list-collections-summary.json).

Exact declared `IImmutableList<T>` uses root `IImmutableList` and the same ordered `Item` grammar.
Reads use an owned `List<T>` then precise **concrete** `ImmutableList.CreateRange<T>`; nil is null,
missing retains the initializer, and both empty spellings may share native `Empty`. Ordinary generated
members validate the declared interface separately from the concrete factory/result and builder,
including their global bindings; helpers preserve native factory edges, not interface constructors.
Explicit declared-interface writes accept supplied implementations via ordinary `IEnumerable` traversal,
without copying or probing Count/indexer. Custom enumeration is trusted, not a snapshot or sandbox;
existing `foreach` disposal can mask an earlier enumeration/child-converter failure. Other immutable
interfaces, custom implementation construction, generic generated roots, populate, deep freeze,
whole-document rollback and general trim/AOT guarantees remain excluded. See the
[bounded evidence](docs/evidence/immutable-list-interface-summary.json).

Exact declared `IImmutableQueue<T>` uses root `IImmutableQueue` with ordered `Item` children.
Owned `List<T>` staging completes through concrete native `ImmutableQueue.CreateRange<T>` after
all children and the container complete: FIFO, duplicate/null positions, missing/nil/shared `Empty`.
Ordinary generated members validate declared interface and concrete factory/result/global builder
identities separately. Explicit interface writes accept supplied implementations through ordinary
trusted `IEnumerable`, without IsEmpty/Peek/mutator probes or a native-only guard/copy. Native queue
enumeration can allocate/cache a lazy reversed chain; immutable topology is not a deep freeze or
whole-document snapshot. Existing enumerator-disposal masking behavior remains. Aside from the
separately supported list interface, other immutable interfaces/custom construction/generic generated
roots/populate/general trim-AOT remain outside this slice. See the
[bounded evidence](docs/evidence/immutable-queue-interface-summary.json).

Exact declared `IImmutableStack<T>` uses root `IImmutableStack` with unqualified `Item` children.
Owned `List<T>` staging completes through concrete native `ImmutableStack.CreateRange<T>` after
all children and the container. Native Push-fold reads wire `1,2,3` into top-first `3,2,1`, then
writes that top-first enumeration. **Serialize/read reverses the order again; no reverse adapter
makes this an order-preserving roundtrip.** Duplicate/null positions reverse with their sequence;
missing/nil/both-empty may retain defaults/null/native shared `Empty`. Ordinary generated members
validate declared interface and concrete factory/result/global builder identities separately.
Explicit interface writes follow the supplied implementation's trusted `IEnumerable`, without
IsEmpty/Peek/Push/Pop/Reset or native-only/copy probes. Native non-generic enumeration uses a
disposable object; immutable topology is shallow, not a snapshot/transaction/allocation guarantee.
Existing enumerator-disposal masking remains. Other interfaces/custom construction/generic generated
roots/populate/general trim-AOT remain outside this slice. See the
[bounded evidence](docs/evidence/immutable-stack-interface-summary.json).

Exact declared `ImmutableHashSet<T>` uses root `ImmutableHashSet` and unqualified `Item` children.
Reads stage all converted items in an owned `List<T>`, then call genuine native `CreateRange` after
the complete container. Default hash/equality coalesces duplicates; no wire/enumeration order or
source comparer is transported. Null items may coalesce, shared native `Empty` is allowed, and
stable equal references retain the first representative on this staging path. Generated ordinary
members preserve closed builder/factory edges. No immutable interfaces, generic generated roots,
populate, deep freeze, document rollback or general trim/AOT guarantee is added. See the
[bounded evidence](docs/evidence/immutable-hashset-collections-summary.json).

Exact declared `IImmutableSet<T>` uses root `IImmutableSet`. All Items convert into an owned
`List<T>` before concrete `ImmutableHashSet.CreateRange<T>` completes the container with default
hash/equality. Duplicates/nulls may coalesce; no wire/enumeration order or comparer is transported.
Stable equal references retain the first representative on this List path. Nested sets use default
reference equality, not a structural SetEquals adapter. Missing/nil/both-empty/shared `Empty` follow
the shared immutable path. Generated ordinary members validate declared interface separately from
native concrete/builder/factory global bindings. Supplied implementations (including immutable sorted
sets) write their ordinary trusted enumeration without Count/set-method probes or native-only guards,
copying, hashing or deduplication by the XML writer. Mutable leaves, partial effects and existing
foreach-disposal masking remain; no deep freeze/snapshot/rollback/generic generated roots/populate/
custom construction/general trim-AOT promise. See the
[bounded evidence](docs/evidence/immutable-set-interface-summary.json).

Exact `ImmutableQueue<T>` and `ImmutableStack<T>` use their native root names and unqualified
`Item` children. Reads stage converted items in an owned `List<T>`, then call precise native
`CreateRange` after the container completes. Queue reads/writes are FIFO; Stack reads Push-fold
wire `1,2,3` into top-first `3,2,1`, then writes top-first. **Stack serialize/read reverses top-first
order; no reverse adapter makes it an order-preserving roundtrip.** Duplicates/null positions remain.
Native queue enumeration can initialize a lazy reversal cache. Missing/nil/both-empty/shared `Empty`
and ordinary generated-member builder/factory roots follow the shared immutable path. No interfaces,
generic generated roots, populate, deep freeze, document rollback, hard work/allocation bounds or
general trim/AOT promise. See the [bounded evidence](docs/evidence/immutable-queue-stack-collections-summary.json).

Exact `ImmutableSortedSet<T>` uses root `ImmutableSortedSet` and unqualified `Item` children.
Every child, including comparison-equal duplicate payloads, converts into an owned `List<T>` before
native `CreateRange` sorts/coalesces after the complete container. Reads use the default comparer;
writes use source enumeration, not a comparer-transport or canonicalization adapter. Empty native
refill uses unstable sorting: **no first-wire equal representative is guaranteed**. String comparison
can be culture-sensitive, and unsupported/throwing comparisons can fail after conversion effects.
Missing/nil/empty, converter precedence, borrowed ownership and ordinary generated builder/factory
roots follow the shared engine. No interfaces, generic generated roots, populate, deep freeze,
document rollback, hard work/memory bound or general trim/AOT promise. See the
[bounded evidence](docs/evidence/immutable-sorted-set-collections-summary.json).

Exact `ImmutableArray<T>` and `ImmutableArray<T>?` use root `ImmutableArray` and ordered unqualified
`Item` children, including bytes (not Base64). Reads stage in an owned `List<T>` and call precise
native `ImmutableArray.CreateRange<T>` after the complete container. Present-empty is initialized
empty, not the default struct; missing members retain their defaults. Nonnullable nil rejects;
nullable nil is null and nonnil retains presence, including empty. A present default array throws
`InvalidOperationException` on ordinary write, never silently becoming empty/nil. Exact declared-type
converters retain precedence. Generated ordinary members preserve the underlying value-type factory
and List builder with recursive item metadata; no struct/generic generated roots or arbitrary struct
collections are admitted. Backing is owned but referenced leaves remain mutable; no populate, deep
freeze, document rollback or general trim/AOT promise. See the
[bounded evidence](docs/evidence/immutable-array-collections-summary.json).

Exact `ImmutableSortedDictionary<string,T>` uses root `ImmutableSortedDictionary` and the same
unqualified `Entry key`/`Value` grammar. Reads stage in an owned default-comparer
`SortedDictionary<string,T>`, rejecting comparison-equal duplicate keys **before** repeated Value
conversion, then call precise native `CreateRange` after the complete container. Even equal-valued
duplicates are XML errors. Writes use source enumeration; custom key/value comparers and culture are
not transported, and string key comparison can be culture-sensitive. Nil values retain their keys;
missing/nil/empty maps and ordinary generated sorted-builder/factory roots follow the shared engine.
No interfaces, nonstring keys, generic generated roots, populate, deep freeze, document rollback,
hard work/memory bound or general trim/AOT promise. See the
[bounded evidence](docs/evidence/immutable-sorted-dictionary-collections-summary.json).

Exact declared `IImmutableDictionary<string,T>` uses root `IImmutableDictionary` and the same
`Entry key` / `Value` grammar. Reads stage an owned ordinal Dictionary, reject duplicates BEFORE
repeated Value conversion (even equal values), then complete with concrete ImmutableDictionary
CreateRange after the container. Default key/value comparers, missing/nil/shared Empty and shallow
persistence follow the concrete path. Generated ordinary members validate declared interface/global
binding separately from actual native concrete class, Dictionary builder and precise factory.
Writes use actual non-generic IDictionary for native immutable/sorted and IDictionary-backed maps;
generic-only assignable implementations now use the shared typed-pair fallback described above.
No Count/lookup/persistent-method probes, native-only guard, materialization, sorting,
comparer/order transport, deep freeze, snapshot or rollback. Existing enumeration-disposal
masking remains. Nonstring keys/generic generated roots/populate/custom construction/general trim-AOT
remain out of scope. See [bounded evidence](docs/evidence/immutable-dictionary-interface-summary.json).

The [packaged immutable-interface deployment witness](tests/System.Text.Xml.ImmutableDeployment/README.md)
checks generated List/Queue/Stack/Set/Dictionary reads and native completion without caller immutable
initializers or direct factory calls. Its [finite evidence and rooting boundary](docs/evidence/immutable-interface-deployment-summary.json)
are not a general trim/AOT, reflection-disable or preservation-necessity guarantee.

Exact `ImmutableDictionary<string,T>` uses root `ImmutableDictionary` and the existing unqualified
`Entry key` / `Value` grammar. Reads own a fresh `Dictionary<string,T>` staging target, reject repeated
keys before their Value conversion, then call genuine native `ImmutableDictionary.CreateRange` only
after the complete container. Equal-valued duplicates are still XML errors even though native range
construction can coalesce them. Results are exact immutable dictionaries with default ordinal,
case-sensitive key equality; source comparers and enumeration order are not transported. Missing,
nil and both empty spellings retain existing rules; shared native `Empty` is allowed. Generated
ordinary containers preserve closed builder constructors, static factory calls and recursive value
metadata. The declared interface profile above is separate. No nonstring keys, generic generated roots, populate/custom creators,
whole-document rollback, deep value freeze or general trim/AOT promise is added. See the
[bounded evidence](docs/evidence/immutable-dictionary-collections-summary.json).

Direct declared `HashSet<T>` and `ISet<T>` use the same unqualified `Item` sequence grammar;
root names are `HashSet` and `ISet`. Reads create a new `HashSet<T>` with default equality.
Each wire item converts before one Add attempt; comparer-equal duplicates coalesce, including
nil reference/nullable items. Absent members retain defaults; nil collections are null and
present-empty collections are empty. Writes emit the supplied enumeration without sorting or
deduplication. Ordering, duplicate multiplicity and custom comparers are not roundtrip promises.
Hash/equality faults propagate without rollback; callers must keep collection topology and
hash-relevant item state quiescent. Existing depth/character limits are not hard item/hash/work/
physical-memory limits. Generated ordinary containers support these members with closed
HashSet constructor/Add preservation; explicit generic/interface root registration, derived,
read-only/frozen/immutable/struct set construction and general trim/AOT support remain outside
this slice. See [bounded evidence](docs/evidence/set-collections-summary.json).

Direct declared `SortedSet<T>` uses root `SortedSet` and unqualified `Item` children. Reads create
an exact fresh set with `Comparer<T>.Default`: each child converts before Add, compare-zero values
coalesce and the first representative remains. Writes use the supplied enumeration/comparer order;
reading does not transport that comparer or promise culture-independent ordering. Comparisons may
run user code and fail after earlier effects; even a duplicate Add can invalidate native enumeration.
Keep topology and comparison-relevant state quiescent. Generated ordinary members preserve genuine
closed constructors/Add edges; generic/derived generated roots, populate and general trim/AOT remain
excluded. See [bounded evidence](docs/evidence/sorted-set-collections-summary.json).

Direct declared `Queue<T>` uses the same unqualified `Item` sequence grammar and root `Queue`.
Reads create a new exact queue and enqueue each completely converted item once in wire order;
FIFO order, duplicate values and nullable/reference nil positions remain. Writes enumerate without
draining, reversing or sorting. Missing members retain defaults; nil collections are null and
present-empty collections are empty. Getter-only members still reject population. Callers must
keep source topology and item graphs quiescent; failures do not roll back earlier user effects.
Generated ordinary containers preserve the exact closed Queue constructor and Enqueue metadata/
code edges. Derived, nongeneric, concurrent and immutable queue construction, generic generated
root registration, populate/custom creators and general trim/AOT support remain outside this
slice. Existing character/depth limits are not hard item/capacity/work/memory bounds.
See [bounded evidence](docs/evidence/queue-collections-summary.json).

Direct declared `Stack<T>` uses root `Stack` and unqualified `Item` children. It intentionally
matches System.Text.Json's native Push-fold: wire `1,2,3` reads with top-first/pop order `3,2,1`.
Writes enumerate top-first without draining. **Serializing then deserializing reverses top-first
order; this is not an order-preserving stack roundtrip.** There is no reverse staging or mode.
Each complete item converts once then Pushes once; duplicates and nullable/reference nil
occurrences remain, with positions reversed by the fold. Missing members retain defaults,
nil collections are null, empty collections are new empty stacks, and getter-only population
is unsupported. Callers own quiescent source topology/item graphs; failures do not roll back
prior user effects. Generated ordinary containers root exact closed constructor/Push metadata
and code; generic generated roots and derived/nongeneric/concurrent/immutable stack construction,
populate/custom creators and general trim/AOT support are outside this slice. Character/depth
limits are not hard item/capacity/work/memory limits. See [bounded evidence](docs/evidence/stack-collections-summary.json).

Direct declared `ConcurrentQueue<T>` uses root `ConcurrentQueue` and unqualified `Item` children.
Reads create an exact new queue, converting then enqueuing each child once with FIFO duplicates
and nullable/reference nil positions. Missing/nil/empty remain distinct; getter-only population
is unsupported. Normal writes require an exact native runtime instance too; derived runtime
backing rejects before enumeration (whole-queue converters retain their own authority).
The existing foreach uses the native structural snapshot captured at each queue's GetEnumerator,
not serializer entry: subsequent queue enqueue/dequeue/Clear operations do not change the captured
membership. There is no owned copy or deep freeze; later referenced-item mutations remain visible.
Callers must separately coordinate mutable item graphs/callbacks. Capture may lock/traverse/preserve
segments, freeze the tail and spin for unpublished reserved slots, changing retention/allocation;
it is not wait-free, promptly cancellable, or a hard item/work/capacity/memory bound. Generated
ordinary containers root genuine closed constructor/Enqueue metadata and code, not general AOT
acceptance. Derived/other concurrent/nongeneric/immutable declarations, generic generated roots,
populate/custom creators and general trim/AOT remain excluded. See [scope/evidence](docs/evidence/concurrent-queue-collections-summary.json).

Exact declared/runtime `ConcurrentStack<T>` uses root `ConcurrentStack` and unqualified `Item`
children. Reads convert each complete item once, then Push once in wire order: **wire1,2,3 reads
with top/pop3,2,1; top-first serialize/deserialize roundtrip order intentionally reverses.**
There is no reverse staging, sorting, draining or lossless top-first promise. Writes reuse the
native head snapshot captured at GetEnumerator before item callbacks. Subsequent safe Push,
TryPop or Clear operations do not change the captured chain; host getter work occurs before
capture. This is not serializer-entry/whole-document snapshotting or a deep freeze: later item
object mutations remain visible and need separate coordination. Normal writes reject derived
runtime backing before enumeration; whole-stack converters retain their authority. Existing
missing/nil/empty, nullable positions and getter-only refusal remain. CAS/backoff operations
are synchronous, not wait-free/bounded-latency/promptly cancellable; old chains can be retained.
No hard item/work/capacity/memory guarantee. Generated containers root genuine closed ctor/Push
metadata/code, not general trim/AOT acceptance. Derived/nongeneric/other-concurrent/immutable
declarations, generic generated roots and populate/custom creators remain excluded.
See [bounded evidence](docs/evidence/concurrent-stack-collections-summary.json).

## Owned reader and XML interoperability

```csharp
using System.Text.Xml;

var options = new XmlSerializerOptions { MaxDepth = 64, XmlEdition = Xml10Edition.Fourth };
using CoreXmlReader reader = options.CreateReader(inputStream);
while (reader.Read())
    Console.WriteLine($"{reader.NodeType}: {reader.Name} {reader.Value}");
```

`CoreXmlReader` and `CoreXmlWriter` are not framework XML subclasses. For interoperability with
an independent `System.Xml` application, exchange XML bytes rather than passing owned cursors
into framework APIs. Custom converter overrides now take `CoreXmlReader` and `CoreXmlWriter`;
converters written against the former framework signatures must migrate and recompile.

Both serializer and public reader share the same depth/character/DTD policy. Readers/writers leave
caller streams open. Options freeze on first use; configure first and reuse across concurrent operations.

`new XmlSerializerOptions(existing)` copies configuration into mutable options with fresh caches and a
separate converter list, even from frozen/default options. Resolver and converter instances remain shared.
Copying a context's options retains that context resolver; it does not rebind the context's `Options`.
Concurrent mutation of the source while copying is unsupported. See the [copy contract](docs/NEXT-DESIGN-STAGE.md#mutable-configuration-copies-6-a4-o03).

`options.GetTypeInfo(typeof(Order))` queries the selected immutable definition and freezes/caches the
lookup, including failures. It does not bind metadata to those options or approve converter compatibility.
Reflection-capable lookup carries trim/dynamic-code warnings; existing same-name extensions can change
source binding. See the [query contract and migration](docs/NEXT-DESIGN-STAGE.md#public-definition-query-6-a4-o34o041).

`options.TryGetTypeInfo(typeof(Order), out var info)` shares that cache. Only a normal resolver miss
returns false with null output; invalid types and resolver/discovery errors still throw. True-return
flow marks `info` non-null. This lookup also freezes options and carries the same trim/dynamic-code
warnings and extension-binding caveat. See the [Try contract](docs/NEXT-DESIGN-STAGE.md#try-definition-query-6-a4-o37o045).

`PropertyNameCaseInsensitive = true` enables ordinal-ignore-case matching of ordinary-object member
local names on read. Namespace URIs, roots, XML syntax and collection structural names remain exact;
writes keep the declared names. The default is false. Ambiguous selected contracts reject before that
object's factory/read hooks, not before all user effects. Generated defaults can opt in with
`[XmlSourceGenerationOptions(PropertyNameCaseInsensitive = true)]`; use the matching current generator.
Supplied non-null options remain the complete configuration, not an overlay of attribute defaults.
See the [binding scope](docs/NEXT-DESIGN-STAGE.md#case-insensitive-ordinary-member-binding-6-a4-o22o024).

DTD processing defaults to prohibited. Opt-in AllowDtd supports the bounded internal DTD profile;
external resolution always throws without I/O. `ValidateInternalDtd` provides bounded validity
observations, not unrestricted validating-processor or XSD support.
The owned binding reader rejects unexpanded entity-reference events, including segmented attribute/default
values, before binding can treat them as complete. Earlier constructors, callbacks or assignments are not rolled back.
Read converters consume exactly one element; closing/disposing a subtree may legally drain that element.
A successful callback cannot hide a parser or reader-guard failure, even when subtree cleanup suppresses
it. The first reader failure is rethrown; a propagating callback/binding exception remains primary over
cleanup failures. This does not prevalidate converter code or roll back its side effects.
Serialization attempts cleanup of its owned writer once. A propagating write/binding failure remains
primary if that cleanup also throws; after a successful operation, disposal/final-flush failures still
escape. Caller streams stay open; partial output and user effects are not rolled back. See the
[writer failure scope](docs/evidence/writer-primary-failure-summary.json).
Write converters are trusted and responsible for their own depth.

## Per-property write conditions (D2-W)

`[XmlIgnore(Condition = XmlIgnoreCondition.Never)]` retains a supported property despite
actual global/legacy null omission. Local `WhenWritingDefault`/`WhenWritingNull` overrides
the global write policy; it does not suppress reads, required output, constructor occurrence
or collection items. Bare `[XmlIgnore]` still excludes the whole property (`Always = 1`).
Global defaults still accept only 0/2/3, not Always or directional read/write conditions.

Manual metadata has immutable nullable `IgnoreCondition`: null inherits actual options;
explicit local conditions override them. The additive required-argument constructor12/factory9
preserve old constructor7/8/9/11 and factory8 call sites. Metadata Always is rejected: omit the
property from its owner instead. Conditional Text omission and WhenNull on nonnullable values
are rejected. Getter/predicate/required/NRT/converter phases remain separate; true predicates
do not force inclusion. See the [bounded contract](docs/evidence/member-ignore-conditions-summary.json)
and [runnable package/old-PE fixture](tests/System.Text.Xml.MemberIgnoreConditionDeployment/README.md);
a fixture declaration is not an execution or general AOT guarantee.

Property-only `WhenWriting = 4` omits optional Element/Attribute members after one getter and
predicate, before member conversion or child effects. Whole-required members bypass that omission;
a false required predicate and existing nullable/representation errors still fail. Reads are unchanged.
`WhenReading = 5` consumes known Element/Attribute input without member conversion, assignment or
child creation, while retaining duplicate, strict-unknown and guarded XML/depth/quota checks. It writes
like local Never against global/legacy omission, not against predicates, NRT or XML representation.
Directional Text and WhenReading on required or any creator-associated argument/INIT/required-SET
slot are rejected. Selected explicit/replacement metadata and actual operation options remain
authoritative. Global defaults still reject 4/5. See [the six-unit scope](https://github.com/ChaseDRedmon/System.Text.Xml/issues/99)
and [grouped source/PE checks](tests/System.Text.Xml.Tests/DirectionalIgnoreGenerationTests.cs).
No new directional trim/AOT, parser, async or performance guarantee is implied.

## Global write omission (D0)

Set `DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault` or `WhenWritingNull`
on runtime options or `XmlSourceGenerationOptions`. Default is `Never`; only values 0/2/3
are supported. A non-Never condition cannot be combined with `IgnoreNullValues=true`.
Actual supplied options win over generated lazy defaults; omitted settings preserve generated source.

Only optional ordinary Element/Attribute members are omitted, after getter and ShouldSerialize,
before nullable checks or converters. A true predicate does not force inclusion. Required members,
Text, reads, constructor-input occurrence, root values and collection/dictionary items are unchanged.
Nullable zero, boxed zero, empty references and nondefault empty memory are not declared defaults.
For existing constructor/RF/generated metadata, known XML scalar types/enums keep their scalar
fallback (a boxed zero without invoking a user parameterless constructor). For an unsupported
nonnullable struct, an actual first exact declared `XmlConverter<T>` now supplies the closed-T
standard default-left comparison. No converter still throws before user equality/constructor work.
Malformed getter values reject assignability before the new comparison. No converter Read/Write is
probed; equality itself can execute trusted user code and throw. No metadata/options policy capture,
reflected generic factory, new cache, generator/model admission or performance claim.
See [converter comparison mapping](docs/evidence/converter-default-summary.json) and the
[integrated packaged/old-converter PE consumer](tests/System.Text.Xml.ConverterDefaultDeployment/README.md).

Explicit owners can instead use `XmlPropertyInfo.Create<T>(name, get, set, ...)` (`T : struct`).
It returns the same immutable member with typed accessors/predicate and a declared-T
`EqualityComparer<T>.Default.Equals(default, value)` plan. Only effective WhenWritingDefault on
optional ordinary Element/Attribute invokes it, after getter/predicate and before converter work.
User equality can throw, retain zero or omit nonzero values; true predicates do not force inclusion.
Required/Text/reads and actual-options authority stay unchanged. Retained values still need their
existing converter/contract. The explicit factory does not provide automatic struct admission,
user default ctor, reflected generic comparer factory, custom cache or performance claim.
See [typed member mapping](docs/evidence/typed-member-summary.json) and the
[integrated packaged consumer](tests/System.Text.Xml.TypedMemberDeployment/README.md).
See the [bounded mapping](docs/evidence/ignore-conditions-summary.json) and
[packaged JIT/trim/AOT consumer](tests/System.Text.Xml.IgnoreConditionDeployment/README.md).
Default/Metadata generation now also accepts a direct opaque struct Element leaf on an otherwise
supported ordinary class. The leaf must be public, nonnested, nongeneric, nonnullable, non-ref-like
and non-enumerable, with its emitted global type bound to the genuine declared member type.
Generated metadata uses the existing constructor, no explicit typed plan or struct typeinfo.
Actual converters still own reached reads/writes; no converter fails when the value is reached.
Genuine Nullable<T> wrapping an eligible leaf is also accepted for Element members.
It keeps declared T? converter authority (no implicit T adapter), null omission/nil-before-converter,
and nonnull 0/7/default values without underlying equality or a struct constructor. Required
presence and existing getter/setter nullable annotations remain independent.
See [nullable mapping](docs/evidence/nullable-opaque-element-summary.json) and the
[actual analyzer consumer](tests/System.Text.Xml.NullableOpaqueElementDeployment/README.md).
The closed-generic extension also admits eligible constructed struct Element leaves, optionally
nullable, with full declared-type binding including every type argument. It does not recursively
serialize those arguments or add struct metadata. A non-ref-like outer value can even have a
byref-like argument (the finite consumer checks Phantom<Span<int>>); the leaf itself cannot be ref-like.
Exact closed converter authority, default-left equality and genuine Nullable/fake-Nullable boundaries
remain unchanged. See [mapping](docs/evidence/generic-opaque-element-summary.json) and the
[actual packaged-analyzer consumer](tests/System.Text.Xml.GenericOpaqueElementDeployment/README.md).
The public-nested extension admits eligible leaves with an entirely public enclosing-type chain,
including closed multilevel generic, static, struct, interface and ref-struct containers. Full global
binding includes enclosing generic arguments. Ordinary nested System.Container.Nullable is not
framework Nullable; the counterfeit System.Nullable arity-one exclusion applies only at top level.
The leaf remains boxable and converter-owned, with no structural argument/container metadata.
See [mapping](docs/evidence/nested-opaque-element-summary.json) and the
[actual analyzer consumer](tests/System.Text.Xml.NestedOpaqueElementDeployment/README.md).
The enumerable extension admits otherwise eligible unrecognized enumerable **struct Element leaves**,
including generic/nested/nullable and ICollection/IList implementations. Top-level enumerable
ImmutableArray arity-one remains in the existing full collection preflight even when identity lookup
fails; no structural collection/root/item admission follows. Exact declared converters run before
collection inspection, with no enumeration/Count/Add/user-constructor probes. Without a converter,
the existing IList fallback can enumerate or construct/Add on reads; nonnullable WhenWritingDefault
still rejects before that fallback. There is no blanket no-converter success/failure promise.
See [mapping](docs/evidence/enumerable-opaque-element-summary.json) and the
[actual package consumer](tests/System.Text.Xml.EnumerableOpaqueElementDeployment/README.md).
The collection-item extension admits eligible opaque struct Item/Value leaves inside existing
member collection contracts, after full array/container/factory/concrete/item binding proof.
Exact item converters retain every 0/7/9; property omission does not omit items. The existing optional
nonnullable ImmutableArray property WhenWritingDefault comparison still fails before items without
container comparison support. Nil, required-container occurrence, duplicates and readonly assignment
keep their existing phases. See [mapping](docs/evidence/opaque-collection-items-summary.json) and the
[actual package consumer](tests/System.Text.Xml.OpaqueCollectionItemDeployment/README.md).
In these opaque-leaf profiles, struct/collection roots, generic/nested owners, Attribute/Text and non-scalar
argument constructors remain excluded; P1 StructuralStruct is a separate explicit opt-in. See [mapping](docs/evidence/opaque-element-summary.json)
and the [actual packaged-generator fixture](tests/System.Text.Xml.OpaqueElementDeployment/README.md).
Broader member/struct profiles and global directional behavior remain open in #6/#3.

## Publish-smoke profiles and reflection preservation

`tests/System.Text.Xml.PublishSmoke/IsolatedSmoke.csproj` provides separate consumer compilations for four metadata strategies (`StxSmokeCase=generated|manual|converter|reflection`), plus a `reflection-collections` witness. Explicitly supply distinct per-case/per-profile absolute `BaseIntermediateOutputPath`, `OutputPath` and `PublishDir` paths outside the source tree; SDK defaults do not provide isolation. The generated analyzer is attached only to the generated case, so its registrations and preservation roots cannot leak into the other three. The existing `System.Text.Xml.PublishSmoke.csproj` remains the broader legacy smoke consumer; the new fixtures are not wired into the existing workflow.

Reflection support is limited to a caller-preserved, finite declared-type graph. For every reached object type, preserve the property metadata and accessors discovered by the resolver, applicable mapping attributes, required/init-only validation facts, lifecycle callbacks, and constructors needed for reads. Preserve nested contracts and the exact closed collection types and constructors used by the collection engine; retaining only the root type or executable getters is insufficient. Generated or manual root metadata does not eliminate reflective collection construction.

Incomplete caller preservation is unsupported and cannot generally be detected, including partial stripping. Legitimately empty or all-ignored classes are valid; there is no empty-property heuristic or production resolver change. Guaranteed completeness detection would require an independently supplied expected contract or another explicit verification mechanism. Existing trimming/dynamic-code warnings remain conservative.

The object reflection fixture explicitly preserves `Record`, its `Base`, nested `Child`, and `Empty`. The separate `reflection-collections` case explicitly preserves its root, leaf and exact list/dictionary/array types and checks six resolver routes. These are bounded witnesses, not arbitrary trimmed or globally reflection-disabled support. Fixture source alone is not compile, publish or execution evidence. See [isolated publish instructions, offline capture controls and limitations](tests/System.Text.Xml.PublishSmoke/README.md).

## Current boundaries

- Generated object contracts use direct getters/setters/construction and eligible generated write handlers.
  Reflection-capable paths retain trimming/AOT warnings; finite execution is not general AOT support.
- Beyond the bounded P2 streaming and P1 profiles above, general async object reading, polymorphism/population,
  reference preservation or general constructor binding beyond the bounded C0 and public-zero profiles above,
  mutable XML-specific node API, general schema export, XML1.1 or complete feature parity remain open.
- Init-only and C# required members are limited to the bounded constructor subsets above.
  #102 additionally permits root-only unmarked public-zero scalar INIT, not C# required members.
  XmlRequired enforces XML presence, not non-nullability or the C# initialization obligation.
- Object binding is not lossless XML; use an independent XML DOM application if needed for mixed content, comments and lexical structure.
- Span deserialization currently copies. The XML-only `Deserialize<T>(ReadOnlySpan<char>, XmlSerializerContext)`
  convenience uses context options before copying. Untyped `null`, `default` or `new()` second arguments
  are ambiguous; omit options or explicitly type/cast the options/context. See the [migration](docs/NEXT-DESIGN-STAGE.md#generic-context-decoded-character-span-input-6-xml-only-convenience).
  Benchmarks are provisional, not a performance guarantee.
- Writer/format/contract errors may use XmlProcessingException, ArgumentException, FormatException,
  OverflowException, NotSupportedException or reflected accessor exceptions; uniform paths are pending.
- Failed serialization can leave partial output. Use an application-owned buffer for atomic output.

[Feature map](docs/FEATURES.md) · [Research](docs/RESEARCH.md) · [Verification](docs/VERIFICATION.md) ·
[Performance](docs/PERFORMANCE.md) · [Delivery gates](docs/PLAN.md) ·
[Next design stage: generation, hosting and UTF-8 APIs](docs/NEXT-DESIGN-STAGE.md)
