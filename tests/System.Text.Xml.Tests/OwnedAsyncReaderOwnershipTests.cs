using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using System.Xml.Schema;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class OwnedAsyncReaderOwnershipTests
{
    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public async Task Collectors_await_physical_content_and_finishing_EOF(bool bytes, Xml10Edition edition)
    {
        foreach (bool element in new[] { false, true })
        foreach (string kind in new[] { "string", "object", "typed" })
        {
            const string xml = "<value>1<!--ordinary--><![CDATA[2]]><?note ready?>3</value>";
            using var resources = new SettledResources();
            var gates = new P3RefillGates();
            var stream = resources.Own(new P3AwaitedStream(xml, gates));
            var text = resources.Own(new P3AwaitedTextReader(xml, gates));
            var reader = resources.Own(Open(bytes, edition, stream, text));
            await resources.Drive(gates, Run());
            Assert.True(gates.Eof);
            Assert.True(reader.EOF);
            Assert.Equal(ReadState.EndOfFile, reader.ReadState);
            Assert.Equal(0, gates.Active);
            reader.Close();
            Assert.False(stream.Closed);
            Assert.False(text.Closed);

            async Task Run()
            {
                Assert.True(await reader.ReadAsync());
                if (!element) Assert.True(await reader.ReadAsync());
                int before = gates.Reads;
                await Collect();
                Assert.True(gates.Reads > before);
                if (!element)
                {
                    Assert.Equal(XmlNodeType.EndElement, reader.NodeType);
                    Assert.Equal("value", reader.Name);
                    Assert.False(await reader.ReadAsync());
                }
            }
            async Task Collect()
            {
                object result = (kind, element) switch
                {
                    ("string", false) => await reader.ReadContentAsStringAsync(),
                    ("string", true) => await reader.ReadElementContentAsStringAsync(),
                    ("object", false) => await reader.ReadContentAsObjectAsync(),
                    ("object", true) => await reader.ReadElementContentAsObjectAsync(),
                    (_, false) => await reader.ReadContentAsAsync(typeof(int), null),
                    _ => await reader.ReadElementContentAsAsync(typeof(int), null!)
                };
                if (kind == "typed") Assert.Equal(123, Assert.IsType<int>(result));
                else Assert.Equal("123", Assert.IsType<string>(result));
            }
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public async Task Ordinary_overlap_retains_first_rejection_until_borrowed_refill_settles(bool bytes, Xml10Edition edition)
    {
        const string xml = "<value>ordinary</value>";
        using var resources = new SettledResources();
        var gates = new P3RefillGates();
        var stream = resources.Own(new P3AwaitedStream(xml, gates));
        var text = resources.Own(new P3AwaitedTextReader(xml, gates));
        var reader = resources.Own(Open(bytes, edition, stream, text));
        Task<XmlNodeType> pending = resources.Track(reader.MoveToContentAsync());
        TaskCompletionSource? release = null;
        InvalidOperationException? first = null;
        Exception? settled = null;
        try
        {
            release = await gates.Next();
            Assert.False(pending.IsCompleted);
            Assert.Equal(1, gates.Active);
            first = Assert.Throws<InvalidOperationException>(() => reader.Read());
            Assert.Equal("Nested reads are not supported while a candidate reader operation is pending.", first.Message);
            Assert.Same(first, Xunit.Record.Exception(() => reader.MoveToElement()));
            Assert.False(pending.IsCompleted);
            Assert.Equal(1, gates.Active);
            Assert.False(stream.Closed);
            Assert.False(text.Closed);
        }
        finally
        {
            release?.TrySetResult();
            settled = await Xunit.Record.ExceptionAsync(() => resources.Drive(gates, pending));
        }
        Assert.Same(first, settled);
        Assert.True(pending.IsCompleted);
        Assert.Equal(0, gates.Active);
        Assert.Same(first, await Xunit.Record.ExceptionAsync(() => resources.Track(reader.ReadElementContentAsStringAsync()).WaitAsync(P3RefillGates.Limit)));
        reader.Close();
        Assert.False(stream.Closed);
        Assert.False(text.Closed);
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public async Task Event_navigation_is_awaited_but_composite_methods_refuse_without_consuming(bool bytes, Xml10Edition edition)
    {
        const string xml = " <!--before--><r><skip><child/></skip><after>plain</after></r>";
        using var resources = new SettledResources();
        var gates = new P3RefillGates();
        var stream = resources.Own(new P3AwaitedStream(xml, gates));
        var text = resources.Own(new P3AwaitedTextReader(xml, gates));
        var reader = resources.Own(Open(bytes, edition, stream, text, events: true));
        await resources.Drive(gates, Navigate());
        Assert.True(gates.Eof);
        Assert.True(reader.EOF);
        Assert.Equal(0, gates.Active);
        reader.Close();
        Assert.False(stream.Closed);
        Assert.False(text.Closed);

        async Task Navigate()
        {
            Assert.Equal(XmlNodeType.Element, await reader.MoveToContentAsync());
            Assert.Equal("r", reader.Name);
            int before = gates.Reads;
            await Assert.ThrowsAsync<NotSupportedException>(() => reader.ReadElementContentAsStringAsync());
            await Assert.ThrowsAsync<NotSupportedException>(() => reader.ReadElementContentAsObjectAsync());
            await Assert.ThrowsAsync<NotSupportedException>(() => reader.ReadElementContentAsAsync(typeof(int), null!));
            await Assert.ThrowsAsync<NotSupportedException>(() => reader.ReadContentAsStringAsync());
            await Assert.ThrowsAsync<NotSupportedException>(() => reader.ReadContentAsObjectAsync());
            await Assert.ThrowsAsync<NotSupportedException>(() => reader.ReadContentAsAsync(typeof(int), null));
            Assert.Equal(before, gates.Reads);
            Assert.Equal((XmlNodeType.Element, "r", 0), (reader.NodeType, reader.Name, reader.Depth));
            Assert.True(await reader.ReadAsync());
            Assert.Equal("skip", reader.Name);
            await reader.SkipAsync();
            Assert.Equal((XmlNodeType.Element, "after", 1), (reader.NodeType, reader.Name, reader.Depth));
            Assert.True(await reader.ReadAsync());
            Assert.Equal("plain", reader.Value);
            Assert.Equal(XmlNodeType.Text, await reader.MoveToContentAsync());
            Assert.True(await reader.ReadAsync());
            Assert.Equal("after", reader.Name);
            Assert.True(await reader.ReadAsync());
            Assert.Equal("r", reader.Name);
            Assert.False(await reader.ReadAsync());
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public async Task QName_scalar_and_XML_S_list_resolve_in_end_scope_before_finishing(bool bytes, Xml10Edition edition)
    {
        foreach (bool list in new[] { false, true })
        foreach (bool suppliedContext in new[] { false, true })
        {
            string xml = "<r xmlns:p='urn:parent'><value xmlns='urn:values' xmlns:p='urn:child'> \t" +
                (list ? "p:first\r\nplain\tp:last" : "p:first") + " \n</value><after/></r>";
            using var resources = new SettledResources();
            var gates = new P3RefillGates();
            var stream = resources.Own(new P3AwaitedStream(xml, gates));
            var text = resources.Own(new P3AwaitedTextReader(xml, gates));
            var reader = resources.Own(Open(bytes, edition, stream, text));
            var context = new Context(prefix =>
            {
                Assert.Equal((XmlNodeType.EndElement, "value", 1), (reader.NodeType, reader.LocalName, reader.Depth));
                Assert.Equal(ReadState.Interactive, reader.ReadState);
                Assert.False(reader.EOF);
                Assert.Equal("urn:child", reader.LookupNamespace("p"));
                Assert.True(((IXmlLineInfo)reader).HasLineInfo());
                return prefix == "p" ? "urn:explicit" : "urn:context";
            });
            await resources.Drive(gates, Convert());
            Assert.Equal(suppliedContext ? (list ? new[] { "p", "", "p" } : new[] { "p" }) : Array.Empty<string>(), context.Calls);
            Assert.Equal((XmlNodeType.Element, "after", "urn:parent"), (reader.NodeType, reader.Name, reader.LookupNamespace("p")));
            reader.Close();
            Assert.False(stream.Closed);
            Assert.False(text.Closed);

            async Task Convert()
            {
                Assert.True(await reader.ReadAsync());
                Assert.True(await reader.ReadAsync());
                var resolver = suppliedContext ? context : (IXmlNamespaceResolver)reader;
                object result = await reader.ReadElementContentAsAsync(list ? typeof(XmlQualifiedName[]) : typeof(XmlQualifiedName), resolver);
                string prefixed = suppliedContext ? "urn:explicit" : "urn:child";
                if (list) Assert.Equal(new[] { new XmlQualifiedName("first", prefixed), new XmlQualifiedName("plain", suppliedContext ? "urn:context" : "urn:values"), new XmlQualifiedName("last", prefixed) }, Assert.IsType<XmlQualifiedName[]>(result));
                else Assert.Equal(new XmlQualifiedName("first", prefixed), Assert.IsType<XmlQualifiedName>(result));
            }
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public async Task QName_text_uses_selected_edition_before_lookup_and_finishes_through_EOF(bool bytes, Xml10Edition edition)
    {
        foreach (bool list in new[] { false, true })
        {
            // U+037F is ordinary character data in both editions, but a name only in Fifth.
            const string xml = "<value> \t\u037F\r\n</value>";
            using var resources = new SettledResources();
            var gates = new P3RefillGates();
            var stream = resources.Own(new P3AwaitedStream(xml, gates));
            var text = resources.Own(new P3AwaitedTextReader(xml, gates));
            var reader = resources.Own(Open(bytes, edition, stream, text));
            int atLookup = -1;
            var context = new Context(_ =>
            {
                Assert.Equal((XmlNodeType.EndElement, "value"), (reader.NodeType, reader.Name));
                atLookup = gates.Reads;
                return "urn:context";
            });
            await resources.Drive(gates, Convert());
            if (edition == Xml10Edition.Fifth)
            {
                Assert.Equal(new[] { "" }, context.Calls);
                Assert.True(gates.Reads > atLookup);
                Assert.True(gates.Eof);
                Assert.True(reader.EOF);
            }
            else
            {
                Assert.Empty(context.Calls);
                Assert.Equal((XmlNodeType.EndElement, "value", ReadState.Interactive), (reader.NodeType, reader.Name, reader.ReadState));
            }

            async Task Convert()
            {
                Assert.True(await reader.ReadAsync());
                Task<object> conversion = reader.ReadElementContentAsAsync(list ? typeof(XmlQualifiedName[]) : typeof(XmlQualifiedName), context);
                if (edition == Xml10Edition.Fourth)
                {
                    var error = await Assert.ThrowsAsync<XmlProcessingException>(() => conversion);
                    Assert.IsType<FormatException>(error.InnerException);
                    Assert.Equal("The content is not a valid XML qualified name.", error.InnerException!.Message);
                }
                else if (list) Assert.Equal(new[] { new XmlQualifiedName("\u037F", "urn:context") }, Assert.IsType<XmlQualifiedName[]>(await conversion));
                else Assert.Equal(new XmlQualifiedName("\u037F", "urn:context"), Assert.IsType<XmlQualifiedName>(await conversion));
            }
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public async Task Non_XML_S_is_not_a_QName_list_separator(bool bytes, Xml10Edition edition)
    {
        const string xml = "<value>p:first plain\u00a0name p:last</value>";
        using var resources = new SettledResources();
        var gates = new P3RefillGates();
        var stream = resources.Own(new P3AwaitedStream(xml, gates));
        var text = resources.Own(new P3AwaitedTextReader(xml, gates));
        var reader = resources.Own(Open(bytes, edition, stream, text));
        var context = new Context(_ => "urn:explicit");
        await resources.Drive(gates, Convert());
        Assert.Equal(new[] { "p" }, context.Calls);
        Assert.Equal((XmlNodeType.EndElement, "value", ReadState.Interactive), (reader.NodeType, reader.Name, reader.ReadState));

        async Task Convert()
        {
            Assert.True(await reader.ReadAsync());
            var error = await Assert.ThrowsAsync<XmlProcessingException>(() => reader.ReadElementContentAsAsync(typeof(XmlQualifiedName[]), context));
            Assert.IsType<FormatException>(error.InnerException);
        }
    }

    [Theory]
    [InlineData(false, Xml10Edition.Fourth)] [InlineData(true, Xml10Edition.Fourth)]
    [InlineData(false, Xml10Edition.Fifth)] [InlineData(true, Xml10Edition.Fifth)]
    public async Task Ordinary_resolver_callback_failure_keeps_identity_or_first_navigation_cause(bool bytes, Xml10Edition edition)
    {
        foreach (bool navigate in new[] { false, true })
        {
            const string xml = "<r xmlns:p='urn:parent'><value xmlns:p='urn:child'>p:first p:last</value><after/></r>";
            using var resources = new SettledResources();
            var gates = new P3RefillGates();
            var stream = resources.Own(new P3AwaitedStream(xml, gates));
            var text = resources.Own(new P3AwaitedTextReader(xml, gates));
            var reader = resources.Own(Open(bytes, edition, stream, text));
            var primary = new IOException("ordinary resolver callback failure");
            XmlProcessingException? first = null;
            var context = new Context(_ =>
            {
                Assert.Equal((XmlNodeType.EndElement, "value", "urn:child"), (reader.NodeType, reader.Name, reader.LookupNamespace("p")));
                if (navigate) first = Assert.Throws<XmlProcessingException>(() => reader.Read());
                throw primary;
            });
            await resources.Drive(gates, Convert());
            Assert.Equal(new[] { "p" }, context.Calls);
            if (navigate)
            {
                var cause = Assert.IsType<ParserFailure>(first!.InnerException);
                Assert.Equal(ParserErrorCode.ReentrantOperation, cause.Code);
                Assert.Equal("Reentrant QName namespace-resolver operation.", cause.RawMessage);
                Assert.Equal(ReadState.Error, reader.ReadState);
                Assert.Same(first, await Xunit.Record.ExceptionAsync(() => resources.Track(reader.ReadContentAsAsync(typeof(XmlQualifiedName), null)).WaitAsync(P3RefillGates.Limit)));
            }
            else Assert.Equal(("after", "urn:parent", ReadState.Interactive), (reader.Name, reader.LookupNamespace("p"), reader.ReadState));

            async Task Convert()
            {
                Assert.True(await reader.ReadAsync());
                Assert.True(await reader.ReadAsync());
                var error = await Xunit.Record.ExceptionAsync(() => reader.ReadElementContentAsAsync(typeof(XmlQualifiedName[]), context));
                Assert.Same(navigate ? (Exception?)first : primary, error);
                if (!navigate) Assert.True(await reader.ReadAsync());
            }
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Native_and_explicit_framework_targets_keep_previous_conversion_route(bool native)
    {
        foreach (bool raw in native ? new[] { false } : new[] { false, true })
        {
            const string xml = "<value a='ordinary'/>";
            using var resources = new SettledResources();
            var input = resources.Own(new StringReader(xml));
            var reader = resources.Own(raw
                ? new XmlSerializerOptions().CreateCandidateReader(input)
                : new XmlSerializerOptions { UseNativeReader = native }.CreateReader(input));
            Assert.True(reader.Read());
            Assert.True(reader.MoveToAttribute("a"));
            if (native || raw)
            {
                var error = await Assert.ThrowsAsync<XmlException>(() => resources.Track(reader.ReadContentAsAsync(typeof(int), null)).WaitAsync(P3RefillGates.Limit));
                Assert.IsType<FormatException>(error.InnerException);
            }
            else
            {
                var value = Assert.IsType<XmlAtomicValue>(await resources.Track(reader.ReadContentAsAsync(typeof(XmlAtomicValue), null)).WaitAsync(P3RefillGates.Limit));
                Assert.Equal("ordinary", value.Value);
                Assert.Equal(typeof(string), value.ValueType);
            }
            Assert.Equal((XmlNodeType.Attribute, "a", "ordinary", ReadState.Interactive), (reader.NodeType, reader.Name, reader.Value, reader.ReadState));
        }
    }

    private static DepthLimitedXmlReader Open(bool bytes, Xml10Edition edition, Stream stream, TextReader text, bool events = false)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        // Actual serializer no-sync byte factory; public CreateReader(Stream) would prime synchronously.
        if (bytes) return options.CreatePublicByteReader(stream, eventObservation: events);
        // Same typed normalized decoded seam as the public text factory, with no synchronous prime.
        options.MakeReadOnly();
        var candidate = new CandidateXmlReader(text, allowDtd: options.AllowDtd,
            documentLimit: options.MaxCharactersInDocument, entityLimit: options.MaxCharactersFromEntities,
            elementDepthLimit: options.MaxDepth, bufferSize: 1, eventObservation: events,
            fourthEdition: edition == Xml10Edition.Fourth);
        return new DepthLimitedXmlReader(candidate, options, normalizeParserFailures: true);
    }

    // Track the actual operation, never a timeout proxy. Drive owns gate release and its
    // bounded final wait; an unsettled operation must keep every borrowed resource alive.
    private sealed class SettledResources : IDisposable
    {
        private readonly List<IDisposable> resources = new();
        private Task operation = Task.CompletedTask;

        internal T Own<T>(T resource) where T : IDisposable
        {
            resources.Add(resource);
            return resource;
        }

        internal Task<T> Track<T>(Task<T> pending)
        {
            operation = pending;
            return pending;
        }

        internal Task Drive(P3RefillGates gates, Task pending)
        {
            operation = pending;
            return gates.Drive(pending);
        }

        public void Dispose()
        {
            if (!operation.IsCompleted)
                throw new TimeoutException("Reader operation did not settle within the bounded cleanup wait; reader and borrowed inputs deliberately remain undisposed.");
            for (int i = resources.Count - 1; i >= 0; i--) resources[i].Dispose();
        }
    }

    private sealed class Context(Func<string, string?> lookup) : IXmlNamespaceResolver
    {
        internal List<string> Calls { get; } = new();
        public string? LookupNamespace(string prefix) { Calls.Add(prefix); return lookup(prefix); }
        public string? LookupPrefix(string namespaceName) => throw new NotSupportedException();
        public IDictionary<string, string> GetNamespacesInScope(XmlNamespaceScope scope) => throw new NotSupportedException();
    }
}
