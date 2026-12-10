using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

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
    public static string Serialize<T>(T value, XmlSerializerOptions? options = null) => Serialize(value, typeof(T), options);

    /// <summary>Serializes with explicit options and an authoritative, operation-local root definition.</summary>
    /// <remarks>Metadata is last to reduce conflicts with existing overloads. Self-recursive object contracts use the same definition; other types use options. No metadata is inserted into the options cache.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static string Serialize<T>(T value, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        if (Internal.ReflectionFastWrite.TrySerializeToString(value, typeof(T), options, typeInfo, out string? fastXml))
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
        if (Internal.ReflectionFastWrite.TrySerializeToBytes(value, typeof(T), options, rootInfo: null, out byte[]? fastBytes))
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
        if (Internal.ReflectionFastWrite.TrySerializeToBytes(value, typeof(T), options, typeInfo, out byte[]? fastBytes))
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
        if (options.Converters.Count == 0 && !options.IgnoreNullValues &&
            (!options.WriteIndented || rootInfo?.SerializeHandler is not null || options.TypeInfoResolver is XmlSerializerContext) &&
            options.DefaultIgnoreCondition == XmlIgnoreCondition.Never && !options.IgnoreReferenceCycles &&
            options.MaxDepth >= 2 && value is not null && value.GetType() == type &&
            !Scalar.IsSupported(type) && options.GetCollection(type).ItemType is null)
        {
            var info = rootInfo ?? options.GetTypeInfoCore(type);
            bool hasNullable = info.Properties.Any(p => p.PropertyType == typeof(string) ||
                p.PropertyType == typeof(int?) || p.PropertyType == typeof(bool?) ||
                p.PropertyType == typeof(long?) || p.PropertyType == typeof(decimal?));
            if (info.Type == type && info.SerializeHandler is { } handler &&
                (!hasNullable || !options.RespectNullableAnnotations) &&
                (!options.WriteIndented || (info.RootName.Namespace.Length == 0 && info.Properties.All(p =>
                    p.Kind == XmlMemberKind.Element && p.NamespaceUri.Length == 0 &&
                    (p.PropertyType == typeof(int) || p.PropertyType == typeof(bool) ||
                     p.PropertyType == typeof(long) || p.PropertyType == typeof(decimal))))))
            {
                VerifySelectedEditionName(info.RootName.Name, options);
                VerifySelectedEditionMemberNames(info, options);
                bool defaultNamespace = info.RootName.Namespace.Length != 0;
                int maxNameLength = hasNullable ? Math.Max(info.RootName.Name.Length, "xmlns:xsi".Length) : info.RootName.Name.Length;
                if (defaultNamespace) maxNameLength = Math.Max(maxNameLength, "xmlns".Length);
                int attributeCount = 0;
                foreach (var property in info.Properties)
                {
                    maxNameLength = Math.Max(maxNameLength, property.Name.Length);
                    if (property.Kind == XmlMemberKind.Attribute) attributeCount++;
                }
                var buffer = new ArrayBufferWriter<byte>();
                var writer = new Utf8XmlWriter(buffer, options.MaxDepth, maxNameLength,
                    maxAttributes: Math.Max(attributeCount, hasNullable ? 2 : 0) + (defaultNamespace ? 1 : 0), maxDocumentBytes: long.MaxValue,
                    namespaceMode: hasNullable || defaultNamespace, lexicalMode: false, maxPendingTagBytes: long.MaxValue,
                    spaceBeforeEmptyClose: hasNullable || defaultNamespace || attributeCount != 0, fourthEdition: options.FourthEdition,
                    flatChildLayout: options.WriteIndented ? GetLayout(CoreXmlSpace.None, 1, options) : null);
                handler(writer, value);
                writer.Complete();
                return buffer.WrittenSpan.ToArray();
            }
            // Keep the original explicit-root authority. Implicit lookup above uses the same cached
            // instance as RootName/ResolveTypeInfo below, including misses/faults; never retry a resolver.
        }
        var output = new ArrayBufferWriter<byte>();
        WriteRoot(CreateOwnedWriter(output, options), value, type, options, rootInfo);
        return output.WrittenSpan.ToArray();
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
        if (Internal.ReflectionFastWrite.TrySerializeToStream(utf8Xml, value, typeof(T), options, typeInfo))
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
        if (Internal.ReflectionFastWrite.TrySerializeToStream(utf8Xml, value, typeof(T), options, rootInfo: null))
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

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(string xml, XmlSerializerOptions? options = null) => (T?)Deserialize(xml, typeof(T), options);

    /// <summary>Reads a complete decoded XML document using the declared generic type and actual options.</summary>
    /// <remarks>Copies the selected characters before serializer effects; no zero-copy, total-memory bound or rollback is implied.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>([StringSyntax("Xml")] ReadOnlySpan<char> xml, XmlSerializerOptions? options = null)
        => (T?)Deserialize(xml, typeof(T), options);

    /// <summary>Reads a complete decoded XML document using typed metadata and explicit options.</summary>
    /// <remarks>Copies selected characters after argument/root validation; metadata is operation-local and has no options owner. No zero-copy, total-memory bound or rollback is implied.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>([StringSyntax("Xml")] ReadOnlySpan<char> xml, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
        => (T?)Deserialize(xml, options, (XmlTypeInfo)typeInfo);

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
        if (Internal.ReflectionFastRead.TryDeserializeChars(xml.AsSpan(), typeof(T), options, typeInfo, out object? fastValue))
            return (T?)fastValue;
        using var text = new StringReader(xml);
        using var reader = options.CreateReader(text);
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
        using var reader = options.CreateReader(text);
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
        using var reader = options.CreateReader(text);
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
        if (Internal.ReflectionFastRead.TryDeserializeStream(xml, typeof(T), options, rootInfo: null, out object? fastValue))
            return (T?)fastValue;
        using var reader = options.CreateReader(xml);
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
        if (Internal.ReflectionFastRead.TryDeserializeStream(xml, typeof(T), options, typeInfo, out object? fastValue))
            return (T?)fastValue;
        using var reader = options.CreateReader(xml);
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
        using var reader = options.CreateReader(xml);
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
        using var reader = options.CreateReader(xml);
        return ReadRoot(reader, returnType, options);
    }

    /// <summary>Contiguous input convenience API. Currently copies to an owned stream; no zero-copy claim.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions? options = null)
    {
        options = Prepare(options);
        if (Internal.ReflectionFastRead.TryDeserializeSpan(utf8Xml, typeof(T), options, rootInfo: null, out object? fastValue))
            return (T?)fastValue;
        if (ByteReaderEligible(utf8Xml, options))
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
            try
            {
                utf8Xml.CopyTo(rented);
                using var byteReader = new Internal.Reader.XmlByteReader(rented, utf8Xml.Length, options, normalizeParserFailures: true, validatedUtf8: true);
                return (T?)ReadRoot(byteReader, typeof(T), options);
            }
            finally { ArrayPool<byte>.Shared.Return(rented); }
        }
        using var stream = new MemoryStream(utf8Xml.ToArray(), false);
        using var reader = options.CreateReader(stream);
        return (T?)ReadRoot(reader, typeof(T), options);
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
        if (Internal.ReflectionFastRead.TryDeserializeSpan(utf8Xml, returnType, options, rootInfo: null, out object? fastValue))
            return fastValue;
        if (ByteReaderEligible(utf8Xml, options))
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
            try
            {
                utf8Xml.CopyTo(rented);
                using var byteReader = new Internal.Reader.XmlByteReader(rented, utf8Xml.Length, options, normalizeParserFailures: true, validatedUtf8: true);
                return ReadRoot(byteReader, returnType, options);
            }
            finally { ArrayPool<byte>.Shared.Return(rented); }
        }
        using var stream = new MemoryStream(utf8Xml.ToArray(), false);
        using var reader = options.CreateReader(stream);
        return ReadRoot(reader, returnType, options);
    }

    /// <summary>Reads UTF-8 bytes with explicit options and metadata using the selected byte-reader profile.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions options, XmlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        if (Internal.ReflectionFastRead.TryDeserializeSpan(utf8Xml, typeof(T), options, typeInfo, out object? fastValue))
            return (T?)fastValue;
        if (ByteReaderEligible(utf8Xml, options))
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
            try
            {
                utf8Xml.CopyTo(rented);
                using var byteReader = new Internal.Reader.XmlByteReader(rented, utf8Xml.Length, options, normalizeParserFailures: true, validatedUtf8: true);
                return (T?)ReadRoot(byteReader, typeof(T), options, typeInfo);
            }
            finally { ArrayPool<byte>.Shared.Return(rented); }
        }
        using var stream = new MemoryStream(utf8Xml.ToArray(), false);
        using var reader = options.CreateReader(stream);
        return (T?)ReadRoot(reader, typeof(T), options, typeInfo);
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
        if (Internal.ReflectionFastRead.TryDeserializeSpan(utf8Xml, typeInfo.Type, options, typeInfo, out object? fastValue))
            return fastValue;
        if (ByteReaderEligible(utf8Xml, options))
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(utf8Xml.Length);
            try
            {
                utf8Xml.CopyTo(rented);
                using var byteReader = new Internal.Reader.XmlByteReader(rented, utf8Xml.Length, options, normalizeParserFailures: true, validatedUtf8: true);
                return ReadRoot(byteReader, typeInfo.Type, options, typeInfo);
            }
            finally { ArrayPool<byte>.Shared.Return(rented); }
        }
        using var stream = new MemoryStream(utf8Xml.ToArray(), false);
        using var reader = options.CreateReader(stream);
        return ReadRoot(reader, typeInfo.Type, options, typeInfo);
    }

    /// <summary>Serializes using the context's owned options and existing XML contracts.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static string Serialize<T>(T value, XmlSerializerContext context) => Serialize(value, typeof(T), context);

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static string Serialize(object? value, Type inputType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(inputType);
        if (context.TrySerializeToString(inputType, value, out string? xml)) return xml!;
        return Serialize(value, inputType, context.Options);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static byte[] SerializeToUtf8Bytes<T>(T value, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TrySerialize(typeof(T), value, out byte[]? bytes)) return bytes!;
        return SerializeToUtf8Bytes(value, context.Options);
    }

    /// <summary>Serializes to UTF-8 without a BOM using the declared type and the context's actual options.</summary>
    /// <remarks>Failures do not roll back context initialization or model effects. This owned buffer does not bound output size.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static byte[] SerializeToUtf8Bytes(object? value, Type inputType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(inputType);
        if (context.TrySerialize(inputType, value, out byte[]? bytes)) return bytes!;
        return SerializeToUtf8Bytes(value, inputType, context.Options);
    }

    /// <summary>Writes UTF-8 without a BOM using the context's options; leaves the stream open. Failure may leave partial output.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize<T>(Stream utf8Xml, T value, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(context);
        if (context.TrySerialize(typeof(T), value, utf8Xml))
        {
            utf8Xml.Flush();
            return;
        }
        Serialize(utf8Xml, value, context.Options);
    }

    /// <summary>Writes UTF-8 without a BOM using the declared type and the context's actual options; leaves the stream open.</summary>
    /// <remarks>Failure may initialize the context, leave partial output or retain model effects; no rollback or output bound is implied.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize(Stream utf8Xml, object? value, Type inputType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(inputType);
        if (context.TrySerialize(inputType, value, utf8Xml))
        {
            utf8Xml.Flush();
            return;
        }
        Serialize(utf8Xml, value, inputType, context.Options);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(string xml, XmlSerializerContext context) => (T?)Deserialize(xml, typeof(T), context);

    /// <summary>Reads a complete decoded XML document using the declared generic type and the context's actual options.</summary>
    /// <remarks>Context initialization precedes the owned character copy; no entry-time snapshot, zero-copy, total-memory bound or rollback is implied.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>([StringSyntax("Xml")] ReadOnlySpan<char> xml, XmlSerializerContext context)
        => (T?)Deserialize(xml, typeof(T), context);

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(string xml, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        if (context.TryDeserializeChars(returnType, xml.AsSpan(), out object? value)) return value;
        return Deserialize(xml, returnType, context.Options);
    }

    /// <summary>Reads a complete decoded XML document using the declared type and the context's actual options.</summary>
    /// <remarks>Context initialization precedes the owned character copy; no entry-time snapshot, zero-copy, total-memory bound or rollback is implied.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize([StringSyntax("Xml")] ReadOnlySpan<char> xml, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        if (context.TryDeserializeChars(returnType, xml, out object? value)) return value;
        return Deserialize(xml, returnType, context.Options);
    }

    /// <summary>Honors BOMs and encoding declarations using the context's options; leaves the input stream open.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(Stream xml, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(context);
        if (context.TryDeserializeStream(typeof(T), xml, out object? value)) return (T?)value;
        return Deserialize<T>(xml, context.Options);
    }

    /// <summary>Reads a complete document using the declared type and the context's actual options; leaves the stream open.</summary>
    /// <remarks>The strict UTF-8/UTF-16 byte-reader profile is retained. Failure may retain input consumption, context initialization or model effects.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(Stream xml, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        if (context.TryDeserializeStream(returnType, xml, out object? value)) return value;
        return Deserialize(xml, returnType, context.Options);
    }

    /// <summary>Contiguous input convenience API using context options; retains the existing owned-copy behavior.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Xml, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.TryDeserialize(typeof(T), utf8Xml, out object? value)) return (T?)value;
        return Deserialize<T>(utf8Xml, context.Options);
    }

    /// <summary>Copies the selected bytes to an owned stream, then reads using the declared type and the context's actual options.</summary>
    /// <remarks>The strict UTF-8/UTF-16 byte-reader profile is retained. Context initialization precedes copying; no entry-time snapshot, zero-copy or total-memory bound is implied.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static object? Deserialize(ReadOnlySpan<byte> utf8Xml, Type returnType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        _ = ValidateRootType(returnType);
        if (context.TryDeserialize(returnType, utf8Xml, out object? value)) return value;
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
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static void Serialize<T>(CoreXmlWriter writer, T value, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(context);
#pragma warning disable CA2263 // Preserves exact forwarding chain pinned by route-policy.json (route-48).
        Serialize(writer, value, typeof(T), context.Options);
#pragma warning restore CA2263
    }

    /// <summary>Writes the XML element for value using the declared input type and context options directly to the caller-owned writer without closing or disposing it.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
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
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static T? Deserialize<T>(CoreXmlReader reader, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(context);
#pragma warning disable CA2263 // Preserves exact forwarding chain pinned by route-policy.json.
        return (T?)Deserialize(reader, typeof(T), context.Options);
#pragma warning restore CA2263
    }

    /// <summary>Reads an XML element of the declared return type from the caller-owned reader using the context's options without closing or disposing it.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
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
        if (type == typeof(void) || type.IsByRef || type.IsPointer || type.IsByRefLike || type.IsFunctionPointer || type.ContainsGenericParameters)
            throw new NotSupportedException($"'{type}' cannot be used as an XML metadata root.");
        return type;
    }

    private static XmlTypeInfo ResolveTypeInfo(Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo)
    {
        var info = rootInfo is not null && rootInfo.Type == type ? rootInfo : options.GetTypeInfoCore(type);
        info = info.PolymorphicBase ?? info;
        VerifySelectedEditionMemberNames(info, options);
        return info;
    }

    private static XmlExpandedName RootName(Type type, XmlSerializerOptions options, ref XmlTypeInfo? rootInfo)
    {
        if (rootInfo is not null) return rootInfo.RootName;
        if (Scalar.IsSupported(type) || options.FindConverter(type) is not null || options.GetCollection(type).ItemType is not null)
        {
            var name = (Nullable.GetUnderlyingType(type) ?? type).Name;
            if (type.IsArray) name = "Array";
            int tick = name.IndexOf('`', StringComparison.Ordinal);
            if (tick >= 0) name = name[..tick];
            return new XmlExpandedName(Internal.XmlNameCharacters.EncodeLocalName(name));
        }
        var info = options.GetTypeInfoCore(type);
        // Only wrappers participate here; ordinary metadata keeps its existing validation timing.
        if (info.PolymorphicBase is not null) rootInfo = info;
        return info.RootName;
    }

    // Owns the facade-created writer when disposeWriter is true, never caller-owned CoreXmlWriter instances.
    private static void WriteRoot(CoreXmlWriter writer, object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo = null, bool disposeWriter = true)
    {
        try
        {
            ValidateRootContract(options, rootInfo);
            var name = RootName(type, options, ref rootInfo);
            VerifySelectedEditionName(name.Name, options);
            string? token = null;
            bool participating = rootInfo?.PolymorphicBase is not null;
            if (rootInfo?.PolymorphicBase is { } baseInfo)
            {
                var selected = baseInfo;
                if (value is not null && value.GetType() != type)
                {
                    var registration = rootInfo.DerivedTypes!.FirstOrDefault(p => p.Value.Type == value.GetType());
                    selected = registration.Value ?? throw new NotSupportedException("Runtime root type is not explicitly registered.");
                    token = registration.Key;
                }
                ValidatePolymorphicConverter(options, selected);
                type = selected.Type;
                rootInfo = selected;
            }
            WriteElement(writer, name.Name, name.Namespace, value, type, options, null, 0, rootInfo, false, token, participating);
        }
        catch
        {
            // Buffered cleanup must not replace the primary operation failure.
            if (disposeWriter) { try { writer.Dispose(); } catch { } }
            throw;
        }
        if (disposeWriter) writer.Dispose();
    }

    private static void ThrowIfReaderFailed(CoreXmlReader reader)
    {
        switch (reader)
        {
            case DepthLimitedXmlReader candidate:
                candidate.ThrowIfFailed();
                break;
            case Internal.Reader.XmlByteReader byteReader:
                byteReader.ThrowIfFailed();
                break;
            default:
                if (reader.ReadState == CoreXmlReadState.Error)
                    throw Error(reader, "The XML reader is in an error state.");
                if (reader.ReadState == CoreXmlReadState.Closed)
                    throw new InvalidOperationException("The XML reader is closed.");
                break;
        }
    }

    // O(n) SIMD pre-screen for the synchronous byte reader (#490): avoids a full second XML
    // tokenization pass while guaranteeing that any valid XML document requiring StandardXmlReader
    // (non-UTF-8 BOM/encoding, XML 1.1, DTDs, xml:space, or MaxCharactersInDocument) is routed to
    // StandardXmlReader before any user constructors, setters, converters, or callbacks execute.
    private static bool ByteReaderEligible(ReadOnlySpan<byte> bytes, XmlSerializerOptions options)
    {
        if (bytes.IsEmpty) return false;
        bool utf8Bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        if (!utf8Bom)
        {
            // Defer UTF-16/UTF-32 BOMs, NUL-padded UTF-16/UTF-32 without BOM, and EBCDIC to StandardXmlReader.
            if (bytes[0] is 0x00 or 0x4C ||
                (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) ||
                                       (bytes[0] == 0xFE && bytes[1] == 0xFF) ||
                                       bytes[1] == 0x00)))
                return false;
        }

        ReadOnlySpan<byte> payload = utf8Bom ? bytes.Slice(3) : bytes;
        if (payload.IsEmpty) return false;
        if (payload.Length > options.MaxCharactersInDocument &&
            Encoding.UTF8.GetCharCount(payload) > options.MaxCharactersInDocument)
            return false;

        // Validate UTF-8 once via SIMD (XmlByteReader skips repeating Utf8.IsValid via validatedUtf8: true)
        // so invalid UTF-8 defers to StandardXmlReader for exact ParserErrorCode.InvalidEncoding diagnostics.
        if (!System.Text.Unicode.Utf8.IsValid(payload))
            return false;

        // Defer DTDs (and any DTD-declared named entities) and xml:space handling to StandardXmlReader.
        if (payload.IndexOf("<!D"u8) >= 0 || payload.IndexOf("xml:space"u8) >= 0)
            return false;

        // Validate any leading XML declaration (version 1.0, UTF-8 encoding, well-formed syntax) in O(1).
        if (payload.Length >= 5 && payload[0] == (byte)'<' && payload[1] == (byte)'?' &&
            (payload[2] | 0x20) == (byte)'x' && (payload[3] | 0x20) == (byte)'m' && (payload[4] | 0x20) == (byte)'l' &&
            (payload.Length == 5 || Internal.Utf8XmlPrimitives.IsXmlSpace(payload[5]) || payload[5] == (byte)'?'))
        {
            if (!IsLeadingXmlDeclarationCompatible(payload, options.XmlEdition == Xml10Edition.Fourth))
                return false;
        }

        return true;
    }

    private static bool IsLeadingXmlDeclarationCompatible(ReadOnlySpan<byte> payload, bool fourthEdition)
    {
        if (payload[2] != (byte)'x' || payload[3] != (byte)'m' || payload[4] != (byte)'l')
            return false;
        int searchLen = Math.Min(payload.Length, 256);
        int closeIdx = payload.Slice(0, searchLen).IndexOf("?>"u8);
        if (closeIdx < 5) return false;
        ReadOnlySpan<byte> s = payload.Slice(5, closeIdx - 5);
        if (!SkipDeclWs(ref s)) return false;
        if (!TryReadDeclPseudoAttr(ref s, "version"u8, out ReadOnlySpan<byte> version))
            return false;
        if (fourthEdition)
        {
            if (!version.SequenceEqual("1.0"u8)) return false;
        }
        else
        {
            if (version.Length < 3 || version[0] != (byte)'1' || version[1] != (byte)'.' ||
                version.Slice(2).ContainsAnyExceptInRange((byte)'0', (byte)'9') ||
                version.SequenceEqual("1.1"u8))
                return false;
        }

        bool hadWs = SkipDeclWs(ref s);
        if (!s.IsEmpty && s[0] == (byte)'e')
        {
            if (!hadWs || !TryReadDeclPseudoAttr(ref s, "encoding"u8, out ReadOnlySpan<byte> enc))
                return false;
            if (enc.Length != 5 ||
                (enc[0] | 0x20) != (byte)'u' || (enc[1] | 0x20) != (byte)'t' ||
                (enc[2] | 0x20) != (byte)'f' || enc[3] != (byte)'-' || enc[4] != (byte)'8')
                return false;
            hadWs = SkipDeclWs(ref s);
        }

        if (!s.IsEmpty && s[0] == (byte)'s')
        {
            if (!hadWs || !TryReadDeclPseudoAttr(ref s, "standalone"u8, out ReadOnlySpan<byte> sd))
                return false;
            if (!sd.SequenceEqual("yes"u8) && !sd.SequenceEqual("no"u8))
                return false;
            SkipDeclWs(ref s);
        }

        return s.IsEmpty;

        static bool SkipDeclWs(ref ReadOnlySpan<byte> span)
        {
            int i = 0;
            while (i < span.Length && Internal.Utf8XmlPrimitives.IsXmlSpace(span[i])) i++;
            if (i == 0) return false;
            span = span.Slice(i);
            return true;
        }

        static bool TryReadDeclPseudoAttr(ref ReadOnlySpan<byte> span, ReadOnlySpan<byte> name, out ReadOnlySpan<byte> value)
        {
            value = default;
            if (!span.StartsWith(name)) return false;
            span = span.Slice(name.Length);
            SkipDeclWs(ref span);
            if (span.IsEmpty || span[0] != (byte)'=') return false;
            span = span.Slice(1);
            SkipDeclWs(ref span);
            if (span.IsEmpty) return false;
            byte quote = span[0];
            if (quote is not ((byte)'"' or (byte)'\'')) return false;
            span = span.Slice(1);
            int close = span.IndexOf(quote);
            if (close < 0) return false;
            value = span.Slice(0, close);
            span = span.Slice(close + 1);
            return true;
        }
    }

    private static bool IsByteReaderDeclarationCompatible(ReadOnlySpan<byte> decl, bool expectUtf16 = false)
    {
        if (decl.IndexOf("1.1"u8) >= 0) return false;
        int encIdx = decl.IndexOf("encoding"u8);
        if (encIdx < 0) return true;
        int i = encIdx + 8;
        while (i < decl.Length && decl[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
        if (i >= decl.Length || decl[i] != (byte)'=') return false;
        i++;
        while (i < decl.Length && decl[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
        if (i >= decl.Length || (decl[i] != (byte)'"' && decl[i] != (byte)'\'')) return false;
        byte quote = decl[i++];
        int start = i;
        while (i < decl.Length && decl[i] != quote) i++;
        if (i >= decl.Length) return false;
        ReadOnlySpan<byte> enc = decl.Slice(start, i - start);
        if (expectUtf16)
        {
            return enc.Length == 6 &&
                   (enc[0] | 0x20) == (byte)'u' &&
                   (enc[1] | 0x20) == (byte)'t' &&
                   (enc[2] | 0x20) == (byte)'f' &&
                   enc[3] == (byte)'-' &&
                   enc[4] == (byte)'1' &&
                   enc[5] == (byte)'6';
        }
        return enc.Length == 5 &&
               (enc[0] | 0x20) == (byte)'u' &&
               (enc[1] | 0x20) == (byte)'t' &&
               (enc[2] | 0x20) == (byte)'f' &&
               enc[3] == (byte)'-' &&
               enc[4] == (byte)'8';
    }

    // Shared production binding seam; callers supply prepared options and either an owned reader or a caller-owned CoreXmlReader.
    internal static object? ReadRoot(CoreXmlReader reader, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo = null)
    {
        ValidateRootContract(options, rootInfo);
        var root = RootName(type, options, ref rootInfo);
        ThrowIfReaderFailed(reader);
        VerifySelectedEditionName(root.Name, options);
        bool checkTrailingContent = reader.NodeType == CoreXmlNodeType.None || reader.Depth == 0;
        if (reader.MoveToContent() != CoreXmlNodeType.Element || !string.Equals(reader.LocalName, root.Name, StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, root.Namespace, StringComparison.Ordinal))
            throw Error(reader, $"Expected root '{{{root.Namespace}}}{root.Name}'.");
        bool participating = rootInfo?.PolymorphicBase is not null;
        if (participating)
        {
            string discriminatorNs = GetDiscriminatorNamespace(options);
            var token = reader.GetAttribute("type", discriminatorNs);
            var nil = reader.GetAttribute("nil", Xsi);
            bool isNil = nil is not null && Scalar.ParseBoolean(nil);
            var selected = rootInfo!.PolymorphicBase!;
            if (token is not null)
            {
                if (isNil) throw Error(reader, "A nil root cannot carry a discriminator.");
                selected = ResolveDiscriminator(reader, rootInfo, token, options);
            }
            else if (!isNil && selected.Type.IsAbstract) throw Error(reader, "An abstract root requires a discriminator.");
            ValidatePolymorphicConverter(options, selected);
            rootInfo = selected;
            type = selected.Type;
        }
        object? result = ReadElement(reader, type, options, rootInfo, participating, isOperationRoot: true);
        ThrowIfReaderFailed(reader);
        if (checkTrailingContent)
        {
            var trailing = reader.MoveToContent();
            ThrowIfReaderFailed(reader);
            if (trailing != CoreXmlNodeType.None) throw Error(reader, "Content after the root element.");
        }
        return result;
    }

    private static string GetDiscriminatorNamespace(XmlSerializerOptions options) =>
        options.UseXsiTypeDiscriminator ? Xsi : XmlTypeInfo.DiscriminatorNamespace;

    private static XmlTypeInfo ResolveDiscriminator(CoreXmlReader reader, XmlTypeInfo polyInfo, string token, XmlSerializerOptions options)
    {
        if (token.Length == 0) throw Error(reader, "Unknown root discriminator.");
        if (!options.UseXsiTypeDiscriminator)
        {
            Internal.XmlNameValidation.VerifyFourthEditionNCName(token);
            if (!polyInfo.DerivedTypes!.TryGetValue(token, out var selected))
                throw Error(reader, "Unknown root discriminator.");
            return selected;
        }
        string local = token;
        string? ns = null;
        int colon = token.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            if (colon == 0 || colon == token.Length - 1) throw Error(reader, "Unknown root discriminator.");
            string prefix = token[..colon];
            local = token[(colon + 1)..];
            Internal.XmlNameValidation.VerifyFourthEditionNCName(prefix);
            Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
            ns = reader.LookupNamespace(prefix) ?? throw Error(reader, "Unknown root discriminator.");
        }
        else
        {
            Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
        }
        if (polyInfo.DerivedTypes!.TryGetValue(local, out var derived) &&
            (ns is null || derived.RootName.Namespace.Length == 0 || string.Equals(ns, derived.RootName.Namespace, StringComparison.Ordinal) || string.Equals(ns, reader.NamespaceURI, StringComparison.Ordinal)))
            return derived;
        var baseInfo = polyInfo.PolymorphicBase!;
        if (!baseInfo.Type.IsAbstract && string.Equals(local, baseInfo.RootName.Name, StringComparison.Ordinal) &&
            (ns is null || baseInfo.RootName.Namespace.Length == 0 || string.Equals(ns, baseInfo.RootName.Namespace, StringComparison.Ordinal) || string.Equals(ns, reader.NamespaceURI, StringComparison.Ordinal)))
            return baseInfo;
        throw Error(reader, "Unknown root discriminator.");
    }

    private static bool MatchesExpandedDiscriminator(CoreXmlReader reader, string token, XmlExpandedName target)
    {
        if (token.Length == 0) return false;
        string local = token;
        string? ns = null;
        int colon = token.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            if (colon == 0 || colon == token.Length - 1) return false;
            string prefix = token[..colon];
            local = token[(colon + 1)..];
            Internal.XmlNameValidation.VerifyFourthEditionNCName(prefix);
            Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
            ns = reader.LookupNamespace(prefix);
            if (ns is null) return false;
        }
        else
        {
            Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
        }
        return string.Equals(local, target.Name, StringComparison.Ordinal) && (ns is null || target.Namespace.Length == 0 || string.Equals(ns, target.Namespace, StringComparison.Ordinal) || string.Equals(ns, reader.NamespaceURI, StringComparison.Ordinal));
    }

    private static void ValidatePolymorphicConverter(XmlSerializerOptions options, XmlTypeInfo info)
    {
        if (options.FindConverter(info.Type) is not null)
            throw new NotSupportedException("Root polymorphism cannot select an opaque converter.");
        string discriminatorNs = GetDiscriminatorNamespace(options);
        if (options.UseXsiTypeDiscriminator && info.Properties.Any(p => p.Kind == XmlMemberKind.Attribute &&
            string.Equals(p.NamespaceUri, discriminatorNs, StringComparison.Ordinal) && string.Equals(p.Name, "type", StringComparison.Ordinal)))
        {
#pragma warning disable MA0015 // Internal contract validation; preserve ParamName == null.
            throw new ArgumentException("The root discriminator conflicts with a mapped attribute.");
#pragma warning restore MA0015
        }
        if (options.PropertyNameCaseInsensitive && info.Properties.Any(p => p.Kind == XmlMemberKind.Attribute &&
            string.Equals(p.NamespaceUri, discriminatorNs, StringComparison.Ordinal) && StringComparer.OrdinalIgnoreCase.Equals(p.Name, "type")))
            throw new InvalidOperationException("The root discriminator conflicts with a case-insensitive mapped attribute.");
    }

    private static void ValidateRootContract(XmlSerializerOptions options, XmlTypeInfo? rootInfo)
    {
        if (rootInfo?.PolymorphicBase is not null) return; // Validate only the selected contract, including a nil base.
        if (rootInfo is null || (!rootInfo.HasCallbacks && rootInfo.UnmappedMemberHandling is null) ||
            options.FindConverter(rootInfo.Type) is null) return;
        if (rootInfo.HasCallbacks)
            throw new NotSupportedException("Lifecycle callbacks cannot be combined with an opaque converter.");
        throw new NotSupportedException("Unmapped-member handling cannot be combined with an opaque converter.");
    }

    // Definitions are edition-neutral. Validate only actually selected names/members
    // under the frozen operation edition before model callbacks and member access.
    private static void VerifySelectedEditionName(string name, XmlSerializerOptions options)
    {
        if (options.FourthEdition) Internal.XmlNameValidation.VerifyFourthEditionNCName(name);
    }

    private static void VerifySelectedEditionMemberNames(XmlTypeInfo info, XmlSerializerOptions options)
    {
        if (!options.FourthEdition) return;
        foreach (var property in info.Properties)
        {
            if (property.Kind != XmlMemberKind.Text) Internal.XmlNameValidation.VerifyFourthEditionNCName(property.Name);
            if (property.CollectionItemName is { } itemName) Internal.XmlNameValidation.VerifyFourthEditionNCName(itemName);
        }
    }

    private static void WriteElement(CoreXmlWriter writer, string name, string ns, object? value, Type type,
        XmlSerializerOptions options, HashSet<object>? active, int depth, XmlTypeInfo? rootInfo, bool layoutBefore, string? discriminator = null, bool participatingRoot = false,
        string? collectionItemName = null, string? collectionItemNamespace = null)
    {
        if (depth >= options.MaxDepth) throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        VerifySelectedEditionName(name, options);
        var actualType = Nullable.GetUnderlyingType(type) ?? type;
        bool hasConverters = options.Converters.Count != 0;
        bool isScalar = Scalar.IsSupported(actualType);
        if (value is not null && !participatingRoot && options.UseXsiTypeDiscriminator && discriminator is null &&
            actualType.IsInstanceOfType(value) &&
            (!hasConverters || options.FindConverter(type) is null) && !isScalar &&
            options.GetCollection(type).ItemType is null && type != typeof(object))
        {
            var polyCandidate = rootInfo is not null && rootInfo.Type == type ? rootInfo : options.GetTypeInfoCore(type);
            if (polyCandidate.PolymorphicBase is { } baseInfo)
            {
                var selected = baseInfo;
                if (value.GetType() != type)
                {
                    var registration = polyCandidate.DerivedTypes!.FirstOrDefault(p => p.Value.Type == value.GetType());
                    selected = registration.Value ?? throw new NotSupportedException("Runtime type is not explicitly registered.");
                    discriminator = registration.Key;
                }
                ValidatePolymorphicConverter(options, selected);
                type = selected.Type;
                actualType = type;
                isScalar = Scalar.IsSupported(actualType);
                rootInfo = selected;
                participatingRoot = true;
            }
        }
        bool suppressDiscriminatorForCycle = discriminator is not null
            && value is not null
            && active is not null
            && active.Contains(value)
            && (!hasConverters || options.FindConverter(type) is null)
            && !isScalar;
        if (layoutBefore) WriteLayout(writer, depth, options);
        writer.WriteStartElement(name, ns);
        if (discriminator is not null && !suppressDiscriminatorForCycle)
        {
            if (options.UseXsiTypeDiscriminator)
                writer.WriteAttributeString("xsi", "type", Xsi, discriminator);
            else
                writer.WriteAttributeString("type", XmlTypeInfo.DiscriminatorNamespace, discriminator);
        }
        if (value is null)
        {
            if (type.IsValueType && actualType == type)
                throw new InvalidOperationException($"Null cannot represent '{type}'.");
            writer.WriteAttributeString("xsi", "nil", Xsi, "true");
            writer.WriteEndElement();
            return;
        }
        if (!actualType.IsInstanceOfType(value)) throw new ArgumentException($"Value is not assignable to '{type}'.", nameof(value));
        bool layoutContent = false, wroteChild = false;
        var converter = hasConverters ? options.FindConverter(type) : null;
        if (converter is not null) converter.WriteCore(writer, value, options);
        else if (isScalar)
        {
            // Stock-aligned empty-content spelling (#392, oracle runs 1-3 in /var/tmp/stx-bcl-emptyelem-oracle01):
            // the stock serializer skips the text write for element members whose value formats to ""
            // (empty string, empty byte[]), leaving the writer to self-close <S />. A whitespace-only or
            // non-empty value still commits an explicit close; [XmlText] members keep committing "" separately.
            WriteScalarElementContent(writer, value, actualType);
        }
        else
        {
            bool cycle = active is not null && active.Contains(value);
            if (cycle && !options.IgnoreReferenceCycles) throw new XmlProcessingException("A reference cycle was detected.");
            bool addedToActive = false;
            try
            {
                var shape = options.GetCollection(type);
                if (shape.IsConcurrentQueue && value.GetType() != type)
                    throw new NotSupportedException("ConcurrentQueue snapshot serialization requires an exact runtime type.");
                if (shape.IsConcurrentStack && value.GetType() != type)
                    throw new NotSupportedException("ConcurrentStack snapshot serialization requires an exact runtime type.");
                if (shape.ItemType is null && value.GetType() != type)
                    throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");
                if (cycle)
                {
                    // Validate admission above, but do not repeat callbacks, getters or enumeration.
                    writer.WriteAttributeString("xsi", "nil", Xsi, "true");
                }
                else if (shape.ItemType is not null)
                {
                    if (!Scalar.IsSupported(shape.ItemType))
                    {
                        active ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
                        addedToActive = active.Add(value);
                    }
                    layoutContent = options.WriteIndented;
                    if (shape.IsDictionary)
                    {
                        var keyPolicy = options.DictionaryKeyPolicy;
                        var keys = keyPolicy is null ? null : new HashSet<string>(StringComparer.Ordinal);
                        if (!hasConverters && writer is Internal.Writer.CoreUtf8XmlWriter feDictWriter &&
                            value.GetType() == typeof(Dictionary<string, int>) && shape.ItemType == typeof(int))
                        {
                            var intDict = (Dictionary<string, int>)value;
                            Span<byte> intBuf = stackalloc byte[16];
                            foreach (var kvp in intDict)
                            {
                                string attrKey = PrepareDictionaryEntryKey(kvp.Key, depth, options, keyPolicy, keys);
                                if (layoutContent) WriteLayout(writer, depth + 1, options);
                                writer.WriteStartElement("Entry", "");
                                writer.WriteAttributeString("key", attrKey);
                                if (depth + 2 >= options.MaxDepth) throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                                if (layoutContent) WriteLayout(writer, depth + 2, options);
                                writer.WriteStartElement("Value", "");
                                System.Buffers.Text.Utf8Formatter.TryFormat(kvp.Value, intBuf, out int written);
                                feDictWriter.WriteValidatedAscii(intBuf[..written]);
                                writer.WriteEndElement();
                                if (layoutContent) WriteLayout(writer, depth + 1, options);
                                writer.WriteEndElement();
                                wroteChild = true;
                            }
                        }
                        else if (!hasConverters && value.GetType() == typeof(Dictionary<string, string>) && shape.ItemType == typeof(string))
                        {
                            var strDict = (Dictionary<string, string?>)value;
                            foreach (var kvp in strDict)
                            {
                                string attrKey = PrepareDictionaryEntryKey(kvp.Key, depth, options, keyPolicy, keys);
                                if (layoutContent) WriteLayout(writer, depth + 1, options);
                                writer.WriteStartElement("Entry", "");
                                writer.WriteAttributeString("key", attrKey);
                                if (depth + 2 >= options.MaxDepth) throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                                if (layoutContent) WriteLayout(writer, depth + 2, options);
                                writer.WriteStartElement("Value", "");
                                if (kvp.Value is null) writer.WriteAttributeString("xsi", "nil", Xsi, "true");
                                else if (kvp.Value.Length > 0) writer.WriteString(kvp.Value);
                                writer.WriteEndElement();
                                if (layoutContent) WriteLayout(writer, depth + 1, options);
                                writer.WriteEndElement();
                                wroteChild = true;
                            }
                        }
                        else if (value is IDictionary dictionary)
                        {
                            foreach (DictionaryEntry item in dictionary)
                            {
                                WriteDictionaryEntry(writer, item.Key, item.Value, shape.ItemType!, options, active, depth, rootInfo, layoutContent, keyPolicy, keys);
                                wroteChild = true;
                            }
                        }
                        else
                        {
                            foreach (var item in shape.DictionaryEntries!(value))
                            {
                                WriteDictionaryEntry(writer, item.Key, item.Value, shape.ItemType!, options, active, depth, rootInfo, layoutContent, keyPolicy, keys);
                                wroteChild = true;
                            }
                        }
                    }
                    else
                    {
                        string itemElementName = collectionItemName ?? "Item";
                        string itemElementNamespace = collectionItemNamespace ?? "";
                        if (!shape.ItemType.IsValueType && value is object[] array)
                        {
                            for (int i = 0; i < array.Length; i++)
                            {
                                WriteElement(writer, itemElementName, itemElementNamespace, array[i], shape.ItemType, options, active, depth + 1, rootInfo, layoutContent);
                                wroteChild = true;
                            }
                        }
                        else
                        {
                            foreach (var item in (IEnumerable)value)
                            {
                                WriteElement(writer, itemElementName, itemElementNamespace, item, shape.ItemType, options, active, depth + 1, rootInfo, layoutContent);
                                wroteChild = true;
                            }
                        }
                    }
                }
                else
                {
                    var info = ResolveTypeInfo(type, options, rootInfo);
                    if (info.HasNonScalarElement)
                    {
                        active ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
                        addedToActive = active.Add(value);
                    }
                    if (participatingRoot) rootInfo = null;
                    layoutContent = options.WriteIndented && info.TextIndex < 0;
                    info.OnSerializing?.Invoke(value);
                    // Attributes must precede content regardless of CLR declaration order.
                    var properties = info.PropertyArray;
                    if (info.HasAttributes)
                    {
                        for (int i = 0; i < properties.Length; i++)
                        {
                            var p = properties[i];
                            if (p.Kind != XmlMemberKind.Attribute) continue;
                            var member = p.Get(value);
                            if (!ShouldWriteMember(p, value, member, options)) continue;
                            if (member is null)
                            {
                                if (p.IsRequired) throw new XmlProcessingException($"Required attribute '{p.Name}' is null.");
                                continue;
                            }
                            writer.WriteAttributeString(p.Name, p.NamespaceUri,
                                NormalizeAttributeText(p.Name, p.NamespaceUri, Scalar.FormatDeclared(member, p.PropertyType)));
                        }
                    }
                    for (int i = 0; i < properties.Length; i++)
                    {
                        var p = properties[i];
                        if (p.Kind == XmlMemberKind.Attribute) continue;
                        var member = p.Get(value);
                        if (!ShouldWriteMember(p, value, member, options)) continue;
                        if (p.Kind == XmlMemberKind.Text)
                        {
                            if (member is not null)
                            {
                                if (p.ActualType == typeof(byte[]) || p.ActualType == typeof(Memory<byte>) || p.ActualType == typeof(ReadOnlyMemory<byte>))
                                {
#pragma warning disable MA0015 // Contract pins ParamName == null for malformed getter assignability failures.
                                    if (!p.ActualType.IsInstanceOfType(member)) throw new ArgumentException($"Value is not assignable to '{p.PropertyType}'.");
#pragma warning restore MA0015
                                    if (member is byte[] textBytes)
                                    {
                                        if (textBytes.Length > 0) writer.WriteBase64(textBytes, 0, textBytes.Length);
                                        else writer.WriteString(string.Empty);
                                    }
                                    else if (member is ReadOnlyMemory<byte> textRom)
                                    {
                                        if (textRom.IsEmpty)
                                        {
                                            if (p.IsNullableValueType)
                                                throw new XmlProcessingException($"Empty nullable text '{p.Name}' would read as null; use an element member.");
                                            writer.WriteString(string.Empty);
                                        }
                                        else
                                        {
                                            WriteBase64Memory(writer, textRom);
                                        }
                                    }
                                    else if (member is Memory<byte> textMem)
                                    {
                                        if (textMem.IsEmpty)
                                        {
                                            if (p.IsNullableValueType)
                                                throw new XmlProcessingException($"Empty nullable text '{p.Name}' would read as null; use an element member.");
                                            writer.WriteString(string.Empty);
                                        }
                                        else
                                        {
                                            WriteBase64Memory(writer, textMem);
                                        }
                                    }
                                }
                                else
                                {
                                    string text = Scalar.FormatDeclared(member, p.PropertyType);
                                    if (text.Length == 0 && p.IsNullableValueType)
                                        throw new XmlProcessingException($"Empty nullable text '{p.Name}' would read as null; use an element member.");
                                    writer.WriteString(text);
                                }
                            }
                            else if (p.IsRequired || !p.IsNullableValueType)
                                throw new XmlProcessingException($"Null text '{p.Name}' has no unambiguous XML representation; use an element member.");
                        }
                        else if (p.IsScalar && !hasConverters && member is not null)
                        {
                            if (depth + 1 >= options.MaxDepth) throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                            VerifySelectedEditionName(p.Name, options);
#pragma warning disable MA0015 // Contract pins ParamName == null for malformed getter assignability failures.
                            if (!p.ActualType.IsInstanceOfType(member)) throw new ArgumentException($"Value is not assignable to '{p.PropertyType}'.");
#pragma warning restore MA0015
                            if (layoutContent) WriteLayout(writer, depth + 1, options);
                            writer.WriteStartElement(p.Name, p.NamespaceUri);
                            WriteScalarElementContent(writer, member, p.ActualType);
                            writer.WriteEndElement();
                            wroteChild = true;
                        }
                        else if (p.IsUnwrappedCollection)
                        {
                            var unwrappedShape = options.GetCollection(p.PropertyType);
                            if (unwrappedShape.ItemType is null || unwrappedShape.IsDictionary)
                                throw new NotSupportedException($"Unwrapped collection member '{p.Name}' requires a non-dictionary collection type.");
                            if (member is null)
                            {
                                if (p.IsRequired) throw new XmlProcessingException($"Required member '{p.Name}' is null.");
                                continue;
                            }
                            if (!p.PropertyType.IsInstanceOfType(member))
                            {
#pragma warning disable MA0015 // Contract pins ParamName == null for malformed getter assignability failures.
                                throw new ArgumentException($"Value is not assignable to '{p.PropertyType}'.");
#pragma warning restore MA0015
                            }
                            bool trackActive = !Scalar.IsSupported(unwrappedShape.ItemType);
                            bool addedMember = false;
                            if (trackActive)
                            {
                                if (active is not null && active.Contains(member))
                                {
                                    if (options.IgnoreReferenceCycles) continue;
                                    throw new XmlProcessingException("A reference cycle was detected.");
                                }
                                active ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
                                addedMember = active.Add(member);
                            }
                            try
                            {
                                if (!unwrappedShape.ItemType.IsValueType && member is object[] unwrappedArray)
                                {
                                    for (int u = 0; u < unwrappedArray.Length; u++)
                                    {
                                        WriteElement(writer, p.Name, p.NamespaceUri, unwrappedArray[u], unwrappedShape.ItemType, options, active, depth + 1, rootInfo, layoutContent);
                                        wroteChild = true;
                                    }
                                }
                                else
                                {
                                    foreach (var item in (IEnumerable)member)
                                    {
                                        WriteElement(writer, p.Name, p.NamespaceUri, item, unwrappedShape.ItemType, options, active, depth + 1, rootInfo, layoutContent);
                                        wroteChild = true;
                                    }
                                }
                            }
                            finally { if (addedMember) active!.Remove(member); }
                        }
                        else
                        {
                            if (member is null && p.IgnoreCondition is null && options.IgnoreNullValues && !p.IsRequired) continue;
                            string? itemName = p.CollectionItemName ?? (options.UseCollectionPropertyNameAsItemName ? p.Name : null);
                            string? itemNs = p.CollectionItemNamespace ?? (options.UseCollectionPropertyNameAsItemName ? p.NamespaceUri : null);
                            WriteElement(writer, p.Name, p.NamespaceUri, member, p.PropertyType, options, active, depth + 1, rootInfo, layoutContent,
                                collectionItemName: itemName, collectionItemNamespace: itemNs);
                            wroteChild = true;
                        }
                    }
                    info.OnSerialized?.Invoke(value);
                }
            }
            finally { if (addedToActive) active!.Remove(value); }
        }
        if (layoutContent && wroteChild) WriteLayout(writer, depth, options);
        writer.WriteEndElement();
    }

    private static void WriteScalarElementContent(CoreXmlWriter writer, object value, Type actualType)
    {
        if (value is string s)
        {
            if (s.Length > 0) writer.WriteString(s);
            return;
        }
        if (value is byte[] bytes)
        {
            if (bytes.Length > 0) writer.WriteBase64(bytes, 0, bytes.Length);
            return;
        }
        if (value is ReadOnlyMemory<byte> rom)
        {
            WriteBase64Memory(writer, rom);
            return;
        }
        if (value is Memory<byte> mem)
        {
            WriteBase64Memory(writer, mem);
            return;
        }
        if (writer is Internal.Writer.CoreUtf8XmlWriter feWriter && !actualType.IsEnum)
        {
            Span<byte> buf = stackalloc byte[64];
            if (Scalar.TryFormatAsciiUtf8(value, actualType, buf, out int written))
            {
                if (written > 0) feWriter.WriteValidatedAscii(buf[..written]);
                return;
            }
        }
        string scalarText = Scalar.Format(value, actualType);
        if (scalarText.Length > 0) writer.WriteString(scalarText);
    }

    private static void WriteBase64Memory(CoreXmlWriter writer, ReadOnlyMemory<byte> memory)
    {
        if (memory.IsEmpty) return;
        if (MemoryMarshal.TryGetArray(memory, out ArraySegment<byte> seg) && seg.Array is not null)
        {
            writer.WriteBase64(seg.Array, seg.Offset, seg.Count);
            return;
        }
        const int ChunkSize = 12288; // Multiple of 3 for padding-free chunked Base64 encoding.
        byte[] chunk = ArrayPool<byte>.Shared.Rent(Math.Min(memory.Length, ChunkSize));
        try
        {
            ReadOnlySpan<byte> remaining = memory.Span;
            while (!remaining.IsEmpty)
            {
                int take = Math.Min(remaining.Length, ChunkSize);
                remaining[..take].CopyTo(chunk);
                writer.WriteBase64(chunk, 0, take);
                remaining = remaining[take..];
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
        GC.KeepAlive(memory);
    }

    private static byte[] ReadElementBase64(CoreXmlReader reader)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(8192);
        int total = 0;
        try
        {
            while (true)
            {
                if (buffer.Length - total < 4096)
                {
                    byte[] grown = ArrayPool<byte>.Shared.Rent(checked(buffer.Length * 2));
                    buffer.AsSpan(0, total).CopyTo(grown);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = grown;
                }
                int read = reader.ReadElementContentAsBase64(buffer, total, buffer.Length - total);
                if (read == 0) break;
                total += read;
            }
            if (total == 0) return [];
            byte[] result = new byte[total];
            buffer.AsSpan(0, total).CopyTo(result);
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void ReadContentBase64Chunked(CoreXmlReader reader, ref byte[]? buffer, ref int total)
    {
        buffer ??= ArrayPool<byte>.Shared.Rent(8192);
        while (true)
        {
            if (buffer.Length - total < 4096)
            {
                byte[] grown = ArrayPool<byte>.Shared.Rent(checked(buffer.Length * 2));
                buffer.AsSpan(0, total).CopyTo(grown);
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = grown;
            }
            int read = reader.ReadContentAsBase64(buffer, total, buffer.Length - total);
            if (read == 0) break;
            total += read;
        }
    }

    private static string PrepareDictionaryEntryKey(string rawKey, int depth, XmlSerializerOptions options,
        XmlNamingPolicy? keyPolicy, HashSet<string>? keys)
    {
        if (depth + 1 >= options.MaxDepth) throw new XmlProcessingException("XML depth limit exceeded.");
        if (keyPolicy is null) return rawKey;
        ArgumentNullException.ThrowIfNull(rawKey);
        string converted = keyPolicy.ConvertName(rawKey) ?? throw new InvalidOperationException("The dictionary key naming policy returned null.");
        if (!keys!.Add(converted)) throw new XmlProcessingException($"Dictionary key naming policy produced duplicate key '{converted}'.");
        return converted;
    }

    private static void WriteDictionaryEntry(CoreXmlWriter writer, object rawKey, object? entryValue, Type valueType,
        XmlSerializerOptions options, HashSet<object>? active, int depth, XmlTypeInfo? rootInfo, bool layoutContent,
        XmlNamingPolicy? keyPolicy, HashSet<string>? keys)
    {
        if (depth + 1 >= options.MaxDepth) throw new XmlProcessingException("XML depth limit exceeded.");
        string? key = null;
        if (keyPolicy is not null)
        {
            key = (string)rawKey;
#pragma warning disable MA0015 // Dictionary key contract pins ParamName == "key".
            ArgumentNullException.ThrowIfNull(key);
#pragma warning restore MA0015
            key = keyPolicy.ConvertName(key) ?? throw new InvalidOperationException("The dictionary key naming policy returned null.");
            if (!keys!.Add(key)) throw new XmlProcessingException($"Dictionary key naming policy produced duplicate key '{key}'.");
        }
        if (layoutContent) WriteLayout(writer, depth + 1, options);
        writer.WriteStartElement("Entry", "");
        writer.WriteAttributeString("key", keyPolicy is null ? (string)rawKey : key);
        WriteElement(writer, "Value", "", entryValue, valueType, options, active, depth + 2, rootInfo, layoutContent);
        if (layoutContent) WriteLayout(writer, depth + 1, options);
        writer.WriteEndElement();
    }

    private static string NormalizeAttributeText(string name, string ns, string text)
    {
        // Avoid the platform's allocating trim and value-bearing error for xml:space.
        if (!string.Equals(name, "space", StringComparison.Ordinal) || !string.Equals(ns, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal)) return text;
        var token = text.AsSpan().Trim(" \t\r\n");
        if (token is "default") return "default";
        if (token is "preserve") return "preserve";
#pragma warning disable MA0015 // xml:space contract requires a fixed non-value-bearing message without a parameter suffix.
        throw new ArgumentException("xml:space must be 'default' or 'preserve'.");
#pragma warning restore MA0015
    }

    private static void WriteLayout(CoreXmlWriter writer, int depth, XmlSerializerOptions options)
    {
        // Consult the effective parent scope, after its attributes and before opening a child.
        var layout = GetLayout(writer.XmlSpace, depth, options);
        if (layout is not null) writer.WriteLayoutWhitespace(layout);
    }

    private static readonly string[] s_lfSpace2Layouts = CreateLayoutCache("\n", ' ', 2, 17);
    private static readonly string[] s_crlfSpace2Layouts = CreateLayoutCache("\r\n", ' ', 2, 17);

    private static string[] CreateLayoutCache(string newLine, char indentChar, int indentSize, int count)
    {
        var arr = new string[count];
        arr[0] = newLine;
        for (int d = 1; d < count; d++)
            arr[d] = newLine + new string(indentChar, d * indentSize);
        return arr;
    }

    private static string? GetLayout(CoreXmlSpace xmlSpace, int depth, XmlSerializerOptions options)
    {
        if (xmlSpace == CoreXmlSpace.Preserve) return null;
        if ((uint)depth >= (uint)options.MaxDepth) throw new XmlProcessingException("XML depth limit exceeded.");
        if (depth == 0 || options.IndentSize == 0) return options.NewLine;
        if (depth < 17 && options.IndentSize == 2 && options.IndentCharacter == ' ')
        {
            if (string.Equals(options.NewLine, "\n", StringComparison.Ordinal)) return s_lfSpace2Layouts[depth];
            if (string.Equals(options.NewLine, "\r\n", StringComparison.Ordinal)) return s_crlfSpace2Layouts[depth];
        }
        // Setters validate XML S and MaxDepth <= 1024: at most 2 + 127 * 1023 UTF16 units.
        // Only internally constructed XML S is raw; Entitize must not escape the layout's CRLF.
        return string.Create(checked(options.NewLine.Length + depth * options.IndentSize),
            (options.NewLine, options.IndentCharacter), static (span, settings) =>
            {
                settings.NewLine.AsSpan().CopyTo(span);
                span[settings.NewLine.Length..].Fill(settings.IndentCharacter);
            });
    }

    private static bool ShouldWriteMember(XmlPropertyInfo property, object target, object? member, XmlSerializerOptions options)
    {
        if (property.ShouldSerialize?.Invoke(target, member) == false)
        {
            if (property.IsRequired) throw new XmlProcessingException($"Required member '{property.Name}' cannot be suppressed by ShouldSerialize.");
            return false;
        }
        var condition = property.IgnoreCondition ?? options.DefaultIgnoreCondition;
        if (!property.IsRequired && condition == XmlIgnoreCondition.WhenWriting) return false;
        if (!property.IsRequired && property.Kind is XmlMemberKind.Element or XmlMemberKind.Attribute &&
            condition is XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull)
        {
            bool canBeNull = !property.PropertyType.IsValueType || Nullable.GetUnderlyingType(property.PropertyType) is not null;
            if (member is null && canBeNull) return false;
            if (member is not null && !canBeNull && condition == XmlIgnoreCondition.WhenWritingDefault &&
                IsDefaultMemberValue(property, member, options)) return false;
        }
        if (member is null && options.RespectNullableAnnotations && !property.IsGetNullable &&
            (property.IsRequired || property.Kind == XmlMemberKind.Text || property.Kind == XmlMemberKind.Element && (property.IgnoreCondition is not null || !options.IgnoreNullValues)))
            throw new XmlProcessingException($"Member '{property.Name}' does not allow a null getter result.");
        return true;
    }

    private static bool IsDefaultMemberValue(XmlPropertyInfo property, object member, XmlSerializerOptions options)
    {
        if (property.DefaultValueTest is { } test) return test(member);
        if (!Scalar.IsSupported(property.PropertyType) && options.FindConverter(property.PropertyType) is { } converter)
        {
#pragma warning disable MA0015 // Contract pins ParamName == null for malformed getter assignability failures.
            if (!property.PropertyType.IsInstanceOfType(member)) throw new ArgumentException($"Value is not assignable to '{property.PropertyType}'.");
#pragma warning restore MA0015
            return converter.IsDefaultValue(member);
        }
        return Scalar.IsDefault(member, property.PropertyType);
    }

    private static bool IsXmlWhitespaceOrEmpty(ReadOnlySpan<char> value) => value.Trim(" \t\r\n").IsEmpty;

    // Drain this value even after non-S text is detected so late reader faults win.
    // Do not advance: nil and object binding have different next-node error ordering.
    private static bool DrainWhitespaceChunks(CoreXmlReader reader, ref char[]? buffer, bool whitespace = true)
    {
        buffer ??= new char[1024];
        int count;
        while ((count = reader.ReadValueChunk(buffer, 0, buffer.Length)) != 0)
            if (whitespace) whitespace = IsXmlWhitespaceOrEmpty(buffer.AsSpan(0, count));
        return whitespace;
    }

    private static bool ReadNilContentIsXmlWhitespace(CoreXmlReader reader)
    {
        if (!reader.CanReadValueChunk)
        {
            string text = reader.ReadElementContentAsString();
            ThrowIfReaderFailed(reader);
            return IsXmlWhitespaceOrEmpty(text);
        }

        bool empty = reader.IsEmptyElement;
        bool hasContent = reader.Read();
        ThrowIfReaderFailed(reader);
        if (empty) return true;
        bool whitespace = true;
        char[]? buffer = null;
        while (hasContent)
        {
            switch (reader.NodeType)
            {
                case CoreXmlNodeType.EndElement:
                    // Match ReadElementContentAsString: reader failure past the close wins.
                    reader.Read();
                    ThrowIfReaderFailed(reader);
                    return whitespace;
                case CoreXmlNodeType.Element:
                    throw Error(reader, "A nil element must not contain child elements.");
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.CDATA:
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.SignificantWhitespace:
                    whitespace = DrainWhitespaceChunks(reader, ref buffer, whitespace);
                    break;
                case CoreXmlNodeType.Comment:
                case CoreXmlNodeType.ProcessingInstruction:
                    break;
                default:
                    throw Error(reader, "Unexpected node in a nil element.");
            }
            // Drain all values and parse later nodes even after finding non-S text.
            hasContent = reader.Read();
            ThrowIfReaderFailed(reader);
        }
        throw Error(reader, "Unexpected end of XML.");
    }

    private static object? ReadElement(CoreXmlReader reader, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, bool participatingRoot = false,
        string? collectionItemName = null, string? collectionItemNamespace = null, bool isOperationRoot = false)
    {
        var nil = reader.GetAttribute("nil", Xsi);
        if (nil is not null && Scalar.ParseBoolean(nil))
        {
            if (type.IsValueType && Nullable.GetUnderlyingType(type) is null) throw Error(reader, $"Null cannot represent '{type}'.");
            if (options.UseXsiTypeDiscriminator && reader.GetAttribute("type", Xsi) is not null)
                throw Error(reader, "A nil element cannot carry a discriminator.");
            ValidateAttributes(reader, options, allowKey: false, allowNil: true);
            if (!ReadNilContentIsXmlWhitespace(reader)) throw Error(reader, "A nil element must not contain text.");
            return null;
        }
        var converter = options.FindConverter(type);
        if (converter is not null)
        {
            // Limit consumption so a converter cannot read sibling elements accidentally.
            ThrowIfReaderFailed(reader);
            object? result;
            using (var subtree = reader.ReadSubtree())
            {
                subtree.Read();
                result = converter.ReadCore(subtree, options);
                ThrowIfReaderFailed(reader);
                if (!subtree.EOF) throw Error(subtree, "Converter must consume exactly one complete element.");
            }
            // Successful callbacks and subtree cleanup cannot hide a reader failure.
            ThrowIfReaderFailed(reader);
            reader.Read();
            ThrowIfReaderFailed(reader);
            return result;
        }
        if (Scalar.IsSupported(type))
        {
            ValidateAttributes(reader, options, allowKey: false, allowNil: true);
            Type actualScalar = Nullable.GetUnderlyingType(type) ?? type;
            if (reader.CanReadBinaryContent &&
                (actualScalar == typeof(byte[]) || actualScalar == typeof(Memory<byte>) || actualScalar == typeof(ReadOnlyMemory<byte>)))
            {
                byte[] decoded = ReadElementBase64(reader);
                ThrowIfReaderFailed(reader);
                if (actualScalar == typeof(byte[])) return decoded;
                if (actualScalar == typeof(Memory<byte>)) return new Memory<byte>(decoded);
                return new ReadOnlyMemory<byte>(decoded);
            }
            string text = reader.ReadElementContentAsString();
            ThrowIfReaderFailed(reader);
            return Scalar.Parse(text, type);
        }
        var shape = options.GetCollection(type);
        if (shape.ItemType is not null)
            return ReadCollection(reader, shape, options, rootInfo, collectionItemName: collectionItemName, collectionItemNamespace: collectionItemNamespace);
        if (!participatingRoot && options.UseXsiTypeDiscriminator && type != typeof(object))
        {
            var token = reader.GetAttribute("type", Xsi);
            if (token is not null || type.IsAbstract)
            {
                var polyCandidate = rootInfo is not null && rootInfo.Type == type ? rootInfo : options.GetTypeInfoCore(type);
                if (polyCandidate.PolymorphicBase is not null)
                {
                    var selected = token is not null
                        ? ResolveDiscriminator(reader, polyCandidate, token, options)
                        : throw Error(reader, "An abstract element requires a discriminator.");
                    ValidatePolymorphicConverter(options, selected);
                    rootInfo = selected;
                    type = selected.Type;
                    participatingRoot = true;
                }
                else if (token is not null && !MatchesExpandedDiscriminator(reader, token, polyCandidate.RootName))
                {
                    throw Error(reader, "Unknown root discriminator.");
                }
            }
        }
        return ReadObject(reader, type, options, rootInfo, participatingRoot, isOperationRoot);
    }

    private static object ReadObject(CoreXmlReader reader, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, bool participatingRoot = false, bool isOperationRoot = false)
    {
        var info = ResolveTypeInfo(type, options, rootInfo);
        if (participatingRoot) rootInfo = null;
        if (info.ConstructorParameterIndices is not null && !isOperationRoot && reader.Depth != 0 && !ReferenceEquals(info, rootInfo))
            throw new NotSupportedException("Parameterized creation is supported only for the selected document root.");
        foreach (var property in info.Properties)
            if (property.ObjectCreationHandling == XmlObjectCreationHandling.Populate &&
                options.FindConverter(property.PropertyType) is not null)
                throw new NotSupportedException("Populate cannot bypass a selected list converter.");
        var lookup = options.PropertyNameCaseInsensitive ? info.GetCaseInsensitiveLookup() : info.Lookup;
        var unmapped = info.UnmappedMemberHandling ?? options.UnmappedMemberHandling;
        object? value = null;
        object?[]? gathered = null;
        if (info.ConstructorParameterIndices is not null) gathered = new object?[info.Properties.Count];
        else
        {
            value = info.CreateObject?.Invoke() ?? throw new NotSupportedException($"'{type}' needs a public parameterless constructor.");
            if (participatingRoot ? value.GetType() != type : !type.IsInstanceOfType(value)) throw new InvalidOperationException("Contract factory produced a different type.");
            info.OnDeserializing?.Invoke(value);
        }
        var assignmentOrder = gathered is null ? null : new List<int>(info.Properties.Count);
        var seen = new bool[info.Properties.Count];
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal) || (string.Equals(reader.NamespaceURI, Xsi, StringComparison.Ordinal) && string.Equals(reader.LocalName, "nil", StringComparison.Ordinal))) continue;
                if (participatingRoot && string.Equals(reader.NamespaceURI, GetDiscriminatorNamespace(options), StringComparison.Ordinal) && string.Equals(reader.LocalName, "type", StringComparison.Ordinal)) continue;
                if (lookup.TryGetValue((reader.LocalName, reader.NamespaceURI, XmlMemberKind.Attribute), out int index))
                {
                    var p = info.Properties[index];
                    if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                    {
                        if (seen[index]) throw Error(reader, $"Duplicate member '{reader.Name}'.");
                        seen[index] = true;
                    }
                    else Assign(value, p, Scalar.Parse(reader.Value, p.PropertyType), reader, options, seen, index, gathered, assignmentOrder);
                }
                else if (options.UseXsiTypeDiscriminator && string.Equals(reader.NamespaceURI, Xsi, StringComparison.Ordinal) && string.Equals(reader.LocalName, "type", StringComparison.Ordinal)) continue;
                else Unknown(reader, unmapped);
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        ThrowIfReaderFailed(reader);
        bool binaryText = info.TextIndex >= 0 && reader.CanReadBinaryContent &&
            info.Properties[info.TextIndex].PropertyType is var textPropType &&
            (textPropType == typeof(byte[]) || textPropType == typeof(Memory<byte>) || textPropType == typeof(ReadOnlyMemory<byte>));
        var text = info.TextIndex >= 0 && !binaryText ? new StringBuilder() : null;
        byte[]? binaryBuf = null;
        int binaryLen = 0;
        Dictionary<int, (CollectionShape Shape, object Builder)>? unwrappedBuilders = null;
        char[]? valueBuffer = null;
        try
        {
            if (!empty)
            {
                while (reader.NodeType != CoreXmlNodeType.EndElement)
                {
                    ThrowIfReaderFailed(reader);
                    if (reader.EOF || reader.NodeType == CoreXmlNodeType.None) throw Error(reader, "Unexpected end of XML.");
                    if (reader.NodeType == CoreXmlNodeType.Element)
                    {
                        if (lookup.TryGetValue((reader.LocalName, reader.NamespaceURI, XmlMemberKind.Element), out int index))
                        {
                            var p = info.Properties[index];
                            if (p.IsUnwrappedCollection)
                            {
                                if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                                {
                                    reader.Skip();
                                    ThrowIfReaderFailed(reader);
                                    seen[index] = true;
                                }
                                else
                                {
                                    var shape = options.GetCollection(p.PropertyType);
                                    if (shape.ItemType is null || shape.IsDictionary)
                                        throw new NotSupportedException($"Unwrapped collection member '{p.Name}' requires a non-dictionary collection type.");
                                    unwrappedBuilders ??= new Dictionary<int, (CollectionShape, object)>();
                                    if (!unwrappedBuilders.TryGetValue(index, out var entry))
                                    {
                                        object builder;
                                        if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate)
                                        {
                                            if (gathered is not null) throw new NotSupportedException("Populate cannot use gathered creation.");
                                            builder = p.Get(value!) ?? throw new NotSupportedException("Populate requires an existing collection instance.");
                                        }
                                        else
                                        {
                                            builder = shape.Create!();
                                        }
                                        entry = (shape, builder);
                                        unwrappedBuilders[index] = entry;
                                    }
                                    object? item = ReadElement(reader, shape.ItemType, options, rootInfo);
                                    if (shape.Add is { } add) add(entry.Builder, item);
                                    else ((IList)entry.Builder).Add(item);
                                    if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate) seen[index] = true;
                                }
                            }
                            else if (seen[index]) throw Error(reader, $"Duplicate member '{reader.Name}'.");
                            else if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                            {
                                // Skip through the guarded reader, retaining lexical, depth and quota validation.
                                reader.Skip();
                                ThrowIfReaderFailed(reader);
                                seen[index] = true;
                            }
                            else if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate)
                            {
                                if (gathered is not null) throw new NotSupportedException("Populate cannot use gathered creation.");
                                var nil = reader.GetAttribute("nil", Xsi);
                                if (nil is not null && Scalar.ParseBoolean(nil)) throw Error(reader, "Populate does not accept nil.");
                                var target = p.Get(value!);
                                if (target is null || target.GetType() != typeof(List<int>))
                                    throw new NotSupportedException("Populate requires an existing exact List<int>.");
                                string? itemName = p.CollectionItemName ?? (options.UseCollectionPropertyNameAsItemName ? p.Name : null);
                                string? itemNs = p.CollectionItemNamespace ?? (options.UseCollectionPropertyNameAsItemName ? p.NamespaceUri : null);
                                ReadCollection(reader, options.GetCollection(typeof(List<int>)), options, rootInfo, target, itemName, itemNs);
                                seen[index] = true;
                            }
                            else
                            {
                                string? itemName = p.CollectionItemName ?? (options.UseCollectionPropertyNameAsItemName ? p.Name : null);
                                string? itemNs = p.CollectionItemNamespace ?? (options.UseCollectionPropertyNameAsItemName ? p.NamespaceUri : null);
                                Assign(value, p, ReadElement(reader, p.PropertyType, options, rootInfo, collectionItemName: itemName, collectionItemNamespace: itemNs), reader, options, seen, index, gathered, assignmentOrder);
                            }
                        }
                        else { Unknown(reader, unmapped); reader.Skip(); ThrowIfReaderFailed(reader); }
                    }
                    else
                    {
                        if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                        {
                            if (binaryText)
                            {
                                ReadContentBase64Chunked(reader, ref binaryBuf, ref binaryLen);
                                ThrowIfReaderFailed(reader);
                                continue;
                            }
                            if (text is not null && reader.NodeType == CoreXmlNodeType.Text &&
                                reader.CanReadValueChunk)
                            {
                                // Consume the current text value through the reader's guarded chunk path.
                                valueBuffer ??= new char[1024];
                                int count;
                                while ((count = reader.ReadValueChunk(valueBuffer, 0, valueBuffer.Length)) != 0)
                                    text.Append(valueBuffer, 0, count);
                            }
                            else if (text is not null) text.Append(reader.Value);
                            else if (!(reader.CanReadValueChunk
                                ? DrainWhitespaceChunks(reader, ref valueBuffer)
                                : IsXmlWhitespaceOrEmpty(reader.Value)))
                                throw Error(reader, "Unexpected text in an object element.");
                        }
                        if (!reader.Read())
                        {
                            ThrowIfReaderFailed(reader);
                            throw Error(reader, "Unexpected end of XML.");
                        }
                        ThrowIfReaderFailed(reader);
                    }
                }
                ThrowIfReaderFailed(reader);
                reader.ReadEndElement();
                ThrowIfReaderFailed(reader);
            }
            if (unwrappedBuilders is not null)
            {
                foreach (var (index, (shape, builder)) in unwrappedBuilders)
                {
                    var p = info.Properties[index];
                    if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate) continue;
                    object finalized = shape.Complete is { } complete ? complete(builder) : builder;
                    Assign(value, p, finalized, reader, options, seen, index, gathered, assignmentOrder);
                }
            }
            if (binaryText)
            {
                var p = info.Properties[info.TextIndex];
                byte[] decoded;
                if (binaryLen == 0)
                {
                    decoded = [];
                }
                else
                {
                    decoded = new byte[binaryLen];
                    binaryBuf.AsSpan(0, binaryLen).CopyTo(decoded);
                }
                object content;
                if (p.PropertyType == typeof(byte[])) content = decoded;
                else if (p.PropertyType == typeof(Memory<byte>)) content = new Memory<byte>(decoded);
                else content = new ReadOnlyMemory<byte>(decoded);
                Assign(value, p, content, reader, options, seen, info.TextIndex, gathered, assignmentOrder);
            }
            else if (text is not null)
            {
                var p = info.Properties[info.TextIndex];
                // Empty text is a present value, including an empty string.
                object? content = text.Length == 0 && Nullable.GetUnderlyingType(p.PropertyType) is not null
                    ? null : Scalar.Parse(text.ToString(), p.PropertyType);
                Assign(value, p, content, reader, options, seen, info.TextIndex, gathered, assignmentOrder);
            }
        }
        finally
        {
            if (binaryBuf is not null) ArrayPool<byte>.Shared.Return(binaryBuf);
        }
        for (int i = 0; i < seen.Length; i++)
            if (info.Properties[i].IsRequired && !seen[i]) throw Error(reader, $"Required member '{info.Properties[i].Name}' is missing.");
        if (options.RespectRequiredConstructorParameters)
            foreach (int index in info.RequiredConstructorParameterIndices)
                if (!seen[index]) throw Error(reader, $"Required constructor parameter member '{info.Properties[index].Name}' is missing.");
        if (gathered is not null)
        {
            var indices = info.ConstructorParameterIndices!;
            var arguments = new object?[indices.Length];
            for (int i = 0; i < indices.Length; i++)
                arguments[i] = seen[indices[i]] ? gathered[indices[i]] : info.ConstructorParameterDefaults[i];
            // The creator may retain this array, including when it throws. Never pool, clear or reuse it.
            value = info.CreateObjectWithArgs!(arguments);
            if (value is null || !type.IsInstanceOfType(value)) throw new InvalidOperationException("Contract factory produced a null or different type.");
            info.OnDeserializing?.Invoke(value);
            foreach (int index in assignmentOrder!)
                if (!indices.Contains(index)) info.Properties[index].Set!(value, gathered[index]);
        }
        info.OnDeserialized?.Invoke(value!);
        return value!;
    }

    private static void Assign(object? target, XmlPropertyInfo property, object? value, CoreXmlReader reader, XmlSerializerOptions options, bool[] seen, int index, object?[]? gathered = null, List<int>? assignmentOrder = null)
    {
        if (seen[index]) throw Error(reader, $"Duplicate member '{property.Name}'.");
        if (value is null && options.RespectNullableAnnotations && !property.IsSetNullable)
            throw Error(reader, $"Member '{property.Name}' does not allow a null input.");
        if (gathered is not null) { gathered[index] = value; assignmentOrder!.Add(index); seen[index] = true; return; }
        if (property.Set is null) throw new NotSupportedException($"'{property.Name}' has no public setter; populate semantics are not yet supported.");
        property.Set(target!, value);
        seen[index] = true;
    }

    private static object ReadCollection(CoreXmlReader reader, CollectionShape shape, XmlSerializerOptions options, XmlTypeInfo? rootInfo, object? existing = null,
        string? collectionItemName = null, string? collectionItemNamespace = null)
    {
        ValidateAttributes(reader, options, allowKey: false, allowNil: true);
        var target = existing ?? shape.Create!();
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        ThrowIfReaderFailed(reader);
        if (!empty)
        {
            while (true)
            {
                CoreXmlNodeType content = reader.MoveToContent();
                ThrowIfReaderFailed(reader);
                if (content == CoreXmlNodeType.EndElement)
                    break;
                if (content != CoreXmlNodeType.Element) throw Error(reader, "Expected a collection item.");
                string expected = shape.IsDictionary ? "Entry" : (collectionItemName ?? "Item");
                string expectedNs = shape.IsDictionary ? "" : (collectionItemNamespace ?? "");
                if (!string.Equals(reader.LocalName, expected, StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, expectedNs, StringComparison.Ordinal))
                {
                    Unknown(reader, options);
                    reader.Skip();
                    ThrowIfReaderFailed(reader);
                    continue;
                }
                if (shape.IsDictionary)
                {
                    var key = reader.GetAttribute("key") ?? throw Error(reader, "A dictionary entry needs a key attribute.");
                    ValidateAttributes(reader, options, allowKey: true, allowNil: false);
                    var dictionary = (IDictionary)target;
                    if (dictionary.Contains(key)) throw Error(reader, $"Duplicate dictionary key '{key}'.");
                    if (reader.IsEmptyElement) throw Error(reader, "A dictionary entry needs one Value element.");
                    reader.ReadStartElement();
                    ThrowIfReaderFailed(reader);
                    CoreXmlNodeType valueNode = reader.MoveToContent();
                    ThrowIfReaderFailed(reader);
                    if (valueNode != CoreXmlNodeType.Element || !string.Equals(reader.LocalName, "Value", StringComparison.Ordinal) || reader.NamespaceURI.Length != 0)
                        throw Error(reader, "A dictionary entry needs one Value element.");
                    object? item = ReadElement(reader, shape.ItemType!, options, rootInfo);
                    CoreXmlNodeType endNode = reader.MoveToContent();
                    ThrowIfReaderFailed(reader);
                    if (endNode != CoreXmlNodeType.EndElement) throw Error(reader, "A dictionary entry needs exactly one Value.");
                    reader.ReadEndElement();
                    ThrowIfReaderFailed(reader);
                    dictionary.Add(key, item);
                }
                else
                {
                    var item = ReadElement(reader, shape.ItemType!, options, rootInfo);
                    if (shape.Add is { } add) add(target, item);
                    else ((IList)target).Add(item);
                }
            }
            reader.ReadEndElement();
            ThrowIfReaderFailed(reader);
        }
        return shape.Complete is { } complete ? complete(target) : target;
    }

    private static void ValidateAttributes(CoreXmlReader reader, XmlSerializerOptions options, bool allowKey, bool allowNil)
    {
        if (!reader.MoveToFirstAttribute()) return;
        do
        {
            if (string.Equals(reader.NamespaceURI, Xmlns, StringComparison.Ordinal)) continue;
            if (string.Equals(reader.NamespaceURI, Xsi, StringComparison.Ordinal) && string.Equals(reader.LocalName, "nil", StringComparison.Ordinal))
            {
                if (!allowNil) throw Error(reader, "The xsi:nil attribute is not supported on this element.");
                continue;
            }
            if (allowKey && reader.NamespaceURI.Length == 0 && string.Equals(reader.LocalName, "key", StringComparison.Ordinal)) continue;
            Unknown(reader, options);
        } while (reader.MoveToNextAttribute());
        reader.MoveToElement();
    }

    private static void Unknown(CoreXmlReader reader, XmlSerializerOptions options) => Unknown(reader, options.UnmappedMemberHandling);

    private static void Unknown(CoreXmlReader reader, XmlUnmappedMemberHandling handling)
    {
        if (handling == XmlUnmappedMemberHandling.Disallow)
            throw Error(reader, $"Unmapped XML member '{{{reader.NamespaceURI}}}{reader.LocalName}'.");
    }

    private static XmlProcessingException Error(CoreXmlReader reader, string message)
    {
        bool hasLineInfo = reader.HasLineInfo();
        return new XmlProcessingException(message, null, hasLineInfo ? reader.LineNumber : 0, hasLineInfo ? reader.LinePosition : 0);
    }
}
