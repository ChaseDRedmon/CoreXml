using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class ExternalDtdTests
{
    private sealed class DictionaryExternalResolver(Dictionary<string, Func<XmlExternalResource?>> entries) : IXmlExternalResourceResolver
    {
        public int Calls { get; private set; }
        public List<XmlExternalResourceRequest> Requests { get; } = new();

        public XmlExternalResource? Resolve(XmlExternalResourceRequest request)
        {
            Calls++;
            Requests.Add(request);
            return entries.TryGetValue(request.SystemId, out var factory) ? factory() : null;
        }

        public async ValueTask<XmlExternalResource?> ResolveAsync(XmlExternalResourceRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return Resolve(request);
        }
    }

    private sealed class ScopedDirectoryResolver(string rootDirectory) : IXmlExternalResourceResolver
    {
        private readonly string _root = Path.GetFullPath(rootDirectory);

        public XmlExternalResource? Resolve(XmlExternalResourceRequest request)
        {
            string baseDir = !string.IsNullOrEmpty(request.BaseUri) && File.Exists(request.BaseUri)
                ? Path.GetDirectoryName(request.BaseUri)!
                : _root;
            string fullPath = Path.GetFullPath(Path.Combine(baseDir, request.SystemId));
            if (!fullPath.StartsWith(_root, StringComparison.Ordinal))
                return null;
            if (!File.Exists(fullPath))
                return null;
            return XmlExternalResource.FromStream(File.OpenRead(fullPath), resolvedUri: fullPath, leaveOpen: false);
        }
    }

    private static string? FindCorpusRoot()
    {
        string? corpusRoot = Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT");
        if (string.IsNullOrEmpty(corpusRoot))
        {
            string candidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "corpus", "w3c-20130923", "xmlconf"));
            if (Directory.Exists(candidate))
                corpusRoot = candidate;
        }
        return !string.IsNullOrEmpty(corpusRoot) && Directory.Exists(corpusRoot) ? corpusRoot : null;
    }

    [Fact]
    public void ExternalDtd_FailClosedByDefault_AndWhenAllowDtdIsFalse()
    {
        const string xml = "<!DOCTYPE doc SYSTEM 'ext.dtd'><doc/>";
        var resolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["ext.dtd"] = () => XmlExternalResource.FromString("<!ELEMENT doc EMPTY>"),
        });

        // Default (AllowDtd=false, ExternalDtdResolver=null): DtdProhibited
        var defaultEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = new XmlSerializerOptions().CreateReader(new StringReader(xml));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.DtdProhibited, Assert.IsType<ParserFailure>(defaultEx.InnerException).Code);

        // AllowDtd=false WITH ExternalDtdResolver set: STILL DtdProhibited and resolver is NEVER called!
        var optsNoDtd = new XmlSerializerOptions { AllowDtd = false, ExternalDtdResolver = resolver };
        var noDtdEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = optsNoDtd.CreateReader(new StringReader(xml));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.DtdProhibited, Assert.IsType<ParserFailure>(noDtdEx.InnerException).Code);
        Assert.Equal(0, resolver.Calls);

        // AllowDtd=true WITHOUT ExternalDtdResolver: ExternalResource
        var optsNoResolver = new XmlSerializerOptions { AllowDtd = true };
        var noResEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = optsNoResolver.CreateReader(new StringReader(xml));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.ExternalResource, Assert.IsType<ParserFailure>(noResEx.InnerException).Code);

        // AllowDtd=true WITH resolver returning null: ExternalResource
        var denyingResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal));
        var optsDeny = new XmlSerializerOptions { AllowDtd = true, ExternalDtdResolver = denyingResolver };
        var denyEx = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = optsDeny.CreateReader(new StringReader(xml));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.ExternalResource, Assert.IsType<ParserFailure>(denyEx.InnerException).Code);
        Assert.Equal(1, denyingResolver.Calls);
    }

    [Fact]
    public async Task ExternalDtd_SubsetAndEntities_SyncAndAsync_InternalTakesPrecedence()
    {
        const string xml = """
            <!DOCTYPE doc SYSTEM "main.dtd" [
              <!ENTITY internalWins "INTERNAL">
              <!ATTLIST doc attr CDATA "from-internal">
            ]>
            <doc>&internalWins;-&fromExt;-&extGe;</doc>
            """;

        var resolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["main.dtd"] = () => XmlExternalResource.FromBytes(Encoding.UTF8.GetBytes("""
                <?xml version="1.0" encoding="UTF-8"?>
                <!ELEMENT doc (#PCDATA)>
                <!ENTITY internalWins "EXTERNAL-LOSER">
                <!ENTITY fromExt "EXTERNAL">
                <!ENTITY extGe SYSTEM "ge.ent">
                <!ATTLIST doc attr CDATA "from-external" extAttr CDATA "ext-default">
                """), "mem://main.dtd"),
            ["ge.ent"] = () => XmlExternalResource.FromStream(new MemoryStream(Encoding.UTF8.GetBytes("<?xml encoding='UTF-8'?>EXT_GE")), "mem://ge.ent"),
        });

        var options = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = resolver,
            BaseUri = "mem://doc.xml",
        };

        // Copy constructor preserves all external DTD settings
        var copied = new XmlSerializerOptions(options);
        Assert.Same(resolver, copied.ExternalDtdResolver);
        Assert.Same(options.ExternalDtdLimits, copied.ExternalDtdLimits);
        Assert.Equal("mem://doc.xml", copied.BaseUri);

        // Sync Stream
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        using (var reader = options.CreateReader(ms))
        {
            Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
            Assert.Equal("from-internal", reader.GetAttribute("attr"));
            Assert.Equal("ext-default", reader.GetAttribute("extAttr"));
            Assert.Equal("INTERNAL-EXTERNAL-EXT_GE", reader.ReadElementContentAsString());
            Assert.False(reader.Read());
        }

        // Async Stream (uses ResolveAsync)
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
        using (var reader = copied.CreateReader(ms))
        {
            string? text = null;
            string? attr = null;
            string? extAttr = null;
            while (await reader.ReadAsync())
            {
                if (reader.NodeType == CoreXmlNodeType.Element)
                {
                    attr = reader.GetAttribute("attr");
                    extAttr = reader.GetAttribute("extAttr");
                }
                else if (reader.NodeType == CoreXmlNodeType.Text)
                {
                    text = reader.Value;
                }
            }
            Assert.Equal("from-internal", attr);
            Assert.Equal("ext-default", extAttr);
            Assert.Equal("INTERNAL-EXTERNAL-EXT_GE", text);
        }

        // Verify request kinds and base URIs
        Assert.Contains(resolver.Requests, r => r.Kind == XmlExternalResourceKind.ExternalDtdSubset && string.Equals(r.SystemId, "main.dtd", StringComparison.Ordinal) && string.Equals(r.BaseUri, "mem://doc.xml", StringComparison.Ordinal));
        Assert.Contains(resolver.Requests, r => r.Kind == XmlExternalResourceKind.ExternalGeneralEntity && string.Equals(r.EntityName, "extGe", StringComparison.Ordinal) && string.Equals(r.SystemId, "ge.ent", StringComparison.Ordinal) && string.Equals(r.BaseUri, "mem://main.dtd", StringComparison.Ordinal));
    }

    [Fact]
    public void ExternalDtd_ConditionalSections_IncludeIgnoreAndParameterEntityKeywords()
    {
        const string xml = "<!DOCTYPE doc SYSTEM 'cond.dtd'><doc>&active;</doc>";
        const string dtd = """
            <!ENTITY % on "INCLUDE">
            <!ENTITY % off "IGNORE">
            <![ %on; [
              <!ELEMENT doc (#PCDATA)>
              <![ INCLUDE [
                <!ENTITY active "YES">
              ]]>
            ]]>
            <![ %off; [
              <!ENTITY active "NO">
              <![ NESTED_IGNORE [
                not valid xml <<< &&& ]]> still ignored
            ]]>
            """;

        var resolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["cond.dtd"] = () => XmlExternalResource.FromString(dtd),
        });
        var options = new XmlSerializerOptions { AllowDtd = true, ExternalDtdResolver = resolver };

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var reader = options.CreateReader(ms);
        Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
        Assert.Equal("YES", reader.ReadElementContentAsString());
        Assert.False(reader.Read());

        // Conditional sections in internal subset MUST still be rejected even with resolver configured!
        const string badInternal = "<!DOCTYPE doc [ <![INCLUDE[ <!ELEMENT doc EMPTY> ]]> ]><doc/>";
        var ex = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = options.CreateReader(new StringReader(badInternal));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.MalformedSubset, Assert.IsType<ParserFailure>(ex.InnerException).Code);
    }

    [Fact]
    public void ExternalDtd_ParameterEntityInEntityValue_AndTextDeclValidation()
    {
        // Parameter entity inside EntityValue is allowed in external subset (XML 1.0 §4.4.5, no space padding)
        const string xml = "<!DOCTYPE doc SYSTEM 'pe.dtd'><doc>&msg;</doc>";
        const string dtd = """
            <?xml version='1.0' encoding='UTF-8'?>
            <!ENTITY % part "World">
            <!ENTITY msg "Hello,%part;!">
            <!ELEMENT doc (#PCDATA)>
            """;

        var resolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["pe.dtd"] = () => XmlExternalResource.FromBytes(Encoding.UTF8.GetBytes(dtd)),
        });
        var options = new XmlSerializerOptions { AllowDtd = true, ExternalDtdResolver = resolver };
        using (var reader = options.CreateReader(new StringReader(xml)))
        {
            Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
            Assert.Equal("Hello,World!", reader.ReadElementContentAsString());
        }

        // TextDecl missing required encoding MUST fail (XML 1.0 §4.3.1 [77])
        var badTextDeclNoEnc = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["pe.dtd"] = () => XmlExternalResource.FromBytes(Encoding.UTF8.GetBytes("<?xml version='1.0'?><!ELEMENT doc EMPTY>")),
        });
        var ex1 = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = new XmlSerializerOptions { AllowDtd = true, ExternalDtdResolver = badTextDeclNoEnc }.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'pe.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.MalformedDocument, Assert.IsType<ParserFailure>(ex1.InnerException).Code);

        // TextDecl with forbidden standalone MUST fail
        var badTextDeclStandalone = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["pe.dtd"] = () => XmlExternalResource.FromBytes(Encoding.UTF8.GetBytes("<?xml version='1.0' encoding='UTF-8' standalone='yes'?><!ELEMENT doc EMPTY>")),
        });
        var ex2 = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = new XmlSerializerOptions { AllowDtd = true, ExternalDtdResolver = badTextDeclStandalone }.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'pe.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.MalformedDocument, Assert.IsType<ParserFailure>(ex2.InnerException).Code);

        // External parsed general entity in attribute value MUST still be rejected (XML 1.0 §3.1 WFC: No External Entity References)
        var attrExtResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["ext.ent"] = () => XmlExternalResource.FromString("val"),
        });
        var ex3 = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = new XmlSerializerOptions { AllowDtd = true, ExternalDtdResolver = attrExtResolver }
                .CreateReader(new StringReader("<!DOCTYPE doc [<!ENTITY e SYSTEM 'ext.ent'>]><doc a='&e;'/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.ExternalParsedEntityInAttributeValue, Assert.IsType<ParserFailure>(ex3.InnerException).Code);
    }

    [Fact]
    public void ExternalDtd_EnforcesAllSafetyLimits_AndCircularEntityRejection()
    {
        // 1. MaxExternalResources
        var multiResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["a.dtd"] = () => XmlExternalResource.FromString("<!ENTITY % b SYSTEM 'b.dtd'> %b;"),
            ["b.dtd"] = () => XmlExternalResource.FromString("<!ELEMENT doc EMPTY>"),
        });
        var optsCount = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = multiResolver,
            ExternalDtdLimits = new XmlExternalDtdLimits { MaxExternalResources = 1 },
        };
        var exCount = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = optsCount.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'a.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.ExternalResource, Assert.IsType<ParserFailure>(exCount.InnerException).Code);

        // 2. MaxExternalBytesPerResource (with stream overflow probe)
        var largeResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["big.dtd"] = () => XmlExternalResource.FromStream(new MemoryStream(Encoding.UTF8.GetBytes("<!ELEMENT doc EMPTY>" + new string(' ', 500)))),
        });
        var optsPerByte = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = largeResolver,
            ExternalDtdLimits = new XmlExternalDtdLimits { MaxExternalBytesPerResource = 64 },
        };
        var exPerByte = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = optsPerByte.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'big.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.DocumentLimit, Assert.IsType<ParserFailure>(exPerByte.InnerException).Code);

        // 3. MaxTotalExternalBytes across multiple resources
        var twoSmallResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["a.dtd"] = () => XmlExternalResource.FromBytes(Encoding.UTF8.GetBytes("<!ENTITY % b SYSTEM 'b.dtd'> %b;")),
            ["b.dtd"] = () => XmlExternalResource.FromBytes(Encoding.UTF8.GetBytes("<!ELEMENT doc EMPTY>")),
        });
        var optsTotalByte = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = twoSmallResolver,
            ExternalDtdLimits = new XmlExternalDtdLimits { MaxExternalBytesPerResource = 40, MaxTotalExternalBytes = 40 },
        };
        var exTotal = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = optsTotalByte.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'a.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.DocumentLimit, Assert.IsType<ParserFailure>(exTotal.InnerException).Code);

        // 4. MaxConditionalSectionDepth
        var deepCondResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["cond.dtd"] = () => XmlExternalResource.FromString("<![INCLUDE[ <![INCLUDE[ <![INCLUDE[ <!ELEMENT doc EMPTY> ]]> ]]> ]]>"),
        });
        var optsCond = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = deepCondResolver,
            ExternalDtdLimits = new XmlExternalDtdLimits { MaxConditionalSectionDepth = 2 },
        };
        var exCond = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = optsCond.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'cond.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.MalformedSubset, Assert.IsType<ParserFailure>(exCond.InnerException).Code);

        // 5. Circular external entity reference
        var cycleResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["a.ent"] = () => XmlExternalResource.FromString("&b;"),
            ["b.ent"] = () => XmlExternalResource.FromString("&a;"),
        });
        var optsCycle = new XmlSerializerOptions { AllowDtd = true, ExternalDtdResolver = cycleResolver };
        var exCycle = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = optsCycle.CreateReader(new StringReader("<!DOCTYPE doc [<!ENTITY a SYSTEM 'a.ent'><!ENTITY b SYSTEM 'b.ent'>]><doc>&a;</doc>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.RecursiveEntity, Assert.IsType<ParserFailure>(exCycle.InnerException).Code);
    }

    [Fact]
    public void W3cCorpus_AllSevenExternalDtdOriginals_MatchNormativeValidity()
    {
        string? corpusRoot = FindCorpusRoot();
        if (corpusRoot is null)
            return;

        (string RelativePath, XmlDtdValidity ExpectedValidity, string? ExpectedRuleSubstring)[] cases =
        [
            ("xmltest/valid/ext-sa/001.xml", XmlDtdValidity.Valid, null),
            ("xmltest/valid/not-sa/005.xml", XmlDtdValidity.Valid, null),
            ("xmltest/valid/not-sa/007.xml", XmlDtdValidity.Valid, null),
            ("ibm/invalid/P32/ibm32i01.xml", XmlDtdValidity.Invalid, "StandaloneDocumentDeclaration"),
            ("ibm/invalid/P32/ibm32i03.xml", XmlDtdValidity.Invalid, "StandaloneDocumentDeclaration"),
            ("ibm/invalid/P32/ibm32i04.xml", XmlDtdValidity.Invalid, "StandaloneDocumentDeclaration"),
            ("ibm/invalid/P49/ibm49i01.xml", XmlDtdValidity.Invalid, "ProperGroupPeNesting"),
        ];

        var resolver = new ScopedDirectoryResolver(corpusRoot);
        int verified = 0;

        foreach (var (relativePath, expectedValidity, expectedRule) in cases)
        {
            string fullPath = Path.Combine(corpusRoot, relativePath);
            if (!File.Exists(fullPath))
                continue;

            var options = new XmlSerializerOptions
            {
                AllowDtd = true,
                ExternalDtdResolver = resolver,
                BaseUri = fullPath,
            };

            using FileStream fs = File.OpenRead(fullPath);
            XmlDtdValidationResult result = options.ValidateInternalDtd(fs);
            Assert.True(result.ReachedEndOfFile, $"{relativePath} did not reach EOF.");
            Assert.Equal(expectedValidity, result.Validity);
            if (expectedRule is not null)
                Assert.Contains(expectedRule, result.Rule ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            verified++;
        }

        Assert.Equal(cases.Length, verified);
    }

    [Fact]
    public void W3cCorpus_JapaneseFiles_ParseEndToEndWithExternalDtdAndEncodingProvider()
    {
        string? corpusRoot = FindCorpusRoot();
        if (corpusRoot is null)
            return;

        string japaneseDir = Path.Combine(corpusRoot, "japanese");
        if (!Directory.Exists(japaneseDir))
            return;

        var resolver = new ScopedDirectoryResolver(japaneseDir);
        string[] files =
        [
            "weekly-euc-jp.xml",
            "weekly-iso-2022-jp.xml",
            "weekly-shift_jis.xml",
        ];

        int verified = 0;
        foreach (string fileName in files)
        {
            string fullPath = Path.Combine(japaneseDir, fileName);
            if (!File.Exists(fullPath))
                continue;

            var options = new XmlSerializerOptions
            {
                AllowDtd = true,
                AllowAdditionalEncodings = true,
                EncodingProvider = CodePagesEncodingProvider.Instance,
                ExternalDtdResolver = resolver,
                BaseUri = fullPath,
            };

            using FileStream fs = File.OpenRead(fullPath);
            using CoreXmlReader reader = options.CreateReader(fs);
            int elements = 0;
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.Element)
                    elements++;
            }
            Assert.True(elements > 0, $"{fileName} produced no elements.");
            verified++;
        }

        Assert.Equal(files.Length, verified);
    }

    private sealed class TrackingStream(byte[] data) : MemoryStream(data)
    {
        public bool WasDisposed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class AsyncReentrantResolver : IXmlExternalResourceResolver
    {
        public CoreXmlReader? ActiveReader { get; set; }
        public XmlExternalResource? Resolve(XmlExternalResourceRequest request) =>
            throw new NotSupportedException();

        public async ValueTask<XmlExternalResource?> ResolveAsync(XmlExternalResourceRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            // Hostile/buggy async resolver attempts reentrant read and swallows the error before returning data.
            try { _ = ActiveReader!.Read(); }
            catch (Exception) { }
            return XmlExternalResource.FromString("<!ELEMENT doc EMPTY>");
        }
    }

    [Fact]
    public async Task ExternalDtd_DepthLimit_StreamDisposal_EncodingRules_Reentrancy_AndSectionNesting()
    {
        // 1. MaxExternalEntityDepth
        var depthResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
        {
            ["d1.dtd"] = () => XmlExternalResource.FromString("<!ENTITY % d2 SYSTEM 'd2.dtd'> %d2;"),
            ["d2.dtd"] = () => XmlExternalResource.FromString("<!ELEMENT doc EMPTY>"),
        });
        var optsDepth = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = depthResolver,
            ExternalDtdLimits = new XmlExternalDtdLimits { MaxExternalEntityDepth = 1 },
        };
        var exDepth = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = optsDepth.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'd1.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.EntityNestingLimit, Assert.IsType<ParserFailure>(exDepth.InnerException).Code);

        // 2. Stream disposal (leaveOpen: false disposes on both success and failure; leaveOpen: true leaves open)
        var ownedSuccess = new TrackingStream(Encoding.UTF8.GetBytes("<!ELEMENT doc EMPTY>"));
        var leftOpen = new TrackingStream(Encoding.UTF8.GetBytes("<!ELEMENT doc EMPTY>"));
        var ownedFailure = new TrackingStream(Encoding.UTF8.GetBytes("<!ELEMENT doc EMPTY>" + new string(' ', 200)));

        var dispOpts1 = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
            {
                ["a.dtd"] = () => XmlExternalResource.FromStream(ownedSuccess, leaveOpen: false),
            }),
        };
        using (var r = dispOpts1.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'a.dtd'><doc/>")))
            while (r.Read()) { }
        Assert.True(ownedSuccess.WasDisposed);

        var dispOpts2 = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
            {
                ["a.dtd"] = () => XmlExternalResource.FromStream(leftOpen, leaveOpen: true),
            }),
        };
        using (var r = dispOpts2.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'a.dtd'><doc/>")))
            while (r.Read()) { }
        Assert.False(leftOpen.WasDisposed);
        leftOpen.Dispose();

        var dispOpts3 = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
            {
                ["a.dtd"] = () => XmlExternalResource.FromStream(ownedFailure, leaveOpen: false),
            }),
            ExternalDtdLimits = new XmlExternalDtdLimits { MaxExternalBytesPerResource = 32 },
        };
        Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = dispOpts3.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'a.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.True(ownedFailure.WasDisposed);

        // 3. 0-byte resource at exact MaxTotalExternalBytes boundary succeeds
        byte[] dtdA = Encoding.UTF8.GetBytes("<!ENTITY % b SYSTEM 'b.dtd'>%b;<!ELEMENT doc EMPTY>");
        var zeroByteOpts = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
            {
                ["a.dtd"] = () => XmlExternalResource.FromBytes(dtdA),
                ["b.dtd"] = () => XmlExternalResource.FromBytes(ReadOnlyMemory<byte>.Empty),
            }),
            ExternalDtdLimits = new XmlExternalDtdLimits { MaxTotalExternalBytes = dtdA.Length },
        };
        using (var r = zeroByteOpts.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'a.dtd'><doc/>")))
            while (r.Read()) { }

        // 4. UTF-16 & UTF-32 BOM/TextDecl strictness
        // UTF-16LE without BOM and without TextDecl MUST fail
        byte[] utf16NoBomNoDecl = Encoding.Unicode.GetBytes("<!ELEMENT doc EMPTY>");
        var ex16NoDecl = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = new XmlSerializerOptions
            {
                AllowDtd = true,
                ExternalDtdResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
                {
                    ["u16.dtd"] = () => XmlExternalResource.FromBytes(utf16NoBomNoDecl),
                }),
            }.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'u16.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.InvalidEncoding, Assert.IsType<ParserFailure>(ex16NoDecl.InnerException).Code);

        // UTF-16LE without BOM with generic encoding='UTF-16' MUST fail
        byte[] utf16NoBomGeneric = Encoding.Unicode.GetBytes("<?xml encoding='UTF-16'?><!ELEMENT doc EMPTY>");
        var ex16Generic = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = new XmlSerializerOptions
            {
                AllowDtd = true,
                ExternalDtdResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
                {
                    ["u16.dtd"] = () => XmlExternalResource.FromBytes(utf16NoBomGeneric),
                }),
            }.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'u16.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.InvalidEncoding, Assert.IsType<ParserFailure>(ex16Generic.InnerException).Code);

        // UTF-16LE WITH BOM and encoding='UTF-16' succeeds
        byte[] utf16WithBom = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<?xml encoding='UTF-16'?><!ELEMENT doc EMPTY>")];
        using (var r = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
            {
                ["u16.dtd"] = () => XmlExternalResource.FromBytes(utf16WithBom),
            }),
        }.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'u16.dtd'><doc/>")))
            while (r.Read()) { }

        // UTF-32LE with BOM but without TextDecl MUST fail
        byte[] utf32NoDecl = [0xFF, 0xFE, 0x00, 0x00, .. Encoding.UTF32.GetBytes("<!ELEMENT doc EMPTY>")];
        var ex32NoDecl = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = new XmlSerializerOptions
            {
                AllowDtd = true,
                AllowAdditionalEncodings = true,
                ExternalDtdResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
                {
                    ["u32.dtd"] = () => XmlExternalResource.FromBytes(utf32NoDecl),
                }),
            }.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'u32.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.InvalidEncoding, Assert.IsType<ParserFailure>(ex32NoDecl.InnerException).Code);

        // 5. Conditional section '[' split across PE boundary MUST fail (XML 1.0 §3.4)
        var splitCondOpts = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = new DictionaryExternalResolver(new(StringComparer.Ordinal)
            {
                ["split.dtd"] = () => XmlExternalResource.FromString("<!ENTITY % pe 'INCLUDE ['><![ %pe; <!ELEMENT doc EMPTY> ]]>"),
            }),
        };
        var exSplit = Assert.Throws<XmlProcessingException>(() =>
        {
            using var r = splitCondOpts.CreateReader(new StringReader("<!DOCTYPE doc SYSTEM 'split.dtd'><doc/>"));
            while (r.Read()) { }
        });
        Assert.Equal(ParserErrorCode.MalformedSubset, Assert.IsType<ParserFailure>(exSplit.InnerException).Code);

        // 6. Async reentrant callback MUST fail closed even if callback swallows the exception
        //    a) Public DepthLimitedXmlReader facade latches InvalidOperationException
        var reentrantResolver = new AsyncReentrantResolver();
        var reentrantOpts = new XmlSerializerOptions { AllowDtd = true, ExternalDtdResolver = reentrantResolver };
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<!DOCTYPE doc SYSTEM 'a.dtd'><doc/>")))
        using (var reader = reentrantOpts.CreateReader(ms))
        {
            reentrantResolver.ActiveReader = reader;
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                while (await reader.ReadAsync()) { }
            });
        }

        //    b) Direct StandardXmlReader / ParserInput callback fence throws ReentrantOperation
        var rawReentrantResolver = new AsyncReentrantResolver();
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<!DOCTYPE doc SYSTEM 'a.dtd'><doc/>")))
        using (var rawReader = new StandardXmlReader(ms, allowDtd: true, externalDtdResolver: rawReentrantResolver))
        {
            rawReentrantResolver.ActiveReader = rawReader;
            var exReent = await Assert.ThrowsAsync<ParserFailure>(async () =>
            {
                while (await rawReader.ReadAsync()) { }
            });
            Assert.Equal(ParserErrorCode.ReentrantOperation, exReent.Code);
        }
    }
}
