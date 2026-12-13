# Targeted SOAP headers with CoreWCF 1.9.2

[TargetedHeaderTests](../../../../tests/System.Text.Xml.CoreWCF.Tests/TargetedHeaderTests.cs) runs Kestrel on loopback. Each transport receives 24 independently built requests with protocol fault conversion enabled and three controls with it disabled. The host installs a public error handler for protocol faults in the configured cases. The value serializer only owns application headers.

| Request | Stock | Opt-in reflection and generated |
| --- | --- | --- |
| Mandatory `Route` for `urn:example:receiver` | 42 | 42 |
| Plus optional unknown header and implicit reply address | 42 | 42 |
| Foreign 91 before targeted 42 | 91 | 42 |
| Foreign 91 after targeted 42 | 42 | 42 |
| Only foreign 91 | 91 | absent, operation replies −1 |
| Two targeted headers | 42 | dispatcher fault |
| Mandatory unknown at ultimate receiver | MustUnderstand | MustUnderstand |
| Invalid integer in targeted header | dispatcher fault | dispatcher fault |
| Mandatory unknown, unconfigured host | dispatcher fault | dispatcher fault |

Both bindings use the same operations and inspect invocation counts, actor or role, mandatory flags, application payload and expanded fault codes. SOAP 1.1 uses BasicHttpBinding and HTTP SOAPAction. It omits relay. SOAP 1.2 text includes relay, WS-Addressing 1.0 Action, To, MessageID, effective anonymous ReplyTo and response RelatesTo. The protocol fault has the addressing SOAP fault action and a `NotUnderstood` QName. The dispatcher fallback uses its own action and the `InternalServiceFault` subcode under `Receiver`. On SOAP 1.1 the dispatcher code is primary. CoreWCF represents an explicit anonymous address using an internal URI. The test checks its public `IsAnonymous` property.

The [SOAP 1.1 success](soap11-success.txt) and [fault](soap11-fault.txt), and [SOAP 1.2 success](soap12-success.txt) and [fault](soap12-fault.txt) are from the generated endpoint. The capture script substitutes a fixed loopback port and one synthetic UUID per pair, and removes trailing line whitespace. The live tests check the original addressing relationships. Localized reason text can vary. Regenerate into an empty directory using Python 3.11+.

```sh
dotnet test tests/System.Text.Xml.CoreWCF.Tests -c Release -f net11.0 \
  --filter FullyQualifiedName~TargetedHeaderTests --logger 'trx;LogFileName=targets.trx' --results-directory "$results"
python3 -I -B docs/evidence/p13/headers/capture.py "$results/targets.trx" "$results"
```
