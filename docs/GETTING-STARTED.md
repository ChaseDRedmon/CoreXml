# Getting started

[Project home](https://github.com/ChaseDRedmon/System.Text.Xml) · [Feature guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/USER-FEATURES.md)

## 1. Add System.Text.Xml

Use a .NET 10 application. The repository pins SDK 10.0.300 for its own builds. Public NuGet distribution is not available; choose one of the following development paths.

### From source

Clone the repository in a location you can access:

```sh
git clone https://github.com/ChaseDRedmon/System.Text.Xml.git
```

Add a project reference from your application's directory (adjust the path to your clone):

```sh
dotnet add reference ../System.Text.Xml/src/System.Text.Xml/System.Text.Xml.csproj
```

For source generation, also add this to your application project:

```xml
<ProjectReference Include="../System.Text.Xml/src/System.Text.Xml.SourceGeneration/System.Text.Xml.SourceGeneration.csproj"
                  OutputItemType="Analyzer"
                  ReferenceOutputAssembly="false" />
```

### From a private local feed

The verified local preview uses matching runtime and analyzer packages at `0.1.0-preview.1`, not a public release. Obtain the actual packages or follow the [local package preparation procedure](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/CONTRACTS.md#local-net-10-preview-candidate). Use a matching pair from the same accepted build when using generated contracts. The preview version alone does not identify the source revision. To try the P3 backend, build from the P3 merge or use local packages verified against that revision.

Place the packages in a private local feed. Example `NuGet.Config` (adjust the path):

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="preview-local" value="/absolute/path/to/local-feed" />
  </packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
</configuration>
```

In your application's project file:

```xml
<ItemGroup>
  <PackageReference Include="System.Text.Xml" Version="[0.1.0-preview.1]" />
  <!-- Add only if using source generation: -->
  <PackageReference Include="System.Text.Xml.SourceGeneration"
                    Version="[0.1.0-preview.1]" PrivateAssets="all" />
</ItemGroup>
```

Run `dotnet restore --configfile NuGet.Config`. The runtime package alone supports cached reflection on JIT; source generation requires the separate analyzer and a compatible compiler host. The repository's verified compiler configuration uses SDK 10.0.300; older hosts are not generally qualified.

## 2. Serialize and deserialize an object

Put the following in a console application's `Program.cs`:

```csharp
using System.Text.Xml;
using System.Text.Xml.Serialization;

var order = new Order { Id = 42, Product = "Tea & coffee" };
var options = new XmlSerializerOptions { WriteIndented = true };

string xml = XmlSerializer.Serialize(order, options);
Order? restored = XmlSerializer.Deserialize<Order>(xml, options);

Console.WriteLine(xml);
Console.WriteLine(restored?.Product);

[XmlRoot("order", Namespace = "urn:orders")]
public class Order
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("product", Namespace = "urn:orders")]
    public string Product { get; set; } = "";
}
```

`dotnet run` displays the XML and restored product. The attributes in this example belong to `System.Text.Xml.Serialization`, not `System.Xml.Serialization`. Child elements do not automatically inherit the root's mapping namespace; specify it explicitly. XML escaping is automatic.

## 3. Use generated metadata

With the analyzer reference in place, add this declaration after the model in the same program, or in a separate C# file with `using System.Text.Xml.Serialization;`:

```csharp
[XmlSerializable(typeof(Order))]
public partial class OrderContext : XmlSerializerContext { }
```

Replace the serialization and deserialization calls with:

```csharp
string xml = XmlSerializer.Serialize(order, OrderContext.Default);
Order? restored = XmlSerializer.Deserialize<Order>(xml, OrderContext.Default);
```

This uses explicit generated contracts. It is not a claim of warning-free trimming or general NativeAOT compatibility. See the [deployment evidence](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/VERIFICATION.md) for qualified profiles.

## 4. Choose an I/O format

Using the model and options above:

```csharp
byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(order, options);
Order? fromBytes = XmlSerializer.Deserialize<Order>(utf8, options);

using var stream = new MemoryStream();
XmlSerializer.Serialize(stream, order, options);
stream.Position = 0;
Order? fromStream = XmlSerializer.Deserialize<Order>(stream, options);
```

The borrowed stream remains open. The serializer freezes options on use, so configure them before the first operation. For selected asynchronous operations see the [bounded async examples and restrictions](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/CONTRACTS.md#p2-bounded-async-streaming-and-deployment). For direct UTF-8 token operations, see the [token API guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/UTF8-TOKENS.md).

## Choose the reader

The examples above use the default synchronous production reader. For a comparison with the platform reader, create fresh options before deserializing:

```csharp
var platformOptions = new XmlSerializerOptions { UseNativeReader = true };
Order? platformOrder = XmlSerializer.Deserialize<Order>(utf8, platformOptions);
```

DTD processing is disabled by default. For documents that need supported internal-DTD validity checks, use the production reader’s explicit validation API. External resource retrieval remains denied. See the [feature guide](USER-FEATURES.md#io-and-streaming).

## Where next?

Browse the [feature guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/USER-FEATURES.md), [sample consumers](https://github.com/ChaseDRedmon/System.Text.Xml/tree/main/samples) and [detailed contracts](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/CONTRACTS.md). Track unsupported behaviors in [issues](https://github.com/ChaseDRedmon/System.Text.Xml/issues).
