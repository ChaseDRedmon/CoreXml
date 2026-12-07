using System;
using System.Text.Xml;
using System.Text.Xml.Serialization;
// Current-ABI semantic witness only; not the historical pre-change converter PE.
public static class CurrentCollisionEffects { public static int Equalities, Writes, Collisions; }
public struct CurrentCollisionValue : IEquatable<CurrentCollisionValue>
{
    public int N;
    public bool Equals(CurrentCollisionValue v) { CurrentCollisionEffects.Equalities++; return N == 0 && v.N == 7; }
}
public sealed class CurrentCollisionValueConverter : XmlConverter<CurrentCollisionValue>
{
    public bool IsDefaultValue(object value) { CurrentCollisionEffects.Collisions++; return true; }
    public override CurrentCollisionValue Read(CoreXmlReader r, XmlSerializerOptions o) => new CurrentCollisionValue { N = r.ReadElementContentAsInt() };
    public override void Write(CoreXmlWriter w, CurrentCollisionValue v, XmlSerializerOptions o) { CurrentCollisionEffects.Writes++; w.WriteString(v.N.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
}
