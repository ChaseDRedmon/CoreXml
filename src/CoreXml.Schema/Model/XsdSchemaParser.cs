using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Schema.Datatypes;

namespace CoreXml.Schema.Model;

/// <summary>
/// Streaming <see cref="Utf8XmlReader"/>-based XSD 1.0 schema parser preserving exact in-scope
/// namespace prefix mappings for every QName attribute and identity-constraint XPath expression.
/// </summary>
internal static class XsdSchemaParser
{
    private const string XsNs = XsdBuiltInTypes.XmlSchemaNamespace;
    private static ReadOnlySpan<byte> XsNsUtf8 => "http://www.w3.org/2001/XMLSchema"u8;
    private static readonly IReadOnlyDictionary<string, string> s_emptyPrefixes = FrozenDictionary<string, string>.Empty;
    private static readonly Utf8XmlReaderOptions SchemaReaderOptions = new()
    {
        MaxDepth = 128,
        SkipComments = true,
        SkipProcessingInstructions = true,
    };

    private ref struct TokenStream
    {
        internal Utf8XmlReader Reader;
        internal bool HasCurrent;
        internal string? Location;
        internal readonly Dictionary<string, string> Attrs;
        private Dictionary<string, string>? _cachedPrefixMap;
        private int _nsVersion;
        private int _cachedPrefixVersion;

        internal TokenStream(ReadOnlySpan<byte> data, string? location)
        {
            Reader = new Utf8XmlReader(data, isFinalBlock: true, state: new Utf8XmlReaderState(SchemaReaderOptions));
            HasCurrent = false;
            Location = location;
            Attrs = [with(StringComparer.Ordinal)];
            _cachedPrefixMap = null;
            _nsVersion = 0;
            _cachedPrefixVersion = -1;
        }

        internal void IncrementNsVersion() => _nsVersion++;

        internal Dictionary<string, string>? GetOrCreatePrefixSnapshot(Utf8XmlNamespaceResolver ns)
        {
            if (ns.BindingCount == 0)
                return null;
            if (_cachedPrefixMap is not null && _cachedPrefixVersion == _nsVersion)
                return _cachedPrefixMap;

            int count = ns.BindingCount;
            var map = new Dictionary<string, string>(count, StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                ns.GetBinding(i, out _, out ReadOnlySpan<byte> prefixUtf8, out ReadOnlySpan<byte> uriUtf8);
                string p = prefixUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(prefixUtf8);
                string u = uriUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(uriUtf8);
                map[p] = u;
            }
            _cachedPrefixMap = map;
            _cachedPrefixVersion = _nsVersion;
            return map;
        }

        internal bool MoveNext()
        {
            try
            {
                HasCurrent = Reader.Read();
                if (HasCurrent && Reader.TokenType == XmlTokenType.XmlDeclaration && IsXml11DeclarationData(Reader.ValueSpan))
                {
                    throw new XmlSchemaException(
                        "Malformed XSD schema XML: XML 1.1 declarations are not supported for XSD 1.0 schemas.",
                        XmlSchemaErrorCode.XmlSyntaxError,
                        Location);
                }
                return HasCurrent;
            }
            catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException)
            {
                throw new XmlSchemaException($"Malformed XSD schema XML: {ex.Message}", XmlSchemaErrorCode.XmlSyntaxError, Location, innerException: ex);
            }
        }
    }

    private static bool IsXml11DeclarationData(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith("version"u8))
            return false;
        int i = 7;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i >= data.Length || data[i] != (byte)'=')
            return false;
        i++;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i + 4 >= data.Length)
            return false;
        byte q = data[i];
        if (q is not ((byte)'"' or (byte)'\''))
            return false;
        return data[i + 1] == (byte)'1' && data[i + 2] == (byte)'.' && data[i + 3] == (byte)'1' && data[i + 4] == q;
    }

    internal static XsdSchemaDocumentAst Parse(ReadOnlySpan<byte> utf8Schema, string? schemaLocation)
    {
        using var nsResolver = new Utf8XmlNamespaceResolver();
        var stream = new TokenStream(utf8Schema, schemaLocation);

        while (stream.MoveNext())
        {
            if (stream.Reader.TokenType == XmlTokenType.StartElement)
            {
                ReadElementHeaderAndAdvance(ref stream, nsResolver, out string rootLocal, out string rootNs);

                if (!string.Equals(rootNs, XsNs, StringComparison.Ordinal) ||
                    !string.Equals(rootLocal, "schema", StringComparison.Ordinal))
                {
                    throw new XmlSchemaException(
                        $"Expected root element '{{{XsNs}}}schema', found '{{{rootNs}}}{rootLocal}'.",
                        XmlSchemaErrorCode.SchemaCompileError,
                        schemaLocation);
                }

                Dictionary<string, string> attrs = stream.Attrs;
                var doc = new XsdSchemaDocumentAst
                {
                    SchemaLocation = schemaLocation,
                    TargetNamespace = GetAttr(attrs, "targetNamespace") ?? string.Empty,
                    ElementFormQualified = string.Equals(GetAttr(attrs, "elementFormDefault"), "qualified", StringComparison.Ordinal),
                    AttributeFormQualified = string.Equals(GetAttr(attrs, "attributeFormDefault"), "qualified", StringComparison.Ordinal),
                    BlockDefault = ParseDerivationFlags(GetAttr(attrs, "blockDefault")),
                    FinalDefault = ParseDerivationFlags(GetAttr(attrs, "finalDefault")),
                };

                ParseSchemaChildren(ref stream, nsResolver, doc);
                PopScope(ref stream, nsResolver);
                return doc;
            }
        }

        throw new XmlSchemaException("Schema document is empty.", XmlSchemaErrorCode.SchemaCompileError, schemaLocation);
    }

    private static void ParseSchemaChildren(ref TokenStream stream, Utf8XmlNamespaceResolver ns, XsdSchemaDocumentAst doc)
    {
        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement)
            {
                stream.MoveNext();
                return;
            }

            if (stream.Reader.TokenType != XmlTokenType.StartElement)
            {
                stream.MoveNext();
                continue;
            }

            ReadElementHeaderAndAdvance(ref stream, ns, out string local, out bool isXs);
            if (!isXs)
            {
                SkipCurrentElementBody(ref stream);
                PopScope(ref stream, ns);
                continue;
            }

            Dictionary<string, string> attrs = stream.Attrs;
            switch (local)
            {
                case "annotation":
                    SkipCurrentElementBody(ref stream);
                    break;
                case "redefine":
                    throw new XmlSchemaException(
                        "W3C XML Schema <xs:redefine> is not supported; fail-closed rejection prevents dropping restriction redefinitions.",
                        XmlSchemaErrorCode.SchemaCompileError,
                        doc.SchemaLocation);
                case "import" or "include":
                    doc.Directives.Add(new XsdDirectiveAst
                    {
                        Kind = local,
                        Namespace = GetAttr(attrs, "namespace"),
                        SchemaLocation = GetAttr(attrs, "schemaLocation"),
                    });
                    SkipCurrentElementBody(ref stream);
                    break;
                case "element":
                    doc.GlobalElements.Add(ParseElement(ref stream, ns, attrs, doc.TargetNamespace, isGlobal: true));
                    break;
                case "attribute":
                    doc.GlobalAttributes.Add(ParseAttribute(ref stream, ns, attrs, doc.TargetNamespace, isGlobal: true));
                    break;
                case "simpleType":
                    doc.GlobalSimpleTypes.Add(ParseSimpleType(ref stream, ns, attrs, doc.TargetNamespace));
                    break;
                case "complexType":
                    doc.GlobalComplexTypes.Add(ParseComplexType(ref stream, ns, attrs, doc.TargetNamespace));
                    break;
                case "group":
                    doc.GlobalGroups.Add(ParseGroupDef(ref stream, ns, attrs, doc.TargetNamespace));
                    break;
                case "attributeGroup":
                    doc.GlobalAttributeGroups.Add(ParseAttributeGroupDef(ref stream, ns, attrs, doc.TargetNamespace));
                    break;
                default:
                    SkipCurrentElementBody(ref stream);
                    break;
            }

            PopScope(ref stream, ns);
        }
    }

    private static XsdElementAst ParseElement(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        Dictionary<string, string> attrs,
        string targetNamespace,
        bool isGlobal)
    {
        string? fixedVal = GetAttr(attrs, "fixed");
        var el = new XsdElementAst
        {
            Name = GetAttr(attrs, "name"),
            Ref = ResolveQNameAttr(GetAttr(attrs, "ref"), ns, stream.Location),
            Type = ResolveQNameAttr(GetAttr(attrs, "type"), ns, stream.Location),
            MinOccurs = ParseOccurs(GetAttr(attrs, "minOccurs"), defaultValue: 1, stream.Location),
            MaxOccurs = ParseOccurs(GetAttr(attrs, "maxOccurs"), defaultValue: 1, stream.Location),
            Nillable = ParseBool(GetAttr(attrs, "nillable")),
            IsAbstract = ParseBool(GetAttr(attrs, "abstract")),
            DefaultValue = GetAttr(attrs, "default"),
            FixedValue = fixedVal,
            SubstitutionGroup = ResolveQNameAttr(GetAttr(attrs, "substitutionGroup"), ns, stream.Location),
            TargetNamespace = targetNamespace,
            IsGlobal = isGlobal,
            PrefixMap = fixedVal is not null ? stream.GetOrCreatePrefixSnapshot(ns) : null,
        };

        if (GetAttr(attrs, "block") is { } blockStr)
        {
            el.Block = ParseDerivationFlags(blockStr);
            el.HasExplicitBlock = true;
        }
        if (GetAttr(attrs, "form") is { } formStr)
            el.FormQualified = string.Equals(formStr, "qualified", StringComparison.Ordinal);

        if (el.MaxOccurs < el.MinOccurs)
            throw new XmlSchemaException($"Element '{el.Name ?? el.Ref?.ToString()}' has maxOccurs < minOccurs.", XmlSchemaErrorCode.SchemaCompileError, stream.Location);

        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement)
            {
                stream.MoveNext();
                break;
            }
            if (stream.Reader.TokenType != XmlTokenType.StartElement)
            {
                stream.MoveNext();
                continue;
            }

            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);
            if (isXs)
            {
                Dictionary<string, string> childAttrs = stream.Attrs;
                switch (childLocal)
                {
                    case "simpleType":
                        el.InlineSimpleType = ParseSimpleType(ref stream, ns, childAttrs, targetNamespace);
                        break;
                    case "complexType":
                        el.InlineComplexType = ParseComplexType(ref stream, ns, childAttrs, targetNamespace);
                        break;
                    case "key":
                        el.IdentityConstraints.Add(ParseIdentityConstraint(ref stream, ns, childAttrs, XsdIdentityConstraintKind.Key, targetNamespace));
                        break;
                    case "unique":
                        el.IdentityConstraints.Add(ParseIdentityConstraint(ref stream, ns, childAttrs, XsdIdentityConstraintKind.Unique, targetNamespace));
                        break;
                    case "keyref":
                        el.IdentityConstraints.Add(ParseIdentityConstraint(ref stream, ns, childAttrs, XsdIdentityConstraintKind.KeyRef, targetNamespace));
                        break;
                    default:
                        SkipCurrentElementBody(ref stream);
                        break;
                }
            }
            else
            {
                SkipCurrentElementBody(ref stream);
            }

            PopScope(ref stream, ns);
        }

        return el;
    }

    private static XsdIdentityConstraintAst ParseIdentityConstraint(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        Dictionary<string, string> attrs,
        XsdIdentityConstraintKind kind,
        string targetNamespace)
    {
        string name = GetAttr(attrs, "name")
            ?? throw new XmlSchemaException("Identity constraint missing required 'name' attribute.", XmlSchemaErrorCode.SchemaCompileError, stream.Location);
        XsdQName? refer = kind == XsdIdentityConstraintKind.KeyRef ? ResolveQNameAttr(GetAttr(attrs, "refer"), ns, stream.Location) : null;
        if (kind == XsdIdentityConstraintKind.KeyRef && refer is null)
            throw new XmlSchemaException($"xs:keyref '{name}' missing required 'refer' attribute.", XmlSchemaErrorCode.SchemaCompileError, stream.Location);

        var ic = new XsdIdentityConstraintAst
        {
            Kind = kind,
            Name = name,
            TargetNamespace = targetNamespace,
            Refer = refer,
        };

        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement)
            {
                stream.MoveNext();
                break;
            }
            if (stream.Reader.TokenType != XmlTokenType.StartElement)
            {
                stream.MoveNext();
                continue;
            }

            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);
            if (isXs)
            {
                Dictionary<string, string> childAttrs = stream.Attrs;
                if (string.Equals(childLocal, "selector", StringComparison.Ordinal))
                {
                    ic.SelectorXPath = GetAttr(childAttrs, "xpath") ?? string.Empty;
                    ic.SelectorPrefixes = stream.GetOrCreatePrefixSnapshot(ns) ?? s_emptyPrefixes;
                }
                else if (string.Equals(childLocal, "field", StringComparison.Ordinal))
                {
                    ic.Fields.Add((GetAttr(childAttrs, "xpath") ?? string.Empty, stream.GetOrCreatePrefixSnapshot(ns) ?? s_emptyPrefixes));
                }
            }

            SkipCurrentElementBody(ref stream);
            PopScope(ref stream, ns);
        }

        return ic;
    }

    private static XsdAttributeAst ParseAttribute(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        Dictionary<string, string> attrs,
        string targetNamespace,
        bool isGlobal)
    {
        string? fixedVal = GetAttr(attrs, "fixed");
        var attr = new XsdAttributeAst
        {
            Name = GetAttr(attrs, "name"),
            Ref = ResolveQNameAttr(GetAttr(attrs, "ref"), ns, stream.Location),
            Type = ResolveQNameAttr(GetAttr(attrs, "type"), ns, stream.Location),
            DefaultValue = GetAttr(attrs, "default"),
            FixedValue = fixedVal,
            TargetNamespace = targetNamespace,
            IsGlobal = isGlobal,
            PrefixMap = fixedVal is not null ? stream.GetOrCreatePrefixSnapshot(ns) : null,
            Use = GetAttr(attrs, "use") switch
            {
                "required" => XsdAttributeUse.Required,
                "prohibited" => XsdAttributeUse.Prohibited,
                _ => XsdAttributeUse.Optional,
            },
        };

        if (GetAttr(attrs, "form") is { } formStr)
            attr.FormQualified = string.Equals(formStr, "qualified", StringComparison.Ordinal);

        if (isGlobal)
        {
            if (attr.Ref is not null || attrs.ContainsKey("ref"))
                throw new XmlSchemaException("Global xs:attribute cannot specify 'ref'.", XmlSchemaErrorCode.SchemaCompileError, stream.Location);
            if (string.IsNullOrEmpty(attr.Name))
                throw new XmlSchemaException("Global xs:attribute missing required 'name' attribute.", XmlSchemaErrorCode.SchemaCompileError, stream.Location);
        }
        else if (attrs.ContainsKey("name") && attrs.ContainsKey("ref"))
        {
            throw new XmlSchemaException("Local xs:attribute cannot specify both 'name' and 'ref'.", XmlSchemaErrorCode.SchemaCompileError, stream.Location);
        }

        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement)
            {
                stream.MoveNext();
                break;
            }
            if (stream.Reader.TokenType != XmlTokenType.StartElement)
            {
                stream.MoveNext();
                continue;
            }

            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);
            if (isXs && string.Equals(childLocal, "simpleType", StringComparison.Ordinal))
                attr.InlineSimpleType = ParseSimpleType(ref stream, ns, stream.Attrs, targetNamespace);
            else
                SkipCurrentElementBody(ref stream);

            PopScope(ref stream, ns);
        }

        return attr;
    }

    private static XsdSimpleTypeAst ParseSimpleType(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        Dictionary<string, string> attrs,
        string targetNamespace)
    {
        var st = new XsdSimpleTypeAst
        {
            Name = GetAttr(attrs, "name"),
            TargetNamespace = targetNamespace,
            Final = ParseDerivationFlags(GetAttr(attrs, "final")),
        };

        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement)
            {
                stream.MoveNext();
                break;
            }
            if (stream.Reader.TokenType != XmlTokenType.StartElement)
            {
                stream.MoveNext();
                continue;
            }

            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);
            if (isXs)
            {
                Dictionary<string, string> childAttrs = stream.Attrs;
                switch (childLocal)
                {
                    case "restriction":
                        st.RestrictionBase = ResolveQNameAttr(GetAttr(childAttrs, "base"), ns, stream.Location);
                        ParseSimpleRestrictionChildren(ref stream, ns, st, targetNamespace);
                        break;
                    case "list":
                        st.IsList = true;
                        st.ListItemType = ResolveQNameAttr(GetAttr(childAttrs, "itemType"), ns, stream.Location);
                        ParseListChildren(ref stream, ns, st, targetNamespace);
                        break;
                    case "union":
                        st.IsUnion = true;
                        if (GetAttr(childAttrs, "memberTypes") is { } mt)
                        {
                            ReadOnlySpan<char> mtSpan = mt.AsSpan();
                            foreach (Range range in mtSpan.SplitAny(XmlWhitespace.CharSearchValues))
                            {
                                ReadOnlySpan<char> tok = mtSpan[range];
                                if (!tok.IsEmpty && ResolveQNameAttr(tok, ns, stream.Location) is { } qn)
                                    st.UnionMemberTypes.Add(qn);
                            }
                        }
                        ParseUnionChildren(ref stream, ns, st, targetNamespace);
                        break;
                    default:
                        SkipCurrentElementBody(ref stream);
                        break;
                }
            }
            else
            {
                SkipCurrentElementBody(ref stream);
            }

            PopScope(ref stream, ns);
        }

        return st;
    }

    private static void ParseSimpleRestrictionChildren(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        XsdSimpleTypeAst st,
        string targetNamespace)
    {
        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement)
            {
                stream.MoveNext();
                break;
            }
            if (stream.Reader.TokenType != XmlTokenType.StartElement)
            {
                stream.MoveNext();
                continue;
            }

            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);
            if (isXs)
            {
                Dictionary<string, string> childAttrs = stream.Attrs;
                if (string.Equals(childLocal, "simpleType", StringComparison.Ordinal))
                {
                    st.InlineBaseType = ParseSimpleType(ref stream, ns, childAttrs, targetNamespace);
                }
                else if (IsFacetElement(childLocal))
                {
                    st.Facets.Add(new XsdFacetAst
                    {
                        Name = childLocal,
                        Value = GetAttr(childAttrs, "value") ?? string.Empty,
                        Fixed = ParseBool(GetAttr(childAttrs, "fixed")),
                        PrefixMap = FacetNeedsPrefixMap(childLocal) ? stream.GetOrCreatePrefixSnapshot(ns) : null,
                    });
                    SkipCurrentElementBody(ref stream);
                }
                else
                {
                    SkipCurrentElementBody(ref stream);
                }
            }
            else
            {
                SkipCurrentElementBody(ref stream);
            }

            PopScope(ref stream, ns);
        }
    }

    private static void ParseListChildren(ref TokenStream stream, Utf8XmlNamespaceResolver ns, XsdSimpleTypeAst st, string targetNamespace)
    {
        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement) { stream.MoveNext(); break; }
            if (stream.Reader.TokenType != XmlTokenType.StartElement) { stream.MoveNext(); continue; }
            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);

            if (isXs && string.Equals(childLocal, "simpleType", StringComparison.Ordinal))
                st.InlineListItemType = ParseSimpleType(ref stream, ns, stream.Attrs, targetNamespace);
            else
                SkipCurrentElementBody(ref stream);
            PopScope(ref stream, ns);
        }
    }

    private static void ParseUnionChildren(ref TokenStream stream, Utf8XmlNamespaceResolver ns, XsdSimpleTypeAst st, string targetNamespace)
    {
        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement) { stream.MoveNext(); break; }
            if (stream.Reader.TokenType != XmlTokenType.StartElement) { stream.MoveNext(); continue; }
            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);

            if (isXs && string.Equals(childLocal, "simpleType", StringComparison.Ordinal))
                st.InlineUnionMemberTypes.Add(ParseSimpleType(ref stream, ns, stream.Attrs, targetNamespace));
            else
                SkipCurrentElementBody(ref stream);
            PopScope(ref stream, ns);
        }
    }

    private static XsdComplexTypeAst ParseComplexType(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        Dictionary<string, string> attrs,
        string targetNamespace)
    {
        var ct = new XsdComplexTypeAst
        {
            Name = GetAttr(attrs, "name"),
            TargetNamespace = targetNamespace,
            IsAbstract = ParseBool(GetAttr(attrs, "abstract")),
            Final = ParseDerivationFlags(GetAttr(attrs, "final")),
        };

        if (GetAttr(attrs, "mixed") is { } mixedStr)
        {
            ct.Mixed = ParseBool(mixedStr);
            ct.HasExplicitMixed = true;
        }
        if (GetAttr(attrs, "block") is { } blockStr)
        {
            ct.Block = ParseDerivationFlags(blockStr);
            ct.HasExplicitBlock = true;
        }

        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement) { stream.MoveNext(); break; }
            if (stream.Reader.TokenType != XmlTokenType.StartElement) { stream.MoveNext(); continue; }

            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);
            if (isXs)
            {
                Dictionary<string, string> childAttrs = stream.Attrs;
                switch (childLocal)
                {
                    case "simpleContent":
                        ct.HasSimpleContent = true;
                        ParseContentDerivation(ref stream, ns, ct, isSimpleContent: true, targetNamespace);
                        break;
                    case "complexContent":
                        ct.HasComplexContent = true;
                        if (GetAttr(childAttrs, "mixed") is { } ccMixed)
                        {
                            ct.Mixed = ParseBool(ccMixed);
                            ct.HasExplicitMixed = true;
                        }
                        ParseContentDerivation(ref stream, ns, ct, isSimpleContent: false, targetNamespace);
                        break;
                    case "sequence" or "choice" or "all":
                        ct.Particle = ParseModelGroup(ref stream, ns, childLocal, childAttrs, targetNamespace);
                        break;
                    case "group":
                        ct.Particle = ParseGroupRef(childAttrs, ns, stream.Location);
                        SkipCurrentElementBody(ref stream);
                        break;
                    case "attribute":
                        ct.Attributes.Add(ParseAttribute(ref stream, ns, childAttrs, targetNamespace, isGlobal: false));
                        break;
                    case "attributeGroup":
                        if (ResolveQNameAttr(GetAttr(childAttrs, "ref"), ns, stream.Location) is { } agRef)
                            ct.AttributeGroupRefs.Add(agRef);
                        SkipCurrentElementBody(ref stream);
                        break;
                    case "anyAttribute":
                        ct.AnyAttribute = ParseWildcard(childAttrs, targetNamespace, stream.Location);
                        SkipCurrentElementBody(ref stream);
                        break;
                    default:
                        SkipCurrentElementBody(ref stream);
                        break;
                }
            }
            else
            {
                SkipCurrentElementBody(ref stream);
            }

            PopScope(ref stream, ns);
        }

        return ct;
    }

    private static void ParseContentDerivation(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        XsdComplexTypeAst ct,
        bool isSimpleContent,
        string targetNamespace)
    {
        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement) { stream.MoveNext(); break; }
            if (stream.Reader.TokenType != XmlTokenType.StartElement) { stream.MoveNext(); continue; }

            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);
            if (isXs &&
                (string.Equals(childLocal, "extension", StringComparison.Ordinal) ||
                 string.Equals(childLocal, "restriction", StringComparison.Ordinal)))
            {
                ct.IsExtension = string.Equals(childLocal, "extension", StringComparison.Ordinal);
                ct.IsRestriction = !ct.IsExtension;
                ct.BaseType = ResolveQNameAttr(GetAttr(stream.Attrs, "base"), ns, stream.Location);
                ParseDerivationBody(ref stream, ns, ct, isSimpleContent, targetNamespace);
            }
            else
            {
                SkipCurrentElementBody(ref stream);
            }

            PopScope(ref stream, ns);
        }
    }

    private static void ParseDerivationBody(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        XsdComplexTypeAst ct,
        bool isSimpleContent,
        string targetNamespace)
    {
        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement) { stream.MoveNext(); break; }
            if (stream.Reader.TokenType != XmlTokenType.StartElement) { stream.MoveNext(); continue; }

            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);
            if (isXs)
            {
                Dictionary<string, string> childAttrs = stream.Attrs;
                switch (childLocal)
                {
                    case "sequence" or "choice" or "all":
                        ct.Particle = ParseModelGroup(ref stream, ns, childLocal, childAttrs, targetNamespace);
                        break;
                    case "group":
                        ct.Particle = ParseGroupRef(childAttrs, ns, stream.Location);
                        SkipCurrentElementBody(ref stream);
                        break;
                    case "attribute":
                        ct.Attributes.Add(ParseAttribute(ref stream, ns, childAttrs, targetNamespace, isGlobal: false));
                        break;
                    case "attributeGroup":
                        if (ResolveQNameAttr(GetAttr(childAttrs, "ref"), ns, stream.Location) is { } agRef)
                            ct.AttributeGroupRefs.Add(agRef);
                        SkipCurrentElementBody(ref stream);
                        break;
                    case "anyAttribute":
                        ct.AnyAttribute = ParseWildcard(childAttrs, targetNamespace, stream.Location);
                        SkipCurrentElementBody(ref stream);
                        break;
                    case "simpleType" when isSimpleContent && ct.IsRestriction:
                        ct.InlineSimpleRestrictionBase = ParseSimpleType(ref stream, ns, childAttrs, targetNamespace);
                        break;
                    default:
                        if (isSimpleContent && ct.IsRestriction && IsFacetElement(childLocal))
                        {
                            ct.SimpleContentFacets.Add(new XsdFacetAst
                            {
                                Name = childLocal,
                                Value = GetAttr(childAttrs, "value") ?? string.Empty,
                                Fixed = ParseBool(GetAttr(childAttrs, "fixed")),
                                PrefixMap = FacetNeedsPrefixMap(childLocal) ? stream.GetOrCreatePrefixSnapshot(ns) : null,
                            });
                        }
                        SkipCurrentElementBody(ref stream);
                        break;
                }
            }
            else
            {
                SkipCurrentElementBody(ref stream);
            }

            PopScope(ref stream, ns);
        }
    }

    private static XsdParticleAst ParseModelGroup(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        string kindName,
        Dictionary<string, string> attrs,
        string targetNamespace)
    {
        var p = new XsdParticleAst
        {
            Kind = kindName switch
            {
                "sequence" => XsdParticleKind.Sequence,
                "choice" => XsdParticleKind.Choice,
                "all" => XsdParticleKind.All,
                _ => XsdParticleKind.Sequence,
            },
            MinOccurs = ParseOccurs(GetAttr(attrs, "minOccurs"), defaultValue: 1, stream.Location),
            MaxOccurs = ParseOccurs(GetAttr(attrs, "maxOccurs"), defaultValue: 1, stream.Location),
        };

        if (p.MaxOccurs < p.MinOccurs)
            throw new XmlSchemaException($"Model group '{kindName}' has maxOccurs < minOccurs.", XmlSchemaErrorCode.SchemaCompileError, stream.Location);

        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement) { stream.MoveNext(); break; }
            if (stream.Reader.TokenType != XmlTokenType.StartElement) { stream.MoveNext(); continue; }

            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);
            if (isXs)
            {
                Dictionary<string, string> childAttrs = stream.Attrs;
                switch (childLocal)
                {
                    case "element":
                        XsdElementAst el = ParseElement(ref stream, ns, childAttrs, targetNamespace, isGlobal: false);
                        p.Children.Add(new XsdParticleAst
                        {
                            Kind = XsdParticleKind.Element,
                            MinOccurs = el.MinOccurs,
                            MaxOccurs = el.MaxOccurs,
                            Element = el,
                        });
                        break;
                    case "any":
                        XsdWildcardAst wc = ParseWildcard(childAttrs, targetNamespace, stream.Location);
                        p.Children.Add(new XsdParticleAst
                        {
                            Kind = XsdParticleKind.Wildcard,
                            MinOccurs = wc.MinOccurs,
                            MaxOccurs = wc.MaxOccurs,
                            Wildcard = wc,
                        });
                        SkipCurrentElementBody(ref stream);
                        break;
                    case "sequence" or "choice" or "all":
                        p.Children.Add(ParseModelGroup(ref stream, ns, childLocal, childAttrs, targetNamespace));
                        break;
                    case "group":
                        p.Children.Add(ParseGroupRef(childAttrs, ns, stream.Location));
                        SkipCurrentElementBody(ref stream);
                        break;
                    default:
                        SkipCurrentElementBody(ref stream);
                        break;
                }
            }
            else
            {
                SkipCurrentElementBody(ref stream);
            }

            PopScope(ref stream, ns);
        }

        return p;
    }

    private static XsdParticleAst ParseGroupRef(Dictionary<string, string> attrs, Utf8XmlNamespaceResolver ns, string? loc)
    {
        XsdQName? groupRef = ResolveQNameAttr(GetAttr(attrs, "ref"), ns, loc)
            ?? throw new XmlSchemaException("xs:group reference missing required 'ref' attribute.", XmlSchemaErrorCode.SchemaCompileError, loc);
        uint min = ParseOccurs(GetAttr(attrs, "minOccurs"), defaultValue: 1, loc);
        uint max = ParseOccurs(GetAttr(attrs, "maxOccurs"), defaultValue: 1, loc);
        if (max < min)
            throw new XmlSchemaException($"xs:group '{groupRef}' has maxOccurs < minOccurs.", XmlSchemaErrorCode.SchemaCompileError, loc);
        return new XsdParticleAst { Kind = XsdParticleKind.GroupRef, GroupRef = groupRef, MinOccurs = min, MaxOccurs = max };
    }

    private static XsdGroupAst ParseGroupDef(ref TokenStream stream, Utf8XmlNamespaceResolver ns, Dictionary<string, string> attrs, string targetNamespace)
    {
        var grp = new XsdGroupAst
        {
            Name = GetAttr(attrs, "name"),
            TargetNamespace = targetNamespace,
        };

        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement) { stream.MoveNext(); break; }
            if (stream.Reader.TokenType != XmlTokenType.StartElement) { stream.MoveNext(); continue; }

            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);

            if (isXs && childLocal is "sequence" or "choice" or "all")
                grp.Particle = ParseModelGroup(ref stream, ns, childLocal, stream.Attrs, targetNamespace);
            else
                SkipCurrentElementBody(ref stream);
            PopScope(ref stream, ns);
        }

        return grp;
    }

    private static XsdAttributeGroupAst ParseAttributeGroupDef(ref TokenStream stream, Utf8XmlNamespaceResolver ns, Dictionary<string, string> attrs, string targetNamespace)
    {
        var ag = new XsdAttributeGroupAst
        {
            Name = GetAttr(attrs, "name"),
            TargetNamespace = targetNamespace,
        };

        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement) { stream.MoveNext(); break; }
            if (stream.Reader.TokenType != XmlTokenType.StartElement) { stream.MoveNext(); continue; }

            ReadElementHeaderAndAdvance(ref stream, ns, out string childLocal, out bool isXs);
            if (isXs)
            {
                Dictionary<string, string> childAttrs = stream.Attrs;
                switch (childLocal)
                {
                    case "attribute":
                        ag.Attributes.Add(ParseAttribute(ref stream, ns, childAttrs, targetNamespace, isGlobal: false));
                        break;
                    case "attributeGroup":
                        if (ResolveQNameAttr(GetAttr(childAttrs, "ref"), ns, stream.Location) is { } r)
                            ag.AttributeGroupRefs.Add(r);
                        SkipCurrentElementBody(ref stream);
                        break;
                    case "anyAttribute":
                        ag.AnyAttribute = ParseWildcard(childAttrs, targetNamespace, stream.Location);
                        SkipCurrentElementBody(ref stream);
                        break;
                    default:
                        SkipCurrentElementBody(ref stream);
                        break;
                }
            }
            else
            {
                SkipCurrentElementBody(ref stream);
            }

            PopScope(ref stream, ns);
        }

        return ag;
    }

    private static XsdWildcardAst ParseWildcard(Dictionary<string, string> attrs, string targetNamespace, string? loc)
    {
        uint min = ParseOccurs(GetAttr(attrs, "minOccurs"), defaultValue: 1, loc);
        uint max = ParseOccurs(GetAttr(attrs, "maxOccurs"), defaultValue: 1, loc);
        if (max < min)
            throw new XmlSchemaException("xs:any has maxOccurs < minOccurs.", XmlSchemaErrorCode.SchemaCompileError, loc);

        return new XsdWildcardAst
        {
            NamespaceSpec = GetAttr(attrs, "namespace") ?? "##any",
            TargetNamespace = targetNamespace,
            ProcessContents = GetAttr(attrs, "processContents") switch
            {
                "lax" => XsdProcessContents.Lax,
                "skip" => XsdProcessContents.Skip,
                _ => XsdProcessContents.Strict,
            },
            MinOccurs = min,
            MaxOccurs = max,
        };
    }

    private static void ReadElementHeaderAndAdvance(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        out string local,
        out bool isXsNamespace)
    {
        isXsNamespace = ReadElementHeaderCore(ref stream, ns, decodeNonXsUri: false, out local, out _);
    }

    private static void ReadElementHeaderAndAdvance(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        out string local,
        out string elemNs)
    {
        bool isXs = ReadElementHeaderCore(ref stream, ns, decodeNonXsUri: true, out local, out string? decodedNs);
        elemNs = isXs ? XsNs : (decodedNs ?? string.Empty);
    }

    private static bool ReadElementHeaderCore(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        bool decodeNonXsUri,
        out string local,
        out string? elemNs)
    {
        ns.PushScope();
        int prefixLen = stream.Reader.PrefixByteLength;
        StackBuffer64<byte> stackPrefixStorage = default;
        Span<byte> stackPrefix = stackPrefixStorage.AsSpan();
        byte[]? rentedPrefix = prefixLen > stackPrefix.Length ? ArrayPool<byte>.Shared.Rent(prefixLen) : null;
        Span<byte> prefixBuf = rentedPrefix is not null ? rentedPrefix.AsSpan(0, prefixLen) : stackPrefix[..prefixLen];
        try
        {
            if (prefixLen > 0 && (!stream.Reader.TryCopyPrefixTo(prefixBuf, out int pw) || pw != prefixLen))
                throw new XmlSchemaException("Failed to read element prefix.", XmlSchemaErrorCode.XmlSyntaxError, stream.Location);

            local = DecodeKnownXsdLocalName(stream.Reader.LocalNameSpan);
            ReadAttributesAndAdvance(ref stream, ns);

            if (ns.TryLookupNamespace(prefixBuf, isAttribute: false, out ReadOnlySpan<byte> uriUtf8))
            {
                if (uriUtf8.SequenceEqual(XsNsUtf8))
                {
                    elemNs = XsNs;
                    return true;
                }
                elemNs = decodeNonXsUri && !uriUtf8.IsEmpty ? Encoding.UTF8.GetString(uriUtf8) : null;
                return false;
            }

            throw new XmlSchemaException($"Unbound XML namespace prefix '{Encoding.UTF8.GetString(prefixBuf)}'.", XmlSchemaErrorCode.SchemaCompileError, stream.Location);
        }
        finally
        {
            if (rentedPrefix is not null)
                ZeroingArrayPool.Return(rentedPrefix);
        }
    }

    private static void PopScope(ref TokenStream stream, Utf8XmlNamespaceResolver ns)
    {
        int before = ns.BindingCount;
        ns.PopScope();
        if (ns.BindingCount != before)
            stream.IncrementNsVersion();
    }

    private static void ReadAttributesAndAdvance(ref TokenStream stream, Utf8XmlNamespaceResolver ns)
    {
        Dictionary<string, string> attrs = stream.Attrs;
        attrs.Clear();
        while (stream.MoveNext() && stream.Reader.TokenType == XmlTokenType.Attribute)
        {
            ReadOnlySpan<byte> prefixUtf8 = stream.Reader.PrefixSpan;
            ReadOnlySpan<byte> localUtf8 = stream.Reader.LocalNameSpan;

            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefixUtf8, localUtf8, out ReadOnlySpan<byte> declaredPrefix))
            {
                try
                {
                    _ = ns.DeclareAttributeValue(declaredPrefix, ref stream.Reader);
                    stream.IncrementNsVersion();
                }
                catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException)
                {
                    throw new XmlSchemaException($"Invalid XML namespace declaration in schema: {ex.Message}", XmlSchemaErrorCode.XmlSyntaxError, stream.Location, innerException: ex);
                }
            }
            else if (prefixUtf8.IsEmpty)
            {
                try
                {
                    string attrName = DecodeKnownAttributeName(localUtf8);
                    attrs[attrName] = stream.Reader.GetString();
                }
                catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException)
                {
                    throw new XmlSchemaException($"Malformed XSD schema attribute: {ex.Message}", XmlSchemaErrorCode.XmlSyntaxError, stream.Location, innerException: ex);
                }
            }
        }
    }

    private static string DecodeKnownXsdLocalName(ReadOnlySpan<byte> localUtf8) => localUtf8.Length switch
    {
        3 => localUtf8.SequenceEqual("all"u8) ? "all" : localUtf8.SequenceEqual("any"u8) ? "any" : localUtf8.SequenceEqual("key"u8) ? "key" : Encoding.UTF8.GetString(localUtf8),
        4 => localUtf8.SequenceEqual("list"u8) ? "list" : Encoding.UTF8.GetString(localUtf8),
        5 => localUtf8.SequenceEqual("group"u8) ? "group" : localUtf8.SequenceEqual("union"u8) ? "union" : localUtf8.SequenceEqual("field"u8) ? "field" : Encoding.UTF8.GetString(localUtf8),
        6 => localUtf8.SequenceEqual("schema"u8) ? "schema" : localUtf8.SequenceEqual("choice"u8) ? "choice" : localUtf8.SequenceEqual("import"u8) ? "import" : localUtf8.SequenceEqual("unique"u8) ? "unique" : localUtf8.SequenceEqual("keyref"u8) ? "keyref" : localUtf8.SequenceEqual("length"u8) ? "length" : Encoding.UTF8.GetString(localUtf8),
        7 => localUtf8.SequenceEqual("element"u8) ? "element" : localUtf8.SequenceEqual("include"u8) ? "include" : localUtf8.SequenceEqual("pattern"u8) ? "pattern" : Encoding.UTF8.GetString(localUtf8),
        8 => localUtf8.SequenceEqual("sequence"u8) ? "sequence" : localUtf8.SequenceEqual("selector"u8) ? "selector" : localUtf8.SequenceEqual("redefine"u8) ? "redefine" : Encoding.UTF8.GetString(localUtf8),
        9 => localUtf8.SequenceEqual("attribute"u8) ? "attribute" : localUtf8.SequenceEqual("extension"u8) ? "extension" : localUtf8.SequenceEqual("minLength"u8) ? "minLength" : localUtf8.SequenceEqual("maxLength"u8) ? "maxLength" : Encoding.UTF8.GetString(localUtf8),
        10 => localUtf8.SequenceEqual("simpleType"u8) ? "simpleType" : localUtf8.SequenceEqual("annotation"u8) ? "annotation" : localUtf8.SequenceEqual("whiteSpace"u8) ? "whiteSpace" : Encoding.UTF8.GetString(localUtf8),
        11 => localUtf8.SequenceEqual("complexType"u8) ? "complexType" : localUtf8.SequenceEqual("restriction"u8) ? "restriction" : localUtf8.SequenceEqual("enumeration"u8) ? "enumeration" : localUtf8.SequenceEqual("totalDigits"u8) ? "totalDigits" : Encoding.UTF8.GetString(localUtf8),
        12 => localUtf8.SequenceEqual("anyAttribute"u8) ? "anyAttribute" : localUtf8.SequenceEqual("minInclusive"u8) ? "minInclusive" : localUtf8.SequenceEqual("maxInclusive"u8) ? "maxInclusive" : localUtf8.SequenceEqual("minExclusive"u8) ? "minExclusive" : localUtf8.SequenceEqual("maxExclusive"u8) ? "maxExclusive" : Encoding.UTF8.GetString(localUtf8),
        13 => localUtf8.SequenceEqual("simpleContent"u8) ? "simpleContent" : Encoding.UTF8.GetString(localUtf8),
        14 => localUtf8.SequenceEqual("complexContent"u8) ? "complexContent" : localUtf8.SequenceEqual("attributeGroup"u8) ? "attributeGroup" : localUtf8.SequenceEqual("fractionDigits"u8) ? "fractionDigits" : Encoding.UTF8.GetString(localUtf8),
        _ => Encoding.UTF8.GetString(localUtf8),
    };

    private static string DecodeKnownAttributeName(ReadOnlySpan<byte> localUtf8) => localUtf8.Length switch
    {
        2 => localUtf8.SequenceEqual("id"u8) ? "id" : Encoding.UTF8.GetString(localUtf8),
        3 => localUtf8.SequenceEqual("ref"u8) ? "ref" : localUtf8.SequenceEqual("use"u8) ? "use" : Encoding.UTF8.GetString(localUtf8),
        4 => localUtf8.SequenceEqual("name"u8) ? "name" : localUtf8.SequenceEqual("type"u8) ? "type" : localUtf8.SequenceEqual("base"u8) ? "base" : localUtf8.SequenceEqual("form"u8) ? "form" : Encoding.UTF8.GetString(localUtf8),
        5 => localUtf8.SequenceEqual("value"u8) ? "value" : localUtf8.SequenceEqual("fixed"u8) ? "fixed" : localUtf8.SequenceEqual("mixed"u8) ? "mixed" : localUtf8.SequenceEqual("block"u8) ? "block" : localUtf8.SequenceEqual("final"u8) ? "final" : localUtf8.SequenceEqual("xpath"u8) ? "xpath" : localUtf8.SequenceEqual("refer"u8) ? "refer" : Encoding.UTF8.GetString(localUtf8),
        7 => localUtf8.SequenceEqual("default"u8) ? "default" : Encoding.UTF8.GetString(localUtf8),
        8 => localUtf8.SequenceEqual("nillable"u8) ? "nillable" : localUtf8.SequenceEqual("abstract"u8) ? "abstract" : localUtf8.SequenceEqual("itemType"u8) ? "itemType" : Encoding.UTF8.GetString(localUtf8),
        9 => localUtf8.SequenceEqual("minOccurs"u8) ? "minOccurs" : localUtf8.SequenceEqual("maxOccurs"u8) ? "maxOccurs" : localUtf8.SequenceEqual("namespace"u8) ? "namespace" : Encoding.UTF8.GetString(localUtf8),
        11 => localUtf8.SequenceEqual("memberTypes"u8) ? "memberTypes" : Encoding.UTF8.GetString(localUtf8),
        12 => localUtf8.SequenceEqual("blockDefault"u8) ? "blockDefault" : localUtf8.SequenceEqual("finalDefault"u8) ? "finalDefault" : Encoding.UTF8.GetString(localUtf8),
        14 => localUtf8.SequenceEqual("schemaLocation"u8) ? "schemaLocation" : Encoding.UTF8.GetString(localUtf8),
        15 => localUtf8.SequenceEqual("targetNamespace"u8) ? "targetNamespace" : localUtf8.SequenceEqual("processContents"u8) ? "processContents" : Encoding.UTF8.GetString(localUtf8),
        17 => localUtf8.SequenceEqual("substitutionGroup"u8) ? "substitutionGroup" : Encoding.UTF8.GetString(localUtf8),
        18 => localUtf8.SequenceEqual("elementFormDefault"u8) ? "elementFormDefault" : Encoding.UTF8.GetString(localUtf8),
        20 => localUtf8.SequenceEqual("attributeFormDefault"u8) ? "attributeFormDefault" : Encoding.UTF8.GetString(localUtf8),
        _ => Encoding.UTF8.GetString(localUtf8),
    };

    private static bool FacetNeedsPrefixMap(string local) =>
        local is "enumeration" or "minInclusive" or "maxInclusive" or "minExclusive" or "maxExclusive";

    private static void SkipCurrentElementBody(ref TokenStream stream)
    {
        int depth = 1;
        while (depth > 0 && stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.StartElement)
                depth++;
            else if (stream.Reader.TokenType == XmlTokenType.EndElement)
                depth--;
            stream.MoveNext();
        }
    }

    private static string ResolvePrefix(ReadOnlySpan<char> prefix, Utf8XmlNamespaceResolver ns, bool isAttribute, string? loc)
    {
        if (ns.TryLookupNamespace(prefix, isAttribute, out string? uri))
            return uri;
        if (prefix.IsEmpty)
            return string.Empty;
        throw new XmlSchemaException($"Unbound XML namespace prefix '{prefix}'.", XmlSchemaErrorCode.SchemaCompileError, loc);
    }

    private static XsdQName? ResolveQNameAttr(string? value, Utf8XmlNamespaceResolver ns, string? loc) =>
        value is null ? null : ResolveQNameAttr(value.AsSpan(), ns, loc);

    private static XsdQName? ResolveQNameAttr(ReadOnlySpan<char> value, Utf8XmlNamespaceResolver ns, string? loc)
    {
        ReadOnlySpan<char> trimmed = value.Trim();
        if (trimmed.IsEmpty)
            return null;
        int colon = trimmed.IndexOf(':');
        if (colon < 0)
        {
            string defaultNs = ResolvePrefix([], ns, isAttribute: false, loc);
            return new XsdQName(defaultNs, trimmed.ToString());
        }
        ReadOnlySpan<char> prefix = trimmed[..colon];
        ReadOnlySpan<char> local = trimmed[(colon + 1)..];
        string resolved = ResolvePrefix(prefix, ns, isAttribute: false, loc);
        return new XsdQName(resolved, local.ToString());
    }

    private static bool IsFacetElement(string local) => local is
        "length" or "minLength" or "maxLength" or "pattern" or "enumeration" or
        "whiteSpace" or "maxInclusive" or "maxExclusive" or "minExclusive" or
        "minInclusive" or "totalDigits" or "fractionDigits";

    private static string? GetAttr(Dictionary<string, string> attrs, string name) =>
        attrs.TryGetValue(name, out string? v) ? v : null;

    private static uint ParseOccurs(string? raw, uint defaultValue, string? loc)
    {
        if (raw is null) return defaultValue;
        string trimmed = raw.Trim();
        if (string.Equals(trimmed, "unbounded", StringComparison.Ordinal))
            return uint.MaxValue;
        if (!uint.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out uint val))
            throw new XmlSchemaException($"Invalid occurrence value '{raw}'.", XmlSchemaErrorCode.SchemaCompileError, loc);
        return val;
    }

    private static bool ParseBool(string? raw) =>
        raw is not null && (string.Equals(raw.Trim(), "true", StringComparison.Ordinal) || string.Equals(raw.Trim(), "1", StringComparison.Ordinal));

    private static XsdDerivationFlags ParseDerivationFlags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return XsdDerivationFlags.None;
        XsdDerivationFlags flags = XsdDerivationFlags.None;
        ReadOnlySpan<char> span = raw.AsSpan();
        foreach (Range range in span.SplitAny(XmlWhitespace.CharSearchValues))
        {
            ReadOnlySpan<char> tok = span[range];
            if (tok.IsEmpty) continue;
            flags |= tok switch
            {
                "#all" => XsdDerivationFlags.All,
                "extension" => XsdDerivationFlags.Extension,
                "restriction" => XsdDerivationFlags.Restriction,
                "substitution" => XsdDerivationFlags.Substitution,
                "list" => XsdDerivationFlags.List,
                "union" => XsdDerivationFlags.Union,
                _ => XsdDerivationFlags.None,
            };
        }
        return flags;
    }
}
