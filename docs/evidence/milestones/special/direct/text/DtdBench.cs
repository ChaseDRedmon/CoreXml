using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
public class DtdBench{
 readonly XmlSerializerOptions opt=new(){AllowDtd=true};
 byte[] bare=[], attrs=[], meta=[]; string group="",markup="", ids="", ext="",simple=""; DtdModel groupModel=null!,extModel=null!,bareModel=null!;
 static string Rep(int n,Func<int,string> f)=>string.Concat(Enumerable.Range(0,n).Select(f));
 static byte[] Doc(string d,string main)=>Encoding.UTF8.GetBytes("<!DOCTYPE r ["+d+"]>"+main);
 public void Setup(){
 const string d="<!ELEMENT r (n*)><!ELEMENT n EMPTY>";
 bare=Doc(d,"<r>"+Rep(96,i=>"<n/>")+"</r>");attrs=Doc(d+"<!ATTLIST n a CDATA #REQUIRED b NMTOKEN #IMPLIED>","<r>"+Rep(96,i=>"<n a='sample' b='abc'/>")+"</r>");
 group="<!ELEMENT r ("+string.Join(',',Enumerable.Range(0,24).Select(i=>"n"+i))+")>"+Rep(24,i=>"<!ELEMENT n"+i+" EMPTY>");
 simple=Rep(32,i=>"<!ELEMENT n"+i+(i%2==0?" EMPTY>":" ANY>"));
 markup=Rep(24,i=>"<!--note--><?p?><?q datum?>");
 ext="<!ELEMENT r EMPTY>"+Rep(16,i=>"<!NOTATION n"+i+" PUBLIC '  compact  id  '><!ENTITY e"+i+" SYSTEM 'urn:example:asset' NDATA n"+i+">");
 ids="<!ELEMENT r EMPTY><!ATTLIST r "+Rep(24,i=>"a"+i+" NMTOKEN 'value' ") + ">"; meta=Doc(ext+"<!ATTLIST r a ENTITIES #IMPLIED>","<r a='e0 e1'/>");
 groupModel=Parse(group);extModel=Parse(ext);bareModel=Parse(d);}
 static DtdModel Parse(string d){using var r=new StringReader(d);using var input=new ParserInput(r,bufferSize:256);var p=new InternalSubsetReader(input);p.EnableDeclarationEvidence();return p.ReadModel();}
 XmlDtdValidationResult Val(byte[] d){using var s=new MemoryStream(d,false);return opt.ValidateInternalDtd(s);}
 public XmlDtdValidationResult ValidateBare()=>Val(bare);
 public XmlDtdValidationResult ValidateAttributes()=>Val(attrs);
 public XmlDtdValidationResult ValidateMetadata()=>Val(meta);
 public object CompileSequence()=>new DtdContentValidator(groupModel,"r",false);
 public object ParseSequence()=>Parse(group);
 public object ParseEmptyAny()=>Parse(simple);
 public object ParseDefaults()=>Parse(ids);
 public object ParseExternalIds()=>Parse(ext);
 public object MetadataPopulated()=>new XmlDtdMetadata(extModel,[]);
 public object MetadataEmpty()=>new XmlDtdMetadata(bareModel,[]);
 public async Task<int> MarkupAsync(){using var r=new StringReader(markup);using var input=new ParserInput(r,bufferSize:64);int n=0;var p=new InternalSubsetReader(input,onComment:(s,l)=>n+=s.Length,onProcessingInstruction:(t,s,l)=>n+=1+s.Length);await p.ReadModelAsync();return n;}
 DtdModel? wide;
 public object WideDeclarations() {
     wide ??= Parse("<!ELEMENT r EMPTY><!ATTLIST r "+Rep(96,i=>"a"+i+" CDATA #IMPLIED ")+">");
     return new DtdAttributeValidator(wide,false,false);
 }
 readonly string lateDefault="<!ELEMENT r EMPTY><!ATTLIST r x NMTOKENS '"+new string('a',1024)+" b'>";
 public object ParseLateDefault()=>Parse(lateDefault);
 public object Markup()=>MarkupAsync().GetAwaiter().GetResult();
 public void Check(){foreach(var d in new[]{bare,attrs,meta}){var v=Val(d);if(v.Validity!=XmlDtdValidity.Valid||!v.IsComplete||!v.ReachedEndOfFile)throw new Exception("verdict "+v.Rule);}
 var m=ValidateMetadata();if(m.EntityUses.Count!=2||m.EntityUses[1].EntityName!="e1"||m.DtdMetadata!.Notations["n0"].PublicId!="compact id"||m.DtdMetadata.UnparsedEntities.Count!=16||!m.IsEntityUseComplete)throw new Exception("metadata");
 if(Parse(simple).Elements["n1"].ContentModel!="ANY"||Parse(ids).Attributes[("r","a12")].DefaultValue!="value"||Parse("<!ATTLIST r x NMTOKENS ' a   b  '>").Attributes[("r","x")].DefaultValue!="a b"||!(new DtdContentValidator(groupModel,"r",false)).IsComplete||MarkupAsync().GetAwaiter().GetResult()!=24*11)throw new Exception("stage");
 foreach(var (dec,body,rule) in new[]{("<!ELEMENT r EMPTY><!ATTLIST r a CDATA #REQUIRED>","<r/>","RequiredAttribute"),("<!ELEMENT r (a,a?)><!ELEMENT a EMPTY>","<r/>","ElementValid"),("<!ELEMENT r (a|a)><!ELEMENT a EMPTY>","<r><a/></r>","DeterministicContentModel")}) {var v=Val(Doc(dec,body));if(v.Rule!=rule||v.Validity!=XmlDtdValidity.Invalid)throw new Exception("rule "+v.Rule);Console.WriteLine($"{v.Rule}: {v.LineNumber}:{v.LinePosition}");}
 }
}