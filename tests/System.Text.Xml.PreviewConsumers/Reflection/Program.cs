using PreviewConsumers;
using System.Text.Xml;
using S = System.Text.Xml.XmlSerializer;

var options = new XmlSerializerOptions();
WireChecks.Run("reflection-jit",
    xml => S.Deserialize<Parcel>(xml, options),
    bytes => S.Deserialize<Parcel>(bytes.AsSpan(), options),
    stream => S.Deserialize<Parcel>(stream, options),
    value => S.Serialize(value, options),
    value => S.SerializeToUtf8Bytes(value, options),
    (stream, value) => S.Serialize(stream, value, options),
    xml => S.Deserialize<Parcel>(xml, new XmlSerializerOptions { MaxDepth = 2 }));
