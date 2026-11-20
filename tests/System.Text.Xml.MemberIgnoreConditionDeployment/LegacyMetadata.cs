using System;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;using S=System.Text.Xml.XmlSerializer;
public class LegacyMemberOwner{public int Value;}
public static class LegacyMemberConsumer
{
 public static int Entries;
 public static int Run(){Entries=0;int checks=0;void Check(bool b){checks++;if(!b)throw new Exception("old metadata ABI");}
 var old11=new XmlPropertyInfo("v",typeof(int),o=>((LegacyMemberOwner)o).Value,(o,v)=>((LegacyMemberOwner)o).Value=(int)v!,XmlMemberKind.Element,"",false,0,null,false,false);
 var old8=XmlPropertyInfo.Create<int>("v",o=>((LegacyMemberOwner)o).Value,(o,v)=>((LegacyMemberOwner)o).Value=v,XmlMemberKind.Element,"",false,0,null);
 var info11=new XmlTypeInfo<LegacyMemberOwner>("old",()=>new(),new[]{old11});var info8=new XmlTypeInfo<LegacyMemberOwner>("old",()=>new(),new[]{old8});
 Entries++;Check(S.Serialize(new LegacyMemberOwner(),new XmlSerializerOptions(),info11)=="<old><v>0</v></old>");
 Entries++;Check(S.Serialize(new LegacyMemberOwner(),new XmlSerializerOptions{DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault},info8)=="<old />");
 Entries++;Check(S.Deserialize("<old><v>7</v></old>",new XmlSerializerOptions(),info11)!.Value==7);
 Check(!old11.IsGetNullable&&!old11.IsSetNullable&&old8.ShouldSerialize is null);return checks;}
}
