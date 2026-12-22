// Compatibility collection/navigation adapted from .NET runtime v10.0.8 XmlReaderAsync.cs (MIT).
// See src/CoreXml/DOTNET-LICENSE.txt.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace CoreXml;

internal sealed partial class DepthLimitedXmlReader
{
    // This is an explicit private lease, not an ambient permission for public reentry.
    // It spans physical awaits, conversion/caller callbacks and the finishing read.
    private readonly struct AsyncCompoundLease : IDisposable
    {
        private readonly DepthLimitedXmlReader _owner;

        internal AsyncCompoundLease(DepthLimitedXmlReader owner)
        {
            owner.CheckReaderOperation();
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

    public override Task<object> ReadContentAsObjectAsync() => ReadContentAsObjectAsync(CancellationToken.None);

    public override Task<object> ReadContentAsObjectAsync(CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<object>(cancellationToken);
        return !_normalizeParserFailures ? base.ReadContentAsObjectAsync(cancellationToken)
            : ReadCompoundObjectAsync(element: false, cancellationToken);
    }

    public override Task<string> ReadContentAsStringAsync() => ReadContentAsStringAsync(CancellationToken.None);

    public override Task<string> ReadContentAsStringAsync(CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<string>(cancellationToken);
        if (!_normalizeParserFailures) return base.ReadContentAsStringAsync(cancellationToken);
        // Preserve this overload's synchronous invalid-node rejection where practical.
        CheckReaderOperation();
        CheckCompoundContentNode(nameof(ReadContentAsString));
        return ReadCompoundStringAsync(element: false, cancellationToken);
    }

    public override Task<object> ReadContentAsAsync(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver) =>
        ReadContentAsAsync(returnType, namespaceResolver, CancellationToken.None);

    public override Task<object> ReadContentAsAsync(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver, CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<object>(cancellationToken);
        return !_normalizeParserFailures
            ? base.ReadContentAsAsync(returnType, namespaceResolver, cancellationToken)
            : ReadCompoundTypedAsync(returnType, namespaceResolver, element: false, cancellationToken);
    }

    public override Task<object> ReadElementContentAsObjectAsync() => ReadElementContentAsObjectAsync(CancellationToken.None);

    public override Task<object> ReadElementContentAsObjectAsync(CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<object>(cancellationToken);
        return !_normalizeParserFailures ? base.ReadElementContentAsObjectAsync(cancellationToken)
            : ReadCompoundObjectAsync(element: true, cancellationToken);
    }

    public override Task<string> ReadElementContentAsStringAsync() => ReadElementContentAsStringAsync(CancellationToken.None);

    public override Task<string> ReadElementContentAsStringAsync(CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<string>(cancellationToken);
        return !_normalizeParserFailures ? base.ReadElementContentAsStringAsync(cancellationToken)
            : ReadCompoundStringAsync(element: true, cancellationToken);
    }

    public override Task<object> ReadElementContentAsAsync(Type returnType, ICoreXmlNamespaceResolver namespaceResolver) =>
        ReadElementContentAsAsync(returnType, namespaceResolver, CancellationToken.None);

    public override Task<object> ReadElementContentAsAsync(Type returnType, ICoreXmlNamespaceResolver namespaceResolver, CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<object>(cancellationToken);
        return !_normalizeParserFailures
            ? base.ReadElementContentAsAsync(returnType, namespaceResolver, cancellationToken)
            : ReadCompoundTypedAsync(returnType, namespaceResolver, element: true, cancellationToken);
    }

    private async Task<object> ReadCompoundObjectAsync(bool element, CancellationToken cancellationToken) =>
        await ReadCompoundStringAsync(element, cancellationToken, nameof(ReadContentAsObject), nameof(ReadElementContentAsObject)).ConfigureAwait(ConfigureAwaitOptions.None);

    private async Task<string> ReadCompoundStringAsync(bool element, CancellationToken cancellationToken,
        string contentMethod = nameof(ReadContentAsString), string elementMethod = nameof(ReadElementContentAsString))
    {
        using var lease = new AsyncCompoundLease(this);
        if (element && !await StartCompoundElementAsync(elementMethod, cancellationToken).ConfigureAwait(false)) return string.Empty;
        string content = await CollectCompoundContentAsync(contentMethod, cancellationToken).ConfigureAwait(false);
        if (element) await FinishCompoundElementAsync(cancellationToken).ConfigureAwait(false);
        return content;
    }

    private async Task<object> ReadCompoundTypedAsync(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver, bool element, CancellationToken cancellationToken)
    {
        using var lease = new AsyncCompoundLease(this);
        if (element && !await StartCompoundElementAsync(nameof(ReadElementContentAs), cancellationToken).ConfigureAwait(false))
            // Empty elements advance first and retain raw conversion exceptions.
            return ParseCompoundContent(string.Empty, returnType, namespaceResolver, emptyElement: true);

        string content = await CollectCompoundContentAsync(nameof(ReadContentAs), cancellationToken).ConfigureAwait(false);
        object value;
        try { value = ParseCompoundContent(content, returnType, namespaceResolver); }
        catch (Exception error) when (error is FormatException or InvalidCastException)
        {
            ThrowIfFailed();
            string? typeLabel;
            try { typeLabel = returnType.ToString(); }
            catch { ThrowIfFailed(); throw; }
            ThrowIfFailed();
            ThrowHelper.ThrowXmlProcessingException($"Content cannot be converted to the type {typeLabel}.",
                error, LineNumber, LinePosition);
            return null!;
        }
        if (element) await FinishCompoundElementAsync(cancellationToken).ConfigureAwait(false);
        return value;
    }

    private object ParseCompoundContent(string content, Type returnType, ICoreXmlNamespaceResolver? namespaceResolver, bool emptyElement = false)
    {
        ThrowIfFailed();
        _compoundQNameObservation = returnType == typeof(XmlExpandedName) || returnType == typeof(XmlExpandedName[]);
        try
        {
            object value = ConvertGenericContent(content, returnType, namespaceResolver, emptyElement);
            ThrowIfFailed();
            return value;
        }
        catch (Exception error)
        {
            // The candidate preserves its first resolver-fence cause even if caller
            // code swallows or replaces it. Normalize it at the same facade boundary.
            ThrowIfFailed();
            if (inner.ReadState == CoreXmlReadState.Error)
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
        if (inner.NodeType is not (CoreXmlNodeType.Attribute or CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or
            CoreXmlNodeType.EntityReference or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.Comment or
            CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.EndElement or CoreXmlNodeType.EndEntity))
            ThrowCompoundNodeError(methodName, elementContent: false);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowCompoundNodeError(string methodName, bool elementContent)
    {
        string message = $"The {methodName} method is not supported on node type {inner.NodeType}.";
        if (!elementContent) message += " If you want to read typed content of an element, use the ReadElementContentAs method.";
        throw new InvalidOperationException(message + string.Create(CultureInfo.InvariantCulture, $" Line {LineNumber}, position {LinePosition}."));
    }

    private async ValueTask<string> CollectCompoundContentAsync(string methodName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CheckCompoundContentNode(methodName);
        if (inner.NodeType == CoreXmlNodeType.Attribute) return ReadGuardedValueCore();
        string? first = null;
        StringBuilder? combined = null;
        while (true)
        {
            CoreXmlNodeType kind = inner.NodeType;
            if (kind is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                string part = ReadGuardedValueCore();
                if (first is null) first = part;
                else (combined ??= new StringBuilder(first)).Append(part);
            }
            else if (kind == CoreXmlNodeType.EntityReference && inner.CanResolveEntity)
                inner.ResolveEntity();
            else if (kind is not (CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.EndEntity))
                break;

            // Only attribute-value navigation is synchronous; it performs no physical read.
            if (inner.AttributeCount != 0)
            {
                CheckCandidateNavigation();
                if (!inner.ReadAttributeValue()) break;
            }
            else if (!await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false)) break;
        }
        return combined?.ToString() ?? first ?? string.Empty;
    }

    private async ValueTask<bool> StartCompoundElementAsync(string methodName, CancellationToken cancellationToken)
    {
        if (inner.NodeType != CoreXmlNodeType.Element) ThrowCompoundNodeError(methodName, elementContent: true);
        bool empty = inner.IsEmptyElement;
        await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false);
        if (empty) return false;
        if (inner.NodeType == CoreXmlNodeType.EndElement)
        {
            await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }
        if (inner.NodeType == CoreXmlNodeType.Element)
            ThrowHelper.ThrowXmlProcessingException("ReadElementContentAs() methods cannot be called on an element that has child elements.",
                null, LineNumber, LinePosition, inner.BaseURI);
        return true;
    }

    private async ValueTask FinishCompoundElementAsync(CancellationToken cancellationToken)
    {
        ThrowIfFailed();
        if (inner.NodeType != CoreXmlNodeType.EndElement)
            ThrowHelper.ThrowXmlProcessingException($"'{inner.NodeType}' is an invalid XmlNodeType.");
        await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> ReadCompoundNodeAsync(CancellationToken cancellationToken)
    {
        ThrowIfFailed();
        CheckCandidateNavigation();
        bool result = await ReadCoreAsync(true, cancellationToken, compoundOperation: true).ConfigureAwait(false);
        ThrowIfFailed();
        return result;
    }

    public override Task<CoreXmlNodeType> MoveToContentAsync() => MoveToContentAsync(CancellationToken.None);

    public override async Task<CoreXmlNodeType> MoveToContentAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_normalizeParserFailures) return await base.MoveToContentAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        // A content-node observation is passive, as on the synchronous route.
        if (NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.EndElement or CoreXmlNodeType.CDATA or
            CoreXmlNodeType.Text or CoreXmlNodeType.EntityReference or CoreXmlNodeType.EndEntity)
            return NodeType;
        using var lease = new AsyncCompoundLease(this);
        do
        {
            switch (inner.NodeType)
            {
                case CoreXmlNodeType.Attribute:
                    CheckCandidateNavigation();
                    inner.MoveToElement();
                    return inner.NodeType;
                case CoreXmlNodeType.Element:
                case CoreXmlNodeType.EndElement:
                case CoreXmlNodeType.CDATA:
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.EntityReference:
                case CoreXmlNodeType.EndEntity:
                    return inner.NodeType;
            }
        } while (await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false));
        return inner.NodeType;
    }

    public override Task SkipAsync() => SkipAsync(CancellationToken.None);

    public override Task SkipAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);
        if (!_normalizeParserFailures) return base.SkipAsync(cancellationToken);
        return ReadState != CoreXmlReadState.Interactive ? Task.CompletedTask : SkipCompoundSubtreeAsync(cancellationToken);
    }

    private async Task SkipCompoundSubtreeAsync(CancellationToken cancellationToken)
    {
        using var lease = new AsyncCompoundLease(this);
        CheckCandidateNavigation();
        inner.MoveToElement();
        if (inner.NodeType == CoreXmlNodeType.Element && !inner.IsEmptyElement)
        {
            int depth = inner.Depth;
            while (await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false) && depth < inner.Depth) { }
            if (inner.NodeType == CoreXmlNodeType.EndElement)
                await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false);
        }
        else await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false);
    }
}
