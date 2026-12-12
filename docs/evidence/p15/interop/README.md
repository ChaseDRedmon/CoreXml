# SOAP interoperability and binary session boundaries

[PR source under test](https://github.com/ChaseDRedmon/System.Text.Xml/commit/56947b22d4d5d059438e0e438d426f6d9d9f5a9a)
on top of #641. This comparison pins existing behavior for #617. See the
[package guide](../../../../src/System.Text.Xml.CoreWCF/README.md#contract-differences-to-check-before-opting-in)
for deployment choices. All requests are synthetic.

## What the client sees

The [host](../../../../tests/System.Text.Xml.CoreWCF.Tests/SoapBoundaryHost.cs)
uses CoreWCF 1.9.2 and one interface per endpoint. The declarations match
except for the adapter behavior. Each host publishes `?singleWsdl`, uses
UTF-8 text encoding and has WS-Addressing disabled. For requests produced
by the actual formatter, the host checks the action and mirrors CoreWCF's
[HTTP preparation](https://github.com/CoreWCF/CoreWCF/blob/v1.9.2/src/CoreWCF.Http/src/CoreWCF/Channels/HttpChannelHelpers.cs#L601-L609)
before sending it in the SOAPAction header or the SOAP 1.2 media type.

After replacing the ephemeral loopback port, paired WSDL files are identical
for each runtime, order and SOAP version. The [checker](report.py) compiles
the inline application schema from each of the 16 responses with lxml 6.2.1
and libxml2 2.14.6. It checks body wrappers, present Ticket headers and
typed fault details individually. It expects these specific validation errors
and rejects any change in that set. This is component validation of selected
declarations, without external schema downloads.

| Probe | Schema and observed behavior |
| --- | --- |
| Null reference | The stock request omits `text` and the reply omits `EchoResult`. The adapter emits nil in both places, triggering `cvc-elt.3.1`. |
| Null header | Stock omits Ticket. The adapter sends and returns a nil Ticket, also triggering `cvc-elt.3.1`. Both packet bodies validate. |
| Omitted string, nil count | Both accept the same request. The adapter's nil string result fails the same constraint. |
| Nullable integer | The emitted nil request and reply parts validate with both formatters. |
| Out-of-order or unknown part | Both inputs violate `xs:sequence`. Stock returns `A\|7`. The adapter returns HTTP 500 with Client or Sender and no service invocation. Both accept ordered inputs. |
| Typed application fault | Default formatting produces `DataIssue/DataCode` (41). With `SupportFaults` it produces `XmlIssue/XmlCode` (42). The details validate, and the complete replies are byte-identical across the two hosts. The conflicting STX member name is absent from the schema and details. |

Compare the [stock metadata](first/net11-12-stock.wsdl) with the
[adapter metadata](first/net11-12-adapter.wsdl) and [captured envelopes](first/net11.jsonl).
The nil policy preserves the existing `ScalarWireTests.NullStringPartSerializesAsNil`
and `NilRoundTripsThroughBodyAndHeaders` contracts. The stock standalone BCL
serializer oracle in that suite does not predict optional WSDL part omission.
Inbound strict ordering stays intentional. Callers needing permissive evolution
or mandatory omission should leave the operation on the stock formatter.

## Binary sessions

[BinarySessionTests](../../../../tests/System.Text.Xml.CoreWCF.Tests/BinarySessionTests.cs)
isolate the writer assembly's static cache from the rest of the suite.
The raw binary test keeps matched `XmlBinaryWriterSession` and
`XmlBinaryReaderSession` state for two passes of 2,100 names plus a shared
element, namespace and attribute. It observes 2,048 registrations, including
the first cell and excluding the last. Every name, namespace, value and
serial number is checked on both passes.

The CoreWCF test uses separate sending and receiving session encoders over
three buffered SOAP messages per budget. It reads the
[MC-NBFSE string table length](https://learn.microsoft.com/en-us/openspecs/windows_protocols/mc-nbfse/a161304c-1a8a-4f31-beec-b96ebc9b1919)
in each frame. The initial table is empty with a zero budget, within 1–64
bytes for a 64-byte budget, and greater than 2,047 bytes with a 65,536-byte
budget. Subsequent tables are empty. Even the names beyond the cache round
trip. This tests sender fallback and state reuse, without making a claim about
a peer that violates a receiver's configured limit.

## HTTP costs

SDK 11.0.101, .NET 10.0.8 and 11.0.1, Release, CPUs 2–5, workstation GC and
tiered PGO. One fresh process per runtime per series. Series `first` visits
stock then adapter for SOAP 1.1 and adapter then stock for SOAP 1.2. Series
`reverse` inverts both orders. There are 144 captured probes and 131,072
additional measured requests. The four measured cases use identical inputs
across formatters. Each warms for 256 requests then runs eight intervals of
256, rotating case order. Every status and response byte is checked. The
service invocation count must advance by exactly 256 per measured interval.

[All results](summary.csv) show interval medians, ranges and summed GC
collections. They include request creation, client, HTTP, Kestrel, dispatch,
service and reply verification, with source XML already constructed.
Process-wide allocations are measured with `GC.GetTotalAllocatedBytes(true)`.
The adapter allocated less in 32/32 comparisons, by 22.4–34.5% on .NET 10
and 21.0–35.1% on .NET 11. Different successful response sizes and semantics
matter, especially for nil strings. Identical typed faults still include
different request formatters. Neither result isolates fault serializer cost.

| .NET 11, SOAP 1.2 | B/request first, stock → adapter | B/request reverse, stock → adapter | µs first | µs reverse |
| --- | ---: | ---: | ---: | ---: |
| Ordered request | 19,228 → 12,730 | 19,223 → 12,748 | 157.3 → 165.7 | 170.5 → 141.7 |
| Omitted string | 18,903 → 12,747 | 18,919 → 12,795 | 156.8 → 158.2 | 166.9 → 149.7 |
| Data contract fault | 24,309 → 18,742 | 24,329 → 18,730 | 189.0 → 195.9 | 200.4 → 188.2 |
| XML fault | 24,436 → 19,312 | 24,947 → 19,214 | 182.5 → 197.0 | 207.7 → 175.1 |

The timing direction flipped with host order in these rows. The experiment
supports an allocation comparison, with no consistent speed ranking.

## Repeat

Use a Python environment containing `lxml==6.2.1`. From this directory,
`sha256sum --quiet -c probe.sha256` and
`python3 -I -B report.py . | diff -u summary.csv -` verify the harness and
captured series. For new measurements set `source` to a clean detached
checkout at the linked commit and `out` to an empty external folder.

```sh
bash run.sh "$source" "$out/first" 2-5 first
bash run.sh "$source" "$out/reverse" 2-5 reverse
python3 -I -B report.py "$out"
```

The console probe uses the test friend assembly name to inspect the installed
formatter and links only the shared host fixture. The script verifies built
and loaded assemblies against recorded hashes. The normal CoreWCF suite
passed 208 tests per target and configuration, 832 total, followed by
Release and Debug builds of `System.Text.Xml.CoreWCF.slnx`.
