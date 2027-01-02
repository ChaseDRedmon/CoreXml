using System.Diagnostics.CodeAnalysis;
using CoreXml.Dom;
using CoreXml.Nodes;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

public static partial class XmlSerializer
{
    private const string RucNodeMessage = "Nested XML contracts may reflect over members removed by trimming.";
    private const string RdcNodeMessage = "XML collection construction and nested contracts may require runtime code generation.";

    /// <summary>Serializes <paramref name="value"/> directly into an owned <see cref="XmlElementNode"/> using reflection or configured <paramref name="options"/>.</summary>
    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    public static XmlElementNode SerializeToNode<T>(T value, XmlSerializerOptions? options = null)
    {
        byte[] utf8 = SerializeToUtf8Bytes(value, options);
        return XmlElementNode.Parse(utf8, options);
    }

    /// <summary>Serializes <paramref name="value"/> directly into an owned <see cref="XmlElementNode"/> using the specified declared <paramref name="inputType"/>.</summary>
    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    public static XmlElementNode SerializeToNode(object? value, Type inputType, XmlSerializerOptions? options = null)
    {
        byte[] utf8 = SerializeToUtf8Bytes(value, inputType, options);
        return XmlElementNode.Parse(utf8, options);
    }

    /// <summary>Serializes <paramref name="value"/> directly into an owned <see cref="XmlElementNode"/> with an explicit root override.</summary>
    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    public static XmlElementNode SerializeToNode<T>(T value, XmlRootOverride rootOverride, XmlSerializerOptions? options = null)
    {
        string xml = Serialize(value, rootOverride, options);
        return XmlElementNode.Parse(xml, options);
    }

    /// <summary>Serializes <paramref name="value"/> directly into an owned <see cref="XmlElementNode"/> using explicit typed metadata.</summary>
    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    public static XmlElementNode SerializeToNode<T>(T value, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        byte[] utf8 = SerializeToUtf8Bytes(value, options, typeInfo);
        return XmlElementNode.Parse(utf8, options);
    }

    /// <summary>Serializes <paramref name="value"/> directly into an owned <see cref="XmlElementNode"/> using explicit metadata.</summary>
    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    public static XmlElementNode SerializeToNode(object? value, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        byte[] utf8 = SerializeToUtf8Bytes(value, options, typeInfo);
        return XmlElementNode.Parse(utf8, options);
    }

    /// <summary>Serializes <paramref name="value"/> directly into an owned <see cref="XmlElementNode"/> using a source-generated <see cref="XmlSerializerContext"/> (AOT-safe).</summary>
    public static XmlElementNode SerializeToNode<T>(T value, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        byte[] utf8 = SerializeToUtf8Bytes(value, context);
        return XmlElementNode.Parse(utf8, context.Options);
    }

    /// <summary>Serializes <paramref name="value"/> directly into an owned <see cref="XmlElementNode"/> using a source-generated <see cref="XmlSerializerContext"/> (AOT-safe).</summary>
    public static XmlElementNode SerializeToNode(object? value, Type inputType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        byte[] utf8 = SerializeToUtf8Bytes(value, inputType, context);
        return XmlElementNode.Parse(utf8, context.Options);
    }

    /// <summary>Serializes <paramref name="value"/> directly into an owned <see cref="XmlElementNode"/> using a source-generated <see cref="XmlSerializerContext"/> and root override (AOT-safe).</summary>
    public static XmlElementNode SerializeToNode<T>(T value, XmlRootOverride rootOverride, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string xml = Serialize(value, rootOverride, context);
        return XmlElementNode.Parse(xml, context.Options);
    }

    // -------------------------------------------------------------------------
    // Internal Bridge Helpers for XmlElementNode.Deserialize & XmlElementView.Deserialize
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    internal static T? DeserializeNode<T>(XmlElementNode node, XmlSerializerOptions? options)
    {
        byte[] utf8 = WriteNodeToUtf8Bytes(node, options);
        return Deserialize<T>(utf8.AsSpan(), options);
    }

    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    internal static object? DeserializeNode(XmlElementNode node, Type returnType, XmlSerializerOptions? options)
    {
        byte[] utf8 = WriteNodeToUtf8Bytes(node, options);
        return Deserialize(utf8.AsSpan(), returnType, options);
    }

    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    internal static T? DeserializeNode<T>(XmlElementNode node, XmlRootOverride rootOverride, XmlSerializerOptions? options)
    {
        string xml = Encoding.UTF8.GetString(WriteNodeToUtf8Bytes(node, options));
        return Deserialize<T>(xml, rootOverride, options);
    }

    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    internal static T? DeserializeNode<T>(XmlElementNode node, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        byte[] utf8 = WriteNodeToUtf8Bytes(node, options);
        return Deserialize(utf8.AsSpan(), options, typeInfo);
    }

    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    internal static object? DeserializeNode(XmlElementNode node, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        byte[] utf8 = WriteNodeToUtf8Bytes(node, options);
        return Deserialize(utf8.AsSpan(), options, typeInfo);
    }

    internal static T? DeserializeNode<T>(XmlElementNode node, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        byte[] utf8 = WriteNodeToUtf8Bytes(node, context.Options);
        return Deserialize<T>(utf8.AsSpan(), context);
    }

    internal static object? DeserializeNode(XmlElementNode node, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        byte[] utf8 = WriteNodeToUtf8Bytes(node, context.Options);
        return Deserialize(utf8.AsSpan(), returnType, context);
    }

    internal static T? DeserializeNode<T>(XmlElementNode node, XmlRootOverride rootOverride, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string xml = Encoding.UTF8.GetString(WriteNodeToUtf8Bytes(node, context.Options));
        return Deserialize<T>(xml, rootOverride, context);
    }

    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    internal static T? DeserializeView<T>(XmlElementView view, XmlSerializerOptions? options)
    {
        if (CanDeserializeRawSpan(view, options))
        {
            ReadOnlySpan<byte> raw = view.OwnerDocument.EnterReadRawSpan(view.DocumentOrder);
            try { return Deserialize<T>(raw, options); }
            finally { view.OwnerDocument.ExitRead(); }
        }
        byte[] utf8 = WriteViewToUtf8Bytes(view, options);
        return Deserialize<T>(utf8.AsSpan(), options);
    }

    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    internal static object? DeserializeView(XmlElementView view, Type returnType, XmlSerializerOptions? options)
    {
        if (CanDeserializeRawSpan(view, options))
        {
            ReadOnlySpan<byte> raw = view.OwnerDocument.EnterReadRawSpan(view.DocumentOrder);
            try { return Deserialize(raw, returnType, options); }
            finally { view.OwnerDocument.ExitRead(); }
        }
        byte[] utf8 = WriteViewToUtf8Bytes(view, options);
        return Deserialize(utf8.AsSpan(), returnType, options);
    }

    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    internal static T? DeserializeView<T>(XmlElementView view, XmlRootOverride rootOverride, XmlSerializerOptions? options)
    {
        string xml;
        if (CanDeserializeRawSpan(view, options))
        {
            ReadOnlySpan<byte> raw = view.OwnerDocument.EnterReadRawSpan(view.DocumentOrder);
            try { xml = Encoding.UTF8.GetString(raw); }
            finally { view.OwnerDocument.ExitRead(); }
        }
        else
        {
            xml = Encoding.UTF8.GetString(WriteViewToUtf8Bytes(view, options));
        }
        return Deserialize<T>(xml, rootOverride, options);
    }

    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    internal static T? DeserializeView<T>(XmlElementView view, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        if (CanDeserializeRawSpan(view, options))
        {
            ReadOnlySpan<byte> raw = view.OwnerDocument.EnterReadRawSpan(view.DocumentOrder);
            try { return Deserialize(raw, options, typeInfo); }
            finally { view.OwnerDocument.ExitRead(); }
        }
        byte[] utf8 = WriteViewToUtf8Bytes(view, options);
        return Deserialize(utf8.AsSpan(), options, typeInfo);
    }

    [RequiresUnreferencedCode(RucNodeMessage)]
    [RequiresDynamicCode(RdcNodeMessage)]
    internal static object? DeserializeView(XmlElementView view, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        if (CanDeserializeRawSpan(view, options))
        {
            ReadOnlySpan<byte> raw = view.OwnerDocument.EnterReadRawSpan(view.DocumentOrder);
            try { return Deserialize(raw, options, typeInfo); }
            finally { view.OwnerDocument.ExitRead(); }
        }
        byte[] utf8 = WriteViewToUtf8Bytes(view, options);
        return Deserialize(utf8.AsSpan(), options, typeInfo);
    }

    internal static T? DeserializeView<T>(XmlElementView view, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (CanDeserializeRawSpan(view, context.Options))
        {
            ReadOnlySpan<byte> raw = view.OwnerDocument.EnterReadRawSpan(view.DocumentOrder);
            try { return Deserialize<T>(raw, context); }
            finally { view.OwnerDocument.ExitRead(); }
        }
        byte[] utf8 = WriteViewToUtf8Bytes(view, context.Options);
        return Deserialize<T>(utf8.AsSpan(), context);
    }

    internal static object? DeserializeView(XmlElementView view, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (CanDeserializeRawSpan(view, context.Options))
        {
            ReadOnlySpan<byte> raw = view.OwnerDocument.EnterReadRawSpan(view.DocumentOrder);
            try { return Deserialize(raw, returnType, context); }
            finally { view.OwnerDocument.ExitRead(); }
        }
        byte[] utf8 = WriteViewToUtf8Bytes(view, context.Options);
        return Deserialize(utf8.AsSpan(), returnType, context);
    }

    internal static T? DeserializeView<T>(XmlElementView view, XmlRootOverride rootOverride, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string xml;
        if (CanDeserializeRawSpan(view, context.Options))
        {
            ReadOnlySpan<byte> raw = view.OwnerDocument.EnterReadRawSpan(view.DocumentOrder);
            try { xml = Encoding.UTF8.GetString(raw); }
            finally { view.OwnerDocument.ExitRead(); }
        }
        else
        {
            xml = Encoding.UTF8.GetString(WriteViewToUtf8Bytes(view, context.Options));
        }
        return Deserialize<T>(xml, rootOverride, context);
    }

    private static bool CanDeserializeRawSpan(XmlElementView view, XmlSerializerOptions? options) =>
        !(options?.IsXml11 ?? false) &&
        (view.Parent is null || !view.OwnerDocument.HasAncestorDeclarations(view.DocumentOrder));

    private static byte[] WriteNodeToUtf8Bytes(XmlElementNode node, XmlSerializerOptions? options)
    {
        XmlSerializerOptions prepared = PrepareOptions(options);
        using var pooled = new XmlPooledBufferWriter(256);
        using (Stream ws = pooled.AsWriteStream())
        using (CoreXmlWriter writer = prepared.CreateCandidateWriter(ws))
        {
            if (prepared.IsXml11 || !prepared.OmitXmlDeclaration)
                writer.WriteStartDocument();
            node.WriteTo(writer);
            writer.Flush();
        }
        return pooled.ToArray();
    }

    private static byte[] WriteViewToUtf8Bytes(XmlElementView view, XmlSerializerOptions? options)
    {
        XmlSerializerOptions prepared = PrepareOptions(options);
        using var buffer = new XmlPooledBufferWriter(Math.Max(256, view.RawUtf8Length + 64));
        using (var writer = new Utf8XmlWriter(
            buffer,
            new XmlWriterOptions
            {
                XmlEdition = prepared.XmlEdition,
                XmlVersion = prepared.XmlVersion,
                MaxDepth = Math.Max(64, prepared.MaxDepth),
                MaxNameLength = Math.Max(4096, prepared.MaxNameLength),
                MaxAttributes = Math.Max(256, prepared.MaxAttributes),
                MaxDocumentBytes = Math.Max(16 * 1024 * 1024, (long)view.RawUtf8Length * 2 + 4096),
                NamespaceMode = true,
                LexicalMode = true,
            }))
        {
            if (prepared.IsXml11)
                writer.XmlDeclaration(includeEncoding: false, standalone: null);
            view.WriteTo(writer);
            writer.Complete();
        }
        return buffer.WrittenSpan.ToArray();
    }
}
