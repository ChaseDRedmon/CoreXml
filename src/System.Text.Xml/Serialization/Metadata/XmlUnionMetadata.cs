using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Xml.Internal;

namespace System.Text.Xml.Serialization.Metadata;

internal sealed class XmlUnionMetadata
{
    // A shared union contract can outlive the options used for an individual operation.
    private readonly ConditionalWeakTable<XmlSerializerOptions, ResolvedUnionContract> _resolvedByOptions = new();

    internal XmlUnionMetadata(
        Type unionType,
        IReadOnlyList<XmlUnionCaseInfo> cases,
        XmlUnionRepresentation representation,
        Func<Type, object?, object>? constructor,
        Func<object, (Type? CaseType, object? CaseValue)>? deconstructor,
        Func<object>? defaultValueFactory,
        XmlUnionTypeClassifierFactory? attributeClassifierFactory = null,
        XmlUnionTypeClassifier? attributeClassifierInstance = null,
        Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?>? customClassifier = null,
        string? discriminatorAttributeName = null,
        string? discriminatorNamespace = null,
        FSharpUnionPlan? fsharpPlan = null)
    {
        if (!Enum.IsDefined(representation))
            throw new ArgumentOutOfRangeException(nameof(representation));
        if (discriminatorAttributeName is not null)
            XmlNameValidation.VerifyFourthEditionNCName(discriminatorAttributeName);

        UnionType = unionType;
        Cases = cases;
        Representation = representation;
        Constructor = constructor;
        Deconstructor = deconstructor;
        DefaultValueFactory = defaultValueFactory;
        AttributeClassifierFactory = attributeClassifierFactory;
        AttributeClassifierInstance = attributeClassifierInstance;
        CustomClassifier = customClassifier;
        DiscriminatorAttributeName = discriminatorAttributeName;
        DiscriminatorNamespace = discriminatorNamespace;
        FSharpPlan = fsharpPlan;
    }

    internal Type UnionType { get; }
    internal IReadOnlyList<XmlUnionCaseInfo> Cases { get; }
    internal XmlUnionRepresentation Representation { get; }
    internal Func<Type, object?, object>? Constructor { get; }
    internal Func<object, (Type? CaseType, object? CaseValue)>? Deconstructor { get; }
    internal Func<object>? DefaultValueFactory { get; }
    internal XmlUnionTypeClassifierFactory? AttributeClassifierFactory { get; }
    internal XmlUnionTypeClassifier? AttributeClassifierInstance { get; }
    internal Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?>? CustomClassifier { get; }
    internal string? DiscriminatorAttributeName { get; }
    internal string? DiscriminatorNamespace { get; }
    internal FSharpUnionPlan? FSharpPlan { get; }
    internal bool IsFSharpUnion => FSharpPlan is not null;

    internal XmlUnionMetadata WithCustomClassifier(Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?> classifier)
    {
        ArgumentNullException.ThrowIfNull(classifier);
        return new XmlUnionMetadata(
            UnionType, Cases, Representation, Constructor, Deconstructor, DefaultValueFactory,
            AttributeClassifierFactory, AttributeClassifierInstance, classifier,
            DiscriminatorAttributeName, DiscriminatorNamespace, FSharpPlan);
    }

    internal XmlUnionMetadata WithRepresentation(
        XmlUnionRepresentation representation,
        string? discriminatorAttributeName,
        string? discriminatorNamespace) =>
        new(
            UnionType, Cases, representation, Constructor, Deconstructor, DefaultValueFactory,
            AttributeClassifierFactory, AttributeClassifierInstance, CustomClassifier,
            discriminatorAttributeName ?? DiscriminatorAttributeName,
            discriminatorNamespace ?? DiscriminatorNamespace,
            FSharpPlan);

    internal ResolvedUnionContract Resolve(XmlSerializerOptions options) =>
        _resolvedByOptions.GetOrAdd(options, static (key, metadata) => metadata.BuildResolvedContract(key), this);

    private ResolvedUnionContract BuildResolvedContract(XmlSerializerOptions options)
    {
        if (FSharpPlan is not null)
        {
            return ResolveFSharp(options, FSharpPlan);
        }

        var resolvedCases = new XmlUnionCaseInfo[Cases.Count];
        XmlUnionCaseInfo? firstNullable = null;
        for (int i = 0; i < Cases.Count; i++)
        {
            XmlUnionCaseInfo raw = Cases[i];
            XmlUnionCaseInfo resolved;
            if (raw.Name.Length == 0)
            {
                XmlExpandedName caseRoot = XmlSerializer.ResolveUnionCaseRootName(raw.CaseType, options);
                resolved = raw.WithResolvedName(caseRoot.Name, raw.NamespaceUri.Length > 0 ? raw.NamespaceUri : caseRoot.Namespace);
            }
            else
            {
                resolved = raw;
            }

            if (options.FourthEdition)
                XmlNameValidation.VerifyFourthEditionNCName(resolved.Name);
            resolvedCases[i] = resolved;
            if (firstNullable is null && resolved.IsNullable)
                firstNullable = resolved;
        }

        var caseList = new ReadOnlyCollection<XmlUnionCaseInfo>(resolvedCases);
        var classifierContext = new XmlUnionClassifierContext(UnionType, caseList, options);

        // 4-tier classifier precedence (mirrors STJ 11):
        // 1. Contract-level delegate (XmlTypeInfo.UnionClassifier)
        // 2. Per-union [XmlUnion(TypeClassifier = ...)]
        // 3. Options-level XmlSerializerOptions.UnionClassifiers factories
        // 4. Built-in XML case tag / discriminator lookup
        Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?>? activeClassifier = CustomClassifier;
        if (activeClassifier is null)
        {
            if (AttributeClassifierInstance is { } inst)
            {
                activeClassifier = inst.Classify;
            }
            else if (AttributeClassifierFactory is { } attrFactory)
            {
                if (!attrFactory.CanClassify(classifierContext))
                    ThrowHelper.ThrowNotSupportedException($"Classifier factory '{attrFactory.GetType()}' cannot classify union '{UnionType}'.");
                XmlUnionTypeClassifier created = attrFactory.CreateClassifier(classifierContext);
                activeClassifier = created.Classify;
            }
            else
            {
                foreach (XmlUnionTypeClassifierFactory factory in options.GetFrozenUnionClassifiers())
                {
                    if (factory.CanClassify(classifierContext))
                    {
                        XmlUnionTypeClassifier created = factory.CreateClassifier(classifierContext);
                        activeClassifier = created.Classify;
                        break;
                    }
                }
            }
        }

        // Effective representation: if a custom/structural classifier is configured and representation
        // was left at default Tagged while the classifier explicitly handles unwrapped XML (e.g.
        // XmlUnionStructuralClassifier on [XmlUnion(TypeClassifier = typeof(XmlUnionStructuralClassifier))]),
        // treat Unwrapped when AttributeClassifierFactory is XmlUnionStructuralClassifier unless
        // the user explicitly requested Tagged/DiscriminatorAttribute? No — respect Representation explicitly
        // and auto-promote Tagged -> Unwrapped ONLY when [XmlUnion(TypeClassifier = ...)] is set without
        // explicit Representation? Better: keep Representation explicit (Unwrapped when using structural
        // classifier, or when a custom classifier is active on Unwrapped; AND allow custom classifiers to
        // inspect Tagged elements too if Representation == Tagged!).
        XmlUnionRepresentation effectiveRep = Representation;
        if (effectiveRep == XmlUnionRepresentation.Unwrapped && activeClassifier is null)
        {
            ThrowHelper.ThrowNotSupportedException(
                $"Unwrapped union representation on '{UnionType}' requires a registered XmlUnionTypeClassifier (for example, XmlUnionStructuralClassifier).");
        }

        var byType = new Dictionary<Type, XmlUnionCaseInfo>(resolvedCases.Length);
        var byExpandedName = new Dictionary<(string Name, string Ns), XmlUnionCaseInfo>(
            options.PropertyNameCaseInsensitive ? CaseInsensitiveExpandedNameComparer : StringOrdinalExpandedNameComparer);
        var byToken = new Dictionary<string, XmlUnionCaseInfo>(
            options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        for (int i = 0; i < resolvedCases.Length; i++)
        {
            XmlUnionCaseInfo c = resolvedCases[i];
            if (!byType.TryAdd(c.CaseType, c))
                ThrowHelper.ThrowInvalidOperationException($"Duplicate union case type '{c.CaseType}' on '{UnionType}'.");

            if (activeClassifier is null)
            {
                if (effectiveRep == XmlUnionRepresentation.Tagged)
                {
                    if (!byExpandedName.TryAdd((c.Name, c.NamespaceUri), c))
                    {
                        ThrowHelper.ThrowInvalidOperationException(
                            $"Ambiguous union case XML expanded name '{{{c.NamespaceUri}}}{c.Name}' on '{UnionType}'. Assign distinct [XmlRoot]/XmlUnionCaseInfo names or configure an XmlUnionTypeClassifier.");
                    }
                }
                else if (effectiveRep == XmlUnionRepresentation.DiscriminatorAttribute)
                {
                    if (!byToken.TryAdd(c.Name, c))
                    {
                        ThrowHelper.ThrowInvalidOperationException(
                            $"Ambiguous union case discriminator '{c.Name}' on '{UnionType}'. Assign distinct case names or configure an XmlUnionTypeClassifier.");
                    }
                }
            }
            else
            {
                byExpandedName.TryAdd((c.Name, c.NamespaceUri), c);
                byToken.TryAdd(c.Name, c);
            }
        }

        (string discAttr, string discNs, bool useXsiType) = ResolveDiscriminatorAttribute(options);
        return new ResolvedUnionContract(
            caseList, classifierContext, effectiveRep, activeClassifier, firstNullable,
            byType, byExpandedName, byToken, discAttr, discNs, useXsiType, fsharpByTag: null, fsharpByName: null);
    }

    private ResolvedUnionContract ResolveFSharp(XmlSerializerOptions options, FSharpUnionPlan plan)
    {
        if (Representation == XmlUnionRepresentation.Unwrapped)
            ThrowHelper.ThrowNotSupportedException($"F# discriminated union '{UnionType}' supports Tagged and DiscriminatorAttribute representations.");

        var byTag = new Dictionary<int, FSharpUnionCasePlan>(plan.Cases.Length);
        var byName = new Dictionary<string, FSharpUnionCasePlan>(
            options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        for (int i = 0; i < plan.Cases.Length; i++)
        {
            FSharpUnionCasePlan c = plan.Cases[i];
            if (options.FourthEdition)
            {
                XmlNameValidation.VerifyFourthEditionNCName(c.XmlName);
                for (int f = 0; f < c.Fields.Length; f++)
                    XmlNameValidation.VerifyFourthEditionNCName(c.Fields[f].XmlName);
            }
            byTag[c.Tag] = c;
            if (!byName.TryAdd(c.XmlName, c))
                ThrowHelper.ThrowInvalidOperationException($"Ambiguous F# union case XML name '{c.XmlName}' on '{UnionType}'.");
        }

        (string discAttr, string discNs, bool useXsiType) = ResolveDiscriminatorAttribute(options);
        return new ResolvedUnionContract(
            Array.Empty<XmlUnionCaseInfo>(),
            new XmlUnionClassifierContext(UnionType, Array.Empty<XmlUnionCaseInfo>(), options),
            Representation,
            activeClassifier: null,
            firstNullableCase: null,
            byType: new Dictionary<Type, XmlUnionCaseInfo>(),
            byExpandedName: new Dictionary<(string, string), XmlUnionCaseInfo>(),
            byToken: new Dictionary<string, XmlUnionCaseInfo>(StringComparer.Ordinal),
            discAttr, discNs, useXsiType, byTag, byName);
    }

    private (string AttrName, string AttrNs, bool UseXsiType) ResolveDiscriminatorAttribute(XmlSerializerOptions options)
    {
        if (DiscriminatorAttributeName is not null)
            return (DiscriminatorAttributeName, DiscriminatorNamespace ?? string.Empty, false);
        if (options.UseXsiTypeDiscriminator)
            return ("type", "http://www.w3.org/2001/XMLSchema-instance", true);
        return ("type", DiscriminatorNamespace ?? XmlTypeInfo.DiscriminatorNamespace, false);
    }

    internal static (XmlUnionTypeClassifierFactory? Factory, XmlUnionTypeClassifier? Instance) InstantiateClassifier(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type? classifierType)
    {
        if (classifierType is null)
            return (null, null);

        if (typeof(XmlUnionTypeClassifierFactory).IsAssignableFrom(classifierType))
        {
            var factory = (XmlUnionTypeClassifierFactory)(Activator.CreateInstance(classifierType)
                ?? throw new InvalidOperationException($"Failed to instantiate classifier factory '{classifierType}'."));
            return (factory, null);
        }

        if (typeof(XmlUnionTypeClassifier).IsAssignableFrom(classifierType))
        {
            var instance = (XmlUnionTypeClassifier)(Activator.CreateInstance(classifierType)
                ?? throw new InvalidOperationException($"Failed to instantiate classifier '{classifierType}'."));
            return (null, instance);
        }

        throw new ArgumentException(
            $"Type '{classifierType}' must derive from XmlUnionTypeClassifier or XmlUnionTypeClassifierFactory.",
            nameof(classifierType));
    }

    private static readonly IEqualityComparer<(string Name, string Ns)> StringOrdinalExpandedNameComparer =
        EqualityComparer<(string Name, string Ns)>.Create(
            static (a, b) => string.Equals(a.Name, b.Name, StringComparison.Ordinal) && string.Equals(a.Ns, b.Ns, StringComparison.Ordinal),
            static k => HashCode.Combine(k.Name, k.Ns));

    private static readonly IEqualityComparer<(string Name, string Ns)> CaseInsensitiveExpandedNameComparer =
        EqualityComparer<(string Name, string Ns)>.Create(
            static (a, b) => string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Ns, b.Ns, StringComparison.Ordinal),
            static k => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(k.Name), k.Ns));
}

internal sealed class ResolvedUnionContract
{
    internal ResolvedUnionContract(
        IReadOnlyList<XmlUnionCaseInfo> cases,
        XmlUnionClassifierContext classifierContext,
        XmlUnionRepresentation representation,
        Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?>? activeClassifier,
        XmlUnionCaseInfo? firstNullableCase,
        Dictionary<Type, XmlUnionCaseInfo> byType,
        Dictionary<(string Name, string Ns), XmlUnionCaseInfo> byExpandedName,
        Dictionary<string, XmlUnionCaseInfo> byToken,
        string discriminatorAttributeName,
        string discriminatorNamespace,
        bool useXsiType,
        Dictionary<int, FSharpUnionCasePlan>? fsharpByTag,
        Dictionary<string, FSharpUnionCasePlan>? fsharpByName)
    {
        Cases = cases;
        ClassifierContext = classifierContext;
        Representation = representation;
        ActiveClassifier = activeClassifier;
        FirstNullableCase = firstNullableCase;
        ByType = byType;
        ByExpandedName = byExpandedName;
        ByToken = byToken;
        DiscriminatorAttributeName = discriminatorAttributeName;
        DiscriminatorNamespace = discriminatorNamespace;
        UseXsiType = useXsiType;
        FSharpByTag = fsharpByTag;
        FSharpByName = fsharpByName;
    }

    internal IReadOnlyList<XmlUnionCaseInfo> Cases { get; }
    internal XmlUnionClassifierContext ClassifierContext { get; }
    internal XmlUnionRepresentation Representation { get; }
    internal Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?>? ActiveClassifier { get; }
    internal XmlUnionCaseInfo? FirstNullableCase { get; }
    internal Dictionary<Type, XmlUnionCaseInfo> ByType { get; }
    internal Dictionary<(string Name, string Ns), XmlUnionCaseInfo> ByExpandedName { get; }
    internal Dictionary<string, XmlUnionCaseInfo> ByToken { get; }
    internal string DiscriminatorAttributeName { get; }
    internal string DiscriminatorNamespace { get; }
    internal bool UseXsiType { get; }
    internal Dictionary<int, FSharpUnionCasePlan>? FSharpByTag { get; }
    internal Dictionary<string, FSharpUnionCasePlan>? FSharpByName { get; }
}
