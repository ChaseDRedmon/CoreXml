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

[net10.csv](net10.csv) and [net11.csv](net11.csv) record 68 cases per
runtime using SDK 11.0.101, UTC, .NET 10.0.8 and .NET 11.0.1. Each row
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

### Results

Medians on .NET 11.0.1, per whole start tag. Each pair used the same payload in the control (`de6ebc8`) and the final implementation (`bd0145f`). The [short](short/data/resume/summary.csv) and [long](long/data/resume/summary.csv) tables contain both runtime versions and all sizes.

| Names | Count | Reader | B before | B after | µs before | µs after |
|---|---:|---|---:|---:|---:|---:|
| `a0` … | 24 | Single | 0 | 0 | 2.44 | 1.95 |
| `a0` … | 4,096 | Single | 196,104 | 131,224 | 12,294 | 501 |
| `a0` … | 4,096 | Resume | 293,008 | 196,888 | 12,327 | 529 |
| `fieldKey0` … | 64 | Single | 2,744 | 1,960 | 9.04 | 10.71 |
| `fieldKey0` … | 4,096 | Single | 228,680 | 180,856 | 12,767 | 1,011 |
| `fieldKey0` … | 4,096 | Resume | 325,584 | 251,160 | 12,813 | 994 |

Across both runtimes all eight 24-name measurements stayed at zero allocation. The other 32 allocated less. The four 64-long-name timings increased by 0.9–1.7 µs. All 36 other timings decreased. The default quota remains 256. The large-tag tests raise it explicitly. The resume probe takes one snapshot halfway through. A caller snapshotting after every attribute still pays to copy a growing index.

### Earlier trials and reproduction

- The [first overflow hash set](short/data/hash/summary.csv) reduced elapsed time but increased allocation. [Packing short keys](short/data/packed/summary.csv) fixed that case. [Longer names](long/data/packed/summary.csv) still incurred a separate array per key and larger hash entries.
- The [first page layout](long/data/pages/summary.csv) reduced allocations at 4,096 names. It copied a partial page twice on resume and regressed at 64 and 256. The final deferred copy removed those regressions. The [short-key control](short/data/pages/summary.csv) tracked that experiment too.
- SDK 11.0.101, .NET 10.0.8 and 11.0.1, Linux, CPU 2 only, workstation GC, tiered PGO. Each phase and name family used 359,380 measured parses. Two warmup batches precede seven measured batches in each process. The probe verifies every attribute count and final byte position. It measures thread allocation and elapsed time, with process GC deltas. These isolated probes complement the `WideAttributeBench` BenchmarkDotNet cases.
- Use separate clean checkouts at the SHAs in the selected `identity.txt` files. After regression and Release builds of both target frameworks for each core library, use a fresh external directory. Choose `long` or `short` below. DLL and payload hashes are in the raw run logs. The checked-in CSV summaries can also be reproduced by passing `long/data/resume` or `short/data/resume` and a fresh file to `summary.py`.

```bash
bash long/pair.sh "$BEFORE" "$AFTER" "$NEW_PAIR" 2
python3 -I -B long/summary.py "$NEW_PAIR" "$NEW_PAIR/summary.csv"
```
