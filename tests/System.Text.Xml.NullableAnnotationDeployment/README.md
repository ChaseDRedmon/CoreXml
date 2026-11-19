# Nullable member metadata: finite package consumer

C0-N, [criterion #6](https://github.com/ChaseDRedmon/System.Text.Xml/issues/6#issuecomment-7004458718).
This net10.0 executable references only the two local packages. Default and Metadata generated contexts
exercise opt-in nullable member metadata, real constructor-prefix input versus getter facts, required
SET/INIT creation suffixes, absent defaults versus present null, input-only parameter occurrence,
actual/copied/supplied options, source/accessor/contradictory flow attributes, nullable-value Text,
optional null attributes, root nil/converter authority, public transports, owned constructor faults,
security barriers and a retained legacy model. No manual metadata rescue or blanket preservation.

`RespectNullableAnnotations` defaults to false. Missing/default members are not nonnull postconditions.
Existing omission wins (optional Attribute null; optional Element null with IgnoreNullValues; optional
ShouldSerialize=false); unrepresentable Text and required occurrence/predicate rules cannot be waived.
Required reference Element nil is allowed when input/output nullable metadata permits. Root null and
collection-element annotations are not member contracts. Generic-declaring annotations are held and
stay type-permissive; broader graph construction is unchanged.

Reflection uses invocation-local NullabilityInfoContext on accepted members and the selected actual
constructor prefix. Generation combines source/imported property and getter-return/setter-value flow
attributes, NotNull/DisallowNull first. This intentionally does not reproduce native JSON generator
source/PE gaps. Legacy explicit property constructors know only whether CLR Type can represent null;
the new immutable 11-argument overload lets an explicit owner declare independent input/output facts.

Invocation: `NullableAnnotationDeployment <jit|fulltrim|aot> <inputCore> <sha256> <commit> <report.json>`.
The executable checks runtime10.0.8, input Core bytes and linked informational commit. Use a cleared
local-only feed and `dotnet exec --fx-version 10.0.8 --roll-forward Disable` for JIT; run published
trim/AOT apphosts directly. It emits actual case/assertion counts and complete failures. At authoring,
all package/profile gates are UNRUN; later PR receipts are authoritative. Raw linker/AOT warnings
must be retained, not suppressed or called clean-linker/general AOT/reflection-disable acceptance.
