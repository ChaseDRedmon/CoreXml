using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text.Xml.SourceGeneration;

// Compiler host only: never load or execute any Core or an emitted consumer.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
if (args.Length != 6)
    throw new ArgumentException("CURRENT_CORE HISTORICAL_CORE INTERMEDIATE_CORE REF_DIRECTORY CURRENT_GENERATOR NEW_REPORT_DIRECTORY");
string current = Path.GetFullPath(args[0]), historical = Path.GetFullPath(args[1]), intermediate = Path.GetFullPath(args[2]);
string referenceDirectory = Path.GetFullPath(args[3]), generator = Path.GetFullPath(args[4]);
string report = Path.GetFullPath(args[5]);
if (Directory.Exists(report) || File.Exists(report)) throw new IOException("Report path must be new.");
Directory.CreateDirectory(report);
var receipts = new List<object>();
int positives = 0, negatives = 0;
var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
    nullableContextOptions: NullableContextOptions.Enable, deterministic: true);
var framework = Directory.GetFiles(referenceDirectory, "*.dll").Order(StringComparer.Ordinal).ToArray();
if (framework.Length == 0 || framework.Any(p => Path.GetFileName(p) == "System.Text.Xml.dll"))
    throw new InvalidOperationException("Explicit framework references required; Core must not be substituted.");
var frameworkReferences = framework.Select(p => MetadataReference.CreateFromFile(p)).ToArray();
try
{
    var loadedGenerator = typeof(XmlSerializerGenerator).Assembly;
    Require(Hash(loadedGenerator.Location) == Hash(generator), "Loaded generator is not the supplied current generator.");
    var identities = new
    {
        compiler = new[] { typeof(Compilation).Assembly.Location, typeof(CSharpCompilation).Assembly.Location },
        generator = Identity(generator), currentCore = Identity(current), historicalCore = Identity(historical), intermediateCore = Identity(intermediate),
        host = Identity(Assembly.GetExecutingAssembly().Location),
        references = framework.Select(Identity).ToArray(),
        compilerIdentities = new[] { Identity(typeof(Compilation).Assembly.Location), Identity(typeof(CSharpCompilation).Assembly.Location) },
        language = parse.LanguageVersion.ToString(), targetExecution = false
    };
    File.WriteAllText(Path.Combine(report, "inputs.json"), JsonSerializer.Serialize(identities, new JsonSerializerOptions { WriteIndented = true }));
    Require(new[] { Hash(current), Hash(historical), Hash(intermediate) }.Distinct(StringComparer.Ordinal).Count() == 3,
        "Core inputs must differ.");
    VerifyCore("current", current, marker: false, editionContract: true);
    VerifyCore("historical", historical, marker: false, editionContract: false);
    VerifyCore("intermediate", intermediate, marker: true, editionContract: false);
    foreach (var (label, core, capability) in new[] { ("current", current, true), ("historical", historical, false) })
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            Run(label + "-ordinary-" + mode, core, Model("root", "ordinary_name-1"), mode, null);
            foreach (string escaped in new[] { "\\u037F", "\\U00010000" })
            foreach (string mapping in new[] { "root", "property", "field", "attribute" })
            {
                string name = escaped == "\\u037F" ? "\u037F" : "\U00010000";
                string subject = mapping == "root" ? "root" : mapping == "field" ? "field 'Value'" : "property 'Value'";
                string? rejection = capability ? null : $"Type 'Model' is unsupported: {subject} name '{name}' is a valid XML 1.0 Fifth Edition NCName but is not supported by the native XML backend";
                Run(label + "-" + mapping + "-" + escaped[1..] + "-" + mode, core, Model(mapping, escaped), mode, rejection);
            }
        }
    }
    // Mixed-reference witness: model PE bound to genuine historical Core, imported
    // into a current-Core compilation. No two same-identity Core DLLs in one reference set.
    string oldModel = "using System.Text.Xml.Serialization; [XmlRoot(\"ordinary_name-1\")] public class OldModel { [XmlElement(\"value\")] public int Value { get; set; } }";
    var oldCompilation = Compile("OldModels", oldModel, historical);
    string oldPath = Path.Combine(report, "OldModels.dll");
    File.WriteAllText(Path.Combine(report, "OldModels.cs"), oldModel);
    var oldEmit = oldCompilation.Emit(oldPath);
    var oldReceipt = new
    {
        name = "historical-model-pe", input = Identity(historical), sourceSha256 = HashText(oldModel),
        output = oldEmit.Success ? Identity(oldPath) : null, success = oldEmit.Success,
        diagnostics = oldEmit.Diagnostics.Select(d => d.ToString()).ToArray()
    };
    File.WriteAllText(Path.Combine(report, "OldModels.receipt.json"), JsonSerializer.Serialize(oldReceipt, new JsonSerializerOptions { WriteIndented = true }));
    Require(oldEmit.Success, string.Join("\n", oldEmit.Diagnostics));
    receipts.Add(oldReceipt);
    foreach (string mode in new[] { "Default", "Metadata" })
        Run("mixed-old-model-current-core-" + mode, current, "", mode, null, oldPath, "OldModel");
    // Preserve the original 39 receipts above. Explicit edition settings additionally
    // exercise genuine current and historical capability, not a source-side fake Core.
    foreach (string mode in new[] { "Default", "Metadata" })
    foreach (string edition in new[] { "Fourth", "Fifth" })
    {
        Run("current-edition-" + edition + "-" + mode, current, Model("root", "ordinary_name-1"), mode, null, edition: edition);
        Run("historical-edition-" + edition + "-" + mode, historical, Model("root", "ordinary_name-1"), mode,
            "Context 'Context' cannot emit XmlEdition with the expected globally bound Core enum and properties.",
            edition: edition, rejectionId: "STXG001");
    }
    // Append only: retain all original 47 case identities, order and PE/diagnostic oracles.
    foreach (string mode in new[] { "Default", "Metadata" })
    {
        Run("intermediate-ordinary-" + mode, intermediate, Model("root", "ordinary_name-1"), mode, null);
        foreach (string escaped in new[] { "\\u037F", "\\U00010000" })
        foreach (string mapping in new[] { "root", "property", "field", "attribute" })
            Run("intermediate-" + mapping + "-" + escaped[1..] + "-" + mode, intermediate, Model(mapping, escaped), mode, null);
    }
    foreach (string mode in new[] { "Default", "Metadata" })
    foreach (string edition in new[] { "Fourth", "Fifth" })
        Run("intermediate-edition-" + edition + "-" + mode, intermediate, Model("root", "ordinary_name-1"), mode,
            "Context 'Context' cannot emit XmlEdition with the expected globally bound Core enum and properties.",
            edition: edition, rejectionId: "STXG001");
    Require(receipts.Count == 69 && positives == 44 && negatives == 24, "Wrong matrix receipt counts (plus one model PE).");
    File.WriteAllText(Path.Combine(report, "summary.json"), JsonSerializer.Serialize(new
        { status = "passed", positives, negatives, modelPe = 1, cases = receipts }, new JsonSerializerOptions { WriteIndented = true }));
}
catch (Exception ex)
{
    File.WriteAllText(Path.Combine(report, "failure.txt"), ex.ToString());
    throw;
}

CSharpCompilation Compile(string name, string source, string core, string? modelPe = null)
{
    var references = frameworkReferences.Cast<MetadataReference>().ToList();
    if (modelPe is not null) references.Add(MetadataReference.CreateFromFile(modelPe));
    references.Add(MetadataReference.CreateFromFile(core));
    return CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source, parse)], references, options);
}

void VerifyCore(string label, string core, bool marker, bool editionContract)
{
    var probe = Compile("Identity", "", core);
    var assembly = (IAssemblySymbol)probe.GetAssemblyOrModuleSymbol(probe.References.Last())!;
    var owner = assembly.GetTypeByMetadataName("System.Text.Xml.XmlSerializerOptions")
        ?? throw new InvalidOperationException(label + ": genuine Core options missing.");
    var attribute = assembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlSourceGenerationOptionsAttribute")
        ?? throw new InvalidOperationException(label + ": genuine Core generation attribute missing.");
    Require(owner is { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public } &&
        attribute is { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public }, label + ": genuine Core owners missing.");
    Require(SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, assembly) &&
        SymbolEqualityComparer.Default.Equals(attribute.ContainingAssembly, assembly), label + ": wrong Core owner identity.");
    if (marker)
        VerifyProperty(owner, "UseNativeReader", probe.GetSpecialType(SpecialType.System_Boolean), label);
    else
        Require(owner.GetMembers("UseNativeReader").Length == 0, label + ": unexpected legacy marker.");
    var edition = assembly.GetTypeByMetadataName("System.Text.Xml.Xml10Edition");
    if (!editionContract)
    {
        Require(edition is null && owner.GetMembers("XmlEdition").Length == 0 &&
            attribute.GetMembers("XmlEdition").Length == 0, label + ": unexpected edition contract.");
        return;
    }
    Require(edition is { TypeKind: TypeKind.Enum, DeclaredAccessibility: Accessibility.Public,
        EnumUnderlyingType.SpecialType: SpecialType.System_Int32 } &&
        SymbolEqualityComparer.Default.Equals(edition.ContainingAssembly, assembly), label + ": wrong edition enum.");
    foreach (var (name, value) in new[] { ("Fourth", 4), ("Fifth", 5) })
    {
        var fields = edition!.GetMembers(name);
        Require(fields.Length == 1 && fields[0] is IFieldSymbol
            { DeclaredAccessibility: Accessibility.Public, IsStatic: true, IsConst: true, HasConstantValue: true } field &&
            field.ConstantValue is int actual && actual == value &&
            SymbolEqualityComparer.Default.Equals(field.ContainingType, edition) &&
            SymbolEqualityComparer.Default.Equals(field.Type, edition), label + ": wrong edition value " + name);
    }
    VerifyProperty(owner, "XmlEdition", edition!, label);
    VerifyProperty(attribute, "XmlEdition", edition!, label);
}

void VerifyProperty(INamedTypeSymbol owner, string name, ITypeSymbol type, string label)
{
    var members = owner.GetMembers(name);
    Require(members.Length == 1 && members[0] is IPropertySymbol
        { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsIndexer: false,
          ReturnsByRef: false, ReturnsByRefReadonly: false, Parameters.Length: 0,
          GetMethod: { MethodKind: MethodKind.PropertyGet, DeclaredAccessibility: Accessibility.Public,
              IsStatic: false, Parameters.Length: 0, ReturnsByRef: false, ReturnsByRefReadonly: false } getter,
          SetMethod: { MethodKind: MethodKind.PropertySet, DeclaredAccessibility: Accessibility.Public,
              IsStatic: false, IsInitOnly: false, ReturnsVoid: true, Parameters.Length: 1 } setter } property &&
        SymbolEqualityComparer.Default.Equals(property.ContainingType, owner) &&
        SymbolEqualityComparer.Default.Equals(property.Type, type) &&
        SymbolEqualityComparer.Default.Equals(getter.ContainingType, owner) &&
        SymbolEqualityComparer.Default.Equals(getter.ReturnType, type) &&
        SymbolEqualityComparer.Default.Equals(setter.ContainingType, owner) &&
        setter.Parameters[0].RefKind == RefKind.None &&
        SymbolEqualityComparer.Default.Equals(setter.Parameters[0].Type, type), label + ": wrong property shape " + name);
}

void Run(string name, string core, string model, string mode, string? rejection, string? modelPe = null, string type = "Model",
    string? edition = null, string rejectionId = "STXG002")
{
    string editionArgument = edition is null ? "" : ", XmlEdition=global::System.Text.Xml.Xml10Edition." + edition;
    string source = "using System.Text.Xml.Serialization; " + model +
        $" [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.{mode}{editionArgument})] [XmlSerializable(typeof({type}))] public partial class Context : XmlSerializerContext {{ }}";
    string directory = Path.Combine(report, name);
    Directory.CreateDirectory(directory);
    File.WriteAllText(Path.Combine(directory, "input.cs"), source);
    var input = Compile(name, source, core, modelPe);
    GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
    driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var driverDiagnostics);
    var run = driver.GetRunResult();
    var result = run.Results.Single();
    foreach (var generated in result.GeneratedSources)
        File.WriteAllText(Path.Combine(directory, generated.HintName), generated.SourceText.ToString());
    using var pe = new MemoryStream();
    var emitted = output.Emit(pe);
    var evidence = new
    {
        name, mode, core = Identity(core), modelPe = modelPe is null ? null : Identity(modelPe),
        sourceSha256 = HashText(source), generated = result.GeneratedSources.Select(g => new { g.HintName, sha256 = HashText(g.SourceText.ToString()) }).ToArray(),
        generatorDiagnostics = run.Diagnostics.Select(d => d.ToString()).ToArray(),
        driverDiagnostics = driverDiagnostics.Select(d => d.ToString()).ToArray(),
        compilerDiagnostics = output.GetDiagnostics().Select(d => d.ToString()).ToArray(),
        emitDiagnostics = emitted.Diagnostics.Select(d => d.ToString()).ToArray(),
        exception = result.Exception?.ToString(), emitSuccess = emitted.Success, peBytes = pe.Length,
        peSha256 = pe.Length == 0 ? null : Convert.ToHexString(SHA256.HashData(pe.ToArray()))
    };
    File.WriteAllText(Path.Combine(directory, "receipt.json"), JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
    Require(result.Exception is null, name + ": generator exception");
    Require(!run.Diagnostics.Concat(driverDiagnostics).Concat(output.GetDiagnostics()).Concat(emitted.Diagnostics).Any(d => d.Id == "CS8785"), name + ": CS8785");
    if (rejection is null)
    {
        Require(run.Diagnostics.Length == 0 && driverDiagnostics.Length == 0, name + ": generator diagnostics");
        Require(result.GeneratedSources.Length > 0 && emitted.Success && pe.Length > 0, name + ": expected emit success");
        if (name.StartsWith("current-ordinary-", StringComparison.Ordinal))
        {
            string generated = string.Join("\n", result.GeneratedSources.Select(g => g.SourceText.ToString()));
            bool direct = generated.Contains("static (global::System.Text.Xml.Utf8XmlWriter writer, global::Model value) =>", StringComparison.Ordinal);
            Require(direct == (mode == "Default"), name + ": wrong Default/Metadata direct-handler contrast");
        }
        if (edition is not null)
        {
            string generated = string.Join("\n", result.GeneratedSources.Select(g => g.SourceText.ToString()));
            Require(generated.Contains("XmlEdition = global::System.Text.Xml.Xml10Edition." + edition, StringComparison.Ordinal),
                name + ": missing explicit edition assignment");
        }
        else
        {
            string generated = string.Join("\n", result.GeneratedSources.Select(g => g.SourceText.ToString()));
            Require(!generated.Contains("XmlEdition", StringComparison.Ordinal), name + ": omitted edition emitted an assignment");
        }
        File.WriteAllBytes(Path.Combine(directory, "consumer.dll"), pe.ToArray());
        positives++;
    }
    else
    {
        Require(run.Diagnostics.Length == 1, name + ": expected one diagnostic");
        var diagnostic = run.Diagnostics.Single();
        Require(diagnostic.Id == rejectionId && diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Descriptor.Category == "System.Text.Xml" && diagnostic.GetMessage() == rejection, name + ": wrong rejection");
        Require(result.GeneratedSources.Length == 0 && !emitted.Success && pe.Length == 0, name + ": rejected contract emitted");
        negatives++;
    }
    receipts.Add(evidence);
}

static string Model(string mapping, string name) => mapping switch
{
    "root" => $"[XmlRoot(\"{name}\")] public sealed class Model {{ [XmlElement(\"value\")] public int Value {{ get; set; }} }}",
    "property" => $"public class Model {{ [XmlElement(\"{name}\")] public int Value {{ get; set; }} }}",
    "field" => $"public class Model {{ [XmlElement(\"{name}\")] public int Value; }}",
    "attribute" => $"public class Model {{ [XmlAttribute(\"{name}\")] public int Value {{ get; set; }} }}",
    _ => throw new ArgumentOutOfRangeException(nameof(mapping))
};
static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
static string HashText(string text) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
static object Identity(string path) => new { path = Path.GetFullPath(path), sha256 = Hash(path), assembly = AssemblyName.GetAssemblyName(path).FullName };
