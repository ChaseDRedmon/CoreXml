using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace System.Text.Xml.Serialization.Metadata;

public sealed partial class ReflectionXmlTypeInfoResolver
{
    private static bool TryGetXmlTextAttribute(MemberInfo member, out Type? textType)
    {
        textType = null;
        if (member.GetCustomAttribute<XmlTextAttribute>(inherit: false) is { } stxText)
        {
            textType = stxText.Type;
            return true;
        }
        if (member.GetCustomAttribute<System.Xml.Serialization.XmlTextAttribute>(inherit: false) is { } bclText)
        {
            textType = bclText.Type;
            return true;
        }
        return false;
    }

    private static bool IsAlwaysIgnoredMember(MemberInfo member)
    {
        if (member.GetCustomAttribute<XmlIgnoreAttribute>(inherit: false) is { Condition: XmlIgnoreCondition.Always })
            return true;
        if (member.IsDefined(typeof(System.Xml.Serialization.XmlIgnoreAttribute), inherit: false))
            return true;
        return false;
    }

    private static bool IsMixedContentCandidate(MemberInfo member, Type memberType)
    {
        if (IsAlwaysIgnoredMember(member))
            return false;
        if (!TryGetXmlTextAttribute(member, out _))
            return false;

        if (XmlMixedContentInfo.IsSupportedNodeListCollectionType(memberType))
            return true;

        if (XmlMixedContentInfo.IsSupportedTypedChoiceCollectionType(memberType))
        {
            bool hasElement = member.IsDefined(typeof(XmlElementAttribute), inherit: false) ||
                              member.IsDefined(typeof(System.Xml.Serialization.XmlElementAttribute), inherit: false);
            bool hasAnyElement = member.IsDefined(typeof(XmlAnyElementAttribute), inherit: false) ||
                                 member.IsDefined(typeof(System.Xml.Serialization.XmlAnyElementAttribute), inherit: false);
            return hasElement || hasAnyElement;
        }

        return false;
    }

    [RequiresUnreferencedCode("Reflection mixed-content resolution constructs XmlChoiceBranch metadata for runtime types.")]
    private static XmlTypeInfo AttachMixedContent(
        XmlTypeInfo info,
        Type ownerType,
        PropertyInfo? mixedProperty,
        FieldInfo? mixedField)
    {
        if (mixedProperty is null && mixedField is null)
            return info;

        MemberInfo member = mixedProperty is not null ? (MemberInfo)mixedProperty : mixedField!;
        Type memberType = mixedProperty is not null ? mixedProperty.PropertyType : mixedField!.FieldType;

        if (TryGetXmlTextAttribute(member, out Type? declaredTextType) &&
            declaredTextType is not null && declaredTextType != typeof(string))
        {
            throw new InvalidOperationException($"Mixed-content [XmlText] member '{member.Name}' on '{ownerType}' only supports string text (found '{declaredTextType}').");
        }

        if (member.IsDefined(typeof(XmlAttributeAttribute), inherit: false) ||
            member.IsDefined(typeof(System.Xml.Serialization.XmlAttributeAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlArrayAttribute), inherit: false) ||
            member.IsDefined(typeof(System.Xml.Serialization.XmlArrayAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlArrayItemAttribute), inherit: false) ||
            member.IsDefined(typeof(System.Xml.Serialization.XmlArrayItemAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlAnyAttributeAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlChoiceIdentifierAttribute), inherit: false) ||
            member.IsDefined(typeof(System.Xml.Serialization.XmlChoiceIdentifierAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlExtensionDataAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlNamespaceDeclarationsAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlConverterAttribute), inherit: false))
        {
            throw new InvalidOperationException($"Mixed-content member '{member.Name}' on '{ownerType}' has conflicting XML mapping attributes.");
        }

        Func<object, object?> get;
        Action<object, object?>? set = null;
        if (mixedProperty is not null)
        {
            if (mixedProperty.GetMethod is null || mixedProperty.GetIndexParameters().Length != 0)
                throw new InvalidOperationException($"Mixed-content property '{mixedProperty.Name}' on '{ownerType}' requires a non-indexed getter.");
            var getInvoker = MethodInvoker.Create(mixedProperty.GetMethod);
            get = o =>
            {
                try { return getInvoker.Invoke(o); }
                catch (Exception ex) { throw new TargetInvocationException(ex); }
            };
            if (mixedProperty.SetMethod is { } setMethod)
            {
                var setInvoker = MethodInvoker.Create(setMethod);
                set = (o, v) =>
                {
                    try { setInvoker.Invoke(o, v); }
                    catch (Exception ex) { throw new TargetInvocationException(ex); }
                };
            }
        }
        else
        {
            get = mixedField!.GetValue;
            if (!mixedField.IsInitOnly)
                set = mixedField.SetValue;
        }

        if (XmlMixedContentInfo.IsSupportedNodeListCollectionType(memberType))
        {
            if (member.IsDefined(typeof(XmlElementAttribute), inherit: false) ||
                member.IsDefined(typeof(System.Xml.Serialization.XmlElementAttribute), inherit: false) ||
                member.IsDefined(typeof(XmlAnyElementAttribute), inherit: false) ||
                member.IsDefined(typeof(System.Xml.Serialization.XmlAnyElementAttribute), inherit: false))
            {
                throw new InvalidOperationException($"XmlNode mixed-content member '{member.Name}' on '{ownerType}' cannot combine [XmlElement] or [XmlAnyElement] attributes.");
            }
            return info.WithMixedContent(XmlMixedContentInfo.CreateNodeList(memberType, get, set));
        }

        // TypedChoice mixed content: extract STX (precedence) or BCL [XmlElement] branches + optional [XmlAnyElement].
        var stxElems = member.GetCustomAttributes<XmlElementAttribute>(inherit: false).ToArray();
        var bclElems = member.GetCustomAttributes<System.Xml.Serialization.XmlElementAttribute>(inherit: false).ToArray();
        var branches = new List<XmlChoiceBranch>();
        if (stxElems.Length > 0)
        {
            for (int i = 0; i < stxElems.Length; i++)
            {
                XmlElementAttribute ea = stxElems[i];
                if (ea.Type is null)
                    throw new InvalidOperationException($"Mixed-content [XmlElement] on '{member.Name}' requires an explicit Type argument.");
                string bName = string.IsNullOrEmpty(ea.Name)
                    ? Internal.XmlNameCharacters.EncodeLocalName(ea.Type.Name)
                    : ea.Name;
                branches.Add(new XmlChoiceBranch(bName, ea.Type, ea.Namespace ?? string.Empty));
            }
        }
        else if (bclElems.Length > 0)
        {
            for (int i = 0; i < bclElems.Length; i++)
            {
                System.Xml.Serialization.XmlElementAttribute ea = bclElems[i];
                if (ea.Type is null)
                    throw new InvalidOperationException($"Mixed-content [XmlElement] on '{member.Name}' requires an explicit Type argument.");
                string bName = string.IsNullOrEmpty(ea.ElementName)
                    ? Internal.XmlNameCharacters.EncodeLocalName(ea.Type.Name)
                    : ea.ElementName;
                branches.Add(new XmlChoiceBranch(bName, ea.Type, ea.Namespace ?? string.Empty));
            }
        }

        bool allowsAny = member.IsDefined(typeof(XmlAnyElementAttribute), inherit: false) ||
                         member.IsDefined(typeof(System.Xml.Serialization.XmlAnyElementAttribute), inherit: false);

        return info.WithMixedContent(XmlMixedContentInfo.CreateTypedChoice(memberType, get, set, branches, allowsAny));
    }
}
