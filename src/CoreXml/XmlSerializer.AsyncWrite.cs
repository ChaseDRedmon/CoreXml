using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using CoreXml.Internal.Writer;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

public static partial class XmlSerializer
{
    /// <summary>Asynchronously serializes a value as UTF-8 XML into a <see cref="Stream"/>, leaving the stream open.</summary>
    /// <remarks>Flat scalar object contracts use the bounded flat async path; nested graphs, collections, dictionaries, all supported scalars, polymorphism, and converters stream with incremental threshold flushing.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static Task SerializeAsync<T>(Stream utf8Xml, T value, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        options = Prepare(options);
        var info = PrepareAsyncWrite(typeof(T), options, null);
        if (info is null)
            return StartStreamingToStreamAsync(utf8Xml, value, typeof(T), options, null, cancellationToken);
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
        if (info is null)
            return StartStreamingToStreamAsync(utf8Xml, value, typeof(T), options, typeInfo, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return WriteFlatRootAsync(utf8Xml, value, options, info, cancellationToken);
    }

    private static XmlTypeInfo? PrepareAsyncWrite(Type type, XmlSerializerOptions options, XmlTypeInfo? info)
    {
        if (options.IsXml11 || options.HasNamespacePrefixes || options.PreservesReferences || options.XopResolver is not null || !type.IsClass || type == typeof(object) || Scalar.IsSupported(type) ||
            typeof(System.Collections.IEnumerable).IsAssignableFrom(type) ||
            options.FindConverter(type) is not null || options.GetCollection(type).ItemType is not null)
            return null;
        info ??= options.GetTypeInfoCore(type);
        // The flat scalar property list omits extension-data and wildcard slots.
        // Only the general streaming writer can replay those overflow members.
        if (info.Type != type || info.PolymorphicBase is not null || info.IsUnion || info.HasOverflowMembers)
            return null;
        foreach (var property in info.Properties)
        {
            var memberType = property.PropertyType;
            var scalar = Nullable.GetUnderlyingType(memberType) ?? memberType;
            if ((scalar != typeof(string) && scalar != typeof(int) && scalar != typeof(bool)) ||
                options.FindConverter(memberType) is not null)
                return null;
        }
        VerifySelectedEditionName(info.RootName.Name, options);
        VerifySelectedEditionMemberNames(info, options);
        VerifyAsyncMetadataBounds(info.RootName.Name, info.RootName.Namespace);
        foreach (var property in info.Properties)
        {
            if (property.Kind != XmlMemberKind.Text)
                VerifyAsyncMetadataBounds(property.Name, property.NamespaceUri);
        }
        return info;
    }

    private static void VerifyAsyncMetadataBounds(string name, string ns)
    {
        if (name.Length > CoreUtf8XmlWriter.AsyncMaxNameLength ||
            ns.Length > CoreUtf8XmlWriter.AsyncPendingTagBudget)
            throw new NotSupportedException("Async XML metadata exceeds the bounded name or namespace profile.");
    }

    private const int AsyncFlatStagingBudget = 4096;
    private const int AsyncFlatMaxNameLength = 1024;

    private static bool CanWriteFlatCandidate(XmlTypeInfo info, XmlSerializerOptions options, out int maxAttributes)
    {
        // Read only admitted metadata and actual frozen options, not getters, predicates,
        // converters or stream capabilities. No value-dependent cap or candidate retry.
        maxAttributes = 2; // A nil root/child has xsi:nil and its explicit declaration.
        if (options.IsXml11 || info.RootName.Namespace.Length != 0 ||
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
                // Nullable omission cannot increase the bound. Strings use the extended stage.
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
        CoreUtf8XmlWriter? writer = null;
        Utf8XmlStreamWriter.Stage? stage = null;
        Utf8XmlStreamWriter? candidate = null;
        byte[]? scalarScratch = null;
        token.ThrowIfCancellationRequested();
        if (value is not null && value.GetType() != info.Type)
            throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");
        try
        {
            if (CanWriteFlatCandidate(info, options, out int maxAttributes))
            {
                // Selection proves pending tags and their next operations fit the stage.
                // This is not a document cap; residual contracts use the bounded owned adapter.
                candidate = new Utf8XmlStreamWriter(destination, options.MaxDepth, AsyncFlatMaxNameLength,
                    maxAttributes: maxAttributes, maxDocumentBytes: long.MaxValue, stagingBudget: AsyncFlatStagingBudget,
                    namespaceMode: true, lexicalMode: options.WriteIndented, spaceBeforeEmptyClose: true,
                    fourthEdition: options.FourthEdition);
                scalarScratch = ArrayPool<byte>.Shared.Rent(128);
            }
            else
            {
                stage = new Utf8XmlStreamWriter.Stage(CoreUtf8XmlWriter.AsyncPendingTagBudget + 4096);
                writer = CoreUtf8XmlWriter.CreateAsyncStage(stage, options);
            }
            if (0 >= options.MaxDepth) throw new XmlProcessingException("XML depth limit exceeded.", XmlProcessingFailureKind.MaxDepthExceeded);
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
                if (candidate is not null && p.NamespaceUri.Length == 0 && !p.Name.StartsWith("xml", StringComparison.Ordinal))
                {
                    Type actualAttrType = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                    if (member.GetType() == actualAttrType && Scalar.TryFormatAsciiUtf8(member, actualAttrType, scalarScratch!, out int attrUtf8Len))
                    {
                        await candidate.AttributeUtf8Async(p.Name, scalarScratch.AsMemory(0, attrUtf8Len), token).ConfigureAwait(false);
                        continue;
                    }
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
                        Type actualTextType = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                        if (candidate is not null && member.GetType() == actualTextType && Scalar.TryFormatAsciiUtf8(member, actualTextType, scalarScratch!, out int textUtf8Len))
                        {
                            if (textUtf8Len == 0 && Nullable.GetUnderlyingType(p.PropertyType) is not null)
                                throw new XmlProcessingException($"Empty nullable text '{p.Name}' would read as null; use an element member.");
                            await candidate.TextUtf8Async(scalarScratch.AsMemory(0, textUtf8Len), token).ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                        }
                        else
                        {
                            string text = Scalar.FormatDeclared(member, p.PropertyType);
                            if (text.Length == 0 && Nullable.GetUnderlyingType(p.PropertyType) is not null)
                                throw new XmlProcessingException($"Empty nullable text '{p.Name}' would read as null; use an element member.");
                            await TextAsync(text).ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                        }
                    }
                    else if (p.IsRequired || Nullable.GetUnderlyingType(p.PropertyType) is null)
                        throw new XmlProcessingException($"Null text '{p.Name}' has no unambiguous XML representation; use an element member.");
                    continue;
                }
                if (member is null && p.IgnoreCondition is null && options.IgnoreNullValues && !p.IsRequired) continue;
                if (1 >= options.MaxDepth) throw new XmlProcessingException("XML depth limit exceeded.", XmlProcessingFailureKind.MaxDepthExceeded);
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
                    // Stock-aligned empty-content spelling (#392): an element member whose value formats to
                    // "" stages no text at all, so EndElementAsync self-closes - same rule as the sync writer.
                    if (candidate is not null)
                    {
                        if (member is string str)
                        {
                            if (str.Length > 0)
                            {
                                if (str.Length <= 512)
                                {
                                    Utf8XmlWriter.ValidateCharacters(str);
                                    await candidate.TextAsync(str, 0, str.Length, token).ConfigureAwait(false);
                                }
                                else
                                {
                                    await TextAsync(str).ConfigureAwait(false);
                                }
                            }
                        }
                        else
                        {
                            Type actualElemType = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                            if (member.GetType() == actualElemType && Scalar.TryFormatAsciiUtf8(member, actualElemType, scalarScratch!, out int elemUtf8Len))
                            {
                                if (elemUtf8Len > 0)
                                    await candidate.TextUtf8Async(scalarScratch.AsMemory(0, elemUtf8Len), token).ConfigureAwait(false);
                            }
                            else
                            {
                                string scalarText = Scalar.FormatDeclared(member, p.PropertyType);
                                if (scalarText.Length > 0)
                                    await TextAsync(scalarText).ConfigureAwait(false);
                            }
                        }
                    }
                    else
                    {
                        string scalarText = Scalar.FormatDeclared(member, p.PropertyType);
                        if (scalarText.Length > 0)
                            await TextAsync(scalarText).ConfigureAwait(false);
                    }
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
        else
        {
            BeginStage();
            writer!.WriteEndDocument();
            await DrainStageAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await destination.FlushAsync(token).ConfigureAwait(ConfigureAwaitOptions.None);
        }
            token.ThrowIfCancellationRequested();
        }
        finally
        {
            if (scalarScratch is not null) CoreXml.Internal.ZeroingArrayPool.Return(scalarScratch);
            candidate?.Dispose();
            writer?.AbortAndDispose();
            stage?.Dispose();
        }
        // candidate.Dispose() and writer.AbortAndDispose() release pooled staging/attribute arenas
        // without flushing partial bytes or closing the borrowed destination Stream.

        ValueTask StartElementAsync(string name, string ns)
        {
            if (candidate is not null) return candidate.StartElementAsync(name, token);
            BeginStage();
            writer!.WriteStartElement(null, name, ns);
            return DrainStageAsync();
        }

        async ValueTask TextAsync(string text)
        {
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
                if (candidate is not null)
                    await candidate.TextAsync(text, index, count, token).ConfigureAwait(false);
                else
                    await WriteRangeAsync(text, index, count).ConfigureAwait(false);
                index += count;
            } while (index < text.Length);
            // An empty staged range still seals the start tag, which is what [XmlText] "" members need:
            // stock commits an explicit close for written empty text. Element members with empty content
            // skip this call entirely (#392) so their tags self-close, unlike a null member's xsi:nil short close.
        }

        async ValueTask LayoutAsync(int depth)
        {
            if (candidate is null)
            {
                token.ThrowIfCancellationRequested();
                var layout = GetLayout(writer!.XmlSpace, depth, options);
                if (layout is not null)
                {
                    BeginStage();
                    writer.WriteLayoutWhitespace(layout);
                    await DrainStageAsync().ConfigureAwait(false);
                }
            }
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

        ValueTask EndElementAsync()
        {
            if (candidate is not null) return candidate.EndElementAsync(token);
            BeginStage();
            writer!.WriteEndElement();
            return DrainStageAsync();
        }

        async ValueTask AttributeAsync(string? prefix, string name, string ns, string text)
        {
            if (candidate is null)
            {
                token.ThrowIfCancellationRequested();
                text = NormalizeAttributeText(name, ns, text);
                if (text.Length > CoreUtf8XmlWriter.AsyncPendingTagBudget)
                    throw new InvalidOperationException("Attribute staging quota exceeded.");
                Utf8XmlWriter.ValidateCharacters(text);
                BeginStage();
                writer!.WriteStartAttribute(prefix, name, ns);
                await DrainStageAsync().ConfigureAwait(false);
                // An attribute is retained until WriteEndAttribute. Pass an ordinary
                // value once so the writer can keep the original string. Preserve
                // declaration chunking for URI work accounting and reference identity.
                bool declaration = prefix is "xmlns" || name is "xmlns" || string.Equals(ns, Xmlns, StringComparison.Ordinal);
                int index = 0;
                do
                {
                    int count = declaration ? Math.Min(512, text.Length - index) : text.Length;
                    if (count != 0 && char.IsHighSurrogate(text[index + count - 1])) count--;
                    await WriteRangeAsync(text, index, count).ConfigureAwait(false);
                    index += count;
                } while (index < text.Length);
                BeginStage();
                writer.WriteEndAttribute();
                await DrainStageAsync().ConfigureAwait(false);
            }
            else if (ns.Length == 0)
                await candidate.AttributeAsync(name, text, token).ConfigureAwait(false);
            else
            {
                // Only the binder's xsi:nil is namespaced here. Preserve existing wire order.
                await candidate.AttributeAsync("xsi:nil", "true", token).ConfigureAwait(false);
                await candidate.AttributeAsync("xmlns:xsi", Xsi, token).ConfigureAwait(false);
            }
        }

        ValueTask WriteRangeAsync(string text, int index, int count)
        {
            BeginStage();
            if (count == text.Length) writer!.WriteString(text);
            else writer!.WriteStringSegment(text, index, count);
            return DrainStageAsync();
        }

        void BeginStage()
        {
            token.ThrowIfCancellationRequested();
            stage!.Reset();
        }

        async ValueTask DrainStageAsync()
        {
            token.ThrowIfCancellationRequested();
            for (int offset = 0; offset < stage!.Count;)
            {
                int count = Math.Min(4096, stage.Count - offset);
                token.ThrowIfCancellationRequested();
                await destination.WriteAsync(stage.WrittenMemory.Slice(offset, count), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                offset += count;
            }
        }
    }
}
