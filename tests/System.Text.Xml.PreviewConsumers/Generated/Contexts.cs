using PreviewConsumers;
using System.Text.Xml.Serialization;

[XmlSerializable(typeof(Parcel))]
public partial class DefaultContext : XmlSerializerContext { }

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(Parcel))]
public partial class MetadataContext : XmlSerializerContext { }
