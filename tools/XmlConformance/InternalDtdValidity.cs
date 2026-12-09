using System.Net;
using System.Xml;
using System.Xml.Schema;

namespace XmlConformance;

// The caller must authenticate the selected original and establish clean syntax
// independently. This observes validity only; it does not attribute a specific VC.
internal static class InternalDtdValidity
{
    private const int DiagnosticLimit = 16;
    private const int TextLimit = 512;
    private const int ElementDepthLimit = 64;

    internal sealed record Diagnostic(string Severity, string Message, int Line, int Position);
    internal sealed record Observation(string Id, string Expected, string InputSha256,
        bool Matched, string Classification, bool Eof, bool SawDtd, int Errors, int Warnings,
        IReadOnlyList<Diagnostic> Diagnostics, bool ExternalDenied, string? Detail);

    internal static Observation Observe(string id, string expected, byte[] input, string sha256)
    {
        var diagnostics = new List<Diagnostic>();
        var resolver = new DenyingResolver();
        bool eof = false, sawDtd = false, policyFailure = false;
        int errors = 0, warnings = 0;
        string? failure = null, detail = null;
        try
        {
            if (expected is not ("valid" or "invalid"))
                throw new ArgumentException("Expected TYPE must be valid or invalid.", nameof(expected));
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse,
                ValidationType = ValidationType.DTD,
                XmlResolver = resolver,
                MaxCharactersInDocument = 16 * 1024 * 1024,
                MaxCharactersFromEntities = 1024 * 1024,
                ValidationFlags = XmlSchemaValidationFlags.ProcessIdentityConstraints
                    | XmlSchemaValidationFlags.ReportValidationWarnings
            };
            settings.ValidationEventHandler += (_, e) =>
            {
                if (e.Severity == XmlSeverityType.Error) errors++;
                else warnings++;
                // Resolver exceptions can be wrapped and delivered as validation events.
                policyFailure |= resolver.Denied || HasPolicyCause(e.Exception);
                if (diagnostics.Count == DiagnosticLimit)
                    throw new PolicyError("Validation diagnostic count limit exceeded.");
                diagnostics.Add(new(e.Severity.ToString(), Clip(e.Message),
                    e.Exception.LineNumber, e.Exception.LinePosition));
            };
            using var stream = new MemoryStream(input, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.DocumentType) sawDtd = true;
                // Depth is zero-based; only element nesting contributes to this limit.
                if (reader.NodeType == XmlNodeType.Element && reader.Depth >= ElementDepthLimit)
                    throw new PolicyError("XML element depth limit exceeded.");
            }
            eof = reader.EOF && reader.ReadState == ReadState.EndOfFile;
            if (!eof) throw new IOException("Reader did not reach clean EOF.");
        }
        catch (Exception e) when (e is XmlException or XmlSchemaException or IOException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            failure = resolver.Denied || HasPolicyCause(e) ? "policy-resource"
                : e is XmlException ? "syntax" : "harness";
            detail = Clip(e.Message);
        }

        string classification = resolver.Denied || policyFailure ? "policy-resource"
            : failure ?? (!sawDtd ? "missing-dtd"
                : warnings != 0 ? "warning"
                : (string.Equals(expected, "valid", StringComparison.Ordinal) ? errors == 0 : errors > 0) ? "dtd-validity" : "mismatch");
        bool matched = string.Equals(classification, "dtd-validity", StringComparison.Ordinal) && eof && sawDtd
            && warnings == 0 && failure is null && !policyFailure && !resolver.Denied;
        return new(id, expected, sha256, matched, classification, eof, sawDtd,
            errors, warnings, diagnostics.ToArray(), resolver.Denied, detail);
    }

    private sealed class PolicyError(string message) : IOException(message) { }

    // Never opens a URI or returns null to silently skip an external resource.
    private sealed class DenyingResolver : XmlResolver
    {
        internal bool Denied { get; private set; }
        public override ICredentials? Credentials { set { } }
        public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            Denied = true;
            throw new PolicyError("External XML entity or DTD retrieval denied.");
        }
    }

    private static bool HasPolicyCause(Exception error) => error is PolicyError
        || (error is XmlException xml && Selection.PolicyReason(xml) is not null)
        || (error.InnerException is { } inner && HasPolicyCause(inner));

    private static string Clip(string text) => text.Length <= TextLimit ? text : text[..TextLimit];
}
