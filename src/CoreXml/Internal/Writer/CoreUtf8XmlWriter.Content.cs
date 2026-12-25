using System.Text;
using CoreXml.Internal;

namespace CoreXml.Internal.Writer;

internal sealed partial class CoreUtf8XmlWriter
{
    internal void WriteValidatedAscii(ReadOnlySpan<byte> ascii)
    {
        if (_busy) _failed = true;
        if (_closed || _failed)
            ThrowHelper.ThrowWriterClosedOrFaulted();
        _busy = true;
        try
        {
            if (_completed) ThrowHelper.ThrowDocumentComplete();
            if (_base64Active)
            {
                if (_settings is not null) SettleBase64();
                else ThrowHelper.ThrowBase64ContentRestricted();
            }
            if (_attribute is not null) ThrowHelper.ThrowInvalidOperationException("Unexpected validated ASCII write during an open attribute.");
            _writer.TextValidatedAscii(ascii);
            _startOpen = false;
            _state = CoreXmlWriteState.Content;
            if (_failed) ThrowHelper.ThrowSinkReentered();
        }
        catch { _failed = true; ClearAttribute(); _contexts?.Clear(); _contextsActive = false; throw; }
        finally { _busy = false; }
    }

    internal bool CanWriteRawUnqualifiedChildContent(int additionalLevels) =>
        _namespaceAware && !_busy && !_xml11 && !_asyncStage && !_namespacesActive && !_base64Active &&
        _attribute is null && !_closed && !_failed && !_completed &&
        _depth > 0 && (_startOpen || _state == CoreXmlWriteState.Content) &&
        _writer.SpaceBeforeEmptyClose && _maxAttributes >= 2 && _maxNameLength >= 9 &&
        _depth + additionalLevels < _writer.MaxDepth && _maxDocumentBytes == long.MaxValue;

    internal void CommitRawValidatedChildContent(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty) return;
        if (_busy) _failed = true;
        if (_closed || _failed)
            ThrowHelper.ThrowWriterClosedOrFaulted();
        _busy = true;
        try
        {
            if (_completed) ThrowHelper.ThrowDocumentComplete();
            _writer.WriteValidatedRawContent(payload);
            _startOpen = false;
            _state = CoreXmlWriteState.Content;
            if (_failed) ThrowHelper.ThrowSinkReentered();
        }
        catch { _failed = true; ClearAttribute(); _contexts?.Clear(); _contextsActive = false; throw; }
        finally { _busy = false; }
    }

    internal bool TryWriteSimpleElementNodeContent(Nodes.XmlElementNode root)
    {
        if (_busy || _fourthEdition || _xml11 || _asyncStage || _namespacesActive || _base64Active || _attribute is not null || _closed || _failed || _completed || !_startOpen)
            return false;

        long remainingBytes = _maxDocumentBytes - _writer.BytesWritten;
        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init);
        try
        {
            if (!root.TrySerializeSimpleNoNamespaceContent(_writer.MaxDepth - _depth, _maxNameLength, _maxAttributes, remainingBytes, _writer.SpaceBeforeEmptyClose, ref sb))
                return false;

            root.WriteSimpleUnqualifiedAttributes(this);
            if (!root.HasChildren) return true;

            ReadOnlySpan<byte> payload = sb.WrittenSpan;
            if (_busy) _failed = true;
            if (_closed || _failed)
                ThrowHelper.ThrowWriterClosedOrFaulted();
            _busy = true;
            try
            {
                _writer.WriteValidatedRawContent(payload);
                _startOpen = false;
                _state = CoreXmlWriteState.Content;
                if (_failed) ThrowHelper.ThrowSinkReentered();
            }
            catch { _failed = true; ClearAttribute(); _contexts?.Clear(); _contextsActive = false; throw; }
            finally { _busy = false; }
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    private void Text(string? text)
    {
        text ??= string.Empty;
        if (_attribute is not null)
        {
            Reserve(text.Length);
            if (_asyncStage && _declarationPrefix is not null) ChargeUriWork(text.Length);
            if (_value is { Length: > 0 })
                _value.Append(text);
            else if (_attributeValue is null || _attributeValue.Length == 0)
                _attributeValue = text;
            else if (text.Length != 0)
            {
                (_value ??= new StringBuilder()).Append(_attributeValue).Append(text);
                _attributeValue = null;
            }
        }
        else
        {
            _writer.Text(text);
            _startOpen = false;
            _state = CoreXmlWriteState.Content;
        }
    }

    private void TextSpan(ReadOnlySpan<char> text)
    {
        if (_attribute is not null)
        {
            Reserve(text.Length);
            if (_asyncStage && _declarationPrefix is not null) ChargeUriWork(text.Length);
            if (text.IsEmpty)
            {
                if (_attributeValue is null && (_value is null || _value.Length == 0))
                    _attributeValue = string.Empty;
                return;
            }
            if (_value is { Length: > 0 })
                _value.Append(text);
            else if (_attributeValue is { Length: > 0 })
            {
                (_value ??= new StringBuilder()).Append(_attributeValue).Append(text);
                _attributeValue = null;
            }
            else
            {
                _attributeValue = null;
                (_value ??= new StringBuilder()).Append(text);
            }
        }
        else
        {
            _writer.Text(text);
            _startOpen = false;
            _state = CoreXmlWriteState.Content;
        }
    }

    public override void WriteString(string? text) => Run(text, static (writer, value) => writer.Text(value));
    internal void WriteStringSegment(string text, int index, int count) => Run((text, index, count), static (writer, args) => writer.TextSpan(args.text.AsSpan(args.index, args.count)));
    public override void WriteChars(char[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) => writer.WriteCharsCore(args.buffer, args.index, args.count));

    private void WriteCharsCore(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        if (count > _maxDocumentBytes || (_attribute is not null && count > _maxStagedCharacters - _stagedCharacters))
            ThrowHelper.ThrowInvalidOperationException("Character buffer exceeds the document or staging quota.");
        TextSpan(buffer.AsSpan(index, count));
    }

    public override void WriteWhitespace(string? ws) => Run(ws, static (writer, value) => writer.WriteWhitespaceCore(value));

    private void WriteWhitespaceCore(string? ws)
    {
        ws ??= string.Empty;
        if (_documentOperations && _depth == 0 && _attribute is null)
        {
            // Native ordinary whitespace accepts null/empty without emitting bytes.
            // Keep the experimental constructor's nonempty document-whitespace contract.
            if (_settings is null || ws.Length != 0)
                _writer.DocumentWhitespace(ws);
            AfterLexical();
            return;
        }
        if (_asyncStage && _attribute is not null) CheckStaging(ws.Length);
        if (XmlCharacterScan.IndexOfNonSpace(ws) >= 0)
            ThrowHelper.ThrowArgumentException("XML whitespace required.", nameof(ws));
        Text(ws);
    }

    private void AfterLexical()
    {
        _startOpen = false;
        // A balanced private root leaves Content; epilog events must not return to Prolog.
        if (_settings is not null && _state == CoreXmlWriteState.Content) return;
        _state = _depth == 0 ? CoreXmlWriteState.Prolog : CoreXmlWriteState.Content;
    }

    private void Lexical<TState>(TState state, Action<CoreUtf8XmlWriter, TState> action) =>
        Run((state, action), static (writer, args) =>
        {
            writer.NoAttribute();
            args.action(writer, args.state);
            writer.AfterLexical();
        });

    public override void WriteComment(string? text) => Lexical(text, static (writer, value) =>
    {
        if (writer._settings is not null) writer._writer.Comment(value ?? string.Empty, allowCarriageReturn: true);
        else writer._writer.Comment(value ?? string.Empty);
    });

    public override void WriteCData(string? text) => Lexical(text, static (writer, value) =>
    {
        bool allowCr = writer._settings is not null;
        if (writer._splitCDataSections)
        {
            if (allowCr) writer._writer.CDataSections(value ?? string.Empty, allowCarriageReturn: true);
            else writer._writer.CDataSections(value ?? string.Empty);
        }
        else
        {
            if (allowCr) writer._writer.CData(value ?? string.Empty, allowCarriageReturn: true);
            else writer._writer.CData(value ?? string.Empty);
        }
    });

    public override void WriteProcessingInstruction(string name, string? text) => Lexical((name, text), static (writer, args) =>
    {
        if (writer._settings is not null)
        {
            if (string.Equals(args.name, "xml", StringComparison.Ordinal))
            {
                writer.WriteXmlDeclarationProcessingInstruction(args.text);
                return;
            }
            writer.Name(null, args.name, null, false);
            writer._writer.ProcessingInstruction(args.name, args.text ?? string.Empty, allowCarriageReturn: true, allowLeadingWhitespace: true);
        }
        else
        {
            writer.Name(null, args.name, null, false);
            writer._writer.ProcessingInstruction(args.name, args.text ?? string.Empty);
        }
    });

    private void WriteXmlDeclarationProcessingInstruction(string? text)
    {
        if (_state != CoreXmlWriteState.Start)
            ThrowHelper.ThrowArgumentException("Cannot write XML declaration. WriteStartDocument method has already written it.", nameof(text));
        if (text is null)
            ThrowHelper.ThrowArgumentException("Invalid XML declaration.", nameof(text));
        ReadOnlySpan<char> span = text.AsSpan();
        Utf8XmlWriter.ValidateCharacters(span);
        static bool IsSpace(char c) => c is ' ' or '\t' or '\r' or '\n';
        static ReadOnlySpan<char> SkipSpace(ReadOnlySpan<char> s)
        {
            int i = 0;
            while (i < s.Length && IsSpace(s[i])) i++;
            return s[i..];
        }
        static bool TryReadField(ref ReadOnlySpan<char> s, string fieldName, out ReadOnlySpan<char> value, out string? error)
        {
            value = default;
            if (!s.StartsWith(fieldName.AsSpan(), StringComparison.Ordinal))
            {
                error = "Invalid XML declaration field.";
                return false;
            }
            s = SkipSpace(s[fieldName.Length..]);
            if (s.IsEmpty || s[0] != '=')
            {
                error = "Expected '=' in XML declaration.";
                return false;
            }
            s = SkipSpace(s[1..]);
            if (s.IsEmpty || (s[0] != '\'' && s[0] != '"'))
            {
                error = "Expected quoted value in XML declaration.";
                return false;
            }
            char quote = s[0];
            s = s[1..];
            int close = s.IndexOf(quote);
            if (close < 0)
            {
                error = "Unterminated XML declaration value.";
                return false;
            }
            value = s[..close];
            s = s[(close + 1)..];
            error = null;
            return true;
        }
        span = SkipSpace(span);
        if (!TryReadField(ref span, "version", out ReadOnlySpan<char> version, out string? fieldError))
            ThrowHelper.ThrowArgumentException(fieldError, nameof(text));
        if (_xml11)
        {
            if (!(version is "1.1"))
                ThrowHelper.ThrowArgumentException("Invalid XML 1.1 declaration version.", nameof(text));
        }
        else if (_fourthEdition ? !(version is "1.0") :
            version.Length < 3 || version[0] != '1' || version[1] != '.' ||
            version[2..].ContainsAnyExceptInRange('0', '9'))
            ThrowHelper.ThrowArgumentException("Invalid XML declaration version.", nameof(text));
        bool hasEncoding = false;
        bool? standalone = null;
        if (!span.IsEmpty)
        {
            if (!IsSpace(span[0]))
                ThrowHelper.ThrowArgumentException("Expected whitespace in XML declaration.", nameof(text));
            span = SkipSpace(span);
            if (!span.IsEmpty && span[0] == 'e')
            {
                if (!TryReadField(ref span, "encoding", out ReadOnlySpan<char> encoding, out fieldError))
                    ThrowHelper.ThrowArgumentException(fieldError, nameof(text));
                if (encoding.Length == 0 || !char.IsAsciiLetter(encoding[0]))
                    ThrowHelper.ThrowArgumentException("Invalid XML declaration encoding.", nameof(text));
                foreach (char ch in encoding)
                    if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-'))
                        ThrowHelper.ThrowArgumentException("Invalid XML declaration encoding.", nameof(text));
                hasEncoding = true;
                if (!span.IsEmpty)
                {
                    if (!IsSpace(span[0]))
                        ThrowHelper.ThrowArgumentException("Expected whitespace in XML declaration.", nameof(text));
                    span = SkipSpace(span);
                }
            }
            if (!span.IsEmpty && span[0] == 's')
            {
                if (!TryReadField(ref span, "standalone", out ReadOnlySpan<char> sd, out fieldError))
                    ThrowHelper.ThrowArgumentException(fieldError, nameof(text));
                if (sd is "yes") standalone = true;
                else if (sd is "no") standalone = false;
                else ThrowHelper.ThrowArgumentException("Invalid XML declaration standalone value.", nameof(text));
                span = SkipSpace(span);
            }
            if (!span.IsEmpty)
                ThrowHelper.ThrowArgumentException("Unexpected XML declaration content.", nameof(text));
        }
        if (!_settings!.OmitXmlDeclaration)
            _writer.Xml10Declaration(new string(version), hasEncoding, standalone);
    }

    public override void WriteEntityRef(string name) => Run(name, static (writer, entityName) => writer.WriteEntityRefCore(entityName));

    private void WriteEntityRefCore(string name)
    {
        if (!_predefinedEntityReferenceContent)
            ThrowHelper.ThrowNotSupportedException("Predefined-entity-reference content is not enabled.");
        RequireNameContentContext("Predefined-entity-reference");
        if (_settings is not null && _attribute is not null)
        {
            ArgumentNullException.ThrowIfNull(name);
            // The same five bare names admitted by Core's literal content operation.
            string value = name.Length switch
            {
                2 when string.Equals(name, "lt", StringComparison.Ordinal) => "<",
                2 when string.Equals(name, "gt", StringComparison.Ordinal) => ">",
                3 when string.Equals(name, "amp", StringComparison.Ordinal) => "&",
                4 when string.Equals(name, "apos", StringComparison.Ordinal) => "'",
                4 when string.Equals(name, "quot", StringComparison.Ordinal) => "\"",
                _ => throw new ArgumentException("An XML predefined bare entity name is required.", nameof(name))
            };
            Text(value); // Logical attribute value, escaped normally on attribute completion.
            return;
        }
        // Core validates the exact predefined bare name before committing a pending tag.
        _writer.PredefinedEntityReference(name);
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    }
    public override void WriteCharEntity(char ch) => Run(ch, static (writer, ch) =>
    {
        if (!writer._characterReferenceContent)
            ThrowHelper.ThrowNotSupportedException("Character-reference content is not enabled.");
        writer.RequireNameContentContext("Character-reference");
        if (writer._settings is not null && writer._attribute is not null)
        {
            ReadOnlySpan<char> value = new(in ch);
            if (writer._xml11) Utf8XmlWriter.ValidateXml11Characters(value);
            else Utf8XmlWriter.ValidateCharacters(value);
            writer.TextSpan(value);
            return;
        }
        writer._writer.CharacterReference(ch); // Core validates XML legality, including lone surrogates.
        writer._startOpen = false;
        writer._state = CoreXmlWriteState.Content;
    });
    public override void WriteSurrogateCharEntity(char lowChar, char highChar) => Run((lowChar, highChar), static (writer, args) => writer.WriteSurrogateCharEntityCore(args.lowChar, args.highChar));

    private void WriteSurrogateCharEntityCore(char lowChar, char highChar)
    {
        if (!_characterReferenceContent)
            ThrowHelper.ThrowNotSupportedException("Character-reference content is not enabled.");
        RequireNameContentContext("Character-reference");
        // XmlWriter takes low first; validate both operands before Core can commit the tag.
        if (!char.IsHighSurrogate(highChar))
            ThrowHelper.ThrowArgumentException("A high surrogate is required.", nameof(highChar));
        if (!char.IsLowSurrogate(lowChar))
            ThrowHelper.ThrowArgumentException("A low surrogate is required.", nameof(lowChar));
        if (_settings is not null && _attribute is not null)
        {
            // Every well-formed surrogate pair denotes a legal XML 1.0 scalar.
            ReadOnlySpan<char> pair = [highChar, lowChar];
            TextSpan(pair);
            return;
        }
        _writer.CharacterReference(char.ConvertToUtf32(highChar, lowChar));
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    }
    private const int MaxScalarTokenLength = 64;

    private void RequireScalarTextContext()
    {
        if (!_scalarRawText)
            ThrowHelper.ThrowNotSupportedException("Scalar raw text is not enabled.");
        NoAttribute();
        if (_depth == 0)
            ThrowHelper.ThrowInvalidOperationException("Scalar raw text requires an active element.");
    }

    private void WriteScalarToken(string data)
    {
        if (data is null || data.Length == 0 || data.Length > MaxScalarTokenLength || !IsScalarToken(data))
            ThrowHelper.ThrowArgumentException("A bounded ASCII boolean or decimal token is required.", nameof(data));
        Text(data); // Validated, escaped Core text only; never raw XML.
    }

    internal override void WriteLayoutWhitespace(string data)
    {
        if (_literalLayout) Run(data, static (writer, value) => writer.WriteLayoutWhitespaceCore(value));
        else base.WriteLayoutWhitespace(data);
    }

    private void WriteLayoutWhitespaceCore(string data)
    {
        NoAttribute();
        ArgumentNullException.ThrowIfNull(data);
        // Only immutable strings reach Core: char[] callers are snapshotted before callbacks.
        _writer.LiteralElementWhitespace(data.AsSpan());
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    }

    private void WriteRawContentCore(string data)
    {
        NoAttribute();
        ArgumentNullException.ThrowIfNull(data);
        _writer.ElementContentFragment(data);
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
    }

    public override void WriteRaw(string data) => Run(data, static (writer, value) =>
    {
        if (writer._literalLayout)
        {
            writer.WriteRawContentCore(value);
            return;
        }
        writer.RequireScalarTextContext();
        writer.WriteScalarToken(value);
    });

    private static bool IsScalarToken(string data)
    {
        if (data is "true" or "false") return true;
        int i = data[0] == '-' ? 1 : 0;
        int start = i;
        while (i < data.Length && data[i] is >= '0' and <= '9') i++;
        if (i == start) return false;
        if (i == data.Length) return true;
        if (data[i++] != '.') return false;
        start = i;
        while (i < data.Length && data[i] is >= '0' and <= '9') i++;
        return i > start && i == data.Length;
    }
    public override void WriteRaw(char[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) => writer.WriteRawCore(args.buffer, args.index, args.count));

    private void WriteRawCore(char[] buffer, int index, int count)
    {
        if (_literalLayout)
        {
            NoAttribute();
            ArgumentNullException.ThrowIfNull(buffer);
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(index, buffer.Length - count);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(count, RawXmlFragmentValidator.MaxContentLength);
            WriteRawContentCore(new string(buffer.AsSpan(index, count)));
            return;
        }
        RequireScalarTextContext();
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, buffer.Length - count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxScalarTokenLength);
        WriteScalarToken(new string(buffer, index, count));
    }
    private void SettleBase64()
    {
        if (!_base64Active) return;
        if (_base64CarryCount != 0)
            WriteBase64Value(_base64Carry.AsSpan(0, _base64CarryCount));
        _base64CarryCount = 0;
        _base64Active = false;
    }

    private void WriteBase64Value(ReadOnlySpan<byte> value)
    {
        if (_settings is not null && _attribute is not null)
        {
            if (_asyncStage) CheckStaging(((long)value.Length + 2) / 3 * 4);
            // Aligned full chunks; only the final carry may require padding.
            while (!value.IsEmpty)
            {
                int length = Math.Min(value.Length, 768);
                Text(Convert.ToBase64String(value[..length]));
                value = value[length..];
            }
            return;
        }
        _writer.Base64Value(value);
    }

    public override void WriteBase64(byte[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) => writer.WriteBase64Core(args.buffer, args.index, args.count), allowBase64: true);

    private void WriteBase64Core(byte[] buffer, int index, int count)
    {
        if (!_base64Content)
            ThrowHelper.ThrowNotSupportedException("Base64 content is not enabled.");
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        if (_settings is null || _declarationPrefix is not null)
            NoAttribute();
        if (_depth == 0)
            ThrowHelper.ThrowInvalidOperationException("Base64 content requires an active element.");

        int idx = index;
        int cnt = count;
        // Empty content commits the tag; ordinary attribute slices retain Attribute state.
        Text(string.Empty);
        _base64Active = true;
        if (_base64CarryCount != 0)
        {
            var carry = _base64Carry!;
            while (_base64CarryCount < 3 && cnt != 0)
            {
                carry[_base64CarryCount++] = buffer[idx++];
                cnt--;
            }
            if (_base64CarryCount == 3)
            {
                WriteBase64Value(carry);
                _base64CarryCount = 0;
            }
        }
        // Fixed multiples of three produce no intermediate padding or input-sized copies.
        int aligned = cnt - cnt % 3;
        if (aligned != 0)
        {
            WriteBase64Value(buffer.AsSpan(idx, aligned));
            idx += aligned;
            cnt -= aligned;
        }
        if (cnt > 0)
        {
            var carry = _base64Carry ??= new byte[3];
            while (cnt-- > 0) carry[_base64CarryCount++] = buffer[idx++];
        }
    }

    public override void WriteBinHex(byte[] buffer, int index, int count) => Run((buffer, index, count), static (writer, args) => writer.WriteBinHexCore(args.buffer, args.index, args.count));

    private void WriteBinHexCore(byte[] buffer, int index, int count)
    {
        if (!_binHexContent)
            ThrowHelper.ThrowNotSupportedException("BinHex content is not enabled.");
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        if (_settings is null || _declarationPrefix is not null)
            NoAttribute();
        if (_depth == 0)
            ThrowHelper.ThrowInvalidOperationException("BinHex content requires an active element.");

        int idx = index;
        int cnt = count;
        if (_settings is not null && _attribute is not null)
        {
            if (_asyncStage) CheckStaging(2L * cnt);
            // Bounded temporary strings feed the existing shared attribute staging budget.
            while (cnt != 0)
            {
                int length = Math.Min(cnt, 512);
                Text(Convert.ToHexString(buffer.AsSpan(idx, length)));
                idx += length;
                cnt -= length;
            }
            return; // Empty attribute input leaves its value and state unchanged.
        }
        if (_settings is not null && cnt == 0)
        {
            // Native empty BinHex enters Content but can still abbreviate an empty element.
            // Seal adapter attributes without publishing Core's pending tag.
            _startOpen = false;
            _state = CoreXmlWriteState.Content;
            return;
        }
        // Seal attributes even for empty experimental input; payload callbacks observe Content.
        _writer.Text(string.Empty);
        _startOpen = false;
        _state = CoreXmlWriteState.Content;
        if (cnt != 0) _writer.BinHex(buffer.AsSpan(idx, cnt));
    }
    private void RequireNameContentContext(string kind)
    {
        // Only private factories admit ordinary attribute text, never declaration values.
        if (_settings is null || _declarationPrefix is not null)
            NoAttribute();
        if (_depth == 0)
            ThrowHelper.ThrowInvalidOperationException(kind + " content requires an active element.");
    }

    public override void WriteName(string name) => Run(name, static (writer, value) => writer.WriteNameCore(value));

    private void WriteNameCore(string name)
    {
        if (!_nameContent)
            ThrowHelper.ThrowNotSupportedException("Name content is not enabled.");
        RequireNameContentContext("Name");
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0 || name.Length > _maxNameLength)
            ThrowHelper.ThrowArgumentException("A bounded lexical QName is required.", nameof(name));
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0) NcName(name);
        else
        {
            NcName(name.AsSpan(0, colon));
            NcName(name.AsSpan(colon + 1)); // Also rejects any additional colon.
        }
        Text(name); // Validate the complete lexical QName before committing any output.
    }

    public override void WriteNmToken(string nmToken) => Run(nmToken, static (writer, value) => writer.WriteNmTokenCore(value));

    private void WriteNmTokenCore(string nmToken)
    {
        if (!_nmTokenContent)
            ThrowHelper.ThrowNotSupportedException("NMTOKEN content is not enabled.");
        RequireNameContentContext("NMTOKEN");
        ArgumentNullException.ThrowIfNull(nmToken);
        if (nmToken.Length == 0 || nmToken.Length > _maxNameLength)
            ThrowHelper.ThrowArgumentException("A bounded, nonempty NMTOKEN is required.", nameof(nmToken));
        for (int i = 0; i < nmToken.Length; i++)
        {
            int scalar = char.ConvertToUtf32(nmToken, i);
            if (!XmlNameCharacters.IsCharacter(scalar, _fourthEdition) && scalar != ':')
                ThrowHelper.ThrowArgumentException("Invalid XML NMTOKEN.", nameof(nmToken));
            if (scalar > char.MaxValue) i++;
        }
        Text(nmToken); // Validate the entire NameChar+ value before committing any output.
    }

    public override void WriteQualifiedName(string localName, string? ns) => Run((localName, ns), static (writer, args) => writer.WriteQualifiedNameCore(args.localName, args.ns));

    private void WriteQualifiedNameCore(string localName, string? ns)
    {
        if (!_qualifiedNameContent)
            ThrowHelper.ThrowNotSupportedException("Qualified-name content is not enabled.");
        RequireNameContentContext("Qualified-name");
        NcName(localName);
        string uri = ns ?? string.Empty;
        CheckUri(uri);
        if (string.Equals(uri, XmlnsNamespace, StringComparison.Ordinal))
            ThrowHelper.ThrowArgumentException("The namespace-declaration URI cannot qualify content.", nameof(ns));
        string? prefix =
            // Native no-namespace calls emit the local name, even under a nonempty default.
            _settings is not null && uri.Length == 0 ? string.Empty :
            LookupPrefixCore(uri, chargeVisits: true);
        int declarationCharacters = 0;
        if (prefix is null && _settings is not null && _attribute is not null && uri.Length != 0)
        {
            prefix = GenerateNativePrefix();
            if (QNameLength("xmlns", prefix) > _maxNameLength)
                ThrowHelper.ThrowArgumentException("Namespace declaration name exceeds the name quota.", nameof(ns));
            declarationCharacters = checked(uri.Length + (_asyncStage ? 6 + prefix.Length : 0));
        }
        if (prefix is null)
            ThrowHelper.ThrowArgumentException("No visible namespace binding qualifies the value.", nameof(ns));
        if (prefix.Length != 0) NcName(prefix);
        long length = QNameLength(prefix, localName);
        if (length > _maxNameLength || length > _maxDocumentBytes)
            ThrowHelper.ThrowArgumentException("Qualified-name content exceeds the name or document quota.", nameof(localName));
        // Check the complete value and any synthesized URI before mutating pending scope.
        if (_attribute is not null && length + declarationCharacters > _maxStagedCharacters - _stagedCharacters)
            ThrowHelper.ThrowInvalidOperationException("Attribute staging quota exceeded.");
        // Attribute content does not commit the tag: retain its binding against later rebinding.
        if (_attribute is not null && uri.Length != 0) Bind(prefix, uri);
        Text(QName(prefix, localName));
    }
}
