using System.Runtime.Loader;
using System.Text.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
namespace SystemTextXml.Tests;
public sealed class ConverterDefaultBindingTests
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Where(p => !string.Equals(p, typeof(XmlSerializerOptions).Assembly.Location, StringComparison.Ordinal)).Select(p => MetadataReference.CreateFromFile(p)).Append(MetadataReference.CreateFromFile(typeof(XmlSerializerOptions).Assembly.Location)).ToArray();
    private const string Models = """
        using System;using System.Xml;using System.Text.Xml;using System.Text.Xml.Serialization;
        public struct Value:IEquatable<Value>{public int N;public static int EqualsCalls;public bool Equals(Value v){EqualsCalls++;return N==0&&v.N==7;}}
        [XmlRoot("n")]public class Model{[XmlElement("v")]public Value Value{get;set;}}
        public sealed class Converter:XmlConverter<Value>{
          public static int Writes;public bool IsDefaultValue(object value)=>throw new Exception("public lookalike");
          public override Value Read(CoreXmlReader r,XmlSerializerOptions o)=>new(){N=r.ReadElementContentAsInt()};
          public override void Write(CoreXmlWriter w,Value v,XmlSerializerOptions o){Writes++;w.WriteString(v.N.ToString());}}
        """;
    private const string Consumer = """
        using System;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;
        public static class Client{public static string Run(){
          Value.EqualsCalls=Converter.Writes=0;var o=new XmlSerializerOptions{DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault};o.Converters.Add(new Converter());
          string a=XmlSerializer.Serialize(new Model{Value=new(){N=7}},o);
          string b=XmlSerializer.Serialize(new Model{Value=new(){N=0}},o);
          if(a!="<n />"||b!="<n><v>0</v></n>"||Value.EqualsCalls!=2||Converter.Writes!=1)throw new Exception("dispatch");
          var explicitInfo=new XmlTypeInfo<Model>("n",()=>new(),new[]{new XmlPropertyInfo("v",typeof(Value),x=>((Model)x).Value,(x,v)=>((Model)x).Value=(Value)v!)});
          if(XmlSerializer.Deserialize("<n><v>9</v></n>",o,explicitInfo)!.Value.N!=9||Value.EqualsCalls!=2)throw new Exception("read");
          return a+b;}}
        """;
    private static CSharpCompilation Input(IEnumerable<string> sources, IEnumerable<MetadataReference>? refs = null) => CSharpCompilation.Create("ConverterCase"+Guid.NewGuid().ToString("N"), sources.Select(s=>CSharpSyntaxTree.ParseText(s)), refs??References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,nullableContextOptions:NullableContextOptions.Enable));
    private static byte[] Emit(Compilation c){using var stream=new MemoryStream();var e=c.Emit(stream);Assert.True(e.Success,string.Join("\n",e.Diagnostics));Assert.DoesNotContain(e.Diagnostics,d=>d.Severity>=DiagnosticSeverity.Warning);return stream.ToArray();}
    [Fact]
    public void Source_and_imported_converter_subclasses_use_Core_sealed_dispatch_not_public_lookalike()
    {
        byte[] component=Emit(Input([Models]));
        foreach(bool imported in new[]{false,true})
        {
            var load=new AssemblyLoadContext("converter-dispatch",true);
            try
            {
                if(imported)load.LoadFromStream(new MemoryStream(component));
                var image=Emit(Input(imported?[Consumer]:[Models,Consumer],imported?References.Append(MetadataReference.CreateFromImage(component)):References));
                var a=load.LoadFromStream(new MemoryStream(image));
                Assert.Equal("<n /><n><v>0</v></n>",a.GetType("Client",true)!.GetMethod("Run")!.Invoke(null,null));
            }
            finally{load.Unload();}
        }
    }
}
