#nullable enable
using System;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

public sealed class PositiveModel { }
public sealed class CustomResolver : IXmlTypeInfoResolver
{
    public XmlTypeInfo? GetTypeInfo(Type type) => type == typeof(PositiveModel)
        ? new XmlTypeInfo(type, "manual", static () => new PositiveModel(), []) : null;
}
public sealed class ManualContext : XmlSerializerContext
{
    public override XmlTypeInfo? GetTypeInfo(Type type) => new CustomResolver().GetTypeInfo(type);
}
public static class PositiveConsumer
{
    public static XmlTypeInfo? Interface(IXmlTypeInfoResolver resolver, Type type) => resolver.GetTypeInfo(type);
    public static XmlTypeInfo? Composition(IXmlTypeInfoResolver resolver, Type type) =>
        XmlTypeInfoResolver.Combine(resolver, new CustomResolver()).WithAddedModifier(static info => info).GetTypeInfo(type);
    public static XmlTypeInfo? Manual() => new ManualContext().GetTypeInfo(typeof(PositiveModel));
    public static XmlTypeInfo? Generated() => GeneratedContext.Default.GetTypeInfo(typeof(GeneratedModel));
    public static GeneratedModel? GeneratedRoundTrip()
    {
        string xml = XmlSerializer.Serialize(new GeneratedModel { Value = 1 }, GeneratedContext.Default);
        return XmlSerializer.Deserialize<GeneratedModel>(xml, GeneratedContext.Default);
    }
    public static void ReaderAndFreeze()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = new CustomResolver() };
        options.MakeReadOnly();
        using var reader = options.CreateReader(new System.IO.StringReader("<manual/>"));
    }
}
public sealed class GeneratedModel { public int Value { get; set; } }
[XmlSerializable(typeof(GeneratedModel))]
public partial class GeneratedContext : XmlSerializerContext;
