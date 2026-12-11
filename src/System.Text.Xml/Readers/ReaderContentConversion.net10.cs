namespace System.Text.Xml;

internal static partial class ReaderContentConversion
{
    private static byte[] DecodeBase64(string value) =>
        Convert.FromBase64String(value.Trim(XmlWhitespace));

    private static byte[][] DecodeBase64List(string value) => ToArray<byte[]>(value);
}
