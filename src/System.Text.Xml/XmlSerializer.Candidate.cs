using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    // Explicit private synchronous qualification only; no public/default route selects these.
    // Reuse ordinary binding and its effect ordering, not the generated UTF-8 fast path.
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static void SerializeCandidate(Stream utf8Xml, object? value, Type inputType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(inputType);
        _ = ValidateRootType(inputType);
        options = Prepare(options);
        WriteRoot(options.CreateCandidateWriter(utf8Xml), value, inputType, options);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static void SerializeCandidate(TextWriter output, object? value, Type inputType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(inputType);
        _ = ValidateRootType(inputType);
        options = Prepare(options);
        WriteRoot(options.CreateCandidateWriter(output), value, inputType, options);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static void SerializeCandidate(Stream utf8Xml, object? value, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        WriteRoot(options.CreateCandidateWriter(utf8Xml), value, type, options, typeInfo);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static void SerializeCandidate(TextWriter output, object? value, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        WriteRoot(options.CreateCandidateWriter(output), value, type, options, typeInfo);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static object? DeserializeCandidate(Stream xml, Type returnType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(returnType);
        _ = ValidateRootType(returnType);
        options = Prepare(options);
        using var reader = options.CreateCandidateReader(xml);
        return ReadRoot(reader, returnType, options);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static object? DeserializeCandidate(TextReader xml, Type returnType, XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(returnType);
        _ = ValidateRootType(returnType);
        options = Prepare(options);
        using var reader = options.CreateCandidateReader(xml);
        return ReadRoot(reader, returnType, options);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static object? DeserializeCandidate(Stream xml, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        using var reader = options.CreateCandidateReader(xml);
        return ReadRoot(reader, type, options, typeInfo);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static object? DeserializeCandidate(TextReader xml, XmlSerializerOptions options, XmlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        var type = ValidateRootType(typeInfo.Type);
        options = Prepare(options);
        using var reader = options.CreateCandidateReader(xml);
        return ReadRoot(reader, type, options, typeInfo);
    }
}
