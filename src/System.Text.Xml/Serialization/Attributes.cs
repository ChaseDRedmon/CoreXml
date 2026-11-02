namespace System.Text.Xml.Serialization;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class XmlSerializableAttribute(Type type) : Attribute
{
    public Type Type { get; } = type;
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class XmlRootAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    public string Namespace { get; set; } = "";
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class XmlElementAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    public string Namespace { get; set; } = "";
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class XmlAttributeAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    public string Namespace { get; set; } = "";
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class XmlTextAttribute : Attribute;

[AttributeUsage(AttributeTargets.Property)]
public sealed class XmlIgnoreAttribute : Attribute;

[AttributeUsage(AttributeTargets.Property)]
public sealed class XmlRequiredAttribute : Attribute;

public abstract class XmlSerializerContext : Metadata.IXmlTypeInfoResolver
{
    public abstract Metadata.XmlTypeInfo? GetTypeInfo(Type type);
}

/// <summary>Converts the contents of an XML element. Read must consume exactly that element.</summary>
public abstract class XmlConverter
{
    public abstract Type Type { get; }
    internal abstract object? ReadCore(global::System.Xml.XmlReader reader, XmlSerializerOptions options);
    internal abstract void WriteCore(global::System.Xml.XmlWriter writer, object value, XmlSerializerOptions options);
}

public abstract class XmlConverter<T> : XmlConverter
{
    public sealed override Type Type => typeof(T);
    public abstract T? Read(global::System.Xml.XmlReader reader, XmlSerializerOptions options);
    public abstract void Write(global::System.Xml.XmlWriter writer, T value, XmlSerializerOptions options);
    internal sealed override object? ReadCore(global::System.Xml.XmlReader reader, XmlSerializerOptions options) => Read(reader, options);
    internal sealed override void WriteCore(global::System.Xml.XmlWriter writer, object value, XmlSerializerOptions options) => Write(writer, (T)value, options);
}
