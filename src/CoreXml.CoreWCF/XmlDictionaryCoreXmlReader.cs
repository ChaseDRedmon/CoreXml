// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Xml;

namespace CoreXml.CoreWCF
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

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Borrowed CoreWCF XmlDictionaryReader owned by the message pipeline.")]
        private XmlDictionaryReader _inner = null!;
        private int _baseDepth;
        private bool _eof;
        private bool _readingRootElementBase64;
        private int _maxArrayLength;
        private int _binaryBytes;
        private int _maxDepth;
        private long _remainingText;
        private bool _failed;
        private bool _valueCharged;

        // Generated contracts visit attributes in order. Reuse short strings
        // decoded during the quota check for that single pass. Bound both the
        // reference count and the amount of text held by a live reader.
        private const int AttributeSlots = 4;

        [InlineArray(AttributeSlots)]
        private struct AttributeValues
        {
            private string? _element;
        }

        private AttributeValues _attributes;
        private int _attributeIndex;
        private bool _servedAttribute;
        private int _maxStringLength;

        internal void Reset(XmlDictionaryReader inner, XmlSerializerOptions? options = null)
        {
            _inner = inner;
            _baseDepth = inner.Depth;
            _maxArrayLength = inner.Quotas.MaxArrayLength;
            _maxStringLength = inner.Quotas.MaxStringContentLength;
            _binaryBytes = 0;
            _maxDepth = options?.MaxDepth ?? int.MaxValue;
            _remainingText = options?.MaxCharactersInDocument ?? long.MaxValue;
            _eof = _failed = false;
            _readingRootElementBase64 = false;
            ClearAttributes();
            CheckNode();
        }

        internal void Detach()
        {
            ClearAttributes();
            _inner = null!;
            _baseDepth = 0;
            _maxArrayLength = _maxStringLength = _binaryBytes = _maxDepth = 0;
            _remainingText = 0;
            _eof = true;
            _failed = _valueCharged = false;
            _readingRootElementBase64 = false;
        }

        private void FailQuota(string message)
        {
            // An atomic read may already have advanced the dictionary reader
            // onto a sibling. No part of that node belongs to this adapter.
            _failed = _eof = true;
            CoreWcfThrowHelper.ThrowXmlException(message);
        }

        private void ChargeText(int length)
        {
            if (length > _remainingText) FailQuota("SOAP part text exceeds the character limit.");
            _remainingText -= length;
        }

        private void ClearAttributes()
        {
            _attributes = default;
            _attributeIndex = -1;
            _servedAttribute = false;
        }

        private void CheckNode()
        {
            _valueCharged = false;
            if (_inner.NodeType != XmlNodeType.Element) return;
            if (_inner.Depth - _baseDepth >= _maxDepth)
                FailQuota("SOAP part exceeds the depth limit.");
            // Account attributes once on arrival, independent of lookups,
            // repeated reads or cursor movement between attributes.
            if (_remainingText != long.MaxValue)
            {
                for (int i = 0; i < _inner.AttributeCount; i++)
                {
                    string value = _inner.GetAttribute(i);
                    ChargeText(value.Length);
                    if (i < AttributeSlots && value.Length <= 256) _attributes[i] = value;
                }
            }
        }

        private void AfterElement(bool root)
        {
            if (root) _eof = true;
            else CheckNode();
        }

        public override CoreXmlNodeType NodeType => _eof ? CoreXmlNodeType.None : (CoreXmlNodeType)(int)_inner.NodeType;

        public override string Name => _eof ? string.Empty : _inner.Name;
        public override string LocalName => _eof ? string.Empty : _inner.LocalName;
        public override string Prefix => _eof ? string.Empty : _inner.Prefix;
        public override string NamespaceURI => _eof ? string.Empty : (_inner.NamespaceURI ?? string.Empty);

        public override string Value
        {
            get
            {
                if (_eof) return string.Empty;
                if ((uint)_attributeIndex < AttributeSlots && _attributes[_attributeIndex] is string value &&
                    _inner.NodeType == XmlNodeType.Attribute)
                {
                    _servedAttribute = true;
                    return value;
                }
                string text = _inner.Value;
                if (!_valueCharged && _remainingText != long.MaxValue && _inner.NodeType != XmlNodeType.Attribute)
                {
                    // Dictionary readers return the remaining suffix after
                    // ReadValueChunk. Earlier chunks have already been charged.
                    ChargeText(text.Length);
                    _valueCharged = true;
                }
                return text;
            }
        }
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
        public override CoreXmlReadState ReadState => _failed ? CoreXmlReadState.Error : _eof ? CoreXmlReadState.EndOfFile : (CoreXmlReadState)(int)_inner.ReadState;
        public override CoreXmlNameTable NameTable => s_nameTable;
        public override Mtom.XmlXopResolver? XopResolver => (_inner as Mtom.IXmlXopResolverProvider)?.XopResolver;
        public override bool CanReadBinaryContent => !_eof && _inner.CanReadBinaryContent;
        public override bool CanReadValueChunk => !_eof && _inner.CanReadValueChunk;
        public override bool CanResolveEntity => false;

        public override int LineNumber => _inner is IXmlLineInfo li && li.HasLineInfo() ? li.LineNumber : 0;
        public override int LinePosition => _inner is IXmlLineInfo li && li.HasLineInfo() ? li.LinePosition : 0;
        public override bool HasLineInfo() => _inner is IXmlLineInfo li && li.HasLineInfo();

        public override string? GetAttribute(string name) => _eof ? null : _inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => _eof ? null : _inner.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) =>
            _eof ? throw new ArgumentOutOfRangeException(nameof(i)) : _inner.GetAttribute(i);
        private bool EndAttributeScan(bool moved)
        {
            if (moved) ClearAttributes();
            return moved;
        }

        public override bool MoveToAttribute(string name) => !_eof && EndAttributeScan(_inner.MoveToAttribute(name));
        public override bool MoveToAttribute(string name, string? ns) => !_eof && EndAttributeScan(_inner.MoveToAttribute(name, ns));
        public override void MoveToAttribute(int i)
        {
            if (_eof) throw new ArgumentOutOfRangeException(nameof(i));
            _inner.MoveToAttribute(i);
            ClearAttributes();
        }
        public override bool MoveToFirstAttribute()
        {
            if (_eof || !_inner.MoveToFirstAttribute()) return false;
            _attributeIndex = 0;
            _servedAttribute = false;
            return true;
        }
        public override bool MoveToNextAttribute()
        {
            if (_eof || !_inner.MoveToNextAttribute()) return false;
            if ((uint)_attributeIndex < AttributeSlots) _attributeIndex++;
            _servedAttribute = false;
            return true;
        }
        public override bool MoveToElement() => !_eof && EndAttributeScan(_inner.MoveToElement());
        public override bool ReadAttributeValue()
        {
            if (_eof || !_inner.ReadAttributeValue()) return false;
            ClearAttributes();
            // Attribute values were counted on entry to the owning element.
            _valueCharged = true;
            return true;
        }
        public override void ResolveEntity() => throw new NotSupportedException("SOAP does not allow entity declarations.");

        private void PrepareChunkRead()
        {
            // XmlDictionaryReader can consume its underlying value handle when
            // Value has never been read. Reproduce a prior Value access before
            // delegating, then let the reader own the remaining suffix.
            if (_servedAttribute) _ = _inner.Value;
            ClearAttributes();
        }

        public override int ReadValueChunk(char[] buffer, int index, int count)
        {
            if (_eof) return 0;
            PrepareChunkRead();
            int read = _inner.ReadValueChunk(buffer, index, count);
            if (!_valueCharged && _remainingText != long.MaxValue && _inner.NodeType != XmlNodeType.Attribute)
            {
                ChargeText(read);
            }
            return read;
        }

        // The whole-value dictionary reader overload checks MaxArrayLength.
        // The chunk overloads delegate that responsibility to the caller.
        private int CountBinary(int read)
        {
            if (read == 0) _binaryBytes = 0;
            else if (_maxArrayLength > 0)
            {
                if (read > _maxArrayLength - _binaryBytes)
                    FailQuota("Binary SOAP value exceeds the MaxArrayLength quota.");
                _binaryBytes += read;
            }
            return read;
        }

        public override int ReadContentAsBase64(byte[] buffer, int index, int count)
        {
            if (_eof || count == 0) return 0;
            PrepareChunkRead();
            int read = _inner.ReadContentAsBase64(buffer, index, count);
            // One [XmlText] value cannot be split by an ignored child to
            // restart the array quota. SOAP binary content is simple content.
            if (_inner.NodeType == XmlNodeType.Element)
                FailQuota("A binary SOAP value cannot contain child elements.");
            if (read == 0 && _inner.NodeType != XmlNodeType.EndElement) return 0;
            return CountBinary(read);
        }

        public override int ReadElementContentAsBase64(byte[] buffer, int index, int count)
        {
            if (_eof || count == 0) return 0;
            PrepareChunkRead();
            if (!_readingRootElementBase64 && _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element)
            {
                _readingRootElementBase64 = true;
            }
            int read = CountBinary(_inner.ReadElementContentAsBase64(buffer, index, count));
            if (read == 0)
            {
                AfterElement(_readingRootElementBase64);
                _readingRootElementBase64 = false;
            }
            return read;
        }

        public override string ReadElementContentAsString()
        {
            if (_eof) return string.Empty;
            bool atRoot = _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element;
            // The dictionary reader may reach a child before rejecting the scalar.
            ClearAttributes();
            string result = _inner.ReadElementContentAsString();
            if (_remainingText != long.MaxValue) ChargeText(result.Length);
            AfterElement(atRoot);
            return result;
        }

        // MaxCharactersInDocument counts the lexical form, including padding
        // and leading zeros. Typed dictionary conversions alone lose that length.
        private delegate T SpanParser<out T>(ReadOnlySpan<char> text, NumberStyles styles);

        private static class NumberParser<T> where T : struct, INumberBase<T>
        {
            internal static readonly SpanParser<T> Parse = static (span, styles) =>
            {
                if (T.TryParse(span, styles, NumberFormatInfo.InvariantInfo, out T result))
                    return result;
                if (IsValidNumericSyntax(span, styles))
                    throw new OverflowException($"The XML value was either too large or too small for {typeof(T).Name}.");
                throw new FormatException($"The XML value is not a valid {typeof(T).Name}.");
            };
        }

        private static bool IsValidNumericSyntax(ReadOnlySpan<char> span, NumberStyles styles)
        {
            ReadOnlySpan<char> trimmed = span.Trim(" \t\n\v\f\r");
            if (trimmed.IsEmpty)
                return false;
            int i = 0;
            if (styles.HasFlag(NumberStyles.AllowLeadingSign) && trimmed[0] is '+' or '-')
                i = 1;
            bool allowDecimal = styles.HasFlag(NumberStyles.AllowDecimalPoint);
            bool sawDigit = false;
            bool sawDot = false;
            for (; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (char.IsAsciiDigit(c))
                    sawDigit = true;
                else if (allowDecimal && c == '.' && !sawDot)
                    sawDot = true;
                else
                    return false;
            }
            return sawDigit;
        }

        private static readonly SpanParser<bool> s_parseBoolean = static (span, _) =>
        {
            if (XmlScalar.TryParseBoolean(XmlWhitespace.Trim(span), out bool value))
                return value;
            ThrowInvalidBooleanFormat();
            return false;
        };

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowInvalidBooleanFormat() =>
            throw new FormatException("The XML value is not a valid Boolean.");

        private T ReadQuotaScalar<T>(SpanParser<T> parser, NumberStyles styles)
        {
            XmlDictionaryReader input = _inner;
            if (input.NodeType != XmlNodeType.Element || input.IsEmptyElement || !input.CanReadValueChunk)
                return parser(ReadElementContentAsString(), styles);

            bool atRoot = input.Depth == _baseDepth;
            int limit = _maxStringLength;
            ClearAttributes();
            input.Read(); // On a non-empty start element.

            // Drain each plain text node to zero before advancing. A short
            // chunk need not be the last one, even on a dictionary reader.
            char[]? rented = null;
            int used = 0;
            try
            {
                XmlNodeType node = input.NodeType;
                while (node == XmlNodeType.Text && input.ValueType == typeof(string))
                {
                    rented ??= ArrayPool<char>.Shared.Rent(64);
                    int read;
                    while ((read = input.ReadValueChunk(rented, used, rented.Length - used)) != 0)
                    {
                        ChargeNumberChunk(read, ref limit);
                        used += read;
                        if (used >= rented.Length - 1)
                        {
                            // Always leave room for a surrogate pair on the next call.
                            char[] grown = ArrayPool<char>.Shared.Rent(rented.Length * 2);
                            rented.AsSpan(0, used).CopyTo(grown);
                            CoreXml.Internal.ZeroingArrayPool.Return(rented);
                            rented = grown;
                        }
                    }
                    input.Read();
                    node = input.NodeType;
                }

                if (node == XmlNodeType.EndElement)
                {
                    input.Read();
                    AfterElement(atRoot);
                    return parser(rented is null ? ReadOnlySpan<char>.Empty : rented.AsSpan(0, used), styles);
                }

                // Keep the dictionary reader's conversion of non-text values,
                // CDATA and the remaining mixed content. ReadEndElement still
                // rejects nested elements and advances beyond this scalar.
                string tail = node is XmlNodeType.EndElement or XmlNodeType.Element
                    ? string.Empty : input.ReadContentAsString();
                input.ReadEndElement();
                if (tail.Length != 0) ChargeNumberChunk(tail.Length, ref limit);
                AfterElement(atRoot);

                if (used == 0)
                    return parser(tail, styles);

                if (tail.Length != 0)
                {
                    int total = checked(used + tail.Length);
                    if (total > rented!.Length)
                    {
                        char[] grown = ArrayPool<char>.Shared.Rent(total);
                        rented.AsSpan(0, used).CopyTo(grown);
                        CoreXml.Internal.ZeroingArrayPool.Return(rented);
                        rented = grown;
                    }
                    tail.CopyTo(rented.AsSpan(used));
                    used = total;
                }
                return parser(rented!.AsSpan(0, used), styles);
            }
            finally
            {
                // This adapter can be reused across requests, including after errors.
                if (rented is not null)
                    CoreXml.Internal.ZeroingArrayPool.Return(rented);
            }
        }

        private void ChargeNumberChunk(int count, ref int remaining)
        {
            if (count > remaining) FailQuota("SOAP number exceeds the MaxStringContentLength quota.");
            remaining -= count;
            ChargeText(count);
        }

        public override int ReadElementContentAsInt()
        {
            if (_remainingText != long.MaxValue && !_eof)
                return ReadQuotaScalar(NumberParser<int>.Parse, NumberStyles.Integer);
            if (_eof) CoreWcfThrowHelper.ThrowReaderAtEof();
            bool atRoot = _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element;
            int result = _inner.ReadElementContentAsInt();
            AfterElement(atRoot);
            return result;
        }

        public override long ReadElementContentAsLong()
        {
            if (_remainingText != long.MaxValue && !_eof)
                return ReadQuotaScalar(NumberParser<long>.Parse, NumberStyles.Integer);
            if (_eof) CoreWcfThrowHelper.ThrowReaderAtEof();
            bool atRoot = _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element;
            long result = _inner.ReadElementContentAsLong();
            AfterElement(atRoot);
            return result;
        }

        public override bool ReadElementContentAsBoolean()
        {
            if (_remainingText != long.MaxValue && !_eof)
                return ReadQuotaScalar(s_parseBoolean, NumberStyles.None);
            if (_eof) CoreWcfThrowHelper.ThrowReaderAtEof();
            bool atRoot = _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element;
            bool result = _inner.ReadElementContentAsBoolean();
            AfterElement(atRoot);
            return result;
        }

        public override decimal ReadElementContentAsDecimal()
        {
            if (_remainingText != long.MaxValue && !_eof)
                return ReadQuotaScalar(NumberParser<decimal>.Parse, NumberStyles.Integer | NumberStyles.AllowDecimalPoint);
            if (_eof) CoreWcfThrowHelper.ThrowReaderAtEof();
            bool atRoot = _inner.Depth == _baseDepth && _inner.NodeType == XmlNodeType.Element;
            decimal result = _inner.ReadElementContentAsDecimal();
            AfterElement(atRoot);
            return result;
        }

        public override void Skip()
        {
            if (_eof) return;
            ClearAttributes();
            _inner.MoveToElement();
            bool atRoot = _inner.Depth == _baseDepth;
            // A stricter per-part depth limit also applies to ignored subtrees.
            if (_maxDepth < _inner.Quotas.MaxDepth && _inner.NodeType == XmlNodeType.Element && !_inner.IsEmptyElement)
            {
                int start = _inner.Depth;
                while (Read() && _inner.Depth > start) { }
                if (!_eof && _inner.NodeType == XmlNodeType.EndElement) Read();
                return;
            }
            _inner.Skip();
            AfterElement(atRoot);
        }

        public override bool Read()
        {
            if (_eof) return false;
            ClearAttributes();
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
            CheckNode();
            return true;
        }

        public override Task<bool> ReadAsync() => Task.FromResult(Read());
        public override ValueTask<bool> ReadAsync(CancellationToken cancellationToken) =>
            cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<bool>(cancellationToken) : new ValueTask<bool>(Read());

        public override string? LookupNamespace(string prefix) => _eof ? null : _inner.LookupNamespace(prefix);

        public override string? LookupPrefix(string namespaceName) =>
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
            public override string? Get(char[] array, int offset, int length) => null;
            public override string? Get(string array) => null;
        }
    }
}
