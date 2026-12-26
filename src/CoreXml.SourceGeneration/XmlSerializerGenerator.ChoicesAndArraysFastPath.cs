using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    // =========================================================================
    // CoreXmlReader Helper for Union Discriminator Attribute Validation
    // =========================================================================

    private static void EmitCoreReadUnionSupportHelpers(StringBuilder b)
    {
        b.AppendLine("private static void __ValidateCoreUnionDiscAttrs(global::CoreXml.CoreXmlReader r, bool disallowUnmapped, string discLocal, string discNs) {");
        b.AppendLine("    if (!disallowUnmapped || !r.HasAttributes) return;");
        b.AppendLine("    if (r.MoveToFirstAttribute()) {");
        b.AppendLine("        do {");
        b.AppendLine("            string __ans = r.NamespaceURI;");
        b.AppendLine("            if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
        b.AppendLine("            if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal)) continue;");
        b.AppendLine("            if (string.Equals(r.LocalName, discLocal, global::System.StringComparison.Ordinal) && string.Equals(__ans, discNs, global::System.StringComparison.Ordinal)) continue;");
        b.AppendLine("            global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
        b.AppendLine("        } while (r.MoveToNextAttribute());");
        b.AppendLine("        r.MoveToElement();");
        b.AppendLine("    }");
        b.AppendLine("}");
    }

    // =========================================================================
    // Pillar 1: Choice Properties — FastWrite & CoreWriter
    // =========================================================================

    private static void EmitChoiceWriteMember(
        StringBuilder b,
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
        string vVar = "__chv" + memberIndex.ToString(CultureInfo.InvariantCulture);
        bool canBeNull = member.Type.IsReferenceType || IsNullableValueType(member.Type);
        bool callerInQNameScope = qNameScopeModels.Contains(model);
        bool hasPolyOrUnion = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
        string parentNsExpr = nsModels.Contains(model) ? "parentNs" : "null";
        string depthExpr = (supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(model))) ? "depth + 1" : "1";
        string? wroteStmt = supportIndentation ? "__wrote = true;" : null;

        void EmitNullBranch(string ind)
        {
            string? nullCond = ElementNullWriteCondition(member);
            if (nullCond is null) return;
            if (nullCond.Length > 0)
            {
                b.Append(ind).Append("if (").Append(nullCond).AppendLine(") {");
                ind += "    ";
            }
            if (!member.IsGetNullable)
            {
                b.Append(ind).Append("if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(")
                    .Append(Literal($"Member '{member.XmlName}' does not allow a null getter result.")).AppendLine(");");
            }
            if (member.IsRequired)
            {
                b.Append(ind).Append("global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull(").Append(Literal(member.XmlName)).AppendLine(");");
            }
            if (nullCond.Length > 0)
            {
                ind = ind.Substring(0, ind.Length - 4);
                b.Append(ind).AppendLine("}");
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

        b.Append("var ").Append(vVar).Append(" = ").Append(propAccess).AppendLine(";");
        if (canBeNull)
        {
            b.Append("if (").Append(vVar).AppendLine(" is null) {");
            EmitNullBranch("    ");
            b.Append(nonNullGuard.Length > 0 ? "} else if (" + nonNullGuard + ") {" : "} else {").AppendLine();
            EmitChoiceNonNullBody("    ", IsNullableValueType(member.Type) ? vVar + ".Value" : vVar);
            b.AppendLine("}");
        }
        else if (nonNullGuard.Length > 0)
        {
            b.Append("if (").Append(nonNullGuard).AppendLine(") {");
            EmitChoiceNonNullBody("    ", vVar);
            b.AppendLine("}");
        }
        else
        {
            EmitChoiceNonNullBody("", vVar);
        }

        void EmitChoiceNonNullBody(string ind, string valExpr)
        {
            if (!cp.IsCollection)
            {
                EmitSingleChoiceDispatch(ind, valExpr, isItem: false, idExpr: null);
                return;
            }

            // Collection choice
            bool trackCycle = !member.Type.IsValueType;
            if (trackCycle && callerInQNameScope)
            {
                b.Append(ind).Append("__qScope.PushCycle(").Append(valExpr).AppendLine(");");
                b.Append(ind).AppendLine("try {");
                ind += "    ";
            }

            string? idListVar = null;
            if (cp.IdentifierTarget is { } idTarget && cp.IdentifierEnumType is { } idEnum)
            {
                string idEnumFull = FormatTypeNoTupleNames(idEnum);
                string idReceiver = "o";
                if (ChoiceIdGetNeedsRefReceiver(idTarget))
                {
                    idReceiver = "__co" + memberIndex.ToString(CultureInfo.InvariantCulture);
                    b.Append(ind).Append("var ").Append(idReceiver).AppendLine(" = o;");
                }
                string idGetExpr = FormatChoiceIdGetExpr(coreAssembly, model, modelIndex, member.Symbol, idTarget, idReceiver);
                idListVar = "__cids" + memberIndex.ToString(CultureInfo.InvariantCulture);
                b.Append(ind).Append("global::System.Collections.Generic.List<").Append(idEnumFull).Append(">? ").Append(idListVar).AppendLine(" = null;");
                b.Append(ind).Append("if (").Append(idGetExpr).Append(" is { } __idSrc").Append(memberIndex).AppendLine(") {");
                b.Append(ind).Append("    ").Append(idListVar).Append(" = new global::System.Collections.Generic.List<").Append(idEnumFull).Append(">(); foreach (var __ie in __idSrc").Append(memberIndex).Append(") ").Append(idListVar).AppendLine(".Add(__ie);");
                b.Append(ind).AppendLine("}");
                b.Append(ind).Append("int __ciIdx").Append(memberIndex).AppendLine(" = 0;");
            }

            string itemVar = "__chi" + memberIndex.ToString(CultureInfo.InvariantCulture);
            b.Append(ind).Append("foreach (var ").Append(itemVar).Append(" in ").Append(valExpr).AppendLine(") {");
            if (idListVar is not null)
            {
                string idCurVar = "__cid" + memberIndex.ToString(CultureInfo.InvariantCulture);
                b.Append(ind).Append("    if (").Append(idListVar).Append(" is null || __ciIdx").Append(memberIndex).Append(" >= ").Append(idListVar).Append(".Count) throw new global::System.InvalidOperationException(\"Choice identifier collection for '").Append(EscapeForDoubleQuotedString(member.XmlName)).AppendLine("' has fewer elements than the choice collection.\");");
                b.Append(ind).Append("    var ").Append(idCurVar).Append(" = ").Append(idListVar).Append("[__ciIdx").Append(memberIndex).AppendLine("++];");
                EmitSingleChoiceDispatch(ind + "    ", itemVar, isItem: true, idExpr: idCurVar);
            }
            else
            {
                EmitSingleChoiceDispatch(ind + "    ", itemVar, isItem: true, idExpr: null);
            }
            b.Append(ind).AppendLine("}");

            if (idListVar is not null)
            {
                b.Append(ind).Append("if (").Append(idListVar).Append(" is not null && __ciIdx").Append(memberIndex).Append(" != ").Append(idListVar).Append(".Count) throw new global::System.InvalidOperationException(\"Choice identifier collection for '").Append(EscapeForDoubleQuotedString(member.XmlName)).AppendLine("' has more elements than the choice collection.\");");
            }

            if (trackCycle && callerInQNameScope)
            {
                ind = ind.Substring(0, ind.Length - 4);
                b.Append(ind).AppendLine("} finally { __qScope.PopCycle(); }");
            }
        }

        void EmitSingleChoiceDispatch(string ind, string valExpr, bool isItem, string? idExpr)
        {
            bool itemCanBeNull = isItem && (TryGetChoiceCollectionItemType(module, member.Type, out var ciType) && ciType is not null && (ciType.IsReferenceType || IsNullableValueType(ciType)));

            if (cp.IdentifierTarget is { } idTarget)
            {
                string idValVar = idExpr ?? ("__cid" + memberIndex.ToString(CultureInfo.InvariantCulture));
                if (idExpr is null)
                {
                    string idReceiver = "o";
                    if (ChoiceIdGetNeedsRefReceiver(idTarget))
                    {
                        idReceiver = "__co" + memberIndex.ToString(CultureInfo.InvariantCulture);
                        b.Append(ind).Append("var ").Append(idReceiver).AppendLine(" = o;");
                    }
                    string idGetExpr = FormatChoiceIdGetExpr(coreAssembly, model, modelIndex, member.Symbol, idTarget, idReceiver);
                    b.Append(ind).Append("var ").Append(idValVar).Append(" = ").Append(idGetExpr).AppendLine(";");
                }
                b.Append(ind).Append("switch (").Append(idValVar).AppendLine(") {");
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                    string actualBrFull = FormatTypeNoTupleNames(actualBr);
                    bool brIsPoly = actualBr is INamedTypeSymbol brNamed && activePolyWritePlans is not null && activePolyWritePlans.ContainsKey(NormalizeTupleNamedType(brNamed));
                    string castValExpr = "(" + FormatTypeNoTupleNames(br.BranchType, includeNullable: true) + ")" + valExpr;
                    b.Append(ind).Append("    case ").Append(br.IdentifierMemberFqn).AppendLine(": {");
                    if (itemCanBeNull)
                    {
                        b.Append(ind).Append("        if (").Append(valExpr).AppendLine(" is null) {");
                        if (!br.IsNullable)
                        {
                            b.Append(ind).Append("            throw new global::System.InvalidOperationException(\"Null cannot represent non-nullable choice branch '").Append(EscapeForDoubleQuotedString(br.Name)).AppendLine("'.\");");
                        }
                        else
                        {
                            EmitWriteTypedValueElement(
                                b, coreAssembly, module, br.BranchType, "default(" + FormatTypeNoTupleNames(br.BranchType, includeNullable: true) + ")",
                                br.Name, br.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                                callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                                activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                                contextPropertyNamingPolicy, contextType, suffix + "n" + bi.ToString(CultureInfo.InvariantCulture),
                                ind + "            ", itemWroteStmt: wroteStmt);
                        }
                        b.Append(ind).AppendLine("        } else {");
                        EmitChoiceRuntimeTypeGuard(ind + "            ", valExpr, br, actualBrFull, brIsPoly);
                        EmitWriteTypedValueElement(
                            b, coreAssembly, module, br.BranchType, castValExpr,
                            br.Name, br.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                            callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                            activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                            contextPropertyNamingPolicy, contextType, suffix + "b" + bi.ToString(CultureInfo.InvariantCulture),
                            ind + "            ", itemWroteStmt: wroteStmt);
                        b.Append(ind).AppendLine("        }");
                    }
                    else
                    {
                        EmitChoiceRuntimeTypeGuard(ind + "        ", valExpr, br, actualBrFull, brIsPoly);
                        EmitWriteTypedValueElement(
                            b, coreAssembly, module, br.BranchType, castValExpr,
                            br.Name, br.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                            callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                            activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                            contextPropertyNamingPolicy, contextType, suffix + "b" + bi.ToString(CultureInfo.InvariantCulture),
                            ind + "        ", itemWroteStmt: wroteStmt);
                    }
                    b.Append(ind).AppendLine("        break;");
                    b.Append(ind).AppendLine("    }");
                }
                b.Append(ind).Append("    default: throw new global::System.InvalidOperationException(\"Choice identifier value '\" + ((object?)").Append(idValVar).AppendLine(" ?? \"(null)\") + \"' does not match any declared choice branch.\");");
                b.Append(ind).AppendLine("}");
                return;
            }

            // No [XmlChoiceIdentifier]: dispatch by exact runtime type (plus polymorphic fallback when enabled)
            if (itemCanBeNull)
            {
                b.Append(ind).Append("if (").Append(valExpr).AppendLine(" is null) {");
                if (cp.Branches.Length == 1 && cp.Branches[0].IsNullable)
                {
                    var br0 = cp.Branches[0];
                    EmitWriteTypedValueElement(
                        b, coreAssembly, module, br0.BranchType, "default(" + FormatTypeNoTupleNames(br0.BranchType, includeNullable: true) + ")",
                        br0.Name, br0.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                        callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                        activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                        contextPropertyNamingPolicy, contextType, suffix + "n0",
                        ind + "    ", itemWroteStmt: wroteStmt);
                }
                else
                {
                    b.Append(ind).AppendLine("    throw new global::System.InvalidOperationException(\"Cannot determine XML choice element name for a null item without [XmlChoiceIdentifier].\");");
                }
                b.Append(ind).AppendLine("} else {");
                EmitRuntimeTypeChoiceDispatch(ind + "    ", valExpr);
                b.Append(ind).AppendLine("}");
            }
            else
            {
                EmitRuntimeTypeChoiceDispatch(ind, valExpr);
            }

            void EmitRuntimeTypeChoiceDispatch(string rInd, string rValExpr)
            {
                string rtVar = "__crt" + suffix;
                b.Append(rInd).Append("var ").Append(rtVar).Append(" = ((global::System.Object)").Append(rValExpr).AppendLine(").GetType();");
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                    string actualBrFull = FormatTypeNoTupleNames(actualBr);
                    b.Append(rInd).Append(bi == 0 ? "if (" : "else if (").Append(rtVar).Append(" == typeof(").Append(actualBrFull).AppendLine(")) {");
                    EmitWriteTypedValueElement(
                        b, coreAssembly, module, actualBr, "(" + actualBrFull + ")" + rValExpr,
                        br.Name, br.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                        callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                        activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                        contextPropertyNamingPolicy, contextType, suffix + "r" + bi.ToString(CultureInfo.InvariantCulture),
                        rInd + "    ", itemWroteStmt: wroteStmt);
                    b.Append(rInd).AppendLine("}");
                }
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                    if (actualBr is not INamedTypeSymbol brNamed || activePolyWritePlans is null || !activePolyWritePlans.ContainsKey(NormalizeTupleNamedType(brNamed)))
                        continue;
                    string actualBrFull = FormatTypeNoTupleNames(actualBr);
                    b.Append(rInd).Append("else if ((Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) && ")
                        .Append(rValExpr).Append(" is ").Append(actualBrFull).Append(" __cp").Append(bi).AppendLine(") {");
                    EmitWriteTypedValueElement(
                        b, coreAssembly, module, actualBr, "__cp" + bi.ToString(CultureInfo.InvariantCulture),
                        br.Name, br.NamespaceUri, parentNsExpr, depthExpr, supportIndentation, supportsUtf8Literals,
                        callerInQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                        activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, contextPreserveInitOnly,
                        contextPropertyNamingPolicy, contextType, suffix + "p" + bi.ToString(CultureInfo.InvariantCulture),
                        rInd + "    ", itemWroteStmt: wroteStmt);
                    b.Append(rInd).AppendLine("}");
                }
                b.Append(rInd).Append("else throw new global::System.NotSupportedException(\"Runtime type '\" + ").Append(rtVar).AppendLine(" + \"' is not an allowlisted XML choice branch.\");");
            }
        }

        void EmitChoiceRuntimeTypeGuard(string gInd, string gValExpr, GeneratedChoiceBranch br, string actualBrFull, bool brIsPoly)
        {
            // When member type is already statically identical to non-polymorphic sealed/struct branch type, guard is trivially true.
            if (!cp.IsCollection && SymbolEqualityComparer.Default.Equals(UnwrapNullable(coreAssembly, member.Type), UnwrapNullable(coreAssembly, br.BranchType)) &&
                (br.BranchType.IsValueType || br.BranchType.IsSealed))
                return;
            if (brIsPoly)
            {
                b.Append(gInd).Append("if (((global::System.Object)").Append(gValExpr).Append(").GetType() != typeof(").Append(actualBrFull)
                    .Append(") && !((Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) && ").Append(gValExpr).Append(" is ").Append(actualBrFull)
                    .Append(")) throw new global::System.NotSupportedException(\"Runtime type '\" + ((global::System.Object)").Append(gValExpr)
                    .Append(").GetType() + \"' does not match selected XML choice branch '").Append(EscapeForDoubleQuotedString(br.Name)).AppendLine("'.\");");
            }
            else
            {
                b.Append(gInd).Append("if (((global::System.Object)").Append(gValExpr).Append(").GetType() != typeof(").Append(actualBrFull)
                    .Append(")) throw new global::System.NotSupportedException(\"Runtime type '\" + ((global::System.Object)").Append(gValExpr)
                    .Append(").GetType() + \"' does not match selected XML choice branch '").Append(EscapeForDoubleQuotedString(br.Name)).AppendLine("'.\");");
            }
        }
    }

    private static void EmitChoiceCoreWriteMember(
        StringBuilder b,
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
        string vVar = "__cchv" + memberIndex.ToString(CultureInfo.InvariantCulture);
        bool canBeNull = member.Type.IsReferenceType || IsNullableValueType(member.Type);

        void EmitNullBranch(string ind)
        {
            string? nullCond = ElementNullWriteCondition(member);
            if (nullCond is null) return;
            if (nullCond.Length > 0) { b.Append(ind).Append("if (").Append(nullCond).AppendLine(") {"); ind += "    "; }
            if (!member.IsGetNullable)
                b.Append(ind).Append("if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(").Append(Literal($"Member '{member.XmlName}' does not allow a null getter result.")).AppendLine(");");
            if (member.IsRequired)
                b.Append(ind).Append("global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull(").Append(Literal(member.XmlName)).AppendLine(");");
            if (nullCond.Length > 0) { ind = ind.Substring(0, ind.Length - 4); b.Append(ind).AppendLine("}"); }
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

        b.Append("var ").Append(vVar).Append(" = ").Append(propAccess).AppendLine(";");
        if (canBeNull)
        {
            b.Append("if (").Append(vVar).AppendLine(" is null) {");
            EmitNullBranch("    ");
            b.Append(nonNullGuard.Length > 0 ? "} else if (" + nonNullGuard + ") {" : "} else {").AppendLine();
            EmitCoreChoiceNonNull("    ", IsNullableValueType(member.Type) ? vVar + ".Value" : vVar);
            b.AppendLine("}");
        }
        else if (nonNullGuard.Length > 0)
        {
            b.Append("if (").Append(nonNullGuard).AppendLine(") {");
            EmitCoreChoiceNonNull("    ", vVar);
            b.AppendLine("}");
        }
        else
        {
            EmitCoreChoiceNonNull("", vVar);
        }

        void EmitCoreChoiceNonNull(string ind, string valExpr)
        {
            if (!cp.IsCollection)
            {
                EmitCoreSingleDispatch(ind, valExpr, isItem: false, idExpr: null);
                return;
            }

            bool trackCycle = !member.Type.IsValueType;
            if (trackCycle && !ownerHasActiveCycles)
                b.Append(ind).AppendLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
            if (trackCycle)
            {
                b.Append(ind).Append("__PushCoreCycle(ref __activeCycles, ").Append(valExpr).AppendLine(");");
                b.Append(ind).AppendLine("try {");
                ind += "    ";
            }

            string? idListVar = null;
            if (cp.IdentifierTarget is { } idTarget && cp.IdentifierEnumType is { } idEnum)
            {
                string idEnumFull = FormatTypeNoTupleNames(idEnum);
                string idReceiver = "v";
                if (ChoiceIdGetNeedsRefReceiver(idTarget))
                {
                    idReceiver = "__cv" + memberIndex.ToString(CultureInfo.InvariantCulture);
                    b.Append(ind).Append("var ").Append(idReceiver).AppendLine(" = v;");
                }
                string idGetExpr = FormatChoiceIdGetExpr(coreAssembly, model, modelIndex, member.Symbol, idTarget, idReceiver);
                idListVar = "__ccids" + memberIndex.ToString(CultureInfo.InvariantCulture);
                b.Append(ind).Append("global::System.Collections.Generic.List<").Append(idEnumFull).Append(">? ").Append(idListVar).AppendLine(" = null;");
                b.Append(ind).Append("if (").Append(idGetExpr).Append(" is { } __cidSrc").Append(memberIndex).AppendLine(") {");
                b.Append(ind).Append("    ").Append(idListVar).Append(" = new global::System.Collections.Generic.List<").Append(idEnumFull).Append(">(); foreach (var __ie in __cidSrc").Append(memberIndex).Append(") ").Append(idListVar).AppendLine(".Add(__ie);");
                b.Append(ind).AppendLine("}");
                b.Append(ind).Append("int __cciIdx").Append(memberIndex).AppendLine(" = 0;");
            }

            string itemVar = "__cchi" + memberIndex.ToString(CultureInfo.InvariantCulture);
            b.Append(ind).Append("foreach (var ").Append(itemVar).Append(" in ").Append(valExpr).AppendLine(") {");
            if (idListVar is not null)
            {
                string idCurVar = "__ccid" + memberIndex.ToString(CultureInfo.InvariantCulture);
                b.Append(ind).Append("    if (").Append(idListVar).Append(" is null || __cciIdx").Append(memberIndex).Append(" >= ").Append(idListVar).Append(".Count) throw new global::System.InvalidOperationException(\"Choice identifier collection for '").Append(EscapeForDoubleQuotedString(member.XmlName)).AppendLine("' has fewer elements than the choice collection.\");");
                b.Append(ind).Append("    var ").Append(idCurVar).Append(" = ").Append(idListVar).Append("[__cciIdx").Append(memberIndex).AppendLine("++];");
                EmitCoreSingleDispatch(ind + "    ", itemVar, isItem: true, idExpr: idCurVar);
            }
            else
            {
                EmitCoreSingleDispatch(ind + "    ", itemVar, isItem: true, idExpr: null);
            }
            b.Append(ind).AppendLine("}");

            if (idListVar is not null)
            {
                b.Append(ind).Append("if (").Append(idListVar).Append(" is not null && __cciIdx").Append(memberIndex).Append(" != ").Append(idListVar).Append(".Count) throw new global::System.InvalidOperationException(\"Choice identifier collection for '").Append(EscapeForDoubleQuotedString(member.XmlName)).AppendLine("' has more elements than the choice collection.\");");
            }

            if (trackCycle)
            {
                ind = ind.Substring(0, ind.Length - 4);
                b.Append(ind).AppendLine("} finally { __PopCoreCycle(__activeCycles); }");
            }
        }

        void EmitCoreSingleDispatch(string ind, string valExpr, bool isItem, string? idExpr)
        {
            bool itemCanBeNull = isItem && (TryGetChoiceCollectionItemType(module, member.Type, out var ciType) && ciType is not null && (ciType.IsReferenceType || IsNullableValueType(ciType)));

            if (cp.IdentifierTarget is { } idTarget)
            {
                string idValVar = idExpr ?? ("__ccid" + memberIndex.ToString(CultureInfo.InvariantCulture));
                if (idExpr is null)
                {
                    string idReceiver = "v";
                    if (ChoiceIdGetNeedsRefReceiver(idTarget))
                    {
                        idReceiver = "__cv" + memberIndex.ToString(CultureInfo.InvariantCulture);
                        b.Append(ind).Append("var ").Append(idReceiver).AppendLine(" = v;");
                    }
                    string idGetExpr = FormatChoiceIdGetExpr(coreAssembly, model, modelIndex, member.Symbol, idTarget, idReceiver);
                    b.Append(ind).Append("var ").Append(idValVar).Append(" = ").Append(idGetExpr).AppendLine(";");
                }
                b.Append(ind).Append("switch (").Append(idValVar).AppendLine(") {");
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                    string actualBrFull = FormatTypeNoTupleNames(actualBr);
                    bool brIsPoly = actualBr is INamedTypeSymbol brNamed && corePolyPlans is not null && corePolyPlans.ContainsKey(NormalizeTupleNamedType(brNamed));
                    string castValExpr = "(" + FormatTypeNoTupleNames(br.BranchType, includeNullable: true) + ")" + valExpr;
                    b.Append(ind).Append("    case ").Append(br.IdentifierMemberFqn).AppendLine(": {");
                    if (itemCanBeNull)
                    {
                        b.Append(ind).Append("        if (").Append(valExpr).AppendLine(" is null) {");
                        if (!br.IsNullable)
                            b.Append(ind).Append("            throw new global::System.InvalidOperationException(\"Null cannot represent non-nullable choice branch '").Append(EscapeForDoubleQuotedString(br.Name)).AppendLine("'.\");");
                        else
                            b.Append(ind).Append("            global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, ").Append(Literal(br.Name)).Append(", ").Append(Literal(br.NamespaceUri)).AppendLine(");");
                        b.Append(ind).AppendLine("        } else {");
                        EmitCoreGuard(ind + "            ", valExpr, br, actualBrFull, brIsPoly);
                        EmitCoreWriteTypedValueElement(b, coreAssembly, module, br.BranchType, castValExpr, Literal(br.Name), Literal(br.NamespaceUri), "__depth + 1", "w", "ignoreNull", "ignoreDefault", qBaseSynExpr, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextType, suffix + "b" + bi.ToString(CultureInfo.InvariantCulture), ind + "            ");
                        b.Append(ind).AppendLine("        }");
                    }
                    else
                    {
                        EmitCoreGuard(ind + "        ", valExpr, br, actualBrFull, brIsPoly);
                        EmitCoreWriteTypedValueElement(b, coreAssembly, module, br.BranchType, castValExpr, Literal(br.Name), Literal(br.NamespaceUri), "__depth + 1", "w", "ignoreNull", "ignoreDefault", qBaseSynExpr, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextType, suffix + "b" + bi.ToString(CultureInfo.InvariantCulture), ind + "        ");
                    }
                    b.Append(ind).AppendLine("        break;");
                    b.Append(ind).AppendLine("    }");
                }
                b.Append(ind).Append("    default: throw new global::System.InvalidOperationException(\"Choice identifier value '\" + ((object?)").Append(idValVar).AppendLine(" ?? \"(null)\") + \"' does not match any declared choice branch.\");");
                b.Append(ind).AppendLine("}");
                return;
            }

            if (itemCanBeNull)
            {
                b.Append(ind).Append("if (").Append(valExpr).AppendLine(" is null) {");
                if (cp.Branches.Length == 1 && cp.Branches[0].IsNullable)
                    b.Append(ind).Append("    global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, ").Append(Literal(cp.Branches[0].Name)).Append(", ").Append(Literal(cp.Branches[0].NamespaceUri)).AppendLine(");");
                else
                    b.Append(ind).AppendLine("    throw new global::System.InvalidOperationException(\"Cannot determine XML choice element name for a null item without [XmlChoiceIdentifier].\");");
                b.Append(ind).AppendLine("} else {");
                EmitCoreRtDispatch(ind + "    ", valExpr);
                b.Append(ind).AppendLine("}");
            }
            else
            {
                EmitCoreRtDispatch(ind, valExpr);
            }

            void EmitCoreRtDispatch(string rInd, string rValExpr)
            {
                string rtVar = "__ccrt" + suffix;
                b.Append(rInd).Append("var ").Append(rtVar).Append(" = ((global::System.Object)").Append(rValExpr).AppendLine(").GetType();");
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                    string actualBrFull = FormatTypeNoTupleNames(actualBr);
                    b.Append(rInd).Append(bi == 0 ? "if (" : "else if (").Append(rtVar).Append(" == typeof(").Append(actualBrFull).AppendLine(")) {");
                    EmitCoreWriteTypedValueElement(b, coreAssembly, module, actualBr, "(" + actualBrFull + ")" + rValExpr, Literal(br.Name), Literal(br.NamespaceUri), "__depth + 1", "w", "ignoreNull", "ignoreDefault", qBaseSynExpr, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextType, suffix + "r" + bi.ToString(CultureInfo.InvariantCulture), rInd + "    ");
                    b.Append(rInd).AppendLine("}");
                }
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    ITypeSymbol actualBr = UnwrapNullable(coreAssembly, br.BranchType);
                    if (actualBr is not INamedTypeSymbol brNamed || corePolyPlans is null || !corePolyPlans.ContainsKey(NormalizeTupleNamedType(brNamed)))
                        continue;
                    string actualBrFull = FormatTypeNoTupleNames(actualBr);
                    b.Append(rInd).Append("else if ((Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) && ").Append(rValExpr).Append(" is ").Append(actualBrFull).Append(" __cp").Append(bi).AppendLine(") {");
                    EmitCoreWriteTypedValueElement(b, coreAssembly, module, actualBr, "__cp" + bi.ToString(CultureInfo.InvariantCulture), Literal(br.Name), Literal(br.NamespaceUri), "__depth + 1", "w", "ignoreNull", "ignoreDefault", qBaseSynExpr, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextType, suffix + "p" + bi.ToString(CultureInfo.InvariantCulture), rInd + "    ");
                    b.Append(rInd).AppendLine("}");
                }
                b.Append(rInd).Append("else throw new global::System.NotSupportedException(\"Runtime type '\" + ").Append(rtVar).AppendLine(" + \"' is not an allowlisted XML choice branch.\");");
            }
        }

        void EmitCoreGuard(string gInd, string gValExpr, GeneratedChoiceBranch br, string actualBrFull, bool brIsPoly)
        {
            if (!cp.IsCollection && SymbolEqualityComparer.Default.Equals(UnwrapNullable(coreAssembly, member.Type), UnwrapNullable(coreAssembly, br.BranchType)) &&
                (br.BranchType.IsValueType || br.BranchType.IsSealed))
                return;
            if (brIsPoly)
            {
                b.Append(gInd).Append("if (((global::System.Object)").Append(gValExpr).Append(").GetType() != typeof(").Append(actualBrFull)
                    .Append(") && !((Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) && ").Append(gValExpr).Append(" is ").Append(actualBrFull)
                    .Append(")) throw new global::System.NotSupportedException(\"Runtime type '\" + ((global::System.Object)").Append(gValExpr)
                    .Append(").GetType() + \"' does not match selected XML choice branch '").Append(EscapeForDoubleQuotedString(br.Name)).AppendLine("'.\");");
            }
            else
            {
                b.Append(gInd).Append("if (((global::System.Object)").Append(gValExpr).Append(").GetType() != typeof(").Append(actualBrFull)
                    .Append(")) throw new global::System.NotSupportedException(\"Runtime type '\" + ((global::System.Object)").Append(gValExpr)
                    .Append(").GetType() + \"' does not match selected XML choice branch '").Append(EscapeForDoubleQuotedString(br.Name)).AppendLine("'.\");");
            }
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
        StringBuilder b,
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
            b.Append("private struct ").Append(itemTypeName).AppendLine(" {");
            b.AppendLine("    public int Kind;");
            for (int bi = 0; bi < cp.Branches.Length; bi++)
            {
                var br = cp.Branches[bi];
                string pType = PendingType(coreAssembly, module, br.BranchType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans);
                b.Append("    public ").Append(pType).Append(" C").Append(bi).AppendLine(";");
                bool isBuf = UsesPendingBuffer(coreAssembly, module, br.BranchType, structModels, canPendingBuffer);
                var unwrapped = UnwrapNullable(coreAssembly, br.BranchType);
                bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                if (br.IsNullable && (isBuf || isNestedStruct) && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)))
                    b.Append("    public bool C").Append(bi).AppendLine("Null;");
            }
            if (needsDispose)
            {
                b.AppendLine("    public void Dispose() {");
                b.AppendLine("        switch (Kind) {");
                for (int bi = 0; bi < cp.Branches.Length; bi++)
                {
                    var br = cp.Branches[bi];
                    if (!TypeNeedsPendingDispose(coreAssembly, module, br.BranchType, structModels, hasBuffers, readSet, canPendingBuffer))
                        continue;
                    b.Append("            case ").Append(bi + 1).Append(": ");
                    EmitDisposePendingField(b, coreAssembly, module, br.BranchType, "C" + bi.ToString(CultureInfo.InvariantCulture), readSet, structModels, hasBuffers, dictReadPlans, canPendingBuffer, "");
                    b.AppendLine(" break;");
                }
                b.AppendLine("        }");
                b.AppendLine("    }");
            }
            b.AppendLine("}");
        }
    }

    private static void EmitChoicePendingFields(
        StringBuilder b,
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
            b.Append("    public global::System.Collections.Generic.List<").Append(itemTypeName).Append(">? B").Append(i).AppendLine(";");
            b.Append("    public bool B").Append(i).AppendLine("Seen;");
            return;
        }
        b.Append("    public int B").Append(i).AppendLine("Kind;");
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
            b.Append("    public ").Append(pType).Append(" B").Append(i).Append('C').Append(bi);
            if (!isStruct && !isBuf && !isNestedStruct)
                b.Append(" = ").Append((br.BranchType.IsReferenceType || isCol || isNestedClassPending) ? "null!" : "default");
            b.AppendLine(";");
            if (br.IsNullable && (isBuf || isNestedStruct) && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)))
                b.Append("    public bool B").Append(i).Append('C').Append(bi).AppendLine("Null;");
        }
        b.Append("    public bool B").Append(i).AppendLine("Seen;");
    }

    private static void EmitChoiceDisposeCode(
        StringBuilder b,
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
            b.Append("        if (B").Append(i).Append(" is not null) for (int __j = 0; __j < B").Append(i).Append(".Count; __j++) { var __ci = B").Append(i).AppendLine("[__j]; __ci.Dispose(); }");
            return;
        }
        b.Append("        switch (B").Append(i).AppendLine("Kind) {");
        for (int bi = 0; bi < cp.Branches.Length; bi++)
        {
            var br = cp.Branches[bi];
            if (!TypeNeedsPendingDispose(coreAssembly, module, br.BranchType, structModels, hasBuffers, readSet, canPendingBuffer))
                continue;
            b.Append("            case ").Append(bi + 1).Append(": ");
            EmitDisposePendingField(b, coreAssembly, module, br.BranchType, string.Create(CultureInfo.InvariantCulture, $"B{i}C{bi}"), readSet, structModels, hasBuffers, dictReadPlans, canPendingBuffer, "");
            b.AppendLine(" break;");
        }
        b.AppendLine("        }");
    }

    private static void EmitChoiceReadMember(
        StringBuilder b,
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

            b.Append("    if (").Append(tagCheck).Append(" && ").Append(nsCheck).Append(pfxGuard).AppendLine(") {");
            if (member.IsIgnoredWhenReading)
            {
                if (!cp.IsCollection)
                    b.Append("        if (").Append(bufferVar).Append("Seen) ").AppendLine(failStmt);
                b.Append("        if (!r.TrySkipElement(__tag)) ").AppendLine(failStmt);
                if (!cp.IsCollection)
                    b.Append("        ").Append(bufferVar).AppendLine("Seen = true;");
                b.AppendLine("        continue;");
                b.AppendLine("    }");
                continue;
            }

            bool isBuf = UsesPendingBuffer(coreAssembly, module, br.BranchType, structModels, canPendingBuffer);
            var unwrapped = UnwrapNullable(coreAssembly, br.BranchType);
            bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
            bool needsNullFlag = br.IsNullable && (isBuf || isNestedStruct) && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType));

            if (!cp.IsCollection)
            {
                b.Append("        if (").Append(bufferVar).Append("Seen) ").AppendLine(failStmt);
                string cField = string.Create(CultureInfo.InvariantCulture, $"{bufferVar}C{bi}");
                string? nullFlag = needsNullFlag ? cField + "Null" : null;
                // Set Kind before reading so Pending.Dispose cleans up partial buffer on failure!
                b.Append("        ").Append(bufferVar).Append("Kind = ").Append(bi + 1).AppendLine(";");
                EmitReadTypedValueElement(
                    b, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, cField, nullFlag,
                    readModels, structModels, dictReadPlans, arrayItemReadPlans, activePolyReadPlans, activeUnionReadPlans,
                    supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                    emitReqCtor, contextPreserveInitOnly, contextType, failStmt,
                    string.Create(CultureInfo.InvariantCulture, $"ch{slot}_{bi}"), "        ",
                    checkRespectNullable: true, isSetNullable: member.IsSetNullable);
                b.Append("        ").AppendLine(ordPush);
                if (matPush.Length > 0) b.Append("        ").AppendLine(matPush);
                b.Append("        ").Append(bufferVar).AppendLine("Seen = true;");
                b.AppendLine("        continue;");
                b.AppendLine("    }");
            }
            else
            {
                string itemTypeName = ChoiceCollectionPendingItemTypeName(model, slot);
                bool itemNeedsDispose = ChoiceMemberNeedsDispose(coreAssembly, module, member, structModels, hasBuffers, readSet, canPendingBuffer);
                string ciVar = string.Create(CultureInfo.InvariantCulture, $"__ci{slot}_{bi}");
                string cField = ciVar + ".C" + bi.ToString(CultureInfo.InvariantCulture);
                string? nullFlag = needsNullFlag ? cField + "Null" : null;

                b.Append("        ").Append(itemTypeName).Append(' ').Append(ciVar).Append(" = default; ").Append(ciVar).Append(".Kind = ").Append(bi + 1).AppendLine(";");
                if (itemNeedsDispose)
                {
                    b.AppendLine("        try {");
                    EmitReadTypedValueElement(
                        b, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, cField, nullFlag,
                        readModels, structModels, dictReadPlans, arrayItemReadPlans, activePolyReadPlans, activeUnionReadPlans,
                        supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                        emitReqCtor, contextPreserveInitOnly, contextType,
                        string.Create(CultureInfo.InvariantCulture, $"{{ {ciVar}.Dispose(); {failStmt} }}"),
                        string.Create(CultureInfo.InvariantCulture, $"chc{slot}_{bi}"), "            ");
                    b.Append("            (").Append(bufferVar).Append(" ??= new global::System.Collections.Generic.List<").Append(itemTypeName).Append(">()).Add(").Append(ciVar).AppendLine(");");
                    b.Append("        } catch { ").Append(ciVar).AppendLine(".Dispose(); throw; }");
                }
                else
                {
                    EmitReadTypedValueElement(
                        b, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, cField, nullFlag,
                        readModels, structModels, dictReadPlans, arrayItemReadPlans, activePolyReadPlans, activeUnionReadPlans,
                        supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                        emitReqCtor, contextPreserveInitOnly, contextType, failStmt,
                        string.Create(CultureInfo.InvariantCulture, $"chc{slot}_{bi}"), "        ");
                    b.Append("        (").Append(bufferVar).Append(" ??= new global::System.Collections.Generic.List<").Append(itemTypeName).Append(">()).Add(").Append(ciVar).AppendLine(");");
                }
                b.Append("        if (!").Append(bufferVar).Append("Seen) { ").Append(ordPush).Append(' ');
                if (matPush.Length > 0) b.Append(matPush).Append(' ');
                b.Append(bufferVar).AppendLine("Seen = true; }");
                b.AppendLine("        continue;");
                b.AppendLine("    }");
            }
        }
    }

    private static void EmitChoiceMaterializeMember(
        StringBuilder b,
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

        if (!cp.IsCollection)
        {
            b.Append("if (p.B").Append(i).AppendLine("Seen) {");
            b.Append("    switch (p.B").Append(i).AppendLine("Kind) {");
            for (int bi = 0; bi < cp.Branches.Length; bi++)
            {
                var br = cp.Branches[bi];
                string cField = string.Create(CultureInfo.InvariantCulture, $"p.B{i}C{bi}");
                bool isBuf = UsesPendingBuffer(coreAssembly, module, br.BranchType, structModels, canPendingBuffer);
                var unwrapped = UnwrapNullable(coreAssembly, br.BranchType);
                bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                string? nullFlag = br.IsNullable && (isBuf || isNestedStruct) && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)) ? cField + "Null" : null;
                string brFull = FormatTypeNoTupleNames(br.BranchType, includeNullable: true);

                b.Append("        case ").Append(bi + 1).AppendLine(": {");
                b.Append("            ").Append(brFull).Append(" __cv").Append(i).AppendLine(";");
                EmitMaterializeTypedValueAssign(
                    b, coreAssembly, module, br.BranchType, cField, nullFlag,
                    string.Create(CultureInfo.InvariantCulture, $"__cv{i} = "), ";",
                    readModels, structModels, leafConvModels, dictReadPlans, activePolyReadPlans, activeUnionReadPlans,
                    canPendingBuffer, contextType, string.Create(CultureInfo.InvariantCulture, $"cm{i}_{bi}"), "            ");
                b.Append("            ").Append(assignPrefix).Append('(').Append(memberCastType).Append(")__cv").Append(i).AppendLine(assignSuffix);
                if (cp.IdentifierTarget is { } idTarget && CanWriteChoiceIdTarget(idTarget) && br.IdentifierMemberFqn is { } idFqn)
                {
                    var (idPrefix, idSuffix) = FormatChoiceIdSetWrap(coreAssembly, model, modelIndex, member.Symbol, idTarget, "m");
                    b.Append("            ").Append(idPrefix).Append(idFqn).AppendLine(idSuffix);
                }
                b.AppendLine("            break;");
                b.AppendLine("        }");
            }
            b.AppendLine("    }");
            b.AppendLine("}");
            return;
        }

        // Collection choice materialization
        TryClassifyFastCollection(coreAssembly, module, member.Type, out var colKind, out var colItemType);
        string colItemDisplay = FormatTypeNoTupleNames(colItemType, includeNullable: true);
        bool writeIds = cp.IdentifierTarget is not null && CanWriteChoiceIdTarget(cp.IdentifierTarget) && cp.IdentifierEnumType is not null;
        string idEnumFull = writeIds ? FormatTypeNoTupleNames(cp.IdentifierEnumType!) : "";

        b.Append("if (p.B").Append(i).Append(" is { } __chList").Append(i).AppendLine(") {");
        b.Append("    var __items").Append(i).Append(" = new global::System.Collections.Generic.List<").Append(colItemDisplay).Append(">(__chList").Append(i).AppendLine(".Count);");
        if (writeIds)
            b.Append("    var __ids").Append(i).Append(" = new global::System.Collections.Generic.List<").Append(idEnumFull).Append(">(__chList").Append(i).AppendLine(".Count);");
        b.Append("    for (int __j = 0; __j < __chList").Append(i).AppendLine(".Count; __j++) {");
        b.Append("        var __ci = __chList").Append(i).AppendLine("[__j];");
        b.AppendLine("        switch (__ci.Kind) {");
        for (int bi = 0; bi < cp.Branches.Length; bi++)
        {
            var br = cp.Branches[bi];
            string cField = string.Create(CultureInfo.InvariantCulture, $"__ci.C{bi}");
            bool isBuf = UsesPendingBuffer(coreAssembly, module, br.BranchType, structModels, canPendingBuffer);
            var unwrapped = UnwrapNullable(coreAssembly, br.BranchType);
            bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
            string? nullFlag = br.IsNullable && (isBuf || isNestedStruct) && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)) ? cField + "Null" : null;
            string brFull = FormatTypeNoTupleNames(br.BranchType, includeNullable: true);

            b.Append("            case ").Append(bi + 1).AppendLine(": {");
            b.Append("                ").Append(brFull).Append(" __cv").Append(i).AppendLine(";");
            EmitMaterializeTypedValueAssign(
                b, coreAssembly, module, br.BranchType, cField, nullFlag,
                string.Create(CultureInfo.InvariantCulture, $"__cv{i} = "), ";",
                readModels, structModels, leafConvModels, dictReadPlans, activePolyReadPlans, activeUnionReadPlans,
                canPendingBuffer, contextType, string.Create(CultureInfo.InvariantCulture, $"cmc{i}_{bi}"), "                ");
            b.Append("                __items").Append(i).Append(".Add((").Append(colItemDisplay).Append(")__cv").Append(i).AppendLine(");");
            if (writeIds && br.IdentifierMemberFqn is { } idFqn)
                b.Append("                __ids").Append(i).Append(".Add(").Append(idFqn).AppendLine(");");
            b.AppendLine("                break;");
            b.AppendLine("            }");
        }
        b.AppendLine("        }");
        b.AppendLine("    }");
        b.Append("    ").Append(assignPrefix).Append(FormatCoreMaterializeCollectionExpr(string.Create(CultureInfo.InvariantCulture, $"__items{i}"), colKind)).AppendLine(assignSuffix);
        if (writeIds)
        {
            var (idPrefix, idSuffix) = FormatChoiceIdSetWrap(coreAssembly, model, modelIndex, member.Symbol, cp.IdentifierTarget!, "m");
            string idExpr = string.Equals(cp.IdentifierFactoryKind, "Array", StringComparison.Ordinal)
                ? string.Create(CultureInfo.InvariantCulture, $"__ids{i}.ToArray()")
                : string.Create(CultureInfo.InvariantCulture, $"__ids{i}");
            b.Append("    ").Append(idPrefix).Append(idExpr).AppendLine(idSuffix);
        }
        b.AppendLine("}");
    }

    private static void EmitChoiceCoreReadMember(
        StringBuilder b,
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
            string kw = (isFirstBranchInLoop && bi == 0) ? "if (" : "else if (";
            b.Append(kw).Append("string.Equals(r.LocalName, ").Append(Literal(br.Name))
                .Append(", __cmp) && string.Equals(r.NamespaceURI, ").Append(Literal(br.NamespaceUri))
                .AppendLine(", global::System.StringComparison.Ordinal)) {");
            if (member.IsIgnoredWhenReading)
            {
                if (!cp.IsCollection && trackIdx >= 0)
                {
                    b.Append("    if ((").Append(wordVar).Append(" & ").Append(bitLit).Append(") != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Duplicate XML element '")
                        .Append(EscapeForDoubleQuotedString(br.Name)).AppendLine("'.\");");
                    b.Append("    ").Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                }
                b.Append("    ").AppendLine(skipStmt);
                b.AppendLine("}");
                continue;
            }

            string brFull = FormatTypeNoTupleNames(br.BranchType, includeNullable: true);
            if (!cp.IsCollection)
            {
                if (trackIdx >= 0)
                {
                    b.Append("    if ((").Append(wordVar).Append(" & ").Append(bitLit).Append(") != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Duplicate XML element '")
                        .Append(EscapeForDoubleQuotedString(br.Name)).AppendLine("'.\");");
                    b.Append("    ").Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                }
                b.Append("    ").Append(brFull).AppendLine(" __cv = default!;");
                EmitCoreReadTypedValueIntoVar(
                    b, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, "__cv",
                    "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans,
                    emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"crch{elemIdx}_{bi}"), "    ");
                if (!member.IsSetNullable && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)))
                {
                    b.Append("    if (__cv is null && __respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Member '")
                        .Append(EscapeForDoubleQuotedString(member.XmlName)).AppendLine("' does not allow a null input.\");");
                }
                b.Append("    ").Append(assignPrefix).Append('(').Append(memberCastType).Append(")__cv").AppendLine(assignSuffix);
                if (cp.IdentifierTarget is { } idTarget && CanWriteChoiceIdTarget(idTarget) && br.IdentifierMemberFqn is { } idFqn)
                {
                    var (idPrefix, idSuffix) = FormatChoiceIdSetWrap(coreAssembly, model, modelIndex, member.Symbol, idTarget, "__res");
                    b.Append("    ").Append(idPrefix).Append(idFqn).AppendLine(idSuffix);
                }
                b.AppendLine("}");
            }
            else
            {
                TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out var colItemType);
                string colItemDisplay = FormatTypeNoTupleNames(colItemType, includeNullable: true);
                if (trackIdx >= 0)
                    b.Append("    ").Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                b.Append("    ").Append(brFull).AppendLine(" __cv = default!;");
                EmitCoreReadTypedValueIntoVar(
                    b, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, "__cv",
                    "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans,
                    emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"crchc{elemIdx}_{bi}"), "    ");
                b.Append("    (__chCol").Append(elemIdx).Append(" ??= new global::System.Collections.Generic.List<").Append(colItemDisplay).Append(">()).Add((").Append(colItemDisplay).AppendLine(")__cv);");
                if (cp.IdentifierTarget is not null && CanWriteChoiceIdTarget(cp.IdentifierTarget) && cp.IdentifierEnumType is not null && br.IdentifierMemberFqn is { } idFqn)
                {
                    string idEnumFull = FormatTypeNoTupleNames(cp.IdentifierEnumType);
                    b.Append("    (__chIdCol").Append(elemIdx).Append(" ??= new global::System.Collections.Generic.List<").Append(idEnumFull).Append(">()).Add(").Append(idFqn).AppendLine(");");
                }
                b.AppendLine("}");
            }
        }
    }

    // =========================================================================
    // Pillar 2: Complex [XmlArrayItem] — FastWrite & CoreWriter Helpers
    // =========================================================================

    private static void EmitArrayItemFastWriteHelpers(
        StringBuilder b,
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
            b.Append("private void __WriteArrLevel_").Append(level.Id)
                .Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(colParamType)
                .Append(" __col, string __parentNs")
                .Append(level.HasDepth ? ", int __depth" : "")
                .Append(", bool ignoreNull, bool ignoreDefault")
                .Append(level.InQNameScope ? ", ref __QNameScope __qScope" : "").AppendLine(") {");

            string depthExpr = level.HasDepth ? "__depth + 1" : "2";
            if (level.HasDepth)
                b.AppendLine("    if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            bool trackCycle = !level.CollectionType.IsValueType && level.InQNameScope;
            if (trackCycle)
            {
                b.AppendLine("    __qScope.PushCycle(__col);");
                b.AppendLine("    try {");
            }
            string ind = trackCycle ? "        " : "    ";
            b.Append(ind).AppendLine("string? __parentNsOrNull = __parentNs.Length == 0 ? null : __parentNs;");

            if (level.VariesByUsePropItem)
            {
                b.Append(ind).AppendLine("if (Options.UseCollectionPropertyNameAsItemName) {");
                EmitLevelLoop(ind + "    ", usePropItem: true);
                b.Append(ind).AppendLine("} else {");
                EmitLevelLoop(ind + "    ", usePropItem: false);
                b.Append(ind).AppendLine("}");
            }
            else
            {
                EmitLevelLoop(ind, usePropItem: false);
            }

            if (trackCycle)
                b.AppendLine("    } finally { __qScope.PopCycle(); }");
            b.AppendLine("}");

            void EmitLevelLoop(string lInd, bool usePropItem)
            {
                string optTag = usePropItem ? "T" : "F";
                b.Append(lInd).AppendLine("foreach (var __it in __col) {");
                string itemInd = lInd + "    ";
                bool itemCanBeNull = level.DeclaredItemType.IsReferenceType || IsNullableValueType(level.DeclaredItemType);

                if (itemCanBeNull)
                {
                    b.Append(itemInd).AppendLine("if (__it is null) {");
                    if (level.NullWriteBranchIndex >= 0)
                    {
                        var nullBr = level.Branches[level.NullWriteBranchIndex];
                        string nName = level.ResolveBranchName(nullBr, usePropItem);
                        string nNs = level.ResolveBranchNs(nullBr, usePropItem);
                        string nullCast = "default(" + FormatTypeNoTupleNames(nullBr.TargetType, includeNullable: true) + ")";
                        EmitWriteTypedValueElement(
                            b, coreAssembly, module, nullBr.TargetType, nullCast, nName, nNs,
                            "__parentNsOrNull", depthExpr, supportIndentation, supportsUtf8Literals,
                            level.InQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels,
                            dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                            contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                            string.Create(CultureInfo.InvariantCulture, $"al{level.Id}n{optTag}"),
                            itemInd + "    ", nestedArrayLevel: nullBr.NestedLevel);
                    }
                    b.Append(itemInd).AppendLine("    continue;");
                    b.Append(itemInd).AppendLine("}");
                }

                string nonNullIt = IsNullableValueType(level.DeclaredItemType) ? "__it.Value" : "__it";

                if (level.HasTypedRules)
                {
                    b.Append(itemInd).Append("var __rt = ((global::System.Object)").Append(nonNullIt).AppendLine(").GetType();");
                    bool first = true;
                    for (int bi = 0; bi < level.Branches.Length; bi++)
                    {
                        var br = level.Branches[bi];
                        if (!br.IsTypedRule) continue;
                        string bName = level.ResolveBranchName(br, usePropItem);
                        string bNs = level.ResolveBranchNs(br, usePropItem);
                        string actualFull = FormatTypeNoTupleNames(br.ActualTargetType);
                        b.Append(itemInd).Append(first ? "if (" : "else if (").Append("__rt == typeof(").Append(actualFull).AppendLine(")) {");
                        first = false;
                        EmitWriteTypedValueElement(
                            b, coreAssembly, module, br.ActualTargetType, "(" + actualFull + ")" + nonNullIt, bName, bNs,
                            "__parentNsOrNull", depthExpr, supportIndentation, supportsUtf8Literals,
                            level.InQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels,
                            dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                            contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                            string.Create(CultureInfo.InvariantCulture, $"al{level.Id}_{bi}{optTag}"),
                            itemInd + "    ", nestedArrayLevel: br.NestedLevel);
                        b.Append(itemInd).AppendLine("}");
                    }
                    if (level.DefaultBranchIndex >= 0)
                    {
                        var defBr = level.Branches[level.DefaultBranchIndex];
                        string dName = level.ResolveBranchName(defBr, usePropItem);
                        string dNs = level.ResolveBranchNs(defBr, usePropItem);
                        string declFull = FormatTypeNoTupleNames(level.DeclaredActualType);
                        b.Append(itemInd).Append(first ? "if (" : "else if (").Append("__rt == typeof(").Append(declFull).AppendLine(")) {");
                        first = false;
                        EmitWriteTypedValueElement(
                            b, coreAssembly, module, level.DeclaredActualType, "(" + declFull + ")" + nonNullIt, dName, dNs,
                            "__parentNsOrNull", depthExpr, supportIndentation, supportsUtf8Literals,
                            level.InQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels,
                            dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                            contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                            string.Create(CultureInfo.InvariantCulture, $"al{level.Id}d{optTag}"),
                            itemInd + "    ", nestedArrayLevel: defBr.NestedLevel);
                        b.Append(itemInd).AppendLine("}");
                    }
                    b.Append(itemInd).Append("else throw new global::System.NotSupportedException(\"Collection item runtime type '\" + __rt + \"' is not declared by [XmlArrayItem] at nesting level ")
                        .Append(level.NestingLevel.ToString(CultureInfo.InvariantCulture)).AppendLine(".\");");
                }
                else
                {
                    var br0 = level.Branches[0];
                    string bName = level.ResolveBranchName(br0, usePropItem);
                    string bNs = level.ResolveBranchNs(br0, usePropItem);
                    EmitWriteTypedValueElement(
                        b, coreAssembly, module, br0.ActualTargetType, nonNullIt, bName, bNs,
                        "__parentNsOrNull", depthExpr, supportIndentation, supportsUtf8Literals,
                        level.InQNameScope, hasPolyOrUnion, writeSet, nsModels, qNameScopeModels,
                        dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                        contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                        string.Create(CultureInfo.InvariantCulture, $"al{level.Id}s{optTag}"),
                        itemInd, nestedArrayLevel: br0.NestedLevel);
                }

                if (level.InQNameScope && hasPolyOrUnion)
                    b.Append(itemInd).AppendLine("if (__qScope.DeclinedCollision) return;");
                b.Append(lInd).AppendLine("}");
            }
        }
    }

    private static void EmitArrayItemWriteMember(
        StringBuilder b,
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
        string vVar = "__av" + memberIndex.ToString(CultureInfo.InvariantCulture);
        string dpVar = "__adp" + memberIndex.ToString(CultureInfo.InvariantCulture);
        string teVar = "__ate" + memberIndex.ToString(CultureInfo.InvariantCulture);
        string hstVar = "__ahst" + memberIndex.ToString(CultureInfo.InvariantCulture);
        string depthExpr = level0.HasDepth ? "depth + 1" : "1";

        b.Append("var ").Append(vVar).Append(" = ").Append(propAccess).AppendLine(";");
        if (colCanBeNull)
        {
            b.Append("if (").Append(vVar).AppendLine(" is null) {");
            if (!member.ArrayIsNullable)
            {
                // [XmlArray(IsNullable = false)]: omit null collection unless required/non-nullable annotation throws!
                string? nullCond = ElementNullWriteCondition(member);
                if (nullCond is not null)
                {
                    if (nullCond.Length > 0) b.Append("    if (").Append(nullCond).AppendLine(") {");
                    if (!member.IsGetNullable)
                        b.Append("        if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(").Append(Literal($"Member '{member.XmlName}' does not allow a null getter result.")).AppendLine(");");
                    if (member.IsRequired)
                        b.Append("        global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull(").Append(Literal(member.XmlName)).AppendLine(");");
                    if (nullCond.Length > 0) b.AppendLine("    }");
                }
            }
            else
            {
                EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
            }
            b.AppendLine("} else {");
            EmitContainerBody("    ", IsNullableValueType(member.Type) ? vVar + ".Value" : vVar);
            b.AppendLine("}");
        }
        else
        {
            EmitContainerBody("", vVar);
        }

        void EmitContainerBody(string ind, string colExpr)
        {
            if (level0.ColKind == FastCollectionKind.ImmutableArray)
                b.Append(ind).Append("if (").Append(colExpr).AppendLine(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
            if (supportIndentation)
                b.Append(ind).AppendLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
            if (usePolyScope)
                b.Append(ind).Append("int ").Append(hstVar).AppendLine(" = __qScope.HistoryCount; __qScope.HistoryCount++;");

            if (dynamicChildPrefix)
            {
                EmitScopedOpenTag(b, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, teVar, ind);
            }
            else
            {
                b.Append(ind);
                EmitOpenTag(b, member, nsModels, model, supportsUtf8Literals, teVar);
            }

            string levelParentNsArg = dynamicChildPrefix
                ? "(" + dpVar + " is not null ? (" + (nsModels.Contains(model) ? "parentNs ?? string.Empty" : "string.Empty") + ") : " + Literal(member.Namespace) + ")"
                : Literal(member.Namespace);

            b.Append(ind).Append("__WriteArrLevel_").Append(level0.Id).Append("(ref sb, ").Append(colExpr).Append(", ").Append(levelParentNsArg)
                .Append(level0.HasDepth ? ", " + depthExpr : "")
                .Append(", ignoreNull, ignoreDefault")
                .Append(level0.InQNameScope ? ", ref __qScope" : "").AppendLine(");");

            if (usePolyScope)
                b.Append(ind).Append("__qScope.HistoryCount = ").Append(hstVar).AppendLine("; if (__qScope.DeclinedCollision) return;");

            b.Append(ind).Append("if (sb.Length > ").Append(teVar).AppendLine(" + 1) {");
            if (supportIndentation)
                b.Append(ind).AppendLine("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
            if (dynamicChildPrefix)
                EmitScopedCloseTag(b, xmlName, supportsUtf8Literals, dpVar, ind + "    ");
            else
                b.Append(ind).Append("    sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
            b.Append(ind).Append("} else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            if (supportIndentation)
                b.Append(ind).AppendLine("__wrote = true;");
        }
    }

    private static void EmitArrayItemCoreWriteHelpers(
        StringBuilder b,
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
            b.Append("private void __WriteCoreArrLevel_").Append(level.Id)
                .Append("(global::CoreXml.CoreXmlWriter w, ").Append(colParamType)
                .Append(" __col, int __depth, bool ignoreNull, bool ignoreDefault, ref global::System.Collections.Generic.List<object>? __activeCycles")
                .Append(level.UsesQName ? ", int __qBaseSyn" : "").AppendLine(") {");
            b.AppendLine("    if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            bool trackCycle = !level.CollectionType.IsValueType;
            if (trackCycle)
            {
                b.AppendLine("    __PushCoreCycle(ref __activeCycles, __col);");
                b.AppendLine("    try {");
            }
            string ind = trackCycle ? "        " : "    ";
            string qSynArg = level.UsesQName ? "__qBaseSyn" : "0";

            if (level.VariesByUsePropItem)
            {
                b.Append(ind).AppendLine("if (Options.UseCollectionPropertyNameAsItemName) {");
                EmitCoreLevelLoop(ind + "    ", usePropItem: true);
                b.Append(ind).AppendLine("} else {");
                EmitCoreLevelLoop(ind + "    ", usePropItem: false);
                b.Append(ind).AppendLine("}");
            }
            else
            {
                EmitCoreLevelLoop(ind, usePropItem: false);
            }

            if (trackCycle)
                b.AppendLine("    } finally { __PopCoreCycle(__activeCycles); }");
            b.AppendLine("}");

            void EmitCoreLevelLoop(string lInd, bool usePropItem)
            {
                string optTag = usePropItem ? "T" : "F";
                b.Append(lInd).AppendLine("foreach (var __it in __col) {");
                string itemInd = lInd + "    ";
                bool itemCanBeNull = level.DeclaredItemType.IsReferenceType || IsNullableValueType(level.DeclaredItemType);

                if (itemCanBeNull)
                {
                    b.Append(itemInd).AppendLine("if (__it is null) {");
                    if (level.NullWriteBranchIndex >= 0)
                    {
                        var nullBr = level.Branches[level.NullWriteBranchIndex];
                        b.Append(itemInd).Append("    global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, ")
                            .Append(Literal(level.ResolveBranchName(nullBr, usePropItem))).Append(", ")
                            .Append(Literal(level.ResolveBranchNs(nullBr, usePropItem))).AppendLine(");");
                    }
                    b.Append(itemInd).AppendLine("    continue;");
                    b.Append(itemInd).AppendLine("}");
                }

                string nonNullIt = IsNullableValueType(level.DeclaredItemType) ? "__it.Value" : "__it";
                if (level.HasTypedRules)
                {
                    b.Append(itemInd).Append("var __rt = ((global::System.Object)").Append(nonNullIt).AppendLine(").GetType();");
                    bool first = true;
                    for (int bi = 0; bi < level.Branches.Length; bi++)
                    {
                        var br = level.Branches[bi];
                        if (!br.IsTypedRule) continue;
                        string actualFull = FormatTypeNoTupleNames(br.ActualTargetType);
                        b.Append(itemInd).Append(first ? "if (" : "else if (").Append("__rt == typeof(").Append(actualFull).AppendLine(")) {");
                        first = false;
                        EmitCoreWriteTypedValueElement(
                            b, coreAssembly, module, br.ActualTargetType, "(" + actualFull + ")" + nonNullIt,
                            Literal(level.ResolveBranchName(br, usePropItem)), Literal(level.ResolveBranchNs(br, usePropItem)),
                            "__depth + 1", "w", "ignoreNull", "ignoreDefault", qSynArg,
                            writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic,
                            contextType, string.Create(CultureInfo.InvariantCulture, $"cal{level.Id}_{bi}{optTag}"),
                            itemInd + "    ", nestedArrayLevel: br.NestedLevel);
                        b.Append(itemInd).AppendLine("}");
                    }
                    if (level.DefaultBranchIndex >= 0)
                    {
                        var defBr = level.Branches[level.DefaultBranchIndex];
                        string declFull = FormatTypeNoTupleNames(level.DeclaredActualType);
                        b.Append(itemInd).Append(first ? "if (" : "else if (").Append("__rt == typeof(").Append(declFull).AppendLine(")) {");
                        first = false;
                        EmitCoreWriteTypedValueElement(
                            b, coreAssembly, module, level.DeclaredActualType, "(" + declFull + ")" + nonNullIt,
                            Literal(level.ResolveBranchName(defBr, usePropItem)), Literal(level.ResolveBranchNs(defBr, usePropItem)),
                            "__depth + 1", "w", "ignoreNull", "ignoreDefault", qSynArg,
                            writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic,
                            contextType, string.Create(CultureInfo.InvariantCulture, $"cal{level.Id}d{optTag}"),
                            itemInd + "    ", nestedArrayLevel: defBr.NestedLevel);
                        b.Append(itemInd).AppendLine("}");
                    }
                    b.Append(itemInd).Append("else throw new global::System.NotSupportedException(\"Collection item runtime type '\" + __rt + \"' is not declared by [XmlArrayItem] at nesting level ")
                        .Append(level.NestingLevel.ToString(CultureInfo.InvariantCulture)).AppendLine(".\");");
                }
                else
                {
                    var br0 = level.Branches[0];
                    EmitCoreWriteTypedValueElement(
                        b, coreAssembly, module, br0.ActualTargetType, nonNullIt,
                        Literal(level.ResolveBranchName(br0, usePropItem)), Literal(level.ResolveBranchNs(br0, usePropItem)),
                        "__depth + 1", "w", "ignoreNull", "ignoreDefault", qSynArg,
                        writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic,
                        contextType, string.Create(CultureInfo.InvariantCulture, $"cal{level.Id}s{optTag}"),
                        itemInd, nestedArrayLevel: br0.NestedLevel);
                }
                b.Append(lInd).AppendLine("}");
            }
        }
    }

    private static void EmitArrayItemCoreWriteMember(
        StringBuilder b,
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

        b.Append("var ").Append(vVar).Append(" = ").Append(propAccess).AppendLine(";");
        if (colCanBeNull)
        {
            b.Append("if (").Append(vVar).AppendLine(" is null) {");
            string? nullCond = ElementNullWriteCondition(member);
            if (nullCond is not null)
            {
                if (nullCond.Length > 0) b.Append("    if (").Append(nullCond).AppendLine(") {");
                if (!member.IsGetNullable)
                    b.Append("        if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(").Append(Literal($"Member '{member.XmlName}' does not allow a null getter result.")).AppendLine(");");
                if (!member.ArrayIsNullable)
                {
                    if (member.IsRequired)
                        b.Append("        global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull(").Append(Literal(member.XmlName)).AppendLine(");");
                }
                else
                {
                    b.Append("        global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, ").Append(Literal(member.XmlName)).Append(", ").Append(Literal(member.Namespace)).AppendLine(");");
                }
                if (nullCond.Length > 0) b.AppendLine("    }");
            }
            b.AppendLine("} else {");
            EmitCoreBody("    ", IsNullableValueType(member.Type) ? vVar + ".Value" : vVar);
            b.AppendLine("}");
        }
        else
        {
            EmitCoreBody("", vVar);
        }

        void EmitCoreBody(string ind, string colExpr)
        {
            if (level0.ColKind == FastCollectionKind.ImmutableArray)
                b.Append(ind).Append("if (").Append(colExpr).AppendLine(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
            if (!ownerHasActiveCycles)
                b.Append(ind).AppendLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
            b.Append(ind).Append("w.WriteStartElement(").Append(Literal(member.XmlName)).Append(", ").Append(Literal(member.Namespace)).AppendLine(");");
            b.Append(ind).Append("__WriteCoreArrLevel_").Append(level0.Id).Append("(w, ").Append(colExpr)
                .Append(", __depth + 1, ignoreNull, ignoreDefault, ref __activeCycles")
                .Append(level0.UsesQName ? ", " + qBaseSynExpr : "").AppendLine(");");
            b.Append(ind).AppendLine("w.WriteEndElement();");
        }
    }

    // =========================================================================
    // Pillar 2: Complex [XmlArrayItem] — FastRead & CoreReader Helpers
    // =========================================================================

    private static void EmitArrayItemFastReadHelpers(
        StringBuilder b,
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
            string itemStruct = "__PendingArrItem_" + level.Id.ToString(CultureInfo.InvariantCulture);

            // 1. Struct __PendingArrItem_<Id>
            b.Append("private struct ").Append(itemStruct).AppendLine(" {");
            b.AppendLine("    public int Kind;");
            for (int bi = 0; bi < level.Branches.Length; bi++)
            {
                var br = level.Branches[bi];
                if (br.NestedLevel is { } nl)
                {
                    b.Append("    public global::System.Collections.Generic.List<__PendingArrItem_").Append(nl.Id).Append(">? B").Append(bi).AppendLine(";");
                }
                else
                {
                    string pType = PendingType(coreAssembly, module, br.TargetType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans);
                    b.Append("    public ").Append(pType).Append(" B").Append(bi).AppendLine(";");
                    bool isBuf = UsesPendingBuffer(coreAssembly, module, br.TargetType, structModels, canPendingBuffer);
                    var unwrapped = UnwrapNullable(coreAssembly, br.TargetType);
                    bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                    if (br.IsNullableRule && (isBuf || isNestedStruct) && (br.TargetType.IsReferenceType || IsNullableValueType(br.TargetType)))
                        b.Append("    public bool B").Append(bi).AppendLine("Null;");
                }
            }
            if (level.NeedsDispose)
            {
                b.AppendLine("    public void Dispose() {");
                b.AppendLine("        switch (Kind) {");
                for (int bi = 0; bi < level.Branches.Length; bi++)
                {
                    var br = level.Branches[bi];
                    if (br.NestedLevel is { } nl)
                    {
                        if (!nl.NeedsDispose) continue;
                        b.Append("            case ").Append(bi + 1).Append(": if (B").Append(bi).Append(" is not null) __DisposeArrLevel_").Append(nl.Id).Append("(B").Append(bi).AppendLine("); break;");
                    }
                    else if (TypeNeedsPendingDispose(coreAssembly, module, br.TargetType, structModels, hasBuffers, readSet, canPendingBuffer))
                    {
                        b.Append("            case ").Append(bi + 1).Append(": ");
                        EmitDisposePendingField(b, coreAssembly, module, br.TargetType, "B" + bi.ToString(CultureInfo.InvariantCulture), readSet, structModels, hasBuffers, dictReadPlans, canPendingBuffer, "");
                        b.AppendLine(" break;");
                    }
                }
                b.AppendLine("        }");
                b.AppendLine("    }");
            }
            b.AppendLine("}");

            // 2. Dispose helper
            if (level.NeedsDispose)
            {
                b.Append("private static void __DisposeArrLevel_").Append(level.Id)
                    .Append("(global::System.Collections.Generic.List<").Append(itemStruct).AppendLine("> list) {");
                b.AppendLine("    for (int __i = 0; __i < list.Count; __i++) { var __x = list[__i]; __x.Dispose(); }");
                b.AppendLine("}");
            }

            // 3. ReadArrLevel_<Id>
            string failStmt = level.NeedsDispose ? "goto __fail;" : "return null;";
            b.Append("private static global::System.Collections.Generic.List<").Append(itemStruct).Append(">? ReadArrLevel_").Append(level.Id)
                .Append("(ref global::CoreXml.Internal.FastXmlReader r").Append(pctxParam)
                .Append(", bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem").Append(reqCtorParam).AppendLine(") {");
            b.Append("    var __list = new global::System.Collections.Generic.List<").Append(itemStruct).AppendLine(">();");
            b.AppendLine("    if (r.IsSelfClosing) return __list;");
            if (level.NeedsDispose) b.AppendLine("    try {");

            b.AppendLine("    while (true) {");
            b.Append("        if (!r.NextTag(out var __it)) { if (__it.Length == 0 || r.StructuralError) ").Append(failStmt).AppendLine(" break; }");
            if (canResolveTag)
                b.Append("        if (!r.TryResolveElementTag(__it, out var __itLocal, out var __itNs)) ").AppendLine(failStmt);
            string tagVar = canResolveTag ? "__itLocal" : "__it";
            string nsVar = canResolveTag ? "__itNs" : "r.NamespaceUri";
            string pfxGuard = canResolveTag ? "" : " && !r.HasNamespacePrefix";

            // Match typed rules first, then untyped default rule (always ordinal!).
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

                b.Append(oi == 0 ? "        if (" : "        else if (").Append(tagCond).Append(" && ").Append(nsCond).Append(pfxGuard).AppendLine(") {");
                b.Append("            ").Append(itemStruct).Append(" __item = default; __item.Kind = ").Append(bi + 1).AppendLine(";");
                string fieldTarget = "__item.B" + bi.ToString(CultureInfo.InvariantCulture);
                bool isBuf = br.NestedLevel is null && UsesPendingBuffer(coreAssembly, module, br.TargetType, structModels, canPendingBuffer);
                var unwrapped = UnwrapNullable(coreAssembly, br.TargetType);
                bool isNestedStruct = br.NestedLevel is null && unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                string? nullFlag = br.IsNullableRule && (isBuf || isNestedStruct) && (br.TargetType.IsReferenceType || IsNullableValueType(br.TargetType)) ? fieldTarget + "Null" : null;

                if (level.NeedsDispose)
                {
                    b.AppendLine("            try {");
                    EmitReadTypedValueElement(
                        b, coreAssembly, module, br.TargetType, allowNil: br.IsNullableRule, fieldTarget, nullFlag,
                        readModels, structModels, dictReadPlans, table, activePolyReadPlans, activeUnionReadPlans,
                        supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                        emitReqCtor, contextPreserveInitOnly, contextType, "{ __item.Dispose(); goto __fail; }",
                        string.Create(CultureInfo.InvariantCulture, $"ar{level.Id}_{bi}"), "                ",
                        nestedArrayLevel: br.NestedLevel);
                    b.AppendLine("                __list.Add(__item);");
                    b.AppendLine("            } catch { __item.Dispose(); throw; }");
                }
                else
                {
                    EmitReadTypedValueElement(
                        b, coreAssembly, module, br.TargetType, allowNil: br.IsNullableRule, fieldTarget, nullFlag,
                        readModels, structModels, dictReadPlans, table, activePolyReadPlans, activeUnionReadPlans,
                        supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                        emitReqCtor, contextPreserveInitOnly, contextType, failStmt,
                        string.Create(CultureInfo.InvariantCulture, $"ar{level.Id}_{bi}"), "            ",
                        nestedArrayLevel: br.NestedLevel);
                    b.AppendLine("            __list.Add(__item);");
                }
                b.AppendLine("        }");
            }
            b.Append("        else { if (__disallowOpt || !r.TrySkipElement(__it)) ").Append(failStmt).AppendLine(" }");
            b.AppendLine("    }");
            b.Append("    if (r.StructuralError) ").AppendLine(failStmt);
            b.AppendLine("    return __list;");
            if (level.NeedsDispose)
            {
                b.Append("    } catch { __DisposeArrLevel_").Append(level.Id).AppendLine("(__list); throw; }");
                b.Append("    __fail: __DisposeArrLevel_").Append(level.Id).AppendLine("(__list); return null;");
            }
            b.AppendLine("}");

            // 4. MaterializeArrLevel_<Id>
            string colReturnType = FormatNonNullOuterType(UnwrapNullable(coreAssembly, level.CollectionType));
            string declItemFull = FormatTypeNoTupleNames(level.DeclaredItemType, includeNullable: true);
            b.Append(level.NeedsInstanceMaterialize ? "private " : "private static ").Append(colReturnType)
                .Append(" MaterializeArrLevel_").Append(level.Id)
                .Append("(global::System.Collections.Generic.List<").Append(itemStruct).Append("> __pending")
                .Append(level.UsesXmlForLeafConv ? ", global::System.ReadOnlySpan<byte> __xml" : "").AppendLine(") {");
            b.Append("    var __items = new global::System.Collections.Generic.List<").Append(declItemFull).AppendLine(">(__pending.Count);");
            b.AppendLine("    for (int __i = 0; __i < __pending.Count; __i++) {");
            b.AppendLine("        var __pi = __pending[__i];");
            b.AppendLine("        switch (__pi.Kind) {");
            for (int bi = 0; bi < level.Branches.Length; bi++)
            {
                var br = level.Branches[bi];
                string fieldExpr = "__pi.B" + bi.ToString(CultureInfo.InvariantCulture);
                bool isBuf = br.NestedLevel is null && UsesPendingBuffer(coreAssembly, module, br.TargetType, structModels, canPendingBuffer);
                var unwrapped = UnwrapNullable(coreAssembly, br.TargetType);
                bool isNestedStruct = br.NestedLevel is null && unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                string? nullFlag = br.IsNullableRule && (isBuf || isNestedStruct) && (br.TargetType.IsReferenceType || IsNullableValueType(br.TargetType)) ? fieldExpr + "Null" : null;
                string brFull = FormatTypeNoTupleNames(br.TargetType, includeNullable: true);

                b.Append("            case ").Append(bi + 1).AppendLine(": {");
                b.Append("                ").Append(brFull).AppendLine(" __mv;");
                EmitMaterializeTypedValueAssign(
                    b, coreAssembly, module, br.TargetType, fieldExpr, nullFlag, "__mv = ", ";",
                    readModels, structModels, leafConvModels, dictReadPlans, activePolyReadPlans, activeUnionReadPlans,
                    canPendingBuffer, contextType, string.Create(CultureInfo.InvariantCulture, $"am{level.Id}_{bi}"), "                ",
                    nestedArrayLevel: br.NestedLevel);
                b.Append("                __items.Add((").Append(declItemFull).AppendLine(")__mv);");
                b.AppendLine("                break;");
                b.AppendLine("            }");
            }
            b.AppendLine("        }");
            b.AppendLine("    }");
            b.Append("    return ").Append(FormatCoreMaterializeCollectionExpr("__items", level.ColKind)).AppendLine(";");
            b.AppendLine("}");
        }
    }

    private static void EmitArrayItemCoreReadHelpers(
        StringBuilder b,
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

            b.Append("private ").Append(colReturnType).Append(" __ReadCoreArrLevel_").Append(level.Id)
                .Append("(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem")
                .Append(reqCtorParam).AppendLine(") {");
            b.AppendLine("    if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
            b.AppendLine("    global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
            b.AppendLine("    __ValidateScalarAttrsCore(r, __disallowOpt);");
            b.Append("    var __items = new global::System.Collections.Generic.List<").Append(declItemFull).AppendLine(">();");
            b.AppendLine("    bool __empty = r.IsEmptyElement;");
            b.AppendLine("    r.ReadStartElement();");
            b.AppendLine("    if (!__empty) {");
            b.AppendLine("        while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
            b.AppendLine("            if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("            if (r.NodeType == global::CoreXml.CoreXmlNodeType.Element) {");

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

                b.Append(oi == 0 ? "                if (" : "                else if (")
                    .Append("string.Equals(r.LocalName, ").Append(expectedNameExpr)
                    .Append(", global::System.StringComparison.Ordinal) && string.Equals(r.NamespaceURI, ").Append(expectedNsExpr)
                    .AppendLine(", global::System.StringComparison.Ordinal)) {");
                b.Append("                    ").Append(brFull).AppendLine(" __iv = default!;");
                EmitCoreReadTypedValueIntoVar(
                    b, coreAssembly, module, br.TargetType, allowNil: br.IsNullableRule, "__iv",
                    "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans,
                    emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"car{level.Id}_{bi}"), "                    ",
                    nestedArrayLevel: br.NestedLevel);
                b.Append("                    __items.Add((").Append(declItemFull).AppendLine(")__iv);");
                b.AppendLine("                }");
            }
            b.Append("                else { if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); ")
                .Append(skipStmt).AppendLine(" }");
            b.AppendLine("                continue;");
            b.AppendLine("            }");
            b.AppendLine("            if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) {");
            b.AppendLine("                if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in a collection element.\");");
            b.AppendLine("            }");
            b.AppendLine("            if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("        }");
            b.AppendLine("        r.ReadEndElement();");
            b.AppendLine("    }");
            b.Append("    return ").Append(FormatCoreMaterializeCollectionExpr("__items", level.ColKind)).AppendLine(";");
            b.AppendLine("}");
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
            if (canBeNull)
                w.WriteLine($"if ({expr} is {{ }} {cv}) {{");
            else
                w.WriteLine($"{{ var {cv} = {expr};");
            w.Indent();
            EmitChoiceValuePipeDispatch(w, coreAssembly, module, cp, cv, UnwrapNullable(coreAssembly, member.Type), writeSet, activePolyWritePlans, activeUnionWritePlans, ref idx);
            w.Unindent();
            w.WriteLine("}");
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
        w.WriteLine($"if ({expr} is {{ }} {colVar}) {{");
        w.Indent();
        w.WriteLine($"int {colVar}n = 0;");
        w.WriteLine($"foreach (var {itVar} in {colVar}) {{");
        w.Indent();
        w.WriteLine($"if (++{colVar}n > 32 || (__rem -= 32) <= 0) return false;");
        w.WriteLine($"if ({itVar} is null) {{ {(allowNullInPipe ? "continue;" : "return false;")} }}");
        EmitChoiceValuePipeDispatch(w, coreAssembly, module, cp, itVar, colElemType, writeSet, activePolyWritePlans, activeUnionWritePlans, ref idx);
        w.Unindent();
        w.WriteLine("}");
        w.Unindent();
        w.WriteLine("}");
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
            w.WriteLine($"{(first ? "if" : "else if")} ({rtVar} == typeof({actualFull})) {{ var {bv} = {assignExpr};");
            first = false;
            w.Indent();
            EmitPolyPipeMemberCheck(w, coreAssembly, module, actualBr, bv, writeSet, activePolyWritePlans, ref idx, activeUnionWritePlans);
            w.Unindent();
            w.WriteLine("}");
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
        if (colKind == FastCollectionKind.ImmutableArray)
        {
            if (IsNullableValueType(colType))
                w.WriteLine($"if ({expr} is {{ }} {cv}) {{ if ({cv}.IsDefault || {cv}.Length > 32) return false; foreach (var {iv} in {cv}) {{");
            else
                w.WriteLine($"{{ var {cv} = {expr}; if ({cv}.IsDefault || {cv}.Length > 32) return false; foreach (var {iv} in {cv}) {{");
        }
        else if (colKind == FastCollectionKind.Array)
            w.WriteLine($"if ({expr} is {{ }} {cv}) {{ if ({cv}.Length > 32) return false; foreach (var {iv} in {cv}) {{");
        else if (colKind is FastCollectionKind.ExactList or FastCollectionKind.ObjectModelCollection or FastCollectionKind.ReadOnlyCollection or FastCollectionKind.FrozenSet)
            w.WriteLine($"if ({expr} is {{ }} {cv}) {{ if ({cv}.Count > 32) return false; foreach (var {iv} in {cv}) {{");
        else
            w.WriteLine($"if ({expr} is {{ }} {cv}) {{ int {cv}n = 0; foreach (var {iv} in {cv}) {{ if (++{cv}n > 32) return false;");

        w.Indent();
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
                w.WriteLine($"{(first ? "if" : "else if")} ({rtVar} == typeof({actualFull})) {{ var {bv} = ({actualFull}){iv};");
                first = false;
                w.Indent();
                if (HasAnyRuleAtOrAboveLevel(rules, nestingLevel + 1) && TryClassifyFastCollection(coreAssembly, module, actualT, out _, out _))
                    EmitComplexArrayPipeMemberCheck(w, coreAssembly, module, actualT, rules, nestingLevel + 1, bv, writeSet, activePolyWritePlans, activeUnionWritePlans, ref idx);
                else
                    EmitPolyPipeMemberCheck(w, coreAssembly, module, actualT, bv, writeSet, activePolyWritePlans, ref idx, activeUnionWritePlans);
                w.Unindent();
                w.WriteLine("}");
            }
            if (defaultRule is not null)
            {
                ITypeSymbol actualDecl = UnwrapNullable(coreAssembly, declaredItemType);
                string declFull = FormatTypeNoTupleNames(actualDecl);
                string bv = "__pabd" + (idx++).ToString(CultureInfo.InvariantCulture);
                w.WriteLine($"{(first ? "if" : "else if")} ({rtVar} == typeof({declFull})) {{ var {bv} = ({declFull}){iv};");
                first = false;
                w.Indent();
                if (HasAnyRuleAtOrAboveLevel(rules, nestingLevel + 1) && TryClassifyFastCollection(coreAssembly, module, actualDecl, out _, out _))
                    EmitComplexArrayPipeMemberCheck(w, coreAssembly, module, actualDecl, rules, nestingLevel + 1, bv, writeSet, activePolyWritePlans, activeUnionWritePlans, ref idx);
                else
                    EmitPolyPipeMemberCheck(w, coreAssembly, module, actualDecl, bv, writeSet, activePolyWritePlans, ref idx, activeUnionWritePlans);
                w.Unindent();
                w.WriteLine("}");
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

        w.Unindent();
        w.WriteLine("} }");
    }
}
