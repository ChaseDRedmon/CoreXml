using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
public class Extra{
 readonly XmlSerializerOptions opt=new(){AllowDtd=true};
 const string Body="<!DOCTYPE r [<!ELEMENT r (n)><!ELEMENT n (#PCDATA)><!ENTITY msg 'ok'><!ATTLIST n k (abc|def) 'abc' id ID #REQUIRED ref IDREF #IMPLIED>]><r> <n id='s' ref='s'>&msg;</n></r>";
 const string Decl="<!ENTITY % entry '<!ELEMENT r ANY>'>%entry;<!ENTITY word 'abc'><!ATTLIST r a CDATA '&word;'><?note hello?>";
  public XmlDtdValidationResult MixedAndReferences(){using var t=new StringReader(Body);return opt.ValidateInternalDtd(t);}
  public XmlDtdValidationResult NoDoctype(){using var t=new StringReader("<r/>");return opt.ValidateInternalDtd(t);}
  public async Task<int> SuspendedSubset(){using var t=new Yielding(Decl);using var input=new ParserInput(t,bufferSize:12);var p=new InternalSubsetReader(input);var m=await p.ReadModelAsync(retainEntityValueReferences:true);p.RequireDeclaredEntityValueReferences();return m.Attributes[("r","a")].DefaultValue!.Length+m.Elements.Count;}
  public string? PublicIdClean()=>PublicIdNormalization.Normalize("clean public id");
  public string? PublicIdDirty()=>PublicIdNormalization.Normalize("  trim  and\r\ncollapse  ");
 public void Check(){var v=MixedAndReferences();if(v.Validity!=XmlDtdValidity.Valid||!v.IsComplete||!v.ReachedEndOfFile||v.ElementContentWhitespace.Count!=1||v.ElementContentWhitespace[0].Value!=" "||!v.IsElementContentWhitespaceComplete)throw new Exception("mixed "+v.Rule);if(NoDoctype().Validity!=XmlDtdValidity.Incomplete||SuspendedSubset().GetAwaiter().GetResult()!=4||PublicIdDirty()!="trim and collapse"||!ReferenceEquals("clean public id",PublicIdClean()))throw new Exception("controls");}
 sealed class Yielding(string text):StringReader(text){public override async ValueTask<int> ReadAsync(Memory<char> b,CancellationToken token=default){await Task.Yield();token.ThrowIfCancellationRequested();return base.Read(b.Span);}}
}