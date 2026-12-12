# Targeted patient discovery over SOAP 1.2

This is a synthetic, synchronous XCPD profile for #619. The historical ITI-55
benchmark retains its narrower DTOs and generated UTF-8 fast-path assertions.
Use the new `XcpdRequest`, `XcpdResponse` and `XcpdFixtures` for these wire cases.
For the optional synthetic WS-Security header and SAML subject checks, see the [XUA wire cases](../xua/README.md).

## What the exchange establishes

The [IHE transaction](https://profiles.ihe.net/ITI/TF/Volume2/ITI-55.html)
defines the wrapper, demographics, acknowledgement and response rules in
sections 3.55.4.1 and 3.55.4.2. The [RCE resource page](https://rce.sequoiaproject.org/tefca-and-rce-resources/)
links the [QTF 2.1 document](https://rce.sequoiaproject.org/wp-content/uploads/2025/12/QTF-2.1-Draft-12.04.25-clean1.pdf#page=29).
The following assertions exercise selected QTF-710 through 714 and 716
semantics shared with patient discovery workflows. They provide no network,
[Carequality](https://carequality.org/resources/), clinical, authentication or certification verdict.

- Route to one responder via the represented organization of the receiver.
  The reverse-query assigning authority agrees with an identifier in the query.
  Repeat alternative names and group address and telecom alternatives in
  their respective parameters. The NE2008 data-type test independently checks
  multiple receiver support outside the single-receiver transaction.
- Resolve the score and minimum degree of match as HL7 `INT` by namespace.
  Preserve ordered name parts, qualifiers, textual separators and missing
  values. The integer converter accepts default and local prefix bindings.
  An inherited alias used only in attribute text can be absent from the
  converter's isolated reader scope. An unresolvable type fails closed.
  Custom converters use the synchronous reader.
- Check the target message, query identifier, echoed query, status and absence
  of result counts. Match data comes from a separate synthetic record. The
  custodian community OID, patient assigning authority and patient identifier
  have distinct roles. Every returned registration has `NotHealthDataLocator`
  in `1.3.6.1.4.1.19376.1.2.27.2`. The match code `IHE_PDQ` is illustrative.
- Assert AA/OK with a registration, AA/NF without a registration, and two
  AE/AE replies with details and a detected issue. An unknown target uses
  Case 5 with `AnswerNotAvailable` as the fixture's local choice. The other
  error explicitly indicates `ResponderBusy`. Both use the IHE issue
  management system `1.3.6.1.4.1.19376.1.2.27.3`.

## Independent checks

Stock .NET creates the input for Kestrel endpoints using stock, reflection
or generated binding. A namespace-aware XML reader checks each exchange
independently of typed deserialization. The separate validator reads the
actual HTTP entity bytes supplied and received by the loopback client. It
compares body parts and WS-Addressing actions with the published WSDL,
copies the in-scope namespace declarations onto each detached body and
runs `xmllint --nonet` against its message schema. This checks structure
and datatypes. Profile-specific assertions are in `XcpdContractTests`.

The [pinned IHE inputs](https://github.com/IHE/ITI-Info/tree/adeba8ef11df9b59cd1def7aece4538b6b17eadc)
include the responding WSDL and 58 schema files. [Debug](data/validated-Debug.txt)
and [Release](data/validated-Release.txt) record 96 successful body and action checks
on .NET 10.0.8 and 11.0.1 with libxml2 2.15.4. Ports and message IDs vary.
Use only trusted local test data. From this folder with a new external path,
run the following commands on Linux with Python 3.10+, Git, the SDK and xmllint.

~~~bash
source_root=$(git rev-parse --show-toplevel)
run=$(mktemp -d)
git clone --filter=blob:none --no-checkout https://github.com/IHE/ITI-Info.git "$run/ihe"
git -C "$run/ihe" sparse-checkout set --no-cone '/schema/HL7V3/NE2008/' '/wsdl/XCPD*.wsdl'
git -C "$run/ihe" checkout --detach adeba8ef11df9b59cd1def7aece4538b6b17eadc
for cfg in Release Debug; do
    STX_XCPD_WIRE_DIR="$run/wire" dotnet test "$source_root/tests/System.Text.Xml.CoreWCF.Tests" \
        -c "$cfg" --filter 'FullyQualifiedName~XcpdContractTests'
    python3 -I -B verify.py "$run/ihe" "$run/wire/$cfg"/*
done
~~~

## End-to-end measurements

Median allocated bytes per exchange and requests/s across three fresh processes
at `f50b11c`. These include the in-process client and Kestrel/CoreWCF pipeline.

|Runtime|Outcome|Stock B / req/s|Reflection B / req/s|Generated B / req/s|
|---|---|---:|---:|---:|
|10.0.8|Match|54,063 / 2,631|60,987 / 1,546|61,153 / 1,581|
|10.0.8|No match|47,615 / 2,389|53,259 / 1,432|53,246 / 1,490|
|10.0.8|Unknown community|49,820 / 2,345|55,700 / 1,555|56,225 / 1,510|
|10.0.8|Busy|49,326 / 2,512|55,270 / 1,753|55,469 / 1,638|
|11.0.1|Match|54,248 / 2,427|61,020 / 1,460|60,968 / 1,549|
|11.0.1|No match|47,712 / 2,003|53,198 / 1,212|53,173 / 1,236|
|11.0.1|Unknown community|49,500 / 1,910|55,626 / 1,292|55,600 / 1,332|
|11.0.1|Busy|49,204 / 2,044|55,282 / 1,496|55,295 / 1,509|

Stock used fewer managed bytes and served more requests per second in all eight
cells. The qualified profile exercises converter and metadata paths. These
measurements are distinct from the fixed historical README transactions.
The 72 measured intervals totaled 73,728 exchanges, 210 Gen 0 collections
and no Gen 1 or 2 collections. Short cells are sensitive to JIT promotion.

Linux x64, Ryzen 9 5900X, SDK 11.0.101, Release, CPU affinity 4–7, four
advertised processors, tiered PGO and workstation GC. One in-flight request,
loopback HTTP, rotating mode order. Each process runs the four cases in
table order. Each case performs one parsed preflight, 512 warmups and 1,024
measurements. The client reuses a prebuilt request body with a fresh GUID,
reads all bytes and checks the complete response against its preflight with
the new WS-Addressing correlation ID. Verification contributes to throughput
time and occurs outside the per-request latency sample. Allocation uses
`GC.GetTotalAllocatedBytes(precise: true)`. Run `python3 -I -B summary.py` to
check the published samples, p95 latencies and GC results. To repeat on a
clean checkout run `bash measure.sh "$source_root" "$run/results" 4-7`
and `python3 -I -B summary.py "$run/results"`.
