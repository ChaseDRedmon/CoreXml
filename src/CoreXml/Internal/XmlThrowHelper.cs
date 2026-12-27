using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace CoreXml.Internal;

/// <summary>
/// Out-of-line exception helpers used by source-generated fast serializers and deserializers so
/// generated hot methods avoid inline <c>throw new</c> IL and remain small and inlineable.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class XmlThrowHelper
{
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowRequiredAttributeNull(string xmlName) =>
        throw new XmlProcessingException($"Required attribute '{xmlName}' is null.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowRequiredMemberNull(string xmlName) =>
        throw new XmlProcessingException($"Required member '{xmlName}' is null.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowNullTextMember(string memberName) =>
        throw new XmlProcessingException($"Null text '{memberName}' has no unambiguous XML representation; use an element member.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowPolymorphismNotSupported() =>
        throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");
}
