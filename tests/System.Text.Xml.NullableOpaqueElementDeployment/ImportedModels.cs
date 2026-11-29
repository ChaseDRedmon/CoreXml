using System;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Xml;
namespace ImportedNullableOpaque;
public struct Token:IEquatable<Token>{public int N;public static int Equalities;public bool Equals(Token v){Equalities++;throw new Exception("nullable must not compare");}}
[XmlRoot("n")]public class Owner{public Token? Value{get;set;}}
public sealed class Converter:XmlConverter<Token?>{public static int Writes,Reads;public override Token? Read(global::System.Text.Xml.CoreXmlReader r,XmlSerializerOptions o){Reads++;return new Token{N=r.ReadElementContentAsInt()};}public override void Write(global::System.Text.Xml.CoreXmlWriter w,Token? v,XmlSerializerOptions o){Writes++;w.WriteString(v!.Value.N.ToString(System.Globalization.CultureInfo.InvariantCulture));}}
