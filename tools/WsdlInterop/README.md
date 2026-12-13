# Generated WCF client against live document/literal endpoints

This test qualifies a SOAP 1.1 BasicHttpBinding service with [WSDL 1.1](https://www.w3.org/TR/2001/NOTE-wsdl-20010315), imported XSD 1.0 schemas, XML serialization, explicit actions and a declared typed fault. The same [client](Client/Program.cs) uses the **unmodified proxy generated from the stock export** against the stock, System.Text.Xml reflection and generated hosts. The client project references only System.ServiceModel.Http and Primitives 8.1.2. It shares no DTO assembly with the service.

## Reproduce offline

Tested on Linux x64 with SDK 11.0.101, .NET 11.0.1, CoreWCF 1.9.2, [dotnet-svcutil](https://learn.microsoft.com/dotnet/core/additional-tools/dotnet-svcutil-guide) 8.0.0, Python 3 with lxml 6.2.1 and libxml2 2.15.4. Use the repository root. Set `toolDir` to an absolute local tools directory. Once per cache, with network access, populate the .NET dependencies and install the tool. The client restore needs no generated code.

```sh
dotnet restore tools/WsdlInterop/Host
dotnet restore tools/WsdlInterop/Client
dotnet restore tests/System.Text.Xml.CoreWCF.Tests
dotnet tool install dotnet-svcutil --version 8.0.0 --tool-path "$toolDir"
```

In the offline run, `py` must name an interpreter with lxml available under `-I`. Use a fresh output root. The example uses an unprivileged Linux user and network namespace, enabling only loopback. In an already isolated environment use a plain shell with loopback available.

```sh
set -euo pipefail
export py=/usr/bin/python3 out="$(mktemp -d)" tool="$toolDir/dotnet-svcutil"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1
export NuGetAudit=false
unshare --user --map-root-user --net bash -euo pipefail <<'OFFLINE'
ip link set lo up
app=tools/WsdlInterop
for c in Release Debug; do
  dotnet test tests/System.Text.Xml.CoreWCF.Tests -c "$c" --no-restore
done
for c in Release Debug; do
  dotnet build "$app/Host" -c "$c" --no-restore
  host="$app/Host/bin/$c/net11.0/Host.dll"
  "$py" -I -B "$app/metadata.py" "$host" "$out/export-$c"
  bash "$app/generate.sh" "$tool" "$out/export-$c" "$out/clients-$c" "$c"
  "$py" -I -B "$app/exercise.py" "$host" "$out/clients-$c" "$out/exchanges-$c"
  cmp docs/evidence/p13/wsdl/results.json "$out/exchanges-$c/results.json"
done
OFFLINE
```

[metadata.py](metadata.py) follows imports on the current host only. It keeps original bytes under `raw`, rewrites import locations to local filenames, substitutes `http://127.0.0.1:1/delivery` for the transient address and serializes with lxml. It compares all five normalized files byte for byte with the [saved set](metadata). To inspect an intentional contract change use `--record` with a new export directory, then review the full diff before replacing any inputs. [generate.sh](generate.sh) generates and builds from each of the four sets with XML serialization, message contracts and no type reuse. It requires identical generated source. Host, client, captures and exports use different directories. Generated source is never edited.

## Results

[Exports and hashes](../../docs/evidence/p13/wsdl/exports.txt) and [expanded metadata](../../docs/evidence/p13/wsdl/contract.json) match in all three modes. [HTTP statuses, invocation counts and wire digests](../../docs/evidence/p13/wsdl/results.json) were identical between Release and Debug. Each configuration had 24 exchanges, including 12 generated-client calls. The standalone [#606](https://github.com/ChaseDRedmon/System.Text.Xml/pull/606) suite passed 588 CoreWCF test executions across both configurations on .NET 10 and 11. Live generation, schema validation and service calls used .NET 11. The network was isolated during export, generation and exercise.

| Witness per endpoint | Stock | Reflection | Generated |
| --- | --- | --- | --- |
| Wrapped Submit and bare Review | 200 | 200 | 200 |
| Declared Problem with code BAD_NUMBER | 500, typed fault | 500, typed fault | 500, typed fault |
| Proxy Counted, then two independent prefix variants | 3 × 200 | 3 × 200 | 3 × 200 |
| Unknown type, then correct local name with unrelated namespace | 2 × 500 | 2 × 500 | 2 × 500 |

[exercise.py](exercise.py) validates each generated request body, successful reply and typed fault detail against the independent libxml2 schema set. It checks element order, expanded names, the distinction between absent `optional`, explicit `xsi:nil="true"` and empty string, and the application fault QName and code. All success and declared-fault cases enter the operation once. It then changes just the nested `xsi:type` binding in the actual proxy request. Both prefixes resolve to `{urn:example:records}Counted` at the element. Both unrecognized QNames fail schema validation and receive faults without entering the operation. The host invocation counter assumes the sequential calls used here. Operation dispatch checks HTTP SOAPAction. The generated fault contract carries `urn:example:dispatch/Problem`. The binding has no WS-Addressing response action and the received `FaultException<Problem>.Action` is absent.

### Unknown request types after #641

The [original report](https://github.com/ChaseDRedmon/System.Text.Xml/blob/7ca6a34033fc7d72e4a721f1998707861eccdc43/docs/evidence/p13/wsdl/results.json)
predates [#641](https://github.com/ChaseDRedmon/System.Text.Xml/pull/641).
Both unknown-type requests previously returned CoreWCF’s generic
`InternalServiceFault` in all modes. The stock control still does.
The [formatter](../../src/System.Text.Xml.CoreWCF/StxOperationFormatter.cs)
now maps invalid request content to SOAP 1.1 `Client` in reflection and
generated mode. The exercise checks the expanded fault code, the fixed
reason `Invalid SOAP request content.` and the absence of detail.
Only these four output digests changed. All request digests, status codes,
invocation counts, successful replies and declared faults are unchanged.

### Ordering and scope

The first capture exposed a model difference. Ordering only the stock annotations made both opt-in replies write `count` before the inherited `name`. The XSD extension requires the opposite order. [Models.cs](Host/Models.cs) specifies `XmlPropertyOrder` on the hierarchy, preserving the same export and proxy. The harness also forwards response bytes as CoreWCF writes them, because copying a buffered reply after the binding finishes can leave the client with no response.

This qualifies one explicitly included nested subtype. Broader polymorphism and identity remain in [#520](https://github.com/ChaseDRedmon/System.Text.Xml/issues/520). RPC/encoded, data contracts and arbitrary WSDL import are outside this fixture.
