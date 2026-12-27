using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using CoreXml.Serialization;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class WarningConsumerBindingTests
{
    [Test]
    public void Negative_consumer_binds_each_public_serializer_overload_and_genuine_reflection_acquisition()
    {
        using var input = typeof(WarningConsumerBindingTests).Assembly.GetManifestResourceStream("WarningConsumers.Negative.cs")!;
        using var reader = new StreamReader(input);
        var tree = CSharpSyntaxTree.ParseText(reader.ReadToEnd(), new CSharpParseOptions(LanguageVersion.CSharp14));
        var compilation = CSharpCompilation.Create("WarningBindings", [tree],
            CoreXml.TestSupport.RoslynTestReferences.Full,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        var model = compilation.GetSemanticModel(tree);
        var serializer = compilation.GetTypeByMetadataName("CoreXml.XmlSerializer")!;
        var reflection = compilation.GetTypeByMetadataName("CoreXml.Serialization.Metadata.ReflectionXmlTypeInfoResolver")!;
        var root = tree.GetRoot();
        var declared = serializer.GetMembers().OfType<IMethodSymbol>()
            .Where(m => m.DeclaredAccessibility == Accessibility.Public && m.IsStatic && m.MethodKind == MethodKind.Ordinary)
            .Select(m => m.GetDocumentationCommentId()!).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var bound = root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select(n => model.GetSymbolInfo(n).Symbol).OfType<IMethodSymbol>()
            .Where(m => SymbolEqualityComparer.Default.Equals(m.ContainingType, serializer))
            .Select(m => m.OriginalDefinition.GetDocumentationCommentId()!).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        declared.Length.ShouldBe(142);
        bound.ShouldBe(declared); // Exact equality also rejects duplicate/omitted overloads.
        bound.Distinct(StringComparer.Ordinal).Count().ShouldBe(142);
        root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .Select(n => model.GetSymbolInfo(n).Symbol).OfType<IMethodSymbol>()
            .Count(m => m.MethodKind == MethodKind.Constructor && SymbolEqualityComparer.Default.Equals(m.ContainingType, reflection)).ShouldBe(3);
        root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Select(n => model.GetSymbolInfo(n).Symbol).OfType<IPropertySymbol>()
            .Count(p => string.Equals(p.Name, "Instance", StringComparison.Ordinal) && SymbolEqualityComparer.Default.Equals(p.ContainingType, reflection)).ShouldBe(3);

        var expected = JsonNode.Parse(ReadResource("WarningConsumers.expected.json"))!;
        var policy = JsonNode.Parse(ReadResource("WarningConsumers.route-policy.json"))!;
        var sourceTree = ParseResource("WarningConsumers.XmlSerializer.cs");
        var resolverRoot = ParseResource("WarningConsumers.ReflectionXmlTypeInfoResolver.cs").GetRoot();
        var partialTrees = new[] { "AsyncRead", "AsyncEnumerable", "AsyncWrite", "AsyncStreamWrite", "AsyncStreamRead", "AsyncSequenceWrite", "AsyncSequenceRead", "Capabilities", "Nodes", "Read", "RootOverride", "Sequence" }
            .Select(n => ParseResource("WarningConsumers.XmlSerializer." + n + ".cs")).ToArray();
        var source = new RouteSource(compilation, new[] { sourceTree }.Concat(partialTrees).ToArray());
        AssertInventory(policy, expected, root, model, serializer, reflection, source, resolverRoot);

        void Reject(string invariant, Action<JsonNode> mutate)
        {
            var changed = policy.DeepClone();
            mutate(changed);
            var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() =>
                AssertInventory(changed, expected, root, model, serializer, reflection, source, resolverRoot));
            error.Message.ShouldStartWith(invariant + ":",Shouldly.Case.Sensitive);
        }

        Reject("coverage", n => n["serializerRoutes"]!.AsArray().RemoveAt(0));
        Reject("coverage", n => n["serializerRoutes"]!.AsArray().Add(n["serializerRoutes"]![0]!.DeepClone()));
        Reject("coverage", n => n["serializerRoutes"]![0]!["consumerCase"] = "unknown");
        Reject("signature", n => n["serializerRoutes"]![0]!["signature"] = "not the bound signature");
        Reject("policy", n => n["serializerRoutes"]![0]!["policy"] = new JsonArray("RequiresUnreferencedCode"));
        Reject("entry", n => n["serializerRoutes"]![0]!["entry"] = "XmlSerializer.cs:ImpossibleForwarder()");
        Reject("chain", n => n["serializerRoutes"]![0]!["chain"]![0]!["forward"] = "ImpossibleForwarder()");
        Reject("chain", n => n["serializerRoutes"]![0]!["chain"]![1]!["anchors"]![2] =
            "ReadRoot(reader,inputType,options)");
        Reject("chain", n => n["serializerRoutes"]![0]!["chain"]![1]!["anchors"]!.AsArray().RemoveAt(1));
        Reject("identity", n => n["serializerRoutes"]![42]!["docId"] = "M:Wrong");
        Reject("chain", n => n["serializerRoutes"]![43]!["chain"]!.AsArray().RemoveAt(2));
        Reject("chain", n => n["serializerRoutes"]![45]!["chain"]![0]!["anchors"]![0] =
            ((string)n["serializerRoutes"]![45]!["chain"]![0]!["anchors"]![0]!).Replace(
                "PrepareAsyncWrite(typeof(T),options,typeInfo)", "PrepareAsyncWrite(typeof(T),options,null)"));
        Reject("pattern", n => n["reflectionAcquisitions"]![4]!["pattern"] =
            "new ReflectionXmlTypeInfoResolver().GetTypeInfo(type)");
        Reject("policy", n => n["reflectionAcquisitions"]![1]!["policy"] = new JsonArray("RequiresUnreferencedCode"));

        // Swap two real same-name overload calls without changing the old 42-identity multiset.
        var first = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => string.Equals(m.Identifier.ValueText, "Route00", StringComparison.Ordinal))
            .DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        var second = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => string.Equals(m.Identifier.ValueText, "Route01", StringComparison.Ordinal))
            .DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        var swapped = tree.WithRootAndOptions(root.ReplaceNodes(new[] { first, second },
            (node, _) => node == first ? second.WithTriviaFrom(first) : first.WithTriviaFrom(second)), tree.Options);
        var swappedCompilation = compilation.ReplaceSyntaxTree(tree, swapped);
        var identityError = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AssertInventory(policy, expected, swapped.GetRoot(),
            swappedCompilation.GetSemanticModel(swapped), swappedCompilation.GetTypeByMetadataName(serializer.ToDisplayString())!,
            swappedCompilation.GetTypeByMetadataName(reflection.ToDisplayString())!, source, resolverRoot));
        identityError.Message.ShouldStartWith("identity:",Shouldly.Case.Sensitive);

        // Source-side mutations must fail the same route-local chain invariant, not merely JSON equality.
        var prepare = sourceTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(m => string.Equals(MethodKey(m), "Serialize(object?,Type,XmlSerializerOptions?)", StringComparison.Ordinal))
            .DescendantNodes().OfType<ExpressionStatementSyntax>().Single(s => string.Equals(Tokens(s), "options=Prepare(options);", StringComparison.Ordinal));
        var withoutPrepare = sourceTree.WithRootAndOptions(sourceTree.GetRoot().RemoveNode(prepare,
            SyntaxRemoveOptions.KeepNoTrivia)!, sourceTree.Options);
        var prepareError = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AssertInventory(policy, expected, root, model,
            serializer, reflection, new RouteSource(compilation, new[] { withoutPrepare }.Concat(partialTrees).ToArray()), resolverRoot));
        prepareError.Message.ShouldStartWith("chain:",Shouldly.Case.Sensitive);
        var write = prepare.Ancestors().OfType<MethodDeclarationSyntax>().Single()
            .DescendantNodes().OfType<InvocationExpressionSyntax>().Single(i =>
                i.Expression is IdentifierNameSyntax { Identifier.ValueText: "WriteRoot" });
        var wrongEngine = sourceTree.WithRootAndOptions(sourceTree.GetRoot().ReplaceNode(write,
            SyntaxFactory.ParseExpression("ReadRoot(null!, inputType, options)").WithTriviaFrom(write)), sourceTree.Options);
        var engineError = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AssertInventory(policy, expected, root, model,
            serializer, reflection, new RouteSource(compilation, new[] { wrongEngine }.Concat(partialTrees).ToArray()), resolverRoot));
        engineError.Message.ShouldStartWith("chain:",Shouldly.Case.Sensitive);
        var forward = sourceTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(m => string.Equals(MethodKey(m), "Serialize<T>(T,XmlSerializerOptions?)", StringComparison.Ordinal)).ExpressionBody!.Expression;
        var wrongForward = sourceTree.WithRootAndOptions(sourceTree.GetRoot().ReplaceNode(forward,
            SyntaxFactory.ParseExpression("Serialize(value, options, (XmlTypeInfo<T>)null!)").WithTriviaFrom(forward)), sourceTree.Options);
        var forwardError = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AssertInventory(policy, expected, root, model,
            serializer, reflection, new RouteSource(compilation, new[] { wrongForward }.Concat(partialTrees).ToArray()), resolverRoot));
        forwardError.Message.ShouldStartWith("chain:",Shouldly.Case.Sensitive);

        foreach (var (index, before, after) in new[] {
            (0, "Prepare(options)", "Prepare(null)"),
            (0, "combined?.ToString() ?? single ?? string.Empty", "single ?? string.Empty"),
            (0, "value.Length > options.MaxCharactersInDocument - length", "value.Length > options.MaxCharactersInDocument"),
            (0, "options.CreatePublicByteReader(xml)", "options.CreateCandidateReader(xml)"),
            (1, "options.CreatePublicByteReader(input)", "options.CreateCandidateReader(input)"),
            (2, "CanWriteFlatCandidate(info, options, out int maxAttributes)",
                "CanWriteFlatCandidate(info, DefaultOptions, out int maxAttributes)"),
            (0, "((DepthLimitedXmlReader)reader).ReadAsync(cancellationToken)",
                "((DepthLimitedXmlReader)reader).ReadAsync(CancellationToken.None)"),
            (1, "return MoveCore();", "return default;"),
            (1, "ReadAsyncScalar(reader, type, options, token)", "ReadAsyncScalar(reader, typeof(string), options, token)"),
            (2, "PrepareAsyncWrite(typeof(T), options, typeInfo)", "PrepareAsyncWrite(typeof(T), options, null)"),
            (2, "CoreUtf8XmlWriter.CreateAsyncStage(stage, options)",
                "CoreUtf8XmlWriter.CreateAsyncStage(stage, DefaultOptions)"),
            (2, "CoreUtf8XmlWriter.CreateAsyncStage(stage, options)",
                "CoreUtf8XmlWriter.CreateAsyncStage(null!, options)"),
            (2, "new Utf8XmlStreamWriter.Stage(CoreUtf8XmlWriter.AsyncPendingTagBudget + 4096)",
                "new Utf8XmlStreamWriter.Stage(4096)"),
            (2, "writer!.WriteStringSegment(text, index, count)", "writer!.WriteStringSegment(text, 0, count)"),
            (2, "stage!.Reset();", "token.ThrowIfCancellationRequested();"),
            (2, "stage.WrittenMemory.Slice(offset, count)", "stage.WrittenMemory.Slice(offset)"),
            (2, "destination.WriteAsync(stage.WrittenMemory.Slice(offset, count), token)",
                "destination.WriteAsync(stage.WrittenMemory.Slice(offset, count), CancellationToken.None)"),
            (2, "destination.WriteAsync(stage.WrittenMemory.Slice(offset, count), token)",
                "Stream.Null.WriteAsync(stage.WrittenMemory.Slice(offset, count), token)"),
            (2, "destination.FlushAsync(token)", "destination.FlushAsync(CancellationToken.None)"),
            (0, "reader.GetValueAsync().ConfigureAwait(ConfigureAwaitOptions.None)",
                "reader.GetValueAsync().ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext)"),
            (2, "destination.FlushAsync(token).ConfigureAwait(ConfigureAwaitOptions.None)",
                "destination.FlushAsync(token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing)"),
            (2, "VerifyAsyncMetadataBounds(info.RootName.Name, info.RootName.Namespace);",
                "VerifyAsyncMetadataBounds(info.RootName.Name, string.Empty);") })
        {
            var original = partialTrees[index];
            (original.GetText().ToString().Split(before, StringSplitOptions.None).Length - 1).ShouldBe(1);
            var changed = CSharpSyntaxTree.ParseText(original.GetText().ToString().Replace(before, after),
                (CSharpParseOptions)original.Options, original.FilePath);
            var mutated = partialTrees.Select((t, i) => i == index ? changed : t);
            var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AssertInventory(policy, expected, root, model,
                serializer, reflection, new RouteSource(compilation, new[] { sourceTree }.Concat(mutated).ToArray()), resolverRoot));
            error.Message.ShouldStartWith("chain:",Shouldly.Case.Sensitive);
        }
        // Bind a harmless source-only same-name method, then require semantic rejection before token comparison.
        var readTree = partialTrees[0];
        var readRoot = readTree.GetRoot();
        var readClass = readRoot.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(c => string.Equals(c.Identifier.ValueText, "XmlSerializer", StringComparison.Ordinal));
        var readNode = readClass.Members.OfType<MethodDeclarationSyntax>()
            .Single(m => string.Equals(m.Identifier.ValueText, "ReadAsyncNode", StringComparison.Ordinal)).ExpressionBody!.Expression;
        var fakeClass = SyntaxFactory.ParseMemberDeclaration(
            "private sealed class FakeAsyncReader { public ValueTask<bool> ReadAsync(CancellationToken token) => default; }")!;
        var fakeRoot = readRoot.ReplaceNode(readClass, readClass.ReplaceNode(readNode,
            SyntaxFactory.ParseExpression("((FakeAsyncReader)(object)reader).ReadAsync(cancellationToken)"))
            .AddMembers(fakeClass));
        var fakeTree = readTree.WithRootAndOptions(fakeRoot, readTree.Options);
        var fakeSource = new RouteSource(compilation, new[] { sourceTree }
            .Concat(partialTrees.Select((t, i) => i == 0 ? fakeTree : t)).ToArray());
        var fakeCall = fakeTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(m => string.Equals(m.Identifier.ValueText, "ReadAsyncNode", StringComparison.Ordinal))
            .DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        var fakeSymbol = fakeSource.GetModel(fakeCall).GetSymbolInfo(fakeCall).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
        fakeSymbol.ContainingType.ToDisplayString().ShouldBe("CoreXml.XmlSerializer.FakeAsyncReader");
        fakeSymbol.Name.ShouldBe("ReadAsync");
        fakeSymbol.Parameters.ShouldHaveSingleItem().Type.ToDisplayString().ShouldBe("System.Threading.CancellationToken");
        fakeSymbol.ReturnType.ToDisplayString().ShouldBe("System.Threading.Tasks.ValueTask<bool>");
        fakeSymbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == fakeTree).ShouldBeTrue();
        var fakeError = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AssertInventory(policy, expected, root, model,
            serializer, reflection, fakeSource, resolverRoot));
        fakeError.Message.ShouldStartWith("chain: unbound or lookalike call:",Shouldly.Case.Sensitive);

        // A real same-signature factory must bind to the fake source owner, then reject semantically.
        var writeTree = partialTrees[2];
        var writeRoot = writeTree.GetRoot();
        var writeClass = writeRoot.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(c => string.Equals(c.Identifier.ValueText, "XmlSerializer", StringComparison.Ordinal));
        var stageFactory = writeClass.Members.OfType<MethodDeclarationSyntax>()
            .Single(m => string.Equals(m.Identifier.ValueText, "WriteFlatRootAsync", StringComparison.Ordinal))
            .DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Single(c => string.Equals(c.Expression.ToString(), "CoreUtf8XmlWriter.CreateAsyncStage", StringComparison.Ordinal));
        var fakeFactory = SyntaxFactory.ParseMemberDeclaration(
            "private static class FakeAsyncStageFactory { internal static CoreUtf8XmlWriter CreateAsyncStage(" +
            "System.Buffers.IBufferWriter<byte> sink, XmlSerializerOptions options) => default!; }")!;
        var fakeStageTree = writeTree.WithRootAndOptions(writeRoot.ReplaceNode(writeClass,
            writeClass.ReplaceNode(stageFactory, SyntaxFactory.ParseExpression(
                "FakeAsyncStageFactory.CreateAsyncStage(stage, options)")).AddMembers(fakeFactory)), writeTree.Options);
        var fakeStageSource = new RouteSource(compilation, new[] { sourceTree }
            .Concat(partialTrees.Select((t, i) => i == 2 ? fakeStageTree : t)).ToArray());
        var fakeStageCall = fakeStageTree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Single(c => string.Equals(c.Expression.ToString(), "FakeAsyncStageFactory.CreateAsyncStage", StringComparison.Ordinal));
        var fakeStageSymbol = fakeStageSource.GetModel(fakeStageCall).GetSymbolInfo(fakeStageCall).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
        fakeStageSymbol.ContainingType.ToDisplayString().ShouldBe("CoreXml.XmlSerializer.FakeAsyncStageFactory");
        fakeStageSymbol.Name.ShouldBe("CreateAsyncStage");
        fakeStageSymbol.IsStatic.ShouldBeTrue();
        fakeStageSymbol.Arity.ShouldBe(0);
        fakeStageSymbol.DeclaredAccessibility.ShouldBe(Accessibility.Internal);
        fakeStageSymbol.Parameters.Select(p => p.Type.ToDisplayString()).ToArray().ShouldBe(new[] { "System.Buffers.IBufferWriter<byte>", "CoreXml.XmlSerializerOptions" });
        fakeStageSymbol.Parameters.ShouldAllMatch(p => { p.RefKind.ShouldBe(RefKind.None); p.IsOptional.ShouldBeFalse(); });
        fakeStageSymbol.ReturnType.ToDisplayString().ShouldBe("CoreXml.Internal.Writer.CoreUtf8XmlWriter");
        fakeStageSymbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == fakeStageTree).ShouldBeTrue();
        var fakeStageError = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AssertInventory(policy, expected, root, model,
            serializer, reflection, fakeStageSource, resolverRoot));
        fakeStageError.Message.ShouldStartWith("chain: unbound or lookalike call:",Shouldly.Case.Sensitive);

        // Registration-count selection now excludes generated handlers, not owned writers.
        foreach (var (before, after) in new[] {
            ("registration.Value.Type == runtimeType", "registration.Value.Type != runtimeType"),
            ("FindDerivedContract(rootInfo, value.GetType())", "FindDerivedContract(rootInfo, type)"),
            ("options.Converters.Count == 0", "options.Converters.Count != 0"),
            ("VerifySelectedEditionName(name.Name, options)", "VerifySelectedEditionName(name.Name, DefaultOptions)") })
        {
            (sourceTree.GetText().ToString().Split(before, StringSplitOptions.None).Length - 1).ShouldBe(1);
            var changed = CSharpSyntaxTree.ParseText(sourceTree.GetText().ToString().Replace(before, after),
                (CSharpParseOptions)sourceTree.Options, sourceTree.FilePath);
            string.Equals(changed.GetText().ToString(), sourceTree.GetText().ToString(), StringComparison.Ordinal).ShouldBeFalse();
            var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AssertInventory(policy, expected, root, model,
                serializer, reflection, new RouteSource(compilation, new[] { changed }.Concat(partialTrees).ToArray()), resolverRoot));
            error.Message.ShouldStartWith("chain:",Shouldly.Case.Sensitive);
        }
        foreach (var (sink, wrongOutput, expectedSink) in new[] {
            ("Stream", "Stream.Null", "System.IO.Stream"),
            ("TextWriter", "TextWriter.Null", "System.IO.TextWriter"),
            ("IBufferWriter<byte>", "new ArrayBufferWriter<byte>()", "System.Buffers.IBufferWriter<byte>") })
        {
            var writerRoot = sourceTree.GetRoot();
            var helper = writerRoot.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Single(m => string.Equals(MethodKey(m), $"CreateOwnedWriter({sink},XmlSerializerOptions)", StringComparison.Ordinal));
            var factoryCall = (InvocationExpressionSyntax)helper.ExpressionBody!.Expression;
            var wrongSink = sourceTree.WithRootAndOptions(writerRoot.ReplaceNode(factoryCall,
                SyntaxFactory.ParseExpression($"options.CreateCandidateWriter({wrongOutput})").WithTriviaFrom(factoryCall)),
                sourceTree.Options);
            var sinkError = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AssertInventory(policy, expected, root, model,
                serializer, reflection, new RouteSource(compilation, new[] { wrongSink }.Concat(partialTrees).ToArray()), resolverRoot));
            sinkError.Message.ShouldStartWith("chain:",Shouldly.Case.Sensitive);

            var writerClass = helper.Ancestors().OfType<ClassDeclarationSyntax>().Single();
            var fakeWriter = SyntaxFactory.ParseMemberDeclaration(
                $"private sealed class FakeWriterOptions {{ internal CoreXmlWriter CreateCandidateWriter({sink} output) => default!; }}")!;
            var fakeWriterRoot = writerRoot.ReplaceNode(writerClass, writerClass.ReplaceNode(factoryCall,
                SyntaxFactory.ParseExpression("((FakeWriterOptions)(object)options).CreateCandidateWriter(output)"))
                .AddMembers(fakeWriter));
            var fakeWriterTree = sourceTree.WithRootAndOptions(fakeWriterRoot, sourceTree.Options);
            var fakeWriterSource = new RouteSource(compilation, new[] { fakeWriterTree }.Concat(partialTrees).ToArray());
            var fakeWriterCall = fakeWriterTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Single(m => string.Equals(MethodKey(m), $"CreateOwnedWriter({sink},XmlSerializerOptions)", StringComparison.Ordinal))
                .DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
            var fakeWriterSymbol = fakeWriterSource.GetModel(fakeWriterCall).GetSymbolInfo(fakeWriterCall).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
            fakeWriterSymbol.ContainingType.ToDisplayString().ShouldBe("CoreXml.XmlSerializer.FakeWriterOptions");
            fakeWriterSymbol.Name.ShouldBe("CreateCandidateWriter");
            fakeWriterSymbol.IsStatic.ShouldBeFalse();
            fakeWriterSymbol.Arity.ShouldBe(0);
            fakeWriterSymbol.DeclaredAccessibility.ShouldBe(Accessibility.Internal);
            var fakeParameter = fakeWriterSymbol.Parameters.ShouldHaveSingleItem();
            fakeParameter.Type.ToDisplayString().ShouldBe(expectedSink);
            fakeParameter.RefKind.ShouldBe(RefKind.None);
            fakeParameter.IsOptional.ShouldBeFalse();
            fakeWriterSymbol.ReturnType.ToDisplayString().ShouldBe("CoreXml.CoreXmlWriter");
            fakeWriterSymbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == fakeWriterTree).ShouldBeTrue();
            var fakeWriterError = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AssertInventory(policy, expected, root, model,
                serializer, reflection, fakeWriterSource, resolverRoot));
            fakeWriterError.Message.ShouldStartWith("chain: unbound or lookalike call:",Shouldly.Case.Sensitive);
        }
        var missingPartial = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => AssertInventory(policy, expected, root, model,
            serializer, reflection, new RouteSource(compilation, sourceTree), resolverRoot));
        missingPartial.Message.ShouldStartWith("signature:",Shouldly.Case.Sensitive);
    }

    private static void Require(bool condition, string invariant, string detail)
    {
        if (!condition) throw new InvalidDataException(invariant + ": " + detail);
    }

    private static string Tokens(SyntaxNode node) => string.Concat(node.DescendantTokens().Select(t => t.Text));

    private static string MethodKey(MethodDeclarationSyntax method) =>
        method.Identifier.ValueText + (method.TypeParameterList is null ? "" : Tokens(method.TypeParameterList)) +
        "(" + string.Join(",", method.ParameterList.Parameters.Select(p => Tokens(p.Type!))) + ")";

    private static string Header(MethodDeclarationSyntax method) => Tokens(method.WithAttributeLists(default)
        .WithBody(null).WithExpressionBody(null).WithSemicolonToken(default));

    private static string[] WarningPolicy(ISymbol symbol) => symbol.GetAttributes()
        .Where(a => a.AttributeClass?.ToDisplayString() is
            "System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute" or
            "System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute")
        .Select(a => a.AttributeClass!.Name[..^"Attribute".Length]).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static void CheckPolicy(JsonNode row, ISymbol symbol)
    {
        var names = row["policy"]!.AsArray().Select(n => (string)n!).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        bool isContextRoute = row["signature"]?.GetValue<string>().Contains("XmlSerializerContext", StringComparison.Ordinal) == true;
        string[] expected = isContextRoute ? [] : ["RequiresDynamicCode", "RequiresUnreferencedCode"];
        Require(names.SequenceEqual(expected) &&
            names.SequenceEqual(WarningPolicy(symbol)), "policy", (string)row["consumerCase"]!);
    }

    private static void CheckCoverage(JsonArray rows, JsonNode[] expected)
    {
        var names = rows.Select(r => (string)r!["consumerCase"]!).OrderBy(n => n, StringComparer.Ordinal);
        Require(names.SequenceEqual(expected.Select(e => (string)e["case"]!).OrderBy(n => n, StringComparer.Ordinal), StringComparer.Ordinal),
            "coverage", "missing, duplicate or unknown case");
    }

    private static MethodDeclarationSyntax ConsumerAtLine(SyntaxNode root, JsonNode expected)
    {
        int line = (int)expected["line"]! - 1;
        var methods = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(m => m.GetLocation().GetLineSpan().StartLinePosition.Line == line).ToArray();
        Require(methods.Length == 1, "identity", "expected line does not locate one consumer method");
        return methods[0];
    }

    private static void AssertInventory(JsonNode policy, JsonNode expected, SyntaxNode root,
        SemanticModel model, INamedTypeSymbol serializer, INamedTypeSymbol reflection, RouteSource source, SyntaxNode resolverRoot)
    {
        Require((int)policy["schemaVersion"]! == 2, "schema", "unsupported route inventory schema");
        // Retain the original 48 records and append four independent async identities.
        var records = expected["current"]!.AsArray().Select(n => n!).ToArray();
        var serializerRecords = records.Where(n => n["signature"] is not null).ToArray();
        var reflectionRecords = records.Where(n => n["signature"] is null).ToArray();
        Require(serializerRecords.Length == 142 && reflectionRecords.Length == 6, "coverage", "expected partition");
        Require(serializerRecords.Count(r => (int)r["line"]! <= 58) == 42 &&
            serializerRecords.Count(r => (int)r["line"]! > 58 && (int)r["line"]! <= 62 && r["docId"] is not null) == 4 &&
            serializerRecords.Count(r => (int)r["line"]! > 62 && (int)r["line"]! <= 74) == 12 &&
            serializerRecords.Count(r => (int)r["line"]! > 74 && (int)r["line"]! <= 84) == 10 &&
            serializerRecords.Count(r => (int)r["line"]! > 84 && (int)r["line"]! <= 95) == 11 &&
            serializerRecords.Count(r => (int)r["line"]! > 95 && (int)r["line"]! <= 101) == 6 &&
            serializerRecords.Count(r => (int)r["line"]! > 101 && (int)r["line"]! <= 105) == 4 &&
            serializerRecords.Count(r => (int)r["line"]! > 105 && (int)r["line"]! <= 107) == 2 &&
            serializerRecords.Count(r => (int)r["line"]! > 107 && (int)r["line"]! <= 114) == 7 &&
            serializerRecords.Count(r => (int)r["line"]! > 114 && (int)r["line"]! <= 122) == 8 &&
            serializerRecords.Count(r => (int)r["line"]! > 122 && (int)r["line"]! <= 130) == 8 &&
            serializerRecords.Count(r => (int)r["line"]! > 130 && (int)r["line"]! <= 142) == 12 &&
            serializerRecords.Count(r => (int)r["line"]! > 142) == 16,
            "coverage", "retained synchronous subset, four async identities, twelve CoreXmlWriter/CoreXmlReader identities, ten streaming SerializeAsync identities, eleven streaming DeserializeAsync identities, six SerializeAsyncEnumerable identities, four IBufferWriter Serialize identities, two DeserializeUtf8TransportAsync identities, seven DeserializeAsyncEnumerable sequence identities, eight Capabilities identities, eight SerializeToNode identities, twelve RootOverride identities, and sixteen RootOverride buffer/span + ReadOnlySequence identities");
        var sourceIds = source.Methods.Select(m => source.GetModel(m).GetDeclaredSymbol(m)!
            .OriginalDefinition.GetDocumentationCommentId()).OrderBy(id => id, StringComparer.Ordinal);
        var declaredIds = serializer.GetMembers().OfType<IMethodSymbol>()
            .Where(m => m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.MethodKind == MethodKind.Ordinary)
            .Select(m => m.GetDocumentationCommentId()).OrderBy(id => id, StringComparer.Ordinal);
        Require(sourceIds.SequenceEqual(declaredIds, StringComparer.Ordinal), "signature", "complete partial declaration census");
        var routes = policy["serializerRoutes"]!.AsArray();
        var acquisitions = policy["reflectionAcquisitions"]!.AsArray();
        CheckCoverage(routes, serializerRecords);
        CheckCoverage(acquisitions, reflectionRecords);
        foreach (var rowNode in routes)
        {
            var row = rowNode!;
            var record = serializerRecords.Single(e => string.Equals((string)e["case"]!, (string)row["consumerCase"]!, StringComparison.Ordinal));
            Require(string.Equals((string)row["signature"]!, (string)record["signature"]!, StringComparison.Ordinal), "signature", (string)row["consumerCase"]!);
            var parsed = SyntaxFactory.ParseMemberDeclaration((string)row["signature"]! + ";") as MethodDeclarationSyntax;
            Require(parsed is not null && !parsed.ContainsDiagnostics, "signature", "invalid declaration");
            var matches = source.Methods.Where(m => string.Equals(Header(m), Header(parsed!), StringComparison.Ordinal)).ToArray();
            Require(matches.Length == 1, "signature", "signature does not select one source declaration");
            var declaration = matches[0];
            Require(string.Equals((string)row["entry"]!, declaration.SyntaxTree.FilePath + ":" + SpacedKey(declaration), StringComparison.Ordinal),
                "entry", (string)row["consumerCase"]!);
            var consumer = ConsumerAtLine(root, record);
            var calls = consumer.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(n => n.GetLocation().GetLineSpan().StartLinePosition.Line == (int)record["line"]! - 1)
                .Select(n => model.GetSymbolInfo(n).Symbol).OfType<IMethodSymbol>()
                .Where(m => SymbolEqualityComparer.Default.Equals(m.ContainingType, serializer)).ToArray();
            var sourceSymbol = source.GetModel(declaration).GetDeclaredSymbol(declaration);
            if (record["docId"] is not null)
                Require(string.Equals((string)record["sourceFile"]!, declaration.SyntaxTree.FilePath, StringComparison.Ordinal) &&
string.Equals((string)record["docId"]!, (string)row["docId"]!, StringComparison.Ordinal) &&
string.Equals((string)record["docId"]!, sourceSymbol?.OriginalDefinition.GetDocumentationCommentId(), StringComparison.Ordinal),
                    "identity", "independently specified async DocID");
            Require(calls.Length == 1 && sourceSymbol is not null &&
string.Equals(calls[0].OriginalDefinition.GetDocumentationCommentId(), sourceSymbol.OriginalDefinition.GetDocumentationCommentId(), StringComparison.Ordinal),
                "identity", (string)row["consumerCase"]!);
            CheckPolicy(row, calls[0]);
            Require(JsonNode.DeepEquals(row["chain"], source.Chain(declaration)), "chain", (string)row["consumerCase"]!);
        }
        var getTypeInfo = resolverRoot.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(m => string.Equals(MethodKey(m), "GetTypeInfo(Type)", StringComparison.Ordinal));
        var coreCall = getTypeInfo.ExpressionBody?.Expression as InvocationExpressionSyntax;
        Require(coreCall is not null && string.Equals(Tokens(coreCall), "GetTypeInfoCore(type)", StringComparison.Ordinal) &&
            resolverRoot.DescendantNodes().OfType<MethodDeclarationSyntax>().Any(m => string.Equals(MethodKey(m), "GetTypeInfoCore(Type)", StringComparison.Ordinal)),
            "chain", "reflection GetTypeInfo does not forward to its local core");
        var resolverInterface = model.Compilation.GetTypeByMetadataName("CoreXml.Serialization.Metadata.IXmlTypeInfoResolver");
        var composer = model.Compilation.GetTypeByMetadataName("CoreXml.Serialization.Metadata.XmlTypeInfoResolver");
        foreach (var rowNode in acquisitions)
        {
            var row = rowNode!;
            var record = reflectionRecords.Single(e => string.Equals((string)e["case"]!, (string)row["consumerCase"]!, StringComparison.Ordinal));
            var consumer = ConsumerAtLine(root, record);
            var acquisitionsAtLine = consumer.DescendantNodes()
                .Where(n => n.GetLocation().GetLineSpan().StartLinePosition.Line == (int)record["line"]! - 1).Select(n => n switch
            {
                ObjectCreationExpressionSyntax c => model.GetSymbolInfo(c).Symbol,
                MemberAccessExpressionSyntax a => model.GetSymbolInfo(a).Symbol,
                _ => null
            }).Where(s => s is not null && SymbolEqualityComparer.Default.Equals(s.ContainingType, reflection) &&
                (s is IMethodSymbol { MethodKind: MethodKind.Constructor } || s is IPropertySymbol { Name: "Instance" })).ToArray();
            Require(acquisitionsAtLine.Length == 1, "identity", "expected one genuine reflection acquisition");
            var acquisition = acquisitionsAtLine[0]!;
            var getterOrConstructor = acquisition is IPropertySymbol property ? property.GetMethod! : acquisition;
            CheckPolicy(row, getterOrConstructor);
            var singleton = acquisition is IPropertySymbol;
            Require(string.Equals((string)row["entry"]!, "src/CoreXml/Serialization/Metadata/ReflectionXmlTypeInfoResolver.cs:" +
                (singleton ? "Instance" : "ReflectionXmlTypeInfoResolver()") + " + GetTypeInfo(Type)", StringComparison.Ordinal), "entry", "reflection acquisition");
            Require(singleton
                ? resolverRoot.DescendantNodes().OfType<PropertyDeclarationSyntax>().Any(p => string.Equals(p.Identifier.ValueText, "Instance", StringComparison.Ordinal) &&
                    p.AccessorList!.Accessors.Any(a => a.IsKind(SyntaxKind.GetAccessorDeclaration)))
                : resolverRoot.DescendantNodes().OfType<ConstructorDeclarationSyntax>().Any(c => string.Equals(c.Identifier.ValueText, reflection.Name, StringComparison.Ordinal) && c.ParameterList.Parameters.Count == 0),
                "entry", "reflection declaration");
            var invocation = consumer.Body!.Statements.OfType<ExpressionStatementSyntax>().Single().Expression;
            var pattern = SyntaxFactory.ParseExpression(((string)row["pattern"]!).Replace("...", "_"));
            Require(!pattern.ContainsDiagnostics && string.Equals(Tokens(new PatternShape().Visit(invocation)!), Tokens(pattern), StringComparison.Ordinal),
                "pattern", (string)row["consumerCase"]!);
            var composition = new List<string>();
            foreach (var call in consumer.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var symbol = model.GetSymbolInfo(call).Symbol as IMethodSymbol;
                Require(symbol is not null, "pattern", "unbound reflection/composition call");
                var owner = (symbol!.ReducedFrom ?? symbol).ContainingType;
                Require(SymbolEqualityComparer.Default.Equals(owner, reflection) ||
                    SymbolEqualityComparer.Default.Equals(owner, resolverInterface) ||
                    SymbolEqualityComparer.Default.Equals(owner, composer), "pattern", "lookalike dispatch");
                if (string.Equals(symbol.Name, "Combine", StringComparison.Ordinal)) composition.Insert(0, "XmlTypeInfoResolver.Combine(...)");
                if (string.Equals(symbol.Name, "WithAddedModifier", StringComparison.Ordinal)) composition.Add("WithAddedModifier(...)");
            }
            if (composition.Count == 0 && singleton) composition.Add("Instance");
            composition.Add("GetTypeInfo(type)");
            composition.Add(coreCall!.ToString());
            Require(row["chain"]!.AsArray().Select(n => (string)n!).SequenceEqual(composition, StringComparer.Ordinal), "chain", "reflection chain");
        }
    }

    private static string SpacedKey(MethodDeclarationSyntax method) =>
        method.Identifier.ValueText + method.TypeParameterList?.ToString() +
        "(" + string.Join(", ", method.ParameterList.Parameters.Select(p => p.Type!.ToString())) + ")";

    private sealed class PatternShape : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitTypeOfExpression(TypeOfExpressionSyntax node) => SyntaxFactory.IdentifierName("type");
        public override SyntaxNode? VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node) => SyntaxFactory.IdentifierName("_");
    }

    private sealed class RouteSource
    {
        private readonly CSharpCompilation Compilation;
        private readonly MethodDeclarationSyntax[] AllMethods;
        // Referenced internal options helpers are part of this source-only overlay, not a consumer accessibility gate.
        internal SemanticModel GetModel(SyntaxNode node) => Compilation.GetSemanticModel(node.SyntaxTree, ignoreAccessibility: true);
        internal readonly MethodDeclarationSyntax[] Methods;

        internal RouteSource(CSharpCompilation consumerCompilation, params SyntaxTree[] trees)
        {
            var globals = CSharpSyntaxTree.ParseText(
                "global using System; global using System.IO; global using System.Linq; " +
                "global using System.Collections.Generic; global using System.Threading; global using System.Threading.Tasks;",
                (CSharpParseOptions)trees[0].Options);
            Compilation = consumerCompilation.WithOptions(consumerCompilation.Options
                .WithMetadataImportOptions(MetadataImportOptions.All))
                .AddSyntaxTrees(trees.Append(globals));
            AllMethods = trees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
                .Where(c => string.Equals(c.Identifier.ValueText, "XmlSerializer", StringComparison.Ordinal) && c.Parent is BaseNamespaceDeclarationSyntax)
                .SelectMany(c => c.Members.OfType<MethodDeclarationSyntax>())).ToArray();
            Methods = AllMethods.Where(m => m.Modifiers.Any(SyntaxKind.PublicKeyword) &&
                m.Modifiers.Any(SyntaxKind.StaticKeyword)).ToArray();
            // This is a source identity/forward-binding overlay, not a runtime compilation acceptance gate.
            // Internal implementation dependencies can be inaccessible through the referenced assembly.
        }

        // Exact bodies retain selection predicates, branch order and argument flow. The
        // semantic anchors independently reject same-spelling calls bound to other owners.
        private JsonObject Definition(MethodDeclarationSyntax method, string key, LocalFunctionStatementSyntax? local = null)
        {
            var model = GetModel(method);
            var body = local is null ? (SyntaxNode?)method.Body ?? method.ExpressionBody! : local.Body!;
            var helper = (IMethodSymbol)model.GetDeclaredSymbol(method)!;
            ISymbol Parameter(string name) => helper.Parameters.Single(p => string.Equals(p.Name, name, StringComparison.Ordinal));
            ISymbol Variable(string name, SyntaxNode scope) => model.GetDeclaredSymbol(scope.DescendantNodes().Single(n => n switch {
                VariableDeclaratorSyntax v => string.Equals(v.Identifier.ValueText, name, StringComparison.Ordinal),
                SingleVariableDesignationSyntax v => string.Equals(v.Identifier.ValueText, name, StringComparison.Ordinal),
                _ => false
            }))!;
            bool Binds(ExpressionSyntax expression, ISymbol symbol) =>
                SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(expression).Symbol, symbol);
            foreach (var call in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                var name = call.Expression switch {
                    SimpleNameSyntax n => n.Identifier.ValueText,
                    MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                    _ => ""
                };
                var owner = name switch {
                    "Prepare" or "ValidateRootType" or "RootName" or "ReadAsyncNode" or "ReadAsyncScalar" or "IsAsyncNilValueWhitespace" or
                    "DeserializeAsyncCore" or "DeserializeAsyncEnumerableCore" or "PrepareAsyncWrite" or
                    "WriteFlatRootAsync" or "CanWriteFlatCandidate" or "VerifyAsyncMetadataBounds" or
                    "WriteRangeAsync" or "BeginStage" or "DrainStageAsync" or
                    "CreateOwnedWriter" or "WriteRoot" or
                    "ValidateRootContract" or "WriteElement" or "VerifySelectedEditionName" or
                    "ValidatePolymorphicConverter" or "FindDerivedContract" => "CoreXml.XmlSerializer",
                    "CreateCandidateReader" or "CreatePublicByteReader" or
                    "CreateCandidateWriter" or "FindConverter" or "GetTypeInfoCore" or "GetCollection" =>
                        "CoreXml.XmlSerializerOptions",
                    "Content" or "MoveCore" or "Cleanup" => "CoreXml.XmlSerializer.ScalarAsyncEnumerator<T>",
                    "ReadAsync" when string.Equals(method.Identifier.ValueText, "ReadAsyncNode", StringComparison.Ordinal) => "CoreXml.DepthLimitedXmlReader",
                    "WriteStringSegment" when method.Identifier.ValueText is "WriteFlatRootAsync" =>
                        "CoreXml.Internal.Writer.CoreUtf8XmlWriter",
                    "CreateAsyncStage" => "CoreXml.Internal.Writer.CoreUtf8XmlWriter",
                    "WriteAsync" => "System.IO.Stream",
                    "CompleteAsync" or "FlushAsync" when call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax n } &&
string.Equals(n.Identifier.ValueText, "candidate", StringComparison.Ordinal) => "CoreXml.Utf8XmlStreamWriter",
                    "FlushAsync" => "System.IO.Stream",
                    "Slice" when call.Expression is MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax m } &&
string.Equals(m.Name.Identifier.ValueText, "WrittenMemory", StringComparison.Ordinal) => "System.ReadOnlyMemory<byte>",
                    "Reset" when call.Expression is MemberAccessExpressionSyntax { Expression: PostfixUnaryExpressionSyntax p } &&
string.Equals(p.Operand.ToString(), "stage", StringComparison.Ordinal) => "CoreXml.Utf8XmlStreamWriter.Stage",
                    _ => null
                };
                if (owner is null) continue;
                Require(model.GetSymbolInfo(call).Symbol is IMethodSymbol symbol &&
string.Equals(symbol.ContainingType.ToDisplayString(), owner, StringComparison.Ordinal), "chain", "unbound or lookalike call: " + call);
                var boundCall = (IMethodSymbol)model.GetSymbolInfo(call).Symbol!;
                if (name is "CreateCandidateReader" or "CreatePublicByteReader")
                    Require(!boundCall.IsStatic && boundCall.Arity == 0 &&
                        boundCall.Parameters.All(p => p.RefKind == RefKind.None) &&
                        (!string.Equals(name, "CreatePublicByteReader", StringComparison.Ordinal) || boundCall.Parameters is [_, { IsOptional: true,
                            ExplicitDefaultValue: false }]) &&
                        boundCall.Parameters.Select(p => p.Type.ToDisplayString()).SequenceEqual(
string.Equals(name, "CreatePublicByteReader", StringComparison.Ordinal) ? new[] { "System.IO.Stream", "bool" } : new[] { "System.IO.Stream" }, StringComparer.Ordinal) &&
string.Equals(boundCall.ReturnType.ToDisplayString(), string.Equals(name, "CreatePublicByteReader"
, StringComparison.Ordinal) ? "CoreXml.DepthLimitedXmlReader" : "CoreXml.CoreXmlReader", StringComparison.Ordinal),
                        "chain", "wrong owned reader factory signature: " + call);
                if (string.Equals(name, "CreateCandidateWriter", StringComparison.Ordinal))
                {
                    Require(SymbolEqualityComparer.Default.Equals(boundCall.ContainingType,
                            Compilation.GetTypeByMetadataName("CoreXml.XmlSerializerOptions")) &&
                        boundCall.DeclaredAccessibility == Accessibility.Internal &&
                        !boundCall.IsStatic && boundCall.Arity == 0 &&
                        boundCall.Parameters is [{ RefKind: RefKind.None, IsOptional: false }] &&
                        SymbolEqualityComparer.Default.Equals(boundCall.Parameters[0].Type, helper.Parameters[0].Type) &&
                        boundCall.Parameters[0].Type.ToDisplayString() is "System.IO.Stream" or "System.IO.TextWriter" or "System.Buffers.IBufferWriter<byte>" &&
string.Equals(boundCall.ReturnType.ToDisplayString(), "CoreXml.CoreXmlWriter", StringComparison.Ordinal),
                        "chain", "wrong owned writer factory signature: " + call);
                    Require(call.Expression is MemberAccessExpressionSyntax member &&
                        SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(member.Expression).Symbol, helper.Parameters[1]) &&
                        call.ArgumentList.Arguments is [var argument] &&
                        SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(argument.Expression).Symbol, helper.Parameters[0]),
                        "chain", "wrong owned writer options or output parameter: " + call);
                }
                if (string.Equals(name, "CreateAsyncStage", StringComparison.Ordinal))
                {
                    Require(SymbolEqualityComparer.Default.Equals(boundCall.ContainingType,
                            Compilation.GetTypeByMetadataName("CoreXml.Internal.Writer.CoreUtf8XmlWriter")) &&
                        boundCall.IsStatic && boundCall.Arity == 0 && boundCall.DeclaredAccessibility == Accessibility.Internal &&
                        boundCall.Parameters.All(p => p.RefKind == RefKind.None && !p.IsOptional) &&
                        boundCall.Parameters.Select(p => p.Type.ToDisplayString()).SequenceEqual(new[] {
                            "System.Buffers.IBufferWriter<byte>", "CoreXml.XmlSerializerOptions" }, StringComparer.Ordinal) &&
                        SymbolEqualityComparer.Default.Equals(boundCall.ReturnType, boundCall.ContainingType),
                        "chain", "wrong owned async stage factory signature: " + call);
                    Require(call.ArgumentList.Arguments is [var sink, var options] &&
                        Binds(sink.Expression, Variable("stage", method)) && Binds(options.Expression, Parameter("options")),
                        "chain", "wrong async stage sink or options: " + call);
                }
                if (string.Equals(owner, "System.IO.Stream", StringComparison.Ordinal))
                {
                    Require(SymbolEqualityComparer.Default.Equals(boundCall.ContainingType,
                            Compilation.GetTypeByMetadataName("System.IO.Stream")) &&
                        !boundCall.IsStatic && boundCall.Arity == 0 &&
                        boundCall.Parameters.All(p => p.RefKind == RefKind.None) &&
                        boundCall.Parameters.Select(p => p.Type.ToDisplayString()).SequenceEqual(string.Equals(name, "WriteAsync"
, StringComparison.Ordinal) ? new[] { "System.ReadOnlyMemory<byte>", "System.Threading.CancellationToken" }
                            : new[] { "System.Threading.CancellationToken" }, StringComparer.Ordinal) &&
string.Equals(boundCall.ReturnType.ToDisplayString(), string.Equals(name, "WriteAsync"
, StringComparison.Ordinal) ? "System.Threading.Tasks.ValueTask" : "System.Threading.Tasks.Task", StringComparison.Ordinal),
                        "chain", "wrong physical async transport signature: " + call);
                    var member = (MemberAccessExpressionSyntax)call.Expression;
                    Require(Binds(member.Expression, Parameter("destination")) &&
                        Binds(call.ArgumentList.Arguments.Last().Expression, Parameter("token")),
                        "chain", "wrong physical destination or token: " + call);
                    if (string.Equals(name, "WriteAsync", StringComparison.Ordinal))
                        Require(call.ArgumentList.Arguments[0].Expression is InvocationExpressionSyntax slice &&
                            slice.Expression is MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax memory } &&
string.Equals(memory.Name.Identifier.ValueText, "WrittenMemory", StringComparison.Ordinal) &&
                            model.GetSymbolInfo(memory).Symbol is IPropertySymbol property &&
                            SymbolEqualityComparer.Default.Equals(property.ContainingType,
                                Compilation.GetTypeByMetadataName("CoreXml.Utf8XmlStreamWriter+Stage")) &&
string.Equals(property.Type.ToDisplayString(), "System.ReadOnlyMemory<byte>", StringComparison.Ordinal) &&
                            Binds(memory.Expression, Variable("stage", method)),
                            "chain", "wrong physical staged memory: " + call);
                }
                if ((name is "CompleteAsync" or "FlushAsync") && string.Equals(owner, "CoreXml.Utf8XmlStreamWriter", StringComparison.Ordinal))
                {
                    Require(!boundCall.IsStatic && boundCall.Arity == 0 &&
                        boundCall.Parameters is [{ RefKind: RefKind.None }] &&
string.Equals(boundCall.Parameters[0].Type.ToDisplayString(), "System.Threading.CancellationToken", StringComparison.Ordinal) &&
string.Equals(boundCall.ReturnType.ToDisplayString(), "System.Threading.Tasks.ValueTask", StringComparison.Ordinal) &&
                        call.Expression is MemberAccessExpressionSyntax member &&
                        Binds(member.Expression, Variable("candidate", method)) &&
                        call.ArgumentList.Arguments is [var token] && Binds(token.Expression, Parameter("token")),
                        "chain", "wrong compact async completion or token: " + call);
                }
                if (string.Equals(name, "Reset", StringComparison.Ordinal) && string.Equals(owner, "CoreXml.Utf8XmlStreamWriter.Stage", StringComparison.Ordinal))
                {
                    Require(!boundCall.IsStatic && boundCall.Arity == 0 && boundCall.Parameters.Length == 0 &&
                        boundCall.ReturnsVoid && call.Expression is MemberAccessExpressionSyntax member &&
                        member.Expression is PostfixUnaryExpressionSyntax receiver &&
                        Binds(receiver.Operand, Variable("stage", method)), "chain", "wrong stage reset: " + call);
                }
                if (name is "WriteStringSegment" && owner is not null)
                {
                    var range = method.DescendantNodes().OfType<LocalFunctionStatementSyntax>()
                        .Single(f => f.Identifier.ValueText is "WriteRangeAsync");
                    var parameters = ((IMethodSymbol)model.GetDeclaredSymbol(range)!).Parameters;
                    Require(!boundCall.IsStatic && boundCall.Arity == 0 && boundCall.ReturnsVoid &&
                        boundCall.DeclaredAccessibility == Accessibility.Internal &&
                        boundCall.Parameters is [{ Type.SpecialType: SpecialType.System_String },
                            { Type.SpecialType: SpecialType.System_Int32 }, { Type.SpecialType: SpecialType.System_Int32 }] &&
                        call.Expression is MemberAccessExpressionSyntax { Expression: PostfixUnaryExpressionSyntax receiver } &&
                        Binds(receiver.Operand, Variable("writer", method)) &&
                        call.ArgumentList.Arguments is [var text, var index, var count] &&
                        Binds(text.Expression, parameters[0]) && Binds(index.Expression, parameters[1]) &&
                        Binds(count.Expression, parameters[2]), "chain", "wrong staged text range: " + call);
                }
                if (string.Equals(name, "Slice", StringComparison.Ordinal) && owner is not null)
                {
                    var stageBody = method.DescendantNodes().OfType<LocalFunctionStatementSyntax>()
                        .Single(f => string.Equals(f.Identifier.ValueText, "DrainStageAsync", StringComparison.Ordinal));
                    Require(!boundCall.IsStatic && boundCall.Arity == 0 &&
                        boundCall.Parameters is [{ Type.SpecialType: SpecialType.System_Int32 },
                            { Type.SpecialType: SpecialType.System_Int32 }] &&
string.Equals(boundCall.ReturnType.ToDisplayString(), "System.ReadOnlyMemory<byte>", StringComparison.Ordinal) &&
                        call.ArgumentList.Arguments is [var offset, var count] &&
                        Binds(offset.Expression, Variable("offset", stageBody)) &&
                        Binds(count.Expression, Variable("count", stageBody)),
                        "chain", "wrong staged memory slice: " + call);
                }
                if (string.Equals(name, "ReadAsync", StringComparison.Ordinal) && string.Equals(method.Identifier.ValueText, "ReadAsyncNode", StringComparison.Ordinal))
                    Require(!boundCall.IsStatic && boundCall.Arity == 0 && boundCall.Parameters.Length == 1 &&
                        boundCall.Parameters[0].RefKind == RefKind.None &&
string.Equals(boundCall.Parameters[0].Type.ToDisplayString(), "System.Threading.CancellationToken", StringComparison.Ordinal) &&
string.Equals(boundCall.ReturnType.ToDisplayString(), "System.Threading.Tasks.ValueTask<bool>", StringComparison.Ordinal),
                        "chain", "wrong owned async read signature: " + call);
                if (name is "ReadAsyncNode" or "ReadAsyncScalar" or "IsAsyncNilValueWhitespace" or "Cleanup" or
                    "VerifyAsyncMetadataBounds" or
                    "WriteRangeAsync" or "BeginStage" or "DrainStageAsync")
                    Require(boundCall.DeclaringSyntaxReferences.Any(r => Compilation.SyntaxTrees.Contains(r.SyntaxTree)),
                        "chain", "helper is not local source: " + call);
            }
            foreach (var property in body.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>())
            {
                var owner = property.Name.Identifier.ValueText switch {
                    "Converters" => "CoreXml.XmlSerializerOptions",
                    _ => null
                };
                if (owner is not null)
                    Require(model.GetSymbolInfo(property).Symbol is IPropertySymbol symbol &&
string.Equals(symbol.ContainingType.ToDisplayString(), owner, StringComparison.Ordinal), "chain", "unbound selection property: " + property);
            }
            foreach (var creation in body.DescendantNodesAndSelf().OfType<ObjectCreationExpressionSyntax>()
                .Where(c => c.Type.ToString().StartsWith("ScalarAsync", StringComparison.Ordinal) ||
                    c.Type.ToString() is "Utf8XmlStreamWriter" or "Utf8XmlStreamWriter.Stage"))
            {
                var owner = creation.Type.ToString() switch {
                    "Utf8XmlStreamWriter" => "CoreXml.Utf8XmlStreamWriter",
                    "Utf8XmlStreamWriter.Stage" => "CoreXml.Utf8XmlStreamWriter.Stage",
                    _ => null
                };
                Require(model.GetSymbolInfo(creation).Symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } ctor &&
                    (owner is null ? string.Equals(ctor.ContainingType.ContainingType?.ToDisplayString(), "CoreXml.XmlSerializer"
, StringComparison.Ordinal) : string.Equals(ctor.ContainingType.ToDisplayString(), owner, StringComparison.Ordinal)), "chain", "unbound writer or async construction");
                var constructor = (IMethodSymbol)model.GetSymbolInfo(creation).Symbol!;
                if (string.Equals(owner, "CoreXml.Utf8XmlStreamWriter.Stage", StringComparison.Ordinal))
                    Require(SymbolEqualityComparer.Default.Equals(constructor.ContainingType,
                            Compilation.GetTypeByMetadataName("CoreXml.Utf8XmlStreamWriter+Stage")) &&
                        constructor.DeclaredAccessibility == Accessibility.Public && constructor.Arity == 0 &&
                        constructor.Parameters is [{ RefKind: RefKind.None, IsOptional: false,
                            Type.SpecialType: SpecialType.System_Int32 }] &&
string.Equals(Tokens(creation.ArgumentList!), "(CoreUtf8XmlWriter.AsyncPendingTagBudget+4096)", StringComparison.Ordinal) &&
                        creation.ArgumentList!.Arguments[0].Expression is BinaryExpressionSyntax budget &&
                        model.GetSymbolInfo(budget.Left).Symbol is IFieldSymbol { IsConst: true } field &&
                        SymbolEqualityComparer.Default.Equals(field.ContainingType,
                            Compilation.GetTypeByMetadataName("CoreXml.Internal.Writer.CoreUtf8XmlWriter")),
                        "chain", "wrong async stage constructor or budget");
                if (string.Equals(owner, "CoreXml.Utf8XmlStreamWriter", StringComparison.Ordinal))
                    Require(SymbolEqualityComparer.Default.Equals(constructor.ContainingType,
                            Compilation.GetTypeByMetadataName("CoreXml.Utf8XmlStreamWriter")) &&
                        constructor.DeclaredAccessibility == Accessibility.Internal &&
                        constructor.Parameters.Select(p => p.Type.ToDisplayString()).SequenceEqual(new[] {
                            "System.IO.Stream", "int", "int", "int", "long", "int", "bool", "bool", "bool", "bool", "bool", "int", "bool" }, StringComparer.Ordinal) &&
                        constructor.Parameters.All(p => p.RefKind == RefKind.None) &&
                        Binds(creation.ArgumentList!.Arguments[0].Expression, Parameter("destination")) &&
                        new[] { 1, 7, 9 }.All(i => creation.ArgumentList.Arguments[i].Expression is MemberAccessExpressionSyntax option &&
                            Binds(option.Expression, Parameter("options"))) &&
                        Binds(creation.ArgumentList.Arguments[3].Expression, Variable("maxAttributes", method)) &&
string.Equals(Tokens(creation.ArgumentList), "(destination,options.MaxDepth,AsyncFlatMaxNameLength," +
                            "maxAttributes:maxAttributes,maxDocumentBytes:long.MaxValue,stagingBudget:AsyncFlatStagingBudget," +
                            "namespaceMode:true,lexicalMode:options.WriteIndented,spaceBeforeEmptyClose:true,fourthEdition:options.FourthEdition)", StringComparison.Ordinal),
                        "chain", "wrong compact async writer constructor or arguments");
            }
            string? forward = null;
            if (method.ExpressionBody?.Expression is InvocationExpressionSyntax direct &&
                model.GetSymbolInfo(direct).Symbol is IMethodSymbol { Name: "DeserializeAsyncCore" or
                    "DeserializeAsyncEnumerableCore" } target)
            {
                var declarations = AllMethods.Where(m => SymbolEqualityComparer.Default.Equals(
                    GetModel(m).GetDeclaredSymbol(m)!.OriginalDefinition, target.OriginalDefinition)).ToArray();
                Require(declarations.Length == 1, "chain", "ambiguous async forwarding target");
                forward = MethodKey(declarations[0]);
            }
            return new JsonObject { ["entry"] = key,
                ["anchors"] = new JsonArray(Tokens(body)), ["forward"] = forward };
        }

        private MethodDeclarationSyntax Local(string name) =>
            AllMethods.Single(m => string.Equals(m.Identifier.ValueText, name, StringComparison.Ordinal));

        private void AddWriterDefinitions(JsonArray chain, MethodDeclarationSyntax terminal)
        {
            if (!string.Equals(terminal.ParameterList.Parameters[0].Type!.ToString(), "CoreXmlWriter", StringComparison.Ordinal))
            {
                var calls = terminal.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(c =>
                    c.Expression is IdentifierNameSyntax { Identifier.ValueText: "CreateOwnedWriter" }).ToArray();
                Require(calls.Length >= 1, "chain", "missing owned writer");
                var symbols = calls.Select(c => GetModel(terminal).GetSymbolInfo(c).Symbol as IMethodSymbol).ToArray();
                Require(symbols.All(s => s is not null), "chain", "unbound owned writer");
                var helpers = AllMethods.Where(m => symbols.Any(s => SymbolEqualityComparer.Default.Equals(
                    GetModel(m).GetDeclaredSymbol(m), s))).ToArray();
                Require(helpers.Length == 1, "chain", "unbound or ambiguous owned writer");
                chain.Add(Definition(helpers[0], MethodKey(helpers[0])));
            }
            chain.Add(Definition(Local("WriteRoot"), MethodKey(Local("WriteRoot"))));
            chain.Add(Definition(Local("FindDerivedContract"), MethodKey(Local("FindDerivedContract"))));
        }

        private JsonArray AsyncChain(MethodDeclarationSyntax entry)
        {
            var result = new JsonArray();
            Add(entry, MethodKey(entry));
            if (string.Equals(entry.Identifier.ValueText, "DeserializeAsync", StringComparison.Ordinal))
            {
                Add(Local("DeserializeAsyncCore"), MethodKey(Local("DeserializeAsyncCore")));
            }
            else if (string.Equals(entry.Identifier.ValueText, "DeserializeAsyncEnumerable", StringComparison.Ordinal))
            {
                Add(Local("DeserializeAsyncEnumerableCore"), MethodKey(Local("DeserializeAsyncEnumerableCore")));
                foreach (var (owner, name) in new[] {
                    ("ScalarAsyncEnumerable", "GetAsyncEnumerator"), ("ScalarAsyncEnumerator", "MoveNextAsync"),
                    ("ScalarAsyncEnumerator", "MoveCore"), ("ScalarAsyncEnumerator", "Content"),
                    ("ScalarAsyncEnumerator", "Cleanup") })
                {
                    var method = entry.SyntaxTree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
                        .Single(c => string.Equals(c.Identifier.ValueText, owner, StringComparison.Ordinal)).Members.OfType<MethodDeclarationSyntax>()
                        .Single(m => string.Equals(m.Identifier.ValueText, name, StringComparison.Ordinal));
                    Add(method, owner + "." + name);
                }
            }
            else
            {
                foreach (var name in new[] { "PrepareAsyncWrite", "CanWriteFlatCandidate", "WriteFlatRootAsync", "VerifyAsyncMetadataBounds" })
                    Add(Local(name), MethodKey(Local(name)));
                var writer = Local("WriteFlatRootAsync");
                foreach (var (name, signature) in new[] { ("WriteRangeAsync", "(string,int,int)"),
                    ("BeginStage", "()"), ("DrainStageAsync", "()") })
                {
                    var local = writer.DescendantNodes().OfType<LocalFunctionStatementSyntax>()
                        .Single(f => string.Equals(f.Identifier.ValueText, name, StringComparison.Ordinal));
                    result.Add(Definition(writer, "WriteFlatRootAsync." + name + signature, local));
                }
            }
            if (entry.Identifier.ValueText is "DeserializeAsync" or "DeserializeAsyncEnumerable")
            {
                Add(Local("ReadAsyncNode"), MethodKey(Local("ReadAsyncNode")));
                Add(Local("ReadAsyncScalar"), MethodKey(Local("ReadAsyncScalar")));
            }
            Add(Local("Prepare"), MethodKey(Local("Prepare")));
            return result;

            void Add(MethodDeclarationSyntax method, string key) => result.Add(Definition(method, key));
        }

        internal JsonArray Chain(MethodDeclarationSyntax entry)
        {
            if ((string.Equals(entry.Identifier.ValueText, "DeserializeAsync", StringComparison.Ordinal) &&
                 entry.SyntaxTree.FilePath.EndsWith("XmlSerializer.AsyncRead.cs", StringComparison.Ordinal)) ||
                (string.Equals(entry.Identifier.ValueText, "DeserializeAsyncEnumerable", StringComparison.Ordinal) &&
                 entry.SyntaxTree.FilePath.EndsWith("XmlSerializer.AsyncEnumerable.cs", StringComparison.Ordinal)) ||
                (string.Equals(entry.Identifier.ValueText, "SerializeAsync", StringComparison.Ordinal) &&
                 entry.SyntaxTree.FilePath.EndsWith("XmlSerializer.AsyncWrite.cs", StringComparison.Ordinal)))
                return AsyncChain(entry);
            var chain = new JsonArray();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            MethodDeclarationSyntax? current = entry;
            while (current is not null)
            {
                Require(seen.Add(MethodKey(current)), "chain", "forwarding cycle");
                var Model = GetModel(current);
                if (string.Equals(current.Identifier.ValueText, "SerializeToUtf8BytesCore", StringComparison.Ordinal))
                {
                    chain.Add(Definition(current, MethodKey(current)));
                    AddWriterDefinitions(chain, current);
                    break;
                }
                var body = (SyntaxNode?)current.Body ?? current.ExpressionBody!;
                var anchors = new List<SyntaxNode>();
                MethodDeclarationSyntax? next = null;
                foreach (var call in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
                    .Where(c => c.Expression is SimpleNameSyntax))
                {
                    var symbol = Model.GetSymbolInfo(call).Symbol as IMethodSymbol;
                    Require(symbol is not null && string.Equals(symbol.ContainingType.ToDisplayString(), "CoreXml.XmlSerializer", StringComparison.Ordinal),
                        "chain", "unbound local call: " + call);
                    anchors.Add(call);
                    if (symbol!.DeclaredAccessibility != Accessibility.Public && !string.Equals(symbol.Name, "SerializeToUtf8BytesCore", StringComparison.Ordinal)) continue;
                    if (current.SyntaxTree.FilePath.EndsWith("XmlSerializer.RootOverride.cs", StringComparison.Ordinal) &&
                        call.Parent is ReturnStatementSyntax { Parent: IfStatementSyntax ifStmt } &&
                        string.Equals(Tokens(ifStmt.Condition), "rootOverride.IsDefault", StringComparison.Ordinal))
                        continue;
                    var targets = AllMethods.Where(m => SymbolEqualityComparer.Default.Equals(
                        GetModel(m).GetDeclaredSymbol(m)!.OriginalDefinition, symbol.OriginalDefinition)).ToArray();
                    Require(targets.Length == 1 && next is null, "chain", "ambiguous forwarding target");
                    next = targets[0];
                }
                foreach (var property in body.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>()
                    .Where(p => p.Expression is IdentifierNameSyntax { Identifier.ValueText: "context" } && string.Equals(p.Name.Identifier.ValueText, "Options", StringComparison.Ordinal)))
                {
                    Require(Model.GetSymbolInfo(property).Symbol is IPropertySymbol p &&
string.Equals(p.ContainingType.ToDisplayString(), "CoreXml.Serialization.XmlSerializerContext", StringComparison.Ordinal),
                        "chain", "unbound context options");
                    anchors.Add(property);
                }
                foreach (var creation in body.DescendantNodesAndSelf().OfType<ObjectCreationExpressionSyntax>()
                    .Where(c => c.Type.ToString() is "MemoryStream" or "OwnedByteInput"))
                {
                    var constructor = Model.GetSymbolInfo(creation).Symbol as IMethodSymbol;
                    if (string.Equals(creation.Type.ToString(), "OwnedByteInput", StringComparison.Ordinal))
                    {
                        Require(constructor is { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Internal } &&
                            SymbolEqualityComparer.Default.Equals(constructor.ContainingType,
                                Compilation.GetTypeByMetadataName("CoreXml.Internal.Reader.OwnedByteInput")) &&
                            constructor.Parameters is [{ RefKind: RefKind.None, IsOptional: false } parameter] &&
string.Equals(parameter.Type.ToDisplayString(), "System.ReadOnlySpan<byte>", StringComparison.Ordinal) &&
                            creation.ArgumentList?.Arguments is [var argument] &&
                            SymbolEqualityComparer.Default.Equals(Model.GetSymbolInfo(argument.Expression).Symbol,
                                Model.GetDeclaredSymbol(current)!.Parameters.Single(p => string.Equals(p.Name, "utf8Xml", StringComparison.Ordinal))),
                            "chain", "unbound owned byte acquisition");
                    }
                    else Require(string.Equals(constructor?.ContainingType.ToDisplayString(), "System.IO.MemoryStream", StringComparison.Ordinal), "chain", "unbound stream acquisition");
                    anchors.Add(creation);
                }
                chain.Add(new JsonObject
                {
                    ["entry"] = MethodKey(current),
                    ["anchors"] = new JsonArray(anchors.OrderBy(n => n.SpanStart).Select(n => (JsonNode?)JsonValue.Create(Tokens(n))).ToArray()),
                    ["forward"] = next is null ? null : MethodKey(next)
                });
                Require(next is not null || anchors.OfType<InvocationExpressionSyntax>().Any(c =>
                    Model.GetSymbolInfo(c).Symbol is IMethodSymbol { Name: "ReadRoot" or "ReadRootCore" or "WriteRoot" or "StartStreamingToPipeAsync" or "StartStreamingToStreamAsync" or "StartStreamingFromPipeAsync" or "StartStreamingFromStreamAsync" or "SerializeAsyncEnumerableCore" or "StartStreamingSequenceFromStream" or "StartStreamingSequenceFromPipe" or "CanSerializeCore" or "CanSerializeRuntimeCore" or "CanDeserializeCore" or "DeserializeSequenceCore" }),
                    "chain", "route does not reach a reader/writer engine");
                if (next is null && anchors.OfType<InvocationExpressionSyntax>().Any(c =>
                    Model.GetSymbolInfo(c).Symbol is IMethodSymbol { Name: "WriteRoot" }))
                    AddWriterDefinitions(chain, current);
                current = next;
            }
            return chain;
        }
    }

    private static string ReadResource(string name)
    {
        using var stream = typeof(WarningConsumerBindingTests).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static SyntaxTree ParseResource(string name)
    {
        var tree = CSharpSyntaxTree.ParseText(ReadResource(name), new CSharpParseOptions(LanguageVersion.CSharp14),
            path: "src/CoreXml/" + name["WarningConsumers.".Length..]);
        Require(!tree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error), "source", name);
        return tree;
    }
}
