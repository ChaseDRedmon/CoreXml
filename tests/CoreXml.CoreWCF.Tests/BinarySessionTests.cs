// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Reflection;
using System.Runtime.Loader;
using System.Xml;
using CoreWCF.Channels;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests;

public sealed class BinarySessionTests
{
    // CoreWCF registers generated dispatch delegates when the test assembly
    // loads. Isolate only the adapter to avoid registering a second copy of
    // the test contracts or permanently filling the normal writer cache.
    private sealed class WriterScope : IDisposable
    {
        private readonly AssemblyLoadContext _context = new("session", isCollectible: true);
        private readonly Type _type;

        public WriterScope()
        {
            Type original = typeof(XmlDictionaryCoreXmlWriter);
            _type = _context.LoadFromAssemblyPath(original.Assembly.Location).GetType(original.FullName, throwOnError: true);
            _type.ShouldNotBeSameAs(original);
        }

        public CoreXmlWriter Create(XmlDictionaryWriter target)
        {
            var bridge = (CoreXmlWriter)Activator.CreateInstance(_type);
            _type.GetMethod(nameof(XmlDictionaryCoreXmlWriter.Reset), BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(bridge, [target]);
            return bridge;
        }

        public void Dispose() => _context.Unload();
    }

    private const string Namespace = "urn:example:binary";

    private sealed class Session : XmlBinaryWriterSession
    {
        internal readonly XmlBinaryReaderSession Reader = new();
        internal readonly HashSet<string> Registered = new(StringComparer.Ordinal);

        public override bool TryAdd(XmlDictionaryString value, out int key)
        {
            if (!base.TryAdd(value, out key)) return false;
            Registered.Add(value.Value).ShouldBeTrue();
            Reader.Add(key, value.Value);
            return true;
        }
    }

    [Test]
    public void Raw_sessions_keep_cached_keys_and_write_later_names_literally()
    {
        using var scope = new WriterScope();
        var session = new Session();
        const int count = 2100;
        for (int pass = 0; pass < 2; pass++)
        {
            using var ms = new MemoryStream();
            using (var writer = XmlDictionaryWriter.CreateBinaryWriter(ms, null, session, ownsStream: false))
                Write(scope, writer, pass, count);

            // The cache is shared by element names, attributes and namespaces.
            session.Registered.Count.ShouldBe(2048);
            Enumerable.Contains(session.Registered, "Cell0", StringComparer.Ordinal).ShouldBeTrue();
            Enumerable.Contains(session.Registered, "serial", StringComparer.Ordinal).ShouldBeTrue();
            Enumerable.Contains(session.Registered, "Cell2099", StringComparer.Ordinal).ShouldBeFalse();
            using var reader = XmlDictionaryReader.CreateBinaryReader(ms.ToArray(), 0, (int)ms.Length,
                null, Quotas(), session.Reader, null);
            Verify(reader, pass, count);
        }
    }

    [Test]
    public void Binding_sessions_stop_registering_strings_at_the_byte_limit()
    {
        using var scope = new WriterScope();
        foreach (int limit in new[] { 0, 64, 65536 })
        {
            const int size = 1 << 20;
            var binding = new BinaryMessageEncodingBindingElement { MaxSessionSize = limit, ReaderQuotas = Quotas() };
            var factory = binding.CreateMessageEncoderFactory();
            var sender = factory.CreateSessionEncoder();
            var receiver = factory.CreateSessionEncoder();
            var buffers = BufferManager.CreateBufferManager(size * 2, size);
            try
            {
                int first = 0;
                for (int pass = 0; pass < 3; pass++)
                {
                    const int count = 2100;
                    using var outgoing = Message.CreateMessage(sender.MessageVersion, "urn:pass", new Payload(scope, pass, count));
                    var frame = sender.WriteMessage(outgoing, size, buffers);
                    // MC-NBFSE section 2.1. The leading MultiByteInt31 counts bytes in the
                    // table of new strings. Repeated messages reuse the same keys.
                    int added = TableSize(frame.AsSpan());
                    using var incoming = receiver.ReadMessage(frame, buffers, sender.ContentType);
                    incoming.Headers.Action.ShouldBe("urn:pass");
                    using var reader = incoming.GetReaderAtBodyContents();
                    Verify(reader, pass, count);
                    if (pass == 0) first = added;
                    else added.ShouldBe(0);
                }
                if (limit == 0) first.ShouldBe(0);
                else if (limit == 64) first.ShouldBeInRange(1,limit);
                else first.ShouldBeInRange(2048,limit);
            }
            finally
            {
                buffers.Clear();
            }
        }
    }

    private static int TableSize(ReadOnlySpan<byte> data)
    {
        int size = 0;
        for (int i = 0; i < 5; i++)
        {
            size |= (data[i] & 127) << (7 * i);
            if (data[i] < 128) return size;
        }
        throw new InvalidDataException();
    }

    private static XmlDictionaryReaderQuotas Quotas() => new()
    {
        MaxDepth = 16,
        MaxNameTableCharCount = 128 * 1024
    };

    private sealed class Payload(WriterScope scope, int pass, int count) : BodyWriter(isBuffered: true)
    {
        protected override void OnWriteBodyContents(XmlDictionaryWriter writer) => Write(scope, writer, pass, count);
    }

    private static void Write(WriterScope scope, XmlDictionaryWriter writer, int pass, int count)
    {
        using var bridge = scope.Create(writer);
        bridge.WriteStartElement(null, "Batch", Namespace);
        bridge.WriteAttributeString("serial", XmlConvert.ToString(pass));
        for (int i = 0; i < count; i++)
            bridge.WriteElementString("Cell" + XmlConvert.ToString(i), Namespace, XmlConvert.ToString(i + pass));
        bridge.WriteEndElement();
    }

    private static void Verify(XmlDictionaryReader reader, int pass, int count)
    {
        reader.MoveToContent();
        var bridge = new XmlDictionaryCoreXmlReader();
        bridge.Reset(reader);
        bridge.GetAttribute("serial").ShouldBe(XmlConvert.ToString(pass));
        bridge.ReadStartElement("Batch", Namespace);
        for (int i = 0; i < count; i++)
        {
            bridge.LocalName.ShouldBe("Cell" + XmlConvert.ToString(i));
            bridge.NamespaceURI.ShouldBe(Namespace);
            bridge.ReadElementContentAsInt().ShouldBe(i + pass);
        }
        bridge.ReadEndElement();
        bridge.EOF.ShouldBeTrue();
        bridge.Detach();
    }
}
