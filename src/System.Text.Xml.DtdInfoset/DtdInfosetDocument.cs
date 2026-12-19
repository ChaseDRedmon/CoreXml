using System.Buffers;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Dom;

namespace System.Text.Xml.DtdInfoset;

/// <summary>
/// Records a single DTD-defaulted or <c>#FIXED</c> attribute materialized onto an element.
/// </summary>
/// <param name="ElementPath">Positional element path (for example <c>/topic[1]/body[1]/p[2]</c>).</param>
/// <param name="ElementLocalName">Local name of the element receiving the defaulted attribute.</param>
/// <param name="ElementNamespaceUri">Resolved namespace URI of the element, or empty string if unprefixed and not in a default namespace.</param>
/// <param name="AttributeLocalName">Local name of the defaulted attribute.</param>
/// <param name="AttributeNamespaceUri">Resolved namespace URI of the defaulted attribute, or empty string if none.</param>
/// <param name="Value">Effective normalized attribute value.</param>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Public API contract explicitly names this record DtdDefaultedAttribute for XML DTD defaulted attributes, not System.Attribute.")]
public sealed record DtdDefaultedAttribute(
    string ElementPath,
    string ElementLocalName,
    string ElementNamespaceUri,
    string AttributeLocalName,
    string AttributeNamespaceUri,
    string Value);

/// <summary>
/// Owns a materialized DTD-free <see cref="XmlDocument"/> along with captured DTD metadata
/// (unparsed entities, notations, and defaulted attributes). Dispose when finished to release pooled buffers.
/// </summary>
public sealed class DtdInfosetDocument : IDisposable
{
    private XmlDocument? _document;
    private byte[]? _pooledBuffer;
    private int _utf8Length;
    private bool _disposed;

    internal DtdInfosetDocument(
        XmlDocument document,
        byte[]? pooledBuffer,
        int utf8Length,
        XmlDtdMetadata? dtdMetadata,
        IReadOnlyList<DtdDefaultedAttribute> defaultedAttributes)
    {
        _document = document;
        _pooledBuffer = pooledBuffer;
        _utf8Length = utf8Length;
        DtdMetadata = dtdMetadata;
        UnparsedEntities = dtdMetadata?.UnparsedEntities ?? ReadOnlyDictionary<string, XmlDtdUnparsedEntity>.Empty;
        Notations = dtdMetadata?.Notations ?? ReadOnlyDictionary<string, XmlDtdNotation>.Empty;
        DefaultedAttributes = defaultedAttributes;
    }

    /// <summary>Gets the materialized DTD-free <see cref="XmlDocument"/>.</summary>
    public XmlDocument Document
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _document!;
        }
    }

    /// <summary>Gets the captured core DTD metadata, or <see langword="null"/> if no <c>DOCTYPE</c> was declared.</summary>
    public XmlDtdMetadata? DtdMetadata { get; }

    /// <summary>Gets the unparsed general entities declared in the DTD (external graphics are never loaded).</summary>
    public IReadOnlyDictionary<string, XmlDtdUnparsedEntity> UnparsedEntities { get; }

    /// <summary>Gets the notations declared in the DTD.</summary>
    public IReadOnlyDictionary<string, XmlDtdNotation> Notations { get; }

    /// <summary>Gets the DTD-defaulted and <c>#FIXED</c> attribute occurrences materialized onto elements.</summary>
    public IReadOnlyList<DtdDefaultedAttribute> DefaultedAttributes { get; }

    /// <summary>Gets the materialized DTD-free UTF-8 XML bytes owned by this instance.</summary>
    public ReadOnlyMemory<byte> Utf8Bytes
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _pooledBuffer is null ? ReadOnlyMemory<byte>.Empty : new ReadOnlyMemory<byte>(_pooledBuffer, 0, _utf8Length);
        }
    }

    /// <summary>Looks up an unparsed general entity declaration by ordinal name.</summary>
    public bool TryGetUnparsedEntity(string name, [NotNullWhen(true)] out XmlDtdUnparsedEntity? entity)
    {
        ArgumentNullException.ThrowIfNull(name);
        return UnparsedEntities.TryGetValue(name, out entity);
    }

    /// <summary>Looks up a notation declaration by ordinal name.</summary>
    public bool TryGetNotation(string name, [NotNullWhen(true)] out XmlDtdNotation? notation)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Notations.TryGetValue(name, out notation);
    }

    /// <summary>Disposes the owned <see cref="XmlDocument"/> and returns any pooled UTF-8 buffer.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        XmlDocument? document = _document;
        _document = null;
        document?.Dispose();

        byte[]? buffer = _pooledBuffer;
        _pooledBuffer = null;
        _utf8Length = 0;
        if (buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: false);
        }
    }
}
