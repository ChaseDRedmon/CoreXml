using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml;

namespace System.Text.Xml.CoreWCF
{
    /// <summary>
    /// Out-of-line exception helpers for hot CoreWCF bridge and scalar paths so RyuJIT can inline
    /// small per-token / per-value methods without inline <c>throw new</c> IL penalties.
    /// </summary>
    internal static class CoreWcfThrowHelper
    {
        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ThrowReaderAtEof() =>
            throw new InvalidOperationException("The reader is at EOF.");

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ThrowNullCannotRepresent(Type type) =>
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Null cannot represent '{type}'."));

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ThrowUnsupportedScalar(Type type) =>
            throw new NotSupportedException(string.Create(CultureInfo.InvariantCulture, $"Unsupported scalar type: {type.FullName}."));

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ThrowInvalidBoolean(string text) =>
            throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"The string '{text}' is not a valid Boolean value."));

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ThrowOverflow(string message) =>
            throw new OverflowException(message);

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ThrowInvalidOperation(string message) =>
            throw new InvalidOperationException(message);

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ThrowXmlException(string message) =>
            throw new XmlException(message);
    }
}
