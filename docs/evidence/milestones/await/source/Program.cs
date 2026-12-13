// Read-only ConfigureAwait classification against the two SDK reference packs.
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

if (args.Length != 2) throw new ArgumentException("Supply the source root and .NET packs directory.");
string packs = Path.GetFullPath(args[1]);
Directory.SetCurrentDirectory(args[0]);
Console.WriteLine("target,file,line,column,receiver,parameter,argument");
foreach (string version in new[] { "10.0.8", "11.0.1" })
{
    string tfm = "net" + version[..4];
    string Pack(string name) => Path.Combine(packs, name + ".Ref", version, "ref", tfm);
    var refs = Directory.GetFiles(Pack("Microsoft.NETCore.App"), "*.dll")
        .Select(file => (MetadataReference)MetadataReference.CreateFromFile(file)).ToList();
    var options = new CSharpParseOptions(LanguageVersion.Latest);
    foreach (string project in new[] { "System.Text.Xml", "System.Net.Http.Xml", "System.Text.Xml.AspNetCore",
                                       "System.Text.Xml.Compression", "System.Text.Xml.Json" })
    {
        string path = "src/" + project;
        if (!Directory.Exists(path) || (project.EndsWith(".Compression") && tfm != "net11.0") ||
            (project.EndsWith(".Json") && tfm != "net10.0")) continue;
        var sources = Directory.GetFiles(path, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal) && !f.Contains("/Internal/Conformance/", StringComparison.Ordinal))
            .Where(f => !f.EndsWith(tfm == "net11.0" ? ".net10.cs" : ".net11.cs", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), options, f)).ToList();
        const string globals = """
            global using System;
            global using System.Collections.Generic;
            global using System.IO;
            global using System.Linq;
            global using System.Net.Http;
            global using System.Threading;
            global using System.Threading.Tasks;
            """;
        sources.Add(CSharpSyntaxTree.ParseText(globals, options));
        var xml = System.Xml.Linq.XDocument.Load(Path.Combine(path, project + ".csproj"));
        foreach (var friend in xml.Descendants("InternalsVisibleTo"))
            sources.Add(CSharpSyntaxTree.ParseText(
                $"[assembly:System.Runtime.CompilerServices.InternalsVisibleTo(\"{friend.Attribute("Include")!.Value}\")]", options));
        var local = new List<MetadataReference>(refs);
        if (project.EndsWith(".AspNetCore"))
            local.AddRange(Directory.GetFiles(Pack("Microsoft.AspNetCore.App"), "*.dll")
                .Select(file => MetadataReference.CreateFromFile(file)));
        var compilation = CSharpCompilation.Create(project, sources, local,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        if (project == "System.Text.Xml")
        {
            refs.Add(compilation.ToMetadataReference());
            var helper = compilation.GetTypeByMetadataName("System.Text.Xml.Internal.PipeStreamingHelper")!;
            foreach (string method in new[] { "FlushFinalAsync", "FlushChunkAsync", "WriteLargeBase64StreamingAsync" })
            {
                var symbol = helper.GetMembers(method).OfType<IMethodSymbol>().Single();
                if (symbol.ReturnType.Name != "ValueTask") throw new InvalidOperationException(method);
            }
        }
        foreach (var d in compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error))
            throw new InvalidOperationException(d.ToString());
        foreach (var tree in sources)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait" } access) continue;
                var arg = call.ArgumentList.Arguments.Single().Expression;
                var site = arg.GetLocation().GetLineSpan().StartLinePosition;
                if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol method)
                    throw new InvalidOperationException($"{tree.FilePath}:{site.Line+1}: {access.Expression}");
                var receiver = (ITypeSymbol?)method.ReceiverType ?? throw new InvalidOperationException();
                string type = receiver.OriginalDefinition.MetadataName;
                if (receiver.ContainingNamespace.ToDisplayString() is not (
                        "System.Threading.Tasks" or "System" or "System.Collections.Generic"))
                    throw new InvalidOperationException(receiver.ToString());
                Console.WriteLine($"{tfm},{tree.FilePath},{site.Line+1},{site.Character+1},{type},{method.Parameters.Single().Type.Name},{arg}");
            }
        }
    }
}
