using System;
using System.Xml;
using System.Text.Xml;
using System.Text.Xml.Serialization;
// Compile this independently against the actual pre-change Core, then supply its PE to the package consumer.
public static class LegacyEffects { public static int Equalities, Writes, Collisions; }
public struct LegacyValue : IEquatable<LegacyValue>
{
    public int N;
    public bool Equals(LegacyValue v) { LegacyEffects.Equalities++; return N == 0 && v.N == 7; }
}
public sealed class LegacyValueConverter : XmlConverter<LegacyValue>
{
    public bool IsDefaultValue(object value) { LegacyEffects.Collisions++; return true; }
    public override LegacyValue Read(global::System.Text.Xml.CoreXmlReader r, XmlSerializerOptions o) => new LegacyValue { N = r.ReadElementContentAsInt() };
    public override void Write(XmlWriter w, LegacyValue v, XmlSerializerOptions o) { LegacyEffects.Writes++; w.WriteString(v.N.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
}
