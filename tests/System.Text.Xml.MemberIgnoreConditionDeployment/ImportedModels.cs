using System.Text.Xml.Serialization;
namespace ImportedMemberPolicy;
[XmlRoot("imported")]public class Owner{[XmlIgnore(Condition=XmlIgnoreCondition.Never)]public string? Retained{get;set;}[XmlIgnore(Condition=XmlIgnoreCondition.WhenWritingDefault)]public int Omitted{get;set;}[XmlIgnore]public object Hidden=>throw new System.Exception("excluded imported");}
