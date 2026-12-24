using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using CoreXml.XPath;

namespace CoreXml.XPath2.Internal;

internal sealed class XPath2ScopeFrame(XPath2ScopeFrame? parent, string namespaceUri, string localName, XdmSequence value)
{
    private readonly XPath2ScopeFrame? _parent = parent;
    private readonly string _namespaceUri = namespaceUri;
    private readonly string _localName = localName;
    private XdmSequence _value = value;

    internal void SetValue(XdmSequence value) => _value = value;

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
                    "CXML_XPATH2_LIMIT_STRING_LENGTH",
                    string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 cumulative string allocation exceeded MaxTotalStringChars ({maxTotalStringChars})."));
            }
            if (Interlocked.CompareExchange(ref _charsAllocated, current + length, current) == current)
                return;
        }
    }
}

internal sealed class XPath2ExecutionState
{
    private const int MaxPooledNodeListCapacity = 1024;
    private const int MaxPooledItemListCapacity = 1024;
    private static readonly ConditionalWeakTable<XmlXPathDocument, Dictionary<string, List<int>>> s_idIndexes = new();

    [ThreadStatic]
    private static XPath2ExecutionState? t_reusableState;

    private XmlXPathExecutionBudget? _sharedBudget;
    private XPath2StringBudget? _sharedStringBudget;
    private long _localSteps;
    private long _stringCharsAllocated;
    private int _evalDepth;
    private DateTimeOffset? _currentDateTime;
    private List<XmlXPathNode>? _scratchNodeList0;
    private List<XmlXPathNode>? _scratchNodeList1;
    private List<XmlXPathNode>? _scratchNodeList2;
    private List<XmlXPathNode>? _scratchNodeList3;
    private List<XdmItem>? _scratchItemList0;
    private List<XdmItem>? _scratchItemList1;
    private List<XdmItem>? _scratchItemList2;
    private List<XdmItem>? _scratchItemList3;

    internal XmlXPath2Context Context { get; private set; }
    internal XmlXPath2Options Options { get; private set; }
    internal FrozenDictionary<string, string> StaticNamespaces { get; private set; }
    internal XmlXPathNode CurrentNode { get; private set; }
    internal CancellationToken CancellationToken { get; private set; }

    private XPath2ExecutionState(
        XmlXPath2Context context,
        FrozenDictionary<string, string> staticNamespaces,
        XmlXPathNode initialContextNode)
    {
        Context = context;
        Options = context.Options ?? XmlXPath2Options.Default;
        StaticNamespaces = staticNamespaces;
        CurrentNode = context.CurrentNode ?? initialContextNode;
        CancellationToken = context.CancellationToken;
        _sharedBudget = context.Budget;
        _sharedStringBudget = context.SharedStringBudget;
        _localSteps = 0;
    }

    internal static XPath2ExecutionState Rent(
        XmlXPath2Context context,
        FrozenDictionary<string, string> staticNamespaces,
        XmlXPathNode initialContextNode)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        XPath2ExecutionState? state = t_reusableState;
        if (state is null)
            return new XPath2ExecutionState(context, staticNamespaces, initialContextNode);

        t_reusableState = null;
        state.Initialize(context, staticNamespaces, initialContextNode);
        return state;
    }

    private void Initialize(
        XmlXPath2Context context,
        FrozenDictionary<string, string> staticNamespaces,
        XmlXPathNode initialContextNode)
    {
        Context = context;
        Options = context.Options ?? XmlXPath2Options.Default;
        StaticNamespaces = staticNamespaces;
        CurrentNode = context.CurrentNode ?? initialContextNode;
        CancellationToken = context.CancellationToken;
        _sharedBudget = context.Budget;
        _sharedStringBudget = context.SharedStringBudget;
        _localSteps = 0;
        _stringCharsAllocated = 0;
        _evalDepth = 0;
        _currentDateTime = null;
    }

    internal void Return()
    {
        Context = null!;
        Options = null!;
        StaticNamespaces = null!;
        CurrentNode = default;
        CancellationToken = default;
        _sharedBudget = null;
        _sharedStringBudget = null;
        _localSteps = 0;
        _stringCharsAllocated = 0;
        _evalDepth = 0;
        _currentDateTime = null;
        t_reusableState = this;
    }

    internal List<XmlXPathNode> RentNodeList()
    {
        if (_scratchNodeList0 is { } l0) { _scratchNodeList0 = null; return l0; }
        if (_scratchNodeList1 is { } l1) { _scratchNodeList1 = null; return l1; }
        if (_scratchNodeList2 is { } l2) { _scratchNodeList2 = null; return l2; }
        if (_scratchNodeList3 is { } l3) { _scratchNodeList3 = null; return l3; }
        return new List<XmlXPathNode>(8);
    }

    internal void ReturnNodeList(List<XmlXPathNode> list)
    {
        list.Clear();
        if (list.Capacity > MaxPooledNodeListCapacity)
            return;
        if (_scratchNodeList0 is null) { _scratchNodeList0 = list; return; }
        if (_scratchNodeList1 is null) { _scratchNodeList1 = list; return; }
        if (_scratchNodeList2 is null) { _scratchNodeList2 = list; return; }
        if (_scratchNodeList3 is null) { _scratchNodeList3 = list; }
    }

    internal List<XdmItem> RentItemList()
    {
        if (_scratchItemList0 is { } l0) { _scratchItemList0 = null; return l0; }
        if (_scratchItemList1 is { } l1) { _scratchItemList1 = null; return l1; }
        if (_scratchItemList2 is { } l2) { _scratchItemList2 = null; return l2; }
        if (_scratchItemList3 is { } l3) { _scratchItemList3 = null; return l3; }
        return new List<XdmItem>(8);
    }

    internal void ReturnItemList(List<XdmItem> list)
    {
        list.Clear();
        if (list.Capacity > MaxPooledItemListCapacity)
            return;
        if (_scratchItemList0 is null) { _scratchItemList0 = list; return; }
        if (_scratchItemList1 is null) { _scratchItemList1 = list; return; }
        if (_scratchItemList2 is null) { _scratchItemList2 = list; return; }
        if (_scratchItemList3 is null) { _scratchItemList3 = list; }
    }

    internal DateTimeOffset CurrentDateTime => _currentDateTime ??= DateTimeOffset.UtcNow;

    internal void ChargeSteps(long steps = 1)
    {
        if (steps <= 0)
            return;

        _localSteps += steps;
        if (_localSteps > Options.MaxEvaluationSteps)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH_LIMIT_STEPS",
                string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 evaluation exceeded maximum step limit of {Options.MaxEvaluationSteps}."));
        }

        if ((_localSteps & 0xFF) == 0 || steps >= 256)
            CancellationToken.ThrowIfCancellationRequested();

        _sharedBudget?.Charge(steps, CancellationToken);
    }

    internal void EnterDepth()
    {
        if (_evalDepth >= Options.MaxEvaluationDepth)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH2_LIMIT_DEPTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 evaluation depth exceeded MaxEvaluationDepth ({Options.MaxEvaluationDepth})."));
        }
        _evalDepth++;
    }

    internal void ExitDepth() => _evalDepth--;

    internal void CheckSequenceLength(long count)
    {
        if (count > Options.MaxSequenceLength)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH2_LIMIT_SEQUENCE_LENGTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 sequence length ({count}) exceeded MaxSequenceLength ({Options.MaxSequenceLength})."));
        }
    }

    internal void CheckAndChargeString(long length)
    {
        if (length > Options.MaxStringLength)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH2_LIMIT_STRING_LENGTH",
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
                "CXML_XPATH2_LIMIT_STRING_LENGTH",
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
                "CXML_XPATH2_LIMIT_STRING_LENGTH",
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
                "CXML_XPATH2_EXTERNAL_DOCUMENT_DENIED",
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
