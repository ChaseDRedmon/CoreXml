using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    /// <summary>
    /// Writes the XML element (or element contents when <see cref="XmlRootOverride.OmitRootElement"/> is
    /// <see langword="true"/>) for <paramref name="value"/> directly to the caller-owned writer using
    /// per-call root and inherited-namespace overrides without closing or disposing the writer.
    /// </summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize<T>(CoreXmlWriter writer, T value, XmlRootOverride rootOverride, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Serialize(writer, value, typeof(T), rootOverride, options);
    }

    /// <summary>
    /// Writes the XML element (or element contents when <see cref="XmlRootOverride.OmitRootElement"/> is
    /// <see langword="true"/>) for <paramref name="value"/> using the declared <paramref name="inputType"/>
    /// and per-call root and inherited-namespace overrides directly to the caller-owned writer without
    /// closing or disposing it.
    /// </summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize(CoreXmlWriter writer, object? value, Type inputType, XmlRootOverride rootOverride, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(inputType);
        _ = ValidateRootType(inputType);
        options = Prepare(options);
        ValidateRootOverride(rootOverride, options, allowOmitRootElement: true);
        if (TrySerializeWithContextFastPath(writer, value, inputType, rootOverride, options))
        {
            return;
        }
        if (rootOverride.IsDefault &&
            Internal.ReflectionFastWrite.TrySerializeToCoreWriter(writer, value, inputType, options, rootInfo: null))
        {
            return;
        }
        WriteRoot(writer, value, inputType, options, rootInfo: null, disposeWriter: false, rootOverride: rootOverride);
    }

    /// <summary>
    /// Writes the XML element (or element contents when <see cref="XmlRootOverride.OmitRootElement"/> is
    /// <see langword="true"/>) for <paramref name="value"/> directly to the caller-owned writer using the
    /// context's metadata and per-call root and inherited-namespace overrides without closing or disposing it.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static void Serialize<T>(CoreXmlWriter writer, T value, XmlRootOverride rootOverride, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(context);
        Serialize(writer, value, rootOverride, context.Options);
    }

    /// <summary>
    /// Writes the XML element (or element contents when <see cref="XmlRootOverride.OmitRootElement"/> is
    /// <see langword="true"/>) for <paramref name="value"/> using the declared <paramref name="inputType"/>,
    /// context metadata, and per-call root and inherited-namespace overrides directly to the caller-owned
    /// writer without closing or disposing it.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static void Serialize(CoreXmlWriter writer, object? value, Type inputType, XmlRootOverride rootOverride, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(inputType);
        Serialize(writer, value, inputType, rootOverride, context.Options);
    }

    /// <summary>
    /// Serializes <paramref name="value"/> to an XML string using per-call root and inherited-namespace overrides.
    /// </summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static string Serialize<T>(T value, XmlRootOverride rootOverride, XmlSerializerOptions? options = null)
    {
        options = Prepare(options);
        ValidateRootOverride(rootOverride, options, allowOmitRootElement: false);
        if (rootOverride.IsDefault) return Serialize(value, options);
        var output = new ArrayBufferWriter<byte>();
        if (options.TypeInfoResolver is XmlSerializerContext ctx &&
            Internal.RootOverrideFastPath.IsOptionsCompatible(options, ctx))
        {
            using CoreXmlWriter writer = CreateOwnedWriter(output, options);
            if (!TrySerializeWithContextFastPath(writer, value, typeof(T), rootOverride, options))
            {
                WriteRoot(writer, value, typeof(T), options, rootInfo: null, disposeWriter: false, rootOverride: rootOverride);
            }
            writer.Flush();
            return Encoding.UTF8.GetString(output.WrittenSpan);
        }
        WriteRoot(CreateOwnedWriter(output, options), value, typeof(T), options, rootInfo: null, disposeWriter: true, rootOverride: rootOverride);
        return Encoding.UTF8.GetString(output.WrittenSpan);
    }

    /// <summary>
    /// Serializes <paramref name="value"/> to an XML string using the context's metadata and per-call root
    /// and inherited-namespace overrides.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static string Serialize<T>(T value, XmlRootOverride rootOverride, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (rootOverride.IsDefault) return Serialize(value, context);
        return Serialize(value, rootOverride, context.Options);
    }

    /// <summary>
    /// Reads an XML element from the caller-owned reader using per-call root and inherited-namespace
    /// overrides without closing or disposing the reader.
    /// </summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(CoreXmlReader reader, XmlRootOverride rootOverride, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return (T?)Deserialize(reader, typeof(T), rootOverride, options);
    }

    /// <summary>
    /// Reads an XML element of the declared <paramref name="returnType"/> from the caller-owned reader
    /// using per-call root and inherited-namespace overrides without closing or disposing the reader.
    /// </summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(CoreXmlReader reader, Type returnType, XmlRootOverride rootOverride, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(returnType);
        _ = ValidateRootType(returnType);
        options = Prepare(options);
        ValidateRootOverride(rootOverride, options, allowOmitRootElement: false);
        if (options.TypeInfoResolver is XmlSerializerContext ctx &&
            Internal.RootOverrideFastPath.IsOptionsCompatible(options, ctx) &&
            TryDeserializeWithContextFastPath(reader, returnType, rootOverride, options, ctx, out object? contextFastValue))
        {
            return contextFastValue;
        }
        if (rootOverride.IsDefault &&
            Internal.ReflectionFastRead.TryDeserializeFromCoreReader(reader, returnType, options, rootInfo: null, out object? fastValue))
        {
            return fastValue;
        }
        return ReadRootCore(reader, returnType, options, rootInfo: null, rootOverride: rootOverride);
    }

    /// <summary>
    /// Reads an XML element from the caller-owned reader using the context's metadata and per-call root
    /// and inherited-namespace overrides without closing or disposing the reader.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static T? Deserialize<T>(CoreXmlReader reader, XmlRootOverride rootOverride, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(context);
        return Deserialize<T>(reader, rootOverride, context.Options);
    }

    /// <summary>
    /// Reads an XML element of the declared <paramref name="returnType"/> from the caller-owned reader
    /// using the context's metadata and per-call root and inherited-namespace overrides without closing
    /// or disposing the reader.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static object? Deserialize(CoreXmlReader reader, Type returnType, XmlRootOverride rootOverride, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        return Deserialize(reader, returnType, rootOverride, context.Options);
    }

    /// <summary>
    /// Deserializes an XML string into <typeparamref name="T"/> using per-call root and inherited-namespace overrides.
    /// </summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>([StringSyntax("Xml")] string xml, XmlRootOverride rootOverride, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        options = Prepare(options);
        ValidateRootOverride(rootOverride, options, allowOmitRootElement: false);
        if (rootOverride.IsDefault) return Deserialize<T>(xml, options);
        using var text = new StringReader(xml);
        using var reader = options.CreateReader(text);
        if (options.TypeInfoResolver is XmlSerializerContext ctx &&
            Internal.RootOverrideFastPath.IsOptionsCompatible(options, ctx) &&
            TryDeserializeWithContextFastPath(reader, typeof(T), rootOverride, options, ctx, out object? contextFastValue))
        {
            return (T?)contextFastValue;
        }
        return (T?)ReadRootCore(reader, typeof(T), options, rootInfo: null, rootOverride: rootOverride);
    }

    private static bool TrySerializeWithContextFastPath(
        CoreXmlWriter writer,
        object? value,
        Type inputType,
        XmlRootOverride rootOverride,
        XmlSerializerOptions options)
    {
        if (options.TypeInfoResolver is not XmlSerializerContext ctx ||
            !Internal.RootOverrideFastPath.IsOptionsCompatible(options, ctx))
        {
            return false;
        }

        if (rootOverride.IsDefault &&
            options.UseXsiTypeDiscriminator &&
            !Internal.RootOverrideFastPath.IsEligibleForContextFastPath(ctx, inputType))
        {
            return false;
        }

        return ctx.TrySerialize(inputType, value, writer, rootOverride);
    }

    private static bool TryDeserializeWithContextFastPath(
        CoreXmlReader reader,
        Type returnType,
        XmlRootOverride rootOverride,
        XmlSerializerOptions options,
        XmlSerializerContext context,
        out object? value)
    {
        value = null;
        if (reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed)
        {
            return false;
        }

        bool checkTrailing = reader.NodeType == CoreXmlNodeType.None || reader.Depth == 0;
        if (reader.MoveToContent() != CoreXmlNodeType.Element)
        {
            return false;
        }

        if (options.UseXsiTypeDiscriminator && reader.GetAttribute("type", Xsi) is not null)
        {
            return false;
        }

        bool handled;
        if (options.UseXsiTypeDiscriminator)
        {
            Internal.RootOverrideFastPath.FastPlan? xsiPlan =
                Internal.RootOverrideFastPath.TryGetXsiTypeReadPlan(context, returnType, rootOverride.DefaultElementNamespace);
            if (xsiPlan is null)
            {
                return false;
            }

            Internal.RootOverrideFastPath.RootOverrideCoreXmlReader guard =
                Internal.RootOverrideFastPath.RentXsiTypeGuard(reader, xsiPlan.NestedElementDiscriminators);
            try
            {
                handled = context.TryDeserialize(returnType, guard, rootOverride, out value);
            }
            finally
            {
                Internal.RootOverrideFastPath.ReturnXsiTypeGuard(guard);
            }
        }
        else
        {
            handled = context.TryDeserialize(returnType, reader, rootOverride, out value);
        }

        if (!handled)
        {
            return false;
        }

        ThrowIfReaderFailed(reader);
        if (checkTrailing)
        {
            CoreXmlNodeType trailing = reader.MoveToContent();
            ThrowIfReaderFailed(reader);
            if (trailing != CoreXmlNodeType.None)
            {
                ThrowError(reader, "Content after the root element.");
            }
        }

        return true;
    }

    /// <summary>
    /// Deserializes an XML string into <typeparamref name="T"/> using the context's metadata and per-call
    /// root and inherited-namespace overrides.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static T? Deserialize<T>([StringSyntax("Xml")] string xml, XmlRootOverride rootOverride, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(context);
        if (rootOverride.IsDefault) return Deserialize<T>(xml, context);
        return Deserialize<T>(xml, rootOverride, context.Options);
    }

    private static void ValidateRootOverride(XmlRootOverride rootOverride, XmlSerializerOptions options, bool allowOmitRootElement)
    {
        if (rootOverride.OmitRootElement && !allowOmitRootElement)
        {
            ThrowHelper.ThrowArgumentException("OmitRootElement is only supported when serializing to a CoreXmlWriter.", nameof(rootOverride));
        }

        if (rootOverride.RootName is not null && !XmlName.IsValidNCName(rootOverride.RootName, options.XmlEdition))
        {
            ThrowHelper.ThrowArgumentException($"'{rootOverride.RootName}' is not a valid XML NCName.", nameof(rootOverride));
        }

        if (rootOverride.Namespaces is { Count: > 0 } namespaces)
        {
            namespaces.ValidateForEdition(options.XmlEdition);
        }
    }

    private static XmlExpandedName ResolveRootName(Type type, XmlSerializerOptions options, ref XmlTypeInfo? rootInfo, XmlRootOverride rootOverride)
    {
        XmlExpandedName native = RootName(type, options, ref rootInfo);
        if (rootOverride.RootName is null && rootOverride.RootNamespace is null)
        {
            return native;
        }

        string name = rootOverride.RootName ?? native.Name;
        string ns = rootOverride.RootNamespace ?? native.Namespace;
        return new XmlExpandedName(name, ns);
    }
}
