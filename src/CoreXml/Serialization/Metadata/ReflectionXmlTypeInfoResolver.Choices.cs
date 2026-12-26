using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using CoreXml.Internal;

namespace CoreXml.Serialization.Metadata;

public sealed partial class ReflectionXmlTypeInfoResolver
{
    private readonly record struct ChoiceElementSpec(string? Name, string Namespace, Type? Type, bool IsUnwrapped);

    private static bool HasDeclaredElementOrChoiceAttribute(MemberInfo member) =>
        Attribute.IsDefined(member, typeof(XmlChoiceIdentifierAttribute), inherit: false) ||
        Attribute.IsDefined(member, typeof(System.Xml.Serialization.XmlChoiceIdentifierAttribute), inherit: false) ||
        Attribute.IsDefined(member, typeof(XmlElementAttribute), inherit: false) ||
        Attribute.IsDefined(member, typeof(System.Xml.Serialization.XmlElementAttribute), inherit: false);

    private static string? GetChoiceIdentifierMemberName(MemberInfo member)
    {
        bool inherit = !HasDeclaredElementOrChoiceAttribute(member);
        var stxAttr = member.GetCustomAttribute<XmlChoiceIdentifierAttribute>(inherit);
        var bclAttr = member.GetCustomAttribute<System.Xml.Serialization.XmlChoiceIdentifierAttribute>(inherit);
        if (stxAttr is not null && bclAttr is not null)
            throw new InvalidOperationException($"Member '{member.Name}' cannot declare both CoreXml.Serialization.XmlChoiceIdentifierAttribute and System.Xml.Serialization.XmlChoiceIdentifierAttribute.");
        if (stxAttr is not null)
        {
            if (string.IsNullOrWhiteSpace(stxAttr.MemberName))
                throw new InvalidOperationException($"[XmlChoiceIdentifier] on '{member.Name}' requires a non-empty MemberName.");
            return stxAttr.MemberName;
        }
        if (bclAttr is not null)
        {
            if (string.IsNullOrWhiteSpace(bclAttr.MemberName))
                throw new InvalidOperationException($"[XmlChoiceIdentifier] on '{member.Name}' requires a non-empty MemberName.");
            return bclAttr.MemberName;
        }
        return null;
    }

    private static bool TryExtractChoiceElements(
        MemberInfo member,
        string? choiceIdentifierMemberName,
        out ChoiceElementSpec[] specs,
        out XmlElementAttribute? singleStxElement)
    {
        bool inherit = !HasDeclaredElementOrChoiceAttribute(member);
        var stxElements = member.GetCustomAttributes<XmlElementAttribute>(inherit).ToArray();
        var bclElements = member.GetCustomAttributes<System.Xml.Serialization.XmlElementAttribute>(inherit).ToArray();

        if (stxElements.Length > 0)
        {
            bool isChoice = stxElements.Length > 1 || choiceIdentifierMemberName is not null || stxElements[0].Type is not null;
            if (!isChoice)
            {
                specs = [];
                singleStxElement = stxElements[0];
                return false;
            }
            singleStxElement = null;
            specs = new ChoiceElementSpec[stxElements.Length];
            for (int i = 0; i < stxElements.Length; i++)
            {
                var a = stxElements[i];
                specs[i] = new ChoiceElementSpec(
                    string.IsNullOrEmpty(a.Name) ? null : a.Name,
                    a.Namespace ?? "",
                    a.Type,
                    a.IsUnwrapped);
            }
            return true;
        }

        singleStxElement = null;
        if (bclElements.Length > 0)
        {
            bool isChoice = bclElements.Length > 1 || choiceIdentifierMemberName is not null || bclElements[0].Type is not null;
            if (!isChoice)
            {
                specs = [];
                return false;
            }
            specs = new ChoiceElementSpec[bclElements.Length];
            for (int i = 0; i < bclElements.Length; i++)
            {
                var a = bclElements[i];
                specs[i] = new ChoiceElementSpec(
                    string.IsNullOrEmpty(a.ElementName) ? null : a.ElementName,
                    a.Namespace ?? "",
                    a.Type,
                    IsUnwrapped: false);
            }
            return true;
        }

        if (choiceIdentifierMemberName is not null)
            throw new InvalidOperationException($"Member '{member.Name}' declares [XmlChoiceIdentifier] without any [XmlElement] choice branches.");

        specs = [];
        return false;
    }

    [RequiresUnreferencedCode("Reflection choice discovery inspects instance properties and fields across the inheritance hierarchy.")]
    private static void DiscoverChoiceIdentifierTargets(
        Type ownerType,
        PropertyInfo[] properties,
        List<FieldInfo> includedFields,
        out Dictionary<(Module Module, int MetadataToken), MemberInfo> choiceToTarget,
        out HashSet<(Module Module, int MetadataToken)> excludedTargets)
    {
        choiceToTarget = new Dictionary<(Module, int), MemberInfo>();
        excludedTargets = new HashSet<(Module, int)>();

        foreach (PropertyInfo p in properties)
        {
            if (GetChoiceIdentifierMemberName(p) is { } targetName)
                RegisterChoiceTarget(ownerType, p, targetName, choiceToTarget, excludedTargets);
        }
        foreach (FieldInfo f in includedFields)
        {
            if (GetChoiceIdentifierMemberName(f) is { } targetName)
                RegisterChoiceTarget(ownerType, f, targetName, choiceToTarget, excludedTargets);
        }
    }

    private static (Module Module, int MetadataToken) GetMemberIdentity(MemberInfo member) =>
        (member.Module, member.MetadataToken);

    [RequiresUnreferencedCode("Reflection choice discovery inspects instance properties and fields across the inheritance hierarchy.")]
    private static void RegisterChoiceTarget(
        Type ownerType,
        MemberInfo choiceMember,
        string targetName,
        Dictionary<(Module Module, int MetadataToken), MemberInfo> choiceToTarget,
        HashSet<(Module Module, int MetadataToken)> excludedTargets)
    {
        MemberInfo? target = FindChoiceIdentifierMember(ownerType, targetName)
            ?? throw new InvalidOperationException($"[XmlChoiceIdentifier(\"{targetName}\")] on '{choiceMember.Name}' does not match any instance property or field on '{ownerType}'.");

        var choiceKey = GetMemberIdentity(choiceMember);
        var targetKey = GetMemberIdentity(target);
        if (choiceKey == targetKey)
            throw new InvalidOperationException($"Member '{choiceMember.Name}' cannot reference itself as its [XmlChoiceIdentifier].");
        if (!excludedTargets.Add(targetKey))
            throw new InvalidOperationException($"Choice identifier member '{targetName}' on '{ownerType}' cannot be referenced by more than one choice member.");

        choiceToTarget[choiceKey] = target;
    }

    [RequiresUnreferencedCode("Reflection choice discovery inspects instance properties and fields across the inheritance hierarchy.")]
    private static MemberInfo? FindChoiceIdentifierMember(Type ownerType, string targetName)
    {
        for (Type? current = ownerType; current is not null; current = current.BaseType)
        {
            PropertyInfo? prop = current.GetProperty(targetName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (prop is not null)
            {
                if (prop.GetIndexParameters().Length != 0 || prop.GetMethod is null)
                    throw new InvalidOperationException($"Choice identifier property '{targetName}' on '{ownerType}' must be a readable non-indexed instance property.");
                return prop;
            }
            FieldInfo? field = current.GetField(targetName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (field is not null)
            {
                if (field.IsLiteral)
                    throw new InvalidOperationException($"Choice identifier field '{targetName}' on '{ownerType}' must be a non-constant instance field.");
                return field;
            }
        }
        return null;
    }

    [RequiresUnreferencedCode("Reflection choice resolution inspects enum fields and collection shapes.")]
    [RequiresDynamicCode("Reflection choice resolution may compile field/collection accessors.")]
    private static XmlPropertyInfo ApplyChoiceMetadata(
        XmlPropertyInfo propertyInfo,
        MemberInfo ownerMember,
        Type memberType,
        ChoiceElementSpec[] specs,
        MemberInfo? identifierTarget)
    {
        bool isCollection = XmlChoiceInfo.TryGetCollectionItemTypeAotSafe(memberType, out Type? collectionItemType);
        Type defaultItemType = isCollection ? collectionItemType! : memberType;

        if (!isCollection)
        {
            for (int i = 0; i < specs.Length; i++)
            {
                if (specs[i].IsUnwrapped)
                    throw new NotSupportedException($"XmlElementAttribute.IsUnwrapped requires a supported non-dictionary collection type on '{ownerMember.Name}'.");
            }
        }

        XmlChoiceIdentifierInfo? identifierInfo = null;
        Dictionary<string, object>? enumLookup = null;
        if (identifierTarget is not null)
        {
            identifierInfo = BuildChoiceIdentifierInfo(identifierTarget, isCollection);
            enumLookup = BuildChoiceEnumLookup(identifierInfo.EnumType);
        }

        var branches = new XmlChoiceBranch[specs.Length];
        for (int i = 0; i < specs.Length; i++)
        {
            ChoiceElementSpec spec = specs[i];
            Type branchType = spec.Type ?? defaultItemType;
            string branchName = ResolveChoiceBranchName(spec, ownerMember.Name);
            string branchNs = spec.Namespace;
            object? idValue = null;
            if (enumLookup is not null)
            {
                if (branchNs.Length != 0 && enumLookup.TryGetValue(branchNs + ":" + branchName, out object? nsMatch))
                    idValue = nsMatch;
                else if (enumLookup.TryGetValue(branchName, out object? localMatch))
                    idValue = localMatch;
                else
                    throw new InvalidOperationException($"Choice branch '{branchName}' (namespace '{branchNs}') on '{ownerMember.Name}' has no matching member on choice identifier enum '{identifierInfo!.EnumType}'.");
            }
            branches[i] = new XmlChoiceBranch(branchName, branchType, branchNs, idValue);
        }

        return propertyInfo.WithChoice(branches, identifierInfo);
    }

    private static string ResolveChoiceBranchName(ChoiceElementSpec spec, string fallbackMemberName)
    {
        if (spec.Name is { Length: > 0 })
            return spec.Name;
        if (spec.Type is { } t)
        {
            Type actual = Nullable.GetUnderlyingType(t) ?? t;
            if (actual.GetCustomAttribute<XmlRootAttribute>() is { Name.Length: > 0 } stxRoot)
                return stxRoot.Name;
            if (actual.GetCustomAttribute<System.Xml.Serialization.XmlRootAttribute>() is { ElementName.Length: > 0 } bclRoot)
                return bclRoot.ElementName;
            return XmlNameCharacters.EncodeLocalName(actual.Name);
        }
        return fallbackMemberName;
    }

    [RequiresUnreferencedCode("Reflection choice identifier resolution inspects member accessors and collection shapes.")]
    [RequiresDynamicCode("Reflection choice identifier resolution may create generic collections or expressions.")]
    private static XmlChoiceIdentifierInfo BuildChoiceIdentifierInfo(MemberInfo target, bool isCollection)
    {
        Type targetType;
        Func<object, object?> get;
        Action<object, object?>? set = null;

        if (target is PropertyInfo prop)
        {
            targetType = prop.PropertyType;
            var getInvoker = MethodInvoker.Create(prop.GetMethod!);
            get = o =>
            {
                try { return getInvoker.Invoke(o); }
                catch (Exception ex) { throw new TargetInvocationException(ex); }
            };
            if (prop.SetMethod is not null)
            {
                var setInvoker = MethodInvoker.Create(prop.SetMethod);
                set = (o, v) =>
                {
                    try { setInvoker.Invoke(o, v); }
                    catch (Exception ex) { throw new TargetInvocationException(ex); }
                };
            }
        }
        else if (target is FieldInfo field)
        {
            targetType = field.FieldType;
            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                var objParam = Expression.Parameter(typeof(object), "o");
                Expression instanceExpr = field.DeclaringType!.IsValueType
                    ? Expression.Unbox(objParam, field.DeclaringType!)
                    : Expression.Convert(objParam, field.DeclaringType!);
                var fieldExpr = Expression.Field(instanceExpr, field);
                get = Expression.Lambda<Func<object, object?>>(Expression.Convert(fieldExpr, typeof(object)), objParam).Compile();
                if (!field.IsInitOnly)
                {
                    var valParam = Expression.Parameter(typeof(object), "v");
                    set = Expression.Lambda<Action<object, object?>>(Expression.Assign(fieldExpr, Expression.Convert(valParam, field.FieldType)), objParam, valParam).Compile();
                }
            }
            else
            {
                get = field.GetValue;
                if (!field.IsInitOnly)
                    set = field.SetValue;
            }
        }
        else
        {
            throw new InvalidOperationException($"Unsupported choice identifier member '{target.Name}'.");
        }

        Type enumType;
        if (isCollection)
        {
            if (targetType.IsArray && targetType.GetArrayRank() == 1)
            {
                enumType = targetType.GetElementType()!;
            }
            else if (XmlChoiceInfo.TryGetCollectionItemTypeAotSafe(targetType, out Type? idColItemType))
            {
                enumType = idColItemType;
            }
            else
            {
                throw new InvalidOperationException($"Collection choice identifier '{target.Name}' must be an array or supported list/collection of an enum type.");
            }
        }
        else
        {
            enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        }

        if (!enumType.IsEnum)
            throw new InvalidOperationException($"Choice identifier '{target.Name}' must use an enum type (found '{targetType}').");

        return XmlChoiceIdentifierInfo.CreateReflection(targetType, enumType, isCollection, get, set);
    }

    [RequiresUnreferencedCode("Reflection choice enum resolution inspects public static enum fields.")]
    private static Dictionary<string, object> BuildChoiceEnumLookup(Type enumType)
    {
        var map = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (FieldInfo field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            object? rawValue = field.GetValue(null);
            if (rawValue is null) continue;

            var stxEnum = field.GetCustomAttribute<XmlEnumAttribute>(inherit: false);
            var bclEnum = field.GetCustomAttribute<System.Xml.Serialization.XmlEnumAttribute>(inherit: false);
            string wireName = stxEnum?.Name ?? bclEnum?.Name ?? field.Name;

            if (!map.TryAdd(wireName, rawValue))
                throw new InvalidOperationException($"Duplicate choice identifier enum wire name '{wireName}' on '{enumType}'.");
            if (!string.Equals(wireName, field.Name, StringComparison.Ordinal))
                map.TryAdd(field.Name, rawValue);
        }
        return map;
    }
}
