using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    /// <summary>Reads one bounded built-in scalar document to EOF using the XML reader and Stream asynchronous APIs.</summary>
    /// <remarks>The stream remains open. The stream implementation determines whether its asynchronous reads are nonblocking. Cancellation awaits pending transport work, even when the transport ignores cancellation.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static async ValueTask<T?> DeserializeAsync<T>(Stream xml, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        cancellationToken.ThrowIfCancellationRequested();
        options = Prepare(options);
        var type = ValidateRootType(typeof(T));
        if (!Scalar.IsSupported(type) || options.FindConverter(type) is not null)
            throw new NotSupportedException("Asynchronous reading supports only built-in scalar contracts without custom converters.");
        if (options.AllowDtd || options.MaxCharactersInDocument <= 0 || options.MaxCharactersFromEntities <= 0)
            throw new NotSupportedException("Asynchronous reading requires prohibited DTDs and finite character quotas.");
        // Match the synchronous built-in scalar route: resolver metadata does not override its root.
        XmlTypeInfo? rootInfo = null;
        var root = RootName(type, options, ref rootInfo);
        XmlConvert.VerifyNCName(root.Name);
        if (root.Namespace == Xmlns)
            throw new NotSupportedException("The reserved xmlns name cannot be an asynchronous scalar root.");
        var settings = options.ReaderSettings();
        settings.Async = true;
        using var transport = new AsyncReadStream(xml, cancellationToken);
        using var reader = XmlReader.Create(transport, settings);

        ValueTask<bool> ReadNode() => ReadAsyncNode(reader, options, cancellationToken);
        while (await ReadNode().ConfigureAwait(false) && reader.NodeType is XmlNodeType.XmlDeclaration or
            XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.Whitespace) { }
        if (reader.NodeType != XmlNodeType.Element || reader.LocalName != root.Name || reader.NamespaceURI != root.Namespace)
            throw Error(reader, $"Expected root '{{{root.Namespace}}}{root.Name}'.");
        var value = await ReadAsyncScalar(reader, type, options, cancellationToken).ConfigureAwait(false);
        // Match ReadElementContentAsString: advance past the element before conversion,
        // but do not scan the rest of the document until the scalar has parsed.
        bool more = await ReadNode().ConfigureAwait(false);
        T? result = value.IsNil ? default : (T?)Scalar.Parse(value.Text, type);
        while (more)
        {
            if (reader.NodeType is not (XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.Whitespace))
                throw Error(reader, "Content after the root element.");
            more = await ReadNode().ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private static async ValueTask<bool> ReadAsyncNode(XmlReader reader, XmlSerializerOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool read = await reader.ReadAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!read) return false;
        if (reader.NodeType == XmlNodeType.Element)
        {
            if (reader.Depth >= options.MaxDepth) throw Error(reader, $"XML depth exceeds the limit of {options.MaxDepth}.");
            if (reader.Prefix == "xmlns") throw Error(reader, "Element names must not have the reserved 'xmlns' prefix.");
        }
        if (reader.NodeType == XmlNodeType.EntityReference) throw Error(reader, "Unexpanded XML entity reference.");
        if (reader.NodeType == XmlNodeType.XmlDeclaration)
        {
            string version = reader.GetAttribute("version") ?? "";
            if (version.Length < 3 || !version.StartsWith("1.", StringComparison.Ordinal) ||
                version.AsSpan(2).ContainsAnyExceptInRange('0', '9'))
                throw Error(reader, "An XML version must match '1.' followed by ASCII digits.");
        }
        return true;
    }

    // Stops on the scalar's closing node, without demanding the next sibling.
    private static async ValueTask<(bool IsNil, string Text)> ReadAsyncScalar(XmlReader reader, Type type,
        XmlSerializerOptions options, CancellationToken cancellationToken)
    {
        string? nil = reader.GetAttribute("nil", Xsi);
        bool isNil = nil is not null && XmlConvert.ToBoolean(nil);
        if (isNil && type.IsValueType && Nullable.GetUnderlyingType(type) is null)
            throw Error(reader, $"Null cannot represent '{type}'.");
        ValidateAttributes(reader, options, allowKey: false, allowNil: true);
        var text = new StringBuilder();
        if (!reader.IsEmptyElement)
        {
            while (await ReadAsyncNode(reader, options, cancellationToken).ConfigureAwait(false) && reader.NodeType != XmlNodeType.EndElement)
            {
                if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                {
                    string value = await reader.GetValueAsync().ConfigureAwait(false);
                    if (isNil)
                    {
                        if (!string.IsNullOrWhiteSpace(value)) throw Error(reader, "A nil element must not contain text.");
                    }
                    else
                    {
                        if (value.Length > options.MaxCharactersInDocument - text.Length || value.Length > int.MaxValue - text.Length)
                            throw Error(reader, "Scalar exceeds the character limit.");
                        text.Append(value);
                    }
                }
                else if (reader.NodeType is not (XmlNodeType.Comment or XmlNodeType.ProcessingInstruction))
                    throw Error(reader, "A scalar element cannot contain child elements.");
            }
            if (reader.NodeType != XmlNodeType.EndElement) throw Error(reader, "Unexpected end of XML.");
        }
        return (isNil, text.ToString());
    }

    // XmlReader has no token parameter. Forward the operation token at the transport boundary;
    // never race pending reads against cancellation or release their buffers before settlement.
    private sealed class AsyncReadStream(Stream input, CancellationToken token) : Stream
    {
        public override bool CanRead => input.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Synchronous reads are prohibited.");
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            using var linked = Link(cancellationToken);
            var effective = linked?.Token ?? token;
            effective.ThrowIfCancellationRequested();
            int countRead = await input.ReadAsync(buffer, offset, count, effective).ConfigureAwait(false);
            effective.ThrowIfCancellationRequested();
            return countRead;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            using var linked = Link(cancellationToken);
            var effective = linked?.Token ?? token;
            effective.ThrowIfCancellationRequested();
            int countRead = await input.ReadAsync(buffer, effective).ConfigureAwait(false);
            effective.ThrowIfCancellationRequested();
            return countRead;
        }
        private CancellationTokenSource? Link(CancellationToken other) => other.CanBeCanceled && other != token
            ? CancellationTokenSource.CreateLinkedTokenSource(token, other) : null;
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { } // The caller owns input.
    }
}
