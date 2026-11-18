# Public constructor marker (C0-M)

```csharp
public sealed class Settings
{
    public Settings() => throw new Exception("not selected");
    [System.Text.Xml.Serialization.XmlConstructor]
    public Settings(int retries = 7) => Retries = retries;
    public int Retries { get; }
}
// Deserialize<Settings>("<Settings/>") chooses the marked public constructor, Retries=7.
```

`XmlConstructorAttribute` is a sealed stateless constructor-only CLR attribute with a public
empty constructor. It is not an XML document attribute. Genuine own-Core identity (aliases/FQN
included) selects one declared public **instance** constructor over public0/other public choices.
Static constructor markers do not participate. Multiple instance markers fail; a nonpublic,
obsolete-error or unsupported marked argument plan fails without public0/lone-public fallback.
A marked public zero-argument constructor uses the existing legacy factory/assignment/callback
path. Unmarked precedence and context-constructor policy are unchanged. Explicit metadata and
opaque converters retain authority without rediscovering unselected marker facts.

Marked argument constructors still require the C0-D common flat scalar root: public visible,
nonnested nongeneric direct-object-base concrete class/record, 1–32 scalar members matched by
original CLR name (OrdinalIgnoreCase) and exact type, supported real optional defaults. No bound
setters; no inherited/nested/remaining-member/C#required/nonpublic plans or wider scalar types.
The existing one-pass gather/required/one creator/hooks/array ownership, nil/empty/Text/security/
quotas/borrowed IO/tail effects remain. This does not pass full A48 C1 recursive preflight or
physical byte/CPU/work/frame budgets. Trusted collaborators are not sandboxed; no rollback.

This package-only app selects generated Default/Metadata metadata for five models. Marked
argument models deliberately have unselected public zero/other constructors; a positional record
uses a method-targeted marker. A marked-zero model verifies legacy assignment. Its 16 inner cases
per process retain independent XML names/values, required/defaults/nil/Text/decimal/floating/
DateTime behavior, exact constructor/source failures and borrowed IO. No model caller initializer,
manual metadata or reflection rescue precedes reads. Closed generated calls are intended rooting
inputs, not preservation necessity/sufficiency evidence. Old C0/C0-A/C0-D fixture Programs/projects
are unchanged.

Use SDK10.0.300, net10.0/runtime10.0.8 and local cached packages. For any finite JIT/fulltrim/
NativeAOT claim, publish **and execute** this consuming app and retain actual case/assertion/process
counts, package payload/commit, dynamic-code flags and raw warnings. Reflection discovery is JIT-only.
No general AOT/reflection-disable/clean-linker/performance/conformance or System.Xml replacement claim.
Native JSON supports broader nonpublic/accessibility behavior; this marker intentionally does not.
