using System.Diagnostics.CodeAnalysis;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Xml;
namespace NullableOpaqueDeployment;
public static class Effects
{
 public static int Gets,Sets,Equalities,Ctors,Reads,Writes,Underlying;public static bool RecordTrace;public static readonly List<string> Trace=[];
 public static void Reset(){Gets=Sets=Equalities=Ctors=Reads=Writes=Underlying=0;RecordTrace=false;Trace.Clear();}
}
public struct Value:IEquatable<Value>
{
 public int N;public Value(){Interlocked.Increment(ref Effects.Ctors);N=42;}public bool Equals(Value v){Interlocked.Increment(ref Effects.Equalities);throw new ApplicationException("nullable must not compare underlying value");}public static Value Make(int n){Value v=default;v.N=n;return v;}
}
[XmlRoot("n")]public class Box{private Value? data=NullableOpaqueDeployment.Value.Make(23);public Value? Value{get{Interlocked.Increment(ref Effects.Gets);return data;}set{Interlocked.Increment(ref Effects.Sets);data=value;}}public static Box Make(int? n)=>new(){data=n.HasValue?NullableOpaqueDeployment.Value.Make(n.Value):null};}
[XmlRoot("n")]public class RequiredBox{private Value? data;[XmlRequired]public Value? Value{get{Effects.Gets++;return data;}set{Effects.Sets++;data=value;}}public static RequiredBox Make(int? n)=>new(){data=n.HasValue?NullableOpaqueDeployment.Value.Make(n.Value):null};}
[XmlRoot("n")]public class ReadonlyBox{private Value? data;public Value? Value{get{Effects.Gets++;return data;}}public static ReadonlyBox Make(int? n)=>new(){data=n.HasValue?NullableOpaqueDeployment.Value.Make(n.Value):null};}
[XmlRoot("n")]public class Flow{private Value? data=NullableOpaqueDeployment.Value.Make(23);[NotNull,DisallowNull]public Value? Value{get{Effects.Gets++;return data!;}set{Effects.Sets++;data=value;}}public static Flow Make(int? n)=>new(){data=n.HasValue?NullableOpaqueDeployment.Value.Make(n.Value):null};}
public class Base{public Value? Value{get;set;}}[XmlRoot("n")]public class Derived:Base{}
public class Leaf{public Value? Value{get;set;}}[XmlRoot("n")]public class Graph{public Leaf Child{get;set;}=new();}
[XmlRoot("n")]public class Callbacks:IXmlOnSerializing,IXmlOnSerialized,IXmlOnDeserializing,IXmlOnDeserialized
{
 public Value? Value{get;set;}public void OnSerializing()=>Effects.Trace.Add("beforeW");public void OnSerialized()=>Effects.Trace.Add("afterW");public void OnDeserializing()=>Effects.Trace.Add("beforeR");public void OnDeserialized()=>Effects.Trace.Add("afterR");
}
public sealed class UnderlyingConverter:XmlConverter<Value>
{
 public override Value Read(global::System.Text.Xml.CoreXmlReader r,XmlSerializerOptions o){Effects.Underlying++;throw new Exception("not declared nullable");}public override void Write(global::System.Text.Xml.CoreXmlWriter w,Value v,XmlSerializerOptions o){Effects.Underlying++;throw new Exception("not declared nullable");}
}
public sealed class ValueConverter(int offset=0):XmlConverter<Value?>
{
 public int Writes,Reads;public Exception? Failure;
 public override Value? Read(global::System.Text.Xml.CoreXmlReader r,XmlSerializerOptions o){Interlocked.Increment(ref Reads);Interlocked.Increment(ref Effects.Reads);if(Effects.RecordTrace)Effects.Trace.Add("read");if(Failure is not null)throw Failure;var text=r.ReadElementContentAsString();return text=="null"?null:Value.Make(int.Parse(text,System.Globalization.CultureInfo.InvariantCulture)+offset);}
 public override void Write(global::System.Text.Xml.CoreXmlWriter w,Value? v,XmlSerializerOptions o){Interlocked.Increment(ref Writes);Interlocked.Increment(ref Effects.Writes);if(Effects.RecordTrace)Effects.Trace.Add("write");if(Failure is not null)throw Failure;w.WriteString(v.HasValue?(v.Value.N+offset).ToString(System.Globalization.CultureInfo.InvariantCulture):"777");}
}
