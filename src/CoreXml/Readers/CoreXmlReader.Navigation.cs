// Compatibility navigation adapted from .NET runtime v10.0.8 XmlReader.cs (MIT).
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See src/CoreXml/DOTNET-LICENSE.txt.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;

namespace CoreXml;

// Common navigation uses only the primitive cursor; no parser or framework fallback.
public abstract partial class CoreXmlReader
{
    public virtual void Skip()
    {
        if (ReadState != CoreXmlReadState.Interactive)
        {
            return;
        }
        SkipNavigationSubtree();
    }

    public virtual string ReadString()
    {
        CheckCompositeOperation();
        if (ReadState != CoreXmlReadState.Interactive)
        {
            return string.Empty;
        }
        MoveToElement();
        if (NodeType == CoreXmlNodeType.Element)
        {
            if (IsEmptyElement)
            {
                return string.Empty;
            }

            if (!ReadNavigationNode())
            {
                ThrowHelper.ThrowInvalidOperationException("Operation is not valid due to the current state of the object.");
            }
            if (NodeType == CoreXmlNodeType.EndElement)
            {
                return string.Empty;
            }
        }
        StringBuilder? result = null;
        while (NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
        {
            (result ??= new StringBuilder()).Append(Value);
            if (!ReadNavigationNode())
            {
                break;
            }
        }
        return result?.ToString() ?? string.Empty;
    }

    public virtual CoreXmlNodeType MoveToContent()
    {
        do
        {
            switch (NodeType)
            {
                case CoreXmlNodeType.Attribute:
                    MoveToElement();
                    return NodeType;
                case CoreXmlNodeType.Element:
                case CoreXmlNodeType.EndElement:
                case CoreXmlNodeType.CDATA:
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.EntityReference:
                case CoreXmlNodeType.EndEntity:
                    return NodeType;
            }
        } while (ReadNavigationNode());
        return NodeType;
    }

    public virtual void ReadStartElement()
    {
        if (MoveToContent() != CoreXmlNodeType.Element)
        {
            ThrowNavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        ReadNavigationNode();
    }

    public virtual void ReadStartElement(string name)
    {
        if (MoveToContent() != CoreXmlNodeType.Element)
        {
            ThrowNavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        if (string.Equals(Name, name, StringComparison.Ordinal))
        {
            ReadNavigationNode();
        }
        else
        {
            ThrowNavigationShapeError($"Element '{name}' was not found.");
        }
    }

    public virtual void ReadStartElement(string localname, string ns)
    {
        if (MoveToContent() != CoreXmlNodeType.Element)
        {
            ThrowNavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        if (string.Equals(LocalName, localname, StringComparison.Ordinal) && string.Equals(NamespaceURI, ns, StringComparison.Ordinal))
        {
            ReadNavigationNode();
        }
        else
        {
            ThrowNavigationShapeError($"Element '{localname}' with namespace name '{ns}' was not found.");
        }
    }

    public virtual string ReadElementString()
    {
        CheckCompositeOperation();
        string result = string.Empty;

        if (MoveToContent() != CoreXmlNodeType.Element)
        {
            ThrowNavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        if (!IsEmptyElement)
        {
            ReadNavigationNode();
            result = ReadString();
            if (NodeType != CoreXmlNodeType.EndElement)
            {
                ThrowNavigationShapeError($"Unexpected node type {NodeType}. ReadElementString method can only be called on elements with simple or empty content.");
            }
            ReadNavigationNode();
        }
        else
        {
            ReadNavigationNode();
        }
        return result;
    }

    public virtual string ReadElementString(string name)
    {
        CheckCompositeOperation();
        string result = string.Empty;

        if (MoveToContent() != CoreXmlNodeType.Element)
        {
            ThrowNavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        if (!string.Equals(Name, name, StringComparison.Ordinal))
        {
            ThrowNavigationShapeError($"Element '{name}' was not found.");
        }

        if (!IsEmptyElement)
        {
            result = ReadString();
            if (NodeType != CoreXmlNodeType.EndElement)
            {
                ThrowNavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
            }
            ReadNavigationNode();
        }
        else
        {
            ReadNavigationNode();
        }
        return result;
    }

    public virtual string ReadElementString(string localname, string ns)
    {
        CheckCompositeOperation();
        string result = string.Empty;
        if (MoveToContent() != CoreXmlNodeType.Element)
        {
            ThrowNavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        if (!string.Equals(LocalName, localname, StringComparison.Ordinal) || !string.Equals(NamespaceURI, ns, StringComparison.Ordinal))
        {
            ThrowNavigationShapeError($"Element '{localname}' with namespace name '{ns}' was not found.");
        }

        if (!IsEmptyElement)
        {
            result = ReadString();
            if (NodeType != CoreXmlNodeType.EndElement)
            {
                ThrowNavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
            }
            ReadNavigationNode();
        }
        else
        {
            ReadNavigationNode();
        }

        return result;
    }

    public virtual void ReadEndElement()
    {
        if (MoveToContent() != CoreXmlNodeType.EndElement)
        {
            ThrowNavigationShapeError($"'{NodeType}' is an invalid XmlNodeType.");
        }
        ReadNavigationNode();
    }

    public virtual bool IsStartElement()
    {
        return MoveToContent() == CoreXmlNodeType.Element;
    }

    public virtual bool IsStartElement(string name)
    {
        return MoveToContent() == CoreXmlNodeType.Element && string.Equals(Name, name, StringComparison.Ordinal);
    }

    public virtual bool IsStartElement(string localname, string ns)
    {
        return MoveToContent() == CoreXmlNodeType.Element && string.Equals(LocalName, localname, StringComparison.Ordinal) && string.Equals(NamespaceURI, ns, StringComparison.Ordinal);
    }

    public virtual bool ReadToFollowing(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        name = NameTable.Add(name);
        while (ReadNavigationNode())
        {
            if (NodeType == CoreXmlNodeType.Element && ReferenceEquals(name, Name))
            {
                return true;
            }
        }
        return false;
    }

    public virtual bool ReadToFollowing(string localName, string namespaceURI)
    {
        ArgumentException.ThrowIfNullOrEmpty(localName);
        ArgumentNullException.ThrowIfNull(namespaceURI);
        localName = NameTable.Add(localName);
        namespaceURI = NameTable.Add(namespaceURI);
        while (ReadNavigationNode())
        {
            if (NodeType == CoreXmlNodeType.Element && ReferenceEquals(localName, LocalName) && ReferenceEquals(namespaceURI, NamespaceURI))
            {
                return true;
            }
        }
        return false;
    }

    public virtual bool ReadToDescendant(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        int parentDepth = Depth;
        if (NodeType != CoreXmlNodeType.Element)
        {
            if (ReadState == CoreXmlReadState.Initial)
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
            if (NodeType == CoreXmlNodeType.Element && ReferenceEquals(name, Name))
            {
                return true;
            }
        }
        return false;
    }

    public virtual bool ReadToDescendant(string localName, string namespaceURI)
    {
        ArgumentException.ThrowIfNullOrEmpty(localName);
        ArgumentNullException.ThrowIfNull(namespaceURI);
        int parentDepth = Depth;
        if (NodeType != CoreXmlNodeType.Element)
        {
            if (ReadState == CoreXmlReadState.Initial)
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
            if (NodeType == CoreXmlNodeType.Element && ReferenceEquals(localName, LocalName) && ReferenceEquals(namespaceURI, NamespaceURI))
            {
                return true;
            }
        }
        return false;
    }

    public virtual bool ReadToNextSibling(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        name = NameTable.Add(name);
        CoreXmlNodeType nt;
        do
        {
            if (!SkipNavigationSubtree())
            {
                break;
            }
            nt = NodeType;
            if (nt == CoreXmlNodeType.Element && ReferenceEquals(name, Name))
            {
                return true;
            }
        } while (nt != CoreXmlNodeType.EndElement && !EOF);
        return false;
    }

    public virtual bool ReadToNextSibling(string localName, string namespaceURI)
    {
        ArgumentException.ThrowIfNullOrEmpty(localName);
        ArgumentNullException.ThrowIfNull(namespaceURI);
        localName = NameTable.Add(localName);
        namespaceURI = NameTable.Add(namespaceURI);
        CoreXmlNodeType nt;
        do
        {
            if (!SkipNavigationSubtree())
            {
                break;
            }
            nt = NodeType;
            if (nt == CoreXmlNodeType.Element && ReferenceEquals(localName, LocalName) && ReferenceEquals(namespaceURI, NamespaceURI))
            {
                return true;
            }
        } while (nt != CoreXmlNodeType.EndElement && !EOF);
        return false;
    }


    private bool SkipNavigationSubtree()
    {
        MoveToElement();
        if (NodeType == CoreXmlNodeType.Element && !IsEmptyElement)
        {
            int depth = Depth;
            while (ReadNavigationNode() && depth < Depth)
            {
                // Consume every skipped node through the primitive cursor.
            }
            if (NodeType == CoreXmlNodeType.EndElement)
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
        CheckContentOperation();
        return Read();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowNavigationShapeError(string message)
    {
        CheckContentOperation();
        throw new XmlProcessingException(message, null, LineNumber, LinePosition, BaseURI);
    }
}
