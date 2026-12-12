using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Schema;
using System.Xml.Serialization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
Console.WriteLine("runtime,clr,xsd,literal,serializer,datatype");
foreach ((Type clr, XmlTypeCode code, string[] literals) in Cases())
{
    var type = XmlSchemaType.GetBuiltInSimpleType(code);
    XmlSerializer? serializer = null;
    foreach (string literal in literals)
    {
        string serializerResult = Observe(() =>
        {
            serializer ??= new XmlSerializer(clr, new XmlRootAttribute("Value"));
            string body = clr == typeof(HexElement) ? "<Data>" + literal + "</Data>" : literal;
            using var reader = new StringReader("<Value>" + body + "</Value>");
            object? result = serializer.Deserialize(reader);
            return result is HexElement hex ? hex.Data : result;
        });
        string schemaResult = Observe(() => type!.Datatype!.ParseValue(literal, new NameTable(), null));
        Console.WriteLine($"{Environment.Version},{clr.Name},{code},{Escape(literal)},{serializerResult},{schemaResult}");
    }
}

static string Escape(string value) => JsonSerializer.Serialize(value)[1..^1].Replace(",", "\\u002C", StringComparison.Ordinal);

static string Observe(Func<object?> operation)
{
    try
    {
        return "value=" + Escape(operation() switch
        {
            DateTime value => value.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset value => value.ToString("O", CultureInfo.InvariantCulture),
            DateOnly value => value.ToString("O", CultureInfo.InvariantCulture),
            TimeOnly value => value.ToString("O", CultureInfo.InvariantCulture),
            Uri value => value.OriginalString ?? "(missing OriginalString)",
            byte[] value => Convert.ToHexString(value),
            object value => value.ToString()!,
            null => "null",
        });
    }
    catch (Exception error)
    {
        return "error=" + error.GetBaseException().GetType().Name;
    }
}

static IEnumerable<(Type, XmlTypeCode, string[])> Cases()
{
    string[] dateTimes = ["2024-02-29T12:34:56Z", "2024-02-29T12:34:56z", "\u00A02024-02-29T12:34:56Z\u00A0",
        "2024-02-29T12:34:56+14:01", "2024-02-29T12:34:56+00:60", "2024-02-29T24:00:00", "2024-02-29T24:00:00.1"];
    yield return (typeof(DateTime), XmlTypeCode.DateTime, dateTimes);
    yield return (typeof(DateTimeOffset), XmlTypeCode.DateTime, dateTimes);
    yield return (typeof(DateOnly), XmlTypeCode.Date,
        ["2024-02-29", " \t2024-02-29\r\n", "\u00A02024-02-29\u00A0", "2024-02-29Z", "2024-02-29+00:00"]);
    yield return (typeof(TimeOnly), XmlTypeCode.Time,
        ["12:34:56", " \n12:34:56.7\t", "\u00A012:34:56\u00A0", "24:00:00", "12:34:56Z", "12:34:56-01:00"]);
    yield return (typeof(Uri), XmlTypeCode.AnyUri, ["https://example.org", " https://example.org/a  b ", "urn:x:\ta\nb"]);
    string[] unsigned = ["1", "+1", "-0", "-1"];
    yield return (typeof(byte), XmlTypeCode.UnsignedByte, unsigned);
    yield return (typeof(ushort), XmlTypeCode.UnsignedShort, unsigned);
    yield return (typeof(uint), XmlTypeCode.UnsignedInt, unsigned);
    yield return (typeof(ulong), XmlTypeCode.UnsignedLong, unsigned);
    string[] floating = ["INF", "-INF", "+INF", "Infinity", "NaN"];
    yield return (typeof(float), XmlTypeCode.Float, floating);
    yield return (typeof(double), XmlTypeCode.Double, floating);
    // The default XmlSerializer byte[] mapping is base64Binary. The schema column selects hexBinary independently.
    string[] binary = ["", "a9", "A9FF", " A9ff ", "a 9", "F", "g0"];
    yield return (typeof(byte[]), XmlTypeCode.HexBinary, binary);
    yield return (typeof(HexElement), XmlTypeCode.HexBinary, binary);
}

public sealed class HexElement
{
    [XmlElement(DataType = "hexBinary")]
    public byte[]? Data { get; set; }
}
