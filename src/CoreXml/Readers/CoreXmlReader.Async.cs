// Collection/navigation ordering adapted from .NET runtime v10.0.8 XmlReaderAsync.cs (MIT).
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See src/CoreXml/DOTNET-LICENSE.txt.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace CoreXml;

public abstract partial class CoreXmlReader
{
    // Value is already materialized; this default never performs synchronous I/O.
    public virtual Task<string> GetValueAsync() => Task.FromResult(Value);

    public virtual Task<object> ReadContentAsObjectAsync() => ReadContentAsObjectAsync(CancellationToken.None);

    public virtual Task<object> ReadContentAsObjectAsync(CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<object>(cancellationToken);
        return ReadCompoundObjectAsync(element: false, cancellationToken);
    }

    public virtual Task<string> ReadContentAsStringAsync() => ReadContentAsStringAsync(CancellationToken.None);

    public virtual Task<string> ReadContentAsStringAsync(CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<string>(cancellationToken);
        // Preserve this overload's synchronous invalid-node rejection where practical.
        CheckContentOperation();
        CheckCompoundContentNode(nameof(ReadContentAsString));
        return ReadCompoundStringAsync(element: false, cancellationToken);
    }

    public virtual Task<object> ReadContentAsAsync(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver) =>
        ReadContentAsAsync(returnType, namespaceResolver, CancellationToken.None);

    public virtual Task<object> ReadContentAsAsync(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver, CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<object>(cancellationToken);
        return ReadCompoundTypedAsync(returnType, namespaceResolver, element: false, cancellationToken);
    }

    public virtual Task<object> ReadElementContentAsObjectAsync() => ReadElementContentAsObjectAsync(CancellationToken.None);

    public virtual Task<object> ReadElementContentAsObjectAsync(CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<object>(cancellationToken);
        return ReadCompoundObjectAsync(element: true, cancellationToken);
    }

    public virtual Task<string> ReadElementContentAsStringAsync() => ReadElementContentAsStringAsync(CancellationToken.None);

    public virtual Task<string> ReadElementContentAsStringAsync(CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<string>(cancellationToken);
        return ReadCompoundStringAsync(element: true, cancellationToken);
    }

    public virtual Task<object> ReadElementContentAsAsync(Type returnType, ICoreXmlNamespaceResolver namespaceResolver) =>
        ReadElementContentAsAsync(returnType, namespaceResolver, CancellationToken.None);

    public virtual Task<object> ReadElementContentAsAsync(Type returnType, ICoreXmlNamespaceResolver namespaceResolver, CancellationToken cancellationToken)
    {
        CheckCompositeOperation();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<object>(cancellationToken);
        return ReadCompoundTypedAsync(returnType, namespaceResolver, element: true, cancellationToken);
    }

    private async Task<object> ReadCompoundObjectAsync(bool element, CancellationToken cancellationToken)
    {
        if (!element)
            return await ReadCompoundStringAsync(false, cancellationToken, nameof(ReadContentAsObject)).ConfigureAwait(ConfigureAwaitOptions.None);

        CheckContentOperation();
        if (!await StartCompoundElementAsync(nameof(ReadElementContentAsObject), cancellationToken).ConfigureAwait(false)) return string.Empty;
#pragma warning disable CA2016, MA0040 // Preserve virtual dispatch to parameterless override when token cannot be canceled.
        object content = await (cancellationToken.CanBeCanceled ? ReadContentAsObjectAsync(cancellationToken) : ReadContentAsObjectAsync()).ConfigureAwait(ConfigureAwaitOptions.None);
#pragma warning restore CA2016, MA0040
        await FinishCompoundElementAsync(cancellationToken).ConfigureAwait(false);
        return content;
    }

    private async Task<string> ReadCompoundStringAsync(bool element, CancellationToken cancellationToken,
        string contentMethod = nameof(ReadContentAsString), string elementMethod = nameof(ReadElementContentAsString))
    {
        CheckContentOperation();
        if (element && !await StartCompoundElementAsync(elementMethod, cancellationToken).ConfigureAwait(false)) return string.Empty;
        string content = element
#pragma warning disable MA0040 // Preserve virtual dispatch to parameterless override when token cannot be canceled.
            ? await (cancellationToken.CanBeCanceled ? ReadContentAsStringAsync(cancellationToken) : ReadContentAsStringAsync()).ConfigureAwait(ConfigureAwaitOptions.None)
#pragma warning restore MA0040
            : await CollectCompoundContentAsync(contentMethod, cancellationToken).ConfigureAwait(false);
        if (element) await FinishCompoundElementAsync(cancellationToken).ConfigureAwait(false);
        return content;
    }

    private async Task<object> ReadCompoundTypedAsync(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver, bool element, CancellationToken cancellationToken)
    {
        CheckContentOperation();
        if (element)
        {
            if (!await StartCompoundElementAsync(nameof(ReadElementContentAs), cancellationToken).ConfigureAwait(false))
                // Empty elements advance first and retain raw conversion exceptions.
                return ParseCompoundContent(string.Empty, returnType, namespaceResolver, emptyElement: true);

#pragma warning disable CA2016, MA0040 // Preserve virtual dispatch to parameterless override when token cannot be canceled.
            object contentValue = await (cancellationToken.CanBeCanceled ? ReadContentAsAsync(returnType, namespaceResolver, cancellationToken) : ReadContentAsAsync(returnType, namespaceResolver)).ConfigureAwait(ConfigureAwaitOptions.None);
#pragma warning restore CA2016, MA0040
            await FinishCompoundElementAsync(cancellationToken).ConfigureAwait(false);
            return contentValue;
        }

        string content = await CollectCompoundContentAsync(nameof(ReadContentAs), cancellationToken).ConfigureAwait(false);
        object value;
        try { value = ParseCompoundContent(content, returnType, namespaceResolver); }
        catch (Exception error) when (error is FormatException or InvalidCastException)
        {
            ThrowIfReaderFailed();
            string? typeLabel;
            try { typeLabel = returnType.ToString(); }
            catch { ThrowIfReaderFailed(); throw; }
            ThrowIfReaderFailed();
            ThrowHelper.ThrowXmlProcessingException($"Content cannot be converted to the type {typeLabel}.",
                error, LineNumber, LinePosition);
            return null!;
        }
        return value;
    }

    private object ParseCompoundContent(string content, Type returnType, ICoreXmlNamespaceResolver? namespaceResolver, bool emptyElement = false)
    {
        ThrowIfReaderFailed();
        object value = ConvertGenericContent(content, returnType, namespaceResolver, emptyElement);
        ThrowIfReaderFailed();
        return value;
    }

    private void CheckCompoundContentNode(string methodName)
    {
        if (NodeType is not (CoreXmlNodeType.Attribute or CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or
            CoreXmlNodeType.EntityReference or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.Comment or
            CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.EndElement or CoreXmlNodeType.EndEntity))
            ThrowCompoundNodeError(methodName, elementContent: false);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ThrowCompoundNodeError(string methodName, bool elementContent)
    {
        string message = $"The {methodName} method is not supported on node type {NodeType}.";
        if (!elementContent) message += " If you want to read typed content of an element, use the ReadElementContentAs method.";
        throw new InvalidOperationException(message + string.Create(CultureInfo.InvariantCulture, $" Line {LineNumber}, position {LinePosition}."));
    }

    private async ValueTask<string> CollectCompoundContentAsync(string methodName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CheckCompoundContentNode(methodName);
        if (NodeType == CoreXmlNodeType.Attribute) return await GetValueAsync().ConfigureAwait(ConfigureAwaitOptions.None);
        string? first = null;
        StringBuilder? combined = null;
        while (true)
        {
            CoreXmlNodeType kind = NodeType;
            if (kind is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                string part = await GetValueAsync().ConfigureAwait(ConfigureAwaitOptions.None);
                if (first is null) first = part;
                else (combined ??= new StringBuilder(first)).Append(part);
            }
            else if (kind == CoreXmlNodeType.EntityReference && CanResolveEntity)
                ResolveEntity();
            else if (kind is not (CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.EndEntity))
                break;

            // Only attribute-value navigation is synchronous; it performs no physical read.
            if (AttributeCount != 0)
            {
                CheckReaderOperation();
                if (!ReadAttributeValue()) break;
            }
            else if (!await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false)) break;
        }
        return combined?.ToString() ?? first ?? string.Empty;
    }

    private async ValueTask<bool> StartCompoundElementAsync(string methodName, CancellationToken cancellationToken)
    {
        if (NodeType != CoreXmlNodeType.Element) ThrowCompoundNodeError(methodName, elementContent: true);
        bool empty = IsEmptyElement;
        await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false);
        if (empty) return false;
        if (NodeType == CoreXmlNodeType.EndElement)
        {
            await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }
        if (NodeType == CoreXmlNodeType.Element)
            ThrowHelper.ThrowXmlProcessingException("ReadElementContentAs() methods cannot be called on an element that has child elements.",
                null, LineNumber, LinePosition, BaseURI);
        return true;
    }

    private async ValueTask FinishCompoundElementAsync(CancellationToken cancellationToken)
    {
        ThrowIfReaderFailed();
        if (NodeType != CoreXmlNodeType.EndElement)
            ThrowHelper.ThrowXmlProcessingException($"'{NodeType}' is an invalid XmlNodeType.");
        await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> ReadCompoundNodeAsync(CancellationToken cancellationToken)
    {
        ThrowIfReaderFailed();
        CheckReaderOperation();
        bool result = await ReadAsync(cancellationToken).ConfigureAwait(false);
        ThrowIfReaderFailed();
        return result;
    }

    public virtual Task<CoreXmlNodeType> MoveToContentAsync() => MoveToContentAsync(CancellationToken.None);

    public virtual async Task<CoreXmlNodeType> MoveToContentAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A content-node observation is passive, as on the synchronous route.
        if (NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.EndElement or CoreXmlNodeType.CDATA or
            CoreXmlNodeType.Text or CoreXmlNodeType.EntityReference or CoreXmlNodeType.EndEntity)
            return NodeType;
        CheckContentOperation();
        do
        {
            switch (NodeType)
            {
                case CoreXmlNodeType.Attribute:
                    CheckReaderOperation();
                    MoveToElement();
                    return NodeType;
                case CoreXmlNodeType.Element:
                case CoreXmlNodeType.EndElement:
                case CoreXmlNodeType.CDATA:
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.EntityReference:
                case CoreXmlNodeType.EndEntity:
                    return NodeType;
            }
        } while (await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false));
        return NodeType;
    }

    public virtual Task SkipAsync() => SkipAsync(CancellationToken.None);

    public virtual Task SkipAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);
        return ReadState != CoreXmlReadState.Interactive ? Task.CompletedTask : SkipCompoundSubtreeAsync(cancellationToken);
    }

    private async Task SkipCompoundSubtreeAsync(CancellationToken cancellationToken)
    {
        CheckContentOperation();
        CheckReaderOperation();
        MoveToElement();
        if (NodeType == CoreXmlNodeType.Element && !IsEmptyElement)
        {
            int depth = Depth;
            while (await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false) && depth < Depth) { }
            if (NodeType == CoreXmlNodeType.EndElement)
                await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false);
        }
        else await ReadCompoundNodeAsync(cancellationToken).ConfigureAwait(false);
    }
}
