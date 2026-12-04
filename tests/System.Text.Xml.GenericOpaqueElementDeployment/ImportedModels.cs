using System.Text.Xml;using System.Text.Xml.Serialization;using System.Xml;
namespace ImportedGenericOpaque;
public struct Token<T>:IEquatable<Token<T>>{public int N;public static int Equalities;public bool Equals(Token<T>v){Equalities++;return N==0&&v.N==7;}}
[XmlRoot("imported")]public class Owner{public Token<int> Value{get;set;}public Token<string>? Maybe{get;set;}}
public sealed class Converter:XmlConverter<Token<int>>{public override Token<int> Read(global::System.Text.Xml.CoreXmlReader r,XmlSerializerOptions o)=>new(){N=r.ReadElementContentAsInt()};public override void Write(global::System.Text.Xml.CoreXmlWriter w,Token<int>v,XmlSerializerOptions o)=>w.WriteString(v.N.ToString(System.Globalization.CultureInfo.InvariantCulture));}
