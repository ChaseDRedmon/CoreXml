using System.Collections;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using CoreXml.Internal.Platform;
using CoreXml.Serialization;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    private static bool TryWriteRoot(FastWritePlan plan, object value, XmlSerializerOptions options, ref FastUtf8Buffer sb)
    {
        if (plan.PolymorphicTable is not null)
            return TryWritePolymorphicRoot(plan, value, options, ref sb);
        if (plan.UnionTable is not null)
            return TryWriteUnionRoot(plan, value, options, ref sb);

        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        bool indented = options.WriteIndented;

        // Direct compiled-body fast path: skips QNameWriteScope initialization and multi-flag dispatch
        // for plain element-only models once compiled.
        if (!plan.HasAttributes &&
            plan.TextProp is null &&
            !indented &&
            plan.CanUseCompiledBodyDirect &&
            (!options.IgnoreNullValues || plan.AllAutoProperties) &&
            plan.CompiledBody is { } directCompiled)
        {
            sb.WriteBytes(plan.RootOpenTag);
            int directBodyStart = sb.Length;
            directCompiled(plan, value, ref sb, plan.BodyDefaultNamespace, depth: 0, options, ignoreNull, ignoreDefault);
            if (sb.Declined) return false;
            if (sb.Length > directBodyStart) sb.WriteBytes(plan.RootCloseTag);
            else { sb.Length = directBodyStart - 1; sb.Write(" />"u8); }
            return true;
        }

        bool respectNullable = options.RespectNullableAnnotations;
        var scope = new QNameWriteScope(
            plan.ActiveRootPrefixes,
            options.XmlEdition,
            xsiInScope: plan.XsiPrebound,
            historyCount: plan.ActiveRootPrefixes?.History.Length ?? 1);
        int attrSynIdx = 0;

        if (plan.TextProp is { } tp)
        {
            sb.WriteBytes(plan.RootOpenPrefix);
            if (plan.RootHoistedNsPrefix.Length != 0) sb.WriteBytes(plan.RootHoistedNsPrefix);
            if (plan.HasAttributes)
            {
                WriteAttributes(plan, value, ref sb, plan.BodyDefaultNamespace, ignoreDefault, respectNullable, ref scope, ref attrSynIdx);
                if (scope.DeclinedCollision) return false;
            }
            if (ReflectionFastCommon.IsQualifiedNameScalar(tp.Scalar))
            {
                if (WriteQualifiedNameTextPropOrSelfClose(tp, value, plan.RootNsSuffix, plan.RootNsSuffix.Length != 0, plan.BodyDefaultNamespace, ref sb, respectNullable, ref scope, ref attrSynIdx))
                    sb.WriteBytes(plan.RootCloseTag);
                return true;
            }
            if (plan.RootNsSuffix.Length != 0) sb.WriteBytes(plan.RootNsSuffix);
            if (WriteTextPropOrSelfClose(tp, value, ref sb, respectNullable))
                sb.WriteBytes(plan.RootCloseTag);
            return true;
        }

        if (plan.HasAttributes)
        {
            sb.WriteBytes(plan.RootOpenPrefix);
            if (plan.RootHoistedNsPrefix.Length != 0) sb.WriteBytes(plan.RootHoistedNsPrefix);
            WriteAttributes(plan, value, ref sb, plan.BodyDefaultNamespace, ignoreDefault, respectNullable, ref scope, ref attrSynIdx);
            if (scope.DeclinedCollision) return false;
            if (plan.RootNsSuffix.Length != 0) sb.WriteBytes(plan.RootNsSuffix);
            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            WriteBodyDispatch(plan, value, ref sb, plan.BodyDefaultNamespace, depth: 0, options, indented, ignoreNull, ignoreDefault, ref scope);
            if (scope.DeclinedCollision || sb.Declined) return false;
            if (sb.Length > tagEnd + 1) sb.WriteBytes(plan.RootCloseTag);
            else { sb.Length = tagEnd; sb.Write(" />"u8); }
            return true;
        }

        sb.WriteBytes(plan.RootOpenTag);
        int bodyStart = sb.Length;
        WriteBodyDispatch(plan, value, ref sb, plan.BodyDefaultNamespace, depth: 0, options, indented, ignoreNull, ignoreDefault, ref scope);
        if (scope.DeclinedCollision || sb.Declined) return false;
        if (sb.Length > bodyStart) sb.WriteBytes(plan.RootCloseTag);
        else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteBodyDispatch(FastWritePlan plan, object value, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, ref QNameWriteScope scope)
    {
        if (!indented &&
            plan.CanUseCompiledBodyDirect &&
            plan.PolymorphicTable is null &&
            plan.UnionTable is null &&
            !scope.HasSyntheticBindings &&
            (!scope.XsiInScope || plan.XsiPrebound) &&
            options is not null &&
            string.Equals(parentNs, plan.BodyDefaultNamespace, StringComparison.Ordinal) &&
            (!options.IgnoreNullValues || plan.AllAutoProperties))
        {
            CompiledBodyWriter? compiled = plan.CompiledBody;
            if (compiled is not null)
            {
                compiled(plan, value, ref sb, parentNs, depth, options, ignoreNull, ignoreDefault);
                return;
            }
            if (Volatile.Read(ref plan.CompilationState) != CompilationCompleted && RuntimeFeature.IsDynamicCodeSupported && Interlocked.Increment(ref plan.HitCount) >= 2)
            {
                compiled = TryEnsureCompiledWriter(plan);
                if (compiled is not null)
                {
                    compiled(plan, value, ref sb, parentNs, depth, options, ignoreNull, ignoreDefault);
                    return;
                }
            }
        }
        WriteBodyInterpreted(plan, value, ref sb, parentNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
    }

    private static void WriteBodyInterpreted(FastWritePlan plan, object value, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, ref QNameWriteScope scope)
    {
        if (value.GetType() != plan.Type)
            XmlThrowHelper.ThrowPolymorphismNotSupported();

        bool trackCycle = plan.IsCyclicGraph && !plan.Type.IsValueType && plan.HasNonScalarMembers;
        if (trackCycle)
            scope.PushActiveCycleRef(value);
        try
        {
            bool wrote = false;
            FastWriteProp[] elems = plan.Elements;
            for (int i = 0; i < elems.Length; i++)
            {
                FastWriteProp p = elems[i];
                object? member = p.Getter(value);
                if (WriteSingleElementInterpreted(p, value, member, ref sb, parentNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope))
                    wrote = true;
                if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return; }
            }

            if (indented && wrote) AppendLayout(ref sb, options, depth);
        }
        finally
        {
            if (trackCycle)
                scope.PopActiveCycleRef();
        }
    }

    private static bool WriteSingleElementInterpreted(
        FastWriteProp p, object owner, object? member, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, ref QNameWriteScope scope)
    {
        if (p.Kind is FastPropKind.ChoiceElement or FastPropKind.ChoiceCollection)
            return WriteChoicePropertyToBuffer(p, owner, member, ref sb, parentNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
        if (p.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
            return false;
        if (member is null)
        {
            switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
            {
                case NullWriteAction.Omit:
                    return false;
                case NullWriteAction.ThrowNullable:
                    ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                    return false;
                case NullWriteAction.ThrowValueNull:
                    ThrowHelper.ThrowNullCannotRepresentInvalidOp(p.MemberType);
                    return false;
                default:
                    if (options is not null && depth + 1 >= options.MaxDepth)
                        ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                    if (indented) AppendLayout(ref sb, options, depth + 1);
                    bool nilSameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
                    WriteNilTagScoped(ref sb, p, nilSameNs, ref scope);
                    return true;
            }
        }

        if (scope.HasSyntheticBindings && p.HasPrefix && scope.IsPrefixShadowed(p.PropPrefix, p.NamespaceUri))
        {
            scope.DeclinedCollision = true;
            sb.Declined = true;
            return true;
        }

        string? dynPfx = scope.HasSyntheticBindings && !p.HasPrefix && p.NamespaceUri.Length != 0
            ? scope.TryLookupNonEmptyPrefix(p.NamespaceUri)
            : null;

        if (p.Kind == FastPropKind.LeafConverter)
        {
            if (p.ShouldOmitNonNull(member, ignoreDefault))
                return false;
            if (dynPfx is not null) { scope.DeclinedCollision = true; sb.Declined = true; return true; }
            if (indented) AppendLayout(ref sb, options, depth + 1);
            FastConverterBridge.WriteLeafWithConverter(
                ref sb, p.LeafConverter!, member, p.MemberType, p.Name, p.NamespaceUri, parentNs, depth + 1, options ?? XmlSerializer.DefaultOptions);
            return true;
        }

        if (p.Kind == FastPropKind.ScalarElement)
        {
            if (!p.IsPureDirect && !p.ActualType.IsInstanceOfType(member))
                ThrowHelper.ThrowValueNotAssignable(p.MemberType);
            if (p.ShouldOmitNonNull(member, ignoreDefault))
                return false;
            if (options is not null && depth + 1 >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
            if (indented) AppendLayout(ref sb, options, depth + 1);
            if (dynPfx is not null)
            {
                WriteDynamicPrefixedScalarElement(p, dynPfx, member, ref sb, ref scope, parentNs, depth + 1, options, indented);
                return true;
            }
            bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
            WriteScalarElementInterpreted(p, sameNs, member, ref sb, ref scope, parentNs, depth + 1, options, indented);
            return true;
        }

        if (p.Kind == FastPropKind.NestedElement)
        {
            if ((p.HasDefaultValue || p.DefaultValueTest is not null) && p.ShouldOmitNonNull(member, ignoreDefault))
                return false;
            FastWritePlan child = p.ChildPlan!;
            if (child.PolymorphicTable is not null)
            {
                if (!p.IsPureDirect && !child.Type.IsInstanceOfType(member))
                    ThrowHelper.ThrowValueNotAssignable(p.MemberType, "value");
                if (indented) AppendLayout(ref sb, options, depth + 1);
                bool polySameNs = dynPfx is not null || p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
                string polyDefaultNs = dynPfx is not null || p.HasPrefix ? parentNs : p.NamespaceUri;
                byte[] polyOpenPrefix = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name) : p.OpenPrefix;
                byte[] polyCloseTag = dynPfx is not null ? Encoding.UTF8.GetBytes("</" + dynPfx + ":" + p.Name + ">") : p.CloseTag;
                WritePolymorphicElementToBuffer(
                    child, member, polyOpenPrefix, [], p.NsDecl, polyCloseTag,
                    p.NamespaceUri, polyDefaultNs, includeNsDecl: !polySameNs, isRoot: false,
                    depth + 1, options, indented, ignoreNull, ignoreDefault, ref sb, ref scope);
                return true;
            }
            if (child.UnionTable is not null)
            {
                if (!p.IsPureDirect && !child.Type.IsInstanceOfType(member))
                    ThrowHelper.ThrowValueNotAssignable(p.MemberType, "value");
                if (indented) AppendLayout(ref sb, options, depth + 1);
                bool unionSameNs = dynPfx is not null || p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
                string unionDefaultNs = dynPfx is not null || p.HasPrefix ? parentNs : p.NamespaceUri;
                byte[] unionOpenPrefix = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name) : p.OpenPrefix;
                byte[] unionCloseTag = dynPfx is not null ? Encoding.UTF8.GetBytes("</" + dynPfx + ":" + p.Name + ">") : p.CloseTag;
                WriteUnionElementToBuffer(
                    child, member, unionOpenPrefix, [], p.NsDecl, unionCloseTag,
                    unionDefaultNs, includeNsDecl: !unionSameNs, isRoot: false,
                    depth + 1, options, indented, ignoreNull, ignoreDefault, ref sb, ref scope);
                return true;
            }
            if (!p.IsPureDirect && !child.Type.IsInstanceOfType(member))
                ThrowHelper.ThrowValueNotAssignable(p.MemberType, "value");
            if (member.GetType() != child.Type)
                XmlThrowHelper.ThrowPolymorphismNotSupported();
            if (options is not null && depth + 1 >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
            if (indented) AppendLayout(ref sb, options, depth + 1);
            bool sameNs = dynPfx is not null || p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
            string childDefaultNs = dynPfx is not null || p.HasPrefix ? parentNs : p.NamespaceUri;
            byte[] elemOpenPrefix = dynPfx is not null ? Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name) : p.OpenPrefix;
            byte[] elemCloseTag = dynPfx is not null ? Encoding.UTF8.GetBytes("</" + dynPfx + ":" + p.Name + ">") : p.CloseTag;
            bool respectNullable = options is not null && options.RespectNullableAnnotations;
            int savedSyn = scope.SyntheticCount;
            int savedHistory = scope.HistoryCount;
            scope.HistoryCount++;
            try
            {
                int attrSynIdx = 0;
                sb.WriteBytes(elemOpenPrefix);
                if (child.HasAttributes)
                {
                    WriteAttributes(child, member, ref sb, childDefaultNs, ignoreDefault, respectNullable, ref scope, ref attrSynIdx);
                    if (scope.DeclinedCollision) return true;
                }
                if (child.TextProp is { } childTp)
                {
                    if (ReflectionFastCommon.IsQualifiedNameScalar(childTp.Scalar))
                    {
                        if (WriteQualifiedNameTextPropOrSelfClose(childTp, member, p.NsDecl, !sameNs, childDefaultNs, ref sb, respectNullable, ref scope, ref attrSynIdx))
                            sb.WriteBytes(elemCloseTag);
                        return true;
                    }
                    if (!sameNs) sb.WriteBytes(p.NsDecl);
                    if (WriteTextPropOrSelfClose(childTp, member, ref sb, respectNullable))
                        sb.WriteBytes(elemCloseTag);
                    return true;
                }
                if (!sameNs) sb.WriteBytes(p.NsDecl);
                int tagEnd = sb.Length;
                sb.WriteByte((byte)'>');
                WriteBodyDispatch(child, member, ref sb, childDefaultNs, depth + 1, options, indented, ignoreNull, ignoreDefault, ref scope);
                if (scope.DeclinedCollision || sb.Declined) { sb.Declined = true; return true; }
                if (sb.Length > tagEnd + 1) sb.WriteBytes(elemCloseTag);
                else { sb.Length = tagEnd; sb.Write(" />"u8); }
                return true;
            }
            finally
            {
                scope.RestoreSyntheticCount(savedSyn);
                scope.HistoryCount = savedHistory;
            }
        }

        // Collections & Dictionaries
        if (p.HasDefaultValue && p.ShouldOmitNonNull(member, ignoreDefault))
            return false;
        if (!p.IsPureDirect && !p.MemberType.IsInstanceOfType(member))
            ThrowHelper.ThrowValueNotAssignable(p.MemberType, "value");
        if (dynPfx is not null) { scope.DeclinedCollision = true; sb.Declined = true; return true; }
        if (p.Kind == FastPropKind.ArrayItemRulesCollection)
            return WriteArrayItemRulesCollectionToBuffer(p, member, ref sb, parentNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
        if (ReflectionFastCommon.IsDictionaryPropKind(p.Kind))
            return WriteDictionaryProperty(p, member, ref sb, parentNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
        return WriteCollectionProperty(p, member, ref sb, parentNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
    }

    private static bool WriteCollectionProperty(FastWriteProp p, object collectionObj, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, ref QNameWriteScope scope)
    {
        if (scope.HasSyntheticBindings &&
            ((!p.ItemHasPrefix && p.ItemNamespace.Length != 0 && scope.TryLookupNonEmptyPrefix(p.ItemNamespace) is not null) ||
             (p.ItemHasPrefix && scope.IsPrefixShadowed(p.ItemPrefix, p.ItemNamespace))))
        {
            scope.DeclinedCollision = true;
            sb.Declined = true;
            return true;
        }
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;

        if (!p.IsUnwrapped && options is not null && depth + 1 >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

        int savedHistory = scope.HistoryCount;
        if (!p.IsUnwrapped && depth >= 0)
            scope.HistoryCount++;

        try
        {
            if (p.Kind is FastPropKind.ScalarArray or FastPropKind.NestedArray)
            {
                var arr = (Array)collectionObj;
                int count = arr.Length;
                if (count == 0)
                {
                    if (p.IsUnwrapped) return false;
                    if (indented && depth >= 0) AppendLayout(ref sb, options, depth + 1);
                    sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                    return true;
                }
                if (!p.IsUnwrapped)
                {
                    if (indented && depth >= 0) AppendLayout(ref sb, options, depth + 1);
                    WriteOpenTag(ref sb, p, sameNs);
                }
                int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
                if (p.Kind == FastPropKind.ScalarArray)
                {
                    for (int i = 0; i < count; i++)
                    {
                        if (indented) AppendLayout(ref sb, options, itemDepth);
                        WriteScalarItem(p, arr.GetValue(i), itemSameNs, itemDefaultNs, itemDepth, options, indented, ref sb, ref scope);
                    }
                }
                else
                {
                    FastWritePlan child = p.ChildPlan!;
                    for (int i = 0; i < count; i++)
                    {
                        if (indented) AppendLayout(ref sb, options, itemDepth);
                        WriteNestedItem(p, child, arr.GetValue(i), itemSameNs, itemDefaultNs, itemDepth, options, indented, ignoreNull, ignoreDefault, ref sb, ref scope);
                        if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return true; }
                    }
                }
                if (!p.IsUnwrapped)
                {
                    if (indented) AppendLayout(ref sb, options, depth + 1);
                    sb.WriteBytes(p.CloseTag);
                }
                return true;
            }

            // ScalarList or NestedList
            if (p.IsDerivedList(collectionObj))
            {
                Type itemType = p.ItemType;
                bool any = false;
                foreach (object? item in (IEnumerable)collectionObj)
                {
                    ValidateListItem(itemType, item);
                    if (!any && !p.IsUnwrapped)
                    {
                        if (indented && depth >= 0) AppendLayout(ref sb, options, depth + 1);
                        WriteOpenTag(ref sb, p, sameNs);
                    }
                    any = true;
                    int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
                    if (indented) AppendLayout(ref sb, options, itemDepth);
                    if (p.Kind == FastPropKind.ScalarList)
                        WriteScalarItem(p, item, itemSameNs, itemDefaultNs, itemDepth, options, indented, ref sb, ref scope);
                    else
                    {
                        WriteNestedItem(p, p.ChildPlan!, item, itemSameNs, itemDefaultNs, itemDepth, options, indented, ignoreNull, ignoreDefault, ref sb, ref scope);
                        if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return true; }
                    }
                }
                if (p.IsUnwrapped) return any;
                if (any)
                {
                    if (indented) AppendLayout(ref sb, options, depth + 1);
                    sb.WriteBytes(p.CloseTag);
                }
                else
                {
                    if (indented && depth >= 0) AppendLayout(ref sb, options, depth + 1);
                    sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                }
                return true;
            }
            var list = (IList)collectionObj;
            int listCount = list.Count;
            if (listCount == 0)
            {
                if (p.IsUnwrapped) return false;
                if (indented && depth >= 0) AppendLayout(ref sb, options, depth + 1);
                sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                return true;
            }
            if (!p.IsUnwrapped)
            {
                if (indented && depth >= 0) AppendLayout(ref sb, options, depth + 1);
                WriteOpenTag(ref sb, p, sameNs);
            }
            int listItemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
            if (p.Kind == FastPropKind.ScalarList)
            {
                for (int i = 0; i < listCount; i++)
                {
                    if (indented) AppendLayout(ref sb, options, listItemDepth);
                    WriteScalarItem(p, list[i], itemSameNs, itemDefaultNs, listItemDepth, options, indented, ref sb, ref scope);
                }
            }
            else
            {
                FastWritePlan child = p.ChildPlan!;
                for (int i = 0; i < listCount; i++)
                {
                    if (indented) AppendLayout(ref sb, options, listItemDepth);
                    WriteNestedItem(p, child, list[i], itemSameNs, itemDefaultNs, listItemDepth, options, indented, ignoreNull, ignoreDefault, ref sb, ref scope);
                    if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return true; }
                }
            }
            if (!p.IsUnwrapped)
            {
                if (indented) AppendLayout(ref sb, options, depth + 1);
                sb.WriteBytes(p.CloseTag);
            }
            return true;
        }
        finally
        {
            scope.HistoryCount = savedHistory;
        }
    }

    private static void WriteScalarElementInterpreted(
        FastWriteProp p, bool sameNs, object member, ref FastUtf8Buffer sb, ref QNameWriteScope scope,
        string parentNs = "", int depth = 0, XmlSerializerOptions? options = null, bool indented = false)
    {
        if (ReflectionFastCommon.IsQualifiedNameScalar(p.Scalar))
        {
            string elemDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
            WriteQualifiedNameElementToBuffer(
                ref sb, member, p.OpenPrefix, p.NsDecl, p.CloseTag, p.EmptyTag, p.EmptyWithNsTag, sameNs, elemDefaultNs, ref scope);
            return;
        }
        byte[] openTag = sameNs ? p.OpenTag : p.OpenWithNsTag;
        if (p.Scalar == FastScalarKind.DataContractDateTimeOffset)
        {
            sb.WriteBytes(openTag);
            string elemDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
            DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, (DateTimeOffset)member, elemDefaultNs, indented, options, depth);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (!ReflectionFastCommon.IsVariableLengthScalar(p.Scalar))
        {
            sb.WriteBytes(openTag);
            WriteScalarValue(p.Scalar, member, ref sb);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        int beforeOpen = sb.Length;
        sb.WriteBytes(openTag);
        int bodyPos = sb.Length;
        WriteScalarValue(p.Scalar, member, ref sb);
        if (sb.Length > bodyPos)
        {
            sb.WriteBytes(p.CloseTag);
        }
        else
        {
            sb.Length = beforeOpen;
            sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
        }
    }

    private static void WriteScalarItem(
        FastWriteProp p, object? item, bool itemSameNs, string itemDefaultNs,
        int itemDepth, XmlSerializerOptions? options, bool indented, ref FastUtf8Buffer sb, ref QNameWriteScope scope)
    {
        if (options is not null && itemDepth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        if (item is null)
        {
            WriteItemNilTagScoped(ref sb, p, itemSameNs, ref scope);
            return;
        }
        if (ReflectionFastCommon.IsQualifiedNameScalar(p.Scalar))
        {
            WriteQualifiedNameElementToBuffer(
                ref sb, item, p.ItemOpenPrefix, p.ItemNsDecl, p.ItemCloseTag, p.ItemEmptyTag, p.ItemEmptyWithNsTag, itemSameNs, itemDefaultNs, ref scope);
            return;
        }
        if (p.Scalar == FastScalarKind.DataContractDateTimeOffset)
        {
            if (itemSameNs) sb.WriteBytes(p.ItemOpenTag);
            else { sb.WriteBytes(p.ItemOpenPrefix); sb.WriteBytes(p.ItemNsDecl); sb.WriteByte((byte)'>'); }
            DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, (DateTimeOffset)item, itemDefaultNs, indented, options, itemDepth);
            sb.WriteBytes(p.ItemCloseTag);
            return;
        }
        if (!ReflectionFastCommon.IsVariableLengthScalar(p.Scalar))
        {
            if (itemSameNs) sb.WriteBytes(p.ItemOpenTag);
            else { sb.WriteBytes(p.ItemOpenPrefix); sb.WriteBytes(p.ItemNsDecl); sb.WriteByte((byte)'>'); }
            WriteScalarValue(p.Scalar, item, ref sb);
            sb.WriteBytes(p.ItemCloseTag);
            return;
        }
        int beforeOpen = sb.Length;
        if (itemSameNs) sb.WriteBytes(p.ItemOpenTag);
        else { sb.WriteBytes(p.ItemOpenPrefix); sb.WriteBytes(p.ItemNsDecl); sb.WriteByte((byte)'>'); }
        int bodyPos = sb.Length;
        WriteScalarValue(p.Scalar, item, ref sb);
        if (sb.Length > bodyPos)
        {
            sb.WriteBytes(p.ItemCloseTag);
        }
        else
        {
            sb.Length = beforeOpen;
            if (itemSameNs) sb.WriteBytes(p.ItemEmptyTag);
            else { sb.WriteBytes(p.ItemOpenPrefix); sb.WriteBytes(p.ItemNsDecl); sb.Write(" />"u8); }
        }
    }

    private static void WriteNestedItem(FastWriteProp p, FastWritePlan child, object? item, bool itemSameNs, string itemDefaultNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, ref FastUtf8Buffer sb, ref QNameWriteScope scope)
    {
        if (item is null)
        {
            if (options is not null && depth >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
            WriteItemNilTagScoped(ref sb, p, itemSameNs, ref scope);
            return;
        }
        if (child.PolymorphicTable is not null)
        {
            WritePolymorphicElementToBuffer(
                child, item, p.ItemOpenPrefix, [], p.ItemNsDecl, p.ItemCloseTag,
                p.ItemNamespace, itemDefaultNs, includeNsDecl: !itemSameNs, isRoot: false,
                depth, options, indented, ignoreNull, ignoreDefault, ref sb, ref scope);
            return;
        }
        if (child.UnionTable is not null)
        {
            WriteUnionElementToBuffer(
                child, item, p.ItemOpenPrefix, [], p.ItemNsDecl, p.ItemCloseTag,
                itemDefaultNs, includeNsDecl: !itemSameNs, isRoot: false,
                depth, options, indented, ignoreNull, ignoreDefault, ref sb, ref scope);
            return;
        }
        if (item.GetType() != child.Type)
            XmlThrowHelper.ThrowPolymorphismNotSupported();
        if (options is not null && depth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        bool respectNullable = options is not null && options.RespectNullableAnnotations;
        int savedSyn = scope.SyntheticCount;
        int savedHistory = scope.HistoryCount;
        scope.HistoryCount++;
        try
        {
            int attrSynIdx = 0;
            sb.WriteBytes(p.ItemOpenPrefix);
            if (child.HasAttributes)
            {
                WriteAttributes(child, item, ref sb, itemDefaultNs, ignoreDefault, respectNullable, ref scope, ref attrSynIdx);
                if (scope.DeclinedCollision) return;
            }
            if (child.TextProp is { } childTp)
            {
                if (ReflectionFastCommon.IsQualifiedNameScalar(childTp.Scalar))
                {
                    if (WriteQualifiedNameTextPropOrSelfClose(childTp, item, p.ItemNsDecl, !itemSameNs, itemDefaultNs, ref sb, respectNullable, ref scope, ref attrSynIdx))
                        sb.WriteBytes(p.ItemCloseTag);
                    return;
                }
                if (!itemSameNs) sb.WriteBytes(p.ItemNsDecl);
                if (WriteTextPropOrSelfClose(childTp, item, ref sb, respectNullable))
                    sb.WriteBytes(p.ItemCloseTag);
                return;
            }
            if (!itemSameNs) sb.WriteBytes(p.ItemNsDecl);
            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            WriteBodyDispatch(child, item, ref sb, itemDefaultNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
            if (scope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
            if (sb.Length > tagEnd + 1) sb.WriteBytes(p.ItemCloseTag);
            else { sb.Length = tagEnd; sb.Write(" />"u8); }
        }
        finally
        {
            scope.RestoreSyntheticCount(savedSyn);
            scope.HistoryCount = savedHistory;
        }
    }

    internal static bool WriteTextPropOrSelfClose(FastWriteAttr tp, object instance, ref FastUtf8Buffer sb, bool respectNullable = false)
    {
        if (tp.WriteTextDirect is { } direct && (!respectNullable || tp.IsGetNullable))
            return direct(instance, ref sb);
        object? val = tp.Getter(instance);
        if (tp.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
        {
            sb.Write(" />"u8);
            return false;
        }
        if (val is null)
        {
            if (respectNullable && !tp.IsGetNullable)
                ThrowHelper.ThrowXmlProcessingException($"Member '{tp.Name}' does not allow a null getter result.");
            if (tp.IsNullableValueType && !tp.IsRequired)
            {
                sb.Write(" />"u8);
                return false;
            }
            XmlThrowHelper.ThrowNullTextMember(tp.Name);
        }
        if (!tp.IsPureDirect && !tp.ActualType.IsInstanceOfType(val))
        {
            ThrowHelper.ThrowValueNotAssignable(tp.PropertyType);
        }
        sb.WriteByte((byte)'>');
        int bodyPos = sb.Length;
        WriteScalarValue(tp.Scalar, val, ref sb);
        if (sb.Length == bodyPos && tp.IsNullableValueType)
            ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{tp.Name}' would read as null; use an element member.");
        return true;
    }

    private static bool WriteQualifiedNameTextPropOrSelfClose(
        FastWriteAttr tp,
        object instance,
        byte[] nsSuffix,
        bool includeNsSuffix,
        string elemDefaultNs,
        ref FastUtf8Buffer sb,
        bool respectNullable,
        ref QNameWriteScope scope,
        ref int attrSynIdx)
    {
        object? val = tp.Getter(instance);
        if (tp.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
        {
            if (includeNsSuffix) sb.WriteBytes(nsSuffix);
            sb.Write(" />"u8);
            return false;
        }
        if (val is null)
        {
            if (respectNullable && !tp.IsGetNullable)
                ThrowHelper.ThrowXmlProcessingException($"Member '{tp.Name}' does not allow a null getter result.");
            XmlThrowHelper.ThrowNullTextMember(tp.Name);
        }
        if (!tp.IsPureDirect && !tp.ActualType.IsInstanceOfType(val))
            ThrowHelper.ThrowValueNotAssignable(tp.PropertyType);

        UnpackQualifiedName(val, out string localName, out string ns, out bool isEmpty);
        if (isEmpty)
        {
            if (includeNsSuffix) sb.WriteBytes(nsSuffix);
            sb.WriteByte((byte)'>');
            return true;
        }

        FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, ns, scope.Edition);
        string? pfx = scope.TryLookupPrefix(ns, elemDefaultNs);
        if (pfx is null)
        {
            pfx = scope.AllocateSyntheticPrefix(ref attrSynIdx);
            sb.Write(" xmlns:"u8);
            sb.WriteUtf8Name(pfx);
            sb.Write("=\""u8);
            FastXmlEscape.WriteAttribute(ref sb, ns);
            sb.WriteByte((byte)'"');
            scope.PushSyntheticBinding(pfx, ns);
        }
        if (includeNsSuffix) sb.WriteBytes(nsSuffix);
        sb.WriteByte((byte)'>');
        if (pfx.Length != 0)
        {
            sb.WriteUtf8Name(pfx);
            sb.WriteByte((byte)':');
        }
        sb.WriteUtf8Name(localName);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UnpackQualifiedName(object value, out string localName, out string ns, out bool isEmpty)
    {
        if (value is XmlQualifiedName q)
        {
            localName = q.Name;
            ns = q.Namespace;
            isEmpty = q.IsEmpty;
        }
        else
        {
            var e = (XmlExpandedName)value;
            localName = e.Name;
            ns = e.Namespace;
            isEmpty = e.IsEmpty;
        }
    }

    private static void WriteQualifiedNameElementToBuffer(
        ref FastUtf8Buffer sb,
        object value,
        byte[] openPrefix,
        byte[] nsDecl,
        byte[] closeTag,
        byte[] emptyTag,
        byte[] emptyWithNsTag,
        bool sameNs,
        string elemDefaultNs,
        ref QNameWriteScope scope)
    {
        UnpackQualifiedName(value, out string localName, out string ns, out bool isEmpty);
        if (isEmpty)
        {
            sb.WriteBytes(sameNs ? emptyTag : emptyWithNsTag);
            return;
        }
        FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, ns, scope.Edition);

        string? pfx = scope.TryLookupPrefix(ns, elemDefaultNs);
        string? syntheticDeclPrefix = null;
        if (pfx is null)
        {
            int synIdx = 0;
            pfx = scope.AllocateSyntheticPrefix(ref synIdx);
            syntheticDeclPrefix = pfx;
        }

        sb.WriteBytes(openPrefix);
        if (syntheticDeclPrefix is not null)
        {
            sb.Write(" xmlns:"u8);
            sb.WriteUtf8Name(syntheticDeclPrefix);
            sb.Write("=\""u8);
            FastXmlEscape.WriteAttribute(ref sb, ns);
            sb.WriteByte((byte)'"');
        }
        if (!sameNs)
            sb.WriteBytes(nsDecl);
        sb.WriteByte((byte)'>');
        if (pfx.Length != 0)
        {
            sb.WriteUtf8Name(pfx);
            sb.WriteByte((byte)':');
        }
        sb.WriteUtf8Name(localName);
        sb.WriteBytes(closeTag);
    }

    private static void WriteAttributes(
        FastWritePlan plan, object value, ref FastUtf8Buffer sb, string elemDefaultNs,
        bool ignoreDefault, bool respectNullable, ref QNameWriteScope scope, ref int attrSynIdx)
    {
        FastWriteAttr[] attrs = plan.Attributes;
        for (int i = 0; i < attrs.Length; i++)
        {
            FastWriteAttr a = attrs[i];
            if (a.WriteDirect is { } direct)
            {
                direct(value, a.Prefix, ref sb, ignoreDefault);
                continue;
            }
            object? val = a.GetAttributeValue(value, ignoreDefault, respectNullable);
            if (val is null) continue;
            if (ReflectionFastCommon.IsQualifiedNameScalar(a.Scalar))
            {
                UnpackQualifiedName(val, out string localName, out string ns, out bool isEmpty);
                if (isEmpty)
                {
                    sb.WriteBytes(a.Prefix);
                    sb.WriteByte((byte)'"');
                    continue;
                }
                FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, ns, scope.Edition);
                string? pfx = scope.TryLookupPrefix(ns, elemDefaultNs);
                if (pfx is null)
                {
                    if (plan.HasNonEmptyChildElementNamespaces && plan.Elements.Length > 0)
                    {
                        scope.DeclinedCollision = true;
                        sb.Declined = true;
                        return;
                    }
                    pfx = scope.AllocateSyntheticPrefix(ref attrSynIdx);
                    sb.Write(" xmlns:"u8);
                    sb.WriteUtf8Name(pfx);
                    sb.Write("=\""u8);
                    FastXmlEscape.WriteAttribute(ref sb, ns);
                    sb.WriteByte((byte)'"');
                    scope.PushSyntheticBinding(pfx, ns);
                }
                sb.WriteBytes(a.Prefix);
                if (pfx.Length != 0)
                {
                    sb.WriteUtf8Name(pfx);
                    sb.WriteByte((byte)':');
                }
                sb.WriteUtf8Name(localName);
                sb.WriteByte((byte)'"');
                continue;
            }
            sb.WriteBytes(a.Prefix);
            WriteScalarValue(a.Scalar, val, ref sb, isAttribute: true);
            sb.WriteByte((byte)'"');
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteOpenTag(ref FastUtf8Buffer sb, FastWriteProp p, bool sameNs) =>
        sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);

    private static void AppendLayout(ref FastUtf8Buffer sb, XmlSerializerOptions? options, int depth)
    {
        XmlSerializerOptions opt = options!;
        if (opt.IndentSize == 0 || depth == 0)
        {
            sb.WriteNewLine(opt.NewLine);
            return;
        }
        sb.WriteNewLineAndIndent(opt.NewLine, opt.IndentCharacter, depth * opt.IndentSize);
    }

    private static bool IsDefaultScalar(FastScalarKind kind, object value) => kind switch
    {
        FastScalarKind.Boolean => !(bool)value,
        FastScalarKind.Byte => (byte)value == 0,
        FastScalarKind.SByte => (sbyte)value == 0,
        FastScalarKind.Int16 => (short)value == 0,
        FastScalarKind.UInt16 => (ushort)value == 0,
        FastScalarKind.Int32 => (int)value == 0,
        FastScalarKind.UInt32 => (uint)value == 0,
        FastScalarKind.Int64 => (long)value == 0,
        FastScalarKind.UInt64 => (ulong)value == 0,
        FastScalarKind.Single => (float)value == 0f,
        FastScalarKind.Double => (double)value == 0d,
        FastScalarKind.Decimal => (decimal)value == 0m,
        FastScalarKind.Guid => (Guid)value == Guid.Empty,
        FastScalarKind.DateTime => (DateTime)value == default,
        FastScalarKind.DateTimeOffset or FastScalarKind.DataContractDateTimeOffset => (DateTimeOffset)value == default,
        FastScalarKind.TimeSpan => (TimeSpan)value == TimeSpan.Zero,
        FastScalarKind.Char => (char)value == '\0',
        FastScalarKind.Half => (Half)value == default,
        FastScalarKind.Int128 => (Int128)value == Int128.Zero,
        FastScalarKind.UInt128 => (UInt128)value == UInt128.Zero,
        FastScalarKind.DateOnly => (DateOnly)value == default,
        FastScalarKind.TimeOnly => (TimeOnly)value == default,
        FastScalarKind.XmlHexBinary => ((XmlHexBinary)value).Bytes.IsEmpty,
        FastScalarKind.MemoryByte => ((Memory<byte>)value).Equals(default),
        FastScalarKind.ReadOnlyMemoryByte => ((ReadOnlyMemory<byte>)value).Equals(default),
        FastScalarKind.BigInteger => ((BigInteger)value).IsZero,
        FastScalarKind.Rune => ((Rune)value).Value == 0,
        FastScalarKind.IPNetwork => ((IPNetwork)value).Equals(default),
        FastScalarKind.Complex => ((Complex)value) is var cx && cx.Real == 0.0 && cx.Imaginary == 0.0,
        FastScalarKind.ArraySegmentByte => ((ArraySegment<byte>)value).Array is null,
        FastScalarKind.ExtendedNumeric => NumericCompat.IsDefault(value, value.GetType()),
        FastScalarKind.Enum or FastScalarKind.ExtendedEnum => Scalar.IsDefault(value, value.GetType()),
        FastScalarKind.DataContractEnum => DataContractFastEnum.IsDefaultBoxed(value.GetType(), value),
        _ => false
    };

    private static void WriteScalarValue(FastScalarKind kind, object value, ref FastUtf8Buffer sb, bool isAttribute = false)
    {
        switch (kind)
        {
            case FastScalarKind.String:
            {
                string s = (string)value;
                if (s.Length == 0) break;
                if (isAttribute) FastXmlEscape.WriteValidatedAttribute(ref sb, s);
                else FastXmlEscape.WriteValidatedText(ref sb, s);
                break;
            }
            case FastScalarKind.Uri:
            {
                string s = ((Uri)value).OriginalString;
                if (s.Length == 0) break;
                if (isAttribute) FastXmlEscape.WriteValidatedAttribute(ref sb, s);
                else FastXmlEscape.WriteValidatedText(ref sb, s);
                break;
            }
            case FastScalarKind.Boolean: sb.Write((bool)value ? "true"u8 : "false"u8); break;
            case FastScalarKind.Byte: sb.WriteFormat((byte)value); break;
            case FastScalarKind.SByte: sb.WriteFormat((sbyte)value); break;
            case FastScalarKind.Int16: sb.WriteFormat((short)value); break;
            case FastScalarKind.UInt16: sb.WriteFormat((ushort)value); break;
            case FastScalarKind.Int32: sb.WriteFormat((int)value); break;
            case FastScalarKind.UInt32: sb.WriteFormat((uint)value); break;
            case FastScalarKind.Int64: sb.WriteFormat((long)value); break;
            case FastScalarKind.UInt64: sb.WriteFormat((ulong)value); break;
            case FastScalarKind.Single: sb.WriteFormat((float)value); break;
            case FastScalarKind.Double: sb.WriteFormat((double)value); break;
            case FastScalarKind.Decimal: sb.WriteFormat((decimal)value); break;
            case FastScalarKind.Guid: sb.WriteFormat((Guid)value); break;
            case FastScalarKind.DateTime: sb.WriteFormat((DateTime)value); break;
            case FastScalarKind.DateTimeOffset: sb.WriteFormat((DateTimeOffset)value); break;
            case FastScalarKind.TimeSpan: sb.WriteFormat((TimeSpan)value); break;
            case FastScalarKind.Char: sb.WriteFormat((char)value); break;
            case FastScalarKind.Half: sb.WriteFormat((Half)value); break;
            case FastScalarKind.Int128: sb.WriteFormat((Int128)value); break;
            case FastScalarKind.UInt128: sb.WriteFormat((UInt128)value); break;
            case FastScalarKind.DateOnly: sb.WriteFormat((DateOnly)value); break;
            case FastScalarKind.TimeOnly: sb.WriteFormat((TimeOnly)value); break;
            case FastScalarKind.Version: sb.WriteFormat((Version)value); break;
            case FastScalarKind.BigInteger: sb.WriteFormat((BigInteger)value); break;
            case FastScalarKind.Rune: sb.WriteFormat((Rune)value, isAttribute); break;
            case FastScalarKind.IPAddress: sb.WriteFormat((IPAddress)value); break;
            case FastScalarKind.IPNetwork: sb.WriteFormat((IPNetwork)value); break;
            case FastScalarKind.IPEndPoint: sb.WriteFormat((IPEndPoint)value); break;
            case FastScalarKind.TimeZoneInfo: sb.WriteFormat((TimeZoneInfo)value, isAttribute); break;
            case FastScalarKind.CultureInfo: sb.WriteFormat((CultureInfo)value, isAttribute); break;
            case FastScalarKind.Complex: sb.WriteFormat((Complex)value); break;
            case FastScalarKind.ByteArray: sb.WriteBase64((byte[])value); break;
            case FastScalarKind.MemoryByte: sb.WriteBase64((ReadOnlyMemory<byte>)(Memory<byte>)value); break;
            case FastScalarKind.ReadOnlyMemoryByte: sb.WriteBase64((ReadOnlyMemory<byte>)value); break;
            case FastScalarKind.ArraySegmentByte: sb.WriteBase64((ArraySegment<byte>)value); break;
            case FastScalarKind.XmlHexBinary: sb.WriteHex(((XmlHexBinary)value).Bytes); break;
            case FastScalarKind.Enum: Scalar.WriteFastEnumBoxedUtf8(ref sb, value.GetType(), value); break;
            case FastScalarKind.ExtendedEnum: Scalar.WriteAllEnumBoxedUtf8(ref sb, value.GetType(), value, isAttribute); break;
            case FastScalarKind.DataContractEnum: DataContractFastEnum.WriteBoxedUtf8(ref sb, value.GetType(), value, isAttribute); break;
            case FastScalarKind.ExtendedNumeric: NumericCompat.TryWriteBoxedUtf8(ref sb, value.GetType(), value); break;
        }
    }
}
