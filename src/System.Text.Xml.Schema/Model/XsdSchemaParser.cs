using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Xml.Schema.Datatypes;

namespace System.Text.Xml.Schema.Model;

/// <summary>
/// Streaming <see cref="Utf8XmlReader"/>-based XSD 1.0 schema parser preserving exact in-scope
/// namespace prefix mappings for every QName attribute and identity-constraint XPath expression.
/// </summary>
internal static class XsdSchemaParser
{
    private const string XsNs = XsdBuiltInTypes.XmlSchemaNamespace;
    private static readonly SearchValues<char> s_whitespaceSeparators = SearchValues.Create(" \t\r\n");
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

        internal TokenStream(ReadOnlySpan<byte> data, string? location)
        {
            Reader = new Utf8XmlReader(data, isFinalBlock: true, state: new Utf8XmlReaderState(SchemaReaderOptions));
            HasCurrent = false;
            Location = location;
        }

        internal bool MoveNext()
        {
            try
            {
                HasCurrent = Reader.Read();
                return HasCurrent;
            }
            catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
            {
                throw new XmlSchemaException($"Malformed XSD schema XML: {ex.Message}", XmlSchemaErrorCode.XmlSyntaxError, Location, innerException: ex);
            }
        }
    }

    internal static XsdSchemaDocumentAst Parse(ReadOnlySpan<byte> utf8Schema, string? schemaLocation)
    {
        using var nsResolver = new Utf8XmlNamespaceResolver();
        var stream = new TokenStream(utf8Schema, schemaLocation);

        while (stream.MoveNext())
        {
            if (stream.Reader.TokenType == XmlTokenType.StartElement)
            {
                nsResolver.PushScope();
                string rootPrefix = stream.Reader.GetPrefix();
                string rootLocal = stream.Reader.GetLocalName();
                Dictionary<string, string> attrs = ReadAttributesAndAdvance(ref stream, nsResolver);
                string rootNs = ResolvePrefix(rootPrefix, nsResolver, isAttribute: false, schemaLocation);

                if (!string.Equals(rootNs, XsNs, StringComparison.Ordinal) ||
                    !string.Equals(rootLocal, "schema", StringComparison.Ordinal))
                {
                    throw new XmlSchemaException(
                        $"Expected root element '{{{XsNs}}}schema', found '{{{rootNs}}}{rootLocal}'.",
                        XmlSchemaErrorCode.SchemaCompileError,
                        schemaLocation);
                }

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
                nsResolver.PopScope();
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

            ns.PushScope();
            string prefix = stream.Reader.GetPrefix();
            string local = stream.Reader.GetLocalName();
            Dictionary<string, string> attrs = ReadAttributesAndAdvance(ref stream, ns);
            string elemNs = ResolvePrefix(prefix, ns, isAttribute: false, stream.Location);

            if (!string.Equals(elemNs, XsNs, StringComparison.Ordinal))
            {
                SkipCurrentElementBody(ref stream);
                ns.PopScope();
                continue;
            }

            switch (local)
            {
                case "annotation":
                    SkipCurrentElementBody(ref stream);
                    break;
                case "import" or "include" or "redefine":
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

            ns.PopScope();
        }
    }

    private static XsdElementAst ParseElement(
        ref TokenStream stream,
        Utf8XmlNamespaceResolver ns,
        Dictionary<string, string> attrs,
        string targetNamespace,
        bool isGlobal)
    {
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
            FixedValue = GetAttr(attrs, "fixed"),
            SubstitutionGroup = ResolveQNameAttr(GetAttr(attrs, "substitutionGroup"), ns, stream.Location),
            TargetNamespace = targetNamespace,
            IsGlobal = isGlobal,
            PrefixMap = SnapshotPrefixes(ns),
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

            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal))
            {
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

            ns.PopScope();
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

            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal))
            {
                if (string.Equals(childLocal, "selector", StringComparison.Ordinal))
                {
                    ic.SelectorXPath = GetAttr(childAttrs, "xpath") ?? string.Empty;
                    ic.SelectorPrefixes = SnapshotPrefixes(ns);
                }
                else if (string.Equals(childLocal, "field", StringComparison.Ordinal))
                {
                    ic.Fields.Add((GetAttr(childAttrs, "xpath") ?? string.Empty, SnapshotPrefixes(ns)));
                }
            }

            SkipCurrentElementBody(ref stream);
            ns.PopScope();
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
        var attr = new XsdAttributeAst
        {
            Name = GetAttr(attrs, "name"),
            Ref = ResolveQNameAttr(GetAttr(attrs, "ref"), ns, stream.Location),
            Type = ResolveQNameAttr(GetAttr(attrs, "type"), ns, stream.Location),
            DefaultValue = GetAttr(attrs, "default"),
            FixedValue = GetAttr(attrs, "fixed"),
            TargetNamespace = targetNamespace,
            IsGlobal = isGlobal,
            PrefixMap = SnapshotPrefixes(ns),
            Use = GetAttr(attrs, "use") switch
            {
                "required" => XsdAttributeUse.Required,
                "prohibited" => XsdAttributeUse.Prohibited,
                _ => XsdAttributeUse.Optional,
            },
        };

        if (GetAttr(attrs, "form") is { } formStr)
            attr.FormQualified = string.Equals(formStr, "qualified", StringComparison.Ordinal);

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

            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal) &&
                string.Equals(childLocal, "simpleType", StringComparison.Ordinal))
            {
                attr.InlineSimpleType = ParseSimpleType(ref stream, ns, childAttrs, targetNamespace);
            }
            else
            {
                SkipCurrentElementBody(ref stream);
            }

            ns.PopScope();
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

            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal))
            {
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
                            foreach (Range range in mtSpan.SplitAny(s_whitespaceSeparators))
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

            ns.PopScope();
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

            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal))
            {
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
                        PrefixMap = SnapshotPrefixes(ns),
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

            ns.PopScope();
        }
    }

    private static void ParseListChildren(ref TokenStream stream, Utf8XmlNamespaceResolver ns, XsdSimpleTypeAst st, string targetNamespace)
    {
        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement) { stream.MoveNext(); break; }
            if (stream.Reader.TokenType != XmlTokenType.StartElement) { stream.MoveNext(); continue; }
            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal) && string.Equals(childLocal, "simpleType", StringComparison.Ordinal))
                st.InlineListItemType = ParseSimpleType(ref stream, ns, childAttrs, targetNamespace);
            else
                SkipCurrentElementBody(ref stream);
            ns.PopScope();
        }
    }

    private static void ParseUnionChildren(ref TokenStream stream, Utf8XmlNamespaceResolver ns, XsdSimpleTypeAst st, string targetNamespace)
    {
        while (stream.HasCurrent)
        {
            if (stream.Reader.TokenType == XmlTokenType.EndElement) { stream.MoveNext(); break; }
            if (stream.Reader.TokenType != XmlTokenType.StartElement) { stream.MoveNext(); continue; }
            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal) && string.Equals(childLocal, "simpleType", StringComparison.Ordinal))
                st.InlineUnionMemberTypes.Add(ParseSimpleType(ref stream, ns, childAttrs, targetNamespace));
            else
                SkipCurrentElementBody(ref stream);
            ns.PopScope();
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

            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal))
            {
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

            ns.PopScope();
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

            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal) &&
                (string.Equals(childLocal, "extension", StringComparison.Ordinal) ||
                 string.Equals(childLocal, "restriction", StringComparison.Ordinal)))
            {
                ct.IsExtension = string.Equals(childLocal, "extension", StringComparison.Ordinal);
                ct.IsRestriction = !ct.IsExtension;
                ct.BaseType = ResolveQNameAttr(GetAttr(childAttrs, "base"), ns, stream.Location);
                ParseDerivationBody(ref stream, ns, ct, isSimpleContent, targetNamespace);
            }
            else
            {
                SkipCurrentElementBody(ref stream);
            }

            ns.PopScope();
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

            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal))
            {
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
                                PrefixMap = SnapshotPrefixes(ns),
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

            ns.PopScope();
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

            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal))
            {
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

            ns.PopScope();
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

            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal) && childLocal is "sequence" or "choice" or "all")
                grp.Particle = ParseModelGroup(ref stream, ns, childLocal, childAttrs, targetNamespace);
            else
                SkipCurrentElementBody(ref stream);
            ns.PopScope();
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

            ns.PushScope();
            string childPrefix = stream.Reader.GetPrefix();
            string childLocal = stream.Reader.GetLocalName();
            Dictionary<string, string> childAttrs = ReadAttributesAndAdvance(ref stream, ns);
            string childNs = ResolvePrefix(childPrefix, ns, isAttribute: false, stream.Location);

            if (string.Equals(childNs, XsNs, StringComparison.Ordinal))
            {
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

            ns.PopScope();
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

    private static Dictionary<string, string> ReadAttributesAndAdvance(ref TokenStream stream, Utf8XmlNamespaceResolver ns)
    {
        var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
        while (stream.MoveNext() && stream.Reader.TokenType == XmlTokenType.Attribute)
        {
            ReadOnlySpan<byte> prefixUtf8 = stream.Reader.PrefixSpan;
            ReadOnlySpan<byte> localUtf8 = stream.Reader.LocalNameSpan;
            string value = stream.Reader.GetString();

            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefixUtf8, localUtf8, out ReadOnlySpan<byte> declaredPrefix))
            {
                try
                {
                    ns.Declare(declaredPrefix, value.AsSpan());
                }
                catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
                {
                    throw new XmlSchemaException($"Invalid XML namespace declaration in schema: {ex.Message}", XmlSchemaErrorCode.XmlSyntaxError, stream.Location, innerException: ex);
                }
            }
            else if (prefixUtf8.IsEmpty)
            {
                attrs[Encoding.UTF8.GetString(localUtf8)] = value;
            }
        }
        return attrs;
    }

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
        throw new XmlSchemaException($"Unbound XML namespace prefix '{prefix.ToString()}'.", XmlSchemaErrorCode.SchemaCompileError, loc);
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
            string defaultNs = ResolvePrefix(ReadOnlySpan<char>.Empty, ns, isAttribute: false, loc);
            return new XsdQName(defaultNs, trimmed.ToString());
        }
        ReadOnlySpan<char> prefix = trimmed[..colon];
        ReadOnlySpan<char> local = trimmed[(colon + 1)..];
        string resolved = ResolvePrefix(prefix, ns, isAttribute: false, loc);
        return new XsdQName(resolved, local.ToString());
    }

    private static Dictionary<string, string> SnapshotPrefixes(Utf8XmlNamespaceResolver ns)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        int count = ns.BindingCount;
        for (int i = 0; i < count; i++)
        {
            ns.GetBinding(i, out _, out ReadOnlySpan<byte> prefixUtf8, out ReadOnlySpan<byte> uriUtf8);
            string p = prefixUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(prefixUtf8);
            string u = uriUtf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(uriUtf8);
            map[p] = u;
        }
        return map;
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
        foreach (Range range in span.SplitAny(s_whitespaceSeparators))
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
