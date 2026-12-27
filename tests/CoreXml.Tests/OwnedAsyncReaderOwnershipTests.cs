using CoreXml;
using CoreXml.Internal.Reader;
using System.Xml;
using System.Xml.Schema;
using XmlTools.Shared.HistoricalNativeReader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class OwnedAsyncReaderOwnershipTests
{
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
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
            gates.Eof.ShouldBeTrue();
            reader.EOF.ShouldBeTrue();
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            gates.Active.ShouldBe(0);
            reader.Close();
            stream.Closed.ShouldBeFalse();
            text.Closed.ShouldBeFalse();

            async Task Run()
            {
                (await reader.ReadAsync()).ShouldBeTrue();
                if (!element) (await reader.ReadAsync()).ShouldBeTrue();
                int before = gates.Reads;
                await Collect();
                (gates.Reads > before).ShouldBeTrue();
                if (!element)
                {
                    reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
                    reader.Name.ShouldBe("value");
                    (await reader.ReadAsync()).ShouldBeFalse();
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
                if (string.Equals(kind, "typed", StringComparison.Ordinal)) result.ShouldBeOfType<int>().ShouldBe(123);
                else result.ShouldBeOfType<string>().ShouldBe("123");
            }
        }
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public async Task Ordinary_overlap_retains_first_rejection_until_borrowed_refill_settles(bool bytes, Xml10Edition edition)
    {
        const string xml = "<value>ordinary</value>";
        using var resources = new SettledResources();
        var gates = new P3RefillGates();
        var stream = resources.Own(new P3AwaitedStream(xml, gates));
        var text = resources.Own(new P3AwaitedTextReader(xml, gates));
        var reader = resources.Own(Open(bytes, edition, stream, text));
        Task<CoreXmlNodeType> pending = resources.Track(reader.MoveToContentAsync());
        TaskCompletionSource? release = null;
        InvalidOperationException? first = null;
        Exception? settled = null;
        try
        {
            release = await gates.Next();
            pending.IsCompleted.ShouldBeFalse();
            gates.Active.ShouldBe(1);
            first = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.Read());
            first.Message.ShouldBe("Nested reads are not supported while a candidate reader operation is pending.");
            TestRecord.Exception(() => reader.MoveToElement()).ShouldBeSameAs(first);
            pending.IsCompleted.ShouldBeFalse();
            gates.Active.ShouldBe(1);
            stream.Closed.ShouldBeFalse();
            text.Closed.ShouldBeFalse();
        }
        finally
        {
            release?.TrySetResult();
            settled = await TestRecord.ExceptionAsync(() => resources.Drive(gates, pending));
        }
        settled.ShouldBeSameAs(first);
        pending.IsCompleted.ShouldBeTrue();
        gates.Active.ShouldBe(0);
        (await TestRecord.ExceptionAsync(() => resources.Track(reader.ReadElementContentAsStringAsync()).WaitAsync(P3RefillGates.Limit))).ShouldBeSameAs(first);
        reader.Close();
        stream.Closed.ShouldBeFalse();
        text.Closed.ShouldBeFalse();
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
    public async Task Event_navigation_is_awaited_but_composite_methods_refuse_without_consuming(bool bytes, Xml10Edition edition)
    {
        const string xml = " <!--before--><r><skip><child/></skip><after>plain</after></r>";
        using var resources = new SettledResources();
        var gates = new P3RefillGates();
        var stream = resources.Own(new P3AwaitedStream(xml, gates));
        var text = resources.Own(new P3AwaitedTextReader(xml, gates));
        var reader = resources.Own(Open(bytes, edition, stream, text, events: true));
        await resources.Drive(gates, Navigate());
        gates.Eof.ShouldBeTrue();
        reader.EOF.ShouldBeTrue();
        gates.Active.ShouldBe(0);
        reader.Close();
        stream.Closed.ShouldBeFalse();
        text.Closed.ShouldBeFalse();

        async Task Navigate()
        {
            (await reader.MoveToContentAsync()).ShouldBe(CoreXmlNodeType.Element);
            reader.Name.ShouldBe("r");
            int before = gates.Reads;
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => reader.ReadElementContentAsStringAsync());
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => reader.ReadElementContentAsObjectAsync());
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => reader.ReadElementContentAsAsync(typeof(int), null!));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => reader.ReadContentAsStringAsync());
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => reader.ReadContentAsObjectAsync());
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => reader.ReadContentAsAsync(typeof(int), null));
            gates.Reads.ShouldBe(before);
            ((reader.NodeType, reader.Name, reader.Depth)).ShouldBe((CoreXmlNodeType.Element, "r", 0));
            (await reader.ReadAsync()).ShouldBeTrue();
            reader.Name.ShouldBe("skip");
            await reader.SkipAsync();
            ((reader.NodeType, reader.Name, reader.Depth)).ShouldBe((CoreXmlNodeType.Element, "after", 1));
            (await reader.ReadAsync()).ShouldBeTrue();
            reader.Value.ShouldBe("plain");
            (await reader.MoveToContentAsync()).ShouldBe(CoreXmlNodeType.Text);
            (await reader.ReadAsync()).ShouldBeTrue();
            reader.Name.ShouldBe("after");
            (await reader.ReadAsync()).ShouldBeTrue();
            reader.Name.ShouldBe("r");
            (await reader.ReadAsync()).ShouldBeFalse();
        }
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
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
                ((reader.NodeType, reader.LocalName, reader.Depth)).ShouldBe((CoreXmlNodeType.EndElement, "value", 1));
                reader.ReadState.ShouldBe(CoreXmlReadState.Interactive);
                reader.EOF.ShouldBeFalse();
                reader.LookupNamespace("p").ShouldBe("urn:child");
                reader.HasLineInfo().ShouldBeTrue();
                return string.Equals(prefix, "p", StringComparison.Ordinal) ? "urn:explicit" : "urn:context";
            });
            await resources.Drive(gates, Convert());
            NUnit.Framework.Assert.That(context.Calls, Is.EqualTo(suppliedContext ? (list ? new[] { "p", "", "p" } : new[] { "p" }) : Array.Empty<string>()).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            ((reader.NodeType, reader.Name, reader.LookupNamespace("p"))).ShouldBe((CoreXmlNodeType.Element, "after", "urn:parent"));
            reader.Close();
            stream.Closed.ShouldBeFalse();
            text.Closed.ShouldBeFalse();

            async Task Convert()
            {
                (await reader.ReadAsync()).ShouldBeTrue();
                (await reader.ReadAsync()).ShouldBeTrue();
                var resolver = suppliedContext ? context : (ICoreXmlNamespaceResolver)reader;
                object result = await reader.ReadElementContentAsAsync(list ? typeof(XmlExpandedName[]) : typeof(XmlExpandedName), resolver);
                string prefixed = suppliedContext ? "urn:explicit" : "urn:child";
                if (list) result.ShouldBeOfType<XmlExpandedName[]>().Select(name => (name.Name, name.Namespace)).ShouldBe(new[] { ("first", prefixed), ("plain", suppliedContext ? "urn:context" : "urn:values"), ("last", prefixed) });
                else
                {
                    var name = result.ShouldBeOfType<XmlExpandedName>();
                    ((name.Name, name.Namespace)).ShouldBe(("first", prefixed));
                }
            }
        }
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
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
                ((reader.NodeType, reader.Name)).ShouldBe((CoreXmlNodeType.EndElement, "value"));
                atLookup = gates.Reads;
                return "urn:context";
            });
            await resources.Drive(gates, Convert());
            if (edition == Xml10Edition.Fifth)
            {
                NUnit.Framework.Assert.That(context.Calls, Is.EqualTo(new[] { "" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                (gates.Reads > atLookup).ShouldBeTrue();
                gates.Eof.ShouldBeTrue();
                reader.EOF.ShouldBeTrue();
            }
            else
            {
                context.Calls.ShouldBeEmpty();
                ((reader.NodeType, reader.Name, reader.ReadState)).ShouldBe((CoreXmlNodeType.EndElement, "value", CoreXmlReadState.Interactive));
            }

            async Task Convert()
            {
                (await reader.ReadAsync()).ShouldBeTrue();
                Task<object> conversion = reader.ReadElementContentAsAsync(list ? typeof(XmlExpandedName[]) : typeof(XmlExpandedName), context);
                if (edition == Xml10Edition.Fourth)
                {
                    var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => conversion);
                    error.InnerException.ShouldBeOfType<FormatException>();
                    error.InnerException!.Message.ShouldBe("The content is not a valid XML qualified name.");
                }
                else if (list) (await conversion).ShouldBeOfType<XmlExpandedName[]>().Select(name => (name.Name, name.Namespace)).ShouldBe(new[] { ("\u037F", "urn:context") });
                else
                {
                    var name = (await conversion).ShouldBeOfType<XmlExpandedName>();
                    ((name.Name, name.Namespace)).ShouldBe(("\u037F", "urn:context"));
                }
            }
        }
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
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
        NUnit.Framework.Assert.That(context.Calls, Is.EqualTo(new[] { "p" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        ((reader.NodeType, reader.Name, reader.ReadState)).ShouldBe((CoreXmlNodeType.EndElement, "value", CoreXmlReadState.Interactive));

        async Task Convert()
        {
            (await reader.ReadAsync()).ShouldBeTrue();
            var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => reader.ReadElementContentAsAsync(typeof(XmlExpandedName[]), context));
            error.InnerException.ShouldBeOfType<FormatException>();
        }
    }
    [TestCase(false,Xml10Edition.Fourth)] [TestCase(true,Xml10Edition.Fourth)]
    [TestCase(false,Xml10Edition.Fifth)] [TestCase(true,Xml10Edition.Fifth)]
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
                ((reader.NodeType, reader.Name, reader.LookupNamespace("p"))).ShouldBe((CoreXmlNodeType.EndElement, "value", "urn:child"));
                if (navigate) first = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => reader.Read());
                throw primary;
            });
            await resources.Drive(gates, Convert());
            NUnit.Framework.Assert.That(context.Calls, Is.EqualTo(new[] { "p" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            if (navigate)
            {
                var cause = first!.InnerException.ShouldBeOfType<ParserFailure>();
                cause.Code.ShouldBe(ParserErrorCode.ReentrantOperation);
                cause.RawMessage.ShouldBe("Reentrant QName namespace-resolver operation.");
                reader.ReadState.ShouldBe(CoreXmlReadState.Error);
                (await TestRecord.ExceptionAsync(() => resources.Track(reader.ReadContentAsAsync(typeof(XmlExpandedName), null)).WaitAsync(P3RefillGates.Limit))).ShouldBeSameAs(first);
            }
            else ((reader.Name, reader.LookupNamespace("p"), reader.ReadState)).ShouldBe(("after", "urn:parent", CoreXmlReadState.Interactive));

            async Task Convert()
            {
                (await reader.ReadAsync()).ShouldBeTrue();
                (await reader.ReadAsync()).ShouldBeTrue();
                var error = await TestRecord.ExceptionAsync(() => reader.ReadElementContentAsAsync(typeof(XmlExpandedName[]), context));
                error.ShouldBeSameAs(navigate ? (Exception?)first : primary);
                if (!navigate) (await reader.ReadAsync()).ShouldBeTrue();
            }
        }
    }
    [TestCase(false)] [TestCase(true)]
    public async Task Native_and_explicit_framework_targets_keep_previous_conversion_route(bool native)
    {
        foreach (bool raw in native ? new[] { false } : new[] { false, true })
        {
            const string xml = "<value a='ordinary'/>";
            using var resources = new SettledResources();
            var input = resources.Own(new StringReader(xml));
            var reader = resources.Own(raw
                ? new XmlSerializerOptions().CreateCandidateReader(input)
                : native ? HistoricalNativeReaderFactory.CreateReader(input, new XmlSerializerOptions())
                : new XmlSerializerOptions().CreateReader(input));
            reader.Read().ShouldBeTrue();
            reader.MoveToAttribute("a").ShouldBeTrue();
            if (native)
            {
                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlException>(() => resources.Track(reader.ReadContentAsAsync(typeof(int), null)).WaitAsync(P3RefillGates.Limit));
                error.InnerException.ShouldBeOfType<FormatException>();
            }
            else if (raw)
            {
                // Private candidates now use owned conversion helpers, not framework collectors.
                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => resources.Track(reader.ReadContentAsAsync(typeof(int), null)).WaitAsync(P3RefillGates.Limit));
                error.InnerException.ShouldBeOfType<FormatException>();
            }
            else
            {
                // Intentional oracle replacement: owned atomic conversion is refused;
                // retain the original positive on an actual explicit framework reader.
                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => resources.Track(reader.ReadContentAsAsync(typeof(XmlAtomicValue), null)).WaitAsync(P3RefillGates.Limit));
                var cause = error.InnerException.ShouldBeOfType<InvalidCastException>();
                cause.Message.ShouldBe("Xml type 'List of xdt:untypedAtomic' does not support a conversion from Clr type 'String' to Clr type 'XmlAtomicValue'.");
                var nativeInput = resources.Own(new StringReader(xml));
                var nativeReader = resources.Own(XmlReader.Create(nativeInput));
                nativeReader.Read().ShouldBeTrue();
                nativeReader.MoveToAttribute("a").ShouldBeTrue();
                var value = (await resources.Track(nativeReader.ReadContentAsAsync(typeof(XmlAtomicValue), null)).WaitAsync(P3RefillGates.Limit)).ShouldBeOfType<XmlAtomicValue>();
                value.Value.ShouldBe("ordinary");
                value.ValueType.ShouldBe(typeof(string));
                ((nativeReader.NodeType, nativeReader.Name, nativeReader.Value, nativeReader.ReadState)).ShouldBe((XmlNodeType.Attribute, "a", "ordinary", ReadState.Interactive));
            }
            ((reader.NodeType, reader.Name, reader.Value, reader.ReadState)).ShouldBe((CoreXmlNodeType.Attribute, "a", "ordinary", CoreXmlReadState.Interactive));
        }
    }
    [TestCase(false,false)] [TestCase(true,false)]
    [TestCase(false,true)] [TestCase(true,true)]
    public async Task Ordinary_fragment_awaits_its_own_physical_refills_and_settles_before_close(bool bytes, bool outer)
    {
        const string xml = "<doc xmlns:p=\"urn:p\"><p:r a=\"A&amp;&quot;\">x&lt;y<![CDATA[z]]><!--m--><?probe data?><empty/></p:r><after/></doc>";
        const string inner = "x&lt;y<![CDATA[z]]><!--m--><?probe data?><empty />";
        string expected = outer ? "<p:r a=\"A&amp;&quot;\" xmlns:p=\"urn:p\">" + inner + "</p:r>" : inner;
        using var resources = new SettledResources();
        var gates = new P3RefillGates();
        var stream = resources.Own(new P3AwaitedStream(xml, gates));
        var text = resources.Own(new P3AwaitedTextReader(xml, gates));
        var reader = resources.Own(Open(bytes, Xml10Edition.Fifth, stream, text));
        gates.Reads.ShouldBe(0); // No factory prime on this existing seam.
        Task<bool> positioning = resources.Track(Position());
        Task<TaskCompletionSource>? next = null;
        TaskCompletionSource? release = null;
        Task<string>? fragment = null;
        int before = 0;
        try
        {
            // Drive only positioning here, without Drive's terminal release-all mode.
            // Retain any already requested gate observation for the fragment operation.
            while (!positioning.IsCompleted)
            {
                next ??= gates.Next();
                await Task.WhenAny(positioning, next);
                if (!next.IsCompleted) break;
                release = await next;
                next = null;
                release.TrySetResult();
                release = null;
            }
            (await positioning).ShouldBeTrue();
            ((reader.NodeType, reader.Name, reader.NamespaceURI, reader.Depth)).ShouldBe((CoreXmlNodeType.Element, "p:r", "urn:p", 1));
            gates.Active.ShouldBe(0);
            before = gates.Reads;
            fragment = resources.Track(outer ? reader.ReadOuterXmlAsync() : reader.ReadInnerXmlAsync());
            release = await (next ?? gates.Next());
            next = null;
            fragment.IsCompleted.ShouldBeFalse();
            (gates.Reads > before).ShouldBeTrue();
            gates.Active.ShouldBe(1);
            stream.Closed.ShouldBeFalse();
            text.Closed.ShouldBeFalse();
        }
        finally
        {
            release?.TrySetResult();
            try
            {
                if (next is not null) _ = (await next).TrySetResult();
            }
            finally
            {
                // Track/settle the real reader task, not a WaitAsync timeout proxy.
                await resources.Drive(gates, (Task?)fragment ?? positioning);
            }
        }
        _ = fragment.ShouldNotBeNull();
        fragment.IsCompletedSuccessfully.ShouldBeTrue();
        (await fragment).ShouldBe(expected);
        (gates.Reads > before + 1).ShouldBeTrue();
        gates.Active.ShouldBe(0);
        ((reader.NodeType, reader.Name, reader.NamespaceURI, reader.Depth, reader.IsEmptyElement, reader.ReadState)).ShouldBe((CoreXmlNodeType.Element, "after", "", 1, true, CoreXmlReadState.Interactive));
        reader.EOF.ShouldBeFalse();
        reader.Close();
        gates.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
        text.Closed.ShouldBeFalse();

        async Task<bool> Position()
        {
            (await reader.ReadAsync()).ShouldBeTrue();
            return await reader.ReadAsync();
        }
    }

    private static DepthLimitedXmlReader Open(bool bytes, Xml10Edition edition, Stream stream, TextReader text, bool events = false)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        // Actual serializer no-sync byte factory; public CreateReader(Stream) would prime synchronously.
        if (bytes) return options.CreatePublicByteReader(stream, eventObservation: events);
        // Same typed normalized decoded seam as the public text factory, with no synchronous prime.
        options.MakeReadOnly();
        var candidate = new StandardXmlReader(text, allowDtd: options.AllowDtd,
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

    private sealed class Context(Func<string, string?> lookup) : ICoreXmlNamespaceResolver
    {
        internal List<string> Calls { get; } = new();
        public string? LookupNamespace(string prefix) { Calls.Add(prefix); return lookup(prefix); }
        public string? LookupPrefix(string namespaceName) => throw new NotSupportedException();
        public IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => throw new NotSupportedException();
    }
}
