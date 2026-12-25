using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Runtime.CompilerServices;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

public static partial class XmlSerializer
{
    private partial struct StreamingDeserializer
    {
        // XSD xs:base64Binary incremental decoder for async streaming XmlSerializer deserialization
        // (materializes byte[] / Memory<byte> / ReadOnlyMemory<byte> and tracks nullable empty-element state).
        private struct StreamingBase64Decoder
        {
            private const int InitialCapacity = 4096;
            private byte[]? _outBuf;
            private int _outLen;
            private uint _carry; // up to 4 leftover Base64 ASCII bytes packed LSB-first
            private int _carryLen;
            private bool _sawPadding;
            private bool _sawAnyByte;

            public void Reset()
            {
                _outLen = 0;
                _carry = 0;
                _carryLen = 0;
                _sawPadding = false;
                _sawAnyByte = false;
            }

            public void MarkSawWhitespace() => _sawAnyByte = true;

            public void AppendUtf8(ReadOnlySpan<byte> span)
            {
                if (span.IsEmpty) return;
                _sawAnyByte = true;

                // A leading fragment must finish its four-symbol group before the
                // rest of this span can use the framework's bulk decoder.
                bool splitAtWhitespace = span.Length < 16;
                StackBuffer4<byte> quadStorage = default;
                Span<byte> quad = quadStorage.AsSpan();
                StackBuffer4<byte> decodedStorage = default;
                Span<byte> decoded = decodedStorage.AsSpan(3);
                while (!span.IsEmpty)
                {
                    if (span[0] <= ' ')
                    {
                        if (!Internal.Utf8XmlPrimitives.IsXmlSpace(span[0]))
                            ThrowHelper.ThrowInvalidBase64();
                        span = span[1..];
                        if (span.Length >= 16 && span[0] <= ' ' && span[1] <= ' ')
                        {
                            int next = Internal.XmlByteScan.IndexOfNonSpace(span);
                            if (next < 0) return;
                            span = span[next..];
                        }
                        continue;
                    }
                    if (_sawPadding)
                        ThrowHelper.ThrowInvalidBase64();

                    if (_carryLen == 0 && span.Length >= 4)
                    {
                        // Every Base64 symbol is greater than ASCII space.
                        int space = splitAtWhitespace ? span.IndexOfAnyInRange((byte)0, (byte)' ') : -1;
                        int aligned = (space < 0 ? span.Length : space) & ~3;
                        if (aligned != 0)
                        {
                            int needed = Base64.GetMaxDecodedFromUtf8Length(aligned);
                            int available = (_outBuf?.Length ?? InitialCapacity) - _outLen;
                            // A padded or wrapped final block can fit exactly in the
                            // current rental even when its raw upper bound does not.
                            if (needed > available && available > 0 &&
                                (span[aligned - 1] == '=' || span[aligned - 1] <= ' ') &&
                                Base64.IsValid(span[..aligned], out int exact))
                                needed = exact;
                            EnsureCapacity(_outLen + needed);
                            OperationStatus status = Base64.DecodeFromUtf8(
                                span[..aligned], _outBuf.AsSpan(_outLen), out int consumed, out int written, isFinalBlock: true);
                            if (status != OperationStatus.Done || consumed != aligned)
                            {
                                // The consumed count on failure can include part of a
                                // group interrupted by whitespace. Commit nothing and
                                // retry at complete, whitespace-free group boundaries.
                                if (splitAtWhitespace) ThrowHelper.ThrowInvalidBase64();
                                splitAtWhitespace = true;
                                continue;
                            }
                            // Only a padded group produces fewer than three bytes.
                            _sawPadding = written % 3 != 0;
                            _outLen += written;
                            span = span[consumed..];
                            continue;
                        }
                    }

                    byte b = span[0];
                    span = span[1..];
                    _carry |= (uint)b << (_carryLen * 8);
                    _carryLen++;
                    if (_carryLen == 4)
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(quad, _carry);
                        _carry = 0;
                        _carryLen = 0;
                        OperationStatus st = Base64.DecodeFromUtf8(quad, decoded, out int c4, out int w4, isFinalBlock: true);
                        if (st != OperationStatus.Done || c4 != 4)
                            ThrowHelper.ThrowInvalidBase64();
                        if (quad[3] == (byte)'=')
                            _sawPadding = true;
                        EnsureCapacity(_outLen + w4);
                        decoded[..w4].CopyTo(_outBuf.AsSpan(_outLen));
                        _outLen += w4;
                    }
                }
            }

            public readonly object? Finish(Type targetType, bool allowNullOnEmpty)
            {
                if (_carryLen != 0)
                    ThrowHelper.ThrowInvalidBase64();
                if (!_sawAnyByte && allowNullOnEmpty && Nullable.GetUnderlyingType(targetType) is not null)
                    return null;
                byte[] result;
                if (_outLen == 0)
                {
                    result = [];
                }
                else
                {
                    result = _outBuf.AsSpan(0, _outLen).ToArray();
                }
                Type actual = Nullable.GetUnderlyingType(targetType) ?? targetType;
                if (actual == typeof(byte[])) return result;
                if (actual == typeof(Memory<byte>)) return new Memory<byte>(result);
                if (actual == typeof(ReadOnlyMemory<byte>)) return new ReadOnlyMemory<byte>(result);
                ThrowHelper.ThrowNotSupportedException($"'{targetType}' is not a binary scalar type.");
                return null;
            }

            private void EnsureCapacity(int required)
            {
                if (_outBuf is not null && _outBuf.Length >= required) return;
                int newSize = _outBuf is null ? Math.Max(InitialCapacity, required) : Math.Max(_outBuf.Length * 2, required);
                byte[] next = ArrayPool<byte>.Shared.Rent(newSize);
                if (_outBuf is not null)
                {
                    if (_outLen > 0) _outBuf.AsSpan(0, _outLen).CopyTo(next);
                    ArrayPool<byte>.Shared.Return(_outBuf, clearArray: true);
                }
                _outBuf = next;
            }

            public void Dispose()
            {
                if (_outBuf is not null)
                {
                    ArrayPool<byte>.Shared.Return(_outBuf, clearArray: true);
                    _outBuf = null;
                }
                _outLen = 0;
            }
        }

        private static object ParseScalarUtf8(ReadOnlySpan<byte> utf8, Type targetType)
        {
            Type actual = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (actual == typeof(string))
                return utf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(utf8);

            ReadOnlySpan<byte> trimmed = Internal.Utf8XmlPrimitives.TrimXmlSpace(utf8);
            if (actual == typeof(bool))
            {
                if (XmlScalar.TryParseBoolean(trimmed, out bool bv))
                    return bv ? s_boxedTrue : s_boxedFalse;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(int))
            {
                if (Utf8Parser.TryParse(trimmed, out int iv, out int consumed) && consumed == trimmed.Length)
                    return iv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(long))
            {
                if (Utf8Parser.TryParse(trimmed, out long lv, out int consumed) && consumed == trimmed.Length)
                    return lv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(decimal))
            {
                if (XmlScalar.TryParseDecimal(trimmed, out decimal dv))
                    return dv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(uint))
            {
                if (!trimmed.IsEmpty && (uint)(trimmed[0] - (byte)'0') <= 9 &&
                    Utf8Parser.TryParse(trimmed, out uint uv, out int consumed) && consumed == trimmed.Length)
                    return uv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(ulong))
            {
                if (!trimmed.IsEmpty && (uint)(trimmed[0] - (byte)'0') <= 9 &&
                    Utf8Parser.TryParse(trimmed, out ulong ulv, out int consumed) && consumed == trimmed.Length)
                    return ulv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(short))
            {
                if (Utf8Parser.TryParse(trimmed, out short sv, out int consumed) && consumed == trimmed.Length)
                    return sv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(ushort))
            {
                if (!trimmed.IsEmpty && (uint)(trimmed[0] - (byte)'0') <= 9 &&
                    Utf8Parser.TryParse(trimmed, out ushort usv, out int consumed) && consumed == trimmed.Length)
                    return usv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(byte))
            {
                if (!trimmed.IsEmpty && (uint)(trimmed[0] - (byte)'0') <= 9 &&
                    Utf8Parser.TryParse(trimmed, out byte bv, out int consumed) && consumed == trimmed.Length)
                    return bv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(sbyte))
            {
                if (Utf8Parser.TryParse(trimmed, out sbyte sbv, out int consumed) && consumed == trimmed.Length)
                    return sbv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(double))
            {
                if (XmlScalar.TryParseDouble(trimmed, out double dv))
                    return dv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(float))
            {
                if (XmlScalar.TryParseSingle(trimmed, out float fv))
                    return fv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(DateTime))
            {
                if (ScalarCalendar.TryParseDateTimeUtf8(trimmed, out DateTime dt))
                    return dt;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(DateTimeOffset))
            {
                if (ScalarCalendar.TryParseDateTimeOffsetUtf8(trimmed, out DateTimeOffset dto))
                    return dto;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(DateOnly))
            {
                if (XmlScalar.TryParseDateOnly(trimmed, out DateOnly dOnly))
                    return dOnly;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(TimeOnly))
            {
                if (ScalarCalendar.TryParseTimeOnlyUtf8(trimmed, out TimeOnly tOnly))
                    return tOnly;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(TimeSpan))
            {
                if (ScalarDuration.TryParseUtf8(trimmed, out TimeSpan ts))
                    return ts;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual == typeof(Guid))
            {
                if (trimmed.Length == 36 && Utf8Parser.TryParse(trimmed, out Guid gv, out int consumed) && consumed == 36)
                    return gv;
                return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
            }
            if (actual.IsEnum && Scalar.TryParseEnumUtf8(utf8, actual, out object? enumVal))
                return enumVal;
            return Scalar.Parse(Encoding.UTF8.GetString(utf8), targetType);
        }

        private static bool ParseBooleanUtf8(ReadOnlySpan<byte> utf8)
        {
            ReadOnlySpan<byte> trimmed = Internal.Utf8XmlPrimitives.TrimXmlSpace(utf8);
            if (XmlScalar.TryParseBoolean(trimmed, out bool value))
                return value;
            return Scalar.ParseBoolean(Encoding.UTF8.GetString(utf8));
        }

        private static bool IsXmlWhitespaceOrEmptyUtf8(ref Utf8XmlReader reader)
        {
            if (!reader.ValueIsEscaped)
            {
                if (!reader.HasValueSequence)
                    return Internal.XmlByteScan.IndexOfNonSpace(reader.ValueSpan) < 0;
                foreach (ReadOnlyMemory<byte> seg in reader.ValueSequence)
                {
                    if (Internal.XmlByteScan.IndexOfNonSpace(seg.Span) >= 0) return false;
                }
                return true;
            }
            return IsXmlWhitespaceOrEmpty(reader.GetString());
        }

        private readonly void RejectAlternativeDiscriminator()
        {
            if (_options.TypeDiscriminatorAttribute is not { } custom) return;
            if (TryFindAttributeUtf8("type"u8, s_xsiUtf8, out _) ||
                (custom is not { Name: "type", Namespace: XmlTypeInfo.DiscriminatorNamespace } &&
                 TryFindAttributeUtf8("type"u8, s_discriminatorNsUtf8, out _)))
                ThrowHelper.ThrowXmlProcessingException("The element carries a different discriminator than the configured attribute.");
        }

        private readonly XmlTypeInfo ResolveStreamingDiscriminator(XmlTypeInfo polyInfo, string token, string elemNs)
        {
            if (token.Length == 0 || polyInfo.DerivedTypes is null)
                ThrowHelper.ThrowXmlProcessingException("Unknown root discriminator.");
            if (!_options.UseXsiTypeDiscriminator)
            {
                Internal.XmlNameValidation.VerifyFourthEditionNCName(token);
                if (!polyInfo.DerivedTypes.TryGetValue(token, out XmlTypeInfo? selected))
                    ThrowHelper.ThrowXmlProcessingException("Unknown root discriminator.");
                return selected!;
            }
            string local = token;
            string? ns = null;
            int colon = token.IndexOf(':', StringComparison.Ordinal);
            if (colon >= 0)
            {
                if (colon == 0 || colon == token.Length - 1)
                    ThrowHelper.ThrowXmlProcessingException("Unknown root discriminator.");
                string prefix = token[..colon];
                local = token[(colon + 1)..];
                Internal.XmlNameValidation.VerifyFourthEditionNCName(prefix);
                Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
                ns = TryLookupNamespace(prefix) ?? throw new XmlProcessingException("Unknown root discriminator.");
            }
            else
            {
                Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
            }
            if (polyInfo.DerivedTypes.TryGetValue(local, out XmlTypeInfo? derived) &&
                (ns is null || derived.RootName.Namespace.Length == 0 ||
                 string.Equals(ns, derived.RootName.Namespace, StringComparison.Ordinal) ||
                 string.Equals(ns, elemNs, StringComparison.Ordinal)))
                return derived;
            XmlTypeInfo baseInfo = polyInfo.PolymorphicBase!;
            if (!baseInfo.Type.IsAbstract && string.Equals(local, baseInfo.RootName.Name, StringComparison.Ordinal) &&
                (ns is null || baseInfo.RootName.Namespace.Length == 0 ||
                 string.Equals(ns, baseInfo.RootName.Namespace, StringComparison.Ordinal) ||
                 string.Equals(ns, elemNs, StringComparison.Ordinal)))
                return baseInfo;
            ThrowHelper.ThrowXmlProcessingException("Unknown root discriminator.");
            return null!;
        }

        private readonly bool MatchesStreamingExpandedDiscriminator(string token, XmlExpandedName target, string elemNs)
        {
            if (token.Length == 0) return false;
            string local = token;
            string? ns = null;
            int colon = token.IndexOf(':', StringComparison.Ordinal);
            if (colon >= 0)
            {
                if (colon == 0 || colon == token.Length - 1) return false;
                string prefix = token[..colon];
                local = token[(colon + 1)..];
                Internal.XmlNameValidation.VerifyFourthEditionNCName(prefix);
                Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
                ns = TryLookupNamespace(prefix);
                if (ns is null) return false;
            }
            else
            {
                Internal.XmlNameValidation.VerifyFourthEditionNCName(local);
            }
            return string.Equals(local, target.Name, StringComparison.Ordinal) &&
                   (ns is null || target.Namespace.Length == 0 ||
                    string.Equals(ns, target.Namespace, StringComparison.Ordinal) ||
                    string.Equals(ns, elemNs, StringComparison.Ordinal));
        }

        private readonly string? TryLookupNamespace(string prefix)
        {
            if (prefix.Length == 0)
            {
                if (_nsPrefixIndex.TryGetValue(string.Empty, out int defaultIdx))
                {
                    byte[] uri = _nsBindings[defaultIdx].UriUtf8;
                    return uri.Length == 0 ? string.Empty : Encoding.UTF8.GetString(uri);
                }
                return string.Empty;
            }
            if (string.Equals(prefix, "xml", StringComparison.Ordinal))
                return XmlNamespace;
            if (_nsPrefixIndex.TryGetValue(prefix, out int idx))
            {
                byte[] uri = _nsBindings[idx].UriUtf8;
                return uri.Length == 0 ? string.Empty : Encoding.UTF8.GetString(uri);
            }
            return null;
        }

        private readonly object ParseQualifiedNameStreaming(string lexical, Type targetType)
        {
            if (!TrySplitQualifiedName(lexical, _options.XmlEdition, out bool isEmpty, out string? prefix, out string local, out string? error))
            {
                ThrowHelper.ThrowXmlProcessingException(error!);
            }
            Type actualType = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (isEmpty)
            {
                return actualType == typeof(XmlExpandedName) ? Scalar.EmptyExpandedName : System.Xml.XmlQualifiedName.Empty;
            }
            string ns;
            if (prefix is not null)
            {
                string? resolved = TryLookupNamespace(prefix);
                if (string.IsNullOrEmpty(resolved))
                {
                    ThrowHelper.ThrowXmlProcessingException($"Undeclared XML namespace prefix '{prefix}' in qualified name '{prefix}:{local}'.");
                }
                ns = resolved!;
            }
            else
            {
                ns = TryLookupNamespace(string.Empty) ?? string.Empty;
            }
            return actualType == typeof(XmlExpandedName)
                ? new XmlExpandedName(local, ns)
                : new System.Xml.XmlQualifiedName(local, ns);
        }

        private readonly void ValidateSimpleAttributes(bool allowKey, bool allowNil)
        {
            ReadOnlySpan<byte> scratch = _tagScratch;
            for (int i = 0; i < _pendingAttrs.Count; i++)
            {
                PendingAttrSlice attr = _pendingAttrs[i];
                if (attr.IsXmlns) continue;
                ReadOnlySpan<byte> attrNs = attr.PrefixLen == 0
                    ? ReadOnlySpan<byte>.Empty
                    : ResolveAttributeNamespaceUtf8(scratch.Slice(attr.PrefixOff, attr.PrefixLen));
                ReadOnlySpan<byte> attrLocal = scratch.Slice(attr.LocalOff, attr.LocalLen);
                if (attrNs.Length == s_xsiUtf8.Length && attrNs.SequenceEqual(s_xsiUtf8) && attrLocal.SequenceEqual("nil"u8))
                {
                    if (!allowNil)
                        ThrowHelper.ThrowXmlProcessingException("The xsi:nil attribute is not supported on this element.");
                    continue;
                }
                if (allowKey && attrNs.IsEmpty && attrLocal.SequenceEqual("key"u8))
                    continue;
                if (_options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
                    ThrowHelper.ThrowXmlProcessingException($"Unmapped XML member '{{{Encoding.UTF8.GetString(attrNs)}}}{Encoding.UTF8.GetString(attrLocal)}'.");
            }
        }

        private readonly void ValidateAttributesAndPrefixes(ReadOnlySpan<byte> scratch)
        {
            int count = _pendingAttrs.Count;
            if (count == 1)
            {
                PendingAttrSlice a = _pendingAttrs[0];
                if (!a.IsXmlns && a.PrefixLen > 0)
                    _ = ResolveAttributeNamespaceUtf8(scratch.Slice(a.PrefixOff, a.PrefixLen));
                return;
            }

            _resolvedAttrs.Clear();
            for (int i = 0; i < count; i++)
            {
                PendingAttrSlice attr = _pendingAttrs[i];
                if (attr.IsXmlns) continue;
                byte[] nsUri = attr.PrefixLen == 0
                    ? []
                    : ResolveAttributeNamespaceUtf8(scratch.Slice(attr.PrefixOff, attr.PrefixLen));
                _resolvedAttrs.Add((nsUri, i));
            }

            int ordinaryCount = _resolvedAttrs.Count;
            if (ordinaryCount <= 1)
                return;

            if (ordinaryCount <= 16)
            {
                for (int i = 0; i < ordinaryCount; i++)
                {
                    (byte[] aNs, int aIdx) = _resolvedAttrs[i];
                    PendingAttrSlice a = _pendingAttrs[aIdx];
                    ReadOnlySpan<byte> aLocal = scratch.Slice(a.LocalOff, a.LocalLen);
                    for (int j = i + 1; j < ordinaryCount; j++)
                    {
                        (byte[] bNs, int bIdx) = _resolvedAttrs[j];
                        PendingAttrSlice b = _pendingAttrs[bIdx];
                        if (aLocal.Length == b.LocalLen && aNs.Length == bNs.Length &&
                            aLocal.SequenceEqual(scratch.Slice(b.LocalOff, b.LocalLen)) &&
                            aNs.AsSpan().SequenceEqual(bNs))
                        {
                            ThrowHelper.ThrowXmlProcessingException($"Duplicate expanded attribute '{{{Encoding.UTF8.GetString(aNs)}}}{Encoding.UTF8.GetString(aLocal)}'.");
                        }
                    }
                }
                return;
            }

            HashSet<(string Ns, string Local)> dupSet = _workspace.DuplicateAttributeSet ??= new HashSet<(string Ns, string Local)>();
            dupSet.Clear();
            for (int i = 0; i < ordinaryCount; i++)
            {
                (byte[] nsBytes, int idx) = _resolvedAttrs[i];
                PendingAttrSlice a = _pendingAttrs[idx];
                string ns = nsBytes.Length == 0 ? string.Empty : Encoding.UTF8.GetString(nsBytes);
                string local = Encoding.UTF8.GetString(scratch.Slice(a.LocalOff, a.LocalLen));
                if (!dupSet.Add((ns, local)))
                    ThrowHelper.ThrowXmlProcessingException($"Duplicate expanded attribute '{{{ns}}}{local}'.");
            }
        }

        private readonly bool TryFindAttributeUtf8(ReadOnlySpan<byte> localNameUtf8, ReadOnlySpan<byte> nsUriUtf8, out ReadOnlySpan<byte> valueUtf8)
        {
            ReadOnlySpan<byte> scratch = _tagScratch;
            for (int i = 0; i < _pendingAttrs.Count; i++)
            {
                PendingAttrSlice attr = _pendingAttrs[i];
                if (attr.IsXmlns) continue;
                if (attr.LocalLen == localNameUtf8.Length &&
                    scratch.Slice(attr.LocalOff, attr.LocalLen).SequenceEqual(localNameUtf8))
                {
                    ReadOnlySpan<byte> attrNs = attr.PrefixLen == 0
                        ? ReadOnlySpan<byte>.Empty
                        : ResolveAttributeNamespaceUtf8(scratch.Slice(attr.PrefixOff, attr.PrefixLen));
                    if (attrNs.SequenceEqual(nsUriUtf8))
                    {
                        valueUtf8 = scratch.Slice(attr.ValOff, attr.ValLen);
                        return true;
                    }
                }
            }
            valueUtf8 = default;
            return false;
        }

        private readonly void PushPrefixBinding(ReadOnlySpan<byte> prefixUtf8, byte[] prefixBytes, byte[] uriBytes)
        {
            int newIndex = _nsBindings.Count;
            char[]? rented = prefixUtf8.Length > 256 ? ArrayPool<char>.Shared.Rent(prefixUtf8.Length) : null;
            StackBuffer256<char> charsStorage = default;
            Span<char> chars = rented is not null ? rented : charsStorage.AsSpan();
            try
            {
                int written = Encoding.UTF8.GetChars(prefixUtf8, chars);
                var lookup = _nsPrefixIndex.GetAlternateLookup<ReadOnlySpan<char>>();
                ReadOnlySpan<char> key = chars[..written];
                int prevIndex = lookup.TryGetValue(key, out int existingIdx) ? existingIdx : -1;
                _nsBindings.Add((prefixBytes, uriBytes, prevIndex));
                lookup[key] = newIndex;
            }
            finally
            {
                if (rented is not null)
                    ArrayPool<char>.Shared.Return(rented, clearArray: true);
            }
        }

        private readonly void PopNamespaceBindings(int watermark)
        {
            if (_nsBindings.Count <= watermark) return;
            PopNamespaceBindingsCore(watermark);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private readonly void PopNamespaceBindingsCore(int watermark)
        {
            StackBuffer256<char> stackCharsStorage = default;
            Span<char> stackChars = stackCharsStorage.AsSpan();
            var lookup = _nsPrefixIndex.GetAlternateLookup<ReadOnlySpan<char>>();
            for (int i = _nsBindings.Count - 1; i >= watermark; i--)
            {
                (byte[] prefixUtf8, _, int prevIndex) = _nsBindings[i];
                if (prefixUtf8.Length == 0)
                {
                    if (prevIndex < 0) _nsPrefixIndex.Remove(string.Empty);
                    else _nsPrefixIndex[string.Empty] = prevIndex;
                    continue;
                }

                char[]? rented = prefixUtf8.Length > 256 ? ArrayPool<char>.Shared.Rent(prefixUtf8.Length) : null;
                Span<char> chars = rented is not null ? rented : stackChars;
                try
                {
                    int written = Encoding.UTF8.GetChars(prefixUtf8, chars);
                    ReadOnlySpan<char> key = chars[..written];
                    if (prevIndex < 0) lookup.Remove(key);
                    else lookup[key] = prevIndex;
                }
                finally
                {
                    if (rented is not null)
                        ArrayPool<char>.Shared.Return(rented, clearArray: true);
                }
            }
            _nsBindings.RemoveRange(watermark, _nsBindings.Count - watermark);
        }

        private readonly bool TryLookupBindingIndex(ReadOnlySpan<byte> prefixUtf8, out int index)
        {
            if (prefixUtf8.IsEmpty)
                return _nsPrefixIndex.TryGetValue(string.Empty, out index);

            return TryLookupNonEmptyBindingIndex(prefixUtf8, out index);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private readonly bool TryLookupNonEmptyBindingIndex(ReadOnlySpan<byte> prefixUtf8, out int index)
        {
            char[]? rented = prefixUtf8.Length > 256 ? ArrayPool<char>.Shared.Rent(prefixUtf8.Length) : null;
            StackBuffer256<char> charsStorage = default;
            Span<char> chars = rented is not null ? rented : charsStorage.AsSpan();
            try
            {
                int written = Encoding.UTF8.GetChars(prefixUtf8, chars);
                return _nsPrefixIndex.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(chars[..written], out index);
            }
            finally
            {
                if (rented is not null)
                    ArrayPool<char>.Shared.Return(rented, clearArray: true);
            }
        }

        private readonly byte[] ResolveElementNamespaceUtf8(ReadOnlySpan<byte> prefixUtf8)
        {
            if (prefixUtf8.IsEmpty)
                return _nsPrefixIndex.TryGetValue(string.Empty, out int defaultIdx) ? _nsBindings[defaultIdx].UriUtf8 : [];
            if (prefixUtf8.Length == 3 && prefixUtf8.SequenceEqual("xml"u8))
                return s_xmlNamespaceUtf8;
            if (TryLookupBindingIndex(prefixUtf8, out int idx))
            {
                byte[] uri = _nsBindings[idx].UriUtf8;
                if (_options.IsXml11 && uri.Length == 0)
                    ThrowHelper.ThrowXmlProcessingException($"Unrecognized namespace prefix: '{Encoding.UTF8.GetString(prefixUtf8)}'.");
                return uri;
            }
            ThrowHelper.ThrowXmlProcessingException($"Unrecognized namespace prefix: '{Encoding.UTF8.GetString(prefixUtf8)}'.");
            return [];
        }

        private readonly byte[] ResolveAttributeNamespaceUtf8(ReadOnlySpan<byte> prefixUtf8)
        {
            if (prefixUtf8.IsEmpty) return [];
            if (prefixUtf8.Length == 3 && prefixUtf8.SequenceEqual("xml"u8))
                return s_xmlNamespaceUtf8;
            if (prefixUtf8.Length == 5 && prefixUtf8.SequenceEqual("xmlns"u8))
                return s_xmlnsUtf8;
            if (TryLookupBindingIndex(prefixUtf8, out int idx))
            {
                byte[] uri = _nsBindings[idx].UriUtf8;
                if (_options.IsXml11 && uri.Length == 0)
                    ThrowHelper.ThrowXmlProcessingException($"Unrecognized namespace prefix: '{Encoding.UTF8.GetString(prefixUtf8)}'.");
                return uri;
            }
            ThrowHelper.ThrowXmlProcessingException($"Unrecognized namespace prefix: '{Encoding.UTF8.GetString(prefixUtf8)}'.");
            return [];
        }

        private readonly string FormatPendingFullName() =>
            Encoding.UTF8.GetString(_tagScratch, 0, PendingLocalOffset + _pendingLocalLen);

        private readonly string FormatAttrFullName(PendingAttrSlice attr)
        {
            string local = Encoding.UTF8.GetString(_tagScratch, attr.LocalOff, attr.LocalLen);
            if (attr.PrefixLen == 0) return local;
            return $"{Encoding.UTF8.GetString(_tagScratch, attr.PrefixOff, attr.PrefixLen)}:{local}";
        }
    }
}
