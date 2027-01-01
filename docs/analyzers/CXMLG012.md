# CXMLG012: Tier-1 fast-path bailout

| Property | Value |
| --- | --- |
| **Rule ID** | `CXMLG012` |
| **Category** | `CoreXml.Performance` |
| **Default Severity** | `Disabled` (`Info` when enabled) |
| **Package** | `CoreXml.SourceGeneration` |
| **Code Fix** | No |

## Cause

When explicitly enabled, `CoreXml.SourceGeneration` reports `CXMLG012` on any `[XmlSerializable(typeof(T))]` registration in `XmlSourceGenerationMode.Default` mode that cannot emit one or both generated Tier-1 UTF-8 fast paths (`TrySerialize` / `TryDeserialize`) and therefore falls back to the general metadata engine at runtime.

The diagnostic message names the exact disqualifier (read, write, or both) — including direct member or attribute disqualifiers (such as `IXmlOnSerializing` / `IXmlOnDeserializing` callbacks, read-only properties without setters, `DataContract(IsReference = true)`, `PreserveObjectReferences = true`, or `IExtensibleDataObject`), cascaded disqualifications from referenced child models, static write depth exceeding the default `MaxDepth` (`64`), or `System.Globalization.CultureInfo` shadowing in the compiling assembly.

This rule is **disabled by default** so `TreatWarningsAsErrors = true` builds and general applications are never affected unless you opt in via `.editorconfig`. Registrations explicitly using `XmlSourceGenerationMode.Metadata` do not emit `CXMLG012`.

## Examples

### Triggers `CXMLG012` (when enabled)

```csharp
using CoreXml.Serialization;

public sealed class AuditedOrder : IXmlOnSerializing
{
    public int Id { get; set; }
    public void OnSerializing() { }
}

// CXMLG012: Type 'AuditedOrder' falls back from Tier-1 generated fast path
// (read & write: model implements an IXmlOn lifecycle callback)
[XmlSerializable(typeof(AuditedOrder))]
public partial class OrderContext : XmlSerializerContext;
```

### Tier-1 Eligible (no `CXMLG012`)

```csharp
using CoreXml.Serialization;

public sealed class FastOrder
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

[XmlSerializable(typeof(FastOrder))]
public partial class FastOrderContext : XmlSerializerContext;
```

## Configuration

Enable `CXMLG012` as an informational suggestion in `.editorconfig`:

```ini
[*.cs]
dotnet_diagnostic.CXMLG012.severity = suggestion
```

Or enforce Tier-1 fast-path eligibility in CI by promoting it to `warning` or `error`:

```ini
[*.cs]
dotnet_diagnostic.CXMLG012.severity = warning
```

To explicitly disable it for a specific file or directory:

```ini
[LegacyModels/*.cs]
dotnet_diagnostic.CXMLG012.severity = none
```

---

[Back to Analyzer Index](README.md)
