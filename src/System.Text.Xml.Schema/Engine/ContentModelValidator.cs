using System.Globalization;
using System.Text.Xml.Schema.Model;

namespace System.Text.Xml.Schema.Engine;

internal enum ParticleMatchStatus : byte
{
    MatchedElement = 0,
    MatchedWildcard = 1,
    UnexpectedElement = 2,
    TooManyOccurrences = 3,
}

/// <summary>
/// O(1)-state counting content-model validator for XSD 1.0 particles (<c>sequence</c>, <c>choice</c>,
/// <c>all</c>, <c>element</c> with <c>substitutionGroup</c>, and <c>any</c> wildcards).
/// Uses 4-byte occurrence counters instead of state expansion, making <c>maxOccurs="99999999"</c> O(1) memory.
/// </summary>
internal sealed class ContentModelValidator
{
    private readonly List<ParticleCursor> _stack = new(4);

    internal ContentModelValidator(CompiledParticle root)
    {
        _stack.Add(new ParticleCursor(root));
    }

    internal void Reset(CompiledParticle root)
    {
        _stack.Clear();
        _stack.Add(new ParticleCursor(root));
    }

    internal ParticleMatchStatus TryConsumeElement(
        XsdQName elementName,
        out CompiledElementDecl? matchedElement,
        out CompiledWildcard? matchedWildcard,
        out string? failureDetail)
    {
        matchedElement = null;
        matchedWildcard = null;
        failureDetail = null;

        while (_stack.Count > 0)
        {
            int topIdx = _stack.Count - 1;
            ParticleCursor top = _stack[topIdx];
            switch (top.Particle.Kind)
            {
                case XsdParticleKind.Empty:
                    _stack.RemoveAt(topIdx);
                    break;

                case XsdParticleKind.Element:
                {
                    CompiledElementDecl decl = top.Particle.Element!;
                    if (TryMatchElementOrSubstitution(decl, elementName, out CompiledElementDecl? resolved))
                    {
                        if (top.Occurrences >= top.Particle.MaxOccurs)
                        {
                            // If parent can advance or repeat, pop and let parent try!
                            if (CanParentHandleOrAdvance(elementName))
                            {
                                _stack.RemoveAt(topIdx);
                                continue;
                            }
                            failureDetail = string.Create(CultureInfo.InvariantCulture, $"Element '{elementName}' exceeded maxOccurs={top.Particle.MaxOccurs}.");
                            return ParticleMatchStatus.TooManyOccurrences;
                        }
                        top.Occurrences++;
                        _stack[topIdx] = top;
                        matchedElement = resolved;
                        return ParticleMatchStatus.MatchedElement;
                    }

                    if (top.Occurrences < top.Particle.MinOccurs)
                    {
                        failureDetail = string.Create(CultureInfo.InvariantCulture, $"Expected element '{decl.Name}' (minOccurs={top.Particle.MinOccurs}, seen={top.Occurrences}), found '{elementName}'.");
                        return ParticleMatchStatus.UnexpectedElement;
                    }

                    _stack.RemoveAt(topIdx);
                    break;
                }

                case XsdParticleKind.Wildcard:
                {
                    CompiledWildcard wc = top.Particle.Wildcard!;
                    if (wc.MatchesNamespace(elementName.NamespaceUri))
                    {
                        if (top.Occurrences >= top.Particle.MaxOccurs)
                        {
                            if (CanParentHandleOrAdvance(elementName))
                            {
                                _stack.RemoveAt(topIdx);
                                continue;
                            }
                            failureDetail = string.Create(CultureInfo.InvariantCulture, $"Wildcard element '{elementName}' exceeded maxOccurs={top.Particle.MaxOccurs}.");
                            return ParticleMatchStatus.TooManyOccurrences;
                        }
                        top.Occurrences++;
                        _stack[topIdx] = top;
                        matchedWildcard = wc;
                        return ParticleMatchStatus.MatchedWildcard;
                    }

                    if (top.Occurrences < top.Particle.MinOccurs)
                    {
                        failureDetail = $"Element '{elementName}' does not satisfy required xs:any wildcard.";
                        return ParticleMatchStatus.UnexpectedElement;
                    }

                    _stack.RemoveAt(topIdx);
                    break;
                }

                case XsdParticleKind.Sequence:
                {
                    CompiledParticle[] children = top.Particle.Children;
                    if (children.Length == 0)
                    {
                        _stack.RemoveAt(topIdx);
                        break;
                    }

                    // If we haven't started an iteration yet and this sequence is nullable and can't start with elementName, pop it!
                    if (top.Occurrences == 0 && !top.InIteration && !top.Particle.CanMatchStart(elementName))
                    {
                        if (top.Particle.IsNullable)
                        {
                            _stack.RemoveAt(topIdx);
                            break;
                        }
                        failureDetail = $"Unexpected element '{elementName}' at start of sequence.";
                        return ParticleMatchStatus.UnexpectedElement;
                    }

                    if (!top.InIteration)
                    {
                        if (top.Occurrences >= top.Particle.MaxOccurs)
                        {
                            _stack.RemoveAt(topIdx);
                            break;
                        }
                        if ((top.Occurrences >= top.Particle.MinOccurs || top.Particle.IsNullable) && !top.Particle.CanMatchStart(elementName))
                        {
                            _stack.RemoveAt(topIdx);
                            break;
                        }
                        top.InIteration = true;
                        top.ChildIndex = 0;
                    }

                    if (top.ChildIndex < children.Length)
                    {
                        CompiledParticle child = children[top.ChildIndex++];
                        _stack[topIdx] = top;
                        _stack.Add(new ParticleCursor(child));
                        break;
                    }

                    // Completed one full iteration of the sequence
                    top.Occurrences++;
                    top.InIteration = false;
                    top.ChildIndex = 0;
                    if (top.Occurrences < top.Particle.MaxOccurs && top.Particle.CanMatchStart(elementName))
                    {
                        top.InIteration = true;
                        CompiledParticle firstChild = children[top.ChildIndex++];
                        _stack[topIdx] = top;
                        _stack.Add(new ParticleCursor(firstChild));
                        break;
                    }

                    _stack.RemoveAt(topIdx);
                    break;
                }

                case XsdParticleKind.Choice:
                {
                    CompiledParticle[] children = top.Particle.Children;
                    if (top.Occurrences >= top.Particle.MaxOccurs)
                    {
                        _stack.RemoveAt(topIdx);
                        break;
                    }

                    CompiledParticle? selected = null;
                    for (int i = 0; i < children.Length; i++)
                    {
                        if (children[i].CanMatchStart(elementName))
                        {
                            selected = children[i];
                            break;
                        }
                    }

                    if (selected is not null)
                    {
                        top.Occurrences++;
                        _stack[topIdx] = top;
                        _stack.Add(new ParticleCursor(selected));
                        break;
                    }

                    if (top.Occurrences < top.Particle.MinOccurs && !top.Particle.IsNullable)
                    {
                        failureDetail = $"Element '{elementName}' did not match any branch of xs:choice.";
                        return ParticleMatchStatus.UnexpectedElement;
                    }

                    _stack.RemoveAt(topIdx);
                    break;
                }

                case XsdParticleKind.All:
                {
                    CompiledParticle[] children = top.Particle.Children;
                    top.AllCounts ??= new uint[children.Length];
                    int foundIdx = -1;
                    for (int i = 0; i < children.Length; i++)
                    {
                        if (children[i].CanMatchStart(elementName))
                        {
                            foundIdx = i;
                            break;
                        }
                    }

                    if (foundIdx >= 0)
                    {
                        CompiledParticle member = children[foundIdx];
                        if (top.AllCounts[foundIdx] >= member.MaxOccurs)
                        {
                            _stack[topIdx] = top;
                            failureDetail = string.Create(CultureInfo.InvariantCulture, $"Element '{elementName}' appeared more than maxOccurs={member.MaxOccurs} in xs:all.");
                            return ParticleMatchStatus.TooManyOccurrences;
                        }
                        top.AllCounts[foundIdx]++;
                        top.Occurrences = 1;
                        _stack[topIdx] = top;
                        if (member.Kind == XsdParticleKind.Element &&
                            TryMatchElementOrSubstitution(member.Element!, elementName, out CompiledElementDecl? resolvedAll))
                        {
                            matchedElement = resolvedAll;
                            return ParticleMatchStatus.MatchedElement;
                        }
                        _stack.Add(new ParticleCursor(member));
                        break;
                    }

                    if (!IsAllSatisfied(top))
                    {
                        _stack[topIdx] = top;
                        failureDetail = $"Unexpected element '{elementName}' in xs:all group.";
                        return ParticleMatchStatus.UnexpectedElement;
                    }

                    _stack.RemoveAt(topIdx);
                    break;
                }
            }
        }

        failureDetail = $"Unexpected child element '{elementName}'.";
        return ParticleMatchStatus.UnexpectedElement;
    }

    internal bool TryFinish(out string? failureDetail)
    {
        failureDetail = null;
        while (_stack.Count > 0)
        {
            ParticleCursor top = _stack[^1];
            switch (top.Particle.Kind)
            {
                case XsdParticleKind.Empty:
                    _stack.RemoveAt(_stack.Count - 1);
                    break;

                case XsdParticleKind.Element:
                    if (top.Occurrences < top.Particle.MinOccurs)
                    {
                        failureDetail = string.Create(CultureInfo.InvariantCulture, $"Missing required child element '{top.Particle.Element!.Name}' (minOccurs={top.Particle.MinOccurs}, seen={top.Occurrences}).");
                        return false;
                    }
                    _stack.RemoveAt(_stack.Count - 1);
                    break;

                case XsdParticleKind.Wildcard:
                    if (top.Occurrences < top.Particle.MinOccurs)
                    {
                        failureDetail = string.Create(CultureInfo.InvariantCulture, $"Missing required xs:any child element (minOccurs={top.Particle.MinOccurs}, seen={top.Occurrences}).");
                        return false;
                    }
                    _stack.RemoveAt(_stack.Count - 1);
                    break;

                case XsdParticleKind.Sequence:
                {
                    CompiledParticle[] children = top.Particle.Children;
                    if (top.InIteration)
                    {
                        for (int i = top.ChildIndex; i < children.Length; i++)
                        {
                            if (!children[i].IsNullable)
                            {
                                failureDetail = DescribeMissingParticle(children[i]);
                                return false;
                            }
                        }
                        top.Occurrences++;
                        top.InIteration = false;
                    }
                    if (top.Occurrences < top.Particle.MinOccurs && !top.Particle.IsNullable)
                    {
                        failureDetail = string.Create(CultureInfo.InvariantCulture, $"Incomplete xs:sequence (minOccurs={top.Particle.MinOccurs}, completed={top.Occurrences}).");
                        return false;
                    }
                    _stack.RemoveAt(_stack.Count - 1);
                    break;
                }

                case XsdParticleKind.Choice:
                    if (top.Occurrences < top.Particle.MinOccurs && !top.Particle.IsNullable)
                    {
                        failureDetail = string.Create(CultureInfo.InvariantCulture, $"Missing required branch in xs:choice (minOccurs={top.Particle.MinOccurs}, seen={top.Occurrences}).");
                        return false;
                    }
                    _stack.RemoveAt(_stack.Count - 1);
                    break;

                case XsdParticleKind.All:
                    if (!IsAllSatisfied(top))
                    {
                        failureDetail = DescribeMissingAllMember(top);
                        return false;
                    }
                    _stack.RemoveAt(_stack.Count - 1);
                    break;
            }
        }
        return true;
    }

    private bool CanParentHandleOrAdvance(XsdQName elementName)
    {
        for (int i = _stack.Count - 2; i >= 0; i--)
        {
            ParticleCursor ancestor = _stack[i];
            if (ancestor.Particle.Kind == XsdParticleKind.Sequence)
            {
                CompiledParticle[] children = ancestor.Particle.Children;
                for (int c = ancestor.ChildIndex; c < children.Length; c++)
                {
                    if (children[c].CanMatchStart(elementName))
                        return true;
                    if (!children[c].IsNullable)
                        break;
                }
                if (ancestor.Occurrences + 1 < ancestor.Particle.MaxOccurs && ancestor.Particle.CanMatchStart(elementName))
                    return true;
            }
            else if (ancestor.Particle.Kind == XsdParticleKind.Choice &&
                     ancestor.Occurrences < ancestor.Particle.MaxOccurs &&
                     ancestor.Particle.CanMatchStart(elementName))
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryMatchElementOrSubstitution(CompiledElementDecl decl, XsdQName name, out CompiledElementDecl? resolved)
    {
        if (decl.Name == name)
        {
            resolved = decl;
            return true;
        }
        if (decl.SubstitutionMembers is { Count: > 0 } subs)
        {
            for (int i = 0; i < subs.Count; i++)
            {
                if (subs[i].Name == name)
                {
                    resolved = subs[i];
                    return true;
                }
            }
        }
        resolved = null;
        return false;
    }

    private static bool IsAllSatisfied(ParticleCursor cursor)
    {
        if (cursor.Occurrences == 0 && cursor.Particle.MinOccurs == 0)
            return true;
        CompiledParticle[] children = cursor.Particle.Children;
        for (int i = 0; i < children.Length; i++)
        {
            uint seen = cursor.AllCounts is not null ? cursor.AllCounts[i] : 0;
            if (seen < children[i].MinOccurs)
                return false;
        }
        return true;
    }

    private static string DescribeMissingAllMember(ParticleCursor cursor)
    {
        CompiledParticle[] children = cursor.Particle.Children;
        for (int i = 0; i < children.Length; i++)
        {
            uint seen = cursor.AllCounts is not null ? cursor.AllCounts[i] : 0;
            if (seen < children[i].MinOccurs)
                return DescribeMissingParticle(children[i]);
        }
        return "Missing required child element in xs:all.";
    }

    private static string DescribeMissingParticle(CompiledParticle p) => p.Kind switch
    {
        XsdParticleKind.Element => $"Missing required child element '{p.Element!.Name}'.",
        _ => string.Create(CultureInfo.InvariantCulture, $"Missing required child content for xs:{p.Kind.ToString().ToLowerInvariant()}."),
    };

    private struct ParticleCursor(CompiledParticle particle)
    {
        internal CompiledParticle Particle { get; } = particle;
        internal uint Occurrences;
        internal int ChildIndex;
        internal bool InIteration;
        internal uint[]? AllCounts;
    }
}
