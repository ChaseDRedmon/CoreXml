using System.Diagnostics.CodeAnalysis;
using System.Xml;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    /// <summary>Asynchronously writes a flat scalar object contract as UTF-8, leaving the stream open.</summary>
    /// <remarks>Supports string, int, bool and nullable int/bool members. Unsupported declared contracts are rejected before model or output effects. Failure can leave partial XML.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsync<T>(Stream utf8Xml, T value, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        options = Prepare(options);
        var info = PrepareAsyncWrite(typeof(T), options, null);
        cancellationToken.ThrowIfCancellationRequested();
        return WriteFlatRootAsync(utf8Xml, value, options, info, cancellationToken);
    }

    /// <summary>Asynchronously writes with actual options and authoritative operation-local root metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsync<T>(Stream utf8Xml, T value, XmlSerializerOptions options,
        XmlTypeInfo<T> typeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        options = Prepare(options);
        var info = PrepareAsyncWrite(typeof(T), options, typeInfo);
        cancellationToken.ThrowIfCancellationRequested();
        return WriteFlatRootAsync(utf8Xml, value, options, info, cancellationToken);
    }

    private static XmlTypeInfo PrepareAsyncWrite(Type type, XmlSerializerOptions options, XmlTypeInfo? info)
    {
        if (!type.IsClass || type == typeof(object) || Scalar.IsSupported(type) ||
            typeof(System.Collections.IEnumerable).IsAssignableFrom(type) ||
            options.FindConverter(type) is not null || options.GetCollection(type).ItemType is not null)
            throw new NotSupportedException("Async writing requires an ordinary flat object root without converters.");
        info ??= options.GetTypeInfoCore(type);
        if (info.Type != type || info.PolymorphicBase is not null)
            throw new NotSupportedException("Async writing does not support root polymorphism.");
        foreach (var property in info.Properties)
        {
            var memberType = property.PropertyType;
            var scalar = Nullable.GetUnderlyingType(memberType) ?? memberType;
            if ((scalar != typeof(string) && scalar != typeof(int) && scalar != typeof(bool)) ||
                options.FindConverter(memberType) is not null)
                throw new NotSupportedException($"Async writing does not support member '{property.Name}' of type '{memberType}'.");
        }
        return info;
    }

    private static async Task WriteFlatRootAsync(Stream destination, object? value, XmlSerializerOptions options,
        XmlTypeInfo info, CancellationToken token)
    {
        var output = new AsyncWriteStream(destination, token);
        var settings = options.WriterSettings();
        settings.Async = true;
        XmlWriter? writer = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (value is not null && value.GetType() != info.Type)
                throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");
            writer = XmlWriter.Create(output, settings);
            if (0 >= options.MaxDepth) throw new XmlException("XML depth limit exceeded.");
            await writer.WriteStartElementAsync(null, info.RootName.Name, info.RootName.Namespace).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (value is null)
                await WriteAsyncAttribute(writer, "xsi", "nil", Xsi, "true", token).ConfigureAwait(false);
            else
            {
                info.OnSerializing?.Invoke(value);
                token.ThrowIfCancellationRequested();
                foreach (var p in info.Properties)
                {
                    if (p.Kind != XmlMemberKind.Attribute) continue;
                    token.ThrowIfCancellationRequested();
                    var member = p.Get(value);
                    token.ThrowIfCancellationRequested();
                    bool write = ShouldWriteMember(p, value, member, options);
                    token.ThrowIfCancellationRequested();
                    if (!write) continue;
                    if (member is null)
                    {
                        if (p.IsRequired) throw new XmlException($"Required attribute '{p.Name}' is null.");
                        continue;
                    }
                    await WriteAsyncAttribute(writer, null, p.Name, p.NamespaceUri,
                        Scalar.FormatAttribute(member, p.PropertyType), token).ConfigureAwait(false);
                }
                bool layout = options.WriteIndented && info.TextIndex < 0;
                bool wroteChild = false;
                foreach (var p in info.Properties)
                {
                    if (p.Kind == XmlMemberKind.Attribute) continue;
                    token.ThrowIfCancellationRequested();
                    var member = p.Get(value);
                    token.ThrowIfCancellationRequested();
                    bool write = ShouldWriteMember(p, value, member, options);
                    token.ThrowIfCancellationRequested();
                    if (!write) continue;
                    if (p.Kind == XmlMemberKind.Text)
                    {
                        if (member is not null)
                        {
                            string text = Scalar.Format(member, p.PropertyType);
                            if (text.Length == 0 && Nullable.GetUnderlyingType(p.PropertyType) is not null)
                                throw new XmlException($"Empty nullable text '{p.Name}' would read as null; use an element member.");
                            await writer.WriteStringAsync(text).ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                        }
                        else if (p.IsRequired || Nullable.GetUnderlyingType(p.PropertyType) is null)
                            throw new XmlException($"Null text '{p.Name}' has no unambiguous XML representation; use an element member.");
                        continue;
                    }
                    if (member is null && p.IgnoreCondition is null && options.IgnoreNullValues && !p.IsRequired) continue;
                    if (1 >= options.MaxDepth) throw new XmlException("XML depth limit exceeded.");
                    if (layout) await WriteAsyncLayout(writer, 1, options, token).ConfigureAwait(false);
                    await writer.WriteStartElementAsync(null, p.Name, p.NamespaceUri).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (member is null)
                    {
                        if (p.PropertyType.IsValueType && Nullable.GetUnderlyingType(p.PropertyType) is null)
                            throw new InvalidOperationException($"Null cannot represent '{p.PropertyType}'.");
                        await WriteAsyncAttribute(writer, "xsi", "nil", Xsi, "true", token).ConfigureAwait(false);
                    }
                    else
                    {
                        var actual = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                        if (!actual.IsInstanceOfType(member)) throw new ArgumentException($"Value is not assignable to '{p.PropertyType}'.");
                        await writer.WriteStringAsync(Scalar.Format(member, p.PropertyType)).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                    }
                    await writer.WriteEndElementAsync().ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    wroteChild = true;
                }
                info.OnSerialized?.Invoke(value);
                token.ThrowIfCancellationRequested();
                if (layout && wroteChild) await WriteAsyncLayout(writer, 0, options, token).ConfigureAwait(false);
            }
            await writer.WriteEndElementAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await writer.FlushAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            // Every pending operation was awaited: cleanup cannot race its retained buffer.
            output.Discard = true;
            try { writer?.Dispose(); } catch { }
            throw;
        }
        output.Discard = true;
        writer?.Dispose();
    }

    private static async Task WriteAsyncAttribute(XmlWriter writer, string? prefix, string name, string ns,
        string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // The platform trims xml:space before validating and emitting it. Do not let
        // that trim allocate a second, potentially enormous, invalid attribute value.
        if (name == "space" && ns == "http://www.w3.org/XML/1998/namespace")
            text = SpaceToken(text);
        await writer.WriteAttributeStringAsync(prefix, name, ns, text).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    private static string SpaceToken(string value)
    {
        var token = value.AsSpan().Trim(" \t\r\n".AsSpan());
        if (token.SequenceEqual("default")) return "default";
        if (token.SequenceEqual("preserve")) return "preserve";
        throw new ArgumentException("xml:space must be 'default' or 'preserve'.");
    }

    private static async Task WriteAsyncLayout(XmlWriter writer, int depth, XmlSerializerOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (writer.XmlSpace == XmlSpace.Preserve) return;
        if ((uint)depth >= (uint)options.MaxDepth) throw new XmlException("XML depth limit exceeded.");
        await writer.WriteRawAsync(string.Create(checked(options.NewLine.Length + depth * options.IndentSize),
            (options.NewLine, options.IndentCharacter), static (span, settings) =>
            {
                settings.NewLine.AsSpan().CopyTo(span);
                span[settings.NewLine.Length..].Fill(settings.IndentCharacter);
            })).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    // XmlWriter has no token-bearing API. This borrowed facade supplies the operation token
    // and suppresses all cleanup output, including synchronous Dispose flushes.
    private sealed class AsyncWriteStream(Stream destination, CancellationToken token) : Stream
    {
        internal bool Discard;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { if (!Discard) throw new NotSupportedException("Synchronous output is forbidden."); }
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!Discard) throw new NotSupportedException("Synchronous output is forbidden.");
        }
        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (Discard) return;
            token.ThrowIfCancellationRequested();
            await destination.WriteAsync(buffer, offset, count, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Discard) return;
            token.ThrowIfCancellationRequested();
            await destination.WriteAsync(buffer, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            if (Discard) return;
            token.ThrowIfCancellationRequested();
            await destination.FlushAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
