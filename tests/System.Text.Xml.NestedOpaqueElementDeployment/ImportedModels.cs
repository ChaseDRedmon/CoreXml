using System.Text.Xml;using System.Text.Xml.Serialization;using System.Xml;
namespace ImportedNestedOpaque;
public class Container<T>{public struct Token<U>:IEquatable<Token<U>>{public int N;public static int Equalities;public bool Equals(Token<U>v){Equalities++;return N==0&&v.N==7;}}}
[XmlRoot("imported")]public class Owner{public Container<int>.Token<string> Value{get;set;}public Container<string>.Token<int>? Maybe{get;set;}}
public sealed class Converter:XmlConverter<Container<int>.Token<string>>{public override Container<int>.Token<string> Read(global::System.Text.Xml.CoreXmlReader r,XmlSerializerOptions o)=>new(){N=r.ReadElementContentAsInt()};public override void Write(global::System.Text.Xml.CoreXmlWriter w,Container<int>.Token<string>v,XmlSerializerOptions o)=>w.WriteString(v.N.ToString(System.Globalization.CultureInfo.InvariantCulture));}
