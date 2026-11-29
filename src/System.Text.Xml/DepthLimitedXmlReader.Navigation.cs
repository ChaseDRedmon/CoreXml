// Compatibility navigation adapted from .NET runtime v10.0.8 XmlReader.cs (MIT).
// See experiments/System.Text.Xml.Reader/DOTNET-LICENSE.txt.
using System.Xml;

namespace System.Text.Xml;

// Synchronous navigation for the public normalized candidate only. Compatibility
// routes retain the inherited implementation and its virtual calls through this facade.
internal sealed partial class DepthLimitedXmlReader
{
    public override void Skip()
    {
        if (!_normalizeParserFailures) { base.Skip(); return; }
        if (ReadState != ReadState.Interactive)
        {
            return;
        }
        SkipNavigationSubtree();
    }

    public override string ReadString()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadString();
        if (ReadState != ReadState.Interactive)
        {
            return string.Empty;
        }
        MoveToElement();
        if (NodeType == XmlNodeType.Element)
        {
            if (IsEmptyElement)
            {
                return string.Empty;
            }

            if (!ReadNavigationNode())
            {
                throw new InvalidOperationException("Operation is not valid due to the current state of the object.");
            }
            if (NodeType == XmlNodeType.EndElement)
            {
                return string.Empty;
            }
        }
        StringBuilder? result = null;
        while (NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
        {
            (result ??= new StringBuilder()).Append(Value);
            if (!ReadNavigationNode())
            {
                break;
            }
        }
        return result?.ToString() ?? string.Empty;
    }

    public override XmlNodeType MoveToContent()
    {
        if (!_normalizeParserFailures) return base.MoveToContent();
        do
        {
            switch (NodeType)
            {
                case XmlNodeType.Attribute:
                    MoveToElement();
                    return NodeType;
                case XmlNodeType.Element:
                case XmlNodeType.EndElement:
                case XmlNodeType.CDATA:
                case XmlNodeType.Text:
                case XmlNodeType.EntityReference:
                case XmlNodeType.EndEntity:
                    return NodeType;
            }
        } while (ReadNavigationNode());
        return NodeType;
    }

    public override void ReadStartElement()
    {
        if (!_normalizeParserFailures) { base.ReadStartElement(); return; }
        if (MoveToContent() != XmlNodeType.Element)
        {
            throw NavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        ReadNavigationNode();
    }

    public override void ReadStartElement(string name)
    {
        if (!_normalizeParserFailures) { base.ReadStartElement(name); return; }
        if (MoveToContent() != XmlNodeType.Element)
        {
            throw NavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        if (Name == name)
        {
            ReadNavigationNode();
        }
        else
        {
            throw NavigationShapeError($"Element '{name}' was not found.");
        }
    }

    public override void ReadStartElement(string localname, string ns)
    {
        if (!_normalizeParserFailures) { base.ReadStartElement(localname, ns); return; }
        if (MoveToContent() != XmlNodeType.Element)
        {
            throw NavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        if (LocalName == localname && NamespaceURI == ns)
        {
            ReadNavigationNode();
        }
        else
        {
            throw NavigationShapeError($"Element '{localname}' with namespace name '{ns}' was not found.");
        }
    }

    public override string ReadElementString()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementString();
        string result = string.Empty;

        if (MoveToContent() != XmlNodeType.Element)
        {
            throw NavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        if (!IsEmptyElement)
        {
            ReadNavigationNode();
            result = ReadString();
            if (NodeType != XmlNodeType.EndElement)
            {
                throw NavigationShapeError($"Unexpected node type {NodeType}. ReadElementString method can only be called on elements with simple or empty content.");
            }
            ReadNavigationNode();
        }
        else
        {
            ReadNavigationNode();
        }
        return result;
    }

    public override string ReadElementString(string name)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementString(name);
        string result = string.Empty;

        if (MoveToContent() != XmlNodeType.Element)
        {
            throw NavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        if (Name != name)
        {
            throw NavigationShapeError($"Element '{name}' was not found.");
        }

        if (!IsEmptyElement)
        {
            result = ReadString();
            if (NodeType != XmlNodeType.EndElement)
            {
                throw NavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
            }
            ReadNavigationNode();
        }
        else
        {
            ReadNavigationNode();
        }
        return result;
    }

    public override string ReadElementString(string localname, string ns)
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadElementString(localname, ns);
        string result = string.Empty;
        if (MoveToContent() != XmlNodeType.Element)
        {
            throw NavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        if (LocalName != localname || NamespaceURI != ns)
        {
            throw NavigationShapeError($"Element '{localname}' with namespace name '{ns}' was not found.");
        }

        if (!IsEmptyElement)
        {
            result = ReadString();
            if (NodeType != XmlNodeType.EndElement)
            {
                throw NavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
            }
            ReadNavigationNode();
        }
        else
        {
            ReadNavigationNode();
        }

        return result;
    }

    public override void ReadEndElement()
    {
        if (!_normalizeParserFailures) { base.ReadEndElement(); return; }
        if (MoveToContent() != XmlNodeType.EndElement)
        {
            throw NavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        ReadNavigationNode();
    }

    public override bool IsStartElement()
    {
        if (!_normalizeParserFailures) return base.IsStartElement();
        return MoveToContent() == XmlNodeType.Element;
    }

    public override bool IsStartElement(string name)
    {
        if (!_normalizeParserFailures) return base.IsStartElement(name);
        return MoveToContent() == XmlNodeType.Element && Name == name;
    }

    public override bool IsStartElement(string localname, string ns)
    {
        if (!_normalizeParserFailures) return base.IsStartElement(localname, ns);
        return MoveToContent() == XmlNodeType.Element && LocalName == localname && NamespaceURI == ns;
    }

    public override bool ReadToFollowing(string name)
    {
        if (!_normalizeParserFailures) return base.ReadToFollowing(name);
        ArgumentException.ThrowIfNullOrEmpty(name);
        name = NameTable.Add(name);
        while (ReadNavigationNode())
        {
            if (NodeType == XmlNodeType.Element && ReferenceEquals(name, Name))
            {
                return true;
            }
        }
        return false;
    }

    public override bool ReadToFollowing(string localName, string namespaceURI)
    {
        if (!_normalizeParserFailures) return base.ReadToFollowing(localName, namespaceURI);
        ArgumentException.ThrowIfNullOrEmpty(localName);
        ArgumentNullException.ThrowIfNull(namespaceURI);
        localName = NameTable.Add(localName);
        namespaceURI = NameTable.Add(namespaceURI);
        while (ReadNavigationNode())
        {
            if (NodeType == XmlNodeType.Element && ReferenceEquals(localName, LocalName) && ReferenceEquals(namespaceURI, NamespaceURI))
            {
                return true;
            }
        }
        return false;
    }

    public override bool ReadToDescendant(string name)
    {
        if (!_normalizeParserFailures) return base.ReadToDescendant(name);
        ArgumentException.ThrowIfNullOrEmpty(name);
        int parentDepth = Depth;
        if (NodeType != XmlNodeType.Element)
        {
            if (ReadState == ReadState.Initial)
            {
                parentDepth--;
            }
            else
            {
                return false;
            }
        }
        else if (IsEmptyElement)
        {
            return false;
        }
        name = NameTable.Add(name);
        while (ReadNavigationNode() && Depth > parentDepth)
        {
            if (NodeType == XmlNodeType.Element && ReferenceEquals(name, Name))
            {
                return true;
            }
        }
        return false;
    }

    public override bool ReadToDescendant(string localName, string namespaceURI)
    {
        if (!_normalizeParserFailures) return base.ReadToDescendant(localName, namespaceURI);
        ArgumentException.ThrowIfNullOrEmpty(localName);
        ArgumentNullException.ThrowIfNull(namespaceURI);
        int parentDepth = Depth;
        if (NodeType != XmlNodeType.Element)
        {
            if (ReadState == ReadState.Initial)
            {
                parentDepth--;
            }
            else
            {
                return false;
            }
        }
        else if (IsEmptyElement)
        {
            return false;
        }
        localName = NameTable.Add(localName);
        namespaceURI = NameTable.Add(namespaceURI);
        while (ReadNavigationNode() && Depth > parentDepth)
        {
            if (NodeType == XmlNodeType.Element && ReferenceEquals(localName, LocalName) && ReferenceEquals(namespaceURI, NamespaceURI))
            {
                return true;
            }
        }
        return false;
    }

    public override bool ReadToNextSibling(string name)
    {
        if (!_normalizeParserFailures) return base.ReadToNextSibling(name);
        ArgumentException.ThrowIfNullOrEmpty(name);
        name = NameTable.Add(name);
        XmlNodeType nt;
        do
        {
            if (!SkipNavigationSubtree())
            {
                break;
            }
            nt = NodeType;
            if (nt == XmlNodeType.Element && ReferenceEquals(name, Name))
            {
                return true;
            }
        } while (nt != XmlNodeType.EndElement && !EOF);
        return false;
    }

    public override bool ReadToNextSibling(string localName, string namespaceURI)
    {
        if (!_normalizeParserFailures) return base.ReadToNextSibling(localName, namespaceURI);
        ArgumentException.ThrowIfNullOrEmpty(localName);
        ArgumentNullException.ThrowIfNull(namespaceURI);
        localName = NameTable.Add(localName);
        namespaceURI = NameTable.Add(namespaceURI);
        XmlNodeType nt;
        do
        {
            if (!SkipNavigationSubtree())
            {
                break;
            }
            nt = NodeType;
            if (nt == XmlNodeType.Element && ReferenceEquals(localName, LocalName) && ReferenceEquals(namespaceURI, NamespaceURI))
            {
                return true;
            }
        } while (nt != XmlNodeType.EndElement && !EOF);
        return false;
    }


    private bool SkipNavigationSubtree()
    {
        MoveToElement();
        if (NodeType == XmlNodeType.Element && !IsEmptyElement)
        {
            int depth = Depth;
            while (ReadNavigationNode() && depth < Depth)
            {
                // Validate every skipped node through the facade.
            }
            if (NodeType == XmlNodeType.EndElement)
                return ReadNavigationNode();
        }
        else
        {
            return ReadNavigationNode();
        }
        return false;
    }

    // Keep passive observations and noninteractive Skip unchanged. Only actual reads
    // enter the consuming-operation guard; method-shape errors never capture a fault.
    private bool ReadNavigationNode()
    {
        CheckStringCollectorOperation();
        return Read();
    }

    private XmlProcessingException NavigationShapeError(string message)
    {
        CheckStringCollectorOperation();
        return new XmlProcessingException(message, null, LineNumber, LinePosition, BaseURI);
    }
}
