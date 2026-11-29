using System.Text.Xml;using System.Text.Xml.Serialization;using System.Xml;
namespace OpaqueDeployment;
public static class Effects
{
 public static int Gets,Sets,Equalities,Ctors,Reads,Writes;public static bool EqualityFault;public static readonly ApplicationException Fault=new("owned equality");public static readonly List<string> Trace=[];
 public static void Reset(){Gets=Sets=Equalities=Ctors=Reads=Writes=0;EqualityFault=false;Trace.Clear();}
}
public struct Value:IEquatable<Value>
{
 public int N;public Value(){Interlocked.Increment(ref Effects.Ctors);N=42;}public bool Equals(Value v){Interlocked.Increment(ref Effects.Equalities);if(Effects.EqualityFault)throw Effects.Fault;return N==0&&v.N==7;}public static Value Make(int n)=>new(){N=n};
}
[XmlRoot("n")]public class Box{private Value data;public Value Value{get{Interlocked.Increment(ref Effects.Gets);return data;}set{Interlocked.Increment(ref Effects.Sets);data=value;}}public static Box Make(int n)=>new(){data=OpaqueDeployment.Value.Make(n)};}
[XmlRoot("n")]public class RequiredBox{private Value data;[XmlRequired]public Value Value{get{Effects.Gets++;return data;}set{Effects.Sets++;data=value;}}public static RequiredBox Make(int n)=>new(){data=OpaqueDeployment.Value.Make(n)};}
[XmlRoot("n")]public class ReadonlyBox{private Value data;public Value Value{get{Effects.Gets++;return data;}}public static ReadonlyBox Make(int n)=>new(){data=OpaqueDeployment.Value.Make(n)};}
public class Base{public Value Value{get;set;}}[XmlRoot("n")]public class Derived:Base{}
public class Leaf{public Value Value{get;set;}}[XmlRoot("n")]public class Graph{public Leaf Child{get;set;}=new();}
[XmlRoot("n")]public class Callbacks:IXmlOnSerializing,IXmlOnSerialized,IXmlOnDeserializing,IXmlOnDeserialized
{
 public Value Value{get;set;}public void OnSerializing()=>Effects.Trace.Add("beforeW");public void OnSerialized()=>Effects.Trace.Add("afterW");public void OnDeserializing()=>Effects.Trace.Add("beforeR");public void OnDeserialized()=>Effects.Trace.Add("afterR");
}
public sealed class ValueConverter(string? label=null):XmlConverter<Value>
{
 public int Writes;public Exception? Failure;public bool RecordTrace;
 public override Value Read(global::System.Text.Xml.CoreXmlReader r,XmlSerializerOptions o){Effects.Reads++;if(RecordTrace)Effects.Trace.Add("read");return Value.Make(r.ReadElementContentAsInt());}
 public override void Write(global::System.Text.Xml.CoreXmlWriter w,Value v,XmlSerializerOptions o){Interlocked.Increment(ref Writes);Interlocked.Increment(ref Effects.Writes);if(Failure is not null)throw Failure;if(RecordTrace)Effects.Trace.Add("write");w.WriteString(label??v.N.ToString(System.Globalization.CultureInfo.InvariantCulture));}
}
