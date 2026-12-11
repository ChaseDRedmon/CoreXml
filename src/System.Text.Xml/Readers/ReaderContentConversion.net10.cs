namespace System.Text.Xml;

internal static partial class ReaderContentConversion
{
    private static byte[][] DecodeBase64List(string value) => ToArray<byte[]>(value);
}
