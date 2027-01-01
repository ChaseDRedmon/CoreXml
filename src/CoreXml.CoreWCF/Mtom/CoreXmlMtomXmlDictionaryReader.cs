// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CoreXml.Mtom;
using System.Xml;

namespace CoreXml.CoreWCF
{
    /// <summary>
    /// Delegating <see cref="XmlDictionaryReader"/> that owns an <see cref="XmlMtomPackageReader"/>
    /// and exposes its <see cref="XmlXopResolver"/> to <see cref="XmlDictionaryCoreXmlReader"/>.
    /// </summary>
    internal sealed class CoreXmlMtomXmlDictionaryReader : XmlDictionaryReader, IXmlXopResolverProvider, IXmlNamespaceResolver, IXmlLineInfo
    {
        private readonly XmlDictionaryReader _inner;
        private readonly XmlMtomPackageReader _package;
        private readonly Stream _rootStream;
        private bool _disposed;

        public CoreXmlMtomXmlDictionaryReader(XmlDictionaryReader inner, XmlMtomPackageReader package, Stream rootStream)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _package = package ?? throw new ArgumentNullException(nameof(package));
            _rootStream = rootStream ?? throw new ArgumentNullException(nameof(rootStream));
        }

        public XmlXopResolver XopResolver => _package.Resolver;
        public int MtomThresholdBytes => XmlXopLimits.DefaultMtomThresholdBytes;

        public override XmlDictionaryReaderQuotas Quotas => _inner.Quotas;
        public override int AttributeCount => _inner.AttributeCount;
        public override string BaseURI => _inner.BaseURI;
        public override bool CanReadBinaryContent => _inner.CanReadBinaryContent;
        public override bool CanReadValueChunk => _inner.CanReadValueChunk;
        public override bool CanResolveEntity => _inner.CanResolveEntity;
        public override int Depth => _inner.Depth;
        public override bool EOF => _inner.EOF;
        public override bool HasValue => _inner.HasValue;
        public override bool IsEmptyElement => _inner.IsEmptyElement;
        public override bool IsDefault => _inner.IsDefault;
        public override string LocalName => _inner.LocalName;
        public override string Name => _inner.Name;
        public override XmlNameTable NameTable => _inner.NameTable;
        public override string NamespaceURI => _inner.NamespaceURI;
        public override XmlNodeType NodeType => _inner.NodeType;
        public override string Prefix => _inner.Prefix;
        public override ReadState ReadState => _inner.ReadState;
        public override string Value => _inner.Value;
        public override Type ValueType => _inner.ValueType;
        public override string XmlLang => _inner.XmlLang;
        public override XmlSpace XmlSpace => _inner.XmlSpace;

        public override string GetAttribute(int i) => _inner.GetAttribute(i);
        public override string? GetAttribute(string name) => _inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => _inner.GetAttribute(name, namespaceURI);
        public override string? LookupNamespace(string prefix) => _inner.LookupNamespace(prefix);
        public override bool MoveToAttribute(string name) => _inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => _inner.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => _inner.MoveToAttribute(i);
        public override bool MoveToElement() => _inner.MoveToElement();
        public override bool MoveToFirstAttribute() => _inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => _inner.MoveToNextAttribute();
        public override bool Read() => _inner.Read();
        public override bool ReadAttributeValue() => _inner.ReadAttributeValue();
        public override void ResolveEntity() => _inner.ResolveEntity();
        public override int ReadContentAsBase64(byte[] buffer, int index, int count) => _inner.ReadContentAsBase64(buffer, index, count);
        public override int ReadElementContentAsBase64(byte[] buffer, int index, int count) => _inner.ReadElementContentAsBase64(buffer, index, count);
        public override int ReadContentAsBinHex(byte[] buffer, int index, int count) => _inner.ReadContentAsBinHex(buffer, index, count);
        public override int ReadElementContentAsBinHex(byte[] buffer, int index, int count) => _inner.ReadElementContentAsBinHex(buffer, index, count);
        public override int ReadValueChunk(char[] buffer, int index, int count) => _inner.ReadValueChunk(buffer, index, count);

        public IDictionary<string, string> GetNamespacesInScope(XmlNamespaceScope scope) =>
            (_inner as IXmlNamespaceResolver)?.GetNamespacesInScope(scope) ?? new Dictionary<string, string>(StringComparer.Ordinal);

        public string? LookupPrefix(string namespaceName) =>
            (_inner as IXmlNamespaceResolver)?.LookupPrefix(namespaceName);

        public bool HasLineInfo() => (_inner as IXmlLineInfo)?.HasLineInfo() ?? false;
        public int LineNumber => (_inner as IXmlLineInfo)?.LineNumber ?? 0;
        public int LinePosition => (_inner as IXmlLineInfo)?.LinePosition ?? 0;

        public override void Close()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                try { _inner.Close(); }
                finally { _rootStream.Dispose(); }
            }
            finally
            {
                _package.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                try
                {
                    try { _inner.Dispose(); }
                    finally { _rootStream.Dispose(); }
                }
                finally
                {
                    _package.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }
}
