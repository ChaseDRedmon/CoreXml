using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace CoreXml.Xbrl;

/// <summary>Represents an OIM 1.0 xBRL-CSV package (<c>metadata.json</c> plus named RFC 4180 CSV tables).</summary>
public sealed record XbrlCsvPackage(
    byte[] MetadataJson,
    IReadOnlyDictionary<string, byte[]> Tables);

/// <summary>
/// Lossless, zero-reflection Open Information Model (OIM) 1.0 converter between <see cref="XbrlInstance"/>
/// (<c>xBRL-XML</c>), <c>xBRL-JSON</c>, and <c>xBRL-CSV</c> using <see cref="Utf8JsonWriter"/> and <see cref="Utf8JsonReader"/>.
/// Numeric fact values are serialized as exact strings to prevent IEEE-754 rounding.
/// </summary>
public static class OimConverter
{
    private const string FactsCsvFileName = "facts.csv";
    private const string CsvHeader = "id,concept,kind,entityScheme,entityIdentifier,periodKind,periodStart,periodEnd,unit,decimals,precision,language,isNil,isEscaped,value,dimensions,footnotes";

    /// <summary>Serializes an <see cref="XbrlInstance"/> to OIM 1.0 xBRL-JSON.</summary>
    public static void ToJson(XbrlInstance instance, IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(output);

        Dictionary<string, string> prefixToUri = BuildNormalizedNamespaces(instance, out Dictionary<string, string> uriToPrefix);

        using var staged = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        using (var writer = new Utf8JsonWriter(staged))
        {
            writer.WriteStartObject();

            writer.WritePropertyName("documentInfo");
            writer.WriteStartObject();
            writer.WriteString("documentType", XbrlNamespaces.OimJsonDocumentType);
            writer.WritePropertyName("namespaces");
            writer.WriteStartObject();
            foreach (KeyValuePair<string, string> kv in prefixToUri)
                writer.WriteString(kv.Key, kv.Value);
            writer.WriteEndObject();
            writer.WritePropertyName("taxonomy");
            writer.WriteStartArray();
            foreach (string sRef in instance.SchemaRefs)
                writer.WriteStringValue(sRef);
            writer.WriteEndArray();
            if (instance.LinkbaseRefs.Count > 0)
            {
                writer.WritePropertyName("stxLinkbaseRefs");
                writer.WriteStartArray();
                foreach (string lRef in instance.LinkbaseRefs)
                    writer.WriteStringValue(lRef);
                writer.WriteEndArray();
            }
            writer.WritePropertyName("features");
            writer.WriteStartObject();
            writer.WriteBoolean("xbrl:canonicalValues", false);
            writer.WriteEndObject();
            writer.WritePropertyName("linkTypes");
            writer.WriteStartObject();
            writer.WriteString("footnote", XbrlNamespaces.ArcRoleFactFootnote);
            writer.WriteEndObject();
            writer.WriteEndObject(); // documentInfo

            writer.WritePropertyName("facts");
            writer.WriteStartObject();

            var emittedKeys = new HashSet<string>(instance.Facts.Count + instance.Footnotes.Count, StringComparer.Ordinal);
            int synthFactIdx = 0;

            for (int i = 0; i < instance.Facts.Count; i++)
            {
                XbrlFact fact = instance.Facts[i];
                if (fact.Kind == XbrlFactKind.Tuple)
                    continue;

                string factKey;
                if (fact.Id is not null)
                {
                    if (!emittedKeys.Add(fact.Id))
                        throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_DUP_KEY", "Duplicate xBRL-JSON fact key.");
                    factKey = fact.Id;
                }
                else
                {
                    do
                    {
                        synthFactIdx++;
                        factKey = string.Create(CultureInfo.InvariantCulture, $"f{synthFactIdx}");
                    }
                    while (!emittedKeys.Add(factKey));
                }
                writer.WritePropertyName(factKey);
                writer.WriteStartObject();

                if (fact.IsNil)
                    writer.WriteNull("value");
                else
                    writer.WriteString("value", fact.RawValue);

                if (fact.Decimals is not null)
                {
                    if (int.TryParse(fact.Decimals, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int decInt))
                        writer.WriteNumber("decimals", decInt);
                    else
                        writer.WriteString("decimals", fact.Decimals);
                }
                if (fact.Precision is not null)
                    writer.WriteString("precision", fact.Precision);
                if (fact.IsEscaped)
                    writer.WriteBoolean("stxEscaped", true);

                writer.WritePropertyName("dimensions");
                writer.WriteStartObject();
                writer.WriteString("concept", FormatQName(fact.Name, uriToPrefix));

                if (fact.ContextRef is not null && instance.Contexts.TryGetValue(fact.ContextRef, out XbrlContext? ctx))
                {
                    writer.WriteString("stxContextId", ctx.Id);
                    writer.WriteString("entity", string.Concat(ctx.Entity.Scheme, "|", ctx.Entity.Identifier));
                    writer.WriteString("period", ctx.Period.ToOimString());
                    List<string>? scenarioDimNames = null;
                    foreach (XbrlDimensionMember dim in ctx.Entity.SegmentDimensions)
                        WriteJsonDimension(writer, dim, uriToPrefix, isSegment: true);
                    foreach (XbrlDimensionMember dim in ctx.ScenarioDimensions)
                    {
                        WriteJsonDimension(writer, dim, uriToPrefix, isSegment: false);
                        if (!dim.IsTyped)
                        {
                            scenarioDimNames ??= [];
                            scenarioDimNames.Add(FormatQName(dim.Dimension, uriToPrefix));
                        }
                    }
                    if (scenarioDimNames is not null)
                    {
                        writer.WritePropertyName("stxScenarioDims");
                        writer.WriteStartArray();
                        foreach (string sDim in scenarioDimNames)
                            writer.WriteStringValue(sDim);
                        writer.WriteEndArray();
                    }
                }

                if (fact.UnitRef is not null && instance.Units.TryGetValue(fact.UnitRef, out XbrlUnit? unit))
                {
                    writer.WriteString("stxUnitId", unit.Id);
                    writer.WriteString("unit", FormatUnitOim(unit, uriToPrefix));
                }

                if (fact.Language is not null)
                    writer.WriteString("language", fact.Language);

                writer.WriteEndObject(); // dimensions

                if (fact.FootnoteRefs.Count > 0)
                {
                    writer.WritePropertyName("links");
                    writer.WriteStartObject();
                    writer.WritePropertyName("footnote");
                    writer.WriteStartObject();
                    writer.WritePropertyName("_");
                    writer.WriteStartArray();
                    foreach (string fnId in fact.FootnoteRefs)
                        writer.WriteStringValue(fnId);
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }

                writer.WriteEndObject(); // fact
            }

            // Emit footnotes as OIM footnote objects preserving text, lang, and role losslessly.
            foreach (XbrlFootnote fn in instance.Footnotes.Values)
            {
                if (!emittedKeys.Add(fn.Id))
                    throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_DUP_KEY", "Footnote id collides with an existing fact key in xBRL-JSON.");
                writer.WritePropertyName(fn.Id);
                writer.WriteStartObject();
                writer.WriteString("value", fn.Text);
                writer.WriteBoolean("stxFootnote", true);
                if (fn.Role is not null)
                    writer.WriteString("stxFootnoteRole", fn.Role);
                if (fn.Language is not null)
                {
                    writer.WritePropertyName("dimensions");
                    writer.WriteStartObject();
                    writer.WriteString("language", fn.Language);
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();
            }

            writer.WriteEndObject(); // facts
            writer.WriteEndObject();
            writer.Flush();
        }

        output.Write(staged.WrittenSpan);
    }

    /// <summary>Serializes an <see cref="XbrlInstance"/> to UTF-8 OIM xBRL-JSON bytes.</summary>
    public static byte[] ToJsonUtf8Bytes(XbrlInstance instance)
    {
        using var buffer = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        ToJson(instance, buffer);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Serializes an <see cref="XbrlInstance"/> to an OIM xBRL-JSON string.</summary>
    public static string ToJsonString(XbrlInstance instance) =>
        Encoding.UTF8.GetString(ToJsonUtf8Bytes(instance));

    /// <summary>Parses an OIM 1.0 xBRL-JSON document back into a lossless <see cref="XbrlInstance"/>.</summary>
    public static XbrlInstance FromJson(ReadOnlySpan<byte> utf8Json, XbrlLimits? limits = null)
    {
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();
        if (utf8Json.Length > effectiveLimits.MaxDocumentBytes)
            throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_OIM_TOO_LARGE", "xBRL-JSON payload exceeds MaxDocumentBytes.");

        var namespaces = new Dictionary<string, string>(StringComparer.Ordinal);
        var schemaRefs = new List<string>();
        var linkbaseRefs = new List<string>();
        var contexts = new Dictionary<string, XbrlContext>(StringComparer.Ordinal);
        var units = new Dictionary<string, XbrlUnit>(StringComparer.Ordinal);
        var facts = new List<XbrlFact>();
        var footnotes = new Dictionary<string, XbrlFootnote>(StringComparer.Ordinal);

        try
        {
            using JsonDocument doc = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions { MaxDepth = effectiveLimits.MaxDepth });
            JsonElement root = doc.RootElement;
            ValidateJsonXml10Strings(root, "CXML_OIM_INVALID_XML_CHAR");
            if (root.ValueKind != JsonValueKind.Object)
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_ROOT", "xBRL-JSON root must be an object.");

            if (!root.TryGetProperty("documentInfo", out JsonElement docInfo) || docInfo.ValueKind != JsonValueKind.Object)
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_NO_DOCINFO", "xBRL-JSON requires documentInfo object.");

            if (!docInfo.TryGetProperty("documentType", out JsonElement docType) ||
                !string.Equals(docType.GetString(), XbrlNamespaces.OimJsonDocumentType, StringComparison.Ordinal))
            {
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_DOCTYPE", $"Expected documentType '{XbrlNamespaces.OimJsonDocumentType}'.");
            }

            if (docInfo.TryGetProperty("namespaces", out JsonElement nsElem) && nsElem.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty p in nsElem.EnumerateObject())
                    namespaces[p.Name] = p.Value.GetString() ?? string.Empty;
            }

            if (docInfo.TryGetProperty("taxonomy", out JsonElement taxElem) && taxElem.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in taxElem.EnumerateArray())
                {
                    if (item.GetString() is { Length: > 0 } s)
                        schemaRefs.Add(s);
                }
            }

            if (docInfo.TryGetProperty("stxLinkbaseRefs", out JsonElement lbElem) && lbElem.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in lbElem.EnumerateArray())
                {
                    if (item.GetString() is { Length: > 0 } s)
                        linkbaseRefs.Add(s);
                }
            }

            if (!root.TryGetProperty("facts", out JsonElement factsElem) || factsElem.ValueKind != JsonValueKind.Object)
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_NO_FACTS", "xBRL-JSON requires facts object.");

            var ctxKeyMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var unitKeyMap = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (JsonProperty factProp in factsElem.EnumerateObject())
            {
                string factId = factProp.Name;
                JsonElement obj = factProp.Value;
                if (obj.ValueKind != JsonValueKind.Object)
                    throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_FACT", "xBRL-JSON fact entry must be an object.");

                bool isFootnote = obj.TryGetProperty("stxFootnote", out JsonElement fnFlag) && fnFlag.ValueKind == JsonValueKind.True;
                if (isFootnote)
                {
                    string fnText = obj.TryGetProperty("value", out JsonElement fv) ? fv.GetString() ?? string.Empty : string.Empty;
                    string? fnRole = obj.TryGetProperty("stxFootnoteRole", out JsonElement fr) ? fr.GetString() : null;
                    string? fnLang = null;
                    if (obj.TryGetProperty("dimensions", out JsonElement fd) && fd.TryGetProperty("language", out JsonElement fl))
                        fnLang = fl.GetString();
                    footnotes[factId] = new XbrlFootnote(factId, fnLang, fnRole, fnText);
                    continue;
                }

                if (facts.Count >= effectiveLimits.MaxFacts)
                    throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_XBRL_MAX_FACTS", "Exceeded MaxFacts while reading xBRL-JSON.");

                bool isNil = !obj.TryGetProperty("value", out JsonElement valElem) || valElem.ValueKind == JsonValueKind.Null;
                string rawValue = isNil ? string.Empty : ReadJsonValueExact(valElem);

                string? decimals = null;
                if (obj.TryGetProperty("decimals", out JsonElement decElem))
                {
                    decimals = decElem.ValueKind switch
                    {
                        JsonValueKind.Number => decElem.GetRawText(),
                        JsonValueKind.String => decElem.GetString(),
                        _ => throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_DECIMALS", "xBRL-JSON fact has invalid decimals JSON type."),
                    };
                }
                string? precision = obj.TryGetProperty("precision", out JsonElement precElem) ? RequireJsonString(precElem, "precision", factId) : null;
                bool isEscaped = obj.TryGetProperty("stxEscaped", out JsonElement escElem) && escElem.ValueKind == JsonValueKind.True;

                if (!obj.TryGetProperty("dimensions", out JsonElement dimsElem) || dimsElem.ValueKind != JsonValueKind.Object)
                    throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_NO_DIMS", "xBRL-JSON fact requires dimensions object.");

                if (!dimsElem.TryGetProperty("concept", out JsonElement conceptElem) || RequireJsonString(conceptElem, "concept", factId) is not { Length: > 0 } conceptStr)
                    throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_NO_CONCEPT", "xBRL-JSON fact requires concept dimension.");

                XmlExpandedName conceptName = XbrlGuards.ResolveQName(conceptStr, namespaces, useDefaultNamespace: false);
                string? lang = dimsElem.TryGetProperty("language", out JsonElement langElem) ? RequireJsonString(langElem, "language", factId) : null;
                string? ctxIdHint = dimsElem.TryGetProperty("stxContextId", out JsonElement cidElem) ? RequireJsonString(cidElem, "stxContextId", factId) : null;
                string? unitIdHint = dimsElem.TryGetProperty("stxUnitId", out JsonElement uidElem) ? RequireJsonString(uidElem, "stxUnitId", factId) : null;

                string entityStr = dimsElem.TryGetProperty("entity", out JsonElement entElem) ? RequireJsonString(entElem, "entity", factId) : string.Empty;
                ParseEntityOim(entityStr, out string scheme, out string identifier);

                XbrlPeriod period = dimsElem.TryGetProperty("period", out JsonElement perElem)
                    ? ParsePeriodOim(RequireJsonString(perElem, "period", factId))
                    : new XbrlPeriod(XbrlPeriodKind.Forever);

                HashSet<string>? explicitScenarioDims = null;
                if (dimsElem.TryGetProperty("stxScenarioDims", out JsonElement scenListElem))
                {
                    if (scenListElem.ValueKind != JsonValueKind.Array)
                        throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_SCEN_DIMS", "xBRL-JSON stxScenarioDims must be an array.");
                    explicitScenarioDims = [with(StringComparer.Ordinal)];
                    foreach (JsonElement item in scenListElem.EnumerateArray())
                        explicitScenarioDims.Add(RequireJsonString(item, "stxScenarioDims[]", factId));
                }

                var segDims = new List<XbrlDimensionMember>();
                var scenDims = new List<XbrlDimensionMember>();
                string? unitStr = null;

                foreach (JsonProperty dp in dimsElem.EnumerateObject())
                {
                    if (dp.Name is "concept" or "entity" or "period" or "language" or "stxContextId" or "stxUnitId" or "stxScenarioDims")
                        continue;
                    if (string.Equals(dp.Name, "unit", StringComparison.Ordinal))
                    {
                        unitStr = RequireJsonString(dp.Value, "unit", factId);
                        continue;
                    }

                    XmlExpandedName dimName = XbrlGuards.ResolveQName(dp.Name, namespaces, useDefaultNamespace: false);
                    if (dp.Value.ValueKind == JsonValueKind.Object)
                    {
                        string? tElem = dp.Value.TryGetProperty("element", out JsonElement te) ? RequireJsonString(te, "element", factId) : null;
                        string? tNs = dp.Value.TryGetProperty("namespace", out JsonElement tn) ? RequireJsonString(tn, "namespace", factId) : null;
                        string? tVal = dp.Value.TryGetProperty("value", out JsonElement tv) ? RequireJsonString(tv, "value", factId) : null;
                        bool isSeg = dp.Value.TryGetProperty("segment", out JsonElement sg) && sg.ValueKind == JsonValueKind.True;
                        var member = new XbrlDimensionMember(dimName, IsTyped: true, TypedMemberElementName: tElem, TypedMemberValue: tVal, TypedMemberNamespaceUri: tNs);
                        (isSeg ? segDims : scenDims).Add(member);
                    }
                    else
                    {
                        string memStr = RequireJsonString(dp.Value, dp.Name, factId);
                        XmlExpandedName memName = XbrlGuards.ResolveQName(memStr, namespaces, useDefaultNamespace: false);
                        bool isScenario = explicitScenarioDims is not null && explicitScenarioDims.Contains(dp.Name);
                        (isScenario ? scenDims : segDims).Add(new XbrlDimensionMember(dimName, IsTyped: false, ExplicitMember: memName));
                    }
                }

                string ctxSignature = ctxIdHint ?? BuildContextSignature(scheme, identifier, period, segDims, scenDims);
                if (!ctxKeyMap.TryGetValue(ctxSignature, out string? contextRef))
                {
                    contextRef = ctxIdHint ?? string.Create(CultureInfo.InvariantCulture, $"c{contexts.Count + 1}");
                    ctxKeyMap[ctxSignature] = contextRef;
                    contexts[contextRef] = new XbrlContext(contextRef, new XbrlEntity(scheme, identifier, segDims), period, scenDims);
                }

                string? unitRef = null;
                if (!string.IsNullOrEmpty(unitStr))
                {
                    string unitSig = unitIdHint ?? unitStr;
                    if (!unitKeyMap.TryGetValue(unitSig, out unitRef))
                    {
                        unitRef = unitIdHint ?? string.Create(CultureInfo.InvariantCulture, $"u{units.Count + 1}");
                        unitKeyMap[unitSig] = unitRef;
                        units[unitRef] = ParseUnitOim(unitRef, unitStr, namespaces);
                    }
                }

                var fnRefs = new List<string>();
                if (obj.TryGetProperty("links", out JsonElement linksElem) &&
                    linksElem.TryGetProperty("footnote", out JsonElement fnLink) &&
                    fnLink.TryGetProperty("_", out JsonElement fnArr) &&
                    fnArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement fnItem in fnArr.EnumerateArray())
                    {
                        if (fnItem.GetString() is { Length: > 0 } fid)
                            fnRefs.Add(fid);
                    }
                }

                bool isNumeric = unitRef is not null || decimals is not null || precision is not null;
                decimal? decVal = null;
                if (isNumeric && !isNil && XmlScalar.TryParseExactDecimal(rawValue.AsSpan().Trim(), allowExponent: true, out decimal parsedDec))
                    decVal = parsedDec;

                facts.Add(new XbrlFact(
                    factId,
                    conceptName,
                    isNumeric ? XbrlFactKind.Numeric : XbrlFactKind.NonNumeric,
                    contextRef,
                    unitRef,
                    decimals,
                    precision,
                    rawValue,
                    decVal,
                    isNil,
                    lang,
                    isEscaped,
                    fnRefs));
            }
        }
        catch (XbrlException)
        {
            throw;
        }
        catch (JsonException)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.OimError, "CXML_OIM_BAD_JSON", "Invalid xBRL-JSON payload.");
        }
        catch (InvalidOperationException)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.OimError, "CXML_OIM_BAD_JSON", "Invalid xBRL-JSON payload.");
        }

        return new XbrlInstance(schemaRefs, linkbaseRefs, contexts, units, facts, footnotes, namespaces);
    }

    /// <summary>Parses an OIM 1.0 xBRL-JSON string into a lossless <see cref="XbrlInstance"/>.</summary>
    public static XbrlInstance FromJson(string json, XbrlLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();
        if (json.Length > effectiveLimits.MaxDocumentBytes)
            throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_OIM_TOO_LARGE", "xBRL-JSON payload exceeds MaxDocumentBytes.");

        byte[] utf8 = [];
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(json);
        }
        catch (EncoderFallbackException)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.OimError, "CXML_OIM_BAD_JSON", "Invalid UTF-16 sequence in xBRL-JSON payload.");
        }

        return FromJson(utf8, effectiveLimits);
    }

    /// <summary>Converts an <see cref="XbrlInstance"/> into a lossless OIM 1.0 xBRL-CSV package.</summary>
    public static XbrlCsvPackage ToCsv(XbrlInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        Dictionary<string, string> prefixToUri = BuildNormalizedNamespaces(instance, out Dictionary<string, string> uriToPrefix);

        using var metaBuf = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
        using (var jw = new Utf8JsonWriter(metaBuf))
        {
            jw.WriteStartObject();
            jw.WritePropertyName("documentInfo");
            jw.WriteStartObject();
            jw.WriteString("documentType", XbrlNamespaces.OimCsvDocumentType);
            jw.WritePropertyName("namespaces");
            jw.WriteStartObject();
            foreach (KeyValuePair<string, string> kv in prefixToUri)
                jw.WriteString(kv.Key, kv.Value);
            jw.WriteEndObject();
            jw.WritePropertyName("taxonomy");
            jw.WriteStartArray();
            foreach (string sRef in instance.SchemaRefs)
                jw.WriteStringValue(sRef);
            jw.WriteEndArray();
            if (instance.LinkbaseRefs.Count > 0)
            {
                jw.WritePropertyName("stxLinkbaseRefs");
                jw.WriteStartArray();
                foreach (string lRef in instance.LinkbaseRefs)
                    jw.WriteStringValue(lRef);
                jw.WriteEndArray();
            }
            jw.WriteEndObject();

            jw.WritePropertyName("tables");
            jw.WriteStartObject();
            jw.WritePropertyName("facts");
            jw.WriteStartObject();
            jw.WriteString("url", FactsCsvFileName);
            jw.WriteEndObject();
            jw.WriteEndObject();

            if (instance.Footnotes.Count > 0)
            {
                jw.WritePropertyName("stxFootnotes");
                jw.WriteStartObject();
                foreach (XbrlFootnote fn in instance.Footnotes.Values)
                {
                    jw.WritePropertyName(fn.Id);
                    jw.WriteStartObject();
                    jw.WriteString("text", fn.Text);
                    if (fn.Language is not null) jw.WriteString("lang", fn.Language);
                    if (fn.Role is not null) jw.WriteString("role", fn.Role);
                    jw.WriteEndObject();
                }
                jw.WriteEndObject();
            }

            jw.WriteEndObject();
            jw.Flush();
        }

        var csv = new StringBuilder(1024);
        csv.Append(CsvHeader).Append('\n');
        for (int i = 0; i < instance.Facts.Count; i++)
        {
            XbrlFact fact = instance.Facts[i];
            if (fact.Kind == XbrlFactKind.Tuple) continue;

            XbrlContext? ctx = fact.ContextRef is not null && instance.Contexts.TryGetValue(fact.ContextRef, out XbrlContext? c) ? c : null;
            XbrlUnit? unit = fact.UnitRef is not null && instance.Units.TryGetValue(fact.UnitRef, out XbrlUnit? u) ? u : null;

            string pKind = ctx?.Period.Kind.ToString() ?? string.Empty;
            string pStart = ctx?.Period.Kind == XbrlPeriodKind.Instant ? (ctx.Period.Instant ?? string.Empty) : (ctx?.Period.StartDate ?? string.Empty);
            string pEnd = ctx?.Period.Kind == XbrlPeriodKind.Duration ? (ctx.Period.EndDate ?? string.Empty) : string.Empty;
            string unitText = unit is null ? string.Empty : string.Concat(unit.Id, "=", FormatUnitOim(unit, uriToPrefix));
            string dimsText = EncodeDimensionsCsv(ctx, uriToPrefix);
            string fnText = fact.FootnoteRefs.Count == 0 ? string.Empty : string.Join(';', fact.FootnoteRefs);

            AppendCsvField(csv, fact.Id ?? string.Empty); csv.Append(',');
            AppendCsvField(csv, FormatQName(fact.Name, uriToPrefix)); csv.Append(',');
            AppendCsvField(csv, fact.Kind.ToString()); csv.Append(',');
            AppendCsvField(csv, ctx?.Entity.Scheme ?? string.Empty); csv.Append(',');
            AppendCsvField(csv, ctx?.Entity.Identifier ?? string.Empty); csv.Append(',');
            AppendCsvField(csv, pKind); csv.Append(',');
            AppendCsvField(csv, pStart); csv.Append(',');
            AppendCsvField(csv, pEnd); csv.Append(',');
            AppendCsvField(csv, unitText); csv.Append(',');
            AppendCsvField(csv, fact.Decimals ?? string.Empty); csv.Append(',');
            AppendCsvField(csv, fact.Precision ?? string.Empty); csv.Append(',');
            AppendCsvField(csv, fact.Language ?? string.Empty); csv.Append(',');
            AppendCsvField(csv, fact.IsNil ? "true" : "false"); csv.Append(',');
            AppendCsvField(csv, fact.IsEscaped ? "true" : "false"); csv.Append(',');
            AppendCsvField(csv, fact.IsNil ? string.Empty : fact.RawValue); csv.Append(',');
            AppendCsvField(csv, dimsText); csv.Append(',');
            AppendCsvField(csv, fnText);
            csv.Append('\n');
        }

        byte[] csvBytes = [];
        try
        {
            csvBytes = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(csv.ToString());
        }
        catch (EncoderFallbackException)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.OimError, "CXML_OIM_BAD_CSV", "Invalid UTF-16 surrogate in xBRL-CSV output.");
        }

        var tables = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [FactsCsvFileName] = csvBytes,
        };

        return new XbrlCsvPackage(metaBuf.WrittenSpan.ToArray(), tables);
    }

    /// <summary>Parses an OIM 1.0 xBRL-CSV package back into a lossless <see cref="XbrlInstance"/>.</summary>
    public static XbrlInstance FromCsv(XbrlCsvPackage package, XbrlLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();
        if (package.MetadataJson is null)
            throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_CSV_JSON", "xBRL-CSV metadata JSON is missing.");
        if (package.MetadataJson.Length > effectiveLimits.MaxDocumentBytes)
            throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_OIM_TOO_LARGE", "xBRL-CSV metadata JSON exceeds MaxDocumentBytes.");
        if (package.Tables is null)
            throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_MISSING_TABLE", "xBRL-CSV package tables dictionary is missing.");

        var namespaces = new Dictionary<string, string>(StringComparer.Ordinal);
        var schemaRefs = new List<string>();
        var linkbaseRefs = new List<string>();
        var footnotes = new Dictionary<string, XbrlFootnote>(StringComparer.Ordinal);
        string tableUrl = FactsCsvFileName;

        try
        {
            using JsonDocument meta = JsonDocument.Parse(package.MetadataJson, new JsonDocumentOptions { MaxDepth = effectiveLimits.MaxDepth });
            JsonElement root = meta.RootElement;
            ValidateJsonXml10Strings(root, "CXML_OIM_INVALID_XML_CHAR");
            if (!root.TryGetProperty("documentInfo", out JsonElement docInfo) ||
                !docInfo.TryGetProperty("documentType", out JsonElement docType) ||
                !string.Equals(docType.GetString(), XbrlNamespaces.OimCsvDocumentType, StringComparison.Ordinal))
            {
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_CSV_META", $"Expected documentType '{XbrlNamespaces.OimCsvDocumentType}'.");
            }

            if (docInfo.TryGetProperty("namespaces", out JsonElement nsElem) && nsElem.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty p in nsElem.EnumerateObject())
                    namespaces[p.Name] = p.Value.GetString() ?? string.Empty;
            }
            if (docInfo.TryGetProperty("taxonomy", out JsonElement taxElem) && taxElem.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in taxElem.EnumerateArray())
                {
                    if (item.GetString() is { Length: > 0 } s) schemaRefs.Add(s);
                }
            }
            if (docInfo.TryGetProperty("stxLinkbaseRefs", out JsonElement lbElem) && lbElem.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in lbElem.EnumerateArray())
                {
                    if (item.GetString() is { Length: > 0 } s) linkbaseRefs.Add(s);
                }
            }
            if (root.TryGetProperty("tables", out JsonElement tablesElem) &&
                tablesElem.TryGetProperty("facts", out JsonElement ft) &&
                ft.TryGetProperty("url", out JsonElement u) &&
                u.GetString() is { Length: > 0 } urlStr)
            {
                tableUrl = urlStr;
            }
            if (root.TryGetProperty("stxFootnotes", out JsonElement fnObj) && fnObj.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty p in fnObj.EnumerateObject())
                {
                    string text = p.Value.TryGetProperty("text", out JsonElement te) ? te.GetString() ?? string.Empty : string.Empty;
                    string? lang = p.Value.TryGetProperty("lang", out JsonElement le) ? le.GetString() : null;
                    string? role = p.Value.TryGetProperty("role", out JsonElement re) ? re.GetString() : null;
                    footnotes[p.Name] = new XbrlFootnote(p.Name, lang, role, text);
                }
            }
        }
        catch (XbrlException)
        {
            throw;
        }
        catch (JsonException)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.OimError, "CXML_OIM_BAD_CSV_JSON", "Invalid xBRL-CSV metadata JSON.");
        }
        catch (InvalidOperationException)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.OimError, "CXML_OIM_BAD_CSV_JSON", "Invalid xBRL-CSV metadata JSON.");
        }

        if (!package.Tables.TryGetValue(tableUrl, out byte[]? csvBytes) || csvBytes is null)
            throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_MISSING_TABLE", "Referenced xBRL-CSV table was not found.");
        if (csvBytes.Length > effectiveLimits.MaxCsvBytes)
            throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_OIM_CSV_BYTES", "xBRL-CSV table exceeds MaxCsvBytes.");

        ReadOnlySpan<byte> csvSpan = csvBytes;
        if (csvSpan.Length >= 3 && csvSpan[0] == 0xEF && csvSpan[1] == 0xBB && csvSpan[2] == 0xBF)
        {
            csvSpan = csvSpan[3..];
            if (csvSpan.Length >= 3 && csvSpan[0] == 0xEF && csvSpan[1] == 0xBB && csvSpan[2] == 0xBF)
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_CSV", "xBRL-CSV table contains duplicate leading UTF-8 BOM.");
        }

        string csvText = string.Empty;
        try
        {
            csvText = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetString(csvSpan);
        }
        catch (DecoderFallbackException)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.OimError, "CXML_OIM_BAD_CSV", "Invalid UTF-8 byte sequence in xBRL-CSV table.");
        }
        if (!XmlName.IsValidXmlChars(csvText.AsSpan(), XmlVersion.Xml10))
            throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_INVALID_XML_CHAR", "xBRL-CSV table contains a disallowed XML 1.0 character.");
        List<List<string>> rows = ParseRfc4180Csv(csvText, effectiveLimits.MaxCsvRows);
        if (rows.Count == 0)
            throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_EMPTY_CSV", "xBRL-CSV table is empty.");

        var contexts = new Dictionary<string, XbrlContext>(StringComparer.Ordinal);
        var ctxMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var units = new Dictionary<string, XbrlUnit>(StringComparer.Ordinal);
        var facts = new List<XbrlFact>(Math.Max(0, rows.Count - 1));

        for (int r = 1; r < rows.Count; r++)
        {
            List<string> cols = rows[r];
            if (cols.Count != 17)
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_CSV_COLS", string.Create(CultureInfo.InvariantCulture, $"xBRL-CSV row {r + 1} expected 17 columns, found {cols.Count}."));

            string? id = cols[0].Length == 0 ? null : cols[0];
            XmlExpandedName concept = XbrlGuards.ResolveQName(cols[1], namespaces, useDefaultNamespace: false);
            if (!Enum.TryParse<XbrlFactKind>(cols[2], ignoreCase: false, out XbrlFactKind kind))
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_FACT_KIND", string.Create(CultureInfo.InvariantCulture, $"Invalid xBRL-CSV fact kind on row {r + 1}."));
            string scheme = cols[3];
            string identifier = cols[4];
            if (!Enum.TryParse<XbrlPeriodKind>(cols[5], ignoreCase: false, out XbrlPeriodKind pKind))
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_PERIOD_KIND", string.Create(CultureInfo.InvariantCulture, $"Invalid xBRL-CSV period kind on row {r + 1}."));
            XbrlPeriod period = pKind switch
            {
                XbrlPeriodKind.Instant => new XbrlPeriod(pKind, Instant: cols[6]),
                XbrlPeriodKind.Duration => new XbrlPeriod(pKind, StartDate: cols[6], EndDate: cols[7]),
                _ => new XbrlPeriod(XbrlPeriodKind.Forever),
            };
            XbrlGuards.ValidatePeriod(period, XbrlFailureKind.OimError, "CXML_OIM_BAD_PERIOD");
            DecodeDimensionsCsv(cols[15], namespaces, out List<XbrlDimensionMember> segDims, out List<XbrlDimensionMember> scenDims);

            string ctxSig = BuildContextSignature(scheme, identifier, period, segDims, scenDims);
            if (!ctxMap.TryGetValue(ctxSig, out string? contextRef))
            {
                contextRef = string.Create(CultureInfo.InvariantCulture, $"c{contexts.Count + 1}");
                ctxMap[ctxSig] = contextRef;
                contexts[contextRef] = new XbrlContext(contextRef, new XbrlEntity(scheme, identifier, segDims), period, scenDims);
            }

            string? unitRef = null;
            if (cols[8].Length > 0)
            {
                int eq = cols[8].IndexOf('=', StringComparison.Ordinal);
                if (eq > 0)
                {
                    unitRef = cols[8][..eq];
                    string unitExpr = cols[8][(eq + 1)..];
                    units.TryAdd(unitRef, ParseUnitOim(unitRef, unitExpr, namespaces));
                }
            }

            string? decimals = cols[9].Length == 0 ? null : cols[9];
            string? precision = cols[10].Length == 0 ? null : cols[10];
            string? lang = cols[11].Length == 0 ? null : cols[11];
            bool isNil = string.Equals(cols[12], "true", StringComparison.Ordinal);
            bool isEscaped = string.Equals(cols[13], "true", StringComparison.Ordinal);
            string rawValue = cols[14];
            string[] fnRefs = cols[16].Length == 0 ? [] : cols[16].Split(';', StringSplitOptions.RemoveEmptyEntries);

            decimal? decVal = null;
            if (kind == XbrlFactKind.Numeric && !isNil && XmlScalar.TryParseExactDecimal(rawValue.AsSpan().Trim(), allowExponent: true, out decimal parsed))
                decVal = parsed;

            facts.Add(new XbrlFact(id, concept, kind, contextRef, unitRef, decimals, precision, rawValue, decVal, isNil, lang, isEscaped, fnRefs));
        }

        return new XbrlInstance(schemaRefs, linkbaseRefs, contexts, units, facts, footnotes, namespaces);
    }

    private static Dictionary<string, string> BuildNormalizedNamespaces(XbrlInstance instance, out Dictionary<string, string> uriToPrefix)
    {
        var prefixToUri = new Dictionary<string, string>(StringComparer.Ordinal);
        var localUriToPrefix = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (KeyValuePair<string, string> kv in instance.Namespaces)
        {
            if (kv.Key.Length > 0 && kv.Value.Length > 0 && !string.Equals(kv.Key, "xml", StringComparison.Ordinal))
            {
                prefixToUri.TryAdd(kv.Key, kv.Value);
                localUriToPrefix.TryAdd(kv.Value, kv.Key);
            }
        }

        int synth = 0;
        void Ensure(string uri)
        {
            if (uri.Length == 0) return;
            ref string? mapped = ref CollectionsMarshal.GetValueRefOrAddDefault(localUriToPrefix, uri, out bool exists);
            if (exists) return;
            string p;
            do { p = string.Create(CultureInfo.InvariantCulture, $"ns{++synth}"); } while (!prefixToUri.TryAdd(p, uri));
            mapped = p;
        }

        foreach (XbrlFact f in instance.Facts) Ensure(f.Name.Namespace);
        foreach (XbrlUnit u in instance.Units.Values)
        {
            foreach (XmlExpandedName m in u.NumeratorMeasures) Ensure(m.Namespace);
            foreach (XmlExpandedName m in u.DenominatorMeasures) Ensure(m.Namespace);
        }
        foreach (XbrlContext c in instance.Contexts.Values)
        {
            foreach (XbrlDimensionMember d in c.AllDimensions)
            {
                Ensure(d.Dimension.Namespace);
                if (d.ExplicitMember is { } em) Ensure(em.Namespace);
                if (d.TypedMemberNamespaceUri is { Length: > 0 } tn) Ensure(tn);
            }
        }

        uriToPrefix = localUriToPrefix;
        return prefixToUri;
    }

    private static string FormatQName(XmlExpandedName name, Dictionary<string, string> uriToPrefix) =>
        XbrlGuards.FormatXmlExpandedName(name, uriToPrefix);

    private static string FormatUnitOim(XbrlUnit unit, Dictionary<string, string> uriToPrefix)
    {
        if (!unit.IsDivide && unit.NumeratorMeasures.Count == 1)
            return FormatQName(unit.NumeratorMeasures[0], uriToPrefix);

        var sb = new StringBuilder();
        for (int i = 0; i < unit.NumeratorMeasures.Count; i++)
        {
            if (i > 0) sb.Append('*');
            sb.Append(FormatQName(unit.NumeratorMeasures[i], uriToPrefix));
        }

        if (unit.IsDivide)
        {
            sb.Append('/');
            for (int i = 0; i < unit.DenominatorMeasures.Count; i++)
            {
                if (i > 0) sb.Append('*');
                sb.Append(FormatQName(unit.DenominatorMeasures[i], uriToPrefix));
            }
        }

        return sb.ToString();
    }

    private static XbrlUnit ParseUnitOim(string id, string unitExpr, Dictionary<string, string> namespaces)
    {
        ReadOnlySpan<char> expr = unitExpr.AsSpan();
        int slash = expr.IndexOf('/');
        ReadOnlySpan<char> numPart = slash >= 0 ? expr[..slash] : expr;
        ReadOnlySpan<char> denPart = slash >= 0 ? expr[(slash + 1)..] : default;

        var num = ParseMeasureList(numPart, namespaces);
        List<XmlExpandedName> den = slash >= 0 ? ParseMeasureList(denPart, namespaces) : [];
        return new XbrlUnit(id, num, den);
    }

    private static List<XmlExpandedName> ParseMeasureList(ReadOnlySpan<char> part, Dictionary<string, string> namespaces)
    {
        var list = new List<XmlExpandedName>();
        if (part.IsEmpty)
            return list;
        foreach (Range range in part.Split('*'))
        {
            ReadOnlySpan<char> token = part[range];
            if (token.IsEmpty)
                continue;
            list.Add(XbrlGuards.ResolveQName(token, namespaces, useDefaultNamespace: false));
        }
        return list;
    }

    private static void WriteJsonDimension(Utf8JsonWriter writer, XbrlDimensionMember dim, Dictionary<string, string> uriToPrefix, bool isSegment)
    {
        writer.WritePropertyName(FormatQName(dim.Dimension, uriToPrefix));
        if (!dim.IsTyped && dim.ExplicitMember is { } em && isSegment)
        {
            writer.WriteStringValue(FormatQName(em, uriToPrefix));
        }
        else if (!dim.IsTyped && dim.ExplicitMember is { } em2)
        {
            writer.WriteStringValue(FormatQName(em2, uriToPrefix));
        }
        else
        {
            writer.WriteStartObject();
            if (dim.TypedMemberElementName is not null) writer.WriteString("element", dim.TypedMemberElementName);
            if (dim.TypedMemberNamespaceUri is not null) writer.WriteString("namespace", dim.TypedMemberNamespaceUri);
            writer.WriteString("value", dim.TypedMemberValue ?? string.Empty);
            if (isSegment) writer.WriteBoolean("segment", true);
            writer.WriteEndObject();
        }
    }

    private static string ReadJsonValueExact(JsonElement elem) => elem.ValueKind switch
    {
        JsonValueKind.String => elem.GetString() ?? string.Empty,
        JsonValueKind.Number => elem.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => elem.GetRawText(),
    };

    private static void ParseEntityOim(string entityStr, out string scheme, out string identifier)
    {
        int bar = entityStr.IndexOf('|', StringComparison.Ordinal);
        if (bar >= 0)
        {
            scheme = entityStr[..bar];
            identifier = entityStr[(bar + 1)..];
            return;
        }
        int colon = entityStr.AsSpan().LastIndexOf(':');
        if (colon > 0)
        {
            scheme = entityStr[..colon];
            identifier = entityStr[(colon + 1)..];
            return;
        }
        scheme = string.Empty;
        identifier = entityStr;
    }

    private static XbrlPeriod ParsePeriodOim(string periodStr)
    {
        if (string.Equals(periodStr, "forever", StringComparison.Ordinal))
            return new XbrlPeriod(XbrlPeriodKind.Forever);
        if (string.IsNullOrEmpty(periodStr))
            throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_PERIOD", "OIM period value cannot be empty.");
        int slash = periodStr.IndexOf('/', StringComparison.Ordinal);
        XbrlPeriod period;
        if (slash >= 0)
        {
            if (periodStr.AsSpan(slash + 1).IndexOf('/') >= 0)
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_PERIOD", "OIM duration period contains more than one '/'.");
            period = new XbrlPeriod(XbrlPeriodKind.Duration, StartDate: periodStr[..slash], EndDate: periodStr[(slash + 1)..]);
        }
        else
        {
            period = new XbrlPeriod(XbrlPeriodKind.Instant, Instant: periodStr);
        }

        XbrlGuards.ValidatePeriod(period, XbrlFailureKind.OimError, "CXML_OIM_BAD_PERIOD");
        return period;
    }

    private static string BuildContextSignature(string scheme, string identifier, XbrlPeriod period, List<XbrlDimensionMember> seg, List<XbrlDimensionMember> scen)
    {
        var sb = new StringBuilder();
        sb.Append(scheme).Append('|').Append(identifier).Append('|').Append(period.ToOimString());
        foreach (XbrlDimensionMember d in seg)
            sb.Append("|S:").Append(d.Dimension.Namespace).Append(':').Append(d.Dimension.Name).Append('=').Append(d.IsTyped ? d.TypedMemberValue : d.ExplicitMember?.ToString());
        foreach (XbrlDimensionMember d in scen)
            sb.Append("|C:").Append(d.Dimension.Namespace).Append(':').Append(d.Dimension.Name).Append('=').Append(d.IsTyped ? d.TypedMemberValue : d.ExplicitMember?.ToString());
        return sb.ToString();
    }

    private static string EncodeDimensionsCsv(XbrlContext? ctx, Dictionary<string, string> uriToPrefix)
    {
        if (ctx is null || (ctx.Entity.SegmentDimensions.Count == 0 && ctx.ScenarioDimensions.Count == 0))
            return string.Empty;

        var parts = new List<string>();
        foreach (XbrlDimensionMember d in ctx.Entity.SegmentDimensions)
            parts.Add(EncodeOneDim("S", d, uriToPrefix));
        foreach (XbrlDimensionMember d in ctx.ScenarioDimensions)
            parts.Add(EncodeOneDim("C", d, uriToPrefix));
        return string.Join(';', parts);
    }

    private static string EncodeOneDim(string kind, XbrlDimensionMember d, Dictionary<string, string> uriToPrefix)
    {
        string dimKey = FormatQName(d.Dimension, uriToPrefix);
        if (!d.IsTyped && d.ExplicitMember is { } em)
            return string.Concat(kind, ":E:", dimKey, "=", FormatQName(em, uriToPrefix));
        return string.Concat(kind, ":T:", dimKey, "=", Uri.EscapeDataString(d.TypedMemberNamespaceUri ?? string.Empty), "|", Uri.EscapeDataString(d.TypedMemberElementName ?? string.Empty), "|", Uri.EscapeDataString(d.TypedMemberValue ?? string.Empty));
    }

    private static void DecodeDimensionsCsv(string encoded, Dictionary<string, string> namespaces, out List<XbrlDimensionMember> seg, out List<XbrlDimensionMember> scen)
    {
        seg = [];
        scen = [];
        if (encoded.Length == 0) return;
        foreach (string part in encoded.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length < 5 || part[1] != ':' || part[3] != ':')
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_DIM_CSV", "Invalid xBRL-CSV dimension encoding.");
            bool isSeg = part[0] == 'S';
            bool isTyped = part[2] == 'T';
            string rest = part[4..];
            int eq = rest.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
                throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_DIM_CSV", "Invalid xBRL-CSV dimension entry.");
            XmlExpandedName dimName = XbrlGuards.ResolveQName(rest[..eq], namespaces, useDefaultNamespace: false);
            string rhs = rest[(eq + 1)..];
            XbrlDimensionMember member;
            if (!isTyped)
            {
                member = new XbrlDimensionMember(dimName, IsTyped: false, ExplicitMember: XbrlGuards.ResolveQName(rhs, namespaces, useDefaultNamespace: false));
            }
            else
            {
                string[] triple = rhs.Split('|');
                if (triple.Length != 3)
                    throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_TYPED_CSV", "Invalid xBRL-CSV typed dimension entry.");
                string typedNs = Uri.UnescapeDataString(triple[0]);
                string typedElem = Uri.UnescapeDataString(triple[1]);
                string typedVal = Uri.UnescapeDataString(triple[2]);
                if (!XmlName.IsValidXmlChars(typedNs.AsSpan(), XmlVersion.Xml10) ||
                    !XmlName.IsValidXmlChars(typedElem.AsSpan(), XmlVersion.Xml10) ||
                    !XmlName.IsValidXmlChars(typedVal.AsSpan(), XmlVersion.Xml10))
                {
                    throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_INVALID_XML_CHAR", "xBRL-CSV typed dimension contains a disallowed XML 1.0 character.");
                }
                member = new XbrlDimensionMember(
                    dimName,
                    IsTyped: true,
                    TypedMemberNamespaceUri: typedNs,
                    TypedMemberElementName: typedElem,
                    TypedMemberValue: typedVal);
            }
            (isSeg ? seg : scen).Add(member);
        }
    }

    private static void AppendCsvField(StringBuilder sb, string value)
    {
        bool needsQuote = value.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        if (!needsQuote)
        {
            sb.Append(value);
            return;
        }
        sb.Append('"');
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '"') sb.Append("\"\"");
            else sb.Append(c);
        }
        sb.Append('"');
    }

    private static void ValidateJsonXml10Strings(JsonElement root, string invalidCharCode)
    {
        var stack = new Stack<JsonElement>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            JsonElement current = stack.Pop();
            switch (current.ValueKind)
            {
                case JsonValueKind.String:
                    string? s = current.GetString();
                    if (s is not null && !XmlName.IsValidXmlChars(s.AsSpan(), XmlVersion.Xml10))
                    {
                        throw new XbrlException(
                            XbrlFailureKind.OimError,
                            invalidCharCode,
                            "OIM JSON string contains a disallowed XML 1.0 character or unpaired UTF-16 surrogate.");
                    }
                    break;
                case JsonValueKind.Object:
                    foreach (JsonProperty prop in current.EnumerateObject())
                    {
                        string name = prop.Name;
                        if (!XmlName.IsValidXmlChars(name.AsSpan(), XmlVersion.Xml10))
                        {
                            throw new XbrlException(
                                XbrlFailureKind.OimError,
                                invalidCharCode,
                                "OIM JSON property name contains a disallowed XML 1.0 character or unpaired UTF-16 surrogate.");
                        }
                        stack.Push(prop.Value);
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (JsonElement item in current.EnumerateArray())
                    {
                        stack.Push(item);
                    }
                    break;
            }
        }
    }

    private static string RequireJsonString(JsonElement elem, string propertyName, string factId)
    {
        _ = (propertyName, factId);
        if (elem.ValueKind != JsonValueKind.String)
            throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_BAD_JSON_TYPE", "xBRL-JSON property must be a JSON string.");
        return elem.GetString() ?? string.Empty;
    }

    private static List<List<string>> ParseRfc4180Csv(string csv, int maxRows)
    {
        var rows = new List<List<string>>();
        var row = new List<string>(17);
        var field = new StringBuilder();
        bool inQuotes = false;
        bool afterClosingQuote = false;

        for (int i = 0; i < csv.Length; i++)
        {
            char c = csv[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < csv.Length && csv[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                        afterClosingQuote = true;
                    }
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (afterClosingQuote)
            {
                if (c == ',')
                {
                    afterClosingQuote = false;
                    row.Add(field.ToString());
                    field.Clear();
                }
                else if (c is '\r' or '\n')
                {
                    afterClosingQuote = false;
                    if (c == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n') i++;
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    if (rows.Count > maxRows + 1)
                        throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_OIM_CSV_ROWS", "xBRL-CSV exceeded MaxCsvRows.");
                    row = [with(17)];
                }
                else
                {
                    throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_CSV_QUOTE", "Unexpected character after closing quote in CSV field.");
                }
            }
            else
            {
                if (c == '"')
                {
                    if (field.Length != 0)
                        throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_CSV_QUOTE", "Unexpected quote inside unquoted CSV field.");
                    inQuotes = true;
                }
                else if (c == ',')
                {
                    row.Add(field.ToString());
                    field.Clear();
                }
                else if (c is '\r' or '\n')
                {
                    if (c == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n') i++;
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    if (rows.Count > maxRows + 1)
                        throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_OIM_CSV_ROWS", "xBRL-CSV exceeded MaxCsvRows.");
                    row = [with(17)];
                }
                else
                {
                    field.Append(c);
                }
            }
        }

        if (inQuotes)
            throw new XbrlException(XbrlFailureKind.OimError, "CXML_OIM_CSV_UNTERM_QUOTE", "Unterminated quoted field in CSV.");

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
