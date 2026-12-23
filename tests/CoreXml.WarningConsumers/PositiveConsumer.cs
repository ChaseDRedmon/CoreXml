#nullable enable
using System;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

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
        var context = GeneratedContext.Default;
        var overrideRoot = new XmlRootOverride("override");
        string xml = XmlSerializer.Serialize(new GeneratedModel { Value = 1 }, context);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(buffer, new GeneratedModel { Value = 2 }, context);
        XmlSerializer.Serialize(buffer, new GeneratedModel { Value = 2 }, overrideRoot, context);
        _ = XmlSerializer.CanSerialize(typeof(GeneratedModel), context);
        _ = XmlSerializer.CanDeserialize(typeof(GeneratedModel), context);
        _ = XmlSerializer.CanDeserializeAsync(typeof(GeneratedModel), context);
        _ = XmlSerializer.SerializeToNode(new GeneratedModel { Value = 3 }, context);
        _ = XmlSerializer.SerializeToNode(new GeneratedModel { Value = 4 }, overrideRoot, context);
        _ = XmlSerializer.Serialize(new GeneratedModel { Value = 5 }, overrideRoot, context);
        _ = XmlSerializer.Deserialize<GeneratedModel>(xml, context);
        byte[] overrideUtf8 = System.Text.Encoding.UTF8.GetBytes("<override><Value>6</Value></override>");
        _ = XmlSerializer.Deserialize<GeneratedModel>(overrideUtf8.AsSpan(), overrideRoot, context);
        _ = XmlSerializer.Deserialize<GeneratedModel>(new System.Buffers.ReadOnlySequence<byte>(overrideUtf8), overrideRoot, context);
        _ = XmlSerializer.Deserialize<GeneratedModel>(new System.Buffers.ReadOnlySequence<byte>(System.Text.Encoding.UTF8.GetBytes(xml)), context);
        return XmlSerializer.Deserialize<GeneratedModel>("<override><Value>6</Value></override>", overrideRoot, context);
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
