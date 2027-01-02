using System.Buffers;
using System.Security.Cryptography;
using CoreXml.Dom;
using CoreXml.XPath;

namespace CoreXml.Cryptography;

/// <summary>Identifies the set operation of an XML-Signature XPath Filter 2.0 (<c>dsig-xpath:XPath/@Filter</c>) clause.</summary>
public enum XmlDsigXPathFilterOperation
{
    /// <summary>Retains only nodes in the intersection of the current node-set and the matched subtrees (<c>intersect</c>).</summary>
    Intersect = 1,

    /// <summary>Removes the matched subtrees from the current node-set (<c>subtract</c>).</summary>
    Subtract = 2,

    /// <summary>Adds the matched subtrees (clipped to the input document) into the current node-set (<c>union</c>).</summary>
    Union = 3,
}

/// <summary>An immutable W3C XML-Signature XPath Filter 2.0 clause pairing a set operation with a compiled XPath 1.0 expression.</summary>
public sealed class XmlDsigXPathFilter
{
    /// <summary>Gets the filter set operation (<c>intersect</c>, <c>subtract</c>, or <c>union</c>).</summary>
    public XmlDsigXPathFilterOperation Operation { get; }

    /// <summary>Gets the compiled XPath 1.0 expression evaluated for this filter clause.</summary>
    public XmlXPathExpression Expression { get; }

    /// <summary>Initializes a new XPath Filter 2.0 clause from a precompiled expression.</summary>
    public XmlDsigXPathFilter(XmlDsigXPathFilterOperation operation, XmlXPathExpression expression)
    {
        if (!Enum.IsDefined(operation))
            throw new ArgumentOutOfRangeException(nameof(operation));
        ArgumentNullException.ThrowIfNull(expression);
        Operation = operation;
        Expression = expression;
    }

    /// <summary>Initializes a new XPath Filter 2.0 clause by compiling <paramref name="xpathExpression"/>.</summary>
    public XmlDsigXPathFilter(
        XmlDsigXPathFilterOperation operation,
        string xpathExpression,
        XmlNamespaceContext? namespaces = null,
        XmlXPathOptions? options = null)
        : this(operation, CompileFilterExpression(xpathExpression, namespaces, options))
    {
    }

    private static XmlXPathExpression CompileFilterExpression(
        string xpathExpression,
        XmlNamespaceContext? namespaces,
        XmlXPathOptions? options)
    {
        try
        {
            return XmlXPathExpression.Compile(xpathExpression, namespaces, options);
        }
        catch (XmlXPathException ex)
        {
            XmlSecurityFailureKind mapped = ex.FailureKind == XmlXPathFailureKind.LimitExceeded
                ? XmlSecurityFailureKind.LimitExceeded
                : XmlSecurityFailureKind.InvalidInput;
            throw XmlSecurityException.Create(mapped, ex.FailureCode, ex);
        }
    }
}

/// <summary>
/// Bounded, NativeAOT-compatible implementation of W3C XML-Signature XPath Filter 2.0
/// (<c>http://www.w3.org/2002/06/xmldsig-filter2</c>, REC-xmldsig-filter2-20021108)
/// backed by <see cref="XmlXPathDocument"/> and <see cref="Utf8Canonicalizer"/>.
/// Legacy XMLDSig XPath 1.0 (<c>http://www.w3.org/TR/1999/REC-xpath-19991116</c>) remains fail-closed.
/// </summary>
public static class XmlDsigXPathFilter2Transform
{
    /// <summary>
    /// Evaluates the ordered XPath Filter 2.0 clauses over <paramref name="utf8Xml"/> using pooled bitset set operations
    /// and writes the canonicalized UTF-8 subset directly into <paramref name="destination"/>.
    /// </summary>
    public static long Apply(
        ReadOnlySpan<byte> utf8Xml,
        IReadOnlyList<XmlDsigXPathFilter> filters,
        IBufferWriter<byte> destination,
        XmlCanonicalizationOptions? canonicalizationOptions = null,
        XmlXPathOptions? xpathOptions = null,
        Func<XmlXPathDocument, XmlXPathNode?>? hereNodeResolver = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentNullException.ThrowIfNull(destination);
        return ExecuteCore(utf8Xml, filters, destination, hash: null, canonicalizationOptions, xpathOptions, hereNodeResolver, cancellationToken);
    }

    /// <summary>
    /// Evaluates the ordered XPath Filter 2.0 clauses over <paramref name="utf8Xml"/> and returns the canonical UTF-8 bytes.
    /// </summary>
    public static byte[] ApplyToUtf8Bytes(
        ReadOnlySpan<byte> utf8Xml,
        IReadOnlyList<XmlDsigXPathFilter> filters,
        XmlCanonicalizationOptions? canonicalizationOptions = null,
        XmlXPathOptions? xpathOptions = null,
        Func<XmlXPathDocument, XmlXPathNode?>? hereNodeResolver = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filters);
        using var writer = new XmlPooledBufferWriter(Math.Min(Math.Max(utf8Xml.Length, 256), 65536), zeroBuffersOnDispose: true);
        _ = ExecuteCore(utf8Xml, filters, writer, hash: null, canonicalizationOptions, xpathOptions, hereNodeResolver, cancellationToken);
        return writer.ToArray();
    }

    /// <summary>
    /// Evaluates the ordered XPath Filter 2.0 clauses over <paramref name="utf8Xml"/> and streams the canonicalized subset
    /// directly into an <see cref="IncrementalHash"/> without buffering the full canonical output.
    /// </summary>
    public static byte[] ComputeDigest(
        ReadOnlySpan<byte> utf8Xml,
        XmlDigestAlgorithm digestAlgorithm,
        IReadOnlyList<XmlDsigXPathFilter> filters,
        XmlCanonicalizationOptions? canonicalizationOptions = null,
        XmlXPathOptions? xpathOptions = null,
        Func<XmlXPathDocument, XmlXPathNode?>? hereNodeResolver = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filters);
        HashAlgorithmName hashName = Utf8Canonicalizer.GetHashAlgorithmName(digestAlgorithm, out int expectedLen);
        using IncrementalHash hasher = IncrementalHash.CreateHash(hashName);
        _ = ExecuteCore(utf8Xml, filters, destination: null, hasher, canonicalizationOptions, xpathOptions, hereNodeResolver, cancellationToken);
        byte[] digest = new byte[expectedLen];
        _ = hasher.GetHashAndReset(digest);
        return digest;
    }

    private static long ExecuteCore(
        ReadOnlySpan<byte> utf8Xml,
        IReadOnlyList<XmlDsigXPathFilter> filters,
        IBufferWriter<byte>? destination,
        IncrementalHash? hash,
        XmlCanonicalizationOptions? canonicalizationOptions,
        XmlXPathOptions? xpathOptions,
        Func<XmlXPathDocument, XmlXPathNode?>? hereNodeResolver,
        CancellationToken cancellationToken)
    {
        XmlCanonicalizationOptions effectiveC14n = canonicalizationOptions ?? XmlCanonicalizationOptions.Default;
        XmlSecurityLimits limits = effectiveC14n.Limits;

        if (utf8Xml.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (utf8Xml.Length > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
        if (filters.Count == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_XPATH_FILTER_EMPTY");
        if (filters.Count > limits.MaxTransformsPerReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_TRANSFORMS");

        if (effectiveC14n.ExcludeEnvelopedSignature ||
            (effectiveC14n.TargetSelector is { } ts && (!ts.IsWholeDocument || ts.ElementName is not null)))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNSUPPORTED_FILTERED_C14N_OPTIONS");
        }

        XmlDocument dom;
        try
        {
            var readerOpts = new Utf8XmlReaderOptions
            {
                MaxDepth = limits.MaxDepth,
                MaxAttributes = limits.MaxAttributesPerElement,
                MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                SkipComments = false,
                SkipProcessingInstructions = false,
                SkipWhitespace = false,
            };
            dom = XmlDocument.Parse(utf8Xml, readerOpts, limits.MaxInputBytes);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        catch (NotSupportedException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw XmlSecurityException.FromProcessingException(ex);
        }

        using (dom)
        {
            XmlXPathDocument xpathDoc = XmlXPathDocument.Create(dom);

            // Map each Element XmlXPathNode's DocumentOrder -> 1-based StartElement ordinal (and subtree exclusive ordinal end).
            int nodeCount = xpathDoc.NodeCount;
            var elementOrdinals = new Dictionary<int, (int Ordinal, int SubtreeEndOrdinal)>(Math.Max(8, nodeCount / 2));
            int totalElements = BuildElementOrdinalMap(xpathDoc, elementOrdinals);

            int wordCount = ((totalElements + 1) + 63) >> 6;
            ulong[] activeMask = ArrayPool<ulong>.Shared.Rent(wordCount);
            ulong[]? clauseMask = null;
            try
            {
                clauseMask = ArrayPool<ulong>.Shared.Rent(wordCount);
                // W3C REC-xmldsig-filter2-20021108 §3.4:
                // Start with the input node-set I (all elements 1..totalElements plus top-level root).
                Array.Clear(activeMask, 0, wordCount);
                SetRange(activeMask, 1, totalElements + 1);
                bool rootIncluded = true;

                XmlXPathOptions effectiveXPath = xpathOptions ?? XmlXPathOptions.Default;
                var budget = new XmlXPathExecutionBudget(effectiveXPath.MaxEvaluationSteps);
                XmlXPathNode? resolvedHere = hereNodeResolver?.Invoke(xpathDoc);
                if (resolvedHere.HasValue && !ReferenceEquals(resolvedHere.Value.OwnerDocument, xpathDoc))
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_XPATH_HERE_DOCUMENT_MISMATCH");
                }

                var evalCtx = new XmlXPathContext
                {
                    Options = effectiveXPath,
                    Budget = budget,
                    CancellationToken = cancellationToken,
                };
                evalCtx.SetFunction("here", (args, _) =>
                {
                    if (args.Count != 0)
                    {
                        throw new XmlXPathException(
                            XmlXPathFailureKind.InvalidArgumentCount,
                            "CXML_XPATH_HERE_ARGS",
                            "XMLDSig function 'here()' takes zero arguments.");
                    }
                    if (resolvedHere is null)
                    {
                        throw new XmlXPathException(
                            XmlXPathFailureKind.InvalidExpression,
                            "CXML_XPATH_HERE_UNBOUND",
                            "XMLDSig function 'here()' requires a bound signature node context.");
                    }
                    return XmlXPathValue.FromNode(resolvedHere.Value);
                });

                for (int f = 0; f < filters.Count; f++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    XmlDsigXPathFilter filter = filters[f]
                        ?? throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_XPATH_FILTER_NULL");

                    if (filter.Expression.Expression.Length > effectiveXPath.MaxExpressionLength)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_XPATH_LIMIT_EXPR_LENGTH");

                    IReadOnlyList<XmlXPathNode> matched;
                    try
                    {
                        matched = filter.Expression.EvaluateNodeSet(xpathDoc.RootNode, evalCtx);
                    }
                    catch (XmlXPathException ex)
                    {
                        XmlSecurityFailureKind mapped = ex.FailureKind == XmlXPathFailureKind.LimitExceeded
                            ? XmlSecurityFailureKind.LimitExceeded
                            : XmlSecurityFailureKind.InvalidInput;
                        throw XmlSecurityException.Create(mapped, ex.FailureCode, ex);
                    }

                    Array.Clear(clauseMask, 0, wordCount);
                    bool clauseHasRoot = false;

                    for (int m = 0; m < matched.Count; m++)
                    {
                        XmlXPathNode node = matched[m];
                        if (node.Kind == XmlXPathNodeKind.Root)
                        {
                            clauseHasRoot = true;
                            SetRange(clauseMask, 1, totalElements + 1);
                            continue;
                        }
                        if (node.Kind == XmlXPathNodeKind.Element &&
                            elementOrdinals.TryGetValue(node.DocumentOrder, out var range))
                        {
                            SetRange(clauseMask, range.Ordinal, range.SubtreeEndOrdinal);
                            continue;
                        }

                        // Fail closed rather than silently dropping non-element nodes (which would fail-open on subtract).
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_XPATH_NON_ELEMENT_NODE");
                    }

                    switch (filter.Operation)
                    {
                        case XmlDsigXPathFilterOperation.Intersect:
                            rootIncluded &= clauseHasRoot;
                            for (int w = 0; w < wordCount; w++)
                                activeMask[w] &= clauseMask[w];
                            break;

                        case XmlDsigXPathFilterOperation.Subtract:
                            rootIncluded &= !clauseHasRoot;
                            for (int w = 0; w < wordCount; w++)
                                activeMask[w] &= ~clauseMask[w];
                            break;

                        case XmlDsigXPathFilterOperation.Union:
                            rootIncluded |= clauseHasRoot;
                            for (int w = 0; w < wordCount; w++)
                                activeMask[w] |= clauseMask[w];
                            break;
                    }
                }

                return Utf8Canonicalizer.CanonicalizeFiltered(
                    utf8Xml,
                    activeMask,
                    includeTopLevelNonElements: rootIncluded,
                    destination,
                    hash,
                    effectiveC14n,
                    cancellationToken);
            }
            finally
            {
                try
                {
                    ArrayPool<ulong>.Shared.Return(activeMask, clearArray: true);
                }
                finally
                {
                    if (clauseMask is not null)
                        ArrayPool<ulong>.Shared.Return(clauseMask, clearArray: true);
                }
            }
        }
    }

    private static int BuildElementOrdinalMap(
        XmlXPathDocument xpathDoc,
        Dictionary<int, (int Ordinal, int SubtreeEndOrdinal)> map)
    {
        int totalElements = 0;
        var openStack = new Stack<(int NodeOrder, int Ordinal, int SubtreeEndNodeOrder)>(16);

        // Preorder walk of XmlXPathDocument's dense node array gives exact 1-based StartElement ordinals!
        int nodeCount = xpathDoc.NodeCount;
        for (int i = 1; i < nodeCount; i++)
        {
            while (openStack.Count > 0 && i >= openStack.Peek().SubtreeEndNodeOrder)
            {
                (int closedOrder, int closedOrdinal, _) = openStack.Pop();
                map[closedOrder] = (closedOrdinal, totalElements + 1);
            }

            XmlXPathNode node = xpathDoc.GetNode(i);
            if (node.Kind == XmlXPathNodeKind.Element)
            {
                totalElements++;
                // Subtree end node order: next sibling if present, else parent's subtree end (or nodeCount).
                int subtreeEndNodeOrder = ComputeElementSubtreeEndNodeOrder(node, nodeCount);
                openStack.Push((i, totalElements, subtreeEndNodeOrder));
            }
        }

        while (openStack.Count > 0)
        {
            (int closedOrder, int closedOrdinal, _) = openStack.Pop();
            map[closedOrder] = (closedOrdinal, totalElements + 1);
        }

        return totalElements;
    }

    private static int ComputeElementSubtreeEndNodeOrder(XmlXPathNode element, int totalNodes)
    {
        XmlXPathNode? cur = element;
        while (cur is { } n)
        {
            if (n.NextSibling is { } sib)
                return sib.DocumentOrder;
            cur = n.Parent;
        }
        return totalNodes;
    }

    private static void SetRange(ulong[] bits, int startInclusive, int endExclusive)
    {
        for (int i = startInclusive; i < endExclusive; i++)
            bits[i >> 6] |= 1UL << (i & 63);
    }
}
