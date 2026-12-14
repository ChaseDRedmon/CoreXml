# Deferred cross-gateway patient discovery (#580)

Two independent Kestrel hosts use CoreWCF with SOAP 1.2 and WS-Addressing
1.0. One receives PRPA queries, the other accepts PRPA results. The client
posts a result as a fresh HTTP request after an explicit release. All
routing, pending requests and correlation belong to the test gateways.

## Interoperability rules

[ITI-55 section 3.55.6.2](https://profiles.ihe.net/ITI/TF/Volume2/ITI-55.html)
defines the deferred actions, priority D, callback address and two
acknowledgement exchanges. The [responding WSDL](https://github.com/IHE/ITI-Info/blob/adeba8ef11df9b59cd1def7aece4538b6b17eadc/wsdl/XCPDRespondingGateway.wsdl)
leaves the optional operation and accept message commented out.
[The initiating WSDL](https://github.com/IHE/ITI-Info/blob/adeba8ef11df9b59cd1def7aece4538b6b17eadc/wsdl/XCPDInitiatingGateway.wsdl)
describes the response as an input. The checker activates just the two
required fragments in memory. It reuses the [synchronous checks](../../p15/xcpd/README.md)
and separately pins the initiating WSDL and NE2008 MCCI schema closure.
The synthetic bodies use a populated `entityRsp`. Several archived
deferred envelopes have inconsistent namespace prefixes or incomplete
wrappers. They were unsuitable as literal known-good messages.

|Leg|WS-Addressing action|Check|
|---|---|---|
|Submit|`urn:hl7-org:v3:PRPA_IN201305UV02:Deferred:CrossGatewayPatientDiscovery`|Unique MessageID, queryId, respondTo telecom|
|Accept|`urn:hl7-org:v3:MCCI_IN000002UV01`|CA, original transmission ID, request still pending|
|Callback|`urn:hl7-org:v3:PRPA_IN201306UV02:Deferred:CrossGatewayPatientDiscovery`|Destination from respondTo and a fresh MessageID. RelatesTo matches the original WS-Addressing request ID.|
|Acknowledge callback|`urn:hl7-org:v3:MCCI_IN000002UV01`|AA with the HL7 result transmission ID as target. RelatesTo matches the callback MessageID.|

The initial commit-accept code follows [Appendix O](https://profiles.ihe.net/ITI/TF/Volume2/ch-O.html).
The unsupported-option path follows the ITI-55 application-error example
with AE and NS250. A later application acknowledgement uses AA for a
correlated result. The test host issues AE for unknown, duplicate, expired
or inconsistent results. That rejection policy is local. It also requires
the query echo and original HL7 transmission ID to agree. It only delivers
to the configured loopback address, with redirects and proxy use disabled.

## Order and evidence

The pending table uses WS-Addressing IDs. The HL7 identifiers carry both a
root and extension. A and B have `MSG-0001` / `MSG-0002` and `QRY-0001` /
`QRY-0002`. On completion their record IDs are `MPI-0001` / `MPI-0002`.

|Steps|Expected outcome|
|---|---|
|01–02|A and B accepted. Both remain pending.|
|03–04|B with A's parent, then an unknown parent. Both requests remain pending.|
|05–06|B succeeds first. A duplicate is rejected.|
|07–10|Wrong query root, query extension, echo, then transmission target. A stays pending.|
|11|Correct A succeeds.|
|12–13|Expire a new submission with a zero wait while the release barrier is closed. Its late result is rejected.|
|14|A separate responder lacks the option. NS250 ends the request without a callback.|

Hosts and HTTP clients are disposed per case. Every successful test ends with
empty queues. The verification scripts print ordered request and reply sizes,
body names and SHA-256 digests.
Three binding modes on two runtimes across both builds produced 336 checked
deferred messages and 96 synchronous controls. Message IDs and ports change
per run. The script checks actual message correlation before reporting PASS.

From this directory use Linux, the pinned SDK, Python 3.10+, Git and xmllint.
Use a new output path and trusted test data.

~~~bash
source_root=$(git rev-parse --show-toplevel)
run=$(mktemp -d)
git clone --filter=blob:none --no-checkout https://github.com/IHE/ITI-Info.git "$run/ihe"
git -C "$run/ihe" sparse-checkout set --no-cone '/schema/HL7V3/NE2008/' '/wsdl/XCPD*.wsdl'
git -C "$run/ihe" checkout --detach adeba8ef11df9b59cd1def7aece4538b6b17eadc
for cfg in Release Debug; do
    STX_XCPD_WIRE_DIR="$run/wire" dotnet test "$source_root/tests/System.Text.Xml.CoreWCF.Tests" -c "$cfg"
    python3 -I -B ../../p15/xcpd/verify.py "$run/ihe" "$run/wire/$cfg"/*
    python3 -I -B verify.py "$run/ihe" "$run/wire/$cfg"/*
done
~~~
