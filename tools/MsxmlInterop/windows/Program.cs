using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;

internal static class Program
{
    const string Ns = "urn:stx:msxml:order";
    static string stage = "arguments";
    static bool inconclusive;
    [STAThread]
    static int Main(string[] args)
    {
        int code;
        try { code = Run(args); }
        catch (Exception e) { Emit(new { status = "failed-closed", error = Error(e) }); code = 1; }
        if (code == 0 && inconclusive) code = 4;
        stage = "terminal";
        Emit(new { status = "terminal-aggregate", qualification = code == 0 ? "qualified-implemented-controls" : code == 4 ? "inconclusive" : code == 3 ? "unavailable" : "not-qualified", exitCode = code });
        return code;
    }
    static readonly List<object> owned = [];
    static readonly Dictionary<string, string> Pins = new()
    {
        ["order.xsd"] = "f53adf37c2fa6023cb37ff7a520fda7d204cccfaf64f2342c89fb79339c4cdd8",
        ["valid.xml"] = "b13daf90892c6b17a6aa248ec1afe66c30fcbd49b69b7710b5ef14c15d944b20",
        ["invalid-order.xml"] = "e4ece243c6f3178d661577db526f8876a5bcbbb15feb5dc2bf83968fec237450",
        ["invalid-value.xml"] = "a9624afb5d0d35f15487cacc41461a068efff64f15aababdac01a2ef6b642716",
        ["bad-schema.xsd"] = "739d6eb22cb5644569e8d273c636bb774933c68b5126a96df6295cf018f3bd5b"
    };
    static void Emit(object value) => Console.WriteLine(JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, stage, value }));
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    static object Error(Exception e) => new { type = e.GetType().Name, hresult = $"0x{e.HResult:X8}", message = e.Message[..Math.Min(2048, e.Message.Length)] };

    [STAThread]
    static int Run(string[] args)
    {
        Emit(new { status = "started", runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString() });
        if (args.Length != 2 || args[0] is not ("6.0" or "3.0") || args[1] != "--authorized-external-containment")
        {
            Emit(new { status = "prerequisite", requirement = "Exact version 6.0 or 3.0 and --authorized-external-containment; authorized external 5s/case, 30s/process, 256MiB job memory containment required. Flag is operator attestation, not enforcement." });
            return 2;
        }
        if (!OperatingSystem.IsWindows()) { Emit(new { status = "unavailable", reason = "Windows COM required" }); return 3; }
        try
        {
            stage = "fixtures";
            var fixtures = ReadFixtures();
            string version = args[0];
            stage = "activation";
            dynamic defaults = Create("Msxml2.DOMDocument." + version);
            NativeIdentity(version);
            stage = "defaults";
            Emit(new { asyncDefault = (bool)defaults.async, resolveExternals = (bool)defaults.resolveExternals, validateOnParse = (bool)defaults.validateOnParse, preserveWhiteSpace = (bool)defaults.preserveWhiteSpace });
            foreach (string property in new[] { "ProhibitDTD", "UseInlineSchema", "MaxElementDepth", "MaxXMLSize" })
            {
                try { Emit(new { property, value = (object)defaults.getProperty(property), status = "observed-default" }); }
                catch (COMException e) { Emit(new { property, status = "unsupported", error = Error(e) }); }
            }
            foreach (string name in new[] { "valid.xml", "invalid-order.xml", "invalid-value.xml" })
                Instance(version, name, fixtures[name], null);
            if (version == "3.0")
            {
                Emit(new { status = "unsupported", rows = "XSD cache, schema validation, failed-schema atomicity, inline", reason = "3.0 grammar-only comparator" });
                return 0;
            }
            stage = "good-cache";
            stage = "cache-activation";
            dynamic cache = Create("Msxml2.XMLSchemaCache.6.0");
            stage = "good-cache";
            Emit(new { cacheValidateOnLoadDefault = (bool)cache.validateOnLoad });
            cache.validateOnLoad = true;
            Require((bool)cache.validateOnLoad, "cache.validateOnLoad");
            Emit(new { cacheValidateOnLoad = (bool)cache.validateOnLoad });
            dynamic schema = Document(version, false);
            Require(Load(schema, fixtures["order.xsd"]), "good schema grammar");
            cache.add(Ns, schema);
            cache.validate();
            Require((int)cache.length == 1, "one good cache entry");
            string before = Snapshot(cache);
            Emit(new { status = "schema-compiled", cache = before });
            foreach (string name in new[] { "valid.xml", "invalid-order.xml", "invalid-value.xml" })
                Instance(version, name, fixtures[name], cache);
            stage = "bad-schema-prepare";
            dynamic bad = Document(version, false);
            Require(Load(bad, fixtures["bad-schema.xsd"]), "bad schema grammar");
            bool rejected = false;
            try
            {
                stage = "bad-cache-add";
                cache.add("urn:stx:msxml:bad", bad);
                stage = "bad-cache-validate";
                cache.validate();
                Emit(new { status = "unexpected-schema-acceptance" });
            }
            catch (COMException e) { rejected = true; inconclusive = true; Emit(new { status = "observed-com-error", qualification = "inconclusive", reason = "No verified unresolved-type HRESULT oracle pinned", error = Error(e) }); }
            stage = "cache-after-failure";
            string after = Snapshot(cache);
            Emit(new { before, after, unchanged = before == after });
            if (!rejected || before != after) return 1;
            Instance(version, "valid.xml-after-cache-failure", fixtures["valid.xml"], cache);
            Emit(new { status = "unsupported", row = "inline", reason = "not implemented; separate authorization required" });
            return 0;
        }
        catch (Exception e)
        {
            Emit(new { status = stage is "activation" or "cache-activation" ? "unavailable" : "failed-closed", classification = stage.EndsWith(":required-policy", StringComparison.Ordinal) && e is COMException ? "unsupported-required-policy" : "error", error = Error(e) });
            return stage is "activation" or "cache-activation" ? 3 : 1;
        }
        finally
        {
            for (int i = owned.Count - 1; i >= 0; i--)
                if (Marshal.IsComObject(owned[i])) Marshal.FinalReleaseComObject(owned[i]);
            stage = "end";
            Emit(new { status = "ended" });
        }
    }

    static Dictionary<string, string> ReadFixtures()
    {
        var result = new Dictionary<string, string>();
        // Fixed source-relative directory: no user paths, URLs, or fixture extensions.
        string directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures"));
        foreach (var (name, pin) in Pins)
        {
            string path = Path.Combine(directory, name);
            using var stream = File.OpenRead(path);
            Require(stream.Length is > 0 and <= 16384, "fixture byte cap");
            byte[] bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            Require(Hash(bytes) == pin, "fixture SHA256: " + name);
            string xml = new UTF8Encoding(false, true).GetString(bytes);
            Require(!xml.Contains('\r') && xml.EndsWith('\n') && xml[0] != '\uFEFF', "UTF8 LF/no BOM/terminal newline");
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16384, MaxCharactersFromEntities = 1024 });
            while (reader.Read()) Require(reader.Depth <= 32, "harness depth cap");
            result.Add(name, xml);
            Emit(new { fixture = name, sha256 = pin, bytes = bytes.Length, encoding = "UTF8 LF no BOM; COM receives Unicode string", depthGuard = 32 });
        }
        return result;
    }
    static dynamic Create(string progId)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows COM required.");
        Type type = Type.GetTypeFromProgID(progId, throwOnError: true)!;
        object value = Activator.CreateInstance(type)!;
        owned.Add(value);
        Emit(new { progId, clsid = type.GUID, status = "activated" });
        return value;
    }
    static void NativeIdentity(string version)
    {
        string expected = version == "6.0" ? "msxml6.dll" : "msxml3.dll";
        var modules = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Where(m => string.Equals(m.ModuleName, expected, StringComparison.OrdinalIgnoreCase)).ToArray();
        Require(modules.Length == 1, "one loaded expected-basename module; not COM implementation attribution");
        var module = modules[0];
        var info = module.FileVersionInfo;
        Require(!string.IsNullOrEmpty(info.FileVersion), "native file version required");
        Emit(new { evidence = "loaded-module-basename-match-only; not activation attribution or authentication", nativeModule = module.FileName, fileVersion = info.FileVersion, productVersion = info.ProductVersion, sha256 = Hash(File.ReadAllBytes(module.FileName)) });
    }
    static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    static dynamic Document(string version, bool validation)
    {
        dynamic doc = Create("Msxml2.DOMDocument." + version);
        string previousStage = stage;
        stage += ":required-policy";
        doc.async = false; doc.resolveExternals = false; doc.validateOnParse = validation; doc.preserveWhiteSpace = true;
        Require(!(bool)doc.async && !(bool)doc.resolveExternals && (bool)doc.validateOnParse == validation && (bool)doc.preserveWhiteSpace, "DOM settings readback");
        doc.setProperty("ProhibitDTD", true);
        Require((bool)doc.getProperty("ProhibitDTD"), "ProhibitDTD readback");
        if (version == "6.0")
        {
            doc.setProperty("UseInlineSchema", false);
            doc.setProperty("MaxElementDepth", 32);
            doc.setProperty("MaxXMLSize", 16);
            Require(!(bool)doc.getProperty("UseInlineSchema") && Convert.ToInt32(doc.getProperty("MaxElementDepth")) == 32 && Convert.ToInt32(doc.getProperty("MaxXMLSize")) == 16, "6.0 policy readback");
        }
        Emit(new { status = "policy-readback-verified", async = false, resolveExternals = false, validateOnParse = validation, preserveWhiteSpace = true, ProhibitDTD = true, inline = version == "6.0" ? "false/readback" : "unsupported", nativeLimits = version == "6.0" ? "depth32/size16/readback" : "unsupported; pinned fixture/harness guard only" });
        stage = previousStage;
        return doc;
    }
    static bool Load(dynamic doc, string xml)
    {
        bool ok = doc.loadXML(xml);
        dynamic error = doc.parseError;
        Emit(new { loadXML = ok, errorCode = (int)error.errorCode, hresult = $"0x{(uint)(int)error.errorCode:X8}", reason = (string)error.reason, line = (int)error.line, linepos = (int)error.linepos, filepos = (int)error.filepos });
        Require(ok == ((int)error.errorCode == 0), "loadXML/parseError consistency");
        return ok;
    }
    static void Instance(string version, string name, string xml, dynamic? cache)
    {
        stage = "instance:" + name + (cache is null ? ":grammar" : ":schema");
        Emit(new { fixture = name, status = "started" });
        dynamic doc = Document(version, cache is not null);
        if (cache is not null) { doc.schemas = cache; Require((int)doc.schemas.length == (int)cache.length, "attached cache readback"); }
        bool ok = Load(doc, xml);
        var values = new List<object>();
        var observed = new List<(string, string, string)>();
        if (doc.documentElement is not null)
        {
            dynamic root = doc.documentElement;
            for (int i = 0; i < (int)root.childNodes.length; i++)
            {
                dynamic child = root.childNodes.item(i);
                if ((int)child.nodeType == 1)
                {
                    observed.Add(((string)child.namespaceURI, (string)child.baseName, (string)child.text));
                    values.Add(new { ns = (string)child.namespaceURI, name = (string)child.baseName, text = (string)child.text });
                }
            }
            Emit(new { rootNamespace = (string)root.namespaceURI, rootName = (string)root.baseName, orderedChildren = values });
            if (ok) Require((string)root.namespaceURI == Ns && (string)root.baseName == "order", "expanded root name");
        }
        bool expected = cache is null || !name.StartsWith("invalid-", StringComparison.Ordinal);
        Require(ok == expected, "unexpected instance outcome");
        if (ok)
        {
            var expectedValues = new List<(string, string, string)> { (Ns, "code", "A1"), (Ns, "quantity", name == "invalid-value.xml" ? "0" : "2") };
            if (name == "invalid-order.xml") expectedValues.Reverse();
            Require(observed.SequenceEqual(expectedValues), "ordered expanded child names and literal values");
            Emit(new { status = "control-verified", qualification = cache is null ? "grammar-order-values" : "valid-instance-order-values" });
        }
        else
        {
            inconclusive = true;
            Emit(new { status = "observed-load-rejection", qualification = "inconclusive", reason = "No verified sequence/datatype HRESULT oracle pinned; rejection alone is not schema-invalid qualification" });
        }
    }
    static string Snapshot(dynamic cache)
    {
        var entries = new List<object>();
        for (int i = 0; i < (int)cache.length; i++)
        {
            string ns = cache.namespaceURI[i];
            dynamic schema = cache.get(ns);
            entries.Add(new { ns, xml = (string)schema.xml });
        }
        return JsonSerializer.Serialize(entries);
    }
}
