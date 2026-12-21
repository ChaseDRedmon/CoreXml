using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace System.Text.Xml.Cryptography;

/// <summary>
/// Isolated .NET 10 BCL interop shim for post-quantum certificate and SPKI operations
/// that carry <c>SYSLIB5006</c> on .NET 10 (routed via <c>*.net10.cs</c>; zero <c>#if NET*</c>).
/// </summary>
internal static class PqBclInterop
{
    public static bool IsMlDsaSupported => MLDsa.IsSupported;
    public static bool IsMlKemSupported => MLKem.IsSupported;

#pragma warning disable SYSLIB5006 // .NET 10 marks X.509/SPKI PQ extensions experimental; gated by [Experimental("STXPQC001")] on public callers.
    public static MLDsa? GetMlDsaPrivateKey(X509Certificate2 certificate) => certificate.GetMLDsaPrivateKey();
    public static MLDsa? GetMlDsaPublicKey(X509Certificate2 certificate) => certificate.GetMLDsaPublicKey();
    public static MLKem? GetMlKemPrivateKey(X509Certificate2 certificate) => certificate.GetMLKemPrivateKey();
    public static MLKem? GetMlKemPublicKey(X509Certificate2 certificate) => certificate.GetMLKemPublicKey();

    public static bool TryValidateMlDsaSpki(ReadOnlySpan<byte> spkiDer, MLDsaAlgorithm expectedAlgorithm)
    {
        if (!MLDsa.IsSupported)
            return false;
        try
        {
            using MLDsa key = MLDsa.ImportSubjectPublicKeyInfo(spkiDer);
            return key.Algorithm == expectedAlgorithm;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public static bool TryValidateMlKemSpki(ReadOnlySpan<byte> spkiDer, MLKemAlgorithm expectedAlgorithm)
    {
        if (!MLKem.IsSupported)
            return false;
        try
        {
            using MLKem key = MLKem.ImportSubjectPublicKeyInfo(spkiDer);
            return key.Algorithm == expectedAlgorithm;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
#pragma warning restore SYSLIB5006
}
