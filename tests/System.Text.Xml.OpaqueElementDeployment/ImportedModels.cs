using System;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Xml;
namespace ImportedOpaque;
public struct Token:IEquatable<Token>{public int N;public static int Equalities;public bool Equals(Token v){Equalities++;return N==0&&v.N==7;}}
[XmlRoot("n")]public class Owner{public Token Value{get;set;}}
public sealed class Converter:XmlConverter<Token>{public static int Writes,Reads;public override Token Read(global::System.Text.Xml.CoreXmlReader r,XmlSerializerOptions o){Reads++;return new(){N=r.ReadElementContentAsInt()};}public override void Write(global::System.Text.Xml.CoreXmlWriter w,Token v,XmlSerializerOptions o){Writes++;w.WriteString(v.N.ToString(System.Globalization.CultureInfo.InvariantCulture));}}
