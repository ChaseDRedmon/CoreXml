namespace System.Text.Xml.Mtom;

/// <summary>W3C XOP 1.0 and MTOM 1.0 XML/MIME constants.</summary>
public static class XmlXopConstants
{
    /// <summary>The W3C XOP 1.0 XML namespace URI (<c>http://www.w3.org/2004/08/xop/include</c>).</summary>
    public const string XopNamespace = "http://www.w3.org/2004/08/xop/include";

    /// <summary>The conventional XML prefix for XOP (<c>xop</c>).</summary>
    public const string XopPrefix = "xop";

    /// <summary>The local name of the XOP include element (<c>Include</c>).</summary>
    public const string IncludeLocalName = "Include";

    /// <summary>The local name of the XOP href attribute (<c>href</c>).</summary>
    public const string HrefLocalName = "href";

    /// <summary>The W3C XOP media type (<c>application/xop+xml</c>).</summary>
    public const string XopMediaType = "application/xop+xml";

    /// <summary>The MIME multipart/related media type (<c>multipart/related</c>).</summary>
    public const string MultipartRelatedMediaType = "multipart/related";

    /// <summary>The W3C XML Media Types namespace URI (<c>http://www.w3.org/2005/05/xmlmime</c>).</summary>
    public const string XmlMimeNamespace = "http://www.w3.org/2005/05/xmlmime";
}
