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
        if (options.Converters.Count != 0) VerifyNativeWriterEdition(options);
        if (!type.IsClass || type == typeof(object) || Scalar.IsSupported(type) ||
            typeof(System.Collections.IEnumerable).IsAssignableFrom(type) ||
            options.FindConverter(type) is not null || options.GetCollection(type).ItemType is not null)
            throw new NotSupportedException("Async writing requires an ordinary flat object root without converters.");
        info ??= options.GetTypeInfoCore(type);
        if (info.Type != type || info.PolymorphicBase is not null)
            throw new NotSupportedException("Async writing does not support root polymorphism.");
        VerifySelectedEditionName(info.RootName.Name, options);
        VerifySelectedEditionMemberNames(info, options);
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

    private const int AsyncFlatStagingBudget = 4096;
    private const int AsyncFlatMaxNameLength = 1024;

    private static bool CanWriteFlatCandidate(XmlTypeInfo info, XmlSerializerOptions options, out int maxAttributes)
    {
        // Read only admitted metadata and actual frozen options, not getters, predicates,
        // converters or stream capabilities. No value-dependent cap or candidate retry.
        maxAttributes = 2; // A nil root/child has xsi:nil and its explicit declaration.
        if (options.Converters.Count != 0 || info.RootName.Namespace.Length != 0 ||
            !BoundedOrdinaryName(info.RootName.Name, options.FourthEdition)) return false;
        int attributes = 0;
        int rootAttributes = 0;
        int nilAttributes = checked(4 + "xsi:nil".Length + "true".Length +
            4 + "xmlns:xsi".Length + Encoding.UTF8.GetByteCount(Xsi));
        foreach (var p in info.Properties)
        {
            var scalar = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            if (p.Kind is not (XmlMemberKind.Element or XmlMemberKind.Attribute) || p.NamespaceUri.Length != 0 ||
                (scalar != typeof(string) && scalar != typeof(int) && scalar != typeof(bool)) ||
                !BoundedOrdinaryName(p.Name, options.FourthEdition))
                return false;
            if (p.Kind == XmlMemberKind.Attribute)
            {
                // Int32's minimum is 11 bytes; Boolean's longest spelling is false.
                // Nullable omission cannot increase the bound. Strings remain native.
                if (scalar == typeof(string)) return false;
                rootAttributes = checked(rootAttributes + 4 + Encoding.UTF8.GetByteCount(p.Name) +
                    (scalar == typeof(int) ? 11 : 5));
                if (rootAttributes > AsyncFlatStagingBudget) return false;
                attributes = checked(attributes + 1);
            }
            else
            {
                int nameBytes = Encoding.UTF8.GetByteCount(p.Name);
                if (checked(1 + nameBytes + nilAttributes + 3) > AsyncFlatStagingBudget ||
                    checked(1 + nameBytes + 1 + 512 * 5) > AsyncFlatStagingBudget) return false;
            }
        }
        // Namespace mode retains each start tag. StartElement commits only its parent's
        // tag, while layout commits that tag plus literal XML S in the same operation.
        // Include the longer spaced short close even when layout uses only '>'.
        int rootTag = checked(1 + Encoding.UTF8.GetByteCount(info.RootName.Name) +
            Math.Max(rootAttributes, nilAttributes) + 3);
        int layoutBytes = options.WriteIndented ? checked(options.NewLine.Length + options.IndentSize) : 0;
        if (checked(rootTag + layoutBytes) > AsyncFlatStagingBudget) return false;
        maxAttributes = Math.Max(attributes, 2);
        return true;

        static bool BoundedOrdinaryName(string name, bool fourthEdition)
        {
            return name.Length is > 0 and <= AsyncFlatMaxNameLength &&
                Internal.XmlNameCharacters.IsNCName(name, fourthEdition) &&
                Encoding.UTF8.GetByteCount(name) <= AsyncFlatMaxNameLength;
        }
    }

    private static async Task WriteFlatRootAsync(Stream destination, object? value, XmlSerializerOptions options,
        XmlTypeInfo info, CancellationToken token)
    {
        var output = new AsyncWriteStream(destination, token);
        var settings = options.WriterSettings();
        settings.Async = true;
        XmlWriter? writer = null;
        Utf8XmlStreamWriter? candidate = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (value is not null && value.GetType() != info.Type)
                throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");
            if (CanWriteFlatCandidate(info, options, out int maxAttributes))
            {
                // Selection proves pending tags and their next operations fit the stage.
                // This is not a document cap; residual contracts stay native.
                candidate = new Utf8XmlStreamWriter(destination, options.MaxDepth, AsyncFlatMaxNameLength,
                    maxAttributes: maxAttributes, maxDocumentBytes: long.MaxValue, stagingBudget: AsyncFlatStagingBudget,
                    namespaceMode: true, lexicalMode: options.WriteIndented, spaceBeforeEmptyClose: true,
                    fourthEdition: options.FourthEdition);
            }
            else
            {
                // Residual namespaces/Text/string attributes or exceeded staging bounds stay native.
                // Broader public metadata is not native name support; fail before output/model effects.
                VerifyNativeWriterEdition(options);
                VerifyNativeName(info.RootName.Name);
                VerifyNativeMemberNames(info);
                writer = XmlWriter.Create(output, settings);
            }
            if (0 >= options.MaxDepth) throw new XmlProcessingException("XML depth limit exceeded.");
            await StartElementAsync(info.RootName.Name, info.RootName.Namespace).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (value is null)
                await AttributeAsync("xsi", "nil", Xsi, "true").ConfigureAwait(false);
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
                        if (p.IsRequired) throw new XmlProcessingException($"Required attribute '{p.Name}' is null.");
                        continue;
                    }
                    await AttributeAsync(null, p.Name, p.NamespaceUri,
                        Scalar.FormatDeclared(member, p.PropertyType)).ConfigureAwait(false);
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
                            string text = Scalar.FormatDeclared(member, p.PropertyType);
                            if (text.Length == 0 && Nullable.GetUnderlyingType(p.PropertyType) is not null)
                                throw new XmlProcessingException($"Empty nullable text '{p.Name}' would read as null; use an element member.");
                            await TextAsync(text).ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                        }
                        else if (p.IsRequired || Nullable.GetUnderlyingType(p.PropertyType) is null)
                            throw new XmlProcessingException($"Null text '{p.Name}' has no unambiguous XML representation; use an element member.");
                        continue;
                    }
                    if (member is null && p.IgnoreCondition is null && options.IgnoreNullValues && !p.IsRequired) continue;
                    if (1 >= options.MaxDepth) throw new XmlProcessingException("XML depth limit exceeded.");
                    if (layout) await LayoutAsync(1).ConfigureAwait(false);
                    await StartElementAsync(p.Name, p.NamespaceUri).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (member is null)
                    {
                        if (p.PropertyType.IsValueType && Nullable.GetUnderlyingType(p.PropertyType) is null)
                            throw new InvalidOperationException($"Null cannot represent '{p.PropertyType}'.");
                        await AttributeAsync("xsi", "nil", Xsi, "true").ConfigureAwait(false);
                    }
                    else
                    {
                        await TextAsync(Scalar.FormatDeclared(member, p.PropertyType)).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                    }
                    await EndElementAsync().ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    wroteChild = true;
                }
                info.OnSerialized?.Invoke(value);
                token.ThrowIfCancellationRequested();
                if (layout && wroteChild) await LayoutAsync(0).ConfigureAwait(false);
            }
            await EndElementAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (candidate is not null)
            {
                await candidate.CompleteAsync(token).ConfigureAwait(false);
                await candidate.FlushAsync(token).ConfigureAwait(false);
            }
            else await writer!.FlushAsync().ConfigureAwait(false);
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

        ValueTask StartElementAsync(string name, string ns) => candidate is not null
            ? candidate.StartElementAsync(name, token)
            : new ValueTask(writer!.WriteStartElementAsync(null, name, ns));

        async ValueTask TextAsync(string text)
        {
            if (candidate is null)
            {
                await writer!.WriteStringAsync(text).ConfigureAwait(false);
                return;
            }
            token.ThrowIfCancellationRequested();
            // Validate the complete immutable value before committing its pending tag
            // or emitting any value bytes, not just the first bounded range.
            Utf8XmlWriter.ValidateCharacters(text);
            int index = 0;
            do
            {
                // Each UTF-16 unit costs at most 5 escaped UTF-8 bytes (& or CR).
                // 512 * 5 + 1024 + 2 (<name>) = 3586 < 4096. Text never follows
                // a nil attribute here; its pending tag is an ordinary element.
                int count = Math.Min(512, text.Length - index);
                if (count != 0 && char.IsHighSurrogate(text[index + count - 1])) count--;
                await candidate.TextAsync(text, index, count, token).ConfigureAwait(false);
                index += count;
            } while (index < text.Length);
            // The empty range is intentional: empty string seals the start tag,
            // producing <name></name>, unlike a null member's xsi:nil short close.
        }

        async ValueTask LayoutAsync(int depth)
        {
            if (candidate is null)
                await WriteAsyncLayout(writer!, depth, options, token).ConfigureAwait(false);
            else
            {
                token.ThrowIfCancellationRequested();
                // Selected metadata has no xml:space or mapped namespace scope.
                var layout = GetLayout(CoreXmlSpace.None, depth, options);
                if (layout is not null)
                    await candidate.LiteralElementWhitespaceAsync(layout, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
        }

        ValueTask EndElementAsync() => candidate is not null
            ? candidate.EndElementAsync(token)
            : new ValueTask(writer!.WriteEndElementAsync());

        async ValueTask AttributeAsync(string? prefix, string name, string ns, string text)
        {
            if (candidate is null)
                await WriteAsyncAttribute(writer!, prefix, name, ns, text, token).ConfigureAwait(false);
            else if (ns.Length == 0)
                await candidate.AttributeAsync(name, text, token).ConfigureAwait(false);
            else
            {
                // Only the binder's xsi:nil is namespaced here. Preserve native wire order.
                await candidate.AttributeAsync("xsi:nil", "true", token).ConfigureAwait(false);
                await candidate.AttributeAsync("xmlns:xsi", Xsi, token).ConfigureAwait(false);
            }
        }
    }

    private static async Task WriteAsyncAttribute(XmlWriter writer, string? prefix, string name, string ns,
        string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        text = NormalizeAttributeText(name, ns, text);
        await writer.WriteAttributeStringAsync(prefix, name, ns, text).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    private static async Task WriteAsyncLayout(XmlWriter writer, int depth, XmlSerializerOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var layout = GetLayout((CoreXmlSpace)(int)writer.XmlSpace, depth, options);
        if (layout is null) return;
        await writer.WriteRawAsync(layout).ConfigureAwait(false);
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
