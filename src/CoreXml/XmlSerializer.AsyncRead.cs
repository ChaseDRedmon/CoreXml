#pragma warning disable MA0006 // Preserves exact method signatures and body tokens pinned by tests/CoreXml.WarningConsumers/route-policy.json (route-42).
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

public static partial class XmlSerializer
{
    /// <summary>Reads one bounded built-in scalar document to EOF using the XML reader and Stream asynchronous APIs.</summary>
    /// <remarks>The stream remains open. The stream implementation determines whether its asynchronous reads are nonblocking. Cancellation awaits pending transport work, even when the transport ignores cancellation.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static ValueTask<T?> DeserializeAsync<T>(Stream xml, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default) =>
        DeserializeAsyncCore<T>(xml, options, cancellationToken);

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static async ValueTask<T?> DeserializeAsyncCore<T>(Stream xml, XmlSerializerOptions? options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(xml);
        cancellationToken.ThrowIfCancellationRequested();
        options = Prepare(options);
        var type = ValidateRootType(typeof(T));
        if (options.AllowDtd || options.MaxCharactersInDocument <= 0 || options.MaxCharactersFromEntities <= 0)
            throw new NotSupportedException("Asynchronous reading requires prohibited DTDs and finite character quotas.");
        if (options.FindConverter(type) is not null)
            throw new NotSupportedException("Asynchronous reading supports only contracts without custom converters.");
        if (!Scalar.IsSupported(type) || Scalar.IsQualifiedName(type))
            return (T?)await StartStreamingFromStreamAsync(xml, type, options, rootInfo: null, context: null, cancellationToken).ConfigureAwait(false);
        // Match the synchronous built-in scalar route: resolver metadata does not override its root.
        XmlTypeInfo? rootInfo = null;
        var root = RootName(type, options, ref rootInfo);
        Internal.XmlNameValidation.VerifyFourthEditionNCName(root.Name);
        if (root.Namespace == Xmlns)
            throw new NotSupportedException("The reserved xmlns name cannot be an asynchronous scalar root.");
        // Lazy owned reader factory: no synchronous transport read or initial prime.
        using var reader = options.CreatePublicByteReader(xml);

        ValueTask<bool> ReadNode() => ReadAsyncNode(reader, cancellationToken);
        while (await ReadNode().ConfigureAwait(false) && reader.NodeType is CoreXmlNodeType.XmlDeclaration or
            CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.Whitespace) { }
        if (reader.NodeType != CoreXmlNodeType.Element || reader.LocalName != root.Name || reader.NamespaceURI != root.Namespace)
            throw Error(reader, $"Expected root '{{{root.Namespace}}}{root.Name}'.");
#pragma warning disable IDE0042 // Preserves WarningConsumerBindingTests route-42 token shape
        var value = await ReadAsyncScalar(reader, type, options, cancellationToken).ConfigureAwait(false);
#pragma warning restore IDE0042
        // Match ReadElementContentAsString: advance past the element before conversion,
        // but do not scan the rest of the document until the scalar has parsed.
        bool more = await ReadNode().ConfigureAwait(false);
        T? result = value.IsNil ? default : (T?)Scalar.Parse(value.Text, type);
        while (more)
        {
            if (reader.NodeType is not (CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.Whitespace))
                throw Error(reader, "Content after the root element.");
            more = await ReadNode().ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    // The owned facade enforces publication checks and forwards the operation token to the parser.
    private static ValueTask<bool> ReadAsyncNode(CoreXmlReader reader, CancellationToken cancellationToken) =>
        ((DepthLimitedXmlReader)reader).ReadAsync(cancellationToken);

    // Stops on the scalar's closing node, without demanding the next sibling.
    private static async ValueTask<(bool IsNil, string Text)> ReadAsyncScalar(CoreXmlReader reader, Type type,
        XmlSerializerOptions options, CancellationToken cancellationToken)
    {
        string? nil = reader.GetAttribute("nil", Xsi);
        bool isNil = nil is not null && Scalar.ParseBoolean(nil);
        if (isNil)
        {
            if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
                throw Error(reader, $"Null cannot represent '{type}'.");
            RejectAlternativeDiscriminator(reader, options);
            if (options.UsesNestedDiscriminator && reader.GetAttribute(GetDiscriminatorLocalName(options), GetDiscriminatorNamespace(options)) is not null)
                throw Error(reader, "A nil element cannot carry a discriminator.");
        }
        ValidateAttributes(reader, options, allowKey: false, allowNil: true);
        string? single = null;
        StringBuilder? combined = null;
        char[]? nilBuffer = null;
        try
        {
            if (!reader.IsEmptyElement)
            {
                while (await ReadAsyncNode(reader, cancellationToken).ConfigureAwait(false) && reader.NodeType != CoreXmlNodeType.EndElement)
                {
                    if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                    {
                        if (isNil)
                        {
                            nilBuffer ??= ArrayPool<char>.Shared.Rent(1024);
                            if (!await IsAsyncNilValueWhitespace(reader, nilBuffer, cancellationToken).ConfigureAwait(false))
                                throw Error(reader, "A nil element must not contain text.");
                        }
                        else
                        {
                            string value = await reader.GetValueAsync().ConfigureAwait(ConfigureAwaitOptions.None);
                            int length = combined?.Length ?? single?.Length ?? 0;
                            if (value.Length > options.MaxCharactersInDocument - length || value.Length > int.MaxValue - length)
                                throw Error(reader, "Scalar exceeds the character limit.");
                            if (single is null) single = value;
                            else (combined ??= new StringBuilder(single)).Append(value);
                        }
                    }
                    else if (reader.NodeType is not (CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction))
                        throw Error(reader, "A scalar element cannot contain child elements.");
                }
                if (reader.NodeType != CoreXmlNodeType.EndElement) throw Error(reader, "Unexpected end of XML.");
            }
        }
        finally
        {
            if (nilBuffer is not null) ArrayPool<char>.Shared.Return(nilBuffer, clearArray: true);
        }
        return (isNil, combined?.ToString() ?? single ?? string.Empty);
    }

    // Drain only the current value, even after non-S text or CDATA, so late reader failures win.
    private static async ValueTask<bool> IsAsyncNilValueWhitespace(CoreXmlReader reader, char[] buffer,
        CancellationToken cancellationToken)
    {
        bool whitespace = reader.NodeType != CoreXmlNodeType.CDATA;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = await reader.ReadValueChunkAsync(buffer, 0, buffer.Length).ConfigureAwait(ConfigureAwaitOptions.None);
            // Observe reader settlement/fault before cooperative cancellation, including cached values.
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0) return whitespace;
            if (whitespace) whitespace = IsXmlWhitespaceOrEmpty(buffer.AsSpan(0, count));
        }
    }
}
