# Scalar lexical profile

[Issue #612](https://github.com/ChaseDRedmon/System.Text.Xml/issues/612)
compares the [XML Schema 1.0](https://www.w3.org/TR/xmlschema-2/) and
[1.1](https://www.w3.org/TR/xmlschema11-2/) datatype recommendations with
the CLR types exposed by this library. Schema validation remains a separate step.

## Compatibility choices

|Input|Wire behavior and rationale|
|---|---|
|`DateTime` and `DateTimeOffset`|Keep the established BCL-compatible shapes, Unicode edge trimming, lowercase `z` and interpretation of numeric offsets. Both runtimes accept these extensions. A `DateTime` can project offsets outside the [schema ±14:00 range](https://www.w3.org/TR/xmlschema11-2/#dateTime) into local time. `DateTimeOffset` still enforces its CLR range. Emit uppercase `Z` for UTC `DateTime`.|
|`24:00:00`|Accept [end of day](https://www.w3.org/TR/xmlschema-2/#dateTime) across both targets, matching .NET 11. Roll to the next date before zone conversion. A time without a date denotes midnight. Require zero minutes, seconds and every fractional digit, even below the resolution of a tick. .NET 10 previously rejected this input. The former invalid leap-day test now proves March 1 with and without an offset.|
|`DateOnly` and `TimeOnly`|Trim XML space, tab, CR and LF. Keep the existing invariant forms and reject zones like both framework serializers. A zone cannot be retained in these CLR types. Preserve up to seven fractional digits on an ordinary time.|
|`Uri`|Retain `OriginalString` including embedded and surrounding spaces. Schema [anyURI](https://www.w3.org/TR/xmlschema-2/#anyURI) whitespace collapse can change the application's identifier. The framework serializer probes gave no usable original URI on either runtime.|
|`byte`, `ushort`, `uint` and `ulong`|Retain the established unsigned decimal lexical form. Leading `+` fails as in both framework serializers, even though [unsignedInt](https://www.w3.org/TR/xmlschema-2/#unsignedInt) permits an optional plus sign.|
|Floating point|Accept `INF`, `-INF`, `NaN` and signed finite values. Reject `+INF` in the serializer and token reader. This tightens `Utf8XmlReader.TryGetDouble` to the serializer's existing [1.0](https://www.w3.org/TR/xmlschema-2/#double) spelling. [1.1](https://www.w3.org/TR/xmlschema11-2/#double) also permits `+INF`.|
|Binary|`byte[]` and memory wrappers keep Base64. Choose `XmlHexBinary` explicitly for [hexBinary](https://www.w3.org/TR/xmlschema-2/#hexBinary). Accept outer XML whitespace and pairs of ASCII hex digits in either case. Reject interior spaces and odd lengths, even though the tested framework attribute mapping tolerates both. Emit uppercase digits. Empty values mean zero bytes.|

```csharp
var value = new XmlHexBinary(new byte[] { 0x00, 0xaa, 0xff });
string xml = System.Text.Xml.XmlSerializer.Serialize(value);
// <XmlHexBinary>00AAFF</XmlHexBinary>
```

The constructor borrows memory. Keep those bytes stable for equality, hashing
and serialization. Reading creates an independent value. The wrapper selects
a scalar in reflection and generated metadata, including element and attribute
positions. Register the containing model with the generator. Like other built-in
scalars the standalone value needs no separate `[XmlSerializable]` declaration.
It does not add schema validation or a streaming binary codec.

## Independent controls

[The control program](Controls/Program.cs) prints 68 cases per runtime. We used
SDK 11.0.101, UTC, .NET 10.0.8 and .NET 11.0.1. Each row
compares `System.Xml.Serialization.XmlSerializer` and the BCL schema
datatype parser. Neither is an oracle for all W3C requirements. `Byte[]`
uses the serializer default. `HexElement` selects `DataType="hexBinary"`.
Time-only values parsed as `DateTime` include the run date.

```sh
TZ=UTC dotnet run --project Controls -c Release -f net10.0
TZ=UTC dotnet run --project Controls -c Release -f net11.0
```

## Wide start tags

[XML 1.0 unique attribute specification](https://www.w3.org/TR/xml/#uniqattspec) requires rejecting duplicate attribute names. The token reader compares the original UTF-8 bytes, including prefixes. Namespace-expanded duplicate checks in higher-level readers are separate.

The original inline budget is 24 names, 256 bytes combined, at most 255 bytes for a single inline name. On spill a process-randomized hash indexes exact keys. Up to eight UTF-8 bytes fit in a zero-padded word because a name cannot contain NUL. For longer keys the index stores the page, offset and length. Collisions compare the original bytes. Names over 4,096 bytes receive a dedicated array when the caller permits them. A saved state owns its index and can share previously written bytes. A resumed reader copies a partial page before appending to it.
