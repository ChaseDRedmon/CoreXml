using System.Collections.Generic;
using System.Text;

namespace System.Text.Xml.Internal.Reader;

// Attribute/declaration validity only, not a document/content-model validator. The caller
// supplies the published model, observes every actual Element exactly once, and calls
// Finish only after clean EOF. A diagnostic is definitive invalidity even if materialization
// is incomplete; a null diagnostic is success only after Finish with IsComplete true.
internal sealed class DtdAttributeValidator
{
    // ponytail: fixed per-document ceilings; larger inputs require a separately reviewed
    // budget contract. Work includes repeated scans; storage includes names and IDREF URIs.
    private const int WorkLimit = 1024 * 1024;
    private const int StorageLimit = 64 * 1024;
    private const int ValueLimit = 4096;
    // Notification retention is separate from validity evidence: exhausting it does not
    // turn a complete validity verdict into an incomplete one.
    private const int EntityUseLimit = 4096;
    private readonly List<XmlDtdEntityUse> _entityUses = new();
    private int _entityUseUnits;
    internal bool IsEntityUseComplete { get; private set; } = true;
    internal IReadOnlyList<XmlDtdEntityUse> EntityUses => _entityUses.AsReadOnly();
    private readonly DtdModel _model;
    private readonly bool _standalone;
    private readonly bool _standaloneEntityProvenanceIncomplete;
    private readonly bool _fourthEdition;
    private readonly Dictionary<string, List<DtdAttributeDefinition>> _attributes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EntityDefinition>? _unparsedEntities;
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SourceLocation> _references = new(StringComparer.Ordinal);
    private int _work;
    private int _storage;
    private bool _finished;

    internal (string Rule, string Message, SourceLocation Location)? FirstDiagnostic { get; private set; }
    internal bool IsComplete { get; private set; } = true;

    internal DtdAttributeValidator(DtdModel model, bool standalone, bool standaloneEntityOriginChecks, bool fourthEdition = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _standalone = standalone;
        _fourthEdition = fourthEdition;
        if (model.ValidationEvidence is not { IsComplete: true } evidence)
        {
            IsComplete = false;
            return;
        }
        if (evidence.FirstDiagnostic is { } diagnostic)
        {
            string rule = diagnostic.Rule switch
            {
                DtdDeclarationRule.DuplicateElement => "Unique Element Type Declaration",
                DtdDeclarationRule.DuplicateNotation => "Unique Notation Name",
                DtdDeclarationRule.DuplicateMixedName => "No Duplicate Types",
                DtdDeclarationRule.DuplicateEnumerationToken => "No Duplicate Tokens",
                DtdDeclarationRule.EntityDeclared => "EntityDeclared",
                DtdDeclarationRule.ProperGroupPeNesting => "Proper Group/PE Nesting",
                DtdDeclarationRule.ProperDeclarationPeNesting => "Proper Declaration/PE Nesting",
                _ => ""
            };
            if (rule.Length == 0) { IsComplete = false; return; }
            Report(rule, diagnostic.Rule switch
            {
                DtdDeclarationRule.EntityDeclared => "An entity declaration contains an undeclared entity reference.",
                DtdDeclarationRule.ProperGroupPeNesting => "A content-model parenthesis group does not open and close in the same entity.",
                DtdDeclarationRule.ProperDeclarationPeNesting => "A DTD markup declaration does not open and close in the same entity.",
                _ => "The DTD contains a duplicate declaration or token."
            }, diagnostic.Location);
        }

        foreach (var declaration in evidence.Attributes)
        {
            if (!Work(1 + declaration.ElementName.Length + declaration.Name.Length)) return;
            // E9: even losing/unused defaults must satisfy lexical syntax; they do not
            // introduce identities or require ENTITY defaults to bind unparsed entities.
            bool unresolvedDefault = HasMissingReference(declaration.ValueParts);
            if (!unresolvedDefault && declaration.DefaultValue is { } value)
                ValidateValue(declaration.Type, declaration.AllowedValues, value,
                    declaration.Location, effective: false);
            // Declaration-local constraints apply even when an earlier declaration wins.
            if (declaration.Type == DtdAttributeType.Id &&
                declaration.DefaultKind is not (DtdDefaultKind.Required or DtdDefaultKind.Implied))
                Report("ID Attribute Default", "An ID attribute must be #REQUIRED or #IMPLIED.", declaration.Location);
            if (declaration.Type == DtdAttributeType.Notation)
            {
                if (model.Elements.TryGetValue(declaration.ElementName, out var element) && element.ContentKind == DtdContentKind.Empty)
                    Report("No Notation on Empty Element", "An EMPTY element type cannot have a NOTATION attribute.", declaration.Location);
                foreach (string name in declaration.AllowedValues)
                {
                    if (!Work(1 + name.Length)) return;
                    if (!model.Notations.ContainsKey(name))
                        Report("Notation Attributes", "A NOTATION alternative has no notation declaration.", declaration.Location);
                }
            }
            if (string.Equals(declaration.Name, "xml:space", StringComparison.Ordinal))
            {
                bool valid = declaration.Type == DtdAttributeType.Enumeration && declaration.AllowedValues.Count != 0;
                foreach (string name in declaration.AllowedValues)
                {
                    if (!Work(1 + name.Length)) return;
                    if (name is not ("default" or "preserve")) valid = false;
                }
                // Duplicate alternatives have their own No Duplicate Tokens evidence.
                if (!valid)
                    Report("xml:space", "The xml:space declaration must enumerate only default, preserve, or both.", declaration.Location);
            }
            if ((declaration.DefaultKind is DtdDefaultKind.Default or DtdDefaultKind.Fixed) &&
                declaration.DefaultValue is null)
                IsComplete = false;
            if (!declaration.IsFirstBinding) continue;
            if (!model.Attributes.TryGetValue((declaration.ElementName, declaration.Name), out var binding) ||
                binding.Type != declaration.Type || binding.DefaultKind != declaration.DefaultKind ||
!string.Equals(binding.DefaultValue, declaration.DefaultValue, StringComparison.Ordinal))
            {
                IsComplete = false;
                return;
            }
            if (!Store(1 + binding.ElementName.Length + binding.Name.Length)) return;
            if (!_attributes.TryGetValue(binding.ElementName, out var list))
                _attributes.Add(binding.ElementName, list = new());
            if (binding.Type is DtdAttributeType.Id or DtdAttributeType.Notation)
            {
                foreach (var previous in list)
                {
                    if (!Work(1)) return;
                    if (binding.Type == previous.Type)
                        Report(binding.Type == DtdAttributeType.Id ? "One ID per Element Type" : "One Notation Per Element Type",
                            "An element type has more than one attribute of this type.", binding.Origin.Location);
                }
            }
            else if (!Work(list.Count)) return;
            list.Add(binding);
        }
        // No silently omitted effective declarations, even for a manually supplied model.
        int count = 0;
        foreach (var list in _attributes.Values) count += list.Count;
        if (count != model.Attributes.Count) IsComplete = false;
        foreach (var entity in model.Entities.Values)
        {
            if (!Work(1)) return;
            if (standalone && entity.Origin is not { IsExternalMarkupDeclaration: false } &&
                !(standaloneEntityOriginChecks && entity.Origin is { IsExternalMarkupDeclaration: true } &&
                    !entity.IsParameter && !entity.IsExternal && !entity.IsUnparsed))
                _standaloneEntityProvenanceIncomplete = true;
            if (!entity.IsParameter && entity.IsUnparsed)
                (_unparsedEntities ??= new Dictionary<string, EntityDefinition>(StringComparer.Ordinal)).TryAdd(entity.Name, entity);
            if (!entity.IsParameter && entity.NotationName is { } notation && !model.Notations.ContainsKey(notation))
                Report("Notation Declared", "An unparsed entity names an undeclared notation.",
                    entity.Origin?.Location ?? new SourceLocation(entity.BaseUri, entity.Line, entity.Column, 0));
        }
        // Preserve existing effective-binding diagnostic priority; inspect losing
        // NDataDecl observations against the completed notation table separately.
        foreach (var (name, location) in evidence.LosingNotationReferences)
        {
            if (!Work(1 + name.Length)) return;
            if (!model.Notations.ContainsKey(name))
                Report("Notation Declared", "An unparsed entity names an undeclared notation.", location);
        }
    }

    internal void ObserveElement(CoreXmlReader reader, StandardXmlReader candidate)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (_finished) throw new InvalidOperationException("Validation has already finished.");
        if (reader.NodeType != CoreXmlNodeType.Element)
            throw new InvalidOperationException("ObserveElement requires the current Element node.");
        if (!IsComplete) return;
        string elementName = reader.Name;
        SourceLocation elementLocation = Location(reader);
        if (!Work(1 + elementName.Length)) return;
        if (!_model.Elements.ContainsKey(elementName))
            Report("Element Valid", "The element type has no declaration.", elementLocation);
        HashSet<string>? seen = null;
        int seenUnits = 0;
        try
        {
            for (int i = 0; i < reader.AttributeCount; i++)
            {
                reader.MoveToAttribute(i);
                string name = reader.Name;
                if (!Work(1 + name.Length)) return;
                if (name.Length + 1 > StorageLimit - seenUnits) { IsComplete = false; return; }
                seenUnits += name.Length + 1;
                (seen ??= new(StringComparer.Ordinal)).Add(name);
                bool isDefault = reader.IsDefault;
                bool? tokenizedNormalizationChanged = candidate.CurrentAttributeTokenizedNormalizationChanged;
                _model.Attributes.TryGetValue((elementName, name), out var binding);
                SourceLocation location = isDefault && binding is not null ? binding.Origin.Location : Location(reader);
                if (binding is null)
                    Report("Attribute Value Type", "The attribute has no declaration for this element type.", location);
                // Never access Attribute.Value/GetAttribute: unresolved values are exposed
                // as actual EntityReference events, not flattened replacement spellings.
                string? firstText = null;
                StringBuilder? value = null;
                bool missing = false;
                while (reader.ReadAttributeValue())
                {
                    if (!Work(1)) return;
                    if (reader.NodeType == CoreXmlNodeType.EntityReference)
                    {
                        missing = true;
                        var reference = (reader as StandardXmlReader)?.UnresolvedReference;
                        if (!_model.Entities.ContainsKey((reader.Name, false)))
                            Report("Entity Declared", "An attribute value contains an undeclared entity reference.",
                                reference?.Location ?? Location(reader));
                        // Either way the effective value is unavailable. Preserve any
                        // definitive undeclared-entity diagnostic without reconciling IDs.
                        IsComplete = false;
                    }
                    else if (reader.NodeType == CoreXmlNodeType.Text)
                    {
                        string text = reader.Value;
                        if (!Work(text.Length)) return;
                        if (text.Length > ValueLimit - (value?.Length ?? firstText?.Length ?? 0)) { IsComplete = false; return; }
                        if (firstText is null) firstText = text;
                        else (value ??= new StringBuilder(firstText)).Append(text);
                    }
                    else { IsComplete = false; return; }
                }
                if (binding is null || missing) continue;
                string normalized = value?.ToString() ?? firstText ?? string.Empty;
                if (isDefault && (binding.DefaultKind == DtdDefaultKind.Implied ||
                    binding.DefaultKind == DtdDefaultKind.Default && !string.Equals(normalized, binding.DefaultValue, StringComparison.Ordinal)))
                    IsComplete = false;
                if (binding.DefaultKind == DtdDefaultKind.Required && isDefault)
                    Report("Required Attribute", "A required attribute was not explicitly specified.", location);
                if (binding.DefaultKind == DtdDefaultKind.Fixed)
                {
                    if (!HasMissingReference(binding.ValueParts) && !string.Equals(normalized, binding.DefaultValue, StringComparison.Ordinal))
                        Report("Fixed Attribute Default", "The attribute value differs from its fixed default.", location);
                }
                if (_standalone && binding.Origin.IsExternalMarkupDeclaration)
                {
                    if (isDefault)
                        Report("Standalone Document Declaration", "An external markup declaration supplied an attribute default.", location);
                    else if (binding.Type != DtdAttributeType.CData)
                    {
                        if (tokenizedNormalizationChanged == true)
                            Report("Standalone Document Declaration", "An external markup declaration changed an explicit attribute's normalized value.", location);
                        else if (tokenizedNormalizationChanged is null)
                            IsComplete = false;
                    }
                }
                ValidateValue(binding.Type, binding.AllowedValues, normalized, location, effective: true,
                    (elementName, name, isDefault));
            }
        }
        finally { reader.MoveToElement(); }
        if (_attributes.TryGetValue(elementName, out var declarations))
            foreach (var binding in declarations)
            {
                if (!Work(1)) return;
                if (seen?.Contains(binding.Name) == true) continue;
                if (binding.DefaultKind == DtdDefaultKind.Required)
                    Report("Required Attribute", "A required attribute is missing.", elementLocation);
                else if (binding.DefaultKind is DtdDefaultKind.Default or DtdDefaultKind.Fixed)
                    // The caller must supply the reader's actual default flags and values;
                    // synthesizing a default here would hide a missing observation.
                    IsComplete = false;
            }
        // Expanded attribute text cannot itself prove general-entity origins. The actual
        // standalone scanner refuses raw references and actual expansion of PE-origin
        // general bindings; unused, known internal general bindings have no effect.
        // Unknown or other unsupported origins remain incomplete.
        if (_standaloneEntityProvenanceIncomplete) IsComplete = false;
    }

    internal void Finish()
    {
        if (_finished) return;
        _finished = true;
        // A skipped element/value could contain a matching ID. Never turn a retained
        // prefix into a spurious unresolved-IDREF validity diagnostic.
        if (!IsComplete) return;
        foreach (var reference in _references)
        {
            if (!Work(1)) return;
            if (!_ids.Contains(reference.Key))
                Report("IDREF", "An IDREF value has no matching ID in the document.", reference.Value);
        }
    }

    private bool HasMissingReference(IReadOnlyList<AttributeValuePart>? parts)
    {
        bool missing = false;
        if (parts is null) return false;
        foreach (var part in parts)
        {
            if (!Work(1)) return true;
            if (part.Reference is not { } reference) continue;
            missing = true;
            if (!_model.Entities.ContainsKey((reference.Name, false)))
                Report("Entity Declared", "An attribute default contains an undeclared entity reference.", reference.Location);
            // An undeclared reference is definitive invalidity, but neither kind of
            // unresolved reference supplies a complete default value.
            IsComplete = false;
        }
        return missing;
    }

    private void ValidateValue(DtdAttributeType type, IReadOnlyList<string> allowed, string value,
        SourceLocation location, bool effective,
        (string ElementName, string AttributeName, bool IsDefault)? entityUse = null)
    {
        if (!Work(1 + value.Length)) return;
        if (type == DtdAttributeType.CData) return;
        bool list = type is DtdAttributeType.IdRefs or DtdAttributeType.Entities or DtdAttributeType.NmTokens;
        bool nmtoken = type is DtdAttributeType.NmToken or DtdAttributeType.NmTokens or DtdAttributeType.Enumeration;
        ReadOnlySpan<char> rest = value.AsSpan();
        int tokens = 0;
        while (!rest.IsEmpty)
        {
            // Values are already XML-normalized by the reader/scanner; tokenized
            // types permit only single U+0020 separators, never Trim/Split repair.
            int end = rest.IndexOf(' ');
            ReadOnlySpan<char> token = end < 0 ? rest : rest[..end];
            if (!Name(token, nmtoken) || (!list && end >= 0))
            {
                Report("Attribute Value Type", "The attribute value does not meet its declared lexical type.", location);
                return;
            }
            tokens++;
            if (type is DtdAttributeType.Enumeration or DtdAttributeType.Notation)
            {
                bool found = false;
                foreach (string member in allowed)
                {
                    if (!Work(1 + member.Length)) return;
                    if (token.SequenceEqual(member.AsSpan())) { found = true; break; }
                }
                if (!found)
                    Report(type == DtdAttributeType.Notation ? "Notation Attributes" : "Enumeration",
                        "The attribute value is not one of its declared alternatives.", location);
            }
            if (effective)
            {
                if (type is DtdAttributeType.Id or DtdAttributeType.IdRef or DtdAttributeType.IdRefs)
                {
                    if (!Store(1 + token.Length + (type == DtdAttributeType.Id ? 0 : (location.BaseUri?.Length ?? 0)))) return;
                    string key = token.Length == value.Length ? value : token.ToString();
                    if (type == DtdAttributeType.Id)
                    {
                        if (!_ids.Add(key)) Report("ID", "An ID value is not unique in the document.", location);
                    }
                    else _references.TryAdd(key, location);
                }
                if (type is DtdAttributeType.Entity or DtdAttributeType.Entities)
                {
                    // Bound the temporary lookup key too; no retrieval or expansion.
                    if (token.Length > ValueLimit) { IsComplete = false; return; }
                    if (_unparsedEntities is null || !_unparsedEntities.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(token, out var entity))
                        Report("Entity Name", "An ENTITY value must name a declared unparsed entity.", location);
                    else if (entityUse is { } use && IsEntityUseComplete)
                    {
                        // Only actual effective attribute tokens reach this point, never unused
                        // declarations or unmaterialized replacement text. Names are already retained.
                        long units = 1L + use.ElementName.Length + use.AttributeName.Length + entity.Name.Length;
                        if (units > EntityUseLimit - _entityUseUnits) IsEntityUseComplete = false;
                        else
                        {
                            _entityUseUnits += (int)units;
                            _entityUses.Add(new(use.ElementName, use.AttributeName, entity.Name, use.IsDefault));
                        }
                    }
                }
            }
            if (end < 0) break;
            rest = rest[(end + 1)..];
            if (rest.IsEmpty)
            {
                Report("Attribute Value Type", "A token list cannot end with a separator.", location);
                return;
            }
        }
        if (tokens == 0)
            Report("Attribute Value Type", "The declared attribute type requires a nonempty token value.", location);
    }

    private bool Name(ReadOnlySpan<char> token, bool nmtoken)
    {
        if (token.IsEmpty) return false;
        for (int i = 0; i < token.Length; i++)
        {
            bool first = i == 0;
            int scalar = token[i];
            if (char.IsHighSurrogate(token[i]))
            {
                if (i + 1 == token.Length || !char.IsLowSurrogate(token[i + 1])) return false;
                scalar = char.ConvertToUtf32(token[i], token[++i]);
            }
            else if (char.IsLowSurrogate(token[i])) return false;
            if (!(first && !nmtoken ? XmlNameCharacters.IsStart(scalar, _fourthEdition)
                : XmlNameCharacters.IsCharacter(scalar, _fourthEdition))) return false;
        }
        return true;
    }

    private bool Work(int units)
    {
        if (units > WorkLimit - _work) { IsComplete = false; return false; }
        _work += units;
        return true;
    }

    private bool Store(int units)
    {
        if (units > StorageLimit - _storage) { IsComplete = false; return false; }
        _storage += units;
        return true;
    }

    private void Report(string rule, string message, SourceLocation location) =>
        FirstDiagnostic ??= (rule, message, location);

    private static SourceLocation Location(CoreXmlReader reader) =>
        new(reader.BaseURI, reader.HasLineInfo() ? reader.LineNumber : 0,
            reader.HasLineInfo() ? reader.LinePosition : 0, 0);
}
