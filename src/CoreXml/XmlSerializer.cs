using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

/// <summary>XML-first serialization. Object members are matched by expanded name, never by prefix.</summary>
public static partial class XmlSerializer
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    internal static readonly XmlSerializerOptions DefaultOptions = CreateDefault();

    private static XmlSerializerOptions CreateDefault()
    {
        var options = new XmlSerializerOptions();
        options.MakeReadOnly();
        return options;
    }

    private static XmlSerializerOptions Prepare(XmlSerializerOptions? options)
    {
        options ??= DefaultOptions;
        options.MakeReadOnly();
        return options;
    }

    internal static XmlSerializerOptions PrepareOptions(XmlSerializerOptions? options) => Prepare(options);

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeStreamWithByteReader(Stream xml, Type returnType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out object? value)
    {
        value = null;
        if (!Internal.Platform.StreamCompat.IsDirectMemoryReadStream(xml) || options.AllowDtd || options.IsXml11)
            return false;
        long startPos = xml.Position;
        long remaining = xml.Length - startPos;
        if (remaining <= 0 || remaining > 16 * 1024 * 1024)
            return false;

        int expected = (int)remaining;
        byte[] rented = ArrayPool<byte>.Shared.Rent(expected);
        try
        {
            int total = xml.ReadAtLeast(rented.AsSpan(0, expected), expected, throwOnEndOfStream: false);
            ReadOnlySpan<byte> payload = rented.AsSpan(0, total);
            if (Internal.XmlInputRouteClassifier.ClassifyUtf8ByteHeader(payload, options) == Internal.XmlByteRouteKind.ConformanceFallback ||
                !ByteReaderEligible(payload, options))
            {
                xml.Position = startPos;
                return false;
            }
            using var byteReader = new Internal.Reader.Utf8CoreXmlReader(rented, total, options, normalizeParserFailures: true, validatedUtf8: true);
            value = ReadRoot(byteReader, returnType, options, rootInfo);
            return true;
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(rented);
        }
    }

    // All synchronous registrations use the actual owned writer without probing collaborators.
    // Writer faults are terminal (no cleanup I/O); healthy model-failure cleanup still closes.
    private static CoreXmlWriter CreateOwnedWriter(Stream output, XmlSerializerOptions options)
        => options.CreateCandidateWriter(output);

    private static CoreXmlWriter CreateOwnedWriter(TextWriter output, XmlSerializerOptions options)
        => options.CreateCandidateWriter(output);

    private static CoreXmlWriter CreateOwnedWriter(IBufferWriter<byte> output, XmlSerializerOptions options)
        => options.CreateCandidateWriter(output);

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static string Serialize<T>(T value, XmlSerializerOptions? options = null) =>
        typeof(T).IsValueType && Internal.ReflectionFastWrite.TrySerializeToString(in value, options, rootInfo: null, out string? fastXml)
            ? fastXml!
            : Serialize(value, typeof(T), options);

    /// <summary>Serializes with explicit options and an authoritative, operation-local root definition.</summary>
    /// <remarks>Metadata is last to reduce conflicts with existing overloads. Self-recursive object contracts use the same definition; other types use options. No metadata is inserted into the options cache.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static string Serialize<T>(T value, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToString(in value, options, typeInfo, out string? fastXml))
            return fastXml!;
        var buffer = new StringBuilder();
        using var text = new StringWriter(buffer, CultureInfo.InvariantCulture);
        WriteRoot(CreateOwnedWriter(text, options), value, typeof(T), options, typeInfo);
        return buffer.ToString();
    }

    /// <summary>Serializes using metadata.Type as the declared root, with explicit options and operation-local metadata.</summary>
    /// <remarks>Metadata does not imply an options owner. Incompatible values retain existing converter/polymorphism checks; failure does not roll back options or user effects.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static string Serialize(object? value, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToString(value, type, options, typeInfo, out string? fastXml))
            return fastXml!;
        var buffer = new StringBuilder();
        using var text = new StringWriter(buffer, CultureInfo.InvariantCulture);
        WriteRoot(CreateOwnedWriter(text, options), value, type, options, typeInfo);
        return buffer.ToString();
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static string Serialize(object? value, Type inputType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        _ = ValidateRootType(inputType);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToString(value, inputType, options, rootInfo: null, out string? fastXml))
            return fastXml!;
        var buffer = new StringBuilder();
        using var text = new StringWriter(buffer, CultureInfo.InvariantCulture);
        WriteRoot(CreateOwnedWriter(text, options), value, inputType, options);
        return buffer.ToString();
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static byte[] SerializeToUtf8Bytes<T>(T value, XmlSerializerOptions? options = null)
    {
        if (Internal.ReflectionFastWrite.TrySerializeToBytes(in value, options, rootInfo: null, out byte[]? fastBytes))
            return fastBytes!;
        return SerializeToUtf8BytesCore(value, typeof(T), Prepare(options));
    }

    /// <summary>Serializes to UTF-8 without a BOM using the supplied declared root type and actual options.</summary>
    /// <remarks>Null options use the shared defaults. This owned-buffer convenience does not bound output size.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static byte[] SerializeToUtf8Bytes(object? value, Type inputType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        _ = ValidateRootType(inputType);
        if (Internal.ReflectionFastWrite.TrySerializeToBytes(value, inputType, options, rootInfo: null, out byte[]? fastBytes))
            return fastBytes!;
        return SerializeToUtf8BytesCore(value, inputType, Prepare(options));
    }

    /// <summary>Serializes to UTF-8 without a BOM using explicit options and operation-local typed metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static byte[] SerializeToUtf8Bytes<T>(T value, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        if (Internal.ReflectionFastWrite.TrySerializeToBytes(in value, options, typeInfo, out byte[]? fastBytes))
            return fastBytes!;
        return SerializeToUtf8BytesCore(value, typeof(T), Prepare(options), typeInfo);
    }

    /// <summary>Serializes to UTF-8 without a BOM using metadata.Type as the root and required explicit options.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static byte[] SerializeToUtf8Bytes(object? value, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        if (Internal.ReflectionFastWrite.TrySerializeToBytes(value, type, options, typeInfo, out byte[]? fastBytes))
            return fastBytes!;
        return SerializeToUtf8BytesCore(value, type, Prepare(options), typeInfo);
    }

    private static byte[] SerializeToUtf8BytesCore(object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo = null)
    {
        // Do not probe converters (including factories) or metadata ahead of their native precedence.
        // Options are the actual frozen operation options, not defaults inferred from a context or handler.
        if (!options.IsXml11 && options.OmitXmlDeclaration && options.Converters.Count == 0 && !options.HasNamespacePrefixes && !options.IgnoreNullValues &&
            (!options.WriteIndented || rootInfo?.SerializeHandler is not null || options.TypeInfoResolver is XmlSerializerContext) &&
            options.DefaultIgnoreCondition == XmlIgnoreCondition.Never && !options.IgnoreReferenceCycles && options.ReferenceHandler is null &&
            options.MaxDepth >= 2 && value is not null && value.GetType() == type &&
            !Scalar.IsSupported(type) && options.GetCollection(type).ItemType is null)
        {
            var info = rootInfo ?? options.GetTypeInfoCore(type);
            bool hasNullable = info.HasDirectNullableProperty;
            if (info.Type == type && info.SerializeHandler is { } handler &&
                (!hasNullable || !options.RespectNullableAnnotations) &&
                (!options.WriteIndented || info.IsFlatIndentedDirectEligible))
            {
                VerifySelectedEditionName(info.RootName.Name, options);
                VerifySelectedEditionMemberNames(info, options);
                bool defaultNamespace = info.RootName.Namespace.Length != 0;
                int maxNameLength = Math.Max(info.RootName.Name.Length, info.DirectMaxPropertyNameLength);
                if (hasNullable) maxNameLength = Math.Max(maxNameLength, "xmlns:xsi".Length);
                if (defaultNamespace) maxNameLength = Math.Max(maxNameLength, "xmlns".Length);
                int attributeCount = info.DirectAttributeCount;
                using var buffer = new XmlPooledBufferWriter();
                using var writer = new Utf8XmlWriter(buffer, options.MaxDepth, maxNameLength,
                    maxAttributes: Math.Max(attributeCount, hasNullable ? 2 : 0) + (defaultNamespace ? 1 : 0), maxDocumentBytes: long.MaxValue,
                    namespaceMode: hasNullable || defaultNamespace, lexicalMode: false, maxPendingTagBytes: long.MaxValue,
                    spaceBeforeEmptyClose: hasNullable || defaultNamespace || attributeCount != 0, fourthEdition: options.FourthEdition,
                    flatChildLayout: options.WriteIndented ? GetLayout(CoreXmlSpace.None, 1, options) : null);
                handler(writer, value);
                writer.Complete();
                return buffer.ToArray();
            }
            // Keep the original explicit-root authority. Implicit lookup above uses the same cached
            // instance as RootName/ResolveTypeInfo below, including misses/faults; never retry a resolver.
        }
        using var output = new XmlPooledBufferWriter();
        WriteRoot(CreateOwnedWriter(output, options), value, type, options, rootInfo);
        return output.ToArray();
    }

    /// <summary>Writes UTF-8 without a BOM with explicit options and operation-local metadata; leaves the stream open. Errors may leave partial output.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize<T>(Stream utf8Xml, T value, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToStream(utf8Xml, in value, options, typeInfo))
        {
            utf8Xml.Flush();
            return;
        }
        WriteRoot(CreateOwnedWriter(utf8Xml, options), value, typeof(T), options, typeInfo);
    }

    /// <summary>Writes UTF-8 without a BOM using metadata.Type as the root; leaves the stream open. Failure may leave partial output.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize(Stream utf8Xml, object? value, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToStream(utf8Xml, value, type, options, typeInfo))
        {
            utf8Xml.Flush();
            return;
        }
        WriteRoot(CreateOwnedWriter(utf8Xml, options), value, type, options, typeInfo);
    }

    /// <summary>Writes UTF-8 without a BOM; leaves the caller's stream open. Errors may leave partial output.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize<T>(Stream utf8Xml, T value, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToStream(utf8Xml, in value, options, rootInfo: null))
        {
            utf8Xml.Flush();
            return;
        }
        WriteRoot(CreateOwnedWriter(utf8Xml, options), value, typeof(T), options);
    }

    /// <summary>Writes UTF-8 without a BOM using the declared root type; leaves the caller's stream open.</summary>
    /// <remarks>Null options use the shared defaults. Errors may leave partial output and do not roll back caller effects.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize(Stream utf8Xml, object? value, Type inputType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(inputType);
        _ = ValidateRootType(inputType);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToStream(utf8Xml, value, inputType, options, rootInfo: null))
        {
            utf8Xml.Flush();
            return;
        }
        WriteRoot(CreateOwnedWriter(utf8Xml, options), value, inputType, options);
    }

    /// <summary>Writes UTF-8 without a BOM directly to <paramref name="utf8Xml"/>. Errors may leave partial output.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize<T>(IBufferWriter<byte> utf8Xml, T value, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToBufferWriterBounded(in value, options, rootInfo: null, utf8Xml, int.MaxValue))
            return;
        WriteRoot(CreateOwnedWriter(utf8Xml, options), value, typeof(T), options);
    }

    /// <summary>Writes UTF-8 without a BOM using the declared root type directly to <paramref name="utf8Xml"/>.</summary>
    /// <remarks>Null options use the shared defaults. Errors may leave partial output and do not roll back caller effects.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize(IBufferWriter<byte> utf8Xml, object? value, Type inputType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(inputType);
        _ = ValidateRootType(inputType);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToBufferWriterBounded(value, inputType, options, rootInfo: null, utf8Xml, int.MaxValue))
            return;
        WriteRoot(CreateOwnedWriter(utf8Xml, options), value, inputType, options);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(string xml, XmlSerializerOptions? options = null) =>
        typeof(T).IsValueType && Internal.ReflectionFastRead.TryDeserializeString<T>(xml, options, rootInfo: null, out T? fastValue)
            ? fastValue
            : (T?)Deserialize(xml, typeof(T), options);

    /// <summary>Reads a complete decoded XML document using the declared generic type and actual options.</summary>
    /// <remarks>Copies the selected characters before serializer effects; no zero-copy, total-memory bound or rollback is implied.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>([StringSyntax("Xml")] ReadOnlySpan<char> xml, XmlSerializerOptions? options = null) =>
        typeof(T).IsValueType && Internal.ReflectionFastRead.TryDeserializeChars<T>(xml, options, rootInfo: null, out T? fastValue, requireCachedPlan: true)
            ? fastValue
            : (T?)Deserialize(xml, typeof(T), options);

    /// <summary>Reads a complete decoded XML document using typed metadata and explicit options.</summary>
    /// <remarks>Copies selected characters after argument/root validation; metadata is operation-local and has no options owner. No zero-copy, total-memory bound or rollback is implied.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>([StringSyntax("Xml")] ReadOnlySpan<char> xml, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo) =>
        typeof(T).IsValueType && Internal.ReflectionFastRead.TryDeserializeCharsWithExplicitInfo<T>(xml, options, typeInfo, out T? fastValue)
            ? fastValue
            : (T?)Deserialize(xml, options, (XmlTypeInfo)typeInfo);

    /// <summary>Deserializes with explicit options and an authoritative, operation-local root definition.</summary>
    /// <remarks>Requires non-null options; metadata does not imply an options owner. Owned reader policies and reached dependency resolution remain in force.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(string xml, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        if (Internal.ReflectionFastRead.TryDeserializeChars<T>(xml.AsSpan(), options, typeInfo, out T? fastValue))
            return fastValue;
        using var text = new StringReader(xml);
        using var reader = options.CreateSerializerReader(text);
        return (T?)ReadRoot(reader, typeof(T), options, typeInfo);
    }

    /// <summary>Deserializes using metadata.Type as the declared root, with explicit options and the selected decoded XML reader policy.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(string xml, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        if (Internal.ReflectionFastRead.TryDeserializeChars(xml.AsSpan(), type, options, typeInfo, out object? fastValue))
            return fastValue;
        using var text = new StringReader(xml);
        using var reader = options.CreateSerializerReader(text);
        return ReadRoot(reader, type, options, typeInfo);
    }

    /// <summary>Copies decoded characters to an owned string, then reads a complete document using metadata.Type and explicit options.</summary>
    /// <remarks>Metadata remains operation-local and does not imply an options owner. No zero-copy, total-memory bound or rollback is implied.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize([StringSyntax("Xml")] ReadOnlySpan<char> xml, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        if (Internal.ReflectionFastRead.TryDeserializeChars(xml, type, options, typeInfo, out object? fastValue, requireCachedPlan: true))
            return fastValue;
        return Deserialize(xml.ToString(), options, typeInfo);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(string xml, Type returnType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(returnType);
        _ = ValidateRootType(returnType);
        options = Prepare(options);
        if (Internal.ReflectionFastRead.TryDeserializeChars(xml.AsSpan(), returnType, options, rootInfo: null, out object? fastValue))
            return fastValue;
        using var text = new StringReader(xml);
        using var reader = options.CreateSerializerReader(text);
        return ReadRoot(reader, returnType, options);
    }

    /// <summary>Copies the selected decoded characters to an owned string, then reads a complete XML document using the declared type.</summary>
    /// <remarks>Encoding declarations do not re-decode text. Null options use the shared defaults; no zero-copy, total-memory bound or rollback is implied.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize([StringSyntax("Xml")] ReadOnlySpan<char> xml, Type returnType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        _ = ValidateRootType(returnType);
        if (Internal.ReflectionFastRead.TryDeserializeChars(xml, returnType, options, rootInfo: null, out object? fastValue, requireCachedPlan: true))
            return fastValue;
        return Deserialize(xml.ToString(), returnType, options);
    }

    /// <summary>Reads using the selected byte-reader profile (strict UTF-8/UTF-16 by default with DTDs prohibited). Leaves the caller's stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(Stream xml, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        options = Prepare(options);
        if (Internal.ReflectionFastRead.TryDeserializeStream<T>(xml, options, rootInfo: null, out T? fastValue))
            return fastValue;
        using var reader = options.CreateSerializerReader(xml);
        return (T?)ReadRoot(reader, typeof(T), options);
    }

    /// <summary>Reads with explicit options and operation-local metadata using the selected byte-reader profile; leaves the caller's stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(Stream xml, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        if (Internal.ReflectionFastRead.TryDeserializeStream<T>(xml, options, typeInfo, out T? fastValue))
            return fastValue;
        using var reader = options.CreateSerializerReader(xml);
        return (T?)ReadRoot(reader, typeof(T), options, typeInfo);
    }

    /// <summary>Reads using metadata.Type as the root and explicit options, using the selected byte-reader profile; leaves the stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(Stream xml, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        if (Internal.ReflectionFastRead.TryDeserializeStream(xml, type, options, typeInfo, out object? fastValue))
            return fastValue;
        using var reader = options.CreateSerializerReader(xml);
        return ReadRoot(reader, type, options, typeInfo);
    }

    /// <summary>Reads a complete XML document using the declared type and selected byte-reader profile; leaves the stream open.</summary>
    /// <remarks>Null options use the shared defaults. Failures do not roll back input consumption or model effects.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(Stream xml, Type returnType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(returnType);
        _ = ValidateRootType(returnType);
        options = Prepare(options);
        if (Internal.ReflectionFastRead.TryDeserializeStream(xml, returnType, options, rootInfo: null, out object? fastValue))
            return fastValue;
        using var reader = options.CreateSerializerReader(xml);
        return ReadRoot(reader, returnType, options);
    }

    /// <summary>Contiguous input convenience API. Currently copies to an owned stream; no zero-copy claim.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions? options = null)
    {
        options = Prepare(options);
        Internal.XmlByteRouteKind route = Internal.XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf8Xml, options);
        if (route == Internal.XmlByteRouteKind.FastUtf8Eligible &&
            Internal.ReflectionFastRead.TryDeserializeSpan<T>(utf8Xml, options, rootInfo: null, out T? fastValue))
            return fastValue;
        if (route != Internal.XmlByteRouteKind.ConformanceFallback && ByteReaderEligible(utf8Xml, options))
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
            try
            {
                utf8Xml.CopyTo(rented);
                using var byteReader = new Internal.Reader.Utf8CoreXmlReader(rented, utf8Xml.Length, options, normalizeParserFailures: true, validatedUtf8: true);
                return (T?)ReadRoot(byteReader, typeof(T), options);
            }
            finally { CoreXml.Internal.ZeroingArrayPool.Return(rented); }
        }
        byte[] fallbackRented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
        try
        {
            utf8Xml.CopyTo(fallbackRented);
            using var stream = new MemoryStream(fallbackRented, 0, utf8Xml.Length, writable: false);
            using var reader = options.CreateSerializerReader(stream);
            return (T?)ReadRoot(reader, typeof(T), options);
        }
        finally { CoreXml.Internal.ZeroingArrayPool.Return(fallbackRented); }
    }

    /// <summary>Reads a complete document from UTF-8 bytes using the declared type and selected byte-reader profile.</summary>
    /// <remarks>Null options use the shared defaults. Failures do not roll back model effects.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(ReadOnlySpan<byte> utf8Xml, Type returnType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        _ = ValidateRootType(returnType);
        options = Prepare(options);
        Internal.XmlByteRouteKind route = Internal.XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf8Xml, options);
        if (route == Internal.XmlByteRouteKind.FastUtf8Eligible &&
            Internal.ReflectionFastRead.TryDeserializeSpan(utf8Xml, returnType, options, rootInfo: null, out object? fastValue))
            return fastValue;
        if (route != Internal.XmlByteRouteKind.ConformanceFallback && ByteReaderEligible(utf8Xml, options))
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
            try
            {
                utf8Xml.CopyTo(rented);
                using var byteReader = new Internal.Reader.Utf8CoreXmlReader(rented, utf8Xml.Length, options, normalizeParserFailures: true, validatedUtf8: true);
                return ReadRoot(byteReader, returnType, options);
            }
            finally { CoreXml.Internal.ZeroingArrayPool.Return(rented); }
        }
        byte[] fallbackRented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
        try
        {
            utf8Xml.CopyTo(fallbackRented);
            using var stream = new MemoryStream(fallbackRented, 0, utf8Xml.Length, writable: false);
            using var reader = options.CreateSerializerReader(stream);
            return ReadRoot(reader, returnType, options);
        }
        finally { CoreXml.Internal.ZeroingArrayPool.Return(fallbackRented); }
    }

    /// <summary>Reads UTF-8 bytes with explicit options and metadata using the selected byte-reader profile.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        Internal.XmlByteRouteKind route = Internal.XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf8Xml, options);
        if (route == Internal.XmlByteRouteKind.FastUtf8Eligible &&
            Internal.ReflectionFastRead.TryDeserializeSpan<T>(utf8Xml, options, typeInfo, out T? fastValue))
            return fastValue;
        if (route != Internal.XmlByteRouteKind.ConformanceFallback && ByteReaderEligible(utf8Xml, options))
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
            try
            {
                utf8Xml.CopyTo(rented);
                using var byteReader = new Internal.Reader.Utf8CoreXmlReader(rented, utf8Xml.Length, options, normalizeParserFailures: true, validatedUtf8: true);
                return (T?)ReadRoot(byteReader, typeof(T), options, typeInfo);
            }
            finally { CoreXml.Internal.ZeroingArrayPool.Return(rented); }
        }
        byte[] fallbackRented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
        try
        {
            utf8Xml.CopyTo(fallbackRented);
            using var stream = new MemoryStream(fallbackRented, 0, utf8Xml.Length, writable: false);
            using var reader = options.CreateSerializerReader(stream);
            return (T?)ReadRoot(reader, typeof(T), options, typeInfo);
        }
        finally { CoreXml.Internal.ZeroingArrayPool.Return(fallbackRented); }
    }

    /// <summary>Reads UTF-8 bytes using metadata.Type and explicit options with the selected byte-reader profile.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        _ = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        Internal.XmlByteRouteKind route = Internal.XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf8Xml, options);
        if (route == Internal.XmlByteRouteKind.FastUtf8Eligible &&
            Internal.ReflectionFastRead.TryDeserializeSpan(utf8Xml, typeInfo.Type, options, typeInfo, out object? fastValue))
            return fastValue;
        if (route != Internal.XmlByteRouteKind.ConformanceFallback && ByteReaderEligible(utf8Xml, options))
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
            try
            {
                utf8Xml.CopyTo(rented);
                using var byteReader = new Internal.Reader.Utf8CoreXmlReader(rented, utf8Xml.Length, options, normalizeParserFailures: true, validatedUtf8: true);
                return ReadRoot(byteReader, typeInfo.Type, options, typeInfo);
            }
            finally { CoreXml.Internal.ZeroingArrayPool.Return(rented); }
        }
        byte[] fallbackRented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
        try
        {
            utf8Xml.CopyTo(fallbackRented);
            using var stream = new MemoryStream(fallbackRented, 0, utf8Xml.Length, writable: false);
            using var reader = options.CreateSerializerReader(stream);
            return ReadRoot(reader, typeInfo.Type, options, typeInfo);
        }
        finally { CoreXml.Internal.ZeroingArrayPool.Return(fallbackRented); }
    }

    /// <summary>Serializes using the context's owned options and existing XML contracts.</summary>
    public static string Serialize<T>(T value, XmlSerializerContext context)
    {
        if (typeof(T).IsValueType && context is Internal.IXmlTypedFastPath<T> typed && context.Options.OmitXmlDeclaration && typed.TrySerializeToString(in value, out string? xml))
            return xml!;
        return Serialize(value, typeof(T), context);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static string Serialize(object? value, Type inputType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(inputType);
        if (context.Options.OmitXmlDeclaration && context.TrySerializeToString(inputType, value, out string? xml)) return xml!;
        return Serialize(value, inputType, context.Options);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static byte[] SerializeToUtf8Bytes<T>(T value, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (typeof(T).IsValueType && context.Options.OmitXmlDeclaration && context is Internal.IXmlTypedFastPath<T> typed && typed.TrySerialize(in value, out byte[]? typedBytes))
            return typedBytes!;
        if (context.Options.OmitXmlDeclaration && context.TrySerialize(typeof(T), value, out byte[]? bytes)) return bytes!;
        return SerializeToUtf8Bytes(value, context.Options);
    }

    /// <summary>Serializes to UTF-8 without a BOM using the declared type and the context's actual options.</summary>
    /// <remarks>Failures do not roll back context initialization or model effects. This owned buffer does not bound output size.</remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static byte[] SerializeToUtf8Bytes(object? value, Type inputType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(inputType);
        if (context.Options.OmitXmlDeclaration && context.TrySerialize(inputType, value, out byte[]? bytes)) return bytes!;
        return SerializeToUtf8Bytes(value, inputType, context.Options);
    }

    /// <summary>Writes UTF-8 without a BOM using the context's options; leaves the stream open. Failure may leave partial output.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static void Serialize<T>(Stream utf8Xml, T value, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(context);
        if (typeof(T).IsValueType && context.Options.OmitXmlDeclaration && context is Internal.IXmlTypedFastPath<T> typed && typed.TrySerialize(in value, utf8Xml))
        {
            utf8Xml.Flush();
            return;
        }
        if (context.Options.OmitXmlDeclaration && context.TrySerialize(typeof(T), value, utf8Xml))
        {
            utf8Xml.Flush();
            return;
        }
        Serialize(utf8Xml, value, context.Options);
    }

    /// <summary>Writes UTF-8 without a BOM using the declared type and the context's actual options; leaves the stream open.</summary>
    /// <remarks>Failure may initialize the context, leave partial output or retain model effects; no rollback or output bound is implied.</remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static void Serialize(Stream utf8Xml, object? value, Type inputType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(inputType);
        if (context.Options.OmitXmlDeclaration && context.TrySerialize(inputType, value, utf8Xml))
        {
            utf8Xml.Flush();
            return;
        }
        Serialize(utf8Xml, value, inputType, context.Options);
    }

    /// <summary>Writes UTF-8 without a BOM directly to <paramref name="utf8Xml"/> using the context's options. Failure may leave partial output.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static void Serialize<T>(IBufferWriter<byte> utf8Xml, T value, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(context);
        if (typeof(T).IsValueType && context.Options.OmitXmlDeclaration && context is Internal.IXmlTypedFastPath<T> typed && typed.TrySerialize(in value, utf8Xml))
            return;
        if (context.Options.OmitXmlDeclaration && context.TrySerialize(typeof(T), value, utf8Xml))
            return;
        Serialize(utf8Xml, value, context.Options);
    }

    /// <summary>Writes UTF-8 without a BOM using the declared type directly to <paramref name="utf8Xml"/> using the context's actual options.</summary>
    /// <remarks>Failure may initialize the context, leave partial output or retain model effects; no rollback or output bound is implied.</remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static void Serialize(IBufferWriter<byte> utf8Xml, object? value, Type inputType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(inputType);
        if (context.Options.OmitXmlDeclaration && context.TrySerialize(inputType, value, utf8Xml))
            return;
        Serialize(utf8Xml, value, inputType, context.Options);
    }

    public static T? Deserialize<T>(string xml, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(xml);
        if (typeof(T).IsValueType && context is Internal.IXmlTypedFastPath<T> typed && context.Options.HasDefaultReadSecurityOptions &&
            Internal.XmlTypedFastPathDispatch.TryDeserializeChars(context, typed, xml.AsSpan(), out T? value))
            return value;
        return (T?)Deserialize(xml, typeof(T), context);
    }

    /// <summary>Reads a complete decoded XML document using the declared generic type and the context's actual options.</summary>
    /// <remarks>Context initialization precedes the owned character copy; no entry-time snapshot, zero-copy, total-memory bound or rollback is implied.</remarks>
    public static T? Deserialize<T>([StringSyntax("Xml")] ReadOnlySpan<char> xml, XmlSerializerContext context)
    {
        if (typeof(T).IsValueType && context is Internal.IXmlTypedFastPath<T> typed && context.Options.HasDefaultReadSecurityOptions &&
            Internal.XmlTypedFastPathDispatch.TryDeserializeChars(context, typed, xml, out T? value))
            return value;
        return (T?)Deserialize(xml, typeof(T), context);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static object? Deserialize(string xml, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        if (context.Options.HasDefaultReadSecurityOptions && context.TryDeserializeChars(returnType, xml.AsSpan(), out object? value)) return value;
        return Deserialize(xml, returnType, context.Options);
    }

    /// <summary>Reads a complete decoded XML document using the declared type and the context's actual options.</summary>
    /// <remarks>Context initialization precedes the owned character copy; no entry-time snapshot, zero-copy, total-memory bound or rollback is implied.</remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static object? Deserialize([StringSyntax("Xml")] ReadOnlySpan<char> xml, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        if (context.Options.HasDefaultReadSecurityOptions && context.TryDeserializeChars(returnType, xml, out object? value)) return value;
        return Deserialize(xml, returnType, context.Options);
    }

    /// <summary>Honors BOMs and encoding declarations using the context's options; leaves the input stream open.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static T? Deserialize<T>(Stream xml, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(context);
        if (typeof(T).IsValueType && context.Options.HasDefaultReadSecurityOptions && context is Internal.IXmlTypedFastPath<T> typed &&
            Internal.XmlTypedFastPathDispatch.TryDeserializeStream(context, typed, xml, out T? typedValue))
            return typedValue;
        if (context.Options.HasDefaultReadSecurityOptions && context.TryDeserializeStream(typeof(T), xml, out object? value)) return (T?)value;
        return Deserialize<T>(xml, context.Options);
    }

    /// <summary>Reads a complete document using the declared type and the context's actual options; leaves the stream open.</summary>
    /// <remarks>The strict UTF-8/UTF-16 byte-reader profile is retained. Failure may retain input consumption, context initialization or model effects.</remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static object? Deserialize(Stream xml, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        if (context.Options.HasDefaultReadSecurityOptions && context.TryDeserializeStream(returnType, xml, out object? value)) return value;
        return Deserialize(xml, returnType, context.Options);
    }

    /// <summary>Contiguous input convenience API using context options; retains the existing owned-copy behavior.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Xml, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (typeof(T).IsValueType && context.Options.HasDefaultReadSecurityOptions && context is Internal.IXmlTypedFastPath<T> typed &&
            Internal.XmlTypedFastPathDispatch.TryDeserializeFast(context, typed, utf8Xml, out T? typedValue))
            return typedValue;
        if (context.Options.HasDefaultReadSecurityOptions && context.TryDeserializeFast(typeof(T), utf8Xml, out object? value)) return (T?)value;
        return Deserialize<T>(utf8Xml, context.Options);
    }

    /// <summary>Copies the selected bytes to an owned stream, then reads using the declared type and the context's actual options.</summary>
    /// <remarks>The strict UTF-8/UTF-16 byte-reader profile is retained. Context initialization precedes copying; no entry-time snapshot, zero-copy or total-memory bound is implied.</remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static object? Deserialize(ReadOnlySpan<byte> utf8Xml, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        if (context.Options.HasDefaultReadSecurityOptions && context.TryDeserializeFast(returnType, utf8Xml, out object? value)) return value;
        return Deserialize(utf8Xml, returnType, context.Options);
    }

    /// <summary>Writes the XML element for value directly to the caller-owned writer without closing or disposing it.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize<T>(CoreXmlWriter writer, T value, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Serialize(writer, value, typeof(T), options);
    }

    /// <summary>Writes the XML element for value using the declared input type directly to the caller-owned writer without closing or disposing it.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize(CoreXmlWriter writer, object? value, Type inputType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(inputType);
        _ = ValidateRootType(inputType);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToCoreWriter(writer, value, inputType, options, rootInfo: null))
            return;
        WriteRoot(writer, value, inputType, options, disposeWriter: false);
    }

    /// <summary>Writes the XML element for value directly to the caller-owned writer using the context's options without closing or disposing it.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static void Serialize<T>(CoreXmlWriter writer, T value, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(context);
        if (typeof(T).IsValueType && context.Options.OmitXmlDeclaration && context is Internal.IXmlTypedFastPath<T> typed && typed.TrySerialize(in value, writer))
            return;
#pragma warning disable CA2263 // Preserves exact forwarding chain pinned by route-policy.json (route-48).
        Serialize(writer, value, typeof(T), context.Options);
#pragma warning restore CA2263
    }

    /// <summary>Writes the XML element for value using the declared input type and context options directly to the caller-owned writer without closing or disposing it.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static void Serialize(CoreXmlWriter writer, object? value, Type inputType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(inputType);
        Serialize(writer, value, inputType, context.Options);
    }

    /// <summary>Writes the XML element for value directly to the caller-owned writer using explicit options and typed metadata without closing or disposing it.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize<T>(CoreXmlWriter writer, T value, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToCoreWriter(writer, value, typeof(T), options, typeInfo))
            return;
        WriteRoot(writer, value, typeof(T), options, typeInfo, disposeWriter: false);
    }

    /// <summary>Writes the XML element for value directly to the caller-owned writer using explicit options and metadata without closing or disposing it.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize(CoreXmlWriter writer, object? value, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToCoreWriter(writer, value, type, options, typeInfo))
            return;
        WriteRoot(writer, value, type, options, typeInfo, disposeWriter: false);
    }

    /// <summary>Reads an XML element from the caller-owned reader without closing or disposing it.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(CoreXmlReader reader, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return (T?)Deserialize(reader, typeof(T), options);
    }

    /// <summary>Reads an XML element of the declared return type from the caller-owned reader without closing or disposing it.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(CoreXmlReader reader, Type returnType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(returnType);
        _ = ValidateRootType(returnType);
        options = Prepare(options);
        if (Internal.ReflectionFastRead.TryDeserializeFromCoreReader(reader, returnType, options, rootInfo: null, out object? fastValue))
            return fastValue;
        return ReadRoot(reader, returnType, options);
    }

    /// <summary>Reads an XML element from the caller-owned reader using the context's options without closing or disposing it.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static T? Deserialize<T>(CoreXmlReader reader, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(context);
        if (typeof(T).IsValueType && context is Internal.IXmlTypedFastPath<T> typed &&
            Internal.XmlTypedFastPathDispatch.TryDeserializeCoreReader(context, typed, reader, out T? typedValue))
            return typedValue;
#pragma warning disable CA2263 // Preserves exact forwarding chain pinned by route-policy.json.
        return (T?)Deserialize(reader, typeof(T), context.Options);
#pragma warning restore CA2263
    }

    /// <summary>Reads an XML element of the declared return type from the caller-owned reader using the context's options without closing or disposing it.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static object? Deserialize(CoreXmlReader reader, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        return Deserialize(reader, returnType, context.Options);
    }

    /// <summary>Reads an XML element from the caller-owned reader using explicit options and typed metadata without closing or disposing it.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(CoreXmlReader reader, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        return (T?)ReadRoot(reader, typeof(T), options, typeInfo);
    }

    /// <summary>Reads an XML element from the caller-owned reader using explicit options and metadata without closing or disposing it.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(CoreXmlReader reader, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        return ReadRoot(reader, type, options, typeInfo);
    }

    internal static Type ValidateRootType(Type type)
    {
        if (!XmlSerializerOptions.IsValidRootType(type))
            ThrowHelper.ThrowNotSupportedException($"'{type}' cannot be used as an XML metadata root.");
        return type;
    }

    private static XmlExpandedName RootName(Type type, XmlSerializerOptions options, ref XmlTypeInfo? rootInfo)
    {
        if (rootInfo is not null) return rootInfo.RootName;
        if (Scalar.IsSupported(type) || options.FindConverter(type) is not null || options.GetCollection(type).ItemType is not null)
        {
            if (options.TypeInfoResolver is IDataContractMetadataProvider dcProvider)
                return dcProvider.GetRootName(type);
            var name = (Nullable.GetUnderlyingType(type) ?? type).Name;
            if (type.IsArray) name = "Array";
            int tick = name.IndexOf('`', StringComparison.Ordinal);
            if (tick >= 0) name = name[..tick];
            return new XmlExpandedName(Internal.XmlNameCharacters.EncodeLocalName(name));
        }
        var actualType = Nullable.GetUnderlyingType(type) ?? type;
        var info = options.GetTypeInfoCore(actualType);
        // Only wrappers participate here; ordinary metadata keeps its existing validation timing.
        if (info.PolymorphicBase is not null) rootInfo = info;
        return info.RootName;
    }

    // Owns the facade-created writer when disposeWriter is true, never caller-owned CoreXmlWriter instances.
    private static void WriteRoot(CoreXmlWriter writer, object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo = null, bool disposeWriter = true, XmlRootOverride rootOverride = default)
    {
        try
        {
            ValidateRootContract(options, rootInfo);
            var name = ResolveRootName(type, options, ref rootInfo, rootOverride);
            VerifySelectedEditionName(name.Name, options);
            string? token = null;
            bool participating = rootInfo?.PolymorphicBase is not null;
            if (rootInfo?.PolymorphicBase is { } baseInfo)
            {
                var selected = baseInfo;
                if (value is not null && value.GetType() != type)
                {
                    var registration = FindDerivedContract(rootInfo, value.GetType());
                    selected = registration.Value ?? throw new NotSupportedException("Runtime root type is not explicitly registered.");
                    token = registration.Key;
                }
                ValidatePolymorphicConverter(options, selected);
                type = selected.Type;
                rootInfo = selected;
            }
            if (options.IsXml11 && writer.WriteState == CoreXmlWriteState.Start)
                writer.WriteStartDocument();
            WriteElementCore(writer, name.Name, name.Namespace, value, type, options, null, 0, rootInfo, false, token, participating,
                defaultElementNamespace: rootOverride.DefaultElementNamespace, omitStartEndElement: rootOverride.OmitRootElement,
                rootOverrideNamespaces: rootOverride.Namespaces);
        }
        catch
        {
            // Buffered cleanup must not replace the primary operation failure.
            if (disposeWriter) { try { writer.Dispose(); } catch { } }
            throw;
        }
        if (disposeWriter) writer.Dispose();
    }

    // Keep the uncommon registration search out of ordinary element writes.
    // Capturing value in a predicate allocates a closure even before this branch.
    private static KeyValuePair<string, XmlTypeInfo> FindDerivedContract(XmlTypeInfo info, Type runtimeType)
    {
        foreach (var registration in info.DerivedTypes!)
            if (registration.Value.Type == runtimeType) return registration;
        return default;
    }

    private static string GetDiscriminatorLocalName(XmlSerializerOptions options) =>
        options.TypeDiscriminatorAttribute?.Name ?? "type";

    private static string GetDiscriminatorNamespace(XmlSerializerOptions options) =>
        options.UseXsiTypeDiscriminator ? Xsi : options.TypeDiscriminatorAttribute?.Namespace ?? XmlTypeInfo.DiscriminatorNamespace;

    private static void WriteDiscriminator(CoreXmlWriter writer, XmlSerializerOptions options, string discriminator)
    {
        if (options.UseXsiTypeDiscriminator)
            writer.WriteAttributeString("xsi", "type", Xsi, discriminator);
        else
            writer.WriteAttributeString(GetDiscriminatorLocalName(options), GetDiscriminatorNamespace(options), discriminator);
    }

    private static void ValidatePolymorphicConverter(XmlSerializerOptions options, XmlTypeInfo info)
    {
        if (options.FindConverter(info.Type) is not null)
            ThrowHelper.ThrowNotSupportedException("Root polymorphism cannot select an opaque converter.");
        string discriminatorNs = GetDiscriminatorNamespace(options);
        string name = GetDiscriminatorLocalName(options);
        if (options.UsesNestedDiscriminator && (HasTypeAttribute(info, name, discriminatorNs, StringComparison.Ordinal) ||
            (options.TypeDiscriminatorAttribute is not null && HasTypeAttribute(info, "type", Xsi, StringComparison.Ordinal))))
            ThrowHelper.ThrowArgumentException("The root discriminator conflicts with a mapped attribute.");
        if (options.PropertyNameCaseInsensitive && HasTypeAttribute(info, name, discriminatorNs, StringComparison.OrdinalIgnoreCase))
            ThrowHelper.ThrowInvalidOperationException("The root discriminator conflicts with a case-insensitive mapped attribute.");

        static bool HasTypeAttribute(XmlTypeInfo info, string name, string ns, StringComparison comparison)
        {
            foreach (var property in info.PropertyArray)
            {
                if (property.Kind == XmlMemberKind.Attribute &&
                    string.Equals(property.NamespaceUri, ns, StringComparison.Ordinal) &&
                    string.Equals(property.Name, name, comparison))
                    return true;
            }
            return false;
        }
    }

    private static void ValidateRootContract(XmlSerializerOptions options, XmlTypeInfo? rootInfo)
    {
        if (rootInfo?.PolymorphicBase is not null) return; // Validate only the selected contract, including a nil base.
        if (rootInfo is null || (!rootInfo.HasCallbacks && rootInfo.UnmappedMemberHandling is null) ||
            options.FindConverter(rootInfo.Type) is null) return;
        if (rootInfo.HasCallbacks)
            ThrowHelper.ThrowNotSupportedException("Lifecycle callbacks cannot be combined with an opaque converter.");
        ThrowHelper.ThrowNotSupportedException("Unmapped-member handling cannot be combined with an opaque converter.");
    }

    // Definitions are edition-neutral. Validate only actually selected names/members
    // under the frozen operation edition before model callbacks and member access.
    private static void VerifySelectedEditionName(string name, XmlSerializerOptions options)
    {
        if (options.FourthEdition) Internal.XmlNameValidation.VerifyFourthEditionNCName(name);
    }

    private static bool ByteReaderEligible(ReadOnlySpan<byte> bytes, XmlSerializerOptions options) =>
        ByteReaderEligibleCore(bytes, options);

    // Shared production binding seam; callers supply prepared options and either an owned reader or a caller-owned CoreXmlReader.
    internal static object? ReadRoot(CoreXmlReader reader, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo = null) =>
        ReadRootCore(reader, type, options, rootInfo);

    private static void WriteElement(CoreXmlWriter writer, string name, string ns, object? value, Type type,
        XmlSerializerOptions options, HashSet<object>? active, int depth, XmlTypeInfo? rootInfo, bool layoutBefore, string? discriminator = null, bool participatingRoot = false,
        string? collectionItemName = null, string? collectionItemNamespace = null, string? defaultElementNamespace = null) =>
        WriteElementCore(writer, name, ns, value, type, options, active, depth, rootInfo, layoutBefore, discriminator, participatingRoot, collectionItemName, collectionItemNamespace,
            defaultElementNamespace: defaultElementNamespace);
}
