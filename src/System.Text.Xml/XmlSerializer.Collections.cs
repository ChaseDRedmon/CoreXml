using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

public static partial class XmlSerializer
{
    private static string ResolveCollectionRuleDefaultName(Type itemType, XmlSerializerOptions options)
    {
        XmlTypeInfo? ignored = null;
        return RootName(itemType, options, ref ignored).Name;
    }

    private static void ResolveCollectionItemForWrite(
        object? item,
        Type declaredItemType,
        string? fallbackItemName,
        string? fallbackItemNs,
        XmlCollectionItemRule[]? rules,
        int nestingLevel,
        XmlSerializerOptions options,
        out string elementName,
        out string elementNamespace,
        out Type writeType,
        out bool skipNullItem)
    {
        if (rules is null)
        {
            elementName = fallbackItemName ?? "Item";
            elementNamespace = fallbackItemNs ?? string.Empty;
            writeType = declaredItemType;
            skipNullItem = false;
            return;
        }

        XmlCollectionItemRule? defaultRule = null;
        XmlCollectionItemRule? singleRule = null;
        int rulesAtLevel = 0;
        bool hasTypedRules = false;
        for (int i = 0; i < rules.Length; i++)
        {
            XmlCollectionItemRule r = rules[i];
            if (r.NestingLevel != nestingLevel) continue;
            rulesAtLevel++;
            singleRule = r;
            if (r.ItemType is null) defaultRule = r;
            else hasTypedRules = true;
        }

        if (rulesAtLevel == 0)
        {
            elementName = (nestingLevel == 0 ? fallbackItemName : null) ?? "Item";
            elementNamespace = (nestingLevel == 0 ? fallbackItemNs : null) ?? string.Empty;
            writeType = declaredItemType;
            skipNullItem = false;
            return;
        }

        if (item is null)
        {
            XmlCollectionItemRule? nullRule = defaultRule ?? (rulesAtLevel == 1 ? singleRule : null);
            if (nullRule is null)
            {
                // Multi-typed level with no untyped rule: pick first nullable rule, or skip if all are non-nullable.
                for (int i = 0; i < rules.Length; i++)
                {
                    if (rules[i].NestingLevel == nestingLevel && rules[i].IsNullable)
                    {
                        nullRule = rules[i];
                        break;
                    }
                }
                if (nullRule is null)
                {
                    elementName = string.Empty;
                    elementNamespace = string.Empty;
                    writeType = declaredItemType;
                    skipNullItem = true;
                    return;
                }
            }
            if (!nullRule.IsNullable)
            {
                elementName = string.Empty;
                elementNamespace = string.Empty;
                writeType = declaredItemType;
                skipNullItem = true;
                return;
            }
            skipNullItem = false;
            elementName = nullRule.ElementName
                ?? (nullRule.ItemType is not null ? ResolveCollectionRuleDefaultName(nullRule.ItemType, options) : (nestingLevel == 0 ? fallbackItemName : null) ?? "Item");
            elementNamespace = nullRule.NamespaceUri ?? (nestingLevel == 0 ? fallbackItemNs : null) ?? string.Empty;
            writeType = nullRule.ItemType ?? declaredItemType;
            return;
        }

        skipNullItem = false;
        if (hasTypedRules)
        {
            Type runtimeType = item.GetType();
            for (int i = 0; i < rules.Length; i++)
            {
                XmlCollectionItemRule r = rules[i];
                if (r.NestingLevel != nestingLevel || r.ItemType is null) continue;
                Type ruleActual = Nullable.GetUnderlyingType(r.ItemType) ?? r.ItemType;
                if (ruleActual == runtimeType)
                {
                    elementName = r.ElementName ?? ResolveCollectionRuleDefaultName(r.ItemType, options);
                    elementNamespace = r.NamespaceUri ?? (nestingLevel == 0 ? fallbackItemNs : null) ?? string.Empty;
                    writeType = r.ItemType;
                    return;
                }
            }
            Type declaredActual = Nullable.GetUnderlyingType(declaredItemType) ?? declaredItemType;
            if (defaultRule is not null && runtimeType == declaredActual)
            {
                elementName = defaultRule.ElementName ?? (nestingLevel == 0 ? fallbackItemName : null) ?? "Item";
                elementNamespace = defaultRule.NamespaceUri ?? (nestingLevel == 0 ? fallbackItemNs : null) ?? string.Empty;
                writeType = declaredItemType;
                return;
            }
            ThrowHelper.ThrowNotSupportedException(
                string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Collection item runtime type '{runtimeType}' is not declared by [XmlArrayItem] at nesting level {nestingLevel}."));
        }

        elementName = defaultRule?.ElementName ?? (nestingLevel == 0 ? fallbackItemName : null) ?? "Item";
        elementNamespace = defaultRule?.NamespaceUri ?? (nestingLevel == 0 ? fallbackItemNs : null) ?? string.Empty;
        writeType = declaredItemType;
    }

    private static bool TryMatchCollectionItemForRead(
        string localName,
        string namespaceUri,
        Type declaredItemType,
        string? fallbackItemName,
        string? fallbackItemNs,
        XmlCollectionItemRule[]? rules,
        int nestingLevel,
        XmlSerializerOptions options,
        out Type targetItemType,
        out bool allowNil)
    {
        if (rules is null)
        {
            string expected = fallbackItemName ?? "Item";
            string expectedNs = fallbackItemNs ?? string.Empty;
            targetItemType = declaredItemType;
            allowNil = true;
            return string.Equals(localName, expected, StringComparison.Ordinal) &&
                   string.Equals(namespaceUri, expectedNs, StringComparison.Ordinal);
        }

        bool hasRulesAtLevel = false;
        XmlCollectionItemRule? matchedDefault = null;
        for (int i = 0; i < rules.Length; i++)
        {
            XmlCollectionItemRule r = rules[i];
            if (r.NestingLevel != nestingLevel) continue;
            hasRulesAtLevel = true;
            string effectiveName = r.ElementName
                ?? (r.ItemType is not null
                    ? ResolveCollectionRuleDefaultName(r.ItemType, options)
                    : (nestingLevel == 0 ? fallbackItemName : null) ?? "Item");
            string effectiveNs = r.NamespaceUri ?? (nestingLevel == 0 ? fallbackItemNs : null) ?? string.Empty;
            if (string.Equals(localName, effectiveName, StringComparison.Ordinal) &&
                string.Equals(namespaceUri, effectiveNs, StringComparison.Ordinal))
            {
                if (r.ItemType is not null)
                {
                    targetItemType = r.ItemType;
                    allowNil = r.IsNullable;
                    return true;
                }
                matchedDefault ??= r;
            }
        }

        if (matchedDefault is not null)
        {
            targetItemType = declaredItemType;
            allowNil = matchedDefault.IsNullable;
            return true;
        }

        if (!hasRulesAtLevel)
        {
            string expected = (nestingLevel == 0 ? fallbackItemName : null) ?? "Item";
            string expectedNs = (nestingLevel == 0 ? fallbackItemNs : null) ?? string.Empty;
            targetItemType = declaredItemType;
            allowNil = true;
            return string.Equals(localName, expected, StringComparison.Ordinal) &&
                   string.Equals(namespaceUri, expectedNs, StringComparison.Ordinal);
        }

        targetItemType = declaredItemType;
        allowNil = true;
        return false;
    }
}
