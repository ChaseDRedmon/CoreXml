namespace System.Text.Xml.Serialization;

/// <summary>
/// Configures polymorphic XML serialization behavior on a base class or interface,
/// including opt-in C# 15 closed type hierarchy discovery.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = false, Inherited = false)]
public sealed class XmlPolymorphicAttribute : Attribute
{
    private bool? _inferClosedTypePolymorphism;

    /// <summary>
    /// Gets or sets a value indicating whether derived types should be inferred from C# 15
    /// <c>closed</c> hierarchy metadata on this type. Setting <see langword="false"/> explicitly
    /// opts this hierarchy out of a global <see cref="XmlSerializerOptions.InferClosedTypePolymorphism"/>
    /// or <see cref="XmlSourceGenerationOptionsAttribute.InferClosedTypePolymorphism"/> setting.
    /// </summary>
    public bool InferClosedTypePolymorphism
    {
        get => _inferClosedTypePolymorphism == true;
        set => _inferClosedTypePolymorphism = value;
    }

    internal bool? InferClosedTypePolymorphismOrNull => _inferClosedTypePolymorphism;
}

/// <summary>
/// Registers a supported derived type (closed or open generic) for polymorphic XML serialization
/// of the annotated base class or interface, with an optional deterministic XML discriminator token.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true, Inherited = false)]
public sealed class XmlDerivedTypeAttribute : Attribute
{
    /// <summary>Registers <paramref name="derivedType"/> using its default XML discriminator token.</summary>
    public XmlDerivedTypeAttribute(Type derivedType)
    {
        DerivedType = derivedType;
    }

    /// <summary>Registers <paramref name="derivedType"/> using <paramref name="typeDiscriminator"/> as its XML discriminator token.</summary>
    public XmlDerivedTypeAttribute(Type derivedType, string typeDiscriminator)
    {
        DerivedType = derivedType;
        TypeDiscriminator = typeDiscriminator;
    }

    /// <summary>Gets the registered derived type (closed concrete type or open generic type definition).</summary>
    public Type DerivedType { get; }

    /// <summary>Gets the optional explicit XML discriminator token; null derives the token from the type's XML root name.</summary>
    public string? TypeDiscriminator { get; }
}
