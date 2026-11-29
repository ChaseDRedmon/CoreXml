// Compatibility collection/navigation adapted from .NET runtime v10.0.8 XmlReaderAsync.cs (MIT).
// See experiments/System.Text.Xml.Reader/DOTNET-LICENSE.txt.
using System.Xml;

namespace System.Text.Xml;

internal sealed partial class DepthLimitedXmlReader
{
    // This is an explicit private lease, not an ambient permission for public reentry.
    // It spans physical awaits, conversion/caller callbacks and the finishing read.
    private readonly struct AsyncCompoundLease : IDisposable
    {
        private readonly DepthLimitedXmlReader _owner;

        internal AsyncCompoundLease(DepthLimitedXmlReader owner)
        {
            owner.CheckStringCollectorOperation();
            _owner = owner;
            owner._factoryOperationPending = true;
        }

        public void Dispose() => _owner._factoryOperationPending = false;
    }

    // Enabled only around synchronous owned QName conversion; never across an await.
    // Only passive public observations consult it. Consuming entry points still fence.
    private bool _compoundQNameObservation;

    private void CheckFactoryObservationPending()
    {
        if (!_compoundQNameObservation) CheckFactoryOperationPending();
    }

    public override Task<object> ReadContentAsObjectAsync()
    {
        CheckEventValueOperation();
        return !_normalizeParserFailures ? base.ReadContentAsObjectAsync()
            : ReadCompoundObjectAsync(element: false);
    }

    public override Task<string> ReadContentAsStringAsync()
    {
        CheckEventValueOperation();
        if (!_normalizeParserFailures) return base.ReadContentAsStringAsync();
        // Preserve this overload's synchronous invalid-node rejection where practical.
        CheckStringCollectorOperation();
        CheckCompoundContentNode(nameof(ReadContentAsString));
        return ReadCompoundStringAsync(element: false);
    }

    public override Task<object> ReadContentAsAsync(Type returnType, IXmlNamespaceResolver? namespaceResolver)
    {
        CheckEventValueOperation();
        return !_normalizeParserFailures || IsFrameworkContentTarget(returnType)
            ? base.ReadContentAsAsync(returnType, namespaceResolver)
            : ReadCompoundTypedAsync(returnType, namespaceResolver, element: false);
    }

    public override Task<object> ReadElementContentAsObjectAsync()
    {
        CheckEventValueOperation();
        return !_normalizeParserFailures ? base.ReadElementContentAsObjectAsync()
            : ReadCompoundObjectAsync(element: true);
    }

    public override Task<string> ReadElementContentAsStringAsync()
    {
        CheckEventValueOperation();
        return !_normalizeParserFailures ? base.ReadElementContentAsStringAsync()
            : ReadCompoundStringAsync(element: true);
    }

    public override Task<object> ReadElementContentAsAsync(Type returnType, IXmlNamespaceResolver namespaceResolver)
    {
        CheckEventValueOperation();
        return !_normalizeParserFailures || IsFrameworkContentTarget(returnType)
            ? base.ReadElementContentAsAsync(returnType, namespaceResolver)
            : ReadCompoundTypedAsync(returnType, namespaceResolver, element: true);
    }

    private async Task<object> ReadCompoundObjectAsync(bool element) =>
        await ReadCompoundStringAsync(element, nameof(ReadContentAsObject), nameof(ReadElementContentAsObject)).ConfigureAwait(false);

    private async Task<string> ReadCompoundStringAsync(bool element,
        string contentMethod = nameof(ReadContentAsString), string elementMethod = nameof(ReadElementContentAsString))
    {
        using var lease = new AsyncCompoundLease(this);
        if (element && !await StartCompoundElementAsync(elementMethod).ConfigureAwait(false)) return string.Empty;
        string content = await CollectCompoundContentAsync(contentMethod).ConfigureAwait(false);
        if (element) await FinishCompoundElementAsync().ConfigureAwait(false);
        return content;
    }

    private async Task<object> ReadCompoundTypedAsync(Type returnType, IXmlNamespaceResolver? namespaceResolver, bool element)
    {
        using var lease = new AsyncCompoundLease(this);
        if (element && !await StartCompoundElementAsync(nameof(ReadElementContentAs)).ConfigureAwait(false))
            // Empty elements advance first and retain raw conversion exceptions.
            return ParseCompoundContent(string.Empty, returnType, namespaceResolver, emptyElement: true);

        string content = await CollectCompoundContentAsync(nameof(ReadContentAs)).ConfigureAwait(false);
        object value;
        try { value = ParseCompoundContent(content, returnType, namespaceResolver); }
        catch (Exception error) when (error is FormatException or InvalidCastException)
        {
            ThrowIfFailed();
            string? typeLabel;
            try { typeLabel = returnType.ToString(); }
            catch { ThrowIfFailed(); throw; }
            ThrowIfFailed();
            throw new XmlProcessingException($"Content cannot be converted to the type {typeLabel}.",
                error, LineNumber, LinePosition);
        }
        if (element) await FinishCompoundElementAsync().ConfigureAwait(false);
        return value;
    }

    private object ParseCompoundContent(string content, Type returnType, IXmlNamespaceResolver? namespaceResolver, bool emptyElement = false)
    {
        ThrowIfFailed();
        _compoundQNameObservation = returnType == typeof(XmlQualifiedName) || returnType == typeof(XmlQualifiedName[]);
        try
        {
            object value = ParseDirectContent(content, returnType, namespaceResolver, emptyElement);
            ThrowIfFailed();
            return value;
        }
        catch (Exception error)
        {
            // The candidate preserves its first resolver-fence cause even if caller
            // code swallows or replaces it. Normalize it at the same facade boundary.
            ThrowIfFailed();
            if (inner.ReadState == ReadState.Error)
            {
                _failure ??= CaptureFailure(error);
                _failure.Throw();
            }
            throw;
        }
        finally { _compoundQNameObservation = false; }
    }

    private void CheckCompoundContentNode(string methodName)
    {
        if (inner.NodeType is not (XmlNodeType.Attribute or XmlNodeType.Text or XmlNodeType.CDATA or
            XmlNodeType.EntityReference or XmlNodeType.ProcessingInstruction or XmlNodeType.Comment or
            XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace or XmlNodeType.EndElement or XmlNodeType.EndEntity))
            throw CompoundNodeError(methodName, elementContent: false);
    }

    private InvalidOperationException CompoundNodeError(string methodName, bool elementContent)
    {
        string message = $"The {methodName} method is not supported on node type {inner.NodeType}.";
        if (!elementContent) message += " If you want to read typed content of an element, use the ReadElementContentAs method.";
        return new InvalidOperationException(message + FormattableString.Invariant($" Line {LineNumber}, position {LinePosition}."));
    }

    private async ValueTask<string> CollectCompoundContentAsync(string methodName)
    {
        CheckCompoundContentNode(methodName);
        if (inner.NodeType == XmlNodeType.Attribute) return ReadGuardedValueCore();
        string? first = null;
        StringBuilder? combined = null;
        while (true)
        {
            XmlNodeType kind = inner.NodeType;
            if (kind is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
            {
                string part = ReadGuardedValueCore();
                if (first is null) first = part;
                else (combined ??= new StringBuilder(first)).Append(part);
            }
            else if (kind == XmlNodeType.EntityReference && inner.CanResolveEntity)
                inner.ResolveEntity();
            else if (kind is not (XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.EndEntity))
                break;

            // Only attribute-value navigation is synchronous; it performs no physical read.
            if (inner.AttributeCount != 0)
            {
                CheckCandidateNavigation();
                if (!inner.ReadAttributeValue()) break;
            }
            else if (!await ReadCompoundNodeAsync().ConfigureAwait(false)) break;
        }
        return combined?.ToString() ?? first ?? string.Empty;
    }

    private async ValueTask<bool> StartCompoundElementAsync(string methodName)
    {
        if (inner.NodeType != XmlNodeType.Element) throw CompoundNodeError(methodName, elementContent: true);
        bool empty = inner.IsEmptyElement;
        await ReadCompoundNodeAsync().ConfigureAwait(false);
        if (empty) return false;
        if (inner.NodeType == XmlNodeType.EndElement)
        {
            await ReadCompoundNodeAsync().ConfigureAwait(false);
            return false;
        }
        if (inner.NodeType == XmlNodeType.Element)
            throw new XmlProcessingException("ReadElementContentAs() methods cannot be called on an element that has child elements.",
                null, LineNumber, LinePosition, inner.BaseURI);
        return true;
    }

    private async ValueTask FinishCompoundElementAsync()
    {
        ThrowIfFailed();
        if (inner.NodeType != XmlNodeType.EndElement)
            throw new XmlProcessingException($"'{inner.NodeType}' is an invalid XmlNodeType.");
        await ReadCompoundNodeAsync().ConfigureAwait(false);
    }

    private async ValueTask<bool> ReadCompoundNodeAsync()
    {
        ThrowIfFailed();
        CheckCandidateNavigation();
        bool result = await ReadCoreAsync(true, default, compoundOperation: true).ConfigureAwait(false);
        ThrowIfFailed();
        return result;
    }

    public override async Task<XmlNodeType> MoveToContentAsync()
    {
        if (!_normalizeParserFailures) return await base.MoveToContentAsync().ConfigureAwait(false);
        // A content-node observation is passive, as on the synchronous route.
        if (NodeType is XmlNodeType.Element or XmlNodeType.EndElement or XmlNodeType.CDATA or
            XmlNodeType.Text or XmlNodeType.EntityReference or XmlNodeType.EndEntity)
            return NodeType;
        using var lease = new AsyncCompoundLease(this);
        do
        {
            switch (inner.NodeType)
            {
                case XmlNodeType.Attribute:
                    CheckCandidateNavigation();
                    inner.MoveToElement();
                    return inner.NodeType;
                case XmlNodeType.Element:
                case XmlNodeType.EndElement:
                case XmlNodeType.CDATA:
                case XmlNodeType.Text:
                case XmlNodeType.EntityReference:
                case XmlNodeType.EndEntity:
                    return inner.NodeType;
            }
        } while (await ReadCompoundNodeAsync().ConfigureAwait(false));
        return inner.NodeType;
    }

    public override Task SkipAsync()
    {
        if (!_normalizeParserFailures) return base.SkipAsync();
        return ReadState != ReadState.Interactive ? Task.CompletedTask : SkipCompoundSubtreeAsync();
    }

    private async Task SkipCompoundSubtreeAsync()
    {
        using var lease = new AsyncCompoundLease(this);
        CheckCandidateNavigation();
        inner.MoveToElement();
        if (inner.NodeType == XmlNodeType.Element && !inner.IsEmptyElement)
        {
            int depth = inner.Depth;
            while (await ReadCompoundNodeAsync().ConfigureAwait(false) && depth < inner.Depth) { }
            if (inner.NodeType == XmlNodeType.EndElement)
                await ReadCompoundNodeAsync().ConfigureAwait(false);
        }
        else await ReadCompoundNodeAsync().ConfigureAwait(false);
    }
}
