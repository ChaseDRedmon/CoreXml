// Compatibility defaults adapted from .NET runtime v10.0.8 XmlReader.cs (MIT).
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See src/System.Text.Xml/DOTNET-LICENSE.txt.

namespace System.Text.Xml;

/// <summary>A forward-only XML cursor with owned navigation and content helpers.</summary>
public abstract partial class CoreXmlReader : IDisposable, ICoreXmlNamespaceResolver
{
    public abstract CoreXmlNodeType NodeType { get; }
    public abstract string Name { get; }
    public abstract string LocalName { get; }
    public abstract string Prefix { get; }
    public abstract string NamespaceURI { get; }
    public abstract string Value { get; }
    public abstract string BaseURI { get; }
    public abstract int Depth { get; }
    public abstract int AttributeCount { get; }
    public abstract bool HasValue { get; }
    public abstract bool IsEmptyElement { get; }
    public abstract bool IsDefault { get; }
    public abstract char QuoteChar { get; }
    public abstract string XmlLang { get; }
    public abstract CoreXmlSpace XmlSpace { get; }
    public abstract bool EOF { get; }
    public abstract CoreXmlReadState ReadState { get; }
    public abstract CoreXmlNameTable NameTable { get; }
    public virtual CoreXmlReaderSettings? Settings => null;
    /// <summary>Optional immutable DTD metadata, available after a supported DOCTYPE has been read.
    /// The default implementation returns null. Reading the property does not advance the reader.</summary>
    public virtual XmlDtdMetadata? DtdMetadata => null;
    /// <summary>Optional active MTOM/XOP attachment resolver associated with this reader.</summary>
    public virtual Mtom.XmlXopResolver? XopResolver => null;
    public virtual bool HasAttributes => AttributeCount > 0;
    public virtual Type ValueType => typeof(string);
    public virtual int LineNumber => 0;
    public virtual int LinePosition => 0;
    public virtual bool HasLineInfo() => false;

    public virtual string? this[string name] => GetAttribute(name);
    public virtual string? this[string name, string? namespaceURI] => GetAttribute(name, namespaceURI);
    public virtual string this[int i] => GetAttribute(i);
    public abstract string? GetAttribute(string name);
    public abstract string? GetAttribute(string name, string? namespaceURI);
    public abstract string GetAttribute(int i);
    public abstract bool MoveToAttribute(string name);
    public abstract bool MoveToAttribute(string name, string? ns);
    public abstract void MoveToAttribute(int i);
    public abstract bool MoveToFirstAttribute();
    public abstract bool MoveToNextAttribute();
    public abstract bool MoveToElement();
    public abstract bool ReadAttributeValue();
    public abstract bool Read();
    public abstract Task<bool> ReadAsync();
    public virtual ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<bool>(cancellationToken);
#pragma warning disable MA0040 // Default virtual fallback delegates to abstract parameterless ReadAsync(); subclasses overriding both avoid recursion.
        return new ValueTask<bool>(ReadAsync());
#pragma warning restore MA0040
    }
    public abstract void Close();
    public abstract string? LookupNamespace(string prefix);
    internal virtual string? LookupNamespace(ReadOnlySpan<char> prefix) =>
        LookupNamespace(prefix.IsEmpty ? string.Empty : prefix.ToString());
    public abstract string? LookupPrefix(string namespaceName);
    public abstract IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope);

    public void Dispose() { Dispose(true); GC.SuppressFinalize(this); }
    protected virtual void Dispose(bool disposing) { if (disposing && ReadState != CoreXmlReadState.Closed) Close(); }

    // Raw cursors need no facade lease. Guarded cursors override these hooks and
    // retain their stronger compound lease across awaits and resolver callbacks.
    protected virtual void CheckReaderOperation() { }
    protected virtual void ThrowIfReaderFailed() { }
    protected virtual void CheckCompositeOperation()
    {
        CheckReaderOperation();
        ThrowIfReaderFailed();
        if (Settings?.EventObservation == true)
            ThrowHelper.ThrowNotSupportedException("Composite value operations are unsupported by the event reader; use Read and ReadAttributeValue.");
    }

    public virtual bool CanResolveEntity => false;
    public virtual bool CanReadValueChunk => false;
    public virtual bool CanReadBinaryContent => false;
    public virtual void ResolveEntity()
    {
        CheckReaderOperation();
        throw new InvalidOperationException("Entity resolution is unsupported by this reader.");
    }
    public virtual int ReadValueChunk(char[] buffer, int index, int count) => throw new NotSupportedException("Value chunks are unsupported by this reader.");
    public virtual Task<int> ReadValueChunkAsync(char[] buffer, int index, int count) => throw new NotSupportedException("Value chunks are unsupported by this reader.");
    public virtual int ReadContentAsBase64(byte[] buffer, int index, int count) => throw new NotSupportedException("Binary content is unsupported by this reader.");
    public virtual int ReadElementContentAsBase64(byte[] buffer, int index, int count) => throw new NotSupportedException("Binary content is unsupported by this reader.");
    public virtual int ReadContentAsBinHex(byte[] buffer, int index, int count) => throw new NotSupportedException("Binary content is unsupported by this reader.");
    public virtual int ReadElementContentAsBinHex(byte[] buffer, int index, int count) => throw new NotSupportedException("Binary content is unsupported by this reader.");
    public virtual Task<int> ReadContentAsBase64Async(byte[] buffer, int index, int count) => throw new NotSupportedException("Binary content is unsupported by this reader.");
    public virtual Task<int> ReadElementContentAsBase64Async(byte[] buffer, int index, int count) => throw new NotSupportedException("Binary content is unsupported by this reader.");
    public virtual Task<int> ReadContentAsBinHexAsync(byte[] buffer, int index, int count) => throw new NotSupportedException("Binary content is unsupported by this reader.");
    public virtual Task<int> ReadElementContentAsBinHexAsync(byte[] buffer, int index, int count) => throw new NotSupportedException("Binary content is unsupported by this reader.");

    // These linked implementations belong to the coherent reader ABI batch and
    // must be supplied before compilation; these calls are not support stubs.
    public virtual CoreXmlReader ReadSubtree()
    {
        CheckCompositeOperation();
        if (NodeType != CoreXmlNodeType.Element)
            ThrowHelper.ThrowInvalidOperationException("ReadSubtree() can be called only if the reader is on an element node.");
        return new CoreXmlSubtreeReader(this);
    }
    public virtual string ReadInnerXml() { CheckCompositeOperation(); return CoreXmlFragmentRenderer.Read(this, outer: false); }
    public virtual string ReadOuterXml() { CheckCompositeOperation(); return CoreXmlFragmentRenderer.Read(this, outer: true); }
    public virtual Task<string> ReadInnerXmlAsync() => ReadInnerXmlAsync(CancellationToken.None);
    public virtual Task<string> ReadInnerXmlAsync(CancellationToken cancellationToken) { CheckCompositeOperation(); return CoreXmlFragmentRenderer.ReadAsync(this, outer: false, cancellationToken); }
    public virtual Task<string> ReadOuterXmlAsync() => ReadOuterXmlAsync(CancellationToken.None);
    public virtual Task<string> ReadOuterXmlAsync(CancellationToken cancellationToken) { CheckCompositeOperation(); return CoreXmlFragmentRenderer.ReadAsync(this, outer: true, cancellationToken); }
}
