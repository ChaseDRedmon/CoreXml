using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Xml.XPath;

namespace System.Text.Xml.XPath2.Internal;

internal sealed class XPath2ScopeFrame(XPath2ScopeFrame? parent, string namespaceUri, string localName, XdmSequence value)
{
    private readonly XPath2ScopeFrame? _parent = parent;
    private readonly string _namespaceUri = namespaceUri;
    private readonly string _localName = localName;
    private readonly XdmSequence _value = value;

    internal bool TryLookup(string namespaceUri, string localName, out XdmSequence value)
    {
        for (XPath2ScopeFrame? cur = this; cur is not null; cur = cur._parent)
        {
            if (string.Equals(cur._namespaceUri, namespaceUri, StringComparison.Ordinal) &&
                string.Equals(cur._localName, localName, StringComparison.Ordinal))
            {
                value = cur._value;
                return true;
            }
        }
        value = XdmSequence.Empty;
        return false;
    }
}

internal sealed class XPath2StringBudget
{
    private long _charsAllocated;

    internal void CheckAndCharge(long length, long maxTotalStringChars)
    {
        if (length <= 0)
            return;

        while (true)
        {
            long current = Volatile.Read(ref _charsAllocated);
            if (length > maxTotalStringChars - current)
            {
                throw new XmlXPathException(
                    XmlXPathFailureKind.LimitExceeded,
                    "STX_XPATH2_LIMIT_STRING_LENGTH",
                    string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 cumulative string allocation exceeded MaxTotalStringChars ({maxTotalStringChars})."));
            }
            if (Interlocked.CompareExchange(ref _charsAllocated, current + length, current) == current)
                return;
        }
    }
}

internal sealed class XPath2ExecutionState
{
    private static readonly ConditionalWeakTable<XmlXPathDocument, Dictionary<string, List<int>>> s_idIndexes = new();

    private readonly XmlXPathExecutionBudget _budget;
    private readonly XPath2StringBudget? _sharedStringBudget;
    private long _stringCharsAllocated;
    private int _evalDepth;
    private DateTimeOffset? _currentDateTime;

    internal XmlXPath2Context Context { get; }
    internal XmlXPath2Options Options { get; }
    internal FrozenDictionary<string, string> StaticNamespaces { get; }
    internal XmlXPathNode CurrentNode { get; }
    internal CancellationToken CancellationToken { get; }

    internal XPath2ExecutionState(
        XmlXPath2Context context,
        FrozenDictionary<string, string> staticNamespaces,
        XmlXPathNode initialContextNode)
    {
        Context = context;
        Options = context.Options ?? XmlXPath2Options.Default;
        StaticNamespaces = staticNamespaces;
        CurrentNode = context.CurrentNode ?? initialContextNode;
        CancellationToken = context.CancellationToken;
        CancellationToken.ThrowIfCancellationRequested();
        _budget = context.Budget ?? new XmlXPathExecutionBudget(Options.MaxEvaluationSteps);
        _sharedStringBudget = context.SharedStringBudget;
    }

    internal DateTimeOffset CurrentDateTime => _currentDateTime ??= DateTimeOffset.UtcNow;

    internal void ChargeSteps(long steps = 1)
    {
        if (steps <= 0)
            return;

        if (steps >= 256)
            CancellationToken.ThrowIfCancellationRequested();

        _budget.Charge(steps, CancellationToken);
    }

    internal void EnterDepth()
    {
        if (++_evalDepth > Options.MaxEvaluationDepth)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "STX_XPATH2_LIMIT_DEPTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 evaluation depth exceeded MaxEvaluationDepth ({Options.MaxEvaluationDepth})."));
        }
    }

    internal void ExitDepth() => _evalDepth--;

    internal void CheckSequenceLength(long count)
    {
        if (count > Options.MaxSequenceLength)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "STX_XPATH2_LIMIT_SEQUENCE_LENGTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 sequence length ({count}) exceeded MaxSequenceLength ({Options.MaxSequenceLength})."));
        }
    }

    internal void CheckAndChargeString(long length)
    {
        if (length > Options.MaxStringLength)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "STX_XPATH2_LIMIT_STRING_LENGTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 string length ({length}) exceeded MaxStringLength ({Options.MaxStringLength})."));
        }
        if (length <= 0)
            return;
        if (_sharedStringBudget is not null)
        {
            _sharedStringBudget.CheckAndCharge(length, Options.MaxTotalStringChars);
            return;
        }
        if (length > Options.MaxTotalStringChars - _stringCharsAllocated)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "STX_XPATH2_LIMIT_STRING_LENGTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 cumulative string allocation exceeded MaxTotalStringChars ({Options.MaxTotalStringChars})."));
        }
        _stringCharsAllocated += length;
    }

    internal void EnsureStringLengthOnly(long length)
    {
        if (length > Options.MaxStringLength)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "STX_XPATH2_LIMIT_STRING_LENGTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 string length ({length}) exceeded MaxStringLength ({Options.MaxStringLength})."));
        }
    }

    internal static bool TryFindElementsById(XmlXPathDocument doc, string id, CancellationToken cancellationToken, out List<int>? orders)
    {
        if (!s_idIndexes.TryGetValue(doc, out Dictionary<string, List<int>>? index))
        {
            Dictionary<string, List<int>> built = BuildIdIndex(doc, cancellationToken);
            s_idIndexes.TryAdd(doc, built);
            index = s_idIndexes.TryGetValue(doc, out Dictionary<string, List<int>>? winner) ? winner : built;
        }
        return index.TryGetValue(id, out orders);
    }

    private static Dictionary<string, List<int>> BuildIdIndex(XmlXPathDocument doc, CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        int count = doc.NodeCount;
        for (int i = 1; i < count; i++)
        {
            if ((i & 0xFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            XmlXPathNode node = doc.GetNode(i);
            if (node.Kind != XmlXPathNodeKind.Element)
                continue;

            foreach (XmlXPathNode attr in node.EnumerateAttributes())
            {
                bool isXmlId = string.Equals(attr.LocalName, "id", StringComparison.Ordinal) &&
                    string.Equals(attr.NamespaceUri, XPath2Namespaces.Xml, StringComparison.Ordinal);
                bool isIdAttr = isXmlId ||
                    (attr.NamespaceUri.Length == 0 &&
                        (string.Equals(attr.LocalName, "id", StringComparison.Ordinal) ||
                         string.Equals(attr.LocalName, "Id", StringComparison.Ordinal) ||
                         string.Equals(attr.LocalName, "ID", StringComparison.Ordinal)));

                if (!isIdAttr)
                    continue;

                string raw = isXmlId ? XmlId.Normalize(attr.StringValue) : attr.StringValue;
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                foreach (Range r in raw.AsSpan().SplitAny(XmlWhitespace.CharSearchValues))
                {
                    ReadOnlySpan<char> tok = raw.AsSpan(r);
                    if (tok.IsEmpty)
                        continue;

                    string key = tok.Length == raw.Length ? raw : tok.ToString();
                    if (!map.TryGetValue(key, out List<int>? list))
                    {
                        list = new List<int>(1);
                        map[key] = list;
                    }
                    if (list.Count == 0 || list[^1] != i)
                        list.Add(i);
                }
            }
        }
        return map;
    }

    internal XmlXPathNode ResolveExternalDocument(string uri, string? baseUri, bool allowMissingReturnNull)
    {
        if (Context.DocumentResolver is null)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "STX_XPATH2_EXTERNAL_DOCUMENT_DENIED",
                "External document access (doc/doc-available/document) is denied by default. Supply an explicit IXmlXPath2DocumentResolver.");
        }

        XmlXPathDocument? resolved = Context.DocumentResolver.ResolveDocument(uri, baseUri);
        if (resolved is null)
        {
            if (allowMissingReturnNull)
                return default;
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidExpression,
                "FODC0002",
                $"Document '{uri}' could not be resolved by IXmlXPath2DocumentResolver.");
        }
        return resolved.RootNode;
    }
}
