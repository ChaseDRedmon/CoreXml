using PreviewConsumers;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using S = System.Text.Xml.XmlSerializer;

Run("generated-default", DefaultContext.Default, DefaultContext.Default.Parcel,
    new DefaultContext(new XmlSerializerOptions { MaxDepth = 2 }));
Run("generated-metadata", MetadataContext.Default, MetadataContext.Default.Parcel,
    new MetadataContext(new XmlSerializerOptions { MaxDepth = 2 }));

static void Run(string profile, XmlSerializerContext context, XmlTypeInfo<Parcel> info, XmlSerializerContext depth)
{
    WireChecks.Require(ReferenceEquals(context.GetTypeInfo(typeof(Parcel)), info), "actual typed generated metadata");
    WireChecks.Run(profile,
        xml => S.Deserialize<Parcel>(xml, context),
        bytes => S.Deserialize<Parcel>(bytes.AsSpan(), context.Options, info),
        stream => S.Deserialize<Parcel>(stream, context.Options, info),
        value => S.Serialize(value, context.Options, info),
        value => S.SerializeToUtf8Bytes(value, context.Options, info),
        (stream, value) => S.Serialize(stream, value, context.Options, info),
        xml => S.Deserialize<Parcel>(xml, depth));
}
