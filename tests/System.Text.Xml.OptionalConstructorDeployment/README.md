# Declared optional scalar constructor defaults (C0-D)

For an otherwise supported C0-A flat scalar root, a real declared optional default replaces
`default(T)` only when its XML member is absent. No new API or manual factory is needed:

```csharp
public sealed record Settings(int Retries = 7, string? Label = "fallback");
// Deserialize<Settings>("<Settings/>") => Retries=7, Label="fallback"
// <Settings><Retries>0</Retries><Label/></Settings> => 0, ""
```

The public parameterless constructor still wins. Otherwise: lone public by-value constructor,
public nonnested nongeneric direct-object-base class/record, 1–32 scalar members bijectively
matched by original CLR name (OrdinalIgnoreCase) and exact type—not XML aliases/order.
All creator-bound setters are suppressed. Null/default(T), primitive/string/enum/nullable,
decimal bit patterns, float/double bit patterns and Unspecified DateTimeConstant ticks are
supported. Generated Default/Metadata builds typed defaults using validated BCL bindings and
a direct closed constructor call. Declaration building never probes the model constructor.
Decimal scale/negative zero and floating bits are preserved **as constructor defaults**, not as
a new XML lexical/roundtrip guarantee; current codecs retain their own policies.

Present nil/empty/zero override defaults under existing scalar rules. Text always counts as
present, including empty text. XmlRequired needs occurrence even when the parameter has a
default. Construction/hooks occur only after the object container/required checks; later
host/tail failure can still leave completed effects. No nested plans, rollback, alternate
constructor, argument pooling/reuse or implicit value disposal. A 32-slot bound is not a
physical byte/CPU/transitive-graph budget, sandbox or whole-graph thread-safety guarantee.

Optional-without-default (reflection Missing) is unsupported. Nonoptional CLR default metadata
is outside the common profile: ParameterInfo.HasDefaultValue can be true while Roslyn's
HasExplicitDefaultValue is false. Reflection keeps rejecting that case; static generation
outside the common profile is not accepted as reflection-default parity. Full parameter facts,
XmlConstructor, inherited/nested/remaining-member/C#required/populate support remain deferred.

This package-only app selects generated contracts for four models in Default/Metadata modes.
Each profile has 16 inner cases covering read-first/default metadata, typed transports,
independent XML names/values, enum/decimal/floating/DateTime/record defaults, required/nil/text,
malformed/DTD/unknown/duplicate rejection, exact constructor/source faults and borrowed IO.
It references local runtime/analyzer packages, not source projects or handwritten model rescue
metadata. No direct caller model initialization precedes the reads. Generated closed constructor
references remain intentional rooting inputs, not a preservation necessity/sufficiency theorem.

Use pinned SDK10.0.300 and local cached feeds. Publication **and execution** of JIT/fulltrim/
NativeAOT outputs is required for a finite deployment claim; source inspection/fixture existence
is not proof. Actual counts, runtime10.0.8/dynamic flags, package commit/payloads and raw linker
warnings are recorded in the linked issue/PR evidence. Reflection discovery is claimed JIT-only.
No general AOT, reflection-disable, clean-linker, performance or conformance guarantee. The
original C0 and C0-A fixture Programs/projects remain unchanged.
