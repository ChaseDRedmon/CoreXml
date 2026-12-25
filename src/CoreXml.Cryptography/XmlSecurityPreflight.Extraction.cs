using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Cryptography;

internal enum PreflightMode : byte
{
    None = 0,
    FragmentValidate = 1,
    EncryptionEncrypt = 2,
    EncryptionDecrypt = 3,
    EnvelopedSign = 4,
    EnvelopedVerify = 5,
    MultiSignatureSign = 6,
    MultiSignatureVerify = 7,
}

[StructLayout(LayoutKind.Auto)]
internal struct ExtraTargetSpec
{
    public byte[] LocalUtf8;
    public byte[] NsUtf8;
    public XmlIdAttributeRule? IdRule;
    public (byte[] Local, byte[] Ns)[] Ancestors;
    public int MatchCount;
    public int StartOffset;
    public int Length;
    public string? TargetId;
    public ArenaSlice TempMatchedId;
    public bool HasTempMatchedId;
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct ResolvedExtraTarget(string? targetId, int startOffset, int length)
{
    public readonly string? TargetId = targetId;
    public readonly int StartOffset = startOffset;
    public readonly int Length = length;
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct MultiInspectedRef(
    string Uri,
    XmlDigestAlgorithm DigestAlgorithm,
    byte[] DeclaredDigestBytes,
    XmlTransformAlgorithm[] Transforms,
    string[]? PrefixList,
    string? ReferenceType = null,
    string? DigestAlgorithmUri = null);

internal ref struct PreflightExtractionState
{
    public PreflightMode Mode;
    public bool RejectExistingSignature;
    public bool CaptureMissingNamespaces;
    public bool HasSignatureParentSelector;
    public bool AllowReferenceTypeAttribute;
    public IXmlCustomSignatureProvider? CustomSignatureProvider;
    public IXmlKeyAgreementProvider? KeyAgreementProvider;
    public ReadOnlySpan<(byte[] Prefix, byte[] Uri)> InheritedNamespaces;
    public IReadOnlyList<XmlTargetSelector>? ExtraTargets;
    public XmlTargetSelector? AllowedNestedSignatureParent;

    public readonly bool NeedsElementQName =>
        Mode is PreflightMode.EncryptionEncrypt or PreflightMode.EnvelopedSign or PreflightMode.MultiSignatureSign;

    public bool ActiveKeyNameCapture;

    // EncryptionEncrypt / EnvelopedSign / MultiSignatureSign outputs
    public int ElementStart;
    public int ElementEnd;
    public byte[]? TargetQNameUtf8;
    public byte[]? MissingAncestorDeclUtf8;
    public bool IsEmptyElement;
    public int SpliceOffset;
    public int SignedInfoOrdinal;
    public ResolvedExtraTarget[]? ResolvedExtraTargets;

    // EncryptionDecrypt state & outputs
    public bool FoundSelectorTarget;
    public int SelectorTargetDepth;
    public bool InsideSelectorTarget;
    public bool SelectorTargetIsContainer;
    public int ContainerChildElementCount;
    public int EncDataStart;
    public int EncDataEnd;
    public int EncDataDepth;
    public int ResolvedEncDataDepth;
    public int EncDataKeyInfoDepth;
    public int EncKeyDepth;
    public int EncKeyCount;
    public int EncKeyMethodDepth;
    public int EncKeyInfoDepth;
    public int CipherDataDepth;
    public bool InEncDataCipherValue;
    public bool InEncKeyCipherValue;
    public bool InKeyName;
    public bool InX509Cert;
    public bool InOriginatorPublicKey;
    public bool SawAgreementMethodInEncKeyInfo;
    public bool SawKeyHintInEncKeyInfo;
    public bool HasContentAlg;
    public bool HasKeyMgmtAlg;
    public bool IsKeyWrapMethod;
    public int AgreementMethodDepth;
    public int KdfMethodDepth;
    public int OriginatorKeyInfoDepth;
    public int RecipientKeyInfoDepth;
    public string? OriginatorCurveOid;
    public byte[]? OriginatorPublicKeyBytes;
    public string? DeferredStructureFailureCode;
    public XmlEncryptionMode EncryptionMode;
    public XmlContentEncryptionAlgorithm ContentAlgorithm;
    public XmlKeyManagementAlgorithm KeyManagementAlgorithm;
    public string? ContentEncryptionUri;
    public string? KeyManagementUri;
    public string? OaepDigestUri;
    public string? MgfUri;
    public string? KdfDigestUri;
    public string? KeyWrapUri;
    public string? AgreementMethodUri;
    public string? KeyDerivationMethodUri;
    public bool IsCustomContentEncryption;
    public bool IsCustomKeyManagement;
    public byte[]? ContentCipherBytes;
    public byte[]? WrappedKeyBytes;
    public string? KeyNameHint;
    public byte[]? CertificateDerHint;
    public (byte[] Prefix, byte[] Uri)[]? ContainerNamespaces;

    // EnvelopedVerify & MultiSignatureVerify state & outputs
    public int SignatureCount;
    public bool SignatureIsDirectChildOfTarget;
    public int SignatureDepth;
    public int InKeyInfoDepth;
    public int InObjectDepth;
    public int SignedInfoInclusiveCount;
    public int RefInclusiveCount;
    public XmlCanonicalizationAlgorithm C14nAlgorithm;
    public XmlCanonicalizationAlgorithm RefC14nAlgorithm;
    public XmlSignatureAlgorithm SignatureAlgorithm;
    public XmlDigestAlgorithm DigestAlgorithm;
    public string? SignatureMethodUri;
    public XmlSignatureMethodParameters? SignatureMethodParameters;
    public bool InSignatureContext;
    public string? DigestMethodUri;
    public bool AllowSignatureMethodParams;
    public string[]? SignedInfoPrefixList;
    public string[]? RefPrefixList;
    public byte[]? DeclaredDigestBytes;
    public byte[]? SignatureValueBytes;
    public byte[]? ReferenceUriUtf8;
    public string? TargetLocalName;
    public string? TargetNamespaceUri;
    public bool InDigestValue;
    public bool InSignatureValue;
    public int SeenTransformsCount;
    public int TransformStackTop;
    public bool HasCurrentTransformAlg;
    public XmlTransformAlgorithm LastTransformAlg;

    // MultiSignatureVerify per-reference accumulators
    public string? CurrentRefUri;
    public XmlDigestAlgorithm CurrentRefDigestAlg;
    public string? CurrentRefDigestUri;
    public byte[]? CurrentRefDigestBytes;
    public string[]? CurrentRefPrefixList;
    public string? ReferenceType;
    public List<XmlTransformAlgorithm>? CurrentRefTransforms;
    public List<MultiInspectedRef>? References;
    public Dictionary<string, int>? ObjectOrdinalsById;

    public void InitializeSentinels()
    {
        ElementStart = -1;
        ElementEnd = -1;
        SpliceOffset = -1;
        SignedInfoOrdinal = -1;
        SelectorTargetDepth = -1;
        EncDataStart = -1;
        EncDataEnd = -1;
        EncDataDepth = -1;
        ResolvedEncDataDepth = -1;
        EncDataKeyInfoDepth = -1;
        EncKeyDepth = -1;
        EncKeyMethodDepth = -1;
        EncKeyInfoDepth = -1;
        AgreementMethodDepth = -1;
        KdfMethodDepth = -1;
        OriginatorKeyInfoDepth = -1;
        RecipientKeyInfoDepth = -1;
        CipherDataDepth = -1;
        SignatureDepth = -1;
        InKeyInfoDepth = -1;
        InObjectDepth = -1;
        TransformStackTop = -1;
    }

    public void ZeroOwnedSensitiveBuffers()
    {
        if (ContentCipherBytes is not null)
        {
            CryptographicOperations.ZeroMemory(ContentCipherBytes);
            ContentCipherBytes = null;
        }
        if (WrappedKeyBytes is not null)
        {
            CryptographicOperations.ZeroMemory(WrappedKeyBytes);
            WrappedKeyBytes = null;
        }
        if (MissingAncestorDeclUtf8 is not null)
        {
            CryptographicOperations.ZeroMemory(MissingAncestorDeclUtf8);
            MissingAncestorDeclUtf8 = null;
        }
        if (OriginatorPublicKeyBytes is not null)
        {
            CryptographicOperations.ZeroMemory(OriginatorPublicKeyBytes);
            OriginatorPublicKeyBytes = null;
        }
    }
}

public static partial class XmlSecurityPreflight
{
    private static ExtraTargetSpec[] PrepareExtraTargets(
        IReadOnlyList<XmlTargetSelector> targets,
        XmlSignatureProfile? signatureProfile)
    {
        var specs = new ExtraTargetSpec[targets.Count];
        for (int i = 0; i < targets.Count; i++)
        {
            XmlTargetSelector target = targets[i]
                ?? throw new ArgumentException("XML targets cannot contain null entries.", nameof(targets));
            if (target.IsWholeDocument || target.IdAttributeRule is null)
                throw new ArgumentException("Multi-reference XML targets must select identified elements (#ID) via XmlTargetSelector.ForIdentifiedElement.", nameof(targets));
            if (signatureProfile is not null && !signatureProfile.IsIdAttributeRuleAllowed(target.IdAttributeRule))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ID_RULE_MISMATCH");

            int ac = target.ExpectedAncestorPath.Count;
            var ancestors = ac > 0 ? new (byte[] Local, byte[] Ns)[ac] : [];
            for (int a = 0; a < ac; a++)
            {
                XmlExpandedName anc = target.ExpectedAncestorPath[a];
                ancestors[a] = (
                    Encoding.UTF8.GetBytes(anc.Name),
                    anc.Namespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(anc.Namespace));
            }

            specs[i] = new ExtraTargetSpec
            {
                LocalUtf8 = Encoding.UTF8.GetBytes(target.ElementName!.Name),
                NsUtf8 = target.ElementName.Namespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(target.ElementName.Namespace),
                IdRule = target.IdAttributeRule,
                Ancestors = ancestors,
                StartOffset = -1,
                Length = -1,
            };
        }
        return specs;
    }

    private static void OnStartElementExtraction(
        ref PreflightExtractionState ex,
        ref Utf8ByteArena arena,
        Utf8XmlNamespaceResolver nsResolver,
        int nsDeclCountBeforeElem,
        int depth,
        int elementOrdinal,
        int elemStart,
        ArenaSlice elemQNameSlice,
        bool isTarget,
        bool parentIsTarget,
        ElementRole role,
        ElementRole parentRole,
        ReadOnlySpan<byte> algSpan,
        bool hasAlgAttr,
        ReadOnlySpan<byte> typeSpan,
        bool hasTypeAttr,
        ReadOnlySpan<byte> uriSpan,
        bool hasUriAttr,
        ReadOnlySpan<byte> idSpan,
        bool hasIdAttr,
        ReadOnlySpan<byte> prefixListSpan,
        bool hasPrefixListAttr,
        XmlSignatureProfile? sigProfile,
        XmlEncryptionProfile? encProfile,
        XmlSecurityLimits limits,
        ref XmlPooledBufferWriter? extractLeafWriter)
    {
        switch (ex.Mode)
        {
            case PreflightMode.EncryptionEncrypt:
            {
                if (isTarget)
                {
                    ex.ElementStart = elemStart;
                    ex.TargetQNameUtf8 = arena.GetSpan(elemQNameSlice).ToArray();
                    if (ex.CaptureMissingNamespaces)
                        ex.MissingAncestorDeclUtf8 = BuildMissingAncestorDeclUtf8(nsResolver, nsDeclCountBeforeElem, depth);
                }
                break;
            }

            case PreflightMode.EnvelopedSign:
            case PreflightMode.MultiSignatureSign:
            {
                if (isTarget)
                    ex.TargetQNameUtf8 = arena.GetSpan(elemQNameSlice).ToArray();
                break;
            }

            case PreflightMode.EncryptionDecrypt:
            {
                OnStartElementDecryptExtraction(
                    ref ex, nsResolver, depth, elemStart, isTarget, role,
                    algSpan, hasAlgAttr, typeSpan, hasTypeAttr, uriSpan, hasUriAttr, encProfile!, ref extractLeafWriter);
                break;
            }

            case PreflightMode.EnvelopedVerify:
            {
                OnStartElementEnvelopedVerifyExtraction(
                    ref ex, depth, elementOrdinal, parentIsTarget, role, parentRole,
                    algSpan, hasAlgAttr, typeSpan, hasTypeAttr, uriSpan, hasUriAttr,
                    prefixListSpan, hasPrefixListAttr, sigProfile!, ref extractLeafWriter);
                break;
            }

            case PreflightMode.MultiSignatureVerify:
            {
                OnStartElementMultiVerifyExtraction(
                    ref ex, depth, elementOrdinal, parentIsTarget, role, parentRole,
                    algSpan, hasAlgAttr, typeSpan, hasTypeAttr, uriSpan, hasUriAttr,
                    idSpan, hasIdAttr, prefixListSpan, hasPrefixListAttr,
                    sigProfile!, limits, ref extractLeafWriter);
                break;
            }
        }
    }

    private static void OnStartElementDecryptExtraction(
        ref PreflightExtractionState ex,
        Utf8XmlNamespaceResolver nsResolver,
        int depth,
        int elemStart,
        bool isTarget,
        ElementRole role,
        ReadOnlySpan<byte> algSpan,
        bool hasAlgAttr,
        ReadOnlySpan<byte> typeSpan,
        bool hasTypeAttr,
        ReadOnlySpan<byte> uriSpan,
        bool hasUriAttr,
        XmlEncryptionProfile profile,
        ref XmlPooledBufferWriter? extractLeafWriter)
    {
        if (isTarget && !ex.FoundSelectorTarget && ex.EncDataEnd <= 0)
        {
            ex.FoundSelectorTarget = true;
            ex.InsideSelectorTarget = true;
            ex.SelectorTargetDepth = depth;
            if (role == ElementRole.XencEncryptedData)
            {
                ex.EncDataStart = elemStart;
                ex.EncDataDepth = depth;
                ex.ResolvedEncDataDepth = depth;
                ex.EncryptionMode = ParseEncryptionModeUtf8(hasTypeAttr, typeSpan, profile);
                if (ex.EncryptionMode == XmlEncryptionMode.Content && depth == 1)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ENC_TYPE_MISMATCH");
                ex.ContainerNamespaces = SnapshotEffectiveNamespacesUtf8(nsResolver, depth - 1);
            }
            else
            {
                ex.SelectorTargetIsContainer = true;
                ex.ContainerNamespaces = SnapshotEffectiveNamespacesUtf8(nsResolver, depth);
            }
            return;
        }

        if (ex.InsideSelectorTarget && ex.SelectorTargetIsContainer && depth == ex.SelectorTargetDepth + 1)
        {
            ex.ContainerChildElementCount++;
            if (ex.ContainerChildElementCount > 1 || role != ElementRole.XencEncryptedData)
            {
                ex.DeferredStructureFailureCode ??= "CXML_SEC_UNEXPECTED_ENC_STRUCTURE";
                return;
            }

            ex.EncDataStart = elemStart;
            ex.EncDataDepth = depth;
            ex.ResolvedEncDataDepth = depth;
            ex.EncryptionMode = ParseEncryptionModeUtf8(hasTypeAttr, typeSpan, profile);
            if (ex.EncryptionMode != XmlEncryptionMode.Content)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ENC_TYPE_MISMATCH");
            return;
        }

        if (ex.EncDataDepth > 0 && depth > ex.EncDataDepth)
        {
            if (depth == ex.EncDataDepth + 1)
            {
                if (role == ElementRole.XencContentEncryptionMethod)
                {
                    if (!hasAlgAttr)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
                    if (profile.IsContentEncryptionAlgorithmAllowed(algSpan, out ex.ContentAlgorithm))
                    {
                        ex.ContentEncryptionUri = XmlSecurityAlgorithmUris.GetUri(ex.ContentAlgorithm);
                        ex.IsCustomContentEncryption = false;
                    }
                    else
                    {
                        string encUri = Encoding.UTF8.GetString(algSpan);
                        if (!profile.IsContentEncryptionAlgorithmUriAllowed(encUri) ||
                            !profile.CryptoProviders.TryGetContentEncryptionProvider(encUri, out IXmlContentEncryptionProvider? encProv) ||
                            encProv is null ||
                            !encProv.IsSupportedOnCurrentPlatform(encUri))
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
                        }
                        ex.ContentEncryptionUri = encUri;
                        ex.IsCustomContentEncryption = true;
                    }
                    ex.HasContentAlg = true;
                }
                else if (role == ElementRole.XencCipherData)
                {
                    ex.CipherDataDepth = depth;
                }
                else if (role == ElementRole.XencEncryptedDataKeyInfo)
                {
                    ex.EncDataKeyInfoDepth = depth;
                }
                else
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                }
            }
            else if (ex.CipherDataDepth == ex.EncDataDepth + 1 && depth == ex.CipherDataDepth + 1)
            {
                if (role != ElementRole.XencCipherValue)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                ex.InEncDataCipherValue = true;
                (extractLeafWriter ??= new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true)).Reset();
            }
            else if (ex.EncKeyDepth < 0 && ex.EncDataKeyInfoDepth == ex.EncDataDepth + 1 && depth == ex.EncDataDepth + 2)
            {
                if (role != ElementRole.XencEncryptedKey)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                ex.EncKeyCount++;
                if (ex.EncKeyCount > 1)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MULTIPLE_ENCRYPTED_KEYS");
                ex.EncKeyDepth = depth;
            }
            else if (ex.EncKeyDepth > 0 && depth > ex.EncKeyDepth)
            {
                if (depth == ex.EncKeyDepth + 1)
                {
                    if (role == ElementRole.XencKeyEncryptionMethod)
                    {
                        ex.EncKeyMethodDepth = depth;
                        if (hasAlgAttr)
                        {
                            if (algSpan.SequenceEqual(Aes128KeyWrapUriUtf8) || algSpan.SequenceEqual(Aes256KeyWrapUriUtf8))
                            {
                                ex.IsKeyWrapMethod = true;
                                ex.KeyWrapUri = Encoding.UTF8.GetString(algSpan);
                            }
                            else
                            {
                                string kmUri = Encoding.UTF8.GetString(algSpan);
                                if (profile.CryptoProviders.TryGetKeyManagementProvider(kmUri, out IXmlKeyManagementProvider? kmProv) &&
                                    kmProv is not null &&
                                    profile.IsKeyManagementAlgorithmUriAllowed(kmUri))
                                {
                                    ex.KeyManagementUri = kmUri;
                                    ex.IsCustomKeyManagement = true;
                                }
                                else
                                {
                                    ex.KeyManagementUri = kmUri;
                                }
                            }
                        }
                    }
                    else if (role == ElementRole.XencCipherData)
                        ex.CipherDataDepth = depth;
                    else if (role == ElementRole.XencEncryptedKeyKeyInfo)
                        ex.EncKeyInfoDepth = depth;
                    else
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                }
                else if (ex.EncKeyMethodDepth > 0 && depth == ex.EncKeyMethodDepth + 1)
                {
                    if (role == ElementRole.DsDigestMethod && hasAlgAttr)
                        ex.OaepDigestUri = Encoding.UTF8.GetString(algSpan);
                    else if (role == ElementRole.XencMgf && hasAlgAttr)
                        ex.MgfUri = Encoding.UTF8.GetString(algSpan);
                    else if (ex.IsCustomKeyManagement && role == ElementRole.XencKeyDerivationMethod)
                    {
                        ex.KdfMethodDepth = depth;
                        if (hasAlgAttr)
                            ex.KeyDerivationMethodUri = Encoding.UTF8.GetString(algSpan);
                    }
                    else if (!ex.IsCustomKeyManagement && role is not (ElementRole.DsDigestMethod or ElementRole.XencMgf))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                }
                else if (ex.EncKeyMethodDepth > 0 && ex.KdfMethodDepth == ex.EncKeyMethodDepth + 1 && depth == ex.KdfMethodDepth + 1 && role == ElementRole.DsDigestMethod)
                {
                    if (hasAlgAttr)
                        ex.KdfDigestUri = Encoding.UTF8.GetString(algSpan);
                }
                else if (ex.CipherDataDepth == ex.EncKeyDepth + 1 && depth == ex.CipherDataDepth + 1)
                {
                    if (role != ElementRole.XencCipherValue)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                    ex.InEncKeyCipherValue = true;
                    (extractLeafWriter ??= new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true)).Reset();
                }
                else if (ex.EncKeyInfoDepth > 0)
                {
                    if (ex.AgreementMethodDepth < 0 && depth == ex.EncKeyInfoDepth + 1 && role == ElementRole.XencAgreementMethod)
                    {
                        if (ex.SawKeyHintInEncKeyInfo)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                        ex.SawAgreementMethodInEncKeyInfo = true;
                        ex.AgreementMethodDepth = depth;
                        if (hasAlgAttr)
                            ex.AgreementMethodUri = Encoding.UTF8.GetString(algSpan);
                    }
                    else if (ex.AgreementMethodDepth > 0 && depth > ex.AgreementMethodDepth)
                    {
                        if (depth == ex.AgreementMethodDepth + 1)
                        {
                            if (role == ElementRole.XencKeyDerivationMethod)
                            {
                                ex.KdfMethodDepth = depth;
                                if (hasAlgAttr)
                                    ex.KeyDerivationMethodUri = Encoding.UTF8.GetString(algSpan);
                            }
                            else if (role == ElementRole.XencOriginatorKeyInfo)
                                ex.OriginatorKeyInfoDepth = depth;
                            else if (role == ElementRole.XencRecipientKeyInfo)
                                ex.RecipientKeyInfoDepth = depth;
                            else
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                        }
                        else if (ex.KdfMethodDepth > 0 && depth == ex.KdfMethodDepth + 1 && role == ElementRole.DsDigestMethod)
                        {
                            if (hasAlgAttr)
                                ex.KdfDigestUri = Encoding.UTF8.GetString(algSpan);
                        }
                        else if (ex.OriginatorKeyInfoDepth > 0)
                        {
                            if (depth == ex.OriginatorKeyInfoDepth + 1 && role == ElementRole.DsKeyValue) { }
                            else if (depth == ex.OriginatorKeyInfoDepth + 2 && role == ElementRole.Dsig11EcKeyValue) { }
                            else if (depth == ex.OriginatorKeyInfoDepth + 3 && role == ElementRole.Dsig11NamedCurve)
                            {
                                if (hasUriAttr && uriSpan.StartsWith("urn:oid:"u8) && uriSpan.Length > 8)
                                    ex.OriginatorCurveOid = Encoding.UTF8.GetString(uriSpan[8..]);
                                else
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else if (depth == ex.OriginatorKeyInfoDepth + 3 && role == ElementRole.Dsig11PublicKey)
                            {
                                ex.InOriginatorPublicKey = true;
                                (extractLeafWriter ??= new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true)).Reset();
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (ex.RecipientKeyInfoDepth > 0)
                        {
                            if (depth == ex.RecipientKeyInfoDepth + 1 && role == ElementRole.DsKeyName)
                            {
                                ex.InKeyName = true;
                                ex.ActiveKeyNameCapture = true;
                            }
                            else if (depth == ex.RecipientKeyInfoDepth + 1 && role == ElementRole.XencX509Data) { }
                            else if (depth == ex.RecipientKeyInfoDepth + 2 && role == ElementRole.DsX509Certificate)
                            {
                                ex.InX509Cert = true;
                                if (ex.CertificateDerHint is null)
                                    (extractLeafWriter ??= new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true)).Reset();
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                        }
                    }
                    else if (ex.AgreementMethodDepth < 0 && depth == ex.EncKeyInfoDepth + 1 && role == ElementRole.DsKeyName)
                    {
                        if (ex.SawAgreementMethodInEncKeyInfo)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                        ex.SawKeyHintInEncKeyInfo = true;
                        ex.InKeyName = true;
                        ex.ActiveKeyNameCapture = true;
                    }
                    else if (ex.AgreementMethodDepth < 0 && depth == ex.EncKeyInfoDepth + 1 && role == ElementRole.XencX509Data)
                    {
                        if (ex.SawAgreementMethodInEncKeyInfo)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                        ex.SawKeyHintInEncKeyInfo = true;
                    }
                    else if (ex.AgreementMethodDepth < 0 && depth == ex.EncKeyInfoDepth + 2 && role == ElementRole.DsX509Certificate)
                    {
                        if (ex.SawAgreementMethodInEncKeyInfo)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                        ex.InX509Cert = true;
                        if (ex.CertificateDerHint is null)
                            (extractLeafWriter ??= new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true)).Reset();
                    }
                    else
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                    }
                }
                else
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                }
            }
            else
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
            }
        }
    }

    private static void OnStartElementEnvelopedVerifyExtraction(
        ref PreflightExtractionState ex,
        int depth,
        int elementOrdinal,
        bool parentIsTarget,
        ElementRole role,
        ElementRole parentRole,
        ReadOnlySpan<byte> algSpan,
        bool hasAlgAttr,
        ReadOnlySpan<byte> typeSpan,
        bool hasTypeAttr,
        ReadOnlySpan<byte> uriSpan,
        bool hasUriAttr,
        ReadOnlySpan<byte> prefixListSpan,
        bool hasPrefixListAttr,
        XmlSignatureProfile profile,
        ref XmlPooledBufferWriter? extractLeafWriter)
    {
        if (parentRole == ElementRole.DsSignatureMethod && !ex.AllowSignatureMethodParams)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_SIG_METHOD_PARAM");
        if (parentRole == ElementRole.DsDigestMethod)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DIGEST_PARAM");
        if (parentRole == ElementRole.ExcInclusiveNamespaces)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_C14N_PARAM");

        if (parentRole == ElementRole.DsCanonicalizationMethod && role != ElementRole.ExcInclusiveNamespaces)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_C14N_PARAM");

        if (parentRole == ElementRole.DsTransform)
        {
            if (ex.SeenTransformsCount != 2 || role != ElementRole.ExcInclusiveNamespaces)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_TRANSFORM_PARAM");
        }

        if (ex.SignatureDepth > 0 && ex.InKeyInfoDepth < 0 && depth > ex.SignatureDepth)
        {
            if (parentRole == ElementRole.DsSignature && role is not (ElementRole.DsSignedInfo or ElementRole.DsSignatureValue or ElementRole.DsKeyInfo))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_CHILD");
            if (parentRole == ElementRole.DsSignedInfo && role is not (ElementRole.DsCanonicalizationMethod or ElementRole.DsSignatureMethod or ElementRole.DsReference))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_SIGNED_INFO_CHILD");
            if (parentRole == ElementRole.DsReference && role is not (ElementRole.DsTransforms or ElementRole.DsDigestMethod or ElementRole.DsDigestValue))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_REFERENCE_CHILD");
            if (parentRole == ElementRole.DsTransforms && role != ElementRole.DsTransform)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_TRANSFORM_CHILD");
        }

        switch (role)
        {
            case ElementRole.DsSignature:
                ex.SignatureCount++;
                ex.SignatureDepth = depth;
                ex.SignatureIsDirectChildOfTarget = parentIsTarget;
                break;

            case ElementRole.DsSignedInfo:
                ex.SignedInfoOrdinal = elementOrdinal;
                break;

            case ElementRole.DsKeyInfo:
                if (parentRole == ElementRole.DsSignature)
                    ex.InKeyInfoDepth = depth;
                break;

            case ElementRole.DsCanonicalizationMethod:
                if (hasAlgAttr)
                    _ = profile.IsCanonicalizationAlgorithmAllowed(algSpan, out ex.C14nAlgorithm);
                break;

            case ElementRole.DsSignatureMethod:
                if (hasAlgAttr)
                {
                    if (profile.IsSignatureAlgorithmAllowed(algSpan, out ex.SignatureAlgorithm))
                    {
                        ex.SignatureMethodUri = XmlSecurityAlgorithmUris.GetUri(ex.SignatureAlgorithm);
                        ex.AllowSignatureMethodParams = false;
                    }
                    else
                    {
                        string sigUri = Encoding.UTF8.GetString(algSpan);
                        ex.SignatureMethodUri = sigUri;
                        ex.AllowSignatureMethodParams =
                            profile.CryptoProviders.TryGetSignatureProvider(sigUri, out IXmlSignatureAlgorithmProvider? sigProv) &&
                            sigProv is not null &&
                            sigProv.AllowsSignatureMethodParameters(sigUri);
                    }
                }
                break;

            case ElementRole.DsigMoreSignatureContext:
                ex.InSignatureContext = true;
                (extractLeafWriter ??= new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true)).Reset();
                break;

            case ElementRole.DsReference:
                if (hasTypeAttr && !typeSpan.IsEmpty)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_REFERENCE_TYPE");
                if (hasUriAttr)
                    ex.ReferenceUriUtf8 = uriSpan.ToArray();
                break;

            case ElementRole.DsTransform:
                ex.SeenTransformsCount++;
                break;

            case ElementRole.DsDigestMethod:
                if (parentRole == ElementRole.DsReference && hasAlgAttr)
                {
                    if (profile.IsDigestAlgorithmAllowed(algSpan, out ex.DigestAlgorithm))
                        ex.DigestMethodUri = XmlSecurityAlgorithmUris.GetUri(ex.DigestAlgorithm);
                    else
                        ex.DigestMethodUri = Encoding.UTF8.GetString(algSpan);
                }
                break;

            case ElementRole.DsDigestValue:
                ex.InDigestValue = true;
                (extractLeafWriter ??= new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true)).Reset();
                break;

            case ElementRole.DsSignatureValue:
                ex.InSignatureValue = true;
                (extractLeafWriter ??= new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true)).Reset();
                break;

            case ElementRole.ExcInclusiveNamespaces:
            {
                if (!hasPrefixListAttr)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INVALID_PREFIX_LIST");
                string[]? parsed = ParseAndValidatePrefixListUtf8(prefixListSpan);
                if (parentRole == ElementRole.DsCanonicalizationMethod)
                {
                    ex.SignedInfoInclusiveCount++;
                    if (ex.SignedInfoInclusiveCount > 1)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_C14N_PARAM");
                    ex.SignedInfoPrefixList = parsed;
                }
                else
                {
                    ex.RefInclusiveCount++;
                    if (ex.RefInclusiveCount > 1)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_C14N_PARAM");
                    ex.RefPrefixList = parsed;
                }
                break;
            }
        }
    }

    private static void OnStartElementMultiVerifyExtraction(
        ref PreflightExtractionState ex,
        int depth,
        int elementOrdinal,
        bool parentIsTarget,
        ElementRole role,
        ElementRole parentRole,
        ReadOnlySpan<byte> algSpan,
        bool hasAlgAttr,
        ReadOnlySpan<byte> typeSpan,
        bool hasTypeAttr,
        ReadOnlySpan<byte> uriSpan,
        bool hasUriAttr,
        ReadOnlySpan<byte> idSpan,
        bool hasIdAttr,
        ReadOnlySpan<byte> prefixListSpan,
        bool hasPrefixListAttr,
        XmlSignatureProfile profile,
        XmlSecurityLimits limits,
        ref XmlPooledBufferWriter? extractLeafWriter)
    {
        if (parentRole == ElementRole.DsSignatureMethod && !ex.AllowSignatureMethodParams)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_SIG_METHOD_PARAM");
        if (parentRole == ElementRole.DsDigestMethod)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DIGEST_PARAM");
        if (parentRole == ElementRole.ExcInclusiveNamespaces)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_C14N_PARAM");

        if (parentRole == ElementRole.DsCanonicalizationMethod && role != ElementRole.ExcInclusiveNamespaces)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_C14N_PARAM");

        if (parentRole == ElementRole.DsTransform)
        {
            if (!ex.HasCurrentTransformAlg ||
                !XmlSecurityAlgorithmUris.IsExclusiveTransform(ex.LastTransformAlg) ||
                role != ElementRole.ExcInclusiveNamespaces)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_TRANSFORM_PARAM");
            }
        }

        if (ex.SignatureDepth > 0 && ex.InKeyInfoDepth < 0 && ex.InObjectDepth < 0 && depth > ex.SignatureDepth)
        {
            if (parentRole == ElementRole.DsSignature && role is not (ElementRole.DsSignedInfo or ElementRole.DsSignatureValue or ElementRole.DsKeyInfo or ElementRole.DsObject))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_DS_CHILD");
            if (parentRole == ElementRole.DsSignedInfo && role is not (ElementRole.DsCanonicalizationMethod or ElementRole.DsSignatureMethod or ElementRole.DsReference))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_SIGNED_INFO_CHILD");
            if (parentRole == ElementRole.DsReference && role is not (ElementRole.DsTransforms or ElementRole.DsDigestMethod or ElementRole.DsDigestValue))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_REFERENCE_CHILD");
            if (parentRole == ElementRole.DsTransforms && role != ElementRole.DsTransform)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_TRANSFORM_CHILD");
        }

        switch (role)
        {
            case ElementRole.DsSignature:
                ex.SignatureCount++;
                if (ex.SignatureCount > 1)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_MULTIPLE_SIGNATURES");
                ex.SignatureDepth = depth;
                ex.SignatureIsDirectChildOfTarget = ex.HasSignatureParentSelector ? parentIsTarget : depth == 1;
                break;

            case ElementRole.DsSignedInfo:
                ex.SignedInfoOrdinal = elementOrdinal;
                break;

            case ElementRole.DsKeyInfo:
                if (parentRole == ElementRole.DsSignature)
                    ex.InKeyInfoDepth = depth;
                break;

            case ElementRole.DsObject:
                ex.InObjectDepth = depth;
                if (hasIdAttr && !idSpan.IsEmpty)
                {
                    if (!XmlName.IsValidNCName(idSpan))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_ID");
                    string objId = Encoding.UTF8.GetString(idSpan);
                    ex.ObjectOrdinalsById ??= new Dictionary<string, int>(StringComparer.Ordinal);
                    if (!ex.ObjectOrdinalsById.TryAdd(objId, elementOrdinal))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_ID");
                }
                break;

            case ElementRole.DsCanonicalizationMethod:
                if (hasAlgAttr)
                    _ = profile.IsCanonicalizationAlgorithmAllowed(algSpan, out ex.C14nAlgorithm);
                break;

            case ElementRole.DsSignatureMethod:
                if (hasAlgAttr)
                {
                    if (profile.IsSignatureAlgorithmAllowed(algSpan, out ex.SignatureAlgorithm))
                    {
                        ex.SignatureMethodUri = XmlSecurityAlgorithmUris.GetUri(ex.SignatureAlgorithm);
                        ex.AllowSignatureMethodParams = false;
                    }
                    else
                    {
                        string sigUri = Encoding.UTF8.GetString(algSpan);
                        ex.SignatureAlgorithm = default;
                        ex.SignatureMethodUri = sigUri;
                        ex.AllowSignatureMethodParams =
                            profile.CryptoProviders.TryGetSignatureProvider(sigUri, out IXmlSignatureAlgorithmProvider? sigProv) &&
                            sigProv is not null &&
                            sigProv.AllowsSignatureMethodParameters(sigUri);
                    }
                }
                break;

            case ElementRole.DsigMoreSignatureContext:
                ex.InSignatureContext = true;
                (extractLeafWriter ??= new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true)).Reset();
                break;

            case ElementRole.DsReference:
                if (hasTypeAttr && !typeSpan.IsEmpty)
                {
                    if (!ex.AllowReferenceTypeAttribute)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_REFERENCE_TYPE");
                    ex.ReferenceType = Encoding.UTF8.GetString(typeSpan);
                }
                else
                {
                    ex.ReferenceType = null;
                }
                ex.CurrentRefUri = hasUriAttr ? Encoding.UTF8.GetString(uriSpan) : null;
                (ex.CurrentRefTransforms ??= new List<XmlTransformAlgorithm>(2)).Clear();
                ex.CurrentRefPrefixList = null;
                ex.RefInclusiveCount = 0;
                ex.CurrentRefDigestBytes = null;
                break;

            case ElementRole.DsTransform:
                if (!hasAlgAttr || !XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(algSpan, out XmlTransformAlgorithm parsedT))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_TRANSFORM");
                ex.CurrentRefTransforms!.Add(parsedT);
                if (ex.CurrentRefTransforms.Count > limits.MaxTransformsPerReference)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_TRANSFORMS");
                ex.HasCurrentTransformAlg = true;
                ex.LastTransformAlg = parsedT;
                break;

            case ElementRole.DsDigestMethod:
                if (parentRole == ElementRole.DsReference && hasAlgAttr)
                {
                    if (profile.IsDigestAlgorithmAllowed(algSpan, out ex.CurrentRefDigestAlg))
                        ex.CurrentRefDigestUri = XmlSecurityAlgorithmUris.GetUri(ex.CurrentRefDigestAlg);
                    else
                        ex.CurrentRefDigestUri = Encoding.UTF8.GetString(algSpan);
                }
                break;

            case ElementRole.DsDigestValue:
                ex.InDigestValue = true;
                (extractLeafWriter ??= new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true)).Reset();
                break;

            case ElementRole.DsSignatureValue:
                ex.InSignatureValue = true;
                (extractLeafWriter ??= new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true)).Reset();
                break;

            case ElementRole.ExcInclusiveNamespaces:
            {
                if (!hasPrefixListAttr)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INVALID_PREFIX_LIST");
                string[]? parsedPl = ParseAndValidatePrefixListUtf8(prefixListSpan);
                if (parentRole == ElementRole.DsCanonicalizationMethod)
                {
                    ex.SignedInfoInclusiveCount++;
                    if (ex.SignedInfoInclusiveCount > 1)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_C14N_PARAM");
                    ex.SignedInfoPrefixList = parsedPl;
                }
                else
                {
                    ex.RefInclusiveCount++;
                    if (ex.RefInclusiveCount > 1)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_C14N_PARAM");
                    ex.CurrentRefPrefixList = parsedPl;
                }
                break;
            }
        }
    }

    private static XmlPooledBufferWriter? GetActiveBase64ExtractWriter(
        ref PreflightExtractionState ex,
        ElementRole activeRole,
        XmlPooledBufferWriter? certCaptureWriter,
        XmlPooledBufferWriter? extractLeafWriter,
        bool captureCurrentCertBase64)
    {
        if (ex.Mode == PreflightMode.None)
            return null;

        if (ex.Mode == PreflightMode.EncryptionDecrypt)
        {
            if ((ex.InEncDataCipherValue || ex.InEncKeyCipherValue) && activeRole == ElementRole.XencCipherValue)
                return extractLeafWriter;
            if (ex.InOriginatorPublicKey && activeRole == ElementRole.Dsig11PublicKey)
                return extractLeafWriter;
            if (ex.InX509Cert && ex.CertificateDerHint is null && activeRole == ElementRole.DsX509Certificate)
                return captureCurrentCertBase64 ? certCaptureWriter : extractLeafWriter;
            return null;
        }

        if (ex.Mode is PreflightMode.EnvelopedVerify or PreflightMode.MultiSignatureVerify)
        {
            if ((ex.InDigestValue && activeRole == ElementRole.DsDigestValue) ||
                (ex.InSignatureValue && activeRole == ElementRole.DsSignatureValue) ||
                (ex.InSignatureContext && activeRole == ElementRole.DsigMoreSignatureContext))
            {
                return extractLeafWriter;
            }
        }

        return null;
    }

    private static void OnEndCertificateExtraction(
        ref PreflightExtractionState ex,
        int depth,
        XmlPooledBufferWriter? extractLeafWriter)
    {
        if (ex.Mode == PreflightMode.EncryptionDecrypt && ex.InX509Cert)
        {
            if (ex.CertificateDerHint is null && extractLeafWriter is not null)
                ex.CertificateDerHint = extractLeafWriter.ToArray();
            extractLeafWriter?.Reset();
            ex.InX509Cert = false;
        }
    }

    private static void OnEndBase64LeafExtraction(
        ref PreflightExtractionState ex,
        ElementRole role,
        int depth,
        XmlPooledBufferWriter? extractLeafWriter)
    {
        if (ex.Mode == PreflightMode.EncryptionDecrypt && role == ElementRole.Dsig11PublicKey)
        {
            if (ex.InOriginatorPublicKey)
            {
                ex.OriginatorPublicKeyBytes = extractLeafWriter!.ToArray();
                extractLeafWriter.Reset();
                ex.InOriginatorPublicKey = false;
            }
            return;
        }

        if (ex.Mode == PreflightMode.EncryptionDecrypt && role == ElementRole.XencCipherValue)
        {
            if (ex.InEncDataCipherValue)
            {
                ex.ContentCipherBytes = extractLeafWriter!.ToArray();
                extractLeafWriter.Reset();
                ex.InEncDataCipherValue = false;
            }
            else if (ex.InEncKeyCipherValue)
            {
                ex.WrappedKeyBytes = extractLeafWriter!.ToArray();
                extractLeafWriter.Reset();
                ex.InEncKeyCipherValue = false;
            }
            return;
        }

        if (ex.Mode is PreflightMode.EnvelopedVerify or PreflightMode.MultiSignatureVerify)
        {
            if (role == ElementRole.DsDigestValue && ex.InDigestValue)
            {
                byte[] digest = extractLeafWriter!.ToArray();
                extractLeafWriter.Reset();
                ex.InDigestValue = false;
                if (ex.Mode == PreflightMode.EnvelopedVerify)
                    ex.DeclaredDigestBytes = digest;
                else
                    ex.CurrentRefDigestBytes = digest;
            }
            else if (role == ElementRole.DsSignatureValue && ex.InSignatureValue)
            {
                ex.SignatureValueBytes = extractLeafWriter!.ToArray();
                extractLeafWriter.Reset();
                ex.InSignatureValue = false;
            }
            else if (role == ElementRole.DsigMoreSignatureContext && ex.InSignatureContext)
            {
                if (extractLeafWriter!.WrittenCount > 255)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_SIGNATURE_CONTEXT");
                ex.SignatureMethodParameters = new XmlSignatureMethodParameters(extractLeafWriter.ToArray());
                extractLeafWriter.Reset();
                ex.InSignatureContext = false;
            }
        }
    }

    private static void OnEndKeyNameExtraction(
        ref PreflightExtractionState ex,
        int depth,
        XmlPooledBufferWriter? keyNameWriter)
    {
        if (ex.Mode == PreflightMode.EncryptionDecrypt && ex.InKeyName)
        {
            ex.KeyNameHint ??= keyNameWriter is not null && keyNameWriter.WrittenCount > 0
                ? Encoding.UTF8.GetString(keyNameWriter.WrittenSpan)
                : string.Empty;
            ex.InKeyName = false;
            ex.ActiveKeyNameCapture = false;
        }
    }

    private static void OnEndElementExtraction(
        ref PreflightExtractionState ex,
        ReadOnlySpan<byte> utf8Xml,
        int depth,
        int endOffset,
        int elementOrdinal,
        bool isTarget,
        ElementRole role,
        XmlSignatureProfile? signatureProfile)
    {
        switch (ex.Mode)
        {
            case PreflightMode.EncryptionEncrypt:
                if (isTarget)
                    ex.ElementEnd = endOffset;
                break;

            case PreflightMode.EnvelopedSign:
            case PreflightMode.MultiSignatureSign:
                if (isTarget)
                {
                    ex.SignedInfoOrdinal = elementOrdinal + 2;
                    if (endOffset >= 2 && utf8Xml[endOffset - 2] == (byte)'/' && utf8Xml[endOffset - 1] == (byte)'>')
                    {
                        ex.IsEmptyElement = true;
                        ex.SpliceOffset = endOffset - 2;
                    }
                    else
                    {
                        ex.IsEmptyElement = false;
                        int closeStart = utf8Xml[..endOffset].LastIndexOf((byte)'<');
                        if (closeStart < 0)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
                        ex.SpliceOffset = closeStart;
                    }
                }
                break;

            case PreflightMode.EncryptionDecrypt:
                if (depth == ex.EncKeyMethodDepth)
                {
                    if (!ex.IsKeyWrapMethod && !ex.IsCustomKeyManagement)
                    {
                        ex.KeyManagementAlgorithm = XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256;
                        ex.KeyManagementUri = XmlSecurityAlgorithmUris.RsaOaep11;
                        ex.HasKeyMgmtAlg = true;
                    }
                    else if (ex.IsCustomKeyManagement)
                    {
                        ex.HasKeyMgmtAlg = true;
                    }
                    ex.EncKeyMethodDepth = -1;
                }
                if (depth == ex.KdfMethodDepth)
                    ex.KdfMethodDepth = -1;
                if (depth == ex.OriginatorKeyInfoDepth)
                    ex.OriginatorKeyInfoDepth = -1;
                if (depth == ex.RecipientKeyInfoDepth)
                    ex.RecipientKeyInfoDepth = -1;
                if (depth == ex.AgreementMethodDepth)
                    ex.AgreementMethodDepth = -1;
                if (depth == ex.CipherDataDepth)
                    ex.CipherDataDepth = -1;
                if (depth == ex.EncKeyInfoDepth)
                    ex.EncKeyInfoDepth = -1;
                if (depth == ex.EncKeyDepth)
                    ex.EncKeyDepth = -1;
                if (depth == ex.EncDataKeyInfoDepth)
                    ex.EncDataKeyInfoDepth = -1;
                if (depth == ex.EncDataDepth)
                {
                    ex.EncDataEnd = endOffset;
                    ex.EncDataDepth = -1;
                }
                if (depth == ex.SelectorTargetDepth)
                    ex.InsideSelectorTarget = false;
                break;

            case PreflightMode.EnvelopedVerify:
                if (depth == ex.InKeyInfoDepth)
                    ex.InKeyInfoDepth = -1;
                if (depth == ex.SignatureDepth)
                    ex.SignatureDepth = -1;
                break;

            case PreflightMode.MultiSignatureVerify:
                if (role == ElementRole.DsReference)
                {
                    if (ex.CurrentRefUri is null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MISSING_REFERENCE_URI");
                    string refDigestUri = ex.CurrentRefDigestUri ?? (Enum.IsDefined(ex.CurrentRefDigestAlg) ? XmlSecurityAlgorithmUris.GetUri(ex.CurrentRefDigestAlg) : string.Empty);
                    int expectedLen = GetExpectedDigestByteLength(refDigestUri, signatureProfile);
                    if (ex.CurrentRefDigestBytes is null || expectedLen <= 0 || ex.CurrentRefDigestBytes.Length != expectedLen)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_INVALID_DIGEST_LENGTH");

                    (ex.References ??= new List<MultiInspectedRef>(4)).Add(new MultiInspectedRef(
                        ex.CurrentRefUri,
                        ex.CurrentRefDigestAlg,
                        ex.CurrentRefDigestBytes,
                        ex.CurrentRefTransforms!.ToArray(),
                        ex.CurrentRefPrefixList,
                        ex.ReferenceType,
                        refDigestUri));
                    ex.ReferenceType = null;
                    ex.CurrentRefDigestAlg = default;
                    ex.CurrentRefDigestUri = null;
                }
                if (depth == ex.InObjectDepth)
                    ex.InObjectDepth = -1;
                if (depth == ex.InKeyInfoDepth)
                    ex.InKeyInfoDepth = -1;
                if (depth == ex.SignatureDepth)
                    ex.SignatureDepth = -1;
                break;
        }
    }

    private static void CheckContainerPlaintext(
        ref PreflightExtractionState ex,
        XmlTokenType tokenType,
        scoped ReadOnlySpan<byte> textUtf8,
        int stackCount)
    {
        if (ex.InsideSelectorTarget && ex.SelectorTargetIsContainer && ex.EncDataDepth < 0 &&
            stackCount == ex.SelectorTargetDepth &&
            tokenType != XmlTokenType.Whitespace &&
            !XmlWhitespace.IsAllXmlWhitespace(textUtf8))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
        }
    }

    private static void FinalizeExtraction(
        ref PreflightExtractionState ex,
        XmlSignatureProfile? sigProfile,
        XmlTargetSelector targetSelector,
        string? targetId)
    {
        switch (ex.Mode)
        {
            case PreflightMode.EncryptionDecrypt:
                if (ex.DeferredStructureFailureCode is not null)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, ex.DeferredStructureFailureCode);
                if (ex.EncDataStart < 0 || ex.EncDataEnd <= ex.EncDataStart || ex.ResolvedEncDataDepth <= 0)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_TARGET_NOT_FOUND");
                if (!ex.HasContentAlg || !ex.HasKeyMgmtAlg || ex.EncKeyCount != 1 ||
                    ex.ContentCipherBytes is null || ex.WrappedKeyBytes is null)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_ENCRYPTED_NODE");
                }
                if (XmlSecurityAlgorithmUris.IsKeyAgreement(ex.KeyManagementAlgorithm) &&
                    (ex.OriginatorPublicKeyBytes is null || ex.OriginatorPublicKeyBytes.Length == 0 || string.IsNullOrEmpty(ex.OriginatorCurveOid)))
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_INCOMPLETE_ENCRYPTED_NODE");
                }
                break;

            case PreflightMode.EnvelopedVerify:
                if (ex.SignatureCount == 0)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_SIGNATURE_MISSING");
                if (!ex.SignatureIsDirectChildOfTarget)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_SIGNATURE_LOCATION_MISMATCH");
                if (ex.SignedInfoInclusiveCount > 0 && !XmlSecurityAlgorithmUris.IsExclusive(ex.C14nAlgorithm))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_C14N_PARAM");

                if (ex.ReferenceUriUtf8 is null)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MISSING_REFERENCE_URI");

                if (targetSelector.IsWholeDocument)
                {
                    if (!sigProfile!.AllowWholeDocumentReference || ex.ReferenceUriUtf8.Length != 0)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_REFERENCE_URI_MISMATCH");
                }
                else
                {
                    if (!sigProfile!.AllowSameDocumentIdReference ||
                        ex.ReferenceUriUtf8.Length < 2 ||
                        ex.ReferenceUriUtf8[0] != (byte)'#' ||
                        !string.Equals(Encoding.UTF8.GetString(ex.ReferenceUriUtf8.AsSpan(1)), targetId, StringComparison.Ordinal))
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_REFERENCE_URI_MISMATCH");
                    }
                }

                if (!XmlSecurityAlgorithmUris.TryMapTransformToCanonicalization(sigProfile.RequiredTransforms[1], out ex.RefC14nAlgorithm))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_C14N");
                if (ex.RefInclusiveCount > 0 && !XmlSecurityAlgorithmUris.IsExclusive(ex.RefC14nAlgorithm))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_TRANSFORM_PARAM");

                string envDigestUri = ex.DigestMethodUri ?? (Enum.IsDefined(ex.DigestAlgorithm) ? XmlSecurityAlgorithmUris.GetUri(ex.DigestAlgorithm) : string.Empty);
                int expectedDigestLen = GetExpectedDigestByteLength(envDigestUri, sigProfile);
                if (ex.DeclaredDigestBytes is null || expectedDigestLen <= 0 || ex.DeclaredDigestBytes.Length != expectedDigestLen)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_INVALID_DIGEST_LENGTH");

                string envSigUri = ex.SignatureMethodUri ?? (Enum.IsDefined(ex.SignatureAlgorithm) ? XmlSecurityAlgorithmUris.GetUri(ex.SignatureAlgorithm) : string.Empty);
                if (ex.SignatureValueBytes is null || !IsSignatureValueLengthValidForProfile(envSigUri, ex.SignatureAlgorithm, ex.SignatureValueBytes.Length, sigProfile))
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGNATURE_INVALID");
                }
                break;

            case PreflightMode.MultiSignatureVerify:
                if (ex.SignatureCount == 0)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_SEC_SIGNATURE_MISSING");
                if (!ex.SignatureIsDirectChildOfTarget)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_SIGNATURE_LOCATION_MISMATCH");
                if (ex.SignedInfoInclusiveCount > 0 && !XmlSecurityAlgorithmUris.IsExclusive(ex.C14nAlgorithm))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_C14N_PARAM");
                string multiSigUri = ex.SignatureMethodUri ?? (Enum.IsDefined(ex.SignatureAlgorithm) ? XmlSecurityAlgorithmUris.GetUri(ex.SignatureAlgorithm) : string.Empty);
                if (ex.SignatureValueBytes is null || !IsSignatureValueLengthValidForProfile(multiSigUri, ex.SignatureAlgorithm, ex.SignatureValueBytes.Length, sigProfile!))
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_SIGNATURE_INVALID");
                }
                break;
        }
    }

    private static int GetExpectedDigestByteLength(string? digestUri, XmlSignatureProfile? profile)
    {
        if (string.IsNullOrEmpty(digestUri))
            return 0;
        if (profile is not null &&
            profile.CryptoProviders.TryGetDigestProvider(digestUri, out IXmlDigestAlgorithmProvider? dp) &&
            dp is not null)
        {
            return dp.GetDigestByteLength(digestUri);
        }
        if (XmlSecurityAlgorithmUris.TryParseDigestAlgorithm(digestUri, out XmlDigestAlgorithm builtInDig))
        {
            _ = Utf8Canonicalizer.GetHashAlgorithmName(builtInDig, out int expectedLen);
            return expectedLen;
        }
        return 0;
    }

    private static bool IsSignatureValueLengthValidForProfile(
        string sigUri,
        XmlSignatureAlgorithm builtInAlg,
        int signatureLength,
        XmlSignatureProfile profile)
    {
        if (!string.IsNullOrEmpty(sigUri) &&
            profile.CryptoProviders.TryGetSignatureProvider(sigUri, out IXmlSignatureAlgorithmProvider? sp) &&
            sp is not null)
        {
            return sp.IsSignatureLengthValid(sigUri, signatureLength, profile.KeyConstraints);
        }
        return XmlSignatureCrypto.IsSignatureValueLengthValid(builtInAlg, signatureLength, profile.MinimumRsaKeySizeBits);
    }

    private static XmlEncryptionMode ParseEncryptionModeUtf8(bool hasTypeAttr, ReadOnlySpan<byte> typeUtf8, XmlEncryptionProfile profile)
    {
        if (hasTypeAttr && typeUtf8.SequenceEqual(XmlEncElementTypeUtf8))
        {
            if (!profile.AllowElementReplacement)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ENC_TYPE_DISALLOWED");
            return XmlEncryptionMode.Element;
        }

        if (hasTypeAttr && typeUtf8.SequenceEqual(XmlEncContentTypeUtf8))
        {
            if (!profile.AllowContentReplacement)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ENC_TYPE_DISALLOWED");
            return XmlEncryptionMode.Content;
        }

        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ENC_TYPE_DISALLOWED");
    }

    private static (byte[] Prefix, byte[] Uri)[] SnapshotEffectiveNamespacesUtf8(
        Utf8XmlNamespaceResolver nsResolver,
        int maxDepth)
    {
        int count = nsResolver.BindingCount;
        if (count == 0)
            return [];

        StackBuffer64<int> pickedStorage = default;
        Span<int> picked = count <= 64 ? pickedStorage.AsSpan() : new int[count];
        int pickedCount = 0;

        for (int i = count - 1; i >= 0; i--)
        {
            nsResolver.GetBinding(i, out int depth, out ReadOnlySpan<byte> pfx, out _);
            if (depth > maxDepth)
                continue;

            bool seen = false;
            for (int p = 0; p < pickedCount; p++)
            {
                nsResolver.GetBinding(picked[p], out _, out ReadOnlySpan<byte> prevPfx, out _);
                if (pfx.SequenceEqual(prevPfx))
                {
                    seen = true;
                    break;
                }
            }
            if (!seen)
                picked[pickedCount++] = i;
        }

        if (pickedCount == 0)
            return [];

        var result = new (byte[] Prefix, byte[] Uri)[pickedCount];
        for (int i = 0; i < pickedCount; i++)
        {
            nsResolver.GetBinding(picked[pickedCount - 1 - i], out _, out ReadOnlySpan<byte> pfx, out ReadOnlySpan<byte> uri);
            result[i] = (pfx.IsEmpty ? [] : pfx.ToArray(), uri.IsEmpty ? [] : uri.ToArray());
        }
        return result;
    }

    private static byte[]? BuildMissingAncestorDeclUtf8(
        Utf8XmlNamespaceResolver nsResolver,
        int nsDeclCountBeforeElem,
        int targetDepth)
    {
        int totalCount = nsResolver.BindingCount;
        if (nsDeclCountBeforeElem <= 0)
            return null;

        StackBuffer64<int> pickedStorage = default;
        Span<int> picked = nsDeclCountBeforeElem <= 64 ? pickedStorage.AsSpan() : new int[nsDeclCountBeforeElem];
        int pickedCount = 0;
        int maxNameLen = 1024;

        for (int i = nsDeclCountBeforeElem - 1; i >= 0; i--)
        {
            nsResolver.GetBinding(i, out int depth, out ReadOnlySpan<byte> pfx, out ReadOnlySpan<byte> uri);
            if (depth >= targetDepth)
                continue;
            if (pfx.IsEmpty && uri.IsEmpty)
                continue;

            bool shadowed = false;
            for (int local = nsDeclCountBeforeElem; local < totalCount; local++)
            {
                nsResolver.GetBinding(local, out _, out ReadOnlySpan<byte> localPfx, out _);
                if (pfx.SequenceEqual(localPfx))
                {
                    shadowed = true;
                    break;
                }
            }
            if (shadowed)
                continue;

            for (int p = 0; p < pickedCount; p++)
            {
                nsResolver.GetBinding(picked[p], out _, out ReadOnlySpan<byte> prevPfx, out _);
                if (pfx.SequenceEqual(prevPfx))
                {
                    shadowed = true;
                    break;
                }
            }
            if (!shadowed)
            {
                picked[pickedCount++] = i;
                int nameLen = pfx.IsEmpty ? 5 : 6 + pfx.Length;
                if (nameLen > maxNameLen)
                    maxNameLen = nameLen;
            }
        }

        if (pickedCount == 0)
            return null;

        using var buffer = new XmlPooledBufferWriter((int)Math.Min((long)pickedCount * 48L, 65536L), zeroBuffersOnDispose: true);
        StackBuffer128<byte> stackNameBufStorage = default;
        Span<byte> stackNameBuf = stackNameBufStorage.AsSpan();
        using (var xmlWriter = new Utf8XmlWriter(buffer, new XmlWriterOptions
        {
            MaxDepth = 1,
            MaxNameLength = maxNameLen,
            MaxAttributes = pickedCount,
            MaxDocumentBytes = long.MaxValue,
            NamespaceMode = true,
        }))
        {
            xmlWriter.StartElementUtf8("_"u8);
            for (int i = pickedCount - 1; i >= 0; i--)
            {
                nsResolver.GetBinding(picked[i], out _, out ReadOnlySpan<byte> pfx, out ReadOnlySpan<byte> uri);
                if (pfx.IsEmpty)
                {
                    xmlWriter.AttributeUtf8("xmlns"u8, uri);
                }
                else
                {
                    int nameByteLen = 6 + pfx.Length;
                    byte[]? rentedName = nameByteLen > stackNameBuf.Length ? ArrayPool<byte>.Shared.Rent(nameByteLen) : null;
                    Span<byte> nameBuf = rentedName is not null ? rentedName.AsSpan(0, nameByteLen) : stackNameBuf[..nameByteLen];
                    try
                    {
                        "xmlns:"u8.CopyTo(nameBuf);
                        pfx.CopyTo(nameBuf[6..]);
                        xmlWriter.AttributeUtf8(nameBuf, uri);
                    }
                    finally
                    {
                        if (rentedName is not null)
                            ArrayPool<byte>.Shared.Return(rentedName, clearArray: true);
                    }
                }
            }
            xmlWriter.EndElement();
            xmlWriter.Complete();
        }
        return buffer.WrittenSpan[2..^2].ToArray();
    }

    internal static string[]? ParseAndValidatePrefixListUtf8(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
            return null;

        int tokenCount = 0;
        ReadOnlySpan<byte> scan = utf8;
        while (!scan.IsEmpty)
        {
            int nonWs = scan.IndexOfAnyExcept(XmlWhitespace.Utf8SearchValues);
            if (nonWs < 0)
                break;
            scan = scan[nonWs..];
            int ws = scan.IndexOfAny(XmlWhitespace.Utf8SearchValues);
            ReadOnlySpan<byte> token = ws < 0 ? scan : scan[..ws];
            if (!token.SequenceEqual("#default"u8) && !XmlName.IsValidNCName(token))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_PREFIX_LIST");
            tokenCount++;
            if (ws < 0)
                break;
            scan = scan[(ws + 1)..];
        }

        if (tokenCount == 0)
            return null;

        var result = new string[tokenCount];
        int writeIdx = 0;
        scan = utf8;
        while (!scan.IsEmpty)
        {
            int nonWs = scan.IndexOfAnyExcept(XmlWhitespace.Utf8SearchValues);
            if (nonWs < 0)
                break;
            scan = scan[nonWs..];
            int ws = scan.IndexOfAny(XmlWhitespace.Utf8SearchValues);
            ReadOnlySpan<byte> token = ws < 0 ? scan : scan[..ws];
            result[writeIdx++] = token.SequenceEqual("#default"u8) ? "#default" : Encoding.UTF8.GetString(token);
            if (ws < 0)
                break;
            scan = scan[(ws + 1)..];
        }

        return result;
    }
}
