using System.Collections.Generic;

namespace System.Text.Xml.Internal.Reader;

// Ordinary element/content validity only, over the scanner's complete observations.
// The caller supplies admitted, well-formed document events, including skipped subtrees,
// exactly once. Empty start tags close themselves; do not also send an end event.
// Call Finish only at clean document EOF. IsComplete is coverage, NOT validity or EOF;
// only after Finish may a complete, diagnostic-free result describe this limited scope.
// Attributes, entities, external eligibility and parser-site E15 reference provenance
// remain separate obligations. In particular, whitespace Text cannot identify a reference.
internal sealed class DtdContentValidator
{
    // ponytail: bounded position automata, not a general schema engine. No child lists
    // are retained. Raise these ceilings only with a separate resource/evidence review.
    // At most 4096 declarations/particles in total, 512 particles per children model,
    // 65536 edge entries (temporary follow sets plus compiled transitions),
    // 1024 open elements and 2000000 work units. Set storage is also work-bounded.
    // Work charges events, input UTF-16 units, particles, set visits and transitions.
    // Every ceiling stops observation and sets IsComplete=false, never a validity fact.
    private const int ModelLimit = 4096;
    private const int ParticleLimit = 512;
    private const int TransitionLimit = 65536;
    private const int DepthLimit = 1024;
    private const int WorkLimit = 2_000_000;
    // Application notification has a separate ceiling; it must not change validity.
    private const int WhitespaceLimit = 4096;
    private readonly List<XmlDtdWhitespace> _whitespace = new();
    private int _whitespaceUnits;
    internal bool IsWhitespaceComplete { get; private set; } = true;
    internal IReadOnlyList<XmlDtdWhitespace> ElementContentWhitespace => _whitespace.AsReadOnly();
    private readonly Dictionary<string, ContentModel> _models = new(StringComparer.Ordinal);
    private readonly List<Frame> _open = new();
    private readonly string _documentTypeName;
    private readonly bool _standalone;
    private int _work;
    private int _transitions;
    private bool _sawRoot;
    private bool _finished;

    internal (string Rule, string Message, SourceLocation Location)? FirstDiagnostic { get; private set; }
    internal bool IsComplete { get; private set; } = true;

    internal DtdContentValidator(DtdModel model, string documentTypeName, bool standalone)
    {
        _documentTypeName = documentTypeName;
        _standalone = standalone;
        var evidence = model.ValidationEvidence;
        if (evidence is null || !evidence.IsComplete || evidence.Elements.Count > ModelLimit)
        {
            IsComplete = false;
            return;
        }
        if (evidence.FirstDiagnostic is { } diagnostic)
        {
            var (rule, message) = diagnostic.Rule switch
            {
                DtdDeclarationRule.DuplicateElement => ("UniqueElementTypeDeclaration", "An element type is declared more than once."),
                DtdDeclarationRule.DuplicateNotation => ("UniqueNotationName", "A notation name is declared more than once."),
                DtdDeclarationRule.DuplicateMixedName => ("NoDuplicateTypes", "A mixed content model repeats an element type."),
                DtdDeclarationRule.DuplicateEnumerationToken => ("NoDuplicateTokens", "An attribute token list repeats a token."),
                DtdDeclarationRule.EntityDeclared => ("EntityDeclared", "An entity declaration contains an undeclared entity reference."),
                DtdDeclarationRule.ProperGroupPeNesting => ("ProperGroupPeNesting", "A content-model parenthesis group does not open and close in the same entity."),
                DtdDeclarationRule.ProperDeclarationPeNesting => ("ProperDeclarationPeNesting", "A DTD markup declaration does not open and close in the same entity."),
                _ => ("", "")
            };
            if (rule.Length == 0) { IsComplete = false; return; }
            Report(rule, message, diagnostic.Location);
        }

        int units = evidence.Elements.Count;
        foreach (var element in evidence.Elements)
        {
            if (!Charge(1 + element.Name.Length)) return;
            if (element.Particles.Count > ModelLimit - units) { IsComplete = false; return; }
            units += element.Particles.Count;
            // Losing declarations are retained by the scanner, but only the first binds.
            if (_models.ContainsKey(element.Name)) continue;
            if (!model.Elements.TryGetValue(element.Name, out var binding) ||
                binding.ContentKind != element.Kind || binding.Origin != element.Origin)
            {
                IsComplete = false;
                return;
            }
            var compiled = Compile(element);
            if (!IsComplete || compiled is null) return;
            _models.Add(element.Name, compiled);
        }
        if (_models.Count != model.Elements.Count) IsComplete = false;
    }

    internal void ObserveElement(string name, bool isEmpty, SourceLocation location)
    {
        if (!Event(name.Length)) return;
        if (_open.Count == 0)
        {
            // Structural failures are not recast as DTD validity diagnostics.
            if (_sawRoot) { IsComplete = false; return; }
            _sawRoot = true;
            if (!string.Equals(name, _documentTypeName, StringComparison.Ordinal))
                Report("RootElementType", "The root element name does not match the document type name.", location);
        }
        else ObserveChild(_open[^1], name, location);

        _models.TryGetValue(name, out var model);
        if (model is null)
            Report("ElementValid", "The element type has no declaration.", location);
        if (isEmpty)
        {
            CheckEnd(model, -1, location);
            return;
        }
        if (_open.Count == DepthLimit) { IsComplete = false; return; }
        _open.Add(new Frame(name, model));
    }

    internal void ObserveEndElement(string name, SourceLocation location)
    {
        if (!Event(name.Length)) return;
        if (_open.Count == 0 || !string.Equals(_open[^1].Name, name, StringComparison.Ordinal))
        {
            IsComplete = false;
            return;
        }
        var frame = _open[^1];
        CheckEnd(frame.Model, frame.Position, location);
        _open.RemoveAt(_open.Count - 1);
    }

    internal void ObserveContent(CoreXmlNodeType type, string value, SourceLocation location,
        CoreXmlSpace space, bool literalWhitespaceEvidence)
    {
        if (!Event(value.Length)) return;
        bool text = type is CoreXmlNodeType.Text or
            CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace;
        bool cdata = type == CoreXmlNodeType.CDATA;
        bool misc = type is CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction;
        if (!text && !cdata && !misc) { IsComplete = false; return; }
        if (_open.Count == 0) return; // Prolog/epilog syntax is the reader's obligation.
        var model = _open[^1].Model;
        if (model is null) return;
        if (model.Kind == DtdContentKind.Empty)
        {
            // EMPTY excludes even comments, PIs and empty CDATA sections.
            if (!text || value.Length != 0)
                Report("ElementValid", "An EMPTY element contains content.", location);
        }
        else if (model.Kind == DtdContentKind.Children && !misc)
        {
            bool whitespace = true;
            foreach (char c in value)
                if (c is not (' ' or '\t' or '\r' or '\n')) { whitespace = false; break; }
            if (cdata || !whitespace)
                Report("ElementValid", "A children content model contains character data or a CDATA section.", location);
            else if (_standalone && value.Length != 0 && model.ExternalMarkup)
                Report("StandaloneDocumentDeclaration", "Whitespace occurs in an element with an external markup children declaration.", location);
            // Literal/reference whitespace distinction is supplied by the reader's
            // parser-site evidence, never inferred from the decoded value alone.
            if (literalWhitespaceEvidence && whitespace && !cdata && value.Length != 0 && IsWhitespaceComplete)
            {
                string name = _open[^1].Name;
                long units = 1L + name.Length + value.Length + location.BaseUri.Length;
                if (units > WhitespaceLimit - _whitespaceUnits) IsWhitespaceComplete = false;
                else
                {
                    _whitespaceUnits += (int)units;
                    _whitespace.Add(new(name, value, space, location.BaseUri, location.Line, location.Column));
                }
            }
        }
    }

    internal void Finish()
    {
        if (_finished) return;
        _finished = true;
        if (!_sawRoot || _open.Count != 0) IsComplete = false;
    }

    private void ObserveChild(Frame parent, string name, SourceLocation location)
    {
        var model = parent.Model;
        if (model is null || parent.Position == -2) return;
        bool allowed = model.Kind switch
        {
            DtdContentKind.Any => true,
            DtdContentKind.Empty => false,
            DtdContentKind.Mixed => model.MixedNames.Contains(name),
            _ => Advance(parent, name)
        };
        if (!allowed)
        {
            Report("ElementValid", "A child element does not match its parent's content model.", location);
            parent.Position = -2; // Already invalid; do not cascade at the closing tag.
        }
    }

    private static bool Advance(Frame frame, string name)
    {
        var model = frame.Model!;
        var transitions = frame.Position < 0 ? model.Start : model.Next[frame.Position];
        if (!transitions.TryGetValue(name, out int position)) return false;
        frame.Position = position;
        return true;
    }

    private void CheckEnd(ContentModel? model, int position, SourceLocation location)
    {
        if (model?.Kind == DtdContentKind.Children && position != -2 &&
            !(position == -1 ? model.Nullable : model.Last.Contains(position)))
            Report("ElementValid", "The element ends before its children content model is satisfied.", location);
    }

    private bool Event(int units)
    {
        if (_finished) { IsComplete = false; return false; }
        return Charge(units) && Charge(1);
    }

    private bool Charge(int units)
    {
        if (!IsComplete) return false;
        if (units < 0 || units > WorkLimit - _work) { IsComplete = false; return false; }
        _work += units;
        return true;
    }

    private void Report(string rule, string message, SourceLocation location) =>
        FirstDiagnostic ??= (rule, message, location);

    private ContentModel? Compile(DtdElementContentEvidence element)
    {
        var model = new ContentModel(element.Kind, element.Origin.IsExternalMarkupDeclaration);
        var particles = element.Particles;
        if (element.Kind is DtdContentKind.Empty or DtdContentKind.Any)
        {
            if (particles.Count != 0) IsComplete = false;
            return model;
        }
        if (element.Kind == DtdContentKind.Mixed)
        {
            foreach (var particle in particles)
            {
                if (!Charge(1)) return null;
                if (particle.ParentIndex != -1 || particle.Kind != DtdParticleKind.Name ||
                    particle.Name is null || particle.Occurrence != DtdOccurrence.Once)
                { IsComplete = false; return null; }
                if (!model.MixedNames.Add(particle.Name))
                    Report("NoDuplicateTypes", "A mixed content model repeats an element type.", particle.Location);
            }
            return model;
        }
        if (element.Kind != DtdContentKind.Children || particles.Count == 0 || particles.Count > ParticleLimit)
        { IsComplete = false; return null; }

        int count = particles.Count;
        var children = new List<int>[count];
        var first = new HashSet<int>[count];
        var last = new HashSet<int>[count];
        var nullable = new bool[count];
        var follow = new HashSet<int>[count];
        for (int i = 0; i < count; i++)
        {
            if (!Charge(1)) return null;
            children[i] = new(); first[i] = new(); last[i] = new(); follow[i] = new();
            var particle = particles[i];
            if ((i == 0 ? particle.ParentIndex != -1 : particle.ParentIndex < 0 || particle.ParentIndex >= i) ||
                particle.Kind is not (DtdParticleKind.Name or DtdParticleKind.Sequence or DtdParticleKind.Choice) ||
                particle.Occurrence is not (DtdOccurrence.Once or DtdOccurrence.Optional or DtdOccurrence.ZeroOrMore or DtdOccurrence.OneOrMore))
            { IsComplete = false; return null; }
            if (i != 0) children[particle.ParentIndex].Add(i);
        }
        // Reverse preorder is bottom-up; no recursive tree walk or recursive matching.
        for (int i = count - 1; i >= 0; i--)
        {
            var particle = particles[i];
            if (particle.Kind == DtdParticleKind.Name)
            {
                if (particle.Name is null || children[i].Count != 0) { IsComplete = false; return null; }
                first[i].Add(i); last[i].Add(i);
            }
            else
            {
                if (particle.Name is not null || children[i].Count == 0) { IsComplete = false; return null; }
                bool choice = particle.Kind == DtdParticleKind.Choice;
                nullable[i] = !choice;
                bool prefixNullable = true;
                foreach (int child in children[i])
                {
                    if (!Charge(1)) return null;
                    if ((choice || prefixNullable) && !Union(first[i], first[child])) return null;
                    prefixNullable &= nullable[child];
                    nullable[i] = choice ? nullable[i] || nullable[child] : nullable[i] && nullable[child];
                }
                bool suffixNullable = true;
                var suffixFirst = new HashSet<int>();
                for (int j = children[i].Count - 1; j >= 0; j--)
                {
                    int child = children[i][j];
                    if (!Charge(1)) return null;
                    if ((choice || suffixNullable) && !Union(last[i], last[child])) return null;
                    suffixNullable &= nullable[child];
                    if (!choice)
                    {
                        if (!Connect(last[child], suffixFirst, follow)) return null;
                        if (!nullable[child]) suffixFirst.Clear();
                        if (!Union(suffixFirst, first[child])) return null;
                    }
                }
            }
            if (particle.Occurrence is DtdOccurrence.ZeroOrMore or DtdOccurrence.OneOrMore)
                if (!Connect(last[i], first[i], follow)) return null;
            if (particle.Occurrence is DtdOccurrence.Optional or DtdOccurrence.ZeroOrMore) nullable[i] = true;
        }
        model.Nullable = nullable[0];
        model.Last = last[0];
        model.Next = new Dictionary<string, int>[count];
        if (!Transitions(model.Start, first[0], particles)) return null;
        for (int i = 0; i < count; i++)
        {
            model.Next[i] = new(StringComparer.Ordinal);
            if (!Transitions(model.Next[i], follow[i], particles)) return null;
        }
        return model;
    }

    private bool Union(HashSet<int> destination, HashSet<int> source)
    {
        foreach (int position in source)
        {
            if (!Charge(1)) return false;
            destination.Add(position);
        }
        return true;
    }

    private bool Connect(HashSet<int> from, HashSet<int> to, HashSet<int>[] follow)
    {
        foreach (int position in from)
        {
            if (!Charge(1)) return false;
            foreach (int next in to)
            {
                if (!Charge(1)) return false;
                if (follow[position].Add(next) && ++_transitions > TransitionLimit)
                { IsComplete = false; return false; }
            }
        }
        return true;
    }

    private bool Transitions(Dictionary<string, int> destination, HashSet<int> positions,
        IReadOnlyList<DtdContentParticle> particles)
    {
        // Unique names in first/follow sets are the deterministic-content condition.
        // Sort positions for stable declaration-order diagnostics, not HashSet order.
        if (positions.Count <= 1)
        {
            foreach (int position in positions) return Add(position);
            return true;
        }
        var ordered = new List<int>(positions);
        ordered.Sort();
        foreach (int position in ordered) if (!Add(position)) return false;
        return true;

        bool Add(int position)
        {
            if (!Charge(1)) return false;
            if (!destination.TryAdd(particles[position].Name!, position))
                Report("DeterministicContentModel", "A children content model is not deterministic.", particles[position].Location);
            else if (++_transitions > TransitionLimit)
            { IsComplete = false; return false; }
            // With that decisive diagnostic already retained, the losing transition
            // is not used to infer validity; no subset-state expansion is attempted.
            return true;
        }
    }

    private sealed class ContentModel(DtdContentKind kind, bool externalMarkup)
    {
        internal readonly DtdContentKind Kind = kind;
        internal readonly bool ExternalMarkup = externalMarkup;
        internal readonly HashSet<string> MixedNames = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, int> Start = new(StringComparer.Ordinal);
        internal Dictionary<string, int>[] Next = Array.Empty<Dictionary<string, int>>();
        internal HashSet<int> Last = new();
        internal bool Nullable;
    }

    private sealed class Frame(string name, ContentModel? model)
    {
        internal readonly string Name = name;
        internal readonly ContentModel? Model = model;
        internal int Position = -1; // Start; -2 means an already invalid child sequence.
    }
}
