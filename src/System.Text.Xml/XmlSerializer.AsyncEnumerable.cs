#pragma warning disable CA1068, CA1859, MA0006 // Preserves exact method signatures and body tokens pinned by tests/System.Text.Xml.WarningConsumers/route-policy.json (route-43).
using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    /// <summary>Pulls built-in scalar items from one List document using asynchronous input.</summary>
    /// <remarks>Single-use and cold. Input remains open at its potentially read-ahead offset. Completion validates EOF; early disposal does not drain or validate the tail. Character quotas do not bound source bytes or total memory.</remarks>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public static IAsyncEnumerable<T?> DeserializeAsyncEnumerable<T>(Stream xml, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default) =>
        DeserializeAsyncEnumerableCore<T>(xml, options, cancellationToken, useCandidate: false);

    // Explicit private-backend qualification only; enumeration stays cold and single-use.
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static IAsyncEnumerable<T?> DeserializeCandidateAsyncEnumerable<T>(Stream xml, XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default) =>
        DeserializeAsyncEnumerableCore<T>(xml, options, cancellationToken, useCandidate: true);

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static IAsyncEnumerable<T?> DeserializeAsyncEnumerableCore<T>(Stream xml, XmlSerializerOptions? options,
        CancellationToken cancellationToken, bool useCandidate)
    {
        ArgumentNullException.ThrowIfNull(xml);
        cancellationToken.ThrowIfCancellationRequested();
        options = Prepare(options);
        var type = ValidateRootType(typeof(T));
        if (!Scalar.IsSupported(type) || options.FindConverter(type) is not null ||
            options.FindConverter(typeof(List<T>)) is not null)
            throw new NotSupportedException("Asynchronous enumeration supports only built-in scalar items without custom converters.");
        if (options.AllowDtd || options.MaxCharactersInDocument <= 0 || options.MaxCharactersFromEntities <= 0)
            throw new NotSupportedException("Asynchronous reading requires prohibited DTDs and finite character quotas.");
        XmlTypeInfo? info = null;
        var root = RootName(typeof(List<T>), options, ref info);
        return new ScalarAsyncEnumerable<T>(xml, options, type, root, cancellationToken, useCandidate);
    }

    private sealed class ScalarAsyncEnumerable<T>(Stream input, XmlSerializerOptions options, Type type,
        XmlExpandedName root, CancellationToken methodToken, bool useCandidate) : IAsyncEnumerable<T?>
    {
        private int acquired;

        public IAsyncEnumerator<T?> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            if (Interlocked.CompareExchange(ref acquired, 1, 0) != 0)
                throw new InvalidOperationException("The XML enumerable is single-use.");
            return new ScalarAsyncEnumerator<T>(input, options, type, root, methodToken, cancellationToken, useCandidate);
        }
    }

    private sealed class ScalarAsyncEnumerator<T> : IAsyncEnumerator<T?>
    {
        private readonly Stream input;
        private readonly XmlSerializerOptions options;
        private readonly Type type;
        private readonly XmlExpandedName root;
        private readonly CancellationToken token;
        private readonly CancellationTokenSource? linked;
        private readonly bool useCandidate;
        private int busy;
        private bool terminal;
        private bool started;
        private bool containerClosed;
        private CoreXmlReader? reader;
        public T? Current { get; private set; }

        public ScalarAsyncEnumerator(Stream input, XmlSerializerOptions options, Type type,
            XmlExpandedName root, CancellationToken methodToken, CancellationToken cancellationToken, bool useCandidate)
        {
            this.input = input;
            this.options = options;
            this.type = type;
            this.root = root;
            this.useCandidate = useCandidate;
            if (methodToken.CanBeCanceled && cancellationToken.CanBeCanceled && methodToken != cancellationToken)
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(methodToken, cancellationToken);
                token = linked.Token;
            }
            else token = methodToken.CanBeCanceled ? methodToken : cancellationToken;
        }

        public ValueTask<bool> MoveNextAsync()
        {
            Enter();
            return MoveCore();
        }

        private void Enter()
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
                throw new InvalidOperationException("Overlapping XML enumeration operations are prohibited.");
        }

        private async ValueTask<bool> MoveCore()
        {
            try
            {
                if (terminal) return false;
                token.ThrowIfCancellationRequested();
                if (!started)
                {
                    started = true;
                    // Use the actual frozen options retained by this cold enumeration.
                    // Both owned factories are lazy: no synchronous transport read or initial prime.
                    reader = useCandidate ? options.CreateCandidateReader(input) : options.CreatePublicByteReader(input);
                    await Content().ConfigureAwait(false);
                    if (reader.NodeType != CoreXmlNodeType.Element || reader.LocalName != root.Name || reader.NamespaceURI != root.Namespace)
                        throw Error(reader, $"Expected root '{{{root.Namespace}}}{root.Name}'.");
                    ValidateAttributes(reader, options, allowKey: false, allowNil: true);
                    string? nil = reader.GetAttribute("nil", Xsi);
                    if (nil is not null && Scalar.ParseBoolean(nil)) throw Error(reader, "A collection container cannot be nil.");
                    containerClosed = reader.IsEmptyElement;
                }

                if (!containerClosed)
                {
                    await Content().ConfigureAwait(false);
                    while (reader!.NodeType == CoreXmlNodeType.Element && reader.LocalName != "Item")
                    {
                        Unknown(reader, options);
                        if (!reader.IsEmptyElement)
                        {
                            int depth = reader.Depth;
                            while (await ReadAsyncNode(reader, token).ConfigureAwait(false) && reader.Depth > depth) { }
                            if (reader.NodeType != CoreXmlNodeType.EndElement) break;
                        }
                        await Content().ConfigureAwait(false);
                    }
                    if (reader.NodeType != CoreXmlNodeType.EndElement)
                    {
                        if (reader.NodeType != CoreXmlNodeType.Element || reader.LocalName != "Item" || reader.NamespaceURI.Length != 0)
                            throw Error(reader, "Expected collection item '{}Item'.");
                        var value = await ReadAsyncScalar(reader, type, options, token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        Current = value.IsNil ? default : (T?)Scalar.Parse(value.Text, type);
                        return true;
                    }
                    containerClosed = true;
                }
                while (await ReadAsyncNode(reader!, token).ConfigureAwait(false))
                    if (reader!.NodeType is not (CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.Whitespace))
                        throw Error(reader, "Content after the root element.");
                token.ThrowIfCancellationRequested();
                Cleanup();
                return false;
            }
            catch
            {
                Cleanup();
                throw;
            }
            finally { Volatile.Write(ref busy, 0); }
        }

        // Always advances once, then skips only nodes that MoveToContent ignores.
        private async ValueTask Content()
        {
            while (await ReadAsyncNode(reader!, token).ConfigureAwait(false) &&
                reader!.NodeType is CoreXmlNodeType.XmlDeclaration or CoreXmlNodeType.Comment or
                    CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace) { }
        }

        public ValueTask DisposeAsync()
        {
            Enter();
            try { Cleanup(); }
            finally { Volatile.Write(ref busy, 0); }
            return default;
        }

        private void Cleanup()
        {
            if (terminal) return;
            terminal = true;
            Current = default;
            try { reader?.Dispose(); }
            finally { linked?.Dispose(); }
        }
    }
}
