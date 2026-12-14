// Awaited cursor behavior adapted from .NET runtime v10.0.8 XmlSubtreeReaderAsync.cs,
// commit b82454cad0aaaae3db2cf18fbf2cccc36e201ccc.
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See DOTNET-LICENSE.txt in this directory.

namespace System.Text.Xml;

internal sealed partial class CoreXmlSubtreeReader
{
    public override Task<string> GetValueAsync() => _useCurNode
        ? Task.FromResult(_curNode.Value) : _reader.GetValueAsync();

    public override async Task<bool> ReadAsync()
    {
        if (_state == State.Initial)
        {
            _useCurNode = false;
            _state = State.Interactive;
            ProcessNamespaces();
            return true;
        }
        if (!PrepareRead()) return false;
        if (await _reader.ReadAsync().ConfigureAwait(ConfigureAwaitOptions.None))
        {
            ProcessNamespaces();
            return true;
        }
        SetEmptyNode();
        return false;
    }

    public override async Task SkipAsync()
    {
        if (_state == State.Initial) { await ReadAsync().ConfigureAwait(ConfigureAwaitOptions.None); return; }
        if (!Active) return;
        ClearPendingNamespaces();
        _curNsAttr = -1;
        _useCurNode = false;
        _reader.MoveToElement();
        if (_reader.Depth == _initialDepth)
        {
            if (_reader.NodeType == CoreXmlNodeType.Element && !_reader.IsEmptyElement &&
                await _reader.ReadAsync().ConfigureAwait(ConfigureAwaitOptions.None))
                while (_reader.Depth > _initialDepth && _reader.ReadState == CoreXmlReadState.Interactive)
                    await _reader.SkipAsync().ConfigureAwait(ConfigureAwaitOptions.None);
            SetEndOfFile();
            return;
        }
        if (_reader.NodeType == CoreXmlNodeType.Element && !_reader.IsEmptyElement) _namespaces.PopScope();
        await _reader.SkipAsync().ConfigureAwait(ConfigureAwaitOptions.None);
        ProcessNamespaces();
    }

    public override Task<object> ReadContentAsObjectAsync() => ReadContentAsync(static reader => reader.ReadContentAsObjectAsync());
    public override Task<string> ReadContentAsStringAsync() => ReadContentAsync(static reader => reader.ReadContentAsStringAsync());
    public override Task<object> ReadContentAsAsync(Type returnType, ICoreXmlNamespaceResolver? namespaceResolver) =>
        ReadContentAsync(reader => reader.ReadContentAsAsync(returnType, namespaceResolver));

    private async Task<T> ReadContentAsync<T>(Func<CoreXmlReader, Task<T>> read)
    {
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
