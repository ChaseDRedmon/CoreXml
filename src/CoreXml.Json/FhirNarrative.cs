namespace CoreXml.Json;

// A deliberately small, passive subset used by the directory fixtures. Replay
// tokens through an XML writer in both directions, never splice markup strings.
internal sealed class FhirNarrative(Utf8XmlWriter destination, XmlJsonTranscodeOptions options, BoundedWriter? boundedSink = null) : XmlSource(options)
{
    private int _depth;
    private bool _hasText;

    protected override BoundedWriter? BoundedSink => boundedSink;
    protected override bool RequireBareElement => true;

    internal static void Start(Utf8XmlWriter writer, Tag tag, bool root)
    {
        string name = tag.Name.Local;
        if (!string.Equals(tag.Namespace, FhirSchema.Xhtml, StringComparison.Ordinal) ||
            (root && !string.Equals(name, "div", StringComparison.Ordinal)) ||
            name is not ("div" or "p" or "span" or "b" or "strong" or "i" or "em" or "br" or "ul" or "ol" or "li" or
                "table" or "thead" or "tbody" or "tr" or "th" or "td" or "code" or "pre" or "sub" or "sup"))
            throw new InvalidDataException("Unsupported directory narrative element.");
        writer.StartElementUtf8(tag.Name.LocalUtf8);
        if (root) writer.Attribute("xmlns", FhirSchema.Xhtml);
        foreach (TagAttribute attribute in tag.Attributes)
        {
            if (attribute.Name.Declaration) continue;
            if (attribute.Name.Name is not ("id" or "class" or "title" or "lang" or "dir" or "xml:lang"))
                throw new InvalidDataException("Unsupported directory narrative attribute.");
            if (!FhirSchema.HasContent(tag.Value(attribute))) throw new InvalidDataException("Blank narrative attribute.");
            writer.AttributeUtf8(attribute.Name.Bytes, tag.Value(attribute));
        }
    }

    internal void Reset()
    {
        _depth = 0;
        _hasText = false;
        ResetSource();
    }

    protected override void Open(Tag tag) => Start(destination, tag, _depth++ == 0);
    protected override void Text(ReadOnlySpan<byte> value)
    {
        _hasText |= FhirSchema.HasContent(value);
        destination.TextUtf8(value);
    }
    protected override void Close()
    {
        destination.EndElement();
        if (--_depth == 0 && !_hasText) throw new InvalidDataException("Empty directory narrative.");
    }
    protected override void Flush() { }
}
