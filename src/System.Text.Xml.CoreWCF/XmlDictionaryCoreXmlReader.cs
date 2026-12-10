// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using System.Xml;

namespace System.Text.Xml.CoreWCF
{
    /// <summary>
    /// Pooled <see cref="CoreXmlReader"/> adapter scoped strictly to a single SOAP body or header
    /// element on CoreWCF's <see cref="XmlDictionaryReader"/>. Streams Base64 and scalar tokens
    /// directly without intermediate UTF-8 buffering or <c>WriteNode</c> string materialization,
    /// leaving the inner reader positioned immediately after the part element on exit.
    /// </summary>
    internal sealed class XmlDictionaryCoreXmlReader : CoreXmlReader
    {
        private static readonly CoreXmlNameTable s_nameTable = new PassthroughNameTable();

        private XmlDictionaryReader _inner;
        private int _baseDepth;
        private string _rootNameOverride;
        private string _stripContractNamespace;
        private bool _eof;
        private bool _readingRootElementBase64;

        internal void Reset(XmlDictionaryReader inner, string rootNameOverride, string stripContractNamespace)
        {
            _inner = inner;
            _baseDepth = inner.Depth;
            _rootNameOverride = rootNameOverride;
            _stripContractNamespace = stripContractNamespace;
            _eof = false;
            _readingRootElementBase64 = false;
        }

        internal void Detach()
        {
            _inner = null;
            _baseDepth = 0;
            _rootNameOverride = null;
            _stripContractNamespace = null;
            _eof = true;
            _readingRootElementBase64 = false;
        }

        public override CoreXmlNodeType NodeType => _eof ? CoreXmlNodeType.None : (CoreXmlNodeType)(int)_inner.NodeType;

        public override string Name
        {
            get
            {
                if (_eof) return string.Empty;
                if (_rootNameOverride is not null && _inner.Depth == _baseDepth &&
                    _inner.NodeType is XmlNodeType.Element or XmlNodeType.EndElement)
                {
                    return _rootNameOverride;
                }
                return _inner.Name;
            }
        }

        public override string LocalName
        {
            get
            {
                if (_eof) return string.Empty;
                if (_rootNameOverride is not null && _inner.Depth == _baseDepth &&
                    _inner.NodeType is XmlNodeType.Element or XmlNodeType.EndElement)
                {
                    return _rootNameOverride;
                }
                return _inner.LocalName;
            }
        }

        public override string Prefix
        {
            get
            {
                if (_eof) return string.Empty;
                if (_rootNameOverride is not null && _inner.Depth == _baseDepth &&
                    _inner.NodeType is XmlNodeType.Element or XmlNodeType.EndElement)
                {
                    return string.Empty;
                }
                return _inner.Prefix;
            }
        }

        public override string NamespaceURI
        {
            get
            {
                if (_eof) return string.Empty;
                string rawNs = _inner.NamespaceURI ?? string.Empty;
                if (_stripContractNamespace is null || _inner.NodeType == XmlNodeType.Attribute)
                {
                    return rawNs;
                }
                if (ReferenceEquals(rawNs, _stripContractNamespace) ||
                    string.Equals(rawNs, _stripContractNamespace, StringComparison.Ordinal))
                {
                    return string.Empty;
                }
                if (rawNs.Length == 0 && _stripContractNamespace.Length != 0)
                {
                    return StxXmlSerializer.UnqualifiedMismatchNamespace;
                }
                return rawNs;
            }
        }

        public override string Value => _eof ? string.Empty : _inner.Value;
        public override string BaseURI => _eof ? string.Empty : _inner.BaseURI;
        public override int Depth => _eof ? 0 : Math.Max(0, _inner.Depth - _baseDepth);
        public override int AttributeCount => _eof ? 0 : _inner.AttributeCount;
        public override bool HasAttributes => !_eof && _inner.HasAttributes;
        public override bool HasValue => !_eof && _inner.HasValue;
        public override bool IsEmptyElement => !_eof && _inner.IsEmptyElement;
        public override bool IsDefault => !_eof && _inner.IsDefault;
        public override char QuoteChar => _eof ? '"' : _inner.QuoteChar;
        public override string XmlLang => _eof ? string.Empty : _inner.XmlLang;
        public override CoreXmlSpace XmlSpace => _eof ? CoreXmlSpace.None : (CoreXmlSpace)(int)_inner.XmlSpace;
        public override bool EOF => _eof || _inner.EOF;
        public override CoreXmlReadState ReadState => _eof ? CoreXmlReadState.EndOfFile : (CoreXmlReadState)(int)_inner.ReadState;
        public override CoreXmlNameTable NameTable => s_nameTable;
        public override bool CanReadBinaryContent => !_eof && _inner.CanReadBinaryContent;
        public override bool CanReadValueChunk => !_eof && _inner.CanReadValueChunk;
        public override bool CanResolveEntity => !_eof && _inner.CanResolveEntity;

        public override int LineNumber => _inner is IXmlLineInfo li && li.HasLineInfo() ? li.LineNumber : 0;
        public override int LinePosition => _inner is IXmlLineInfo li && li.HasLineInfo() ? li.LinePosition : 0;
        public override bool HasLineInfo() => _inner is IXmlLineInfo li && li.HasLineInfo();

        public override string GetAttribute(string name) => _eof ? null : _inner.GetAttribute(name);
        public override string GetAttribute(string name, string namespaceURI) => _eof ? null : _inner.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => _inner.GetAttribute(i);
        public override bool MoveToAttribute(string name) => !_eof && _inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string ns) => !_eof && _inner.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => _inner.MoveToAttribute(i);
        public override bool MoveToFirstAttribute() => !_eof && _inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => !_eof && _inner.MoveToNextAttribute();
        public override bool MoveToElement() => !_eof && _inner.MoveToElement();
        public override bool ReadAttributeValue() => !_eof && _inner.ReadAttributeValue();
        public override void ResolveEntity() => _inner.ResolveEntity();

        public override int ReadValueChunk(char[] buffer, int index, int count) =>
            _eof ? 0 : _inner.ReadValueChunk(buffer, index, count);

        public override int ReadContentAsBase64(byte[] buffer, int index, int count) =>
            _eof ? 0 : _inner.ReadContentAsBase64(buffer, index, count);

        public override int ReadElementContentAsBase64(byte[] buffer, int index, int count)
        {
            if (_eof) return 0;
            if (!_readingRootElementBase64 && _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element)
            {
                _readingRootElementBase64 = true;
            }
            int read = _inner.ReadElementContentAsBase64(buffer, index, count);
            if (read == 0 && _readingRootElementBase64)
            {
                _readingRootElementBase64 = false;
                _eof = true;
            }
            return read;
        }

        public override string ReadElementContentAsString()
        {
            if (_eof) return string.Empty;
            bool atRoot = _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element;
            string result = _inner.ReadElementContentAsString();
            if (atRoot) _eof = true;
            return result;
        }

        public override int ReadElementContentAsInt()
        {
            if (_eof) throw new InvalidOperationException("The reader is at EOF.");
            bool atRoot = _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element;
            try
            {
                int result = _inner.ReadElementContentAsInt();
                if (atRoot) _eof = true;
                return result;
            }
            catch (XmlException ex) when (ex.InnerException is FormatException or OverflowException)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        public override long ReadElementContentAsLong()
        {
            if (_eof) throw new InvalidOperationException("The reader is at EOF.");
            bool atRoot = _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element;
            try
            {
                long result = _inner.ReadElementContentAsLong();
                if (atRoot) _eof = true;
                return result;
            }
            catch (XmlException ex) when (ex.InnerException is FormatException or OverflowException)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        public override bool ReadElementContentAsBoolean()
        {
            if (_eof) throw new InvalidOperationException("The reader is at EOF.");
            bool atRoot = _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element;
            try
            {
                bool result = _inner.ReadElementContentAsBoolean();
                if (atRoot) _eof = true;
                return result;
            }
            catch (XmlException ex) when (ex.InnerException is FormatException or OverflowException)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        public override decimal ReadElementContentAsDecimal()
        {
            if (_eof) throw new InvalidOperationException("The reader is at EOF.");
            bool atRoot = _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element;
            try
            {
                decimal result = _inner.ReadElementContentAsDecimal();
                if (atRoot) _eof = true;
                return result;
            }
            catch (XmlException ex) when (ex.InnerException is FormatException or OverflowException)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        public override void Skip()
        {
            if (_eof) return;
            _inner.MoveToElement();
            bool atRoot = _inner.Depth == _baseDepth;
            _inner.Skip();
            if (atRoot) _eof = true;
        }

        public override bool Read()
        {
            if (_eof) return false;
            _inner.MoveToElement();
            bool closingRoot = _inner.Depth == _baseDepth &&
                (_inner.NodeType == XmlNodeType.EndElement ||
                 (_inner.NodeType == XmlNodeType.Element && _inner.IsEmptyElement));
            bool advanced = _inner.Read();
            if (closingRoot || !advanced)
            {
                _eof = true;
                return false;
            }
            return true;
        }

        public override Task<bool> ReadAsync() => Task.FromResult(Read());

        public override string LookupNamespace(string prefix) => _eof ? null : _inner.LookupNamespace(prefix);

        public override string LookupPrefix(string namespaceName) =>
            _eof ? null : (_inner as IXmlNamespaceResolver)?.LookupPrefix(namespaceName);

        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) =>
            _eof || _inner is not IXmlNamespaceResolver resolver
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : resolver.GetNamespacesInScope((XmlNamespaceScope)(int)scope);

        public override void Close()
        {
            // Never close the caller-owned CoreWCF XmlDictionaryReader.
        }

        protected override void Dispose(bool disposing)
        {
            // Close() is a no-op so caller-owned CoreWCF XmlDictionaryReader is never closed or disposed.
            base.Dispose(disposing);
        }

        private sealed class PassthroughNameTable : CoreXmlNameTable
        {
            public override string Add(char[] array, int offset, int length) => new(array, offset, length);
            public override string Add(string array) => array;
            public override string Get(char[] array, int offset, int length) => null;
            public override string Get(string array) => null;
        }
    }
}
