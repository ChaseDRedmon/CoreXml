// Collection and conversion ordering adapted from .NET runtime v10.0.8 XmlReader.cs (MIT).
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See src/System.Text.Xml/DOTNET-LICENSE.txt.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace System.Text.Xml;

public abstract partial class CoreXmlReader
{
    public virtual object ReadContentAsObject()
    {
        CheckCompositeOperation();
        return ReadDirectContentValue<object>(nameof(ReadContentAsObject), "Object");
    }

    public virtual object ReadElementContentAsObject()
    {
        CheckCompositeOperation();
        return ReadDirectElementValue<object>(nameof(ReadElementContentAsObject), ReadContentAsObject);
    }

    public virtual object ReadElementContentAsObject(string localName, string namespaceURI)
    {
        CheckCompositeOperation();
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsObject();
    }

    public virtual bool ReadContentAsBoolean()
    {
        CheckCompositeOperation();
        return ReadDirectContentValue<bool>(nameof(ReadContentAsBoolean), "Boolean");
    }

    public virtual bool ReadElementContentAsBoolean()
    {
        CheckCompositeOperation();
        return ReadDirectElementValue<bool>(nameof(ReadElementContentAsBoolean), ReadContentAsBoolean);
    }

    public virtual bool ReadElementContentAsBoolean(string localName, string namespaceURI)
    {
        CheckCompositeOperation();
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsBoolean();
    }

    public virtual DateTime ReadContentAsDateTime()
    {
        CheckCompositeOperation();
        return ReadDirectContentValue<DateTime>(nameof(ReadContentAsDateTime), "DateTime");
    }

    public virtual DateTime ReadElementContentAsDateTime()
    {
        CheckCompositeOperation();
        return ReadDirectElementValue<DateTime>(nameof(ReadElementContentAsDateTime), ReadContentAsDateTime);
    }

    public virtual DateTime ReadElementContentAsDateTime(string localName, string namespaceURI)
    {
        CheckCompositeOperation();
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsDateTime();
    }

    public virtual DateTimeOffset ReadContentAsDateTimeOffset()
    {
        CheckCompositeOperation();
        return ReadDirectContentValue<DateTimeOffset>(nameof(ReadContentAsDateTimeOffset), "DateTimeOffset");
    }

    public virtual double ReadContentAsDouble()
    {
        CheckCompositeOperation();
        return ReadDirectContentValue<double>(nameof(ReadContentAsDouble), "Double");
    }

    public virtual double ReadElementContentAsDouble()
    {
        CheckCompositeOperation();
        return ReadDirectElementValue<double>(nameof(ReadElementContentAsDouble), ReadContentAsDouble);
    }

    public virtual double ReadElementContentAsDouble(string localName, string namespaceURI)
    {
        CheckCompositeOperation();
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsDouble();
    }

    public virtual float ReadContentAsFloat()
    {
        CheckCompositeOperation();
        return ReadDirectContentValue<float>(nameof(ReadContentAsFloat), "Float");
    }

    public virtual float ReadElementContentAsFloat()
    {
        CheckCompositeOperation();
        return ReadDirectElementValue<float>(nameof(ReadElementContentAsFloat), ReadContentAsFloat);
    }

    public virtual float ReadElementContentAsFloat(string localName, string namespaceURI)
    {
        CheckCompositeOperation();
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsFloat();
    }

    public virtual decimal ReadContentAsDecimal()
    {
        CheckCompositeOperation();
        return ReadDirectContentValue<decimal>(nameof(ReadContentAsDecimal), "Decimal");
    }

    public virtual decimal ReadElementContentAsDecimal()
    {
        CheckCompositeOperation();
        return ReadDirectElementValue<decimal>(nameof(ReadElementContentAsDecimal), ReadContentAsDecimal);
    }

    public virtual decimal ReadElementContentAsDecimal(string localName, string namespaceURI)
    {
        CheckCompositeOperation();
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsDecimal();
    }

    public virtual int ReadContentAsInt()
    {
        CheckCompositeOperation();
        return ReadDirectContentValue<int>(nameof(ReadContentAsInt), "Int");
    }

    public virtual int ReadElementContentAsInt()
    {
        CheckCompositeOperation();
        return ReadDirectElementValue<int>(nameof(ReadElementContentAsInt), ReadContentAsInt);
    }

    public virtual int ReadElementContentAsInt(string localName, string namespaceURI)
    {
        CheckCompositeOperation();
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsInt();
    }

    public virtual long ReadContentAsLong()
    {
        CheckCompositeOperation();
        return ReadDirectContentValue<long>(nameof(ReadContentAsLong), "Long");
    }

    public virtual long ReadElementContentAsLong()
    {
        CheckCompositeOperation();
        return ReadDirectElementValue<long>(nameof(ReadElementContentAsLong), ReadContentAsLong);
    }

    public virtual long ReadElementContentAsLong(string localName, string namespaceURI)
    {
        CheckCompositeOperation();
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsLong();
    }

    public virtual string ReadContentAsString()
    {
        CheckCompositeOperation();
        return ReadDirectContentValue<string>(nameof(ReadContentAsString), "String");
    }

    public virtual string ReadElementContentAsString()
    {
        CheckCompositeOperation();
        return ReadDirectElementValue<string>(nameof(ReadElementContentAsString), ReadContentAsString);
    }

    public virtual string ReadElementContentAsString(string localName, string namespaceURI)
    {
        CheckCompositeOperation();
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAsString();
    }

    // Compatibility collection ordering adapted from .NET runtime v10.0.8 XmlReader.cs (MIT).
    // See src/System.Text.Xml/DOTNET-LICENSE.txt.
    private T ReadDirectContentValue<T>(string methodName, string typeLabel)
    {
        // Collect outside the lexical catch: caller and transport failures are not conversions.
        string content = ReadDirectContentString(methodName);
        try
        {
            return ParseDirectScalar<T>(content);
        }
        catch (FormatException error)
        {
            ThrowHelper.ThrowXmlProcessingException($"Content cannot be converted to the type {typeLabel}.",
                error, LineNumber, LinePosition, BaseURI);
            return default!;
        }
    }

    private static T ParseDirectScalar<T>(string content) =>
        (T)Scalar.Parse(content, typeof(T) == typeof(object) ? typeof(string) : typeof(T));

    private T ReadDirectElementValue<T>(string methodName, Func<T> readContent)
    {
        if (!StartDirectElementContent(methodName))
            // Empty elements advance before conversion and retain the raw lexical exception.
            return ParseDirectScalar<T>(string.Empty);

        T content = readContent();
        FinishDirectElementContent();
        return content;
    }

    private string ReadDirectContentString(string methodName)
    {
        CheckContentOperation();
        if (NodeType is not (CoreXmlNodeType.Attribute or CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or
            CoreXmlNodeType.EntityReference or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.Comment or
            CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.EndElement or CoreXmlNodeType.EndEntity))
            ThrowStringCollectorNodeError(methodName, elementContent: false);

        if (NodeType == CoreXmlNodeType.Attribute) return Value;
        string? first = null;
        StringBuilder? combined = null;
        while (true)
        {
            CoreXmlNodeType kind = NodeType;
            if (kind is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                // Value observes only the remainder after a partial value-chunk read.
                string part = Value;
                if (first is null) first = part;
                else (combined ??= new StringBuilder(first)).Append(part);
            }
            else if (kind == CoreXmlNodeType.EntityReference && CanResolveEntity)
                ResolveEntity();
            else if (kind is not (CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.EndEntity))
                break;

            // Attribute-value text must stay on its attribute, not advance the document.
            if (AttributeCount == 0)
            {
                if (!Read()) break;
            }
            else if (!ReadAttributeValue()) break;
        }
        return combined?.ToString() ?? first ?? string.Empty;
    }

    private bool StartDirectElementContent(string methodName)
    {
        CheckContentOperation();
        if (NodeType != CoreXmlNodeType.Element)
            ThrowStringCollectorNodeError(methodName, elementContent: true);

        bool empty = IsEmptyElement;
        Read();
        if (empty) return false;
        if (NodeType == CoreXmlNodeType.EndElement)
        {
            Read();
            return false;
        }
        if (NodeType == CoreXmlNodeType.Element)
            ThrowHelper.ThrowXmlProcessingException("ReadElementContentAs() methods cannot be called on an element that has child elements.",
                null, LineNumber, LinePosition, BaseURI);
        return true;
    }

    private void FinishDirectElementContent()
    {
        ThrowIfReaderFailed();
        if (NodeType != CoreXmlNodeType.EndElement)
            // The prior finishing diagnostic carries no source location.
            ThrowHelper.ThrowXmlProcessingException($"'{NodeType}' is an invalid XmlNodeType.");
        Read();
    }

    private void CheckDirectElementName(string localName, string namespaceURI)
    {
        ArgumentException.ThrowIfNullOrEmpty(localName);
        ArgumentNullException.ThrowIfNull(namespaceURI);
        CheckContentOperation();
        if (NodeType != CoreXmlNodeType.Element)
            ThrowHelper.ThrowXmlProcessingException($"'{NodeType}' is an invalid XmlNodeType.",
                null, LineNumber, LinePosition, BaseURI);
        if (!string.Equals(LocalName, localName, StringComparison.Ordinal) || !string.Equals(NamespaceURI, namespaceURI, StringComparison.Ordinal))
            ThrowHelper.ThrowXmlProcessingException($"Element '{localName}' with namespace name '{namespaceURI}' was not found.",
                null, LineNumber, LinePosition, BaseURI);
    }

    private void CheckContentOperation()
    {
        CheckReaderOperation();
        ThrowIfReaderFailed();
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowStringCollectorNodeError(string methodName, bool elementContent)
    {
        string message = $"The {methodName} method is not supported on node type {NodeType}.";
        if (!elementContent) message += " If you want to read typed content of an element, use the ReadElementContentAs method.";
        throw new InvalidOperationException(message + string.Create(CultureInfo.InvariantCulture, $" Line {LineNumber}, position {LinePosition}."));
    }
    public virtual object ReadElementContentAs(Type returnType, ICoreXmlNamespaceResolver namespaceResolver)
    {
        CheckCompositeOperation();

        if (!StartDirectElementContent(nameof(ReadElementContentAs)))
            return ConvertGenericContent(string.Empty, returnType, namespaceResolver, emptyElement: true);

        object content = ReadContentAs(returnType, namespaceResolver);
        FinishDirectElementContent();
        return content;
    }

    public virtual object ReadElementContentAs(Type returnType, ICoreXmlNamespaceResolver namespaceResolver, string localName, string namespaceURI)
    {
        CheckCompositeOperation();
        CheckDirectElementName(localName, namespaceURI);
        return ReadElementContentAs(returnType, namespaceResolver);
    }


    public virtual object ReadContentAs(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver)
    {
        CheckCompositeOperation();
        string content = ReadDirectContentString(nameof(ReadContentAs));
        try
        {
            object result = ConvertGenericContent(content, returnType, namespaceResolver, emptyElement: false);
            ThrowIfReaderFailed();
            return result;
        }
        catch (Exception error) when (error is FormatException or InvalidCastException)
        {
            ThrowIfReaderFailed();
            string? typeLabel;
            try { typeLabel = returnType.ToString(); }
            catch { ThrowIfReaderFailed(); throw; }
            ThrowIfReaderFailed();
            ThrowHelper.ThrowXmlProcessingException($"Content cannot be converted to the type {typeLabel}.",
                error, LineNumber, LinePosition);
            return null!;
        }
    }

    protected virtual object ConvertGenericContent(string value, Type returnType,
        ICoreXmlNamespaceResolver? namespaceResolver, bool emptyElement)
    {
        ThrowIfReaderFailed();
        if (returnType == typeof(XmlExpandedName))
        {
            if (emptyElement) ThrowHelper.ThrowFormatException("The empty string '' is not a valid name.");
            return ParseExpandedName(value.AsSpan().Trim(" \t\r\n"), namespaceResolver);
        }
        if (returnType == typeof(XmlExpandedName[]))
        {
            ReadOnlySpan<char> text = value;
            var names = new XmlExpandedName[ReaderContentConversion.CountListItems(text)];
            for (int i = 0; i < names.Length; i++)
                names[i] = ParseExpandedName(ReaderContentConversion.NextListItem(ref text), namespaceResolver);
            return names;
        }
        return ReaderContentConversion.ChangeType(value, returnType);
    }

    private XmlExpandedName ParseExpandedName(ReadOnlySpan<char> name, ICoreXmlNamespaceResolver? namespaceResolver)
    {
        int colon = name.IndexOf(':');
        ReadOnlySpan<char> prefix = colon < 0 ? ReadOnlySpan<char>.Empty : name[..colon];
        ReadOnlySpan<char> local = name[(colon + 1)..];
        bool fourth = Settings?.XmlEdition == Xml10Edition.Fourth;
        if (!Internal.XmlNameCharacters.IsNCName(local, fourth) ||
            (colon >= 0 && !Internal.XmlNameCharacters.IsNCName(prefix, fourth)))
            ThrowHelper.ThrowFormatException("The content is not a valid XML qualified name.");
        string? ns = namespaceResolver is null || ReferenceEquals(namespaceResolver, this)
            ? LookupNamespace(prefix)
            : namespaceResolver.LookupNamespace(prefix.IsEmpty ? string.Empty : prefix.ToString());
        ThrowIfReaderFailed();
        if (ns is null || (prefix.Length != 0 && ns.Length == 0))
            ThrowHelper.ThrowInvalidCastException("The QName has no namespace binding in the supplied context.");
        return new XmlExpandedName(local.ToString(), ns!);
    }
}
