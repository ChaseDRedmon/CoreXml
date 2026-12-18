using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Xml.Schema.Datatypes;
using System.Text.Xml.Schema.Model;

namespace System.Text.Xml.Schema.Engine;

internal readonly struct IdentityTuple : IEquatable<IdentityTuple>
{
    private readonly XsdTypedValue[] _values;

    internal IdentityTuple(XsdTypedValue[] values) => _values = values;

    public bool Equals(IdentityTuple other)
    {
        if (_values.Length != other._values.Length) return false;
        for (int i = 0; i < _values.Length; i++)
        {
            if (!_values[i].Equals(other._values[i]))
                return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is IdentityTuple other && Equals(other);

    public override int GetHashCode()
    {
        var hc = new HashCode();
        for (int i = 0; i < _values.Length; i++)
            hc.Add(_values[i]);
        return hc.ToHashCode();
    }

    public override string ToString()
    {
        var parts = new string[_values.Length];
        for (int i = 0; i < _values.Length; i++)
            parts[i] = _values[i].TextValue ?? _values[i].DecimalValue.Unscaled.ToString(CultureInfo.InvariantCulture);
        return string.Join(", ", parts);
    }
}

/// <summary>
/// Streaming tracker for XSD 1.0 identity constraints (<c>xs:key</c>, <c>xs:unique</c>, <c>xs:keyref</c>)
/// and document-wide <c>xs:ID</c>/<c>xs:IDREF</c>/<c>xs:IDREFS</c>, bounded by <see cref="XmlSchemaValidationOptions.MaxIdentityKeyCount"/>.
/// </summary>
internal sealed class IdentityConstraintTracker
{
    private sealed class ConstraintScope(int ownerDepth, CompiledIdentityConstraint constraint)
    {
        internal int OwnerDepth { get; } = ownerDepth;
        internal CompiledIdentityConstraint Constraint { get; } = constraint;
        internal HashSet<IdentityTuple> KeySet { get; } = [];
        internal List<(IdentityTuple Tuple, string Path, long ByteOffset)>? KeyRefs { get; set; }
        internal List<ActiveSelection> ActiveSelections { get; } = [];
    }

    private sealed class ActiveSelection(int selectedDepth, int fieldCount, string path, long byteOffset)
    {
        internal int SelectedDepth { get; } = selectedDepth;
        internal XsdTypedValue?[] Fields { get; } = new XsdTypedValue?[fieldCount];
        internal bool[] FieldSeen { get; } = new bool[fieldCount];
        internal bool DuplicateFieldError;
        internal string Path { get; } = path;
        internal long ByteOffset { get; } = byteOffset;
    }

    private readonly int _maxKeys;
    private readonly List<ConstraintScope> _scopes = [];
    private readonly List<XsdQName> _elementStack = [];
    private readonly HashSet<string> _declaredIds = new(StringComparer.Ordinal);
    private readonly List<(string IdRef, string Path, long ByteOffset)> _pendingIdRefs = [];
    private int _totalTrackedKeys;
    private bool _limitExceeded;

    internal IdentityConstraintTracker(int maxKeys) => _maxKeys = maxKeys;

    internal bool HasActiveScopes => _scopes.Count > 0;

    internal void RegisterId(string id, Action<XmlSchemaErrorCode, string, string> emitError)
    {
        if (!_declaredIds.Add(id))
            emitError(XmlSchemaErrorCode.DuplicateId, $"Duplicate xs:ID value '{id}'.", "cvc-id.2");
        else
            ChargeKey(emitError);
    }

    internal void RegisterIdRef(string idRef, string path, long byteOffset, Action<XmlSchemaErrorCode, string, string> emitError)
    {
        if (ChargeKey(emitError))
            _pendingIdRefs.Add((idRef, path, byteOffset));
    }

    internal void OnElementStart(
        XsdQName elementName,
        CompiledElementDecl? decl,
        Func<string> getPath,
        long byteOffset)
    {
        int currentDepth = _elementStack.Count;
        _elementStack.Add(elementName);

        // 1. Push any identity constraints declared on this element first so selector="." also matches
        if (decl is { IdentityConstraints.Count: > 0 })
        {
            for (int i = 0; i < decl.IdentityConstraints.Count; i++)
            {
                var scope = new ConstraintScope(currentDepth, decl.IdentityConstraints[i]);
                if (scope.Constraint.Kind == XsdIdentityConstraintKind.KeyRef)
                    scope.KeyRefs = [];
                _scopes.Add(scope);
            }
        }

        if (_scopes.Count == 0)
            return;

        // 2. Check all active scopes for selector matches (computing path lazily only on match)
        ReadOnlySpan<XsdQName> stackSpan = CollectionsMarshal.AsSpan(_elementStack);
        string? lazyPath = null;
        for (int s = 0; s < _scopes.Count; s++)
        {
            ConstraintScope scope = _scopes[s];
            int relStart = scope.OwnerDepth + 1;
            int relLen = stackSpan.Length - relStart;
            if (relLen >= 0 && scope.Constraint.MatchesSelector(stackSpan.Slice(relStart, relLen)))
            {
                lazyPath ??= getPath();
                scope.ActiveSelections.Add(new ActiveSelection(currentDepth, scope.Constraint.FieldBranches.Length, lazyPath, byteOffset));
            }
        }
    }

    internal void OnAttributeValidated(XsdQName attrName, XsdTypedValue typedValue)
    {
        if (_scopes.Count == 0)
            return;

        ReadOnlySpan<XsdQName> stackSpan = CollectionsMarshal.AsSpan(_elementStack);
        for (int s = 0; s < _scopes.Count; s++)
        {
            ConstraintScope scope = _scopes[s];
            for (int a = 0; a < scope.ActiveSelections.Count; a++)
            {
                ActiveSelection sel = scope.ActiveSelections[a];
                int relStart = sel.SelectedDepth + 1;
                int relLen = stackSpan.Length - relStart;
                if (relLen < 0) continue;
                ReadOnlySpan<XsdQName> relPath = stackSpan.Slice(relStart, relLen);

                int fieldIdx = scope.Constraint.MatchFieldAttribute(relPath, attrName);
                if (fieldIdx >= 0)
                {
                    if (sel.FieldSeen[fieldIdx])
                        sel.DuplicateFieldError = true;
                    else
                    {
                        sel.FieldSeen[fieldIdx] = true;
                        sel.Fields[fieldIdx] = typedValue;
                    }
                }
            }
        }
    }

    internal void OnElementValueValidated(XsdTypedValue? typedValue, bool isNilled)
    {
        if (_scopes.Count == 0 || isNilled || typedValue is null)
            return;

        ReadOnlySpan<XsdQName> stackSpan = CollectionsMarshal.AsSpan(_elementStack);
        for (int s = 0; s < _scopes.Count; s++)
        {
            ConstraintScope scope = _scopes[s];
            for (int a = 0; a < scope.ActiveSelections.Count; a++)
            {
                ActiveSelection sel = scope.ActiveSelections[a];
                int relStart = sel.SelectedDepth + 1;
                int relLen = stackSpan.Length - relStart;
                if (relLen < 0) continue;
                ReadOnlySpan<XsdQName> relPath = stackSpan.Slice(relStart, relLen);

                int fieldIdx = scope.Constraint.MatchFieldElement(relPath);
                if (fieldIdx >= 0)
                {
                    if (sel.FieldSeen[fieldIdx])
                        sel.DuplicateFieldError = true;
                    else
                    {
                        sel.FieldSeen[fieldIdx] = true;
                        sel.Fields[fieldIdx] = typedValue;
                    }
                }
            }
        }
    }

    internal void OnElementEndNoScopes() => _elementStack.RemoveAt(_elementStack.Count - 1);

    internal void OnElementEnd(Action<XmlSchemaErrorCode, string, string, string, long> emitAt)
    {
        int closingDepth = _elementStack.Count - 1;

        // 1. Finalize any active selections whose selected node is closing
        for (int s = 0; s < _scopes.Count; s++)
        {
            ConstraintScope scope = _scopes[s];
            for (int a = scope.ActiveSelections.Count - 1; a >= 0; a--)
            {
                ActiveSelection sel = scope.ActiveSelections[a];
                if (sel.SelectedDepth != closingDepth)
                    continue;
                scope.ActiveSelections.RemoveAt(a);
                FinalizeSelection(scope, sel, emitAt);
            }
        }

        // 2. Pop and verify any constraint scopes owned by this closing element
        int scopeEnd = _scopes.Count;
        int scopeStart = scopeEnd;
        while (scopeStart > 0 && _scopes[scopeStart - 1].OwnerDepth == closingDepth)
            scopeStart--;

        if (scopeStart < scopeEnd)
        {
            // Verify keyrefs against keys/uniques in this scope or enclosing scopes
            for (int i = scopeStart; i < scopeEnd; i++)
            {
                ConstraintScope scope = _scopes[i];
                if (scope.Constraint.Kind == XsdIdentityConstraintKind.KeyRef && scope.KeyRefs is { Count: > 0 })
                {
                    ConstraintScope? target = FindReferencedScope(scope.Constraint.ReferName!.Value);
                    if (target is null)
                    {
                        emitAt(
                            XmlSchemaErrorCode.KeyRefConstraintViolation,
                            $"xs:keyref '{scope.Constraint.Name}' references unknown key/unique '{scope.Constraint.ReferName}'.",
                            "cvc-identity-constraint.4.3",
                            scope.KeyRefs[0].Path,
                            scope.KeyRefs[0].ByteOffset);
                    }
                    else
                    {
                        for (int k = 0; k < scope.KeyRefs.Count; k++)
                        {
                            (IdentityTuple tuple, string path, long off) = scope.KeyRefs[k];
                            if (!target.KeySet.Contains(tuple))
                            {
                                emitAt(
                                    XmlSchemaErrorCode.KeyRefConstraintViolation,
                                    $"xs:keyref '{scope.Constraint.Name}' value ({tuple}) not found in referenced '{target.Constraint.Name}'.",
                                    "cvc-identity-constraint.4.3",
                                    path,
                                    off);
                            }
                        }
                    }
                }
            }

            _scopes.RemoveRange(scopeStart, scopeEnd - scopeStart);
        }

        _elementStack.RemoveAt(closingDepth);
    }

    internal void VerifyEndOfDocument(Action<XmlSchemaErrorCode, string, string, string, long> emitAt)
    {
        for (int i = 0; i < _pendingIdRefs.Count; i++)
        {
            (string idRef, string path, long off) = _pendingIdRefs[i];
            if (!_declaredIds.Contains(idRef))
            {
                emitAt(
                    XmlSchemaErrorCode.UnresolvedIdRef,
                    $"Unresolved xs:IDREF '{idRef}'.",
                    "cvc-id.1",
                    path,
                    off);
            }
        }
    }

    private void FinalizeSelection(
        ConstraintScope scope,
        ActiveSelection sel,
        Action<XmlSchemaErrorCode, string, string, string, long> emitAt)
    {
        if (sel.DuplicateFieldError)
        {
            XmlSchemaErrorCode code = scope.Constraint.Kind switch
            {
                XsdIdentityConstraintKind.Key => XmlSchemaErrorCode.KeyConstraintViolation,
                XsdIdentityConstraintKind.Unique => XmlSchemaErrorCode.UniqueConstraintViolation,
                _ => XmlSchemaErrorCode.KeyRefConstraintViolation,
            };
            emitAt(code, $"Identity constraint '{scope.Constraint.Name}' field matched multiple nodes.", "cvc-identity-constraint.3", sel.Path, sel.ByteOffset);
            return;
        }

        int fieldCount = sel.Fields.Length;
        bool allPresent = true;
        for (int i = 0; i < fieldCount; i++)
        {
            if (!sel.FieldSeen[i] || sel.Fields[i] is null)
            {
                allPresent = false;
                break;
            }
        }

        if (!allPresent)
        {
            if (scope.Constraint.Kind == XsdIdentityConstraintKind.Key)
            {
                emitAt(
                    XmlSchemaErrorCode.KeyConstraintViolation,
                    $"xs:key '{scope.Constraint.Name}' selected element is missing one or more required key fields.",
                    "cvc-identity-constraint.4.2.1",
                    sel.Path,
                    sel.ByteOffset);
            }
            return;
        }

        var values = new XsdTypedValue[fieldCount];
        for (int i = 0; i < fieldCount; i++)
            values[i] = sel.Fields[i]!.Value;

        var tuple = new IdentityTuple(values);
        if (!ChargeKey((code, msg, rule) => emitAt(code, msg, rule, sel.Path, sel.ByteOffset)))
            return;

        if (scope.Constraint.Kind == XsdIdentityConstraintKind.KeyRef)
        {
            scope.KeyRefs!.Add((tuple, sel.Path, sel.ByteOffset));
        }
        else if (!scope.KeySet.Add(tuple))
        {
            XmlSchemaErrorCode code = scope.Constraint.Kind == XsdIdentityConstraintKind.Key
                ? XmlSchemaErrorCode.KeyConstraintViolation
                : XmlSchemaErrorCode.UniqueConstraintViolation;
            string rule = scope.Constraint.Kind == XsdIdentityConstraintKind.Key
                ? "cvc-identity-constraint.4.2.2"
                : "cvc-identity-constraint.4.1";
            emitAt(code, $"Duplicate identity tuple ({tuple}) for '{scope.Constraint.Name}'.", rule, sel.Path, sel.ByteOffset);
        }
    }

    private ConstraintScope? FindReferencedScope(XsdQName referName)
    {
        for (int i = _scopes.Count - 1; i >= 0; i--)
        {
            ConstraintScope candidate = _scopes[i];
            if (candidate.Constraint.Kind is XsdIdentityConstraintKind.Key or XsdIdentityConstraintKind.Unique &&
                candidate.Constraint.Name == referName)
            {
                return candidate;
            }
        }
        return null;
    }

    private bool ChargeKey(Action<XmlSchemaErrorCode, string, string> emitError)
    {
        if (++_totalTrackedKeys <= _maxKeys)
            return true;
        if (!_limitExceeded)
        {
            _limitExceeded = true;
            emitError(
                XmlSchemaErrorCode.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Tracked identity keys exceeded MaxIdentityKeyCount ({_maxKeys})."),
                "stx-limit-identity-keys");
        }
        return false;
    }
}
