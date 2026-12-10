#pragma warning disable CA1068, MA0006 // Preserves exact method signatures and body tokens pinned by tests/System.Text.Xml.WarningConsumers/route-policy.json (route-42).
using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    /// <summary>Reads one bounded built-in scalar document to EOF using the XML reader and Stream asynchronous APIs.</summary>
    /// <remarks>The stream remains open. The stream implementation determines whether its asynchronous reads are nonblocking. Cancellation awaits pending transport work, even when the transport ignores cancellation.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static ValueTask<T?> DeserializeAsync<T>(Stream xml, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default) =>
        DeserializeAsyncCore<T>(xml, options, cancellationToken, useCandidate: false);

    // Explicit private-backend qualification only; admission and binding remain shared.
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static ValueTask<T?> DeserializeCandidateAsync<T>(Stream xml, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default) =>
        DeserializeAsyncCore<T>(xml, options, cancellationToken, useCandidate: true);

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static async ValueTask<T?> DeserializeAsyncCore<T>(Stream xml, XmlSerializerOptions? options,
        CancellationToken cancellationToken, bool useCandidate)
    {
        ArgumentNullException.ThrowIfNull(xml);
        cancellationToken.ThrowIfCancellationRequested();
        options = Prepare(options);
        var type = ValidateRootType(typeof(T));
        if (options.AllowDtd || options.MaxCharactersInDocument <= 0 || options.MaxCharactersFromEntities <= 0)
            throw new NotSupportedException("Asynchronous reading requires prohibited DTDs and finite character quotas.");
        if (options.FindConverter(type) is not null)
            throw new NotSupportedException("Asynchronous reading supports only contracts without custom converters.");
        if (!Scalar.IsSupported(type))
        {
            if (useCandidate)
                throw new NotSupportedException("Asynchronous candidate reading supports only built-in scalar contracts.");
            return (T?)await StartStreamingFromStreamAsync(xml, type, options, rootInfo: null, context: null, cancellationToken).ConfigureAwait(false);
        }
        // Match the synchronous built-in scalar route: resolver metadata does not override its root.
        XmlTypeInfo? rootInfo = null;
        var root = RootName(type, options, ref rootInfo);
        Internal.XmlNameValidation.VerifyFourthEditionNCName(root.Name);
        if (root.Namespace == Xmlns)
            throw new NotSupportedException("The reserved xmlns name cannot be an asynchronous scalar root.");
        // Both owned factories are lazy: no synchronous transport read or initial prime.
        // Private qualification keeps its full finite byte profile and raw parser failures.
        using var reader = useCandidate ? options.CreateCandidateReader(xml) : options.CreatePublicByteReader(xml);

        ValueTask<bool> ReadNode() => ReadAsyncNode(reader, cancellationToken);
        while (await ReadNode().ConfigureAwait(false) && reader.NodeType is CoreXmlNodeType.XmlDeclaration or
            CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.Whitespace) { }
        if (reader.NodeType != CoreXmlNodeType.Element || reader.LocalName != root.Name || reader.NamespaceURI != root.Namespace)
            throw Error(reader, $"Expected root '{{{root.Namespace}}}{root.Name}'.");
        var value = await ReadAsyncScalar(reader, type, options, cancellationToken).ConfigureAwait(false);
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
        if (isNil && type.IsValueType && Nullable.GetUnderlyingType(type) is null)
            throw Error(reader, $"Null cannot represent '{type}'.");
        ValidateAttributes(reader, options, allowKey: false, allowNil: true);
        var text = new StringBuilder();
        char[]? nilBuffer = null;
        if (!reader.IsEmptyElement)
        {
            while (await ReadAsyncNode(reader, cancellationToken).ConfigureAwait(false) && reader.NodeType != CoreXmlNodeType.EndElement)
            {
                if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                {
                    if (isNil)
                    {
                        nilBuffer ??= new char[1024];
                        if (!await IsAsyncNilValueWhitespace(reader, nilBuffer, cancellationToken).ConfigureAwait(false))
                            throw Error(reader, "A nil element must not contain text.");
                    }
                    else
                    {
                        string value = await reader.GetValueAsync().ConfigureAwait(false);
                        if (value.Length > options.MaxCharactersInDocument - text.Length || value.Length > int.MaxValue - text.Length)
                            throw Error(reader, "Scalar exceeds the character limit.");
                        text.Append(value);
                    }
                }
                else if (reader.NodeType is not (CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction))
                    throw Error(reader, "A scalar element cannot contain child elements.");
            }
            if (reader.NodeType != CoreXmlNodeType.EndElement) throw Error(reader, "Unexpected end of XML.");
        }
        return (isNil, text.ToString());
    }

    // Drain only the current value, even after non-S text, so late reader failures win.
    private static async ValueTask<bool> IsAsyncNilValueWhitespace(CoreXmlReader reader, char[] buffer,
        CancellationToken cancellationToken)
    {
        bool whitespace = true;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = await reader.ReadValueChunkAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
            // Observe reader settlement/fault before cooperative cancellation, including cached values.
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0) return whitespace;
            if (whitespace) whitespace = IsXmlWhitespaceOrEmpty(buffer.AsSpan(0, count));
        }
    }
}
