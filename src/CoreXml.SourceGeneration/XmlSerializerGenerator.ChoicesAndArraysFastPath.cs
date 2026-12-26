using System.Globalization;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    // =========================================================================
    // CoreXmlReader Helper for Union Discriminator Attribute Validation
    // =========================================================================

    private static void EmitCoreReadUnionSupportHelpers(SourceWriter w)
    {
        using (w.Method("private static void __ValidateCoreUnionDiscAttrs(global::CoreXml.CoreXmlReader r, bool disallowUnmapped, string discLocal, string discNs)"))
        {
            w.WriteLine("if (!disallowUnmapped || !r.HasAttributes) return;");
            using (w.If("r.MoveToFirstAttribute()"))
            {
                using (w.DoWhile("r.MoveToNextAttribute()"))
                {
                    w.WriteLine("string __ans = r.NamespaceURI;");
                    w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
                    w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal)) continue;");
                    w.WriteLine("if (string.Equals(r.LocalName, discLocal, global::System.StringComparison.Ordinal) && string.Equals(__ans, discNs, global::System.StringComparison.Ordinal)) continue;");
                    w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
                }
                w.WriteLine("r.MoveToElement();");
            }
        }
    }

    // =========================================================================
    // Pillar 1: Choice Properties — FastWrite & CoreWriter
    // =========================================================================

    private static void EmitChoiceWriteMember(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        int modelIndex,
        FastMember member,
        int memberIndex,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        DictWritePlanTable dictWritePlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans,
        HashSet<INamedTypeSymbol>? cyclicWriteModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        var cp = member.ChoicePlan!;
        string propAccess = FormatFastMemberAccess(model, member, "o");
        string suffix = string.Create(CultureInfo.InvariantCulture, $"ch{memberIndex}");
        string memberIdxStr = memberIndex.ToString(CultureInfo.InvariantCulture);
        string vVar = "__chv" + memberIdxStr;
        bool canBeNull = member.Type.IsReferenceType || IsNullableValueType(member.Type);
        bool callerInQNameScope = qNameScopeModels.Contains(model);
        bool hasPolyOrUnion = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
        string parentNsExpr = nsModels.Contains(model) ? "parentNs" : "null";
        string depthExpr = (supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(model))) ? "depth + 1" : "1";
        string? wroteStmt = supportIndentation ? "__wrote = true;" : null;

        void EmitNullBranch()
        {
            string? nullCond = ElementNullWriteCondition(member);
            if (nullCond is null) return;
            using (nullCond.Length > 0 ? w.If(nullCond) : SourceWriter.BlockScope.NoOp)
            {
                if (!member.IsGetNullable)
                    w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
                if (member.IsRequired)
                    w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull({Literal(member.XmlName)});");
            }
        }

        string nonNullGuard = "";
        if (!cp.IsCollection)
        {
            var unwrappedMember = UnwrapNullable(coreAssembly, member.Type) as INamedTypeSymbol;
            if (unwrappedMember is not null && !CanEmitNonDefaultCondition(unwrappedMember))
                unwrappedMember = null;
            string unwrappedExpr = IsNullableValueType(member.Type) ? vVar + ".Value" : vVar;
            nonNullGuard = WriteElementNonNullDefaultGuard(member, unwrappedExpr, unwrappedMember, canBeNull);
        }

        w.WriteLine($"var {vVar} = {propAccess};");
        if (canBeNull)
        {
            using (w.If($"{vVar} is null"))
            {
                EmitNullBranch();
            }
            using (nonNullGuard.Length > 0 ? w.ElseIf(nonNullGuard) : w.Else())
            {
                EmitChoiceNonNullBody(IsNullableValueType(member.Type) ? vVar + ".Value" : vVar);
            }
        }
        else if (nonNullGuard.Length > 0)
        {
            using (w.If(nonNullGuard))
            {
                EmitChoiceNonNullBody(vVar);
            }
        }
        else
        {
            EmitChoiceNonNullBody(vVar);
        }

        void EmitChoiceNonNullBody(string valExpr)
        {
            if (!cp.IsCollection)
            {
                EmitSingleChoiceDispatch(valExpr, isItem: false, idExpr: null);
                return;
            }

            bool trackCycle = !member.Type.IsValueType;
            if (trackCycle && callerInQNameScope)
                w.WriteLine($"__qScope.PushCycle({valExpr});");
            using (trackCycle && callerInQNameScope ? w.Try() : SourceWriter.BlockScope.NoOp)
            {
                string? idListVar = null;
                if (cp.IdentifierTarget is { } idTarget && cp.IdentifierEnumType is { } idEnum)
                {
                    string idEnumFull = FormatTypeNoTupleNames(idEnum);
                    string idReceiver = "o";
                    if (ChoiceIdGetNeedsRefReceiver(idTarget))
                    {
                        idReceiver = "__co" + memberIdxStr;
                        w.WriteLine($"var {idReceiver} = o;");
                    }
                    string idGetExpr = FormatChoiceIdGetExpr(coreAssembly, model, modelIndex, member.Symbol, idTarget, idReceiver);
                    idListVar = "__cids" + memberIdxStr;
                    w.WriteLine($"global::System.Collections.Generic.List<{idEnumFull}>? {idListVar} = null;");
                    using (w.If($"{idGetExpr} is {{ }} __idSrc{memberIdxStr}"))
                    {
                        w.WriteLine($"{idListVar} = new global::System.Collections.Generic.List<{idEnumFull}>(); foreach (var __ie in __idSrc{memberIdxStr}) {idListVar}.Add(__ie);");
                    }
                    w.WriteLine($"int __ciIdx{memberIdxStr} = 0;");
                }

                string itemVar = "__chi" + memberIdxStr;
                using (w.ForEach($"var {itemVar} in {valExpr}"))
                {
                    if (idListVar is not null)
                    {
                        string idCurVar = "__cid" + memberIdxStr;
                        w.WriteLine($"if ({idListVar} is null || __ciIdx{memberIdxStr} >= {idListVar}.Count) throw new global::System.InvalidOperationException(\"Choice identifier collection for '{EscapeForDoubleQuotedString(member.XmlName)}' has fewer elements than the choice collection.\");");
                        w.WriteLine($"var {idCurVar} = {idListVar}[__ciIdx{memberIdxStr}++];");
                        EmitSingleChoiceDispatch(itemVar, isItem: true, idExpr: idCurVar);
                    }
                    else
                    {
                        EmitSingleChoiceDispatch(itemVar, isItem: true, idExpr: null);
                    }
                }

                if (idListVar is not null)
                    w.WriteLine($"if ({idListVar} is not null && __ciIdx{memberIdxStr} != {idListVar}.Count) throw new global::System.InvalidOperationException(\"Choice identifier collection for '{EscapeForDoubleQuotedString(member.XmlName)}' has more elements than the choice collection.\");");
            }
            if (trackCycle && callerInQNameScope)
            {
                using (w.Finally())
                {
                    w.WriteLine("__qScope.PopCycle();");
                }
            }
        }

        void EmitSingleChoiceDispatch(string valExpr, bool isItem, string? idExpr)
        {
            bool itemCanBeNull = isItem && (TryGetChoiceCollectionItemType(module, member.Type, out var ciType) && ciType is not null && (ciType.IsReferenceType || IsNullableValueType(ciType)));

            if (cp.IdentifierTarget is { } idTarget)
            {
                string idValVar = idExpr ?? ("__cid" + memberIdxStr);
                if (idExpr is null)
                {
                    string idReceiver = "o";
                    if (ChoiceIdGetNeedsRefReceiver(idTarget))
                    {
                        idReceiver = "__co" + memberIdxStr;
                        w.WriteLine($"var {idReceiver} = o;");
                    }
                    string idGetExpr = FormatChoiceIdGetExpr(coreAssembly, model, modelIndex, member.Symbol, idTarget, idReceiver);
                    w.WriteLine($"var {idValVar} = {idGetExpr};");
                }
                using (w.Switch(idValVar))
                {
                    for (int bi = 0; bi < cp.Branches.Length; bi++)
                    {
                        var br = cp.Branches[bi];
                        ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                        string actualBrFull = FormatTypeNoTupleNames(actualBr);
                        bool brIsPoly = actualBr is INamedTypeSymbol brNamed && activePolyWritePlans is not null && activePolyWritePlans.ContainsKey(NormalizeTupleNamedType(brNamed));
                        string castValExpr = "(" + FormatTypeNoTupleNames(br.BranchType, includeNullable: true) + ")" + valExpr;
                        using (w.Case(br.IdentifierMemberFqn!))
                        using (w.Block())
                        {
                            if (itemCanBeNull)
                            {
                                using (w.If($"{valExpr} is null"))
                                {
                                    if (!br.IsNullable)
                                    {
                                        w.WriteLine($"throw new global::System.InvalidOperationException(\"Null cannot represent non-nullable choice branch '{EscapeForDoubleQuotedString(br.Name)}'.\");");
                                    }
                                    else
                                    {
                                        EmitWriteTypedValueElement(
                                            w, coreAssembly, module, br.BranchType, "default(" + FormatTypeNoTupleNames(br.BranchType, includeNullable: true) + ")",
                                            br.Name, br.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                                            callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                                            activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                                            contextPropertyNamingPolicy, contextType, suffix + "n" + bi.ToString(CultureInfo.InvariantCulture),
                                            itemWroteStmt: wroteStmt);
                                    }
                                }
                                using (w.Else())
                                {
                                    EmitChoiceRuntimeTypeGuard(valExpr, br, actualBrFull, brIsPoly);
                                    EmitWriteTypedValueElement(
                                        w, coreAssembly, module, br.BranchType, castValExpr,
                                        br.Name, br.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                                        callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                                        activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                                        contextPropertyNamingPolicy, contextType, suffix + "b" + bi.ToString(CultureInfo.InvariantCulture),
                                        itemWroteStmt: wroteStmt);
                                }
                            }
                            else
                            {
                                EmitChoiceRuntimeTypeGuard(valExpr, br, actualBrFull, brIsPoly);
                                EmitWriteTypedValueElement(
                                    w, coreAssembly, module, br.BranchType, castValExpr,
                                    br.Name, br.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                                    callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                                    activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                                    contextPropertyNamingPolicy, contextType, suffix + "b" + bi.ToString(CultureInfo.InvariantCulture),
                                    itemWroteStmt: wroteStmt);
                            }
                            w.WriteLine("break;");
                        }
                    }
                    w.WriteLine($"default: throw new global::System.InvalidOperationException(\"Choice identifier value '\" + ((object?){idValVar} ?? \"(null)\") + \"' does not match any declared choice branch.\");");
                }
                return;
            }

            if (itemCanBeNull)
            {
                using (w.If($"{valExpr} is null"))
                {
                    if (cp.Branches.Length == 1 && cp.Branches[0].IsNullable)
                    {
                        var br0 = cp.Branches[0];
                        EmitWriteTypedValueElement(
                            w, coreAssembly, module, br0.BranchType, "default(" + FormatTypeNoTupleNames(br0.BranchType, includeNullable: true) + ")",
                            br0.Name, br0.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                            callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                            activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                            contextPropertyNamingPolicy, contextType, suffix + "n0",
                            itemWroteStmt: wroteStmt);
                    }
                    else
                    {
                        w.WriteLine("throw new global::System.InvalidOperationException(\"Cannot determine XML choice element name for a null item without [XmlChoiceIdentifier].\");");
                    }
                }
                using (w.Else())
                {
                    EmitRuntimeTypeChoiceDispatch(valExpr);
                }
            }
            else
            {
                EmitRuntimeTypeChoiceDispatch(valExpr);
            }

            void EmitRuntimeTypeChoiceDispatch(string rValExpr)
            {
                string rtVar = "__crt" + suffix;
                w.WriteLine($"var {rtVar} = ((global::System.Object){rValExpr}).GetType();");
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                    string actualBrFull = FormatTypeNoTupleNames(actualBr);
                    string cond = $"{rtVar} == typeof({actualBrFull})";
                    using (bi == 0 ? w.If(cond) : w.ElseIf(cond))
                    {
                        EmitWriteTypedValueElement(
                            w, coreAssembly, module, actualBr, "(" + actualBrFull + ")" + rValExpr,
                            br.Name, br.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                            callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                            activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                            contextPropertyNamingPolicy, contextType, suffix + "r" + bi.ToString(CultureInfo.InvariantCulture),
                            itemWroteStmt: wroteStmt);
                    }
                }
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                    if (actualBr is not INamedTypeSymbol brNamed || activePolyWritePlans is null || !activePolyWritePlans.ContainsKey(NormalizeTupleNamedType(brNamed)))
                        continue;
                    string actualBrFull = FormatTypeNoTupleNames(actualBr);
                    string biStr = bi.ToString(CultureInfo.InvariantCulture);
                    using (w.ElseIf($"(Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) && {rValExpr} is {actualBrFull} __cp{biStr}"))
                    {
                        EmitWriteTypedValueElement(
                            w, coreAssembly, module, actualBr, "__cp" + biStr,
                            br.Name, br.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                            callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                            activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                            contextPropertyNamingPolicy, contextType, suffix + "p" + biStr,
                            itemWroteStmt: wroteStmt);
                    }
                }
                w.WriteLine($"else throw new global::System.NotSupportedException(\"Runtime type '\" + {rtVar} + \"' is not an allowlisted XML choice branch.\");");
            }
        }

        void EmitChoiceRuntimeTypeGuard(string gValExpr, GeneratedChoiceBranch br, string actualBrFull, bool brIsPoly)
        {
            if (!cp.IsCollection && SymbolEqualityComparer.Default.Equals(UnwrapNullable(coreAssembly, member.Type), UnwrapNullable(coreAssembly, br.BranchType)) &&
                (br.BranchType.IsValueType || br.BranchType.IsSealed))
                return;
            if (brIsPoly)
                w.WriteLine($"if (((global::System.Object){gValExpr}).GetType() != typeof({actualBrFull}) && !((Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) && {gValExpr} is {actualBrFull})) throw new global::System.NotSupportedException(\"Runtime type '\" + ((global::System.Object){gValExpr}).GetType() + \"' does not match selected XML choice branch '{EscapeForDoubleQuotedString(br.Name)}'.\");");
            else
                w.WriteLine($"if (((global::System.Object){gValExpr}).GetType() != typeof({actualBrFull})) throw new global::System.NotSupportedException(\"Runtime type '\" + ((global::System.Object){gValExpr}).GetType() + \"' does not match selected XML choice branch '{EscapeForDoubleQuotedString(br.Name)}'.\");");
        }
    }

    private static void EmitChoiceCoreWriteMember(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        int modelIndex,
        FastMember member,
        int memberIndex,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> qNameWriteModels,
        DictCoreWritePlanTable dictCoreWritePlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans,
        HashSet<INamedTypeSymbol>? coreCyclic,
        bool ownerHasActiveCycles,
        string qBaseSynExpr,
        INamedTypeSymbol? contextType)
    {
        var cp = member.ChoicePlan!;
        string propAccess = FormatFastMemberAccess(model, member, "v");
        string suffix = string.Create(CultureInfo.InvariantCulture, $"cch{memberIndex}");
        string memberIdxStr = memberIndex.ToString(CultureInfo.InvariantCulture);
        string vVar = "__cchv" + memberIdxStr;
        bool canBeNull = member.Type.IsReferenceType || IsNullableValueType(member.Type);

        void EmitNullBranch()
        {
            string? nullCond = ElementNullWriteCondition(member);
            if (nullCond is null) return;
            using (nullCond.Length > 0 ? w.If(nullCond) : SourceWriter.BlockScope.NoOp)
            {
                if (!member.IsGetNullable)
                    w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
                if (member.IsRequired)
                    w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull({Literal(member.XmlName)});");
            }
        }

        string nonNullGuard = "";
        if (!cp.IsCollection)
        {
            var unwrappedMember = UnwrapNullable(coreAssembly, member.Type) as INamedTypeSymbol;
            if (unwrappedMember is not null && !CanEmitNonDefaultCondition(unwrappedMember))
                unwrappedMember = null;
            string unwrappedExpr = IsNullableValueType(member.Type) ? vVar + ".Value" : vVar;
            nonNullGuard = WriteElementNonNullDefaultGuard(member, unwrappedExpr, unwrappedMember, canBeNull);
        }

        w.WriteLine($"var {vVar} = {propAccess};");
        if (canBeNull)
        {
            using (w.If($"{vVar} is null"))
            {
                EmitNullBranch();
            }
            using (nonNullGuard.Length > 0 ? w.ElseIf(nonNullGuard) : w.Else())
            {
                EmitCoreChoiceNonNull(IsNullableValueType(member.Type) ? vVar + ".Value" : vVar);
            }
        }
        else if (nonNullGuard.Length > 0)
        {
            using (w.If(nonNullGuard))
            {
                EmitCoreChoiceNonNull(vVar);
            }
        }
        else
        {
            EmitCoreChoiceNonNull(vVar);
        }

        void EmitCoreChoiceNonNull(string valExpr)
        {
            if (!cp.IsCollection)
            {
                EmitCoreSingleDispatch(valExpr, isItem: false, idExpr: null);
                return;
            }

            bool trackCycle = !member.Type.IsValueType;
            if (trackCycle && !ownerHasActiveCycles)
                w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
            if (trackCycle)
                w.WriteLine($"__PushCoreCycle(ref __activeCycles, {valExpr});");
            using (trackCycle ? w.Try() : SourceWriter.BlockScope.NoOp)
            {
                string? idListVar = null;
                if (cp.IdentifierTarget is { } idTarget && cp.IdentifierEnumType is { } idEnum)
                {
                    string idEnumFull = FormatTypeNoTupleNames(idEnum);
                    string idReceiver = "v";
                    if (ChoiceIdGetNeedsRefReceiver(idTarget))
                    {
                        idReceiver = "__cv" + memberIdxStr;
                        w.WriteLine($"var {idReceiver} = v;");
                    }
                    string idGetExpr = FormatChoiceIdGetExpr(coreAssembly, model, modelIndex, member.Symbol, idTarget, idReceiver);
                    idListVar = "__ccids" + memberIdxStr;
                    w.WriteLine($"global::System.Collections.Generic.List<{idEnumFull}>? {idListVar} = null;");
                    using (w.If($"{idGetExpr} is {{ }} __cidSrc{memberIdxStr}"))
                    {
                        w.WriteLine($"{idListVar} = new global::System.Collections.Generic.List<{idEnumFull}>(); foreach (var __ie in __cidSrc{memberIdxStr}) {idListVar}.Add(__ie);");
                    }
                    w.WriteLine($"int __cciIdx{memberIdxStr} = 0;");
                }

                string itemVar = "__cchi" + memberIdxStr;
                using (w.ForEach($"var {itemVar} in {valExpr}"))
                {
                    if (idListVar is not null)
                    {
                        string idCurVar = "__ccid" + memberIdxStr;
                        w.WriteLine($"if ({idListVar} is null || __cciIdx{memberIdxStr} >= {idListVar}.Count) throw new global::System.InvalidOperationException(\"Choice identifier collection for '{EscapeForDoubleQuotedString(member.XmlName)}' has fewer elements than the choice collection.\");");
                        w.WriteLine($"var {idCurVar} = {idListVar}[__cciIdx{memberIdxStr}++];");
                        EmitCoreSingleDispatch(itemVar, isItem: true, idExpr: idCurVar);
                    }
                    else
                    {
                        EmitCoreSingleDispatch(itemVar, isItem: true, idExpr: null);
                    }
                }

                if (idListVar is not null)
                    w.WriteLine($"if ({idListVar} is not null && __cciIdx{memberIdxStr} != {idListVar}.Count) throw new global::System.InvalidOperationException(\"Choice identifier collection for '{EscapeForDoubleQuotedString(member.XmlName)}' has more elements than the choice collection.\");");
            }
            if (trackCycle)
            {
                using (w.Finally())
                {
                    w.WriteLine("__PopCoreCycle(__activeCycles);");
                }
            }
        }

        void EmitCoreSingleDispatch(string valExpr, bool isItem, string? idExpr)
        {
            bool itemCanBeNull = isItem && (TryGetChoiceCollectionItemType(module, member.Type, out var ciType) && ciType is not null && (ciType.IsReferenceType || IsNullableValueType(ciType)));

            if (cp.IdentifierTarget is { } idTarget)
            {
                string idValVar = idExpr ?? ("__ccid" + memberIdxStr);
                if (idExpr is null)
                {
                    string idReceiver = "v";
                    if (ChoiceIdGetNeedsRefReceiver(idTarget))
                    {
                        idReceiver = "__cv" + memberIdxStr;
                        w.WriteLine($"var {idReceiver} = v;");
                    }
                    string idGetExpr = FormatChoiceIdGetExpr(coreAssembly, model, modelIndex, member.Symbol, idTarget, idReceiver);
                    w.WriteLine($"var {idValVar} = {idGetExpr};");
                }
                using (w.Switch(idValVar))
                {
                    for (int bi = 0; bi < cp.Branches.Length; bi++)
                    {
                        var br = cp.Branches[bi];
                        ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                        string actualBrFull = FormatTypeNoTupleNames(actualBr);
                        bool brIsPoly = actualBr is INamedTypeSymbol brNamed && corePolyPlans is not null && corePolyPlans.ContainsKey(NormalizeTupleNamedType(brNamed));
                        string castValExpr = "(" + FormatTypeNoTupleNames(br.BranchType, includeNullable: true) + ")" + valExpr;
                        using (w.Case(br.IdentifierMemberFqn!))
                        using (w.Block())
                        {
                            if (itemCanBeNull)
                            {
                                using (w.If($"{valExpr} is null"))
                                {
                                    if (!br.IsNullable)
                                        w.WriteLine($"throw new global::System.InvalidOperationException(\"Null cannot represent non-nullable choice branch '{EscapeForDoubleQuotedString(br.Name)}'.\");");
                                    else
                                        w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, {Literal(br.Name)}, {Literal(br.NamespaceUri)});");
                                }
                                using (w.Else())
                                {
                                    EmitCoreGuard(valExpr, br, actualBrFull, brIsPoly);
                                    EmitCoreWriteTypedValueElement(w, coreAssembly, module, br.BranchType, castValExpr, Literal(br.Name), Literal(br.NamespaceUri), "__depth + 1", "w", "ignoreNull", "ignoreDefault", qBaseSynExpr, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextType, suffix + "b" + bi.ToString(CultureInfo.InvariantCulture));
                                }
                            }
                            else
                            {
                                EmitCoreGuard(valExpr, br, actualBrFull, brIsPoly);
                                EmitCoreWriteTypedValueElement(w, coreAssembly, module, br.BranchType, castValExpr, Literal(br.Name), Literal(br.NamespaceUri), "__depth + 1", "w", "ignoreNull", "ignoreDefault", qBaseSynExpr, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextType, suffix + "b" + bi.ToString(CultureInfo.InvariantCulture));
                            }
                            w.WriteLine("break;");
                        }
                    }
                    w.WriteLine($"default: throw new global::System.InvalidOperationException(\"Choice identifier value '\" + ((object?){idValVar} ?? \"(null)\") + \"' does not match any declared choice branch.\");");
                }
                return;
            }

            if (itemCanBeNull)
            {
                using (w.If($"{valExpr} is null"))
                {
                    if (cp.Branches.Length == 1 && cp.Branches[0].IsNullable)
                        w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, {Literal(cp.Branches[0].Name)}, {Literal(cp.Branches[0].NamespaceUri)});");
                    else
                        w.WriteLine("throw new global::System.InvalidOperationException(\"Cannot determine XML choice element name for a null item without [XmlChoiceIdentifier].\");");
                }
                using (w.Else())
                {
                    EmitCoreRtDispatch(valExpr);
                }
            }
            else
            {
                EmitCoreRtDispatch(valExpr);
            }

            void EmitCoreRtDispatch(string rValExpr)
            {
                string rtVar = "__ccrt" + suffix;
                w.WriteLine($"var {rtVar} = ((global::System.Object){rValExpr}).GetType();");
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                    string actualBrFull = FormatTypeNoTupleNames(actualBr);
                    string cond = $"{rtVar} == typeof({actualBrFull})";
                    using (bi == 0 ? w.If(cond) : w.ElseIf(cond))
                    {
                        EmitCoreWriteTypedValueElement(w, coreAssembly, module, actualBr, "(" + actualBrFull + ")" + rValExpr, Literal(br.Name), Literal(br.NamespaceUri), "__depth + 1", "w", "ignoreNull", "ignoreDefault", qBaseSynExpr, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextType, suffix + "r" + bi.ToString(CultureInfo.InvariantCulture));
                    }
                }
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                    if (actualBr is not INamedTypeSymbol brNamed || corePolyPlans is null || !corePolyPlans.ContainsKey(NormalizeTupleNamedType(brNamed)))
                        continue;
                    string actualBrFull = FormatTypeNoTupleNames(actualBr);
                    string biStr = bi.ToString(CultureInfo.InvariantCulture);
                    using (w.ElseIf($"(Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) && {rValExpr} is {actualBrFull} __cp{biStr}"))
                    {
                        EmitCoreWriteTypedValueElement(w, coreAssembly, module, actualBr, "__cp" + biStr, Literal(br.Name), Literal(br.NamespaceUri), "__depth + 1", "w", "ignoreNull", "ignoreDefault", qBaseSynExpr, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextType, suffix + "p" + biStr);
                    }
                }
                w.WriteLine($"else throw new global::System.NotSupportedException(\"Runtime type '\" + {rtVar} + \"' is not an allowlisted XML choice branch.\");");
            }
        }

        void EmitCoreGuard(string gValExpr, GeneratedChoiceBranch br, string actualBrFull, bool brIsPoly)
        {
            if (!cp.IsCollection && SymbolEqualityComparer.Default.Equals(UnwrapNullable(coreAssembly, member.Type), UnwrapNullable(coreAssembly, br.BranchType)) &&
                (br.BranchType.IsValueType || br.BranchType.IsSealed))
                return;
            if (brIsPoly)
                w.WriteLine($"if (((global::System.Object){gValExpr}).GetType() != typeof({actualBrFull}) && !((Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) && {gValExpr} is {actualBrFull})) throw new global::System.NotSupportedException(\"Runtime type '\" + ((global::System.Object){gValExpr}).GetType() + \"' does not match selected XML choice branch '{EscapeForDoubleQuotedString(br.Name)}'.\");");
            else
                w.WriteLine($"if (((global::System.Object){gValExpr}).GetType() != typeof({actualBrFull})) throw new global::System.NotSupportedException(\"Runtime type '\" + ((global::System.Object){gValExpr}).GetType() + \"' does not match selected XML choice branch '{EscapeForDoubleQuotedString(br.Name)}'.\");");
        }
    }

    // =========================================================================
    // Pillar 1: Choice Properties — FastRead & CoreReader
    // =========================================================================

    private static bool ChoiceMemberNeedsDispose(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        in FastMember member,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        HashSet<INamedTypeSymbol> readSet,
        bool canPendingBuffer)
    {
        if (member.ChoicePlan is not { } cp) return false;
        for (int bi = 0; bi < cp.Branches.Length; bi++)
        {
            if (TypeNeedsPendingDispose(coreAssembly, module, cp.Branches[bi].BranchType, structModels, hasBuffers, readSet, canPendingBuffer))
                return true;
        }
        return false;
    }

    private static string ChoiceCollectionPendingItemTypeName(INamedTypeSymbol model, int elemIndex) =>
        "__PendingChoiceItem_" + FastMethodName(model) + "_" + elemIndex.ToString(CultureInfo.InvariantCulture);

    private static void EmitChoicePendingItemStructs(
        SourceWriter w,
        INamedTypeSymbol model,
        FastMember[] elemMembers,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        DictReadPlanTable dictReadPlans,
        bool canPendingBuffer,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans)
    {
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        for (int i = 0; i < elemMembers.Length; i++)
        {
            var elem = elemMembers[i];
            if (elem.IsIgnoredWhenReading || elem.ChoicePlan is not { IsCollection: true } cp)
                continue;
            string itemTypeName = ChoiceCollectionPendingItemTypeName(model, i);
            bool needsDispose = ChoiceMemberNeedsDispose(coreAssembly, module, elem, structModels, hasBuffers, readSet, canPendingBuffer);
            using (w.TypeDeclaration($"private struct {itemTypeName}"))
            {
                w.WriteLine("public int Kind;");
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    string pType = PendingType(coreAssembly, module, br.BranchType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans);
                    w.WriteLine($"public {pType} C{bi};");
                    bool isBuf = UsesPendingBuffer(coreAssembly, module, br.BranchType, structModels, canPendingBuffer);
                    var unwrapped = UnwrapNullable(coreAssembly, br.BranchType);
                    bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                    if (br.IsNullable && (isBuf || isNestedStruct) && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)))
                        w.WriteLine($"public bool C{bi}Null;");
                }
                if (needsDispose)
                {
                    using (w.Method("public void Dispose()"))
                    {
                        using (w.Switch("Kind"))
                        {
                            for (int bi = 0; bi < cp.Branches.Length; bi++)
                            {
                                var br = cp.Branches[bi];
                                if (!TypeNeedsPendingDispose(coreAssembly, module, br.BranchType, structModels, hasBuffers, readSet, canPendingBuffer))
                                    continue;
                                w.WriteIndented($"case {bi + 1}: ");
                                EmitDisposePendingField(w, coreAssembly, module, br.BranchType, "C" + bi.ToString(CultureInfo.InvariantCulture), readSet, structModels, hasBuffers, dictReadPlans, canPendingBuffer);
                                w.AppendLine(" break;");
                            }
                        }
                    }
                }
            }
        }
    }

    private static void EmitChoicePendingFields(
        SourceWriter w,
        INamedTypeSymbol model,
        in FastMember elem,
        int i,
        bool isStruct,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        bool canPendingBuffer,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans)
    {
        var cp = elem.ChoicePlan!;
        if (cp.IsCollection)
        {
            string itemTypeName = ChoiceCollectionPendingItemTypeName(model, i);
            w.WriteLine($"public global::System.Collections.Generic.List<{itemTypeName}>? B{i};");
            w.WriteLine($"public bool B{i}Seen;");
            return;
        }
        w.WriteLine($"public int B{i}Kind;");
        for (int bi = 0; bi < cp.Branches.Length; bi++)
        {
            var br = cp.Branches[bi];
            string pType = PendingType(coreAssembly, module, br.BranchType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans);
            bool isBuf = UsesPendingBuffer(coreAssembly, module, br.BranchType, structModels, canPendingBuffer);
            var unwrapped = UnwrapNullable(coreAssembly, br.BranchType);
            bool isNestedModel = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && readModels.Contains(NormalizeTupleNamedType(rawNm));
            bool isNestedStruct = isNestedModel && structModels.Contains(NormalizeTupleNamedType((INamedTypeSymbol)unwrapped));
            bool isNestedClassPending = isNestedModel && !isNestedStruct;
            bool isCol = TryClassifyFastCollection(coreAssembly, module, br.BranchType, out _, out _);
            string init = (!isStruct && !isBuf && !isNestedStruct)
                ? " = " + ((br.BranchType.IsReferenceType || isCol || isNestedClassPending) ? "null!" : "default")
                : "";
            w.WriteLine($"public {pType} B{i}C{bi}{init};");
            if (br.IsNullable && (isBuf || isNestedStruct) && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)))
                w.WriteLine($"public bool B{i}C{bi}Null;");
        }
        w.WriteLine($"public bool B{i}Seen;");
    }

    private static void EmitChoiceDisposeCode(
        SourceWriter w,
        in FastMember elem,
        int i,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> readSet,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        DictReadPlanTable dictReadPlans,
        bool canPendingBuffer)
    {
        if (!ChoiceMemberNeedsDispose(coreAssembly, module, elem, structModels, hasBuffers, readSet, canPendingBuffer))
            return;
        var cp = elem.ChoicePlan!;
        if (cp.IsCollection)
        {
            w.WriteLine($"if (B{i} is not null) for (int __j = 0; __j < B{i}.Count; __j++) {{ var __ci = B{i}[__j]; __ci.Dispose(); }}");
            return;
        }
        using (w.Switch($"B{i.ToString(CultureInfo.InvariantCulture)}Kind"))
        {
            for (int bi = 0; bi < cp.Branches.Length; bi++)
            {
                var br = cp.Branches[bi];
                if (!TypeNeedsPendingDispose(coreAssembly, module, br.BranchType, structModels, hasBuffers, readSet, canPendingBuffer))
                    continue;
                w.WriteIndented($"case {bi + 1}: ");
                EmitDisposePendingField(w, coreAssembly, module, br.BranchType, string.Create(CultureInfo.InvariantCulture, $"B{i}C{bi}"), readSet, structModels, hasBuffers, dictReadPlans, canPendingBuffer);
                w.AppendLine(" break;");
            }
        }
    }

    private static void EmitChoiceReadMember(
        SourceWriter w,
        INamedTypeSymbol model,
        in FastMember member,
        int slot,
        string bufferVar,
        bool packedOrd,
        bool recordMatSeq,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        DictReadPlanTable dictReadPlans,
        ArrayItemPlanTable arrayItemReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans,
        bool supportsUtf8Literals,
        bool canConsumeNilBody,
        bool canFastScalars,
        bool canPendingBuffer,
        bool canResolveTag,
        bool canCaseInsensitiveFastRead,
        bool emitReqCtor,
        bool contextPreserveInitOnly,
        INamedTypeSymbol? contextType,
        string failStmt)
    {
        var cp = member.ChoicePlan!;
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        string tagVar = canResolveTag ? "__local" : "__tag";
        string nsVar = canResolveTag ? "__ns" : "r.NamespaceUri";
        string pfxGuard = canResolveTag ? "" : " && !r.HasNamespacePrefix";
        string ordPush = packedOrd
            ? string.Create(CultureInfo.InvariantCulture, $"p.Ord |= ((ulong){slot} << (p.OrdN * 4)); p.OrdN++;")
            : string.Create(CultureInfo.InvariantCulture, $"p.Ord[p.OrdN] = {slot}; p.OrdN++;");
        string matPush = recordMatSeq
            ? string.Create(CultureInfo.InvariantCulture, $"(p.MatSeq ??= new global::System.Collections.Generic.List<int>()).Add({slot});")
            : "";

        for (int bi = 0; bi < cp.Branches.Length; bi++)
        {
            var br = cp.Branches[bi];
            string tagCheck = canCaseInsensitiveFastRead
                ? "(__ignoreCase ? " + TagEqualsIgnoreCaseExpr(tagVar, br.Name, supportsUtf8Literals) + " : " + TagEqualsExpr(tagVar, br.Name, supportsUtf8Literals) + ")"
                : TagEqualsExpr(tagVar, br.Name, supportsUtf8Literals);
            string nsCheck = br.NamespaceUri.Length == 0
                ? nsVar + " == null"
                : "string.Equals(" + nsVar + ", " + Literal(br.NamespaceUri) + ", global::System.StringComparison.Ordinal)";

            using (w.If($"{tagCheck} && {nsCheck}{pfxGuard}"))
            {
                if (member.IsIgnoredWhenReading)
                {
                    if (!cp.IsCollection)
                        w.WriteLine($"if ({bufferVar}Seen) {failStmt}");
                    w.WriteLine($"if (!r.TrySkipElement(__tag)) {failStmt}");
                    if (!cp.IsCollection)
                        w.WriteLine($"{bufferVar}Seen = true;");
                    w.WriteLine("continue;");
                    continue;
                }

                bool isBuf = UsesPendingBuffer(coreAssembly, module, br.BranchType, structModels, canPendingBuffer);
                var unwrapped = UnwrapNullable(coreAssembly, br.BranchType);
                bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                bool needsNullFlag = br.IsNullable && (isBuf || isNestedStruct) && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType));

                if (!cp.IsCollection)
                {
                    w.WriteLine($"if ({bufferVar}Seen) {failStmt}");
                    string cField = string.Create(CultureInfo.InvariantCulture, $"{bufferVar}C{bi}");
                    string? nullFlag = needsNullFlag ? cField + "Null" : null;
                    w.WriteLine($"{bufferVar}Kind = {bi + 1};");
                    EmitReadTypedValueElement(
                        w, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, cField, nullFlag,
                        readModels, structModels, dictReadPlans, arrayItemReadPlans, activePolyReadPlans, activeUnionReadPlans,
                        supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                        emitReqCtor, contextPreserveInitOnly, contextType, failStmt,
                        string.Create(CultureInfo.InvariantCulture, $"ch{slot}_{bi}"),
                        checkRespectNullable: true, isSetNullable: member.IsSetNullable);
                    w.WriteLine(ordPush);
                    if (matPush.Length > 0) w.WriteLine(matPush);
                    w.WriteLine($"{bufferVar}Seen = true;");
                    w.WriteLine("continue;");
                }
                else
                {
                    string itemTypeName = ChoiceCollectionPendingItemTypeName(model, slot);
                    bool itemNeedsDispose = ChoiceMemberNeedsDispose(coreAssembly, module, member, structModels, hasBuffers, readSet, canPendingBuffer);
                    string ciVar = string.Create(CultureInfo.InvariantCulture, $"__ci{slot}_{bi}");
                    string cField = ciVar + ".C" + bi.ToString(CultureInfo.InvariantCulture);
                    string? nullFlag = needsNullFlag ? cField + "Null" : null;

                    w.WriteLine($"{itemTypeName} {ciVar} = default; {ciVar}.Kind = {bi + 1};");
                    if (itemNeedsDispose)
                    {
                        using (w.Try())
                        {
                            EmitReadTypedValueElement(
                                w, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, cField, nullFlag,
                                readModels, structModels, dictReadPlans, arrayItemReadPlans, activePolyReadPlans, activeUnionReadPlans,
                                supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                                emitReqCtor, contextPreserveInitOnly, contextType,
                                string.Create(CultureInfo.InvariantCulture, $"{{ {ciVar}.Dispose(); {failStmt} }}"),
                                string.Create(CultureInfo.InvariantCulture, $"chc{slot}_{bi}"));
                            w.WriteLine($"({bufferVar} ??= new global::System.Collections.Generic.List<{itemTypeName}>()).Add({ciVar});");
                        }
                        using (w.Catch())
                        {
                            w.WriteLine($"{ciVar}.Dispose(); throw;");
                        }
                    }
                    else
                    {
                        EmitReadTypedValueElement(
                            w, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, cField, nullFlag,
                            readModels, structModels, dictReadPlans, arrayItemReadPlans, activePolyReadPlans, activeUnionReadPlans,
                            supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                            emitReqCtor, contextPreserveInitOnly, contextType, failStmt,
                            string.Create(CultureInfo.InvariantCulture, $"chc{slot}_{bi}"));
                        w.WriteLine($"({bufferVar} ??= new global::System.Collections.Generic.List<{itemTypeName}>()).Add({ciVar});");
                    }
                    string matPart = matPush.Length > 0 ? matPush + " " : "";
                    w.WriteLine($"if (!{bufferVar}Seen) {{ {ordPush} {matPart}{bufferVar}Seen = true; }}");
                    w.WriteLine("continue;");
                }
            }
        }
    }

    private static void EmitChoiceMaterializeMember(
        SourceWriter w,
        INamedTypeSymbol model,
        int modelIndex,
        in FastMember member,
        int i,
        string assignPrefix,
        string assignSuffix,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> leafConvModels,
        DictReadPlanTable dictReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans,
        bool canPendingBuffer,
        INamedTypeSymbol? contextType)
    {
        var cp = member.ChoicePlan!;
        string memberCastType = FormatTypeNoTupleNames(member.Type, includeNullable: true);
        string iStr = i.ToString(CultureInfo.InvariantCulture);

        if (!cp.IsCollection)
        {
            using (w.If($"p.B{iStr}Seen"))
            {
                using (w.Switch($"p.B{iStr}Kind"))
                {
                    for (int bi = 0; bi < cp.Branches.Length; bi++)
                    {
                        var br = cp.Branches[bi];
                        string cField = string.Create(CultureInfo.InvariantCulture, $"p.B{i}C{bi}");
                        bool isBuf = UsesPendingBuffer(coreAssembly, module, br.BranchType, structModels, canPendingBuffer);
                        var unwrapped = UnwrapNullable(coreAssembly, br.BranchType);
                        bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                        string? nullFlag = br.IsNullable && (isBuf || isNestedStruct) && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)) ? cField + "Null" : null;
                        string brFull = FormatTypeNoTupleNames(br.BranchType, includeNullable: true);

                        using (w.Case((bi + 1).ToString(CultureInfo.InvariantCulture)))
                        using (w.Block())
                        {
                            w.WriteLine($"{brFull} __cv{i};");
                            EmitMaterializeTypedValueAssign(
                                w, coreAssembly, module, br.BranchType, cField, nullFlag,
                                string.Create(CultureInfo.InvariantCulture, $"__cv{i} = "), ";",
                                readModels, structModels, leafConvModels, dictReadPlans, activePolyReadPlans, activeUnionReadPlans,
                                canPendingBuffer, contextType, string.Create(CultureInfo.InvariantCulture, $"cm{i}_{bi}"));
                            w.WriteLine($"{assignPrefix}({memberCastType})__cv{i}{assignSuffix}");
                            if (cp.IdentifierTarget is { } idTarget && CanWriteChoiceIdTarget(idTarget) && br.IdentifierMemberFqn is { } idFqn)
                            {
                                var (idPrefix, idSuffix) = FormatChoiceIdSetWrap(coreAssembly, model, modelIndex, member.Symbol, idTarget, "m");
                                w.WriteLine($"{idPrefix}{idFqn}{idSuffix}");
                            }
                            w.WriteLine("break;");
                        }
                    }
                }
            }
            return;
        }

        TryClassifyFastCollection(coreAssembly, module, member.Type, out var colKind, out var colItemType);
        string colItemDisplay = FormatTypeNoTupleNames(colItemType, includeNullable: true);
        bool writeIds = cp.IdentifierTarget is not null && CanWriteChoiceIdTarget(cp.IdentifierTarget) && cp.IdentifierEnumType is not null;
        string idEnumFull = writeIds ? FormatTypeNoTupleNames(cp.IdentifierEnumType!) : "";

        using (w.If($"p.B{iStr} is {{ }} __chList{iStr}"))
        {
            w.WriteLine($"var __items{i} = new global::System.Collections.Generic.List<{colItemDisplay}>(__chList{i}.Count);");
            if (writeIds)
                w.WriteLine($"var __ids{i} = new global::System.Collections.Generic.List<{idEnumFull}>(__chList{i}.Count);");
            using (w.For($"int __j = 0; __j < __chList{iStr}.Count; __j++"))
            {
                w.WriteLine($"var __ci = __chList{i}[__j];");
                using (w.Switch("__ci.Kind"))
                {
                    for (int bi = 0; bi < cp.Branches.Length; bi++)
                    {
                        var br = cp.Branches[bi];
                        string cField = string.Create(CultureInfo.InvariantCulture, $"__ci.C{bi}");
                        bool isBuf = UsesPendingBuffer(coreAssembly, module, br.BranchType, structModels, canPendingBuffer);
                        var unwrapped = UnwrapNullable(coreAssembly, br.BranchType);
                        bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                        string? nullFlag = br.IsNullable && (isBuf || isNestedStruct) && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)) ? cField + "Null" : null;
                        string brFull = FormatTypeNoTupleNames(br.BranchType, includeNullable: true);

                        using (w.Case((bi + 1).ToString(CultureInfo.InvariantCulture)))
                        using (w.Block())
                        {
                            w.WriteLine($"{brFull} __cv{i};");
                            EmitMaterializeTypedValueAssign(
                                w, coreAssembly, module, br.BranchType, cField, nullFlag,
                                string.Create(CultureInfo.InvariantCulture, $"__cv{i} = "), ";",
                                readModels, structModels, leafConvModels, dictReadPlans, activePolyReadPlans, activeUnionReadPlans,
                                canPendingBuffer, contextType, string.Create(CultureInfo.InvariantCulture, $"cmc{i}_{bi}"));
                            w.WriteLine($"__items{i}.Add(({colItemDisplay})__cv{i});");
                            if (writeIds && br.IdentifierMemberFqn is { } idFqn)
                                w.WriteLine($"__ids{i}.Add({idFqn});");
                            w.WriteLine("break;");
                        }
                    }
                }
            }
            w.WriteLine($"{assignPrefix}{FormatCoreMaterializeCollectionExpr(string.Create(CultureInfo.InvariantCulture, $"__items{i}"), colKind)}{assignSuffix}");
            if (writeIds)
            {
                var (idPrefix, idSuffix) = FormatChoiceIdSetWrap(coreAssembly, model, modelIndex, member.Symbol, cp.IdentifierTarget!, "m");
                string idExpr = string.Equals(cp.IdentifierFactoryKind, "Array", StringComparison.Ordinal)
                    ? string.Create(CultureInfo.InvariantCulture, $"__ids{i}.ToArray()")
                    : string.Create(CultureInfo.InvariantCulture, $"__ids{i}");
                w.WriteLine($"{idPrefix}{idExpr}{idSuffix}");
            }
        }
    }

    private static void EmitChoiceCoreReadMember(
        SourceWriter w,
        INamedTypeSymbol model,
        int modelIndex,
        in FastMember member,
        int elemIdx,
        int trackIdx,
        FastReadConstructionPlan plan,
        IPropertySymbol[] metaProps,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> readSet,
        DictCoreReadPlanTable dictCoreReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans,
        bool emitReqCtor,
        INamedTypeSymbol? contextType,
        bool isFirstBranchInLoop)
    {
        var cp = member.ChoicePlan!;
        string memberCastType = FormatTypeNoTupleNames(member.Type, includeNullable: true);
        var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(model, member, modelIndex, plan, metaProps);
        string wordVar = trackIdx >= 0 ? "__seen" + (trackIdx / 64).ToString(CultureInfo.InvariantCulture) : "";
        string bitLit = trackIdx >= 0 ? "(1UL << " + (trackIdx % 64).ToString(CultureInfo.InvariantCulture) + ")" : "";
        string skipStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
            ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 1, 64);"
            : "r.Skip();";

        for (int bi = 0; bi < cp.Branches.Length; bi++)
        {
            var br = cp.Branches[bi];
            string cond = $"string.Equals(r.LocalName, {Literal(br.Name)}, __cmp) && string.Equals(r.NamespaceURI, {Literal(br.NamespaceUri)}, global::System.StringComparison.Ordinal)";
            using ((isFirstBranchInLoop && bi == 0) ? w.If(cond) : w.ElseIf(cond))
            {
                if (member.IsIgnoredWhenReading)
                {
                    if (!cp.IsCollection && trackIdx >= 0)
                    {
                        w.WriteLine($"if (({wordVar} & {bitLit}) != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Duplicate XML element '{EscapeForDoubleQuotedString(br.Name)}'.\");");
                        w.WriteLine($"{wordVar} |= {bitLit};");
                    }
                    w.WriteLine(skipStmt);
                    continue;
                }

                string brFull = FormatTypeNoTupleNames(br.BranchType, includeNullable: true);
                if (!cp.IsCollection)
                {
                    if (trackIdx >= 0)
                    {
                        w.WriteLine($"if (({wordVar} & {bitLit}) != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Duplicate XML element '{EscapeForDoubleQuotedString(br.Name)}'.\");");
                        w.WriteLine($"{wordVar} |= {bitLit};");
                    }
                    w.WriteLine($"{brFull} __cv = default!;");
                    EmitCoreReadTypedValueIntoVar(
                        w, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, "__cv",
                        "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans,
                        emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"crch{elemIdx}_{bi}"));
                    if (!member.IsSetNullable && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)))
                        w.WriteLine($"if (__cv is null && __respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Member '{EscapeForDoubleQuotedString(member.XmlName)}' does not allow a null input.\");");
                    w.WriteLine($"{assignPrefix}({memberCastType})__cv{assignSuffix}");
                    if (cp.IdentifierTarget is { } idTarget && CanWriteChoiceIdTarget(idTarget) && br.IdentifierMemberFqn is { } idFqn)
                    {
                        var (idPrefix, idSuffix) = FormatChoiceIdSetWrap(coreAssembly, model, modelIndex, member.Symbol, idTarget, "__res");
                        w.WriteLine($"{idPrefix}{idFqn}{idSuffix}");
                    }
                }
                else
                {
                    TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out var colItemType);
                    string colItemDisplay = FormatTypeNoTupleNames(colItemType, includeNullable: true);
                    if (trackIdx >= 0)
                        w.WriteLine($"{wordVar} |= {bitLit};");
                    w.WriteLine($"{brFull} __cv = default!;");
                    EmitCoreReadTypedValueIntoVar(
                        w, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, "__cv",
                        "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans,
                        emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"crchc{elemIdx}_{bi}"));
                    w.WriteLine($"(__chCol{elemIdx} ??= new global::System.Collections.Generic.List<{colItemDisplay}>()).Add(({colItemDisplay})__cv);");
                    if (cp.IdentifierTarget is not null && CanWriteChoiceIdTarget(cp.IdentifierTarget) && cp.IdentifierEnumType is not null && br.IdentifierMemberFqn is { } idFqn)
                    {
                        string idEnumFull = FormatTypeNoTupleNames(cp.IdentifierEnumType);
                        w.WriteLine($"(__chIdCol{elemIdx} ??= new global::System.Collections.Generic.List<{idEnumFull}>()).Add({idFqn});");
                    }
                }
            }
        }
    }

    // =========================================================================
    // Pillar 2: Complex [XmlArrayItem] — FastWrite & CoreWriter Helpers
    // =========================================================================

    private static void EmitArrayItemFastWriteHelpers(
        SourceWriter w,
        ArrayItemPlanTable table,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        DictWritePlanTable dictWritePlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans,
        HashSet<INamedTypeSymbol>? cyclicWriteModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        bool hasPolyOrUnion = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
        for (int li = 0; li < table.Levels.Count; li++)
        {
            var level = table.Levels[li];
            string colParamType = FormatNonNullOuterType(UnwrapNullable(coreAssembly, level.CollectionType));
            string depthParam = level.HasDepth ? ", int __depth" : "";
            string qParam = level.InQNameScope ? ", ref __QNameScope __qScope" : "";
            string depthExpr = level.HasDepth ? "__depth + 1" : "2";
            using (w.Method($"private void __WriteArrLevel_{level.Id.ToString(CultureInfo.InvariantCulture)}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {colParamType} __col, string __parentNs{depthParam}, bool ignoreNull, bool ignoreDefault{qParam})"))
            {
                if (level.HasDepth)
                    w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                bool trackCycle = !level.CollectionType.IsValueType && level.InQNameScope;
                if (trackCycle)
                    w.WriteLine("__qScope.PushCycle(__col);");
                using (trackCycle ? w.Try() : SourceWriter.BlockScope.NoOp)
                {
                    w.WriteLine("string? __parentNsOrNull = __parentNs.Length == 0 ? null : __parentNs;");
                    if (level.VariesByUsePropItem)
                    {
                        using (w.If("Options.UseCollectionPropertyNameAsItemName"))
                        {
                            EmitLevelLoop(usePropItem: true);
                        }
                        using (w.Else())
                        {
                            EmitLevelLoop(usePropItem: false);
                        }
                    }
                    else
                    {
                        EmitLevelLoop(usePropItem: false);
                    }
                }
                if (trackCycle)
                {
                    using (w.Finally())
                    {
                        w.WriteLine("__qScope.PopCycle();");
                    }
                }
            }

            void EmitLevelLoop(bool usePropItem)
            {
                string optTag = usePropItem ? "T" : "F";
                using (w.ForEach("var __it in __col"))
                {
                    bool itemCanBeNull = level.DeclaredItemType.IsReferenceType || IsNullableValueType(level.DeclaredItemType);
                    if (itemCanBeNull)
                    {
                        using (w.If("__it is null"))
                        {
                            if (level.NullWriteBranchIndex >= 0)
                            {
                                var nullBr = level.Branches[level.NullWriteBranchIndex];
                                string nName = level.ResolveBranchName(nullBr, usePropItem);
                                string nNs = level.ResolveBranchNs(nullBr, usePropItem);
                                string nullCast = "default(" + FormatTypeNoTupleNames(nullBr.TargetType, includeNullable: true) + ")";
                                EmitWriteTypedValueElement(
                                    w, coreAssembly, module, nullBr.TargetType, nullCast, nName, nNs,
                                    "__parentNsOrNull", depthExpr, supportIndentation, supportsUtf8Literals,
                                    level.InQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels,
                                    dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                                    contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                                    string.Create(CultureInfo.InvariantCulture, $"al{level.Id}n{optTag}"),
                                    nestedArrayLevel: nullBr.NestedLevel);
                            }
                            w.WriteLine("continue;");
                        }
                    }

                    string nonNullIt = IsNullableValueType(level.DeclaredItemType) ? "__it.Value" : "__it";
                    if (level.HasTypedRules)
                    {
                        w.WriteLine($"var __rt = ((global::System.Object){nonNullIt}).GetType();");
                        bool first = true;
                        for (int bi = 0; bi < level.Branches.Length; bi++)
                        {
                            var br = level.Branches[bi];
                            if (!br.IsTypedRule) continue;
                            string bName = level.ResolveBranchName(br, usePropItem);
                            string bNs = level.ResolveBranchNs(br, usePropItem);
                            string actualFull = FormatTypeNoTupleNames(br.ActualTargetType);
                            string cond = $"__rt == typeof({actualFull})";
                            using (first ? w.If(cond) : w.ElseIf(cond))
                            {
                                first = false;
                                EmitWriteTypedValueElement(
                                    w, coreAssembly, module, br.ActualTargetType, "(" + actualFull + ")" + nonNullIt, bName, bNs,
                                    "__parentNsOrNull", depthExpr, supportIndentation, supportsUtf8Literals,
                                    level.InQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels,
                                    dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                                    contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                                    string.Create(CultureInfo.InvariantCulture, $"al{level.Id}_{bi}{optTag}"),
                                    nestedArrayLevel: br.NestedLevel);
                            }
                        }
                        if (level.DefaultBranchIndex >= 0)
                        {
                            var defBr = level.Branches[level.DefaultBranchIndex];
                            string dName = level.ResolveBranchName(defBr, usePropItem);
                            string dNs = level.ResolveBranchNs(defBr, usePropItem);
                            string declFull = FormatTypeNoTupleNames(level.DeclaredActualType);
                            string cond = $"__rt == typeof({declFull})";
                            using (first ? w.If(cond) : w.ElseIf(cond))
                            {
                                first = false;
                                EmitWriteTypedValueElement(
                                    w, coreAssembly, module, level.DeclaredActualType, "(" + declFull + ")" + nonNullIt, dName, dNs,
                                    "__parentNsOrNull", depthExpr, supportIndentation, supportsUtf8Literals,
                                    level.InQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels,
                                    dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                                    contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                                    string.Create(CultureInfo.InvariantCulture, $"al{level.Id}d{optTag}"),
                                    nestedArrayLevel: defBr.NestedLevel);
                            }
                        }
                        w.WriteLine($"else throw new global::System.NotSupportedException(\"Collection item runtime type '\" + __rt + \"' is not declared by [XmlArrayItem] at nesting level {level.NestingLevel}.\");");
                    }
                    else
                    {
                        var br0 = level.Branches[0];
                        string bName = level.ResolveBranchName(br0, usePropItem);
                        string bNs = level.ResolveBranchNs(br0, usePropItem);
                        EmitWriteTypedValueElement(
                            w, coreAssembly, module, br0.ActualTargetType, nonNullIt, bName, bNs,
                            "__parentNsOrNull", depthExpr, supportIndentation, supportsUtf8Literals,
                            level.InQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels,
                            dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                            contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                            string.Create(CultureInfo.InvariantCulture, $"al{level.Id}s{optTag}"),
                            nestedArrayLevel: br0.NestedLevel);
                    }

                    if (level.InQNameScope && hasPolyOrUnion)
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                }
            }
        }
    }

    private static void EmitArrayItemWriteMember(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol model,
        FastMember member,
        int memberIndex,
        ArrayItemLevelPlan level0,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        bool hasPolyOrUnion,
        bool supportIndentation,
        bool supportsUtf8Literals)
    {
        string propAccess = FormatFastMemberAccess(model, member, "o");
        string xmlName = member.XmlName;
        string? childNs = member.NamespaceOrNull;
        bool callerInQScope = qNameScopeModels.Contains(model);
        bool usePolyScope = hasPolyOrUnion && callerInQScope;
        bool dynamicChildPrefix = usePolyScope && childNs is not null;
        bool colCanBeNull = member.Type.IsReferenceType || IsNullableValueType(member.Type);
        string idxStr = memberIndex.ToString(CultureInfo.InvariantCulture);
        string vVar = "__av" + idxStr;
        string dpVar = "__adp" + idxStr;
        string teVar = "__ate" + idxStr;
        string hstVar = "__ahst" + idxStr;
        string depthExpr = level0.HasDepth ? "depth + 1" : "1";

        w.WriteLine($"var {vVar} = {propAccess};");
        if (colCanBeNull)
        {
            using (w.If($"{vVar} is null"))
            {
                if (!member.ArrayIsNullable)
                {
                    string? nullCond = ElementNullWriteCondition(member);
                    if (nullCond is not null)
                    {
                        using (nullCond.Length > 0 ? w.If(nullCond) : SourceWriter.BlockScope.NoOp)
                        {
                            if (!member.IsGetNullable)
                                w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
                            if (member.IsRequired)
                                w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull({Literal(member.XmlName)});");
                        }
                    }
                }
                else
                {
                    EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
                }
            }
            using (w.Else())
            {
                EmitContainerBody(IsNullableValueType(member.Type) ? vVar + ".Value" : vVar);
            }
        }
        else
        {
            EmitContainerBody(vVar);
        }

        void EmitContainerBody(string colExpr)
        {
            if (level0.ColKind == FastCollectionKind.ImmutableArray)
                w.WriteLine($"if ({colExpr}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
            if (supportIndentation)
                w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
            if (usePolyScope)
                w.WriteLine($"int {hstVar} = __qScope.HistoryCount; __qScope.HistoryCount++;");

            if (dynamicChildPrefix)
            {
                EmitScopedOpenTag(w, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, teVar);
            }
            else
            {
                EmitOpenTag(w, member, nsModels, model, supportsUtf8Literals, teVar);
            }

            string levelParentNsArg = dynamicChildPrefix
                ? "(" + dpVar + " is not null ? (" + (nsModels.Contains(model) ? "parentNs ?? string.Empty" : "string.Empty") + ") : " + Literal(member.Namespace) + ")"
                : Literal(member.Namespace);
            string depthArg = level0.HasDepth ? ", " + depthExpr : "";
            string qArg = level0.InQNameScope ? ", ref __qScope" : "";
            w.WriteLine($"__WriteArrLevel_{level0.Id}(ref sb, {colExpr}, {levelParentNsArg}{depthArg}, ignoreNull, ignoreDefault{qArg});");

            if (usePolyScope)
                w.WriteLine($"__qScope.HistoryCount = {hstVar}; if (__qScope.DeclinedCollision) return;");

            using (w.If($"sb.Length > {teVar} + 1"))
            {
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                if (dynamicChildPrefix)
                    EmitScopedCloseTag(w, xmlName, supportsUtf8Literals, dpVar);
                else
                    w.WriteLine($"sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
            }
            using (w.Else())
            {
                w.WriteLine($"sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
            }
            if (supportIndentation)
                w.WriteLine("__wrote = true;");
        }
    }

    private static void EmitArrayItemCoreWriteHelpers(
        SourceWriter w,
        ArrayItemPlanTable table,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> qNameWriteModels,
        DictCoreWritePlanTable dictCoreWritePlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans,
        HashSet<INamedTypeSymbol>? coreCyclic,
        INamedTypeSymbol? contextType)
    {
        for (int li = 0; li < table.Levels.Count; li++)
        {
            var level = table.Levels[li];
            string colParamType = FormatNonNullOuterType(UnwrapNullable(coreAssembly, level.CollectionType));
            string qParam = level.UsesQName ? ", int __qBaseSyn" : "";
            using (w.Method($"private void __WriteCoreArrLevel_{level.Id.ToString(CultureInfo.InvariantCulture)}(global::CoreXml.CoreXmlWriter w, {colParamType} __col, int __depth, bool ignoreNull, bool ignoreDefault, ref global::System.Collections.Generic.List<object>? __activeCycles{qParam})"))
            {
                w.WriteLine("if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                bool trackCycle = !level.CollectionType.IsValueType;
                if (trackCycle)
                    w.WriteLine("__PushCoreCycle(ref __activeCycles, __col);");
                using (trackCycle ? w.Try() : SourceWriter.BlockScope.NoOp)
                {
                    if (level.VariesByUsePropItem)
                    {
                        using (w.If("Options.UseCollectionPropertyNameAsItemName"))
                        {
                            EmitCoreLevelLoop(usePropItem: true);
                        }
                        using (w.Else())
                        {
                            EmitCoreLevelLoop(usePropItem: false);
                        }
                    }
                    else
                    {
                        EmitCoreLevelLoop(usePropItem: false);
                    }
                }
                if (trackCycle)
                {
                    using (w.Finally())
                    {
                        w.WriteLine("__PopCoreCycle(__activeCycles);");
                    }
                }
            }

            void EmitCoreLevelLoop(bool usePropItem)
            {
                string optTag = usePropItem ? "T" : "F";
                string qSynArg = level.UsesQName ? "__qBaseSyn" : "0";
                using (w.ForEach("var __it in __col"))
                {
                    bool itemCanBeNull = level.DeclaredItemType.IsReferenceType || IsNullableValueType(level.DeclaredItemType);
                    if (itemCanBeNull)
                    {
                        using (w.If("__it is null"))
                        {
                            if (level.NullWriteBranchIndex >= 0)
                            {
                                var nullBr = level.Branches[level.NullWriteBranchIndex];
                                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, {Literal(level.ResolveBranchName(nullBr, usePropItem))}, {Literal(level.ResolveBranchNs(nullBr, usePropItem))});");
                            }
                            w.WriteLine("continue;");
                        }
                    }

                    string nonNullIt = IsNullableValueType(level.DeclaredItemType) ? "__it.Value" : "__it";
                    if (level.HasTypedRules)
                    {
                        w.WriteLine($"var __rt = ((global::System.Object){nonNullIt}).GetType();");
                        bool first = true;
                        for (int bi = 0; bi < level.Branches.Length; bi++)
                        {
                            var br = level.Branches[bi];
                            if (!br.IsTypedRule) continue;
                            string actualFull = FormatTypeNoTupleNames(br.ActualTargetType);
                            string cond = $"__rt == typeof({actualFull})";
                            using (first ? w.If(cond) : w.ElseIf(cond))
                            {
                                first = false;
                                EmitCoreWriteTypedValueElement(
                                    w, coreAssembly, module, br.ActualTargetType, "(" + actualFull + ")" + nonNullIt,
                                    Literal(level.ResolveBranchName(br, usePropItem)), Literal(level.ResolveBranchNs(br, usePropItem)),
                                    "__depth + 1", "w", "ignoreNull", "ignoreDefault", qSynArg,
                                    writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic,
                                    contextType, string.Create(CultureInfo.InvariantCulture, $"cal{level.Id}_{bi}{optTag}"),
                                    nestedArrayLevel: br.NestedLevel);
                            }
                        }
                        if (level.DefaultBranchIndex >= 0)
                        {
                            var defBr = level.Branches[level.DefaultBranchIndex];
                            string declFull = FormatTypeNoTupleNames(level.DeclaredActualType);
                            string cond = $"__rt == typeof({declFull})";
                            using (first ? w.If(cond) : w.ElseIf(cond))
                            {
                                first = false;
                                EmitCoreWriteTypedValueElement(
                                    w, coreAssembly, module, level.DeclaredActualType, "(" + declFull + ")" + nonNullIt,
                                    Literal(level.ResolveBranchName(defBr, usePropItem)), Literal(level.ResolveBranchNs(defBr, usePropItem)),
                                    "__depth + 1", "w", "ignoreNull", "ignoreDefault", qSynArg,
                                    writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic,
                                    contextType, string.Create(CultureInfo.InvariantCulture, $"cal{level.Id}d{optTag}"),
                                    nestedArrayLevel: defBr.NestedLevel);
                            }
                        }
                        w.WriteLine($"else throw new global::System.NotSupportedException(\"Collection item runtime type '\" + __rt + \"' is not declared by [XmlArrayItem] at nesting level {level.NestingLevel}.\");");
                    }
                    else
                    {
                        var br0 = level.Branches[0];
                        EmitCoreWriteTypedValueElement(
                            w, coreAssembly, module, br0.ActualTargetType, nonNullIt,
                            Literal(level.ResolveBranchName(br0, usePropItem)), Literal(level.ResolveBranchNs(br0, usePropItem)),
                            "__depth + 1", "w", "ignoreNull", "ignoreDefault", qSynArg,
                            writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic,
                            contextType, string.Create(CultureInfo.InvariantCulture, $"cal{level.Id}s{optTag}"),
                            nestedArrayLevel: br0.NestedLevel);
                    }
                }
            }
        }
    }

    private static void EmitArrayItemCoreWriteMember(
        SourceWriter w,
        INamedTypeSymbol model,
        FastMember member,
        int memberIndex,
        ArrayItemLevelPlan level0,
        bool ownerHasActiveCycles,
        string qBaseSynExpr)
    {
        string propAccess = FormatFastMemberAccess(model, member, "v");
        string vVar = "__cav" + memberIndex.ToString(CultureInfo.InvariantCulture);
        bool colCanBeNull = member.Type.IsReferenceType || IsNullableValueType(member.Type);

        w.WriteLine($"var {vVar} = {propAccess};");
        if (colCanBeNull)
        {
            using (w.If($"{vVar} is null"))
            {
                string? nullCond = ElementNullWriteCondition(member);
                if (nullCond is not null)
                {
                    using (nullCond.Length > 0 ? w.If(nullCond) : SourceWriter.BlockScope.NoOp)
                    {
                        if (!member.IsGetNullable)
                            w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
                        if (!member.ArrayIsNullable)
                        {
                            if (member.IsRequired)
                                w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull({Literal(member.XmlName)});");
                        }
                        else
                        {
                            w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, {Literal(member.XmlName)}, {Literal(member.Namespace)});");
                        }
                    }
                }
            }
            using (w.Else())
            {
                EmitCoreBody(IsNullableValueType(member.Type) ? vVar + ".Value" : vVar);
            }
        }
        else
        {
            EmitCoreBody(vVar);
        }

        void EmitCoreBody(string colExpr)
        {
            if (level0.ColKind == FastCollectionKind.ImmutableArray)
                w.WriteLine($"if ({colExpr}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
            if (!ownerHasActiveCycles)
                w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
            w.WriteLine($"w.WriteStartElement({Literal(member.XmlName)}, {Literal(member.Namespace)});");
            string qArg = level0.UsesQName ? ", " + qBaseSynExpr : "";
            w.WriteLine($"__WriteCoreArrLevel_{level0.Id}(w, {colExpr}, __depth + 1, ignoreNull, ignoreDefault, ref __activeCycles{qArg});");
            w.WriteLine("w.WriteEndElement();");
        }
    }

    // =========================================================================
    // Pillar 2: Complex [XmlArrayItem] — FastRead & CoreReader Helpers
    // =========================================================================

    private static void EmitArrayItemFastReadHelpers(
        SourceWriter w,
        ArrayItemPlanTable table,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        HashSet<INamedTypeSymbol> leafConvModels,
        DictReadPlanTable dictReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans,
        bool supportsUtf8Literals,
        bool canConsumeNilBody,
        bool canFastScalars,
        bool canPendingBuffer,
        bool canResolveTag,
        bool emitReqCtor,
        bool contextPreserveInitOnly,
        INamedTypeSymbol? contextType)
    {
        bool hasPolyOrUnion = (activePolyReadPlans is { Count: > 0 }) || (activeUnionReadPlans is { Count: > 0 });
        string pctxParam = hasPolyOrUnion ? ", in __PolyReadCtx __pctx" : "";
        string reqCtorParam = emitReqCtor ? ", bool __respectReqCtor" : "";
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);

        for (int li = 0; li < table.Levels.Count; li++)
        {
            var level = table.Levels[li];
            string levelIdStr = level.Id.ToString(CultureInfo.InvariantCulture);
            string itemStruct = "__PendingArrItem_" + levelIdStr;

            // 1. Struct __PendingArrItem_<Id>
            using (w.TypeDeclaration($"private struct {itemStruct}"))
            {
                w.WriteLine("public int Kind;");
                for (int bi = 0; bi < level.Branches.Length; bi++)
                {
                    var br = level.Branches[bi];
                    if (br.NestedLevel is { } nl)
                    {
                        w.WriteLine($"public global::System.Collections.Generic.List<__PendingArrItem_{nl.Id}>? B{bi};");
                    }
                    else
                    {
                        string pType = PendingType(coreAssembly, module, br.TargetType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans);
                        w.WriteLine($"public {pType} B{bi};");
                        bool isBuf = UsesPendingBuffer(coreAssembly, module, br.TargetType, structModels, canPendingBuffer);
                        var unwrapped = UnwrapNullable(coreAssembly, br.TargetType);
                        bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                        if (br.IsNullableRule && (isBuf || isNestedStruct) && (br.TargetType.IsReferenceType || IsNullableValueType(br.TargetType)))
                            w.WriteLine($"public bool B{bi}Null;");
                    }
                }
                if (level.NeedsDispose)
                {
                    using (w.Method("public void Dispose()"))
                    {
                        using (w.Switch("Kind"))
                        {
                            for (int bi = 0; bi < level.Branches.Length; bi++)
                            {
                                var br = level.Branches[bi];
                                if (br.NestedLevel is { } nl)
                                {
                                    if (!nl.NeedsDispose) continue;
                                    w.WriteLine($"case {bi + 1}: if (B{bi} is not null) __DisposeArrLevel_{nl.Id}(B{bi}); break;");
                                }
                                else if (TypeNeedsPendingDispose(coreAssembly, module, br.TargetType, structModels, hasBuffers, readSet, canPendingBuffer))
                                {
                                    w.WriteIndented($"case {bi + 1}: ");
                                    EmitDisposePendingField(w, coreAssembly, module, br.TargetType, "B" + bi.ToString(CultureInfo.InvariantCulture), readSet, structModels, hasBuffers, dictReadPlans, canPendingBuffer);
                                    w.AppendLine(" break;");
                                }
                            }
                        }
                    }
                }
            }

            // 2. Dispose helper
            if (level.NeedsDispose)
            {
                using (w.Method($"private static void __DisposeArrLevel_{levelIdStr}(global::System.Collections.Generic.List<{itemStruct}> list)"))
                {
                    w.WriteLine("for (int __i = 0; __i < list.Count; __i++) { var __x = list[__i]; __x.Dispose(); }");
                }
            }

            // 3. ReadArrLevel_<Id>
            string failStmt = level.NeedsDispose ? "goto __fail;" : "return null;";
            using (w.Method($"private static global::System.Collections.Generic.List<{itemStruct}>? ReadArrLevel_{levelIdStr}(ref global::CoreXml.Internal.FastXmlReader r{pctxParam}, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{reqCtorParam})"))
            {
                w.WriteLine($"var __list = new global::System.Collections.Generic.List<{itemStruct}>();");
                w.WriteLine("if (r.IsSelfClosing) return __list;");
                using (level.NeedsDispose ? w.Try() : SourceWriter.BlockScope.NoOp)
                {
                    using (w.While("true"))
                    {
                        w.WriteLine($"if (!r.NextTag(out var __it)) {{ if (__it.Length == 0 || r.StructuralError) {failStmt} break; }}");
                        if (canResolveTag)
                            w.WriteLine($"if (!r.TryResolveElementTag(__it, out var __itLocal, out var __itNs)) {failStmt}");
                        string tagVar = canResolveTag ? "__itLocal" : "__it";
                        string nsVar = canResolveTag ? "__itNs" : "r.NamespaceUri";
                        string pfxGuard = canResolveTag ? "" : " && !r.HasNamespacePrefix";

                        var orderedIndices = new List<int>(level.Branches.Length);
                        for (int bi = 0; bi < level.Branches.Length; bi++)
                            if (level.Branches[bi].IsTypedRule) orderedIndices.Add(bi);
                        for (int bi = 0; bi < level.Branches.Length; bi++)
                            if (!level.Branches[bi].IsTypedRule) orderedIndices.Add(bi);

                        for (int oi = 0; oi < orderedIndices.Count; oi++)
                        {
                            int bi = orderedIndices[oi];
                            var br = level.Branches[bi];
                            string tagCond;
                            if (br.ExplicitName is not null || !level.VariesByUsePropItem)
                            {
                                tagCond = TagEqualsExpr(tagVar, level.ResolveBranchName(br, usePropItem: false), supportsUtf8Literals);
                            }
                            else
                            {
                                string nTrue = level.ResolveBranchName(br, usePropItem: true);
                                string nFalse = level.ResolveBranchName(br, usePropItem: false);
                                tagCond = string.Equals(nTrue, nFalse, StringComparison.Ordinal)
                                    ? TagEqualsExpr(tagVar, nFalse, supportsUtf8Literals)
                                    : "(__usePropItem ? " + TagEqualsExpr(tagVar, nTrue, supportsUtf8Literals) + " : " + TagEqualsExpr(tagVar, nFalse, supportsUtf8Literals) + ")";
                            }

                            string nsCond;
                            if (br.ExplicitNs is not null || !level.VariesByUsePropItem)
                            {
                                string fixedNs = level.ResolveBranchNs(br, usePropItem: false);
                                nsCond = fixedNs.Length == 0 ? nsVar + " == null" : "string.Equals(" + nsVar + ", " + Literal(fixedNs) + ", global::System.StringComparison.Ordinal)";
                            }
                            else
                            {
                                string nsTrue = level.ResolveBranchNs(br, usePropItem: true);
                                string nsFalse = level.ResolveBranchNs(br, usePropItem: false);
                                if (string.Equals(nsTrue, nsFalse, StringComparison.Ordinal))
                                    nsCond = nsFalse.Length == 0 ? nsVar + " == null" : "string.Equals(" + nsVar + ", " + Literal(nsFalse) + ", global::System.StringComparison.Ordinal)";
                                else
                                    nsCond = "(__usePropItem ? " + (nsTrue.Length == 0 ? nsVar + " == null" : "string.Equals(" + nsVar + ", " + Literal(nsTrue) + ", global::System.StringComparison.Ordinal)")
                                        + " : " + (nsFalse.Length == 0 ? nsVar + " == null" : "string.Equals(" + nsVar + ", " + Literal(nsFalse) + ", global::System.StringComparison.Ordinal)") + ")";
                            }

                            string cond = $"{tagCond} && {nsCond}{pfxGuard}";
                            using (oi == 0 ? w.If(cond) : w.ElseIf(cond))
                            {
                                w.WriteLine($"{itemStruct} __item = default; __item.Kind = {bi + 1};");
                                string fieldTarget = "__item.B" + bi.ToString(CultureInfo.InvariantCulture);
                                bool isBuf = br.NestedLevel is null && UsesPendingBuffer(coreAssembly, module, br.TargetType, structModels, canPendingBuffer);
                                var unwrapped = UnwrapNullable(coreAssembly, br.TargetType);
                                bool isNestedStruct = br.NestedLevel is null && unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                                string? nullFlag = br.IsNullableRule && (isBuf || isNestedStruct) && (br.TargetType.IsReferenceType || IsNullableValueType(br.TargetType)) ? fieldTarget + "Null" : null;

                                if (level.NeedsDispose)
                                {
                                    using (w.Try())
                                    {
                                        EmitReadTypedValueElement(
                                            w, coreAssembly, module, br.TargetType, allowNil: br.IsNullableRule, fieldTarget, nullFlag,
                                            readModels, structModels, dictReadPlans, table, activePolyReadPlans, activeUnionReadPlans,
                                            supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                                            emitReqCtor, contextPreserveInitOnly, contextType, "{ __item.Dispose(); goto __fail; }",
                                            string.Create(CultureInfo.InvariantCulture, $"ar{level.Id}_{bi}"),
                                            nestedArrayLevel: br.NestedLevel);
                                        w.WriteLine("__list.Add(__item);");
                                    }
                                    using (w.Catch())
                                    {
                                        w.WriteLine("__item.Dispose(); throw;");
                                    }
                                }
                                else
                                {
                                    EmitReadTypedValueElement(
                                        w, coreAssembly, module, br.TargetType, allowNil: br.IsNullableRule, fieldTarget, nullFlag,
                                        readModels, structModels, dictReadPlans, table, activePolyReadPlans, activeUnionReadPlans,
                                        supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                                        emitReqCtor, contextPreserveInitOnly, contextType, failStmt,
                                        string.Create(CultureInfo.InvariantCulture, $"ar{level.Id}_{bi}"),
                                        nestedArrayLevel: br.NestedLevel);
                                    w.WriteLine("__list.Add(__item);");
                                }
                            }
                        }
                        w.WriteLine($"else {{ if (__disallowOpt || !r.TrySkipElement(__it)) {failStmt} }}");
                    }
                    w.WriteLine($"if (r.StructuralError) {failStmt}");
                    w.WriteReturn("__list");
                }
                if (level.NeedsDispose)
                {
                    using (w.Catch())
                    {
                        w.WriteLine($"__DisposeArrLevel_{level.Id}(__list); throw;");
                    }
                    w.WriteLine($"__fail: __DisposeArrLevel_{level.Id}(__list); return null;");
                }
            }

            // 4. MaterializeArrLevel_<Id>
            string colReturnType = FormatNonNullOuterType(UnwrapNullable(coreAssembly, level.CollectionType));
            string declItemFull = FormatTypeNoTupleNames(level.DeclaredItemType, includeNullable: true);
            string mods = level.NeedsInstanceMaterialize ? "private " : "private static ";
            string xmlParam = level.UsesXmlForLeafConv ? ", global::System.ReadOnlySpan<byte> __xml" : "";
            using (w.Method($"{mods}{colReturnType} MaterializeArrLevel_{levelIdStr}(global::System.Collections.Generic.List<{itemStruct}> __pending{xmlParam})"))
            {
                w.WriteLine($"var __items = new global::System.Collections.Generic.List<{declItemFull}>(__pending.Count);");
                using (w.For("int __i = 0; __i < __pending.Count; __i++"))
                {
                    w.WriteLine("var __pi = __pending[__i];");
                    using (w.Switch("__pi.Kind"))
                    {
                        for (int bi = 0; bi < level.Branches.Length; bi++)
                        {
                            var br = level.Branches[bi];
                            string fieldExpr = "__pi.B" + bi.ToString(CultureInfo.InvariantCulture);
                            bool isBuf = br.NestedLevel is null && UsesPendingBuffer(coreAssembly, module, br.TargetType, structModels, canPendingBuffer);
                            var unwrapped = UnwrapNullable(coreAssembly, br.TargetType);
                            bool isNestedStruct = br.NestedLevel is null && unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                            string? nullFlag = br.IsNullableRule && (isBuf || isNestedStruct) && (br.TargetType.IsReferenceType || IsNullableValueType(br.TargetType)) ? fieldExpr + "Null" : null;
                            string brFull = FormatTypeNoTupleNames(br.TargetType, includeNullable: true);

                            using (w.Case((bi + 1).ToString(CultureInfo.InvariantCulture)))
                            using (w.Block())
                            {
                                w.WriteLine($"{brFull} __mv;");
                                EmitMaterializeTypedValueAssign(
                                    w, coreAssembly, module, br.TargetType, fieldExpr, nullFlag, "__mv = ", ";",
                                    readModels, structModels, leafConvModels, dictReadPlans, activePolyReadPlans, activeUnionReadPlans,
                                    canPendingBuffer, contextType, string.Create(CultureInfo.InvariantCulture, $"am{level.Id}_{bi}"),
                                    nestedArrayLevel: br.NestedLevel);
                                w.WriteLine($"__items.Add(({declItemFull})__mv);");
                                w.WriteLine("break;");
                            }
                        }
                    }
                }
                w.WriteReturn(FormatCoreMaterializeCollectionExpr("__items", level.ColKind));
            }
        }
    }

    private static void EmitArrayItemCoreReadHelpers(
        SourceWriter w,
        ArrayItemPlanTable table,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> readSet,
        DictCoreReadPlanTable dictCoreReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans,
        bool emitReqCtor,
        INamedTypeSymbol? contextType)
    {
        string reqCtorParam = emitReqCtor ? ", bool __respectReqCtor" : "";
        string skipStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
            ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 1, 64);"
            : "r.Skip();";

        for (int li = 0; li < table.Levels.Count; li++)
        {
            var level = table.Levels[li];
            string colReturnType = FormatNonNullOuterType(UnwrapNullable(coreAssembly, level.CollectionType));
            string declItemFull = FormatTypeNoTupleNames(level.DeclaredItemType, includeNullable: true);

            using (w.Method($"private {colReturnType} __ReadCoreArrLevel_{level.Id.ToString(CultureInfo.InvariantCulture)}(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{reqCtorParam})"))
            {
                w.WriteLine("if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                w.WriteLine($"var __items = new global::System.Collections.Generic.List<{declItemFull}>();");
                w.WriteLine("bool __empty = r.IsEmptyElement;");
                w.WriteLine("r.ReadStartElement();");
                using (w.If("!__empty"))
                {
                    using (w.While("r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement"))
                    {
                        w.WriteLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                        using (w.If("r.NodeType == global::CoreXml.CoreXmlNodeType.Element"))
                        {
                            var orderedIndices = new List<int>(level.Branches.Length);
                            for (int bi = 0; bi < level.Branches.Length; bi++)
                                if (level.Branches[bi].IsTypedRule) orderedIndices.Add(bi);
                            for (int bi = 0; bi < level.Branches.Length; bi++)
                                if (!level.Branches[bi].IsTypedRule) orderedIndices.Add(bi);

                            for (int oi = 0; oi < orderedIndices.Count; oi++)
                            {
                                int bi = orderedIndices[oi];
                                var br = level.Branches[bi];
                                string expectedNameExpr = (br.ExplicitName is not null || !level.VariesByUsePropItem)
                                    ? Literal(level.ResolveBranchName(br, usePropItem: false))
                                    : "(__usePropItem ? " + Literal(level.ResolveBranchName(br, usePropItem: true)) + " : " + Literal(level.ResolveBranchName(br, usePropItem: false)) + ")";
                                string expectedNsExpr = (br.ExplicitNs is not null || !level.VariesByUsePropItem)
                                    ? Literal(level.ResolveBranchNs(br, usePropItem: false))
                                    : "(__usePropItem ? " + Literal(level.ResolveBranchNs(br, usePropItem: true)) + " : " + Literal(level.ResolveBranchNs(br, usePropItem: false)) + ")";
                                string brFull = FormatTypeNoTupleNames(br.TargetType, includeNullable: true);
                                string cond = $"string.Equals(r.LocalName, {expectedNameExpr}, global::System.StringComparison.Ordinal) && string.Equals(r.NamespaceURI, {expectedNsExpr}, global::System.StringComparison.Ordinal)";

                                using (oi == 0 ? w.If(cond) : w.ElseIf(cond))
                                {
                                    w.WriteLine($"{brFull} __iv = default!;");
                                    EmitCoreReadTypedValueIntoVar(
                                        w, coreAssembly, module, br.TargetType, allowNil: br.IsNullableRule, "__iv",
                                        "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans,
                                        emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"car{level.Id}_{bi}"),
                                        nestedArrayLevel: br.NestedLevel);
                                    w.WriteLine($"__items.Add(({declItemFull})__iv);");
                                }
                            }
                            w.WriteLine($"else {{ if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); {skipStmt} }}");
                            w.WriteLine("continue;");
                        }
                        using (w.If("r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace"))
                        {
                            w.WriteLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in a collection element.\");");
                        }
                        w.WriteLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                    }
                    w.WriteLine("r.ReadEndElement();");
                }
                w.WriteReturn(FormatCoreMaterializeCollectionExpr("__items", level.ColKind));
            }
        }
    }

    // =========================================================================
    // PipeStream Small-Payload Helpers for Unions, Choices, and Complex Arrays
    // =========================================================================

    private static void EmitUnionSmallPipeHelper(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol unionModel,
        UnionPlanSpec plan,
        HashSet<INamedTypeSymbol> writeSet,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec> activeUnionWritePlans)
    {
        string full = FormatTypeNoTupleNames(unionModel);
        string simple = FastMethodName(unionModel);
        bool isStruct = unionModel.TypeKind == TypeKind.Struct;
        string paramMod = isStruct ? "in " : "";

        using (w.Method($"private static bool __IsSmallPipeUnion_{simple}({paramMod}{full} o, ref int __rem, int __d)"))
        {
            w.WriteLine("if (__d > 32 || (__rem -= 128) <= 0) return false;");
            int idx = 0;
            if (!plan.ImplementsIUnion)
            {
                if (plan.HasHasValue)
                    w.WriteLine("if (!o.HasValue) return true;");
                for (int ci = 0; ci < plan.Cases.Length; ci++)
                {
                    var c = plan.Cases[ci];
                    string outType = c.TryGetOutTypeDisplay ?? FormatTypeNoTupleNames(c.CaseType, includeNullable: true);
                    string cVar = "__puc" + ci.ToString(CultureInfo.InvariantCulture);
                    using (w.If($"o.TryGetValue(out {outType} {cVar})"))
                    {
                        EmitPolyPipeMemberCheck(w, coreAssembly, module, c.CaseType, cVar, writeSet, activePolyWritePlans!, ref idx, activeUnionWritePlans);
                        w.WriteReturn("true");
                    }
                }
                w.WriteReturn("true");
            }
            else
            {
                if (plan.HasPublicValueProperty)
                    w.WriteLine("object? __uv = o.Value;");
                else if (isStruct)
                    w.WriteLine("object? __uv = __ReadIUnionValue(in o);");
                else
                    w.WriteLine("object? __uv = ((global::System.Runtime.CompilerServices.IUnion)o).Value;");
                w.WriteLine("if (__uv is null) return true;");
                w.WriteLine("var __rt = __uv.GetType();");
                for (int ci = 0; ci < plan.Cases.Length; ci++)
                {
                    var c = plan.Cases[ci];
                    ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                    string actualFull = FormatTypeNoTupleNames(actualCase);
                    string cVar = "__puc" + ci.ToString(CultureInfo.InvariantCulture);
                    using (w.If($"__rt == typeof({actualFull})"))
                    {
                        w.WriteLine($"var {cVar} = ({actualFull})__uv;");
                        EmitPolyPipeMemberCheck(w, coreAssembly, module, actualCase, cVar, writeSet, activePolyWritePlans!, ref idx, activeUnionWritePlans);
                        w.WriteReturn("true");
                    }
                }
                w.WriteReturn("false");
            }
        }
    }

    private static void EmitChoicePipeMemberCheck(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        in FastMember member,
        string expr,
        HashSet<INamedTypeSymbol> writeSet,
        Dictionary<INamedTypeSymbol, PolymorphicPlan> activePolyWritePlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans,
        ref int idx)
    {
        var cp = member.ChoicePlan!;
        string id = (idx++).ToString(CultureInfo.InvariantCulture);
        if (!cp.IsCollection)
        {
            string cv = "__pch" + id;
            bool canBeNull = member.Type.IsReferenceType || IsNullableValueType(member.Type);
            using (canBeNull ? w.If($"{expr} is {{ }} {cv}") : w.Block())
            {
                if (!canBeNull)
                    w.WriteLine($"var {cv} = {expr};");
                EmitChoiceValuePipeDispatch(w, coreAssembly, module, cp, cv, UnwrapNullable(coreAssembly, member.Type), writeSet, activePolyWritePlans, activeUnionWritePlans, ref idx);
            }
            return;
        }
        bool anyNullableBranch = false;
        for (int bi = 0; bi < cp.Branches.Length; bi++)
            if (cp.Branches[bi].IsNullable) { anyNullableBranch = true; break; }
        bool allowNullInPipe = cp.IdentifierTarget is not null ? anyNullableBranch : (cp.Branches.Length == 1 && cp.Branches[0].IsNullable);
        string colVar = "__pchc" + id;
        string itVar = "__pchi" + id;
        ITypeSymbol colElemType = TryGetChoiceCollectionItemType(module, member.Type, out var ciType) && ciType is not null
            ? UnwrapNullable(coreAssembly, ciType)
            : member.Type;
        using (w.If($"{expr} is {{ }} {colVar}"))
        {
            w.WriteLine($"int {colVar}n = 0;");
            using (w.ForEach($"var {itVar} in {colVar}"))
            {
                w.WriteLine($"if (++{colVar}n > 32 || (__rem -= 32) <= 0) return false;");
                w.WriteLine($"if ({itVar} is null) {{ {(allowNullInPipe ? "continue;" : "return false;")} }}");
                EmitChoiceValuePipeDispatch(w, coreAssembly, module, cp, itVar, colElemType, writeSet, activePolyWritePlans, activeUnionWritePlans, ref idx);
            }
        }
    }

    private static void EmitChoiceValuePipeDispatch(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        GeneratedChoicePlan cp,
        string valVar,
        ITypeSymbol valUnwrappedType,
        HashSet<INamedTypeSymbol> writeSet,
        Dictionary<INamedTypeSymbol, PolymorphicPlan> activePolyWritePlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans,
        ref int idx)
    {
        string rtVar = "__pcrt" + (idx++).ToString(CultureInfo.InvariantCulture);
        w.WriteLine($"var {rtVar} = ((global::System.Object){valVar}).GetType();");
        var seenTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        bool first = true;
        for (int bi = 0; bi < cp.Branches.Length; bi++)
        {
            var br = cp.Branches[bi];
            ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
            if (!seenTypes.Add(actualBr)) continue;
            string actualFull = FormatTypeNoTupleNames(actualBr);
            string bv = "__pcbv" + (idx++).ToString(CultureInfo.InvariantCulture);
            string assignExpr = SymbolEqualityComparer.Default.Equals(valUnwrappedType, actualBr)
                ? valVar
                : $"({actualFull})(global::System.Object){valVar}";
            using (first ? w.If($"{rtVar} == typeof({actualFull})") : w.ElseIf($"{rtVar} == typeof({actualFull})"))
            {
                w.WriteLine($"var {bv} = {assignExpr};");
                first = false;
                EmitPolyPipeMemberCheck(w, coreAssembly, module, actualBr, bv, writeSet, activePolyWritePlans, ref idx, activeUnionWritePlans);
            }
        }
        w.WriteLine("else return false;");
    }

    private static void EmitComplexArrayPipeMemberCheck(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol colType,
        GeneratedArrayItemRule[] rules,
        int nestingLevel,
        string expr,
        HashSet<INamedTypeSymbol> writeSet,
        Dictionary<INamedTypeSymbol, PolymorphicPlan> activePolyWritePlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans,
        ref int idx)
    {
        if (!TryClassifyFastCollection(coreAssembly, module, colType, out var colKind, out var declaredItemType))
        {
            w.WriteReturn("false");
            return;
        }
        string id = (idx++).ToString(CultureInfo.InvariantCulture);
        string cv = "__pac" + id;
        string iv = "__pai" + id;
        bool openAsBlock = colKind == FastCollectionKind.ImmutableArray && !IsNullableValueType(colType);
        using (openAsBlock ? w.Block() : w.If($"{expr} is {{ }} {cv}"))
        {
            if (colKind == FastCollectionKind.ImmutableArray)
            {
                if (!IsNullableValueType(colType))
                    w.WriteLine($"var {cv} = {expr};");
                w.WriteIf($"{cv}.IsDefault || {cv}.Length > 32", "return false;");
            }
            else if (colKind == FastCollectionKind.Array)
            {
                w.WriteIf($"{cv}.Length > 32", "return false;");
            }
            else if (colKind is FastCollectionKind.ExactList or FastCollectionKind.ObjectModelCollection or FastCollectionKind.ReadOnlyCollection or FastCollectionKind.FrozenSet)
            {
                w.WriteIf($"{cv}.Count > 32", "return false;");
            }
            else
            {
                w.WriteLine($"int {cv}n = 0;");
            }

            using (w.ForEach($"var {iv} in {cv}"))
            {
                if (colKind != FastCollectionKind.ImmutableArray &&
                    colKind != FastCollectionKind.Array &&
                    colKind is not (FastCollectionKind.ExactList or FastCollectionKind.ObjectModelCollection or FastCollectionKind.ReadOnlyCollection or FastCollectionKind.FrozenSet))
                {
                    w.WriteIf($"++{cv}n > 32", "return false;");
                }
                w.WriteLine("if ((__rem -= 32) <= 0) return false;");
                bool hasTyped = false;
                var levelRules = new List<GeneratedArrayItemRule>();
                GeneratedArrayItemRule? defaultRule = null;
                for (int i = 0; i < rules.Length; i++)
                {
                    if (rules[i].NestingLevel != nestingLevel) continue;
                    levelRules.Add(rules[i]);
                    if (rules[i].ItemType is not null) hasTyped = true;
                    else defaultRule = rules[i];
                }

                if (hasTyped)
                {
                    string rtVar = "__part" + (idx++).ToString(CultureInfo.InvariantCulture);
                    if (declaredItemType.IsReferenceType || IsNullableValueType(declaredItemType))
                        w.WriteLine($"if ({iv} is null) continue;");
                    w.WriteLine($"var {rtVar} = ((global::System.Object){iv}).GetType();");
                    bool first = true;
                    for (int ri = 0; ri < levelRules.Count; ri++)
                    {
                        var r = levelRules[ri];
                        if (r.ItemType is null) continue;
                        ITypeSymbol actualT = UnwrapNullable(coreAssembly, r.ItemType);
                        string actualFull = FormatTypeNoTupleNames(actualT);
                        string bv = "__pab" + (idx++).ToString(CultureInfo.InvariantCulture);
                        using (first ? w.If($"{rtVar} == typeof({actualFull})") : w.ElseIf($"{rtVar} == typeof({actualFull})"))
                        {
                            w.WriteLine($"var {bv} = ({actualFull}){iv};");
                            first = false;
                            if (HasAnyRuleAtOrAboveLevel(rules, nestingLevel + 1) && TryClassifyFastCollection(coreAssembly, module, actualT, out _, out _))
                                EmitComplexArrayPipeMemberCheck(w, coreAssembly, module, actualT, rules, nestingLevel + 1, bv, writeSet, activePolyWritePlans, activeUnionWritePlans, ref idx);
                            else
                                EmitPolyPipeMemberCheck(w, coreAssembly, module, actualT, bv, writeSet, activePolyWritePlans, ref idx, activeUnionWritePlans);
                        }
                    }
                    if (defaultRule is not null)
                    {
                        ITypeSymbol actualDecl = UnwrapNullable(coreAssembly, declaredItemType);
                        string declFull = FormatTypeNoTupleNames(actualDecl);
                        string bv = "__pabd" + (idx++).ToString(CultureInfo.InvariantCulture);
                        using (first ? w.If($"{rtVar} == typeof({declFull})") : w.ElseIf($"{rtVar} == typeof({declFull})"))
                        {
                            w.WriteLine($"var {bv} = ({declFull}){iv};");
                            first = false;
                            if (HasAnyRuleAtOrAboveLevel(rules, nestingLevel + 1) && TryClassifyFastCollection(coreAssembly, module, actualDecl, out _, out _))
                                EmitComplexArrayPipeMemberCheck(w, coreAssembly, module, actualDecl, rules, nestingLevel + 1, bv, writeSet, activePolyWritePlans, activeUnionWritePlans, ref idx);
                            else
                                EmitPolyPipeMemberCheck(w, coreAssembly, module, actualDecl, bv, writeSet, activePolyWritePlans, ref idx, activeUnionWritePlans);
                        }
                    }
                    w.WriteLine("else return false;");
                }
                else if (HasAnyRuleAtOrAboveLevel(rules, nestingLevel + 1) && TryClassifyFastCollection(coreAssembly, module, declaredItemType, out _, out _))
                {
                    EmitComplexArrayPipeMemberCheck(w, coreAssembly, module, declaredItemType, rules, nestingLevel + 1, iv, writeSet, activePolyWritePlans, activeUnionWritePlans, ref idx);
                }
                else
                {
                    EmitPolyPipeMemberCheck(w, coreAssembly, module, declaredItemType, iv, writeSet, activePolyWritePlans, ref idx, activeUnionWritePlans);
                }
            }
        }
    }
}
