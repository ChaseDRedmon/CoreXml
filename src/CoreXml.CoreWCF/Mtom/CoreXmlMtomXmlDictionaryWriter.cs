// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers;
using CoreXml.Mtom;
using System.Xml;

namespace CoreXml.CoreWCF
{
    /// <summary>
    /// Delegating <see cref="XmlDictionaryWriter"/> that advertises an active <see cref="XmlXopResolver"/>
    /// to <see cref="XmlDictionaryCoreXmlWriter"/> (and transparently externalizes large <see cref="WriteBase64"/>
    /// calls above <see cref="MtomThresholdBytes"/> as W3C XOP <c>&lt;xop:Include&gt;</c> elements).
    /// </summary>
    internal sealed class CoreXmlMtomXmlDictionaryWriter : XmlDictionaryWriter, IXmlXopResolverProvider
    {
        private readonly XmlDictionaryWriter _inner;
        private readonly XmlXopResolver _resolver;
        private readonly int _thresholdBytes;
        private readonly bool _returnRentedOnDispose;
        private byte[]? _firstRented;
        private List<byte[]>? _moreRented;

        public CoreXmlMtomXmlDictionaryWriter(
            XmlDictionaryWriter inner,
            XmlXopResolver resolver,
            int thresholdBytes,
            bool returnRentedOnDispose = false)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
            _thresholdBytes = thresholdBytes;
            _returnRentedOnDispose = returnRentedOnDispose;
        }

        public XmlXopResolver XopResolver => _resolver;
        public int MtomThresholdBytes => _thresholdBytes;

        public override WriteState WriteState => _inner.WriteState;
        public override XmlSpace XmlSpace => _inner.XmlSpace;
        public override string? XmlLang => _inner.XmlLang;

        public override void Flush() => _inner.Flush();
        public override string? LookupPrefix(string ns) => _inner.LookupPrefix(ns);
        public override void WriteBase64(byte[] buffer, int index, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (count >= _thresholdBytes && _inner.WriteState is WriteState.Element or WriteState.Content)
            {
                ReadOnlySpan<byte> slice = buffer.AsSpan(index, count);
                byte[] rented = ArrayPool<byte>.Shared.Rent(count);
                bool tracked = false;
                try
                {
                    slice.CopyTo(rented);
                    string cid = _resolver.RegisterAttachment(rented.AsMemory(0, count));
                    TrackRentedBuffer(rented);
                    tracked = true;
                    string href = XmlXopCid.FormatCidHref(cid);
                    _inner.WriteStartElement(XmlXopConstants.XopPrefix, XmlXopConstants.IncludeLocalName, XmlXopConstants.XopNamespace);
                    _inner.WriteAttributeString(XmlXopConstants.HrefLocalName, href);
                    _inner.WriteEndElement();
                }
                finally
                {
                    if (!tracked)
                        CoreXml.Internal.ZeroingArrayPool.Return(rented);
                }
                return;
            }
            _inner.WriteBase64(buffer, index, count);
        }

        private void TrackRentedBuffer(byte[] rented)
        {
            if (_firstRented is null)
            {
                _firstRented = rented;
                return;
            }
            (_moreRented ??= []).Add(rented);
        }

        internal void ReturnRentedBuffers()
        {
            byte[]? firstRented = _firstRented;
            _firstRented = null;
            try
            {
                if (firstRented is not null)
                    CoreXml.Internal.ZeroingArrayPool.Return(firstRented);
            }
            finally
            {
                if (_moreRented is not null)
                {
                    try
                    {
                        for (int i = 0; i < _moreRented.Count; i++)
                        {
                            byte[] rented = _moreRented[i];
                            _moreRented[i] = null!;
                            if (rented is not null)
                                CoreXml.Internal.ZeroingArrayPool.Return(rented);
                        }
                    }
                    finally
                    {
                        _moreRented.Clear();
                    }
                }
            }
        }

        public override void WriteCData(string? text) => _inner.WriteCData(text);
        public override void WriteCharEntity(char ch) => _inner.WriteCharEntity(ch);
        public override void WriteChars(char[] buffer, int index, int count) => _inner.WriteChars(buffer, index, count);
        public override void WriteComment(string? text) => _inner.WriteComment(text);
        public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) => _inner.WriteDocType(name, pubid, sysid, subset);
        public override void WriteEndAttribute() => _inner.WriteEndAttribute();
        public override void WriteEndDocument() => _inner.WriteEndDocument();
        public override void WriteEndElement() => _inner.WriteEndElement();
        public override void WriteEntityRef(string name) => _inner.WriteEntityRef(name);
        public override void WriteFullEndElement() => _inner.WriteFullEndElement();
        public override void WriteProcessingInstruction(string name, string? text) => _inner.WriteProcessingInstruction(name, text);
        public override void WriteRaw(char[] buffer, int index, int count) => _inner.WriteRaw(buffer, index, count);
        public override void WriteRaw(string data) => _inner.WriteRaw(data);
        public override void WriteStartAttribute(string? prefix, string localName, string? ns) => _inner.WriteStartAttribute(prefix, localName, ns);
        public override void WriteStartAttribute(string? prefix, XmlDictionaryString localName, XmlDictionaryString? namespaceUri) => _inner.WriteStartAttribute(prefix, localName, namespaceUri);
        public override void WriteStartDocument() => _inner.WriteStartDocument();
        public override void WriteStartDocument(bool standalone) => _inner.WriteStartDocument(standalone);
        public override void WriteStartElement(string? prefix, string localName, string? ns) => _inner.WriteStartElement(prefix, localName, ns);
        public override void WriteStartElement(string? prefix, XmlDictionaryString localName, XmlDictionaryString? namespaceUri) => _inner.WriteStartElement(prefix, localName, namespaceUri);
        public override void WriteString(string? text) => _inner.WriteString(text);
        public override void WriteString(XmlDictionaryString? value) => _inner.WriteString(value);
        public override void WriteSurrogateCharEntity(char lowChar, char highChar) => _inner.WriteSurrogateCharEntity(lowChar, highChar);
        public override void WriteWhitespace(string? ws) => _inner.WriteWhitespace(ws);
        public override void WriteXmlnsAttribute(string? prefix, string namespaceUri) => _inner.WriteXmlnsAttribute(prefix, namespaceUri);
        public override void WriteXmlnsAttribute(string? prefix, XmlDictionaryString namespaceUri) => _inner.WriteXmlnsAttribute(prefix, namespaceUri);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    _inner.Dispose();
                }
                finally
                {
                    if (_returnRentedOnDispose)
                        ReturnRentedBuffers();
                }
            }
            base.Dispose(disposing);
        }
    }
}
