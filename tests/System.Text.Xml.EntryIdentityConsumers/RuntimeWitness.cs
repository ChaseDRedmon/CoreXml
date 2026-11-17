extern alias core;
#if METADATA_MODEL
extern alias model;
using Model = model::MetadataModels.External;
#endif
using System;
using System.IO;
using System.Security.Cryptography;
using System.Xml.Linq;
using S = core::System.Text.Xml.XmlSerializer;

if (args.Length != 3) return 2;
string loadedPath = typeof(S).Assembly.Location;
string loadedSha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(loadedPath)));
if (loadedSha256 != args[0] || typeof(S).Assembly.GetName().Name != args[2]) return 3;
bool configured = bool.Parse(args[1]);
var context = new Context();
if (!context.Options.IsReadOnly || !ReferenceEquals(context.Options.TypeInfoResolver, context) ||
    !ReferenceEquals(context.Entry, context.GetTypeInfo(typeof(Model)))) return 4;
if (context.Options.MaxDepth != (configured ? 23 : 64) || context.Options.WriteIndented != configured ||
    context.Options.PropertyNameCaseInsensitive != configured) return 5;
string name = context.Entry.RootName.Name;
string member = configured ? "value" : "Value";
var value = S.Deserialize<Model>($"<{name}><{member}>17</{member}></{name}>", context);
if (value is null || value.Value != 17) return 6;
string xml = S.Serialize(new Model { Value = 23 }, context);
var root = XDocument.Parse(xml).Root;
if (root?.Name.LocalName != name || root.Element("Value")?.Value != "23") return 7;
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { loadedPath, loadedSha256,
    runtime = Environment.Version.ToString(), assembly = typeof(S).Assembly.GetName().Name,
    modelAssembly = typeof(Model).Assembly.GetName().Name, read = value.Value, write = 23,
    maxDepth = context.Options.MaxDepth, indented = context.Options.WriteIndented,
    insensitive = context.Options.PropertyNameCaseInsensitive, frozen = context.Options.IsReadOnly }));
return 0;
