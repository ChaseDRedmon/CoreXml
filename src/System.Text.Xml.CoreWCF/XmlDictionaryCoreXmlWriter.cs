// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Xml;

namespace System.Text.Xml.CoreWCF
{
    /// <summary>
    /// Pooled <see cref="CoreXmlWriter"/> adapter that streams XML directly into a CoreWCF
    /// <see cref="XmlDictionaryWriter"/> without intermediate UTF-8 buffering, UTF-16 string
    /// transcoding, or raw-XML injection. CoreWCF owns the enclosing document.
    /// </summary>
    internal sealed class XmlDictionaryCoreXmlWriter : CoreXmlWriter
    {
        private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
        private const int MaxCachedAtoms = 2048;

        private static readonly XmlDictionary s_atomDict = new();
        private static readonly ConcurrentDictionary<string, XmlDictionaryString> s_atoms = new(StringComparer.Ordinal);
        private static readonly XmlDictionaryString s_emptyAtom = s_atomDict.Add(string.Empty);
        private static int s_atomCount;

        private XmlDictionaryWriter _inner;
        private string _rootNameOverride;
        private string _rootNamespaceOverride;
        private string _defaultEmptyElementNamespace;
        private bool _contentsOnly;
        private int _depth;
        private string _lastNs;
        private XmlDictionaryString _lastNsAtom;

        internal void Reset(
            XmlDictionaryWriter inner,
            string rootNameOverride,
            string rootNamespaceOverride,
            string defaultEmptyElementNamespace,
            bool contentsOnly)
        {
            _inner = inner;
            _rootNameOverride = rootNameOverride;
            _rootNamespaceOverride = rootNamespaceOverride;
            _defaultEmptyElementNamespace = defaultEmptyElementNamespace;
            _contentsOnly = contentsOnly;
            _depth = 0;
            _lastNs = null;
            _lastNsAtom = null;
        }

        internal void Detach()
        {
            _inner = null;
            _rootNameOverride = null;
            _rootNamespaceOverride = null;
            _defaultEmptyElementNamespace = null;
            _contentsOnly = false;
            _depth = 0;
            _lastNs = null;
            _lastNsAtom = null;
        }

        private static bool TryGetAtom(string value, out XmlDictionaryString atom)
        {
            if (value.Length == 0)
            {
                atom = s_emptyAtom;
                return true;
            }
            if (s_atoms.TryGetValue(value, out atom))
            {
                return true;
            }
            if (Volatile.Read(ref s_atomCount) >= MaxCachedAtoms)
            {
                atom = null;
                return false;
            }
            lock (s_atomDict)
            {
                if (s_atoms.TryGetValue(value, out atom))
                {
                    return true;
                }
                if (Volatile.Read(ref s_atomCount) >= MaxCachedAtoms)
                {
                    atom = null;
                    return false;
                }
                atom = s_atomDict.Add(value);
                s_atoms[value] = atom;
                Interlocked.Increment(ref s_atomCount);
                return true;
            }
        }

        private bool TryGetNsAtom(string ns, out XmlDictionaryString atom)
        {
            if (ns.Length == 0)
            {
                atom = s_emptyAtom;
                return true;
            }
            if (ReferenceEquals(ns, _lastNs))
            {
                atom = _lastNsAtom;
                return true;
            }
            if (TryGetAtom(ns, out atom))
            {
                _lastNs = ns;
                _lastNsAtom = atom;
                return true;
            }
            return false;
        }

        public override CoreXmlWriteState WriteState => _inner is null ? CoreXmlWriteState.Closed : (CoreXmlWriteState)(int)_inner.WriteState;
        public override CoreXmlSpace XmlSpace => (CoreXmlSpace)(int)_inner.XmlSpace;
        public override Mtom.XmlXopResolver XopResolver => (_inner as Mtom.IXmlXopResolverProvider)?.XopResolver;
        public override int MtomThresholdBytes => (_inner as Mtom.IXmlXopResolverProvider)?.MtomThresholdBytes ?? base.MtomThresholdBytes;
        public override string XmlLang => _inner.XmlLang;

        // Only the envelope writer controls document boundaries. Raw markup
        // would bypass the SOAP DTD and processing instruction restrictions.
        private static void RejectDocumentMarkup() =>
            throw new NotSupportedException("Document declarations, processing instructions, entity references and raw markup are not supported in SOAP parts.");

        public override void WriteStartDocument() => RejectDocumentMarkup();
        public override void WriteStartDocument(bool standalone) => RejectDocumentMarkup();
        public override void WriteEndDocument() => RejectDocumentMarkup();
        public override void WriteDocType(string name, string pubid, string sysid, string subset) =>
            RejectDocumentMarkup();

        public override void WriteStartElement(string prefix, string localName, string ns)
        {
            if (_depth == 0)
            {
                _depth = 1;
                if (_contentsOnly)
                {
                    return;
                }
                string outName = _rootNameOverride ?? localName;
                string outNs = _rootNamespaceOverride
                    ?? (string.IsNullOrEmpty(ns) && _defaultEmptyElementNamespace is not null
                        ? _defaultEmptyElementNamespace
                        : (ns ?? string.Empty));
                string outPrefix = _rootNameOverride is not null || _rootNamespaceOverride is not null ? null : prefix;
                WriteElementStartInternal(outPrefix, outName, outNs);
                return;
            }

            _depth++;
            string effNs = string.IsNullOrEmpty(ns) && _defaultEmptyElementNamespace is not null
                ? _defaultEmptyElementNamespace
                : (ns ?? string.Empty);
            WriteElementStartInternal(prefix, localName, effNs);
        }

        private void WriteElementStartInternal(string prefix, string localName, string ns)
        {
            if (prefix is null &&
                TryGetAtom(localName, out XmlDictionaryString localAtom) &&
                TryGetNsAtom(ns, out XmlDictionaryString nsAtom))
            {
                _inner.WriteStartElement(null, localAtom, nsAtom);
                return;
            }
            _inner.WriteStartElement(prefix, localName, ns);
        }

        public override void WriteEndElement()
        {
            _depth--;
            if (_contentsOnly && _depth == 0)
            {
                return;
            }
            _inner.WriteEndElement();
        }

        public override void WriteFullEndElement()
        {
            _depth--;
            if (_contentsOnly && _depth == 0)
            {
                return;
            }
            _inner.WriteFullEndElement();
        }

        public override void WriteStartAttribute(string prefix, string localName, string ns)
        {
            if (string.IsNullOrEmpty(prefix) && string.IsNullOrEmpty(ns) &&
                !string.Equals(localName, "xmlns", StringComparison.Ordinal) &&
                TryGetAtom(localName, out XmlDictionaryString attrAtom))
            {
                _inner.WriteStartAttribute(string.Empty, attrAtom, s_emptyAtom);
                return;
            }
            if (string.Equals(ns, XmlNamespace, StringComparison.Ordinal))
            {
                _inner.WriteStartAttribute("xml", localName, null);
                return;
            }
            _inner.WriteStartAttribute(prefix, localName, ns);
        }

        public override void WriteEndAttribute() => _inner.WriteEndAttribute();
        public override void WriteCData(string text) => _inner.WriteCData(text);
        public override void WriteComment(string text) => _inner.WriteComment(text);
        public override void WriteProcessingInstruction(string name, string text) =>
            RejectDocumentMarkup();
        public override void WriteEntityRef(string name) => RejectDocumentMarkup();
        public override void WriteCharEntity(char ch) => _inner.WriteCharEntity(ch);
        public override void WriteWhitespace(string ws) => _inner.WriteWhitespace(ws);
        public override void WriteString(string text) => _inner.WriteString(text ?? string.Empty);
        public override void WriteSurrogateCharEntity(char lowChar, char highChar) =>
            _inner.WriteSurrogateCharEntity(lowChar, highChar);
        public override void WriteChars(char[] buffer, int index, int count) =>
            _inner.WriteChars(buffer, index, count);
        public override void WriteRaw(char[] buffer, int index, int count) =>
            RejectDocumentMarkup();
        public override void WriteRaw(string data) => RejectDocumentMarkup();
        public override void WriteBase64(byte[] buffer, int index, int count) =>
            _inner.WriteBase64(buffer, index, count);
        public override void WriteBinHex(byte[] buffer, int index, int count) =>
            _inner.WriteBinHex(buffer, index, count);
        public override void WriteNmToken(string name) => _inner.WriteNmToken(name);
        public override void WriteName(string name) => _inner.WriteName(name);
        public override void WriteQualifiedName(string localName, string ns) =>
            _inner.WriteQualifiedName(localName, ns);
        public override void Flush() => _inner.Flush();
        public override string LookupPrefix(string ns) => _inner.LookupPrefix(ns);

        // Zero-allocation primitive writes directly into XmlDictionaryWriter's UTF-8/binary buffer.
        public override void WriteValue(string value)
        {
            if (value is not null)
            {
                _inner.WriteString(value);
            }
        }

        public override void WriteValue(bool value) => _inner.WriteValue(value);
        public override void WriteValue(int value) => _inner.WriteValue(value);
        public override void WriteValue(long value) => _inner.WriteValue(value);
        public override void WriteValue(decimal value) => _inner.WriteValue(value);

        public override void Close()
        {
            // Never close the caller-owned CoreWCF XmlDictionaryWriter.
        }

        protected override void Dispose(bool disposing)
        {
            // Close() is a no-op so caller-owned CoreWCF XmlDictionaryWriter is never closed or disposed.
            base.Dispose(disposing);
        }
    }
}
