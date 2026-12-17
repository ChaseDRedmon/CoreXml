namespace System.Text.Xml.Schema.Datatypes;

internal enum XsdWhiteSpaceHandling : byte
{
    Preserve = 0,
    Replace = 1,
    Collapse = 2,
}

internal enum XsdBuiltInType : byte
{
    None = 0,
    AnyType = 1,
    AnySimpleType = 2,

    // String & XML name hierarchy
    String = 3,
    NormalizedString = 4,
    Token = 5,
    Language = 6,
    NmToken = 7,
    NmTokens = 8,
    Name = 9,
    NCName = 10,
    Id = 11,
    IdRef = 12,
    IdRefs = 13,
    Entity = 14,
    Entities = 15,

    // Boolean
    Boolean = 16,

    // Decimal & integer hierarchy
    Decimal = 17,
    Integer = 18,
    NonPositiveInteger = 19,
    NegativeInteger = 20,
    Long = 21,
    Int = 22,
    Short = 23,
    Byte = 24,
    NonNegativeInteger = 25,
    UnsignedLong = 26,
    UnsignedInt = 27,
    UnsignedShort = 28,
    UnsignedByte = 29,
    PositiveInteger = 30,

    // Floating point
    Float = 31,
    Double = 32,

    // Date/time/duration
    Duration = 33,
    DateTime = 34,
    Time = 35,
    Date = 36,
    GYearMonth = 37,
    GYear = 38,
    GMonthDay = 39,
    GDay = 40,
    GMonth = 41,

    // Binary & URI & QName/Notation
    HexBinary = 42,
    Base64Binary = 43,
    AnyUri = 44,
    QName = 45,
    Notation = 46,
}

internal static class XsdBuiltInTypes
{
    internal const string XmlSchemaNamespace = "http://www.w3.org/2001/XMLSchema";
    internal const string XmlSchemaInstanceNamespace = "http://www.w3.org/2001/XMLSchema-instance";

    internal static XsdBuiltInType FromLocalName(string localName) => localName switch
    {
        "anyType" => XsdBuiltInType.AnyType,
        "anySimpleType" => XsdBuiltInType.AnySimpleType,
        "string" => XsdBuiltInType.String,
        "normalizedString" => XsdBuiltInType.NormalizedString,
        "token" => XsdBuiltInType.Token,
        "language" => XsdBuiltInType.Language,
        "NMTOKEN" => XsdBuiltInType.NmToken,
        "NMTOKENS" => XsdBuiltInType.NmTokens,
        "Name" => XsdBuiltInType.Name,
        "NCName" => XsdBuiltInType.NCName,
        "ID" => XsdBuiltInType.Id,
        "IDREF" => XsdBuiltInType.IdRef,
        "IDREFS" => XsdBuiltInType.IdRefs,
        "ENTITY" => XsdBuiltInType.Entity,
        "ENTITIES" => XsdBuiltInType.Entities,
        "boolean" => XsdBuiltInType.Boolean,
        "decimal" => XsdBuiltInType.Decimal,
        "integer" => XsdBuiltInType.Integer,
        "nonPositiveInteger" => XsdBuiltInType.NonPositiveInteger,
        "negativeInteger" => XsdBuiltInType.NegativeInteger,
        "long" => XsdBuiltInType.Long,
        "int" => XsdBuiltInType.Int,
        "short" => XsdBuiltInType.Short,
        "byte" => XsdBuiltInType.Byte,
        "nonNegativeInteger" => XsdBuiltInType.NonNegativeInteger,
        "unsignedLong" => XsdBuiltInType.UnsignedLong,
        "unsignedInt" => XsdBuiltInType.UnsignedInt,
        "unsignedShort" => XsdBuiltInType.UnsignedShort,
        "unsignedByte" => XsdBuiltInType.UnsignedByte,
        "positiveInteger" => XsdBuiltInType.PositiveInteger,
        "float" => XsdBuiltInType.Float,
        "double" => XsdBuiltInType.Double,
        "duration" => XsdBuiltInType.Duration,
        "dateTime" => XsdBuiltInType.DateTime,
        "time" => XsdBuiltInType.Time,
        "date" => XsdBuiltInType.Date,
        "gYearMonth" => XsdBuiltInType.GYearMonth,
        "gYear" => XsdBuiltInType.GYear,
        "gMonthDay" => XsdBuiltInType.GMonthDay,
        "gDay" => XsdBuiltInType.GDay,
        "gMonth" => XsdBuiltInType.GMonth,
        "hexBinary" => XsdBuiltInType.HexBinary,
        "base64Binary" => XsdBuiltInType.Base64Binary,
        "anyURI" => XsdBuiltInType.AnyUri,
        "QName" => XsdBuiltInType.QName,
        "NOTATION" => XsdBuiltInType.Notation,
        _ => XsdBuiltInType.None,
    };

    internal static XsdBuiltInType GetBaseType(XsdBuiltInType type) => type switch
    {
        XsdBuiltInType.AnySimpleType => XsdBuiltInType.AnyType,
        XsdBuiltInType.String or XsdBuiltInType.Boolean or XsdBuiltInType.Decimal or XsdBuiltInType.Float
            or XsdBuiltInType.Double or XsdBuiltInType.Duration or XsdBuiltInType.DateTime or XsdBuiltInType.Time
            or XsdBuiltInType.Date or XsdBuiltInType.GYearMonth or XsdBuiltInType.GYear or XsdBuiltInType.GMonthDay
            or XsdBuiltInType.GDay or XsdBuiltInType.GMonth or XsdBuiltInType.HexBinary or XsdBuiltInType.Base64Binary
            or XsdBuiltInType.AnyUri or XsdBuiltInType.QName or XsdBuiltInType.Notation
            or XsdBuiltInType.NmTokens or XsdBuiltInType.IdRefs or XsdBuiltInType.Entities
            => XsdBuiltInType.AnySimpleType,
        XsdBuiltInType.NormalizedString => XsdBuiltInType.String,
        XsdBuiltInType.Token => XsdBuiltInType.NormalizedString,
        XsdBuiltInType.Language or XsdBuiltInType.NmToken or XsdBuiltInType.Name => XsdBuiltInType.Token,
        XsdBuiltInType.NCName => XsdBuiltInType.Name,
        XsdBuiltInType.Id or XsdBuiltInType.IdRef or XsdBuiltInType.Entity => XsdBuiltInType.NCName,
        XsdBuiltInType.Integer => XsdBuiltInType.Decimal,
        XsdBuiltInType.NonPositiveInteger or XsdBuiltInType.Long or XsdBuiltInType.NonNegativeInteger => XsdBuiltInType.Integer,
        XsdBuiltInType.NegativeInteger => XsdBuiltInType.NonPositiveInteger,
        XsdBuiltInType.Int => XsdBuiltInType.Long,
        XsdBuiltInType.Short => XsdBuiltInType.Int,
        XsdBuiltInType.Byte => XsdBuiltInType.Short,
        XsdBuiltInType.UnsignedLong or XsdBuiltInType.PositiveInteger => XsdBuiltInType.NonNegativeInteger,
        XsdBuiltInType.UnsignedInt => XsdBuiltInType.UnsignedLong,
        XsdBuiltInType.UnsignedShort => XsdBuiltInType.UnsignedInt,
        XsdBuiltInType.UnsignedByte => XsdBuiltInType.UnsignedShort,
        _ => XsdBuiltInType.None,
    };

    internal static bool IsDerivedFrom(XsdBuiltInType derived, XsdBuiltInType ancestor)
    {
        if (ancestor == XsdBuiltInType.AnyType)
            return true;
        XsdBuiltInType cur = derived;
        while (cur != XsdBuiltInType.None)
        {
            if (cur == ancestor)
                return true;
            cur = GetBaseType(cur);
        }
        return false;
    }

    internal static XsdWhiteSpaceHandling GetDefaultWhiteSpace(XsdBuiltInType type) => type switch
    {
        XsdBuiltInType.AnySimpleType or XsdBuiltInType.String => XsdWhiteSpaceHandling.Preserve,
        XsdBuiltInType.NormalizedString => XsdWhiteSpaceHandling.Replace,
        _ => XsdWhiteSpaceHandling.Collapse,
    };

    internal static bool IsListBuiltIn(XsdBuiltInType type) =>
        type is XsdBuiltInType.NmTokens or XsdBuiltInType.IdRefs or XsdBuiltInType.Entities;

    internal static XsdBuiltInType GetBuiltInListItemType(XsdBuiltInType type) => type switch
    {
        XsdBuiltInType.NmTokens => XsdBuiltInType.NmToken,
        XsdBuiltInType.IdRefs => XsdBuiltInType.IdRef,
        XsdBuiltInType.Entities => XsdBuiltInType.Entity,
        _ => XsdBuiltInType.None,
    };

    internal static bool IsOrdered(XsdBuiltInType type) => type is
        XsdBuiltInType.Decimal or XsdBuiltInType.Integer or XsdBuiltInType.NonPositiveInteger or XsdBuiltInType.NegativeInteger or
        XsdBuiltInType.Long or XsdBuiltInType.Int or XsdBuiltInType.Short or XsdBuiltInType.Byte or
        XsdBuiltInType.NonNegativeInteger or XsdBuiltInType.UnsignedLong or XsdBuiltInType.UnsignedInt or
        XsdBuiltInType.UnsignedShort or XsdBuiltInType.UnsignedByte or XsdBuiltInType.PositiveInteger or
        XsdBuiltInType.Float or XsdBuiltInType.Double or XsdBuiltInType.Duration or
        XsdBuiltInType.DateTime or XsdBuiltInType.Time or XsdBuiltInType.Date or
        XsdBuiltInType.GYearMonth or XsdBuiltInType.GYear or XsdBuiltInType.GMonthDay or XsdBuiltInType.GDay or XsdBuiltInType.GMonth;

    internal static bool IsLengthMeasuredInBytes(XsdBuiltInType type) =>
        type is XsdBuiltInType.HexBinary or XsdBuiltInType.Base64Binary;

    internal static bool IsDecimalFamily(XsdBuiltInType type) => type is
        XsdBuiltInType.Decimal or XsdBuiltInType.Integer or XsdBuiltInType.NonPositiveInteger or XsdBuiltInType.NegativeInteger or
        XsdBuiltInType.Long or XsdBuiltInType.Int or XsdBuiltInType.Short or XsdBuiltInType.Byte or
        XsdBuiltInType.NonNegativeInteger or XsdBuiltInType.UnsignedLong or XsdBuiltInType.UnsignedInt or
        XsdBuiltInType.UnsignedShort or XsdBuiltInType.UnsignedByte or XsdBuiltInType.PositiveInteger;
}
