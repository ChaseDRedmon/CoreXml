using System.Text.Xml;
using System.Xml;

namespace XmlTools.Shared.HistoricalNativeReader;

// Explicit nonshipping control for historical comparisons, not direct independent System.Xml.
// Link Core's EncodingDeclarationPolicy.cs alongside these sources (one finite predicate).
// No serializer binder or native async pipeline is reproduced here.
internal static class HistoricalNativeReaderFactory
{
    internal static CoreXmlReader CreateReader(Stream input, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        options.MakeReadOnly();
        VerifyEdition(options);
        var transport = new BomObservingStream(input);
        return new FrameworkNativeReaderAdapter(new FrameworkNativeReaderGuard(
            XmlReader.Create(transport, ReaderSettings(options)), options.MaxDepth, transport,
            trustedDtdSubset: options.AllowDtd, factoryNativeReader: true));
    }

    internal static CoreXmlReader CreateReader(TextReader input, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        options.MakeReadOnly();
        VerifyEdition(options);
        return new FrameworkNativeReaderAdapter(new FrameworkNativeReaderGuard(
            XmlReader.Create(input, ReaderSettings(options)), options.MaxDepth,
            trustedDtdSubset: options.AllowDtd, factoryNativeReader: true));
    }

    private static void VerifyEdition(XmlSerializerOptions options)
    {
        if (options.XmlEdition == Xml10Edition.Fourth)
            throw new NotSupportedException("The native XML reader does not support explicit XML 1.0 Fourth Edition selection.");
    }

    private static XmlReaderSettings ReaderSettings(XmlSerializerOptions options) => new()
    {
        DtdProcessing = options.AllowDtd ? DtdProcessing.Parse : DtdProcessing.Prohibit,
        XmlResolver = options.AllowDtd ? RejectingXmlResolver.Instance : null,
        MaxCharactersInDocument = options.MaxCharactersInDocument,
        MaxCharactersFromEntities = options.MaxCharactersFromEntities,
        ConformanceLevel = ConformanceLevel.Document,
        CheckCharacters = true,
        CloseInput = false,
        IgnoreComments = false,
        IgnoreProcessingInstructions = false
    };
}
