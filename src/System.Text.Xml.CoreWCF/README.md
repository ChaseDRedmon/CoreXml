# System.Text.Xml.CoreWCF

SOAP operation serialization for [CoreWCF](https://github.com/CoreWCF/CoreWCF) that uses
[System.Text.Xml](https://github.com/ChaseDRedmon/System.Text.Xml) as the XML serializer.

The adapter integrates through CoreWCF's public extension points only — it does **not**
fork CoreWCF, does not use private reflection, and does not duplicate the core serializer.
The stock `XmlSerializerOperationFormatter` is internal, so this package builds its own
`OperationFormatter` and installs it via an `IOperationBehavior`.

**Status:** prerelease (`0.1.0-preview.1`), aligned with the reserved System.Text.Xml family
version. Stable 1.0 releases of both libraries are gated on proven performance parity with the
native `System.Xml` library.

## Requirements

- CoreWCF 1.9.2 (`CoreWCF.Primitives` + `CoreWCF.Http`)
- System.Text.Xml 0.1.0-preview.1
- .NET 10 or .NET 11

The adapter package requires Microsoft.AspNetCore.WebUtilities 2.3.15 and
Microsoft.Bcl.Cryptography 10.0.16 for .NET 10 or 11.0.1 for .NET 11. These minimums
address the affected CoreWCF 1.9.2 transitive dependencies in
[GHSA-6527-9fp8-r4x6](https://github.com/advisories/GHSA-6527-9fp8-r4x6) and
[GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).
ASP.NET Core applications can obtain WebUtilities from their shared framework.
Keep that framework serviced and check the final application dependency graph
if you manage package versions centrally.

## Opt-in

The adapter is opted in per operation. There is no service registration: `[UseSystemTextXml]`
is the sole opt-in. You only need to register CoreWCF itself (`AddServiceModelServices()`);
the adapter is discovered through the operation behavior attribute.

### Opt in per operation

Apply `[UseSystemTextXml]` to each operation method that should use the STX serializer.
CoreWCF discovers `IOperationBehavior` attributes on the **operation method**, not on the
contract, so the attribute is applied per operation. The operation must also use the XML
serializer format (`[XmlSerializerFormat]`):

```csharp
using System.Text.Xml.CoreWCF;
using CoreWCF;

[ServiceContract(Namespace = "http://tempuri.org/")]
[XmlSerializerFormat]
public interface IHeaderService
{
    [UseSystemTextXml]
    [OperationContract] HeaderResponse EchoHeader(HeaderRequest req);
}
```

## Example: sending and receiving a header

```csharp
// Server contract (CoreWCF + adapter opt-in)
[MessageContract]
public class HeaderRequest
{
    [MessageBodyMember] public string Text { get; set; }
    [MessageHeader(Name = "DevKey", Namespace = "http://EchoNamespace.org/Echo")] public string APIKey { get; set; }
}

[MessageContract]
public class HeaderResponse
{
    [MessageBodyMember] public string Text { get; set; }
    [MessageHeader(Name = "EchoKey", Namespace = "http://EchoNamespace.org/Echo")] public string EchoKey { get; set; }
}
```

The client is the standard `System.ServiceModel` client:

```csharp
var req = new HeaderRequest { Text = "hello", APIKey = "secret" };
var resp = client.EchoHeader(req);
// resp.Text    == "hello"   (body)
// resp.EchoKey == "secret"  (header, echoed by the service)
```

## Supported header settings

The adapter serializes message headers with System.Text.Xml. It supports only headers with
**default** security settings. A header whose `MustUnderstand`, `Relay`, or `Actor`
is non-default is **rejected** rather than silently dropped, because dropping a declared
setting would change the SOAP contract:

```csharp
[MessageHeader(Name = "DevKey", Namespace = "http://EchoNamespace.org/Echo",
    MustUnderstand = true)]   // rejected: not default
public string APIKey { get; set; }
```

`UseSystemTextXmlAttribute.Validate` throws `NotSupportedException` with a message naming
the header and directing you to use the stock formatter for such headers. The same check runs
on both the server (dispatch) and client (proxy) paths, so a mismatched contract fails
fast at operation-application time, not at the first message.

## Known limitations

- Body/header serialization is not thread-cached across operations; the serializer options
  are cached per part type.
- Enum wire strictness is partial until the library core aligns with stock (tracked at #365):
  standalone enum parts read as exact member names only, but members nested inside complex
  parts still inherit the core's lenient parsing, and writes of undefined underlying values
  emit numeric text instead of failing. Stock `XmlSerializer` rejects both shapes;
  `[Flags]` combination handling is unpinned in either direction.
