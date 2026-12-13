using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Serialization;
using S = System.Text.Xml.XmlSerializer;

var cases = new TextCases();
cases.Setup();
var dtd = new DtdBench(); dtd.Setup(); dtd.Check();
var extra = new Extra(); extra.Check();
if(args.Length==0)return;
Console.WriteLine("Core "+typeof(S).Assembly.Location+" "+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(S).Assembly.Location)))+" "+Environment.Version);
Console.WriteLine("round,workload,ops,ns,b");
var cache = new List<(string name, Func<object> op, int loops)> {
 ("DurationString",cases.DurationString,16000),("DurationBytes",cases.DurationBytes,16000),
 ("DurationDocument",cases.DurationDocument,1000),("DurationGenerated",cases.DurationGenerated,1000),
 ("DictionaryWarm",cases.DictionaryWarm,24),("DictionaryCold",cases.DictionaryCold,8),("DictionaryPlain",cases.DictionaryPlain,24),
 ("Flags",cases.Flags,16000),("Offset",cases.Offset,8000),
 ("PlainName",cases.PlainName,16000),("SparseName",cases.SparseName,1500),("DenseName",cases.DenseName,1000),
 ("ValidateAscii",cases.ValidateAscii,16000),("ValidateUnicode",cases.ValidateUnicode,12000),("ValidateLate",cases.ValidateLate,3000),
 ("ReadBare",dtd.ValidateBare,30),("ReadAttributes",dtd.ValidateAttributes,14),("ReadMetadata",dtd.ValidateMetadata,24),
 ("CompileModel",dtd.CompileSequence,200),("ParseSequence",dtd.ParseSequence,60),("ParseEmptyAny",dtd.ParseEmptyAny,60),("ParseDefaults",dtd.ParseDefaults,60),
 ("ParseLateDefault",dtd.ParseLateDefault,60),("ReadMarkup",dtd.Markup,60),
 ("ParseExternalIds",dtd.ParseExternalIds,60),("ProjectionPopulated",dtd.MetadataPopulated,600),("ProjectionEmpty",dtd.MetadataEmpty,16000),
 ("OrdinaryDeclarations",dtd.WideDeclarations,400),("NoDtd",extra.NoDoctype,150),("ReferenceEvents",extra.MixedAndReferences,60)
};
foreach(var entry in cache) for(int i=0;i<Math.Min(entry.loops,50);i++) GC.KeepAlive(entry.op());
for(int round=0;round<10;round++){
 foreach(var entry in cache.Skip(round).Concat(cache.Take(round))){
     object? value=null;
     long start=Stopwatch.GetTimestamp(); long before=GC.GetAllocatedBytesForCurrentThread();
     for(int i=0;i<entry.loops;i++)value=entry.op();
     long b=GC.GetAllocatedBytesForCurrentThread()-before; long end=Stopwatch.GetTimestamp();GC.KeepAlive(value);
     Console.WriteLine(FormattableString.Invariant($"{round},{entry.name},{entry.loops},{(end-start)*1e9/Stopwatch.Frequency/entry.loops:F3},{(double)b/entry.loops:F3}"));
 }
}

[XmlRoot("sample")] public class Sample {
 [XmlAttribute("time")] public TimeSpan Attribute {get;set;}
 [XmlElement("value")] public TimeSpan Element {get;set;}
}
[XmlSerializable(typeof(Sample))]
public partial class SampleContext : XmlSerializerContext { }

public class TextCases {
 [Flags] public enum Flag { Read=1, Write=2 }
 readonly TimeSpan duration = new(937845000000L);
 readonly DateTimeOffset offset = new(2024,2,29,11,10,9,120,new TimeSpan(5,30,0));
 readonly Sample sample=new() { Attribute=new(937845000000L),Element=new(937845000000L) };
 readonly Dictionary<string,int> pairs=Enumerable.Range(0,256).ToDictionary(i=>"key"+i,i=>i,StringComparer.Ordinal);
 IReadOnlyDictionary<string,int> only=null!;
 readonly XmlSerializerOptions warm = new();
 readonly string sparse=new string('A',512)+":",dense=string.Concat(Enumerable.Repeat(":😀_x0020_",32)), late=new string('A',512)+"Étude";
 const string ascii="Observation_Reference.Identifier-Primary";
 public void Setup(){
    only=new Map(pairs);
    var wire=DurationDocument();if(!((byte[])wire).AsSpan().SequenceEqual("<sample time=\"P1DT2H3M4.5S\"><value>P1DT2H3M4.5S</value></sample>"u8)||!((byte[])wire).AsSpan().SequenceEqual((byte[])DurationGenerated()))throw new Exception("duration wire");
    if(!Equals(DurationString(),"P1DT2H3M4.5S")||!duration.TryFormat(stackalloc char[64],out _))throw new Exception("duration");
    if(!Equals(Offset(),"2024-02-29T11:10:09.12+05:30") || !Equals(Flags(),Flag.Read|Flag.Write))throw new Exception("other value");
    if(!ReferenceEquals(PlainName(),ascii)||!Equals(SparseName(),new string('A',512)+"_x003A_")||!Equals(DenseName(),string.Concat(Enumerable.Repeat("_x003A__x0001F600__x005F_x0020_",32))))throw new Exception("name");
    var expected="<IReadOnlyDictionary>"+string.Concat(pairs.Select(x=>$"<Entry key=\"{x.Key}\"><Value>{x.Value}</Value></Entry>"))+"</IReadOnlyDictionary>";
    foreach(var result in new[]{DictionaryWarm(),DictionaryCold(),DictionaryPlain()}) if(Encoding.UTF8.GetString((byte[])result)!=expected)throw new Exception("dictionary");
 }
 public object DurationString()=>ScalarDuration.Format(duration);
 // Same immutable byte result marker on all runs, avoid boxing a count.
 readonly byte[] buffer=new byte[64];
 public object DurationBytes(){int n=FastUtf8Buffer.FormatTimeSpan(buffer,duration);if(n!=12)throw new Exception("len "+n);return buffer;}
 public object DurationDocument()=>S.SerializeToUtf8Bytes(sample,warm);
 public object DurationGenerated()=>S.SerializeToUtf8Bytes(sample,SampleContext.Default);
 public object DictionaryWarm()=>S.SerializeToUtf8Bytes(only,warm);
 public object DictionaryCold()=>S.SerializeToUtf8Bytes(only,new XmlSerializerOptions());
 public object DictionaryPlain()=>S.SerializeToUtf8Bytes<IReadOnlyDictionary<string,int>>(pairs,warm);
 public object Flags()=>Scalar.ParseEnum("Read\u00a0Write",typeof(Flag));
 public object Offset()=>ScalarCalendar.Format(offset);
 public object PlainName()=>XmlNameCharacters.EncodeLocalName(ascii);
 public object SparseName()=>XmlNameCharacters.EncodeLocalName(sparse);
 public object DenseName()=>XmlNameCharacters.EncodeLocalName(dense);
 public object ValidateAscii(){XmlNameValidation.VerifyFourthEditionNCName(ascii);return ascii;}
 public object ValidateUnicode(){XmlNameValidation.VerifyFourthEditionNCName("Étude");return "Étude";}
 public object ValidateLate(){XmlNameValidation.VerifyFourthEditionNCName(late);return late;}
 sealed class Map(Dictionary<string,int> data):IReadOnlyDictionary<string,int>{
 public int Count=>data.Count;public IEnumerable<string> Keys=>data.Keys;public IEnumerable<int> Values=>data.Values;
 public int this[string key]=>data[key];public bool ContainsKey(string key)=>data.ContainsKey(key);public bool TryGetValue(string key,out int value)=>data.TryGetValue(key,out value);
 public IEnumerator<KeyValuePair<string,int>> GetEnumerator()=>data.GetEnumerator();IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();}
}
