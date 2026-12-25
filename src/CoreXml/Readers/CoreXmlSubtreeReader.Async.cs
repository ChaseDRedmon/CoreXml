// Awaited cursor behavior adapted from .NET runtime v10.0.8 XmlSubtreeReaderAsync.cs,
// commit b82454cad0aaaae3db2cf18fbf2cccc36e201ccc.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See DOTNET-LICENSE.txt in this directory.

namespace CoreXml;

internal sealed partial class CoreXmlSubtreeReader
{
    public override Task<string> GetValueAsync() => _useCurNode
        ? Task.FromResult(_curNode.Value) : _reader.GetValueAsync();

    public override Task<bool> ReadAsync() => ReadAsync(CancellationToken.None).AsTask();

    public override async ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_state == State.Initial)
        {
            _useCurNode = false;
            _state = State.Interactive;
            ProcessNamespaces();
            return true;
        }
        if (!PrepareRead()) return false;
        if (await _reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ProcessNamespaces();
            return true;
        }
        SetEmptyNode();
        return false;
    }

    public override Task SkipAsync() => SkipAsync(CancellationToken.None);

    public override async Task SkipAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_state == State.Initial) { await ReadAsync(cancellationToken).ConfigureAwait(false); return; }
        if (!Active) return;
        ClearPendingNamespaces();
        _curNsAttr = -1;
        _useCurNode = false;
        _reader.MoveToElement();
        if (_reader.Depth == _initialDepth)
        {
            if (_reader.NodeType == CoreXmlNodeType.Element && !_reader.IsEmptyElement)
            {
                if (_maxDepth >= 0)
                {
                    while (await _reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        CheckElementDepth();
                        if (_reader.Depth <= _initialDepth)
                            break;
                    }
                }
                else if (await _reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (_reader.Depth > _initialDepth && _reader.ReadState == CoreXmlReadState.Interactive)
#pragma warning disable CA2016, MA0040 // Preserve virtual dispatch to parameterless override when token cannot be canceled.
                        await (cancellationToken.CanBeCanceled ? _reader.SkipAsync(cancellationToken) : _reader.SkipAsync()).ConfigureAwait(ConfigureAwaitOptions.None);
#pragma warning restore CA2016, MA0040
                }
            }
            SetEndOfFile();
            return;
        }
        if (_reader.NodeType == CoreXmlNodeType.Element && !_reader.IsEmptyElement)
        {
            _namespaces.PopScope();
            if (_maxDepth >= 0)
            {
                int skipDepth = _reader.Depth;
                while (await _reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    CheckElementDepth();
                    if (_reader.Depth <= skipDepth && _reader.NodeType == CoreXmlNodeType.EndElement)
                    {
                        if (!await _reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            SetEmptyNode();
                            return;
                        }
                        ProcessNamespaces();
                        return;
                    }
                    if (_reader.Depth < skipDepth)
                    {
                        ProcessNamespaces();
                        return;
                    }
                }
                SetEmptyNode();
                return;
            }
        }
#pragma warning disable CA2016, MA0040 // Preserve virtual dispatch to parameterless override when token cannot be canceled.
        await (cancellationToken.CanBeCanceled ? _reader.SkipAsync(cancellationToken) : _reader.SkipAsync()).ConfigureAwait(ConfigureAwaitOptions.None);
#pragma warning restore CA2016, MA0040
        if (_reader.ReadState != CoreXmlReadState.Interactive)
            SetEmptyNode();
        else
            ProcessNamespaces();
    }

    public override Task<object> ReadContentAsObjectAsync() => ReadContentAsObjectAsync(CancellationToken.None);
    public override Task<object> ReadContentAsObjectAsync(CancellationToken cancellationToken) =>
#pragma warning disable CA2016, MA0040 // Preserve virtual dispatch to parameterless override when token cannot be canceled.
        ReadContentAsync(reader => cancellationToken.CanBeCanceled ? reader.ReadContentAsObjectAsync(cancellationToken) : reader.ReadContentAsObjectAsync(), cancellationToken);
#pragma warning restore CA2016, MA0040
    public override Task<string> ReadContentAsStringAsync() => ReadContentAsStringAsync(CancellationToken.None);
    public override Task<string> ReadContentAsStringAsync(CancellationToken cancellationToken) =>
#pragma warning disable MA0040 // Preserve virtual dispatch to parameterless override when token cannot be canceled.
        ReadContentAsync(reader => cancellationToken.CanBeCanceled ? reader.ReadContentAsStringAsync(cancellationToken) : reader.ReadContentAsStringAsync(), cancellationToken);
#pragma warning restore MA0040
    public override Task<object> ReadContentAsAsync(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver) =>
        ReadContentAsAsync(returnType, namespaceResolver, CancellationToken.None);
    public override Task<object> ReadContentAsAsync(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver, CancellationToken cancellationToken) =>
#pragma warning disable CA2016, MA0040 // Preserve virtual dispatch to parameterless override when token cannot be canceled.
        ReadContentAsync(reader => cancellationToken.CanBeCanceled ? reader.ReadContentAsAsync(returnType, namespaceResolver, cancellationToken) : reader.ReadContentAsAsync(returnType, namespaceResolver), cancellationToken);
#pragma warning restore CA2016, MA0040

    private async Task<T> ReadContentAsync<T>(Func<CoreXmlReader, Task<T>> read, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            InitReadContent();
            T result = await read(_reader).ConfigureAwait(ConfigureAwaitOptions.None);
            FinishReadContent();
            return result;
        }
        catch { _state = State.Error; throw; }
    }

    public override Task<int> ReadValueChunkAsync(char[] buffer, int index, int count)
    {
        if (!Active) return Task.FromResult(0);
        return _useCurNode && _curNsAttr != -1 && _reader.CanReadValueChunk
            ? Task.FromResult(ReadNamespaceChunk(buffer, index, count))
            : _reader.ReadValueChunkAsync(buffer, index, count);
    }
}
