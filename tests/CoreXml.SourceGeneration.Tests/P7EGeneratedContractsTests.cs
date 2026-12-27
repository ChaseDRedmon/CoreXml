using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Reflection;
using System.Runtime.Loader;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests.P7EModels
{
    public sealed class TypedQuerySimple
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class IncludedMemberBase
    {
        [XmlIncludeMember]
        [XmlElement("BaseSecret")]
        private string SecretFromBase { get; set; } = "base-init";

        public string ReadBaseSecret() => SecretFromBase;
        public void WriteBaseSecret(string value) => SecretFromBase = value;
    }

    public sealed class IncludedMembersModel : IncludedMemberBase
    {
        [XmlIncludeMember]
        private int PrivateProp { get; set; } = 1;

        [XmlIncludeMember]
        [XmlAttribute("internalAttr")]
        internal string InternalAttr { get; set; } = "ia";

        [XmlIncludeMember]
        public string PrivateSetterProp { get; private set; } = "ps";

        [XmlIncludeMember]
        public int PrivateGetterProp { private get; set; } = 7;

        [XmlIncludeMember]
        private int _privateField = 11;

        [XmlIncludeMember]
        [XmlElement("RenamedField", Namespace = "urn:p7e")]
        internal string _internalField = "if";

        [XmlIncludeMember]
        public List<int> IncludedListField = [];

        [XmlIncludeMember]
        private readonly string _readonlyTag = "ro-tag";

        public int ReadPrivateProp() => PrivateProp;
        public void WritePrivateProp(int v) => PrivateProp = v;
        public int ReadPrivateGetterProp() => PrivateGetterProp;
        public void SetPrivateSetterProp(string v) => PrivateSetterProp = v;
        public int ReadPrivateField() => _privateField;
        public void WritePrivateField(int v) => _privateField = v;
        public string ReadReadonlyTag() => _readonlyTag;
    }

    public sealed class PrivateZeroCtorModel
    {
        [XmlConstructor]
        private PrivateZeroCtorModel()
        {
            UsedPrivateCtor = true;
        }

        [XmlIgnore]
        public bool UsedPrivateCtor { get; }

        public int Value { get; set; }
    }

    public sealed class InternalParamCtorModel
    {
        public InternalParamCtorModel() => throw new InvalidOperationException("public zero must not be called");

        [XmlConstructor]
        internal InternalParamCtorModel(int id, string? label = "def")
        {
            Id = id;
            Label = label;
        }

        public int Id { get; }
        public string? Label { get; }
    }

    public sealed class ByRefCtorModel
    {
        public ByRefCtorModel() => throw new InvalidOperationException("public zero must not be called");

        [XmlConstructor]
        private ByRefCtorModel(in int id, ref string? tag, ref readonly bool active, out int computed, in int optional = 99)
        {
            Id = id;
            Tag = tag;
            Active = active;
            Optional = optional;
            computed = id * 10;
            ComputedFromCtor = computed;
        }

        public int Id { get; }
        public string? Tag { get; }
        public bool Active { get; }
        public int Optional { get; }
        [XmlIgnore]
        public int ComputedFromCtor { get; }
        public int AfterProp { get; set; }
    }

    public sealed class OutOnlyCtorModel
    {
        public OutOnlyCtorModel(out int token)
        {
            token = 42;
            CreatedByOutCtor = true;
        }

        [XmlIgnore]
        public bool CreatedByOutCtor { get; }

        public string Name { get; set; } = string.Empty;
        public int Token { get; set; }
    }

    public sealed class SeededInitConfig
    {
        private string _host = "localhost";
        private int _port = 8080;

        [XmlIgnore]
        public List<string> SetTrace { get; } = [];

        public string Host
        {
            get => _host;
            init { SetTrace.Add("Host"); _host = value; }
        }

        public int Port
        {
            get => _port;
            init { SetTrace.Add("Port"); _port = value; }
        }
    }

    public sealed class ParamPlusInitConfig
    {
        public ParamPlusInitConfig(string name) => Name = name;
        public string Name { get; }
        public int Port { get; init; } = 8443;
        public string Region { get; init; } = "us-east";
    }

    public sealed class NestedCollectionInitConfig
    {
        public TypedQuerySimple Nested { get; init; } = new() { Id = 1, Name = "seed-nested" };
        public List<string> Tags { get; init; } = ["seed-tag"];
        [XmlIncludeMember]
        public int SecretPort { get; private init; } = 9000;
    }

    public sealed class RequiredInitConfig
    {
        public required string ApiKey { get; init; }
        public int TimeoutSeconds { get; init; } = 30;
    }

    public sealed class UnattributedPrivateCtorOnly
    {
        private UnattributedPrivateCtorOnly() { }
        public int Value { get; set; }
    }

    public sealed class PreferOutOverZeroModel
    {
        public PreferOutOverZeroModel() => ChosenCtor = "wrong-zero";

        [XmlConstructor]
        private PreferOutOverZeroModel(out int token)
        {
            token = 99;
            ChosenCtor = "right-out";
        }

        public int Value { get; set; }
        [XmlIgnore] public string ChosenCtor { get; }
    }

    public sealed class RequiredInitAttrModel
    {
        [XmlAttribute("apiKey")]
        public required string ApiKey { get; init; }
    }

    public static class NestedGenericHost
    {
        public class GenericBase<T>
        {
            [XmlIncludeMember]
            private T? _secret;

            public T? ReadSecret() => _secret;
            public void WriteSecret(T? value) => _secret = value;
        }
    }

    public sealed class DerivedFromNestedGenericBase : NestedGenericHost.GenericBase<string>
    {
        public int Id { get; set; }
    }

    public static class GenericOuterHost<T>
    {
        public class InnerBase
        {
            [XmlIncludeMember]
            private T? _outerSecret;

            public T? ReadOuterSecret() => _outerSecret;
            public void WriteOuterSecret(T? value) => _outerSecret = value;
        }
    }

    public sealed class DerivedFromGenericOuterInner : GenericOuterHost<string>.InnerBase
    {
        public int Code { get; set; }
    }

    public sealed class OverloadedOutCtorModel
    {
        [XmlConstructor]
        public OverloadedOutCtorModel(out int token)
        {
            token = 7;
            Overload = "int-out";
        }

        public OverloadedOutCtorModel(out string token)
        {
            token = "s";
            Overload = "string-out";
        }

        public int Value { get; set; }
        [XmlIgnore] public string Overload { get; }
    }

    public class VirtualIncludedBase
    {
        [XmlIncludeMember]
        public virtual string Secret { get; protected set; } = "base";

        public void SetSecret(string value) => Secret = value;
    }

    public sealed class VirtualIncludedDerived : VirtualIncludedBase
    {
        public override string Secret { get; protected set; } = "derived";
    }

    public sealed class ParamCtorWithReadOnlyIncludedField
    {
        [XmlConstructor]
        private ParamCtorWithReadOnlyIncludedField(int id) => Id = id;
        public int Id { get; }
        [XmlIncludeMember]
        private readonly string _tag = "ro";
        public string ReadTag() => _tag;
    }

    [XmlSerializable(typeof(TypedQuerySimple))]
    [XmlSerializable(typeof(IncludedMembersModel))]
    [XmlSerializable(typeof(PrivateZeroCtorModel))]
    [XmlSerializable(typeof(InternalParamCtorModel))]
    [XmlSerializable(typeof(ByRefCtorModel))]
    [XmlSerializable(typeof(OutOnlyCtorModel))]
    [XmlSerializable(typeof(SeededInitConfig))]
    [XmlSerializable(typeof(ParamPlusInitConfig))]
    [XmlSerializable(typeof(PreferOutOverZeroModel))]
    [XmlSerializable(typeof(DerivedFromNestedGenericBase))]
    [XmlSerializable(typeof(DerivedFromGenericOuterInner))]
    [XmlSerializable(typeof(OverloadedOutCtorModel))]
    [XmlSerializable(typeof(VirtualIncludedDerived))]
    public partial class LegacyP7EGenContext : XmlSerializerContext;

    [XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
    [XmlSerializable(typeof(SeededInitConfig))]
    [XmlSerializable(typeof(ParamPlusInitConfig))]
    [XmlSerializable(typeof(NestedCollectionInitConfig))]
    [XmlSerializable(typeof(RequiredInitConfig))]
    [XmlSerializable(typeof(RequiredInitAttrModel))]
    public partial class SeedPreservingP7EGenContext : XmlSerializerContext;
}

namespace CoreXml.Tests
{
    using CoreXml.Tests.P7EModels;

    public sealed class P7EGeneratedContractsTests
    {
        private sealed class ProbeResolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver
        {
            public int Calls;
            public XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Calls); return resolve(type); }
        }

        [Test]
        public void Generic_GetTypeInfo_And_TryGetTypeInfo_PublicShape_CacheSharing_And_ResolverPrecedence()
        {
            // 1. Public signature, conditional nullability, and trim/AOT attributes
            MethodInfo genericGet = typeof(XmlSerializerOptions).GetMethods()
                .Single(m => string.Equals(m.Name, nameof(XmlSerializerOptions.GetTypeInfo), StringComparison.Ordinal) && m.IsGenericMethodDefinition);
            (genericGet.IsPublic && !genericGet.IsStatic).ShouldBeTrue();
            genericGet.GetParameters().ShouldBeEmpty();
            genericGet.ReturnType.GetGenericTypeDefinition().ShouldBe(typeof(XmlTypeInfo<>));
            genericGet.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldNotBeNull();
            genericGet.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldNotBeNull();

            MethodInfo genericTry = typeof(XmlSerializerOptions).GetMethods()
                .Single(m => string.Equals(m.Name, nameof(XmlSerializerOptions.TryGetTypeInfo), StringComparison.Ordinal) && m.IsGenericMethodDefinition);
            (genericTry.IsPublic && !genericTry.IsStatic).ShouldBeTrue();
            genericTry.ReturnType.ShouldBe(typeof(bool));
            ParameterInfo outParam = genericTry.GetParameters().ShouldHaveSingleItem();
            outParam.Name.ShouldBe("typeInfo");
            outParam.IsOut.ShouldBeTrue();
            outParam.GetCustomAttribute<NotNullWhenAttribute>()!.ReturnValue.ShouldBeTrue();
            genericTry.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldNotBeNull();
            genericTry.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldNotBeNull();

            // 2. Source-generated context returns the EXACT cached XmlTypeInfo<T> without wrapping or reflection
            var genContext = LegacyP7EGenContext.Default;
            XmlTypeInfo<TypedQuerySimple> fromGen = genContext.Options.GetTypeInfo<TypedQuerySimple>();
            fromGen.ShouldBeSameAs(genContext.TypedQuerySimple);
            (genContext.Options.TryGetTypeInfo<TypedQuerySimple>(out XmlTypeInfo<TypedQuerySimple>? tryGen)).ShouldBeTrue();
            tryGen.ShouldBeSameAs(genContext.TypedQuerySimple);
            (genContext.Options.TryGetTypeInfo<P7EGeneratedContractsTests>(out XmlTypeInfo<P7EGeneratedContractsTests>? missingGen)).ShouldBeFalse();
            missingGen.ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => genContext.Options.GetTypeInfo<P7EGeneratedContractsTests>());

            // 3. Reflection options return cached XmlTypeInfo<T> projection sharing a single resolution with GetTypeInfo(Type)
            var reflOptions = new XmlSerializerOptions();
            XmlTypeInfo<TypedQuerySimple> reflTyped1 = reflOptions.GetTypeInfo<TypedQuerySimple>();
            reflOptions.IsReadOnly.ShouldBeTrue();
            XmlTypeInfo<TypedQuerySimple> reflTyped2 = reflOptions.GetTypeInfo<TypedQuerySimple>();
            reflTyped2.ShouldBeSameAs(reflTyped1);
            reflOptions.TryGetTypeInfo<TypedQuerySimple>(out XmlTypeInfo<TypedQuerySimple>? reflTry).ShouldBeTrue();
            reflTry.ShouldBeSameAs(reflTyped1);
            string xml = XmlSerializer.Serialize(new TypedQuerySimple { Id = 7, Name = "ok" }, reflOptions, reflTyped1);
            TypedQuerySimple back = XmlSerializer.Deserialize(xml, reflOptions, reflTyped1)!;
            back.Id.ShouldBe(7);
            back.Name.ShouldBe("ok");

            // 4. Custom untyped resolver shares exact single call across GetTypeInfo(Type), GetTypeInfo<T>(), TryGetTypeInfo<T>()
            var untypedInfo = new XmlTypeInfo(typeof(TypedQuerySimple), "custom", () => new TypedQuerySimple(),
                [new XmlPropertyInfo("Id", typeof(int), o => ((TypedQuerySimple)o).Id, (o, v) => ((TypedQuerySimple)o).Id = (int)v!)]);
            var probe = new ProbeResolver(t => t == typeof(TypedQuerySimple) ? untypedInfo : null);
            var customOptions = new XmlSerializerOptions { TypeInfoResolver = probe };
            customOptions.TryGetTypeInfo<TypedQuerySimple>(out XmlTypeInfo<TypedQuerySimple>? projected).ShouldBeTrue();
            probe.Calls.ShouldBe(1);
            customOptions.GetTypeInfo<TypedQuerySimple>().ShouldBeSameAs(projected);
            customOptions.GetTypeInfo(typeof(TypedQuerySimple)).ShouldBeSameAs(untypedInfo);
            probe.Calls.ShouldBe(1);
            projected!.RootName.Name.ShouldBe("custom");

            // 5. Misses cache identical NotSupportedException; faults & wrong-type metadata propagate (never swallowed as false)
            var missEx1 = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => customOptions.GetTypeInfo<PrivateZeroCtorModel>());
            var missEx2 = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => customOptions.GetTypeInfo(typeof(PrivateZeroCtorModel)));
            missEx2.ShouldBeSameAs(missEx1);
            customOptions.TryGetTypeInfo<PrivateZeroCtorModel>(out _).ShouldBeFalse();

            var faultOptions = new XmlSerializerOptions { TypeInfoResolver = new ProbeResolver(_ => throw new FormatException("boom")) };
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => faultOptions.TryGetTypeInfo<TypedQuerySimple>(out _));
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => faultOptions.GetTypeInfo<TypedQuerySimple>());

            var wrongOptions = new XmlSerializerOptions { TypeInfoResolver = new ProbeResolver(_ => untypedInfo) };
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => wrongOptions.TryGetTypeInfo<PrivateZeroCtorModel>(out _));

            // 6. Resolver precedence via Combine + WithAddedModifier
            var modified = XmlTypeInfoResolver.Combine(genContext, ReflectionXmlTypeInfoResolver.Instance)
                .WithAddedModifier(info => info.Type == typeof(TypedQuerySimple)
                    ? new XmlTypeInfo<TypedQuerySimple>("renamed", () => new TypedQuerySimple(), info.Properties)
                    : info);
            var combinedOptions = new XmlSerializerOptions { TypeInfoResolver = modified };
            combinedOptions.GetTypeInfo<TypedQuerySimple>().RootName.Name.ShouldBe("renamed");
        }

        [Test]
        public void XmlIncludeMember_InaccessiblePropertiesAndFields_AgreeBetweenReflectionAndGenerator()
        {
            var context = LegacyP7EGenContext.Default;
            var model = new IncludedMembersModel
            {
                InternalAttr = "attr-val",
                PrivateGetterProp = 99,
                IncludedListField = [10, 20, 30],
            };
            model.WriteBaseSecret("base-val");
            model.WritePrivateProp(42);
            model.SetPrivateSetterProp("set-val");
            model.WritePrivateField(123);
            model._internalField = "renamed-val";

            string reflXml = XmlSerializer.Serialize(model);
            string genXml = XmlSerializer.Serialize(model, context);
            genXml.ShouldBe(reflXml);
            genXml.ShouldContain("internalAttr=\"attr-val\"",Shouldly.Case.Sensitive);
            genXml.ShouldContain("<BaseSecret>base-val</BaseSecret>",Shouldly.Case.Sensitive);
            genXml.ShouldContain("<PrivateProp>42</PrivateProp>",Shouldly.Case.Sensitive);
            genXml.ShouldContain("<PrivateSetterProp>set-val</PrivateSetterProp>",Shouldly.Case.Sensitive);
            genXml.ShouldContain("<PrivateGetterProp>99</PrivateGetterProp>",Shouldly.Case.Sensitive);
            genXml.ShouldContain("<_privateField>123</_privateField>",Shouldly.Case.Sensitive);
            genXml.ShouldContain("RenamedField",Shouldly.Case.Sensitive);
            genXml.ShouldContain("<_readonlyTag>ro-tag</_readonlyTag>",Shouldly.Case.Sensitive);

            // Round-trip both reflection and source-gen (removing readonly tag since readonly field has no setter)
            string roundTripXml = genXml.Replace("<_readonlyTag>ro-tag</_readonlyTag>", string.Empty, StringComparison.Ordinal);
            IncludedMembersModel reflBack = XmlSerializer.Deserialize<IncludedMembersModel>(roundTripXml)!;
            IncludedMembersModel genBack = XmlSerializer.Deserialize<IncludedMembersModel>(roundTripXml, context)!;

            foreach (IncludedMembersModel actual in new[] { reflBack, genBack })
            {
                actual.ReadBaseSecret().ShouldBe("base-val");
                actual.ReadPrivateProp().ShouldBe(42);
                actual.InternalAttr.ShouldBe("attr-val");
                actual.PrivateSetterProp.ShouldBe("set-val");
                actual.ReadPrivateGetterProp().ShouldBe(99);
                actual.ReadPrivateField().ShouldBe(123);
                actual._internalField.ShouldBe("renamed-val");
                actual.IncludedListField.ShouldBe([10, 20, 30]);
                actual.ReadReadonlyTag().ShouldBe("ro-tag");
            }
        }

        [Test]
        public void AttributedInaccessibleConstructors_And_ByRef_In_Ref_RefReadOnly_Out_AgreeBetweenReflectionAndGenerator()
        {
            var context = LegacyP7EGenContext.Default;

            // 1. Private parameterless [XmlConstructor]
            const string privZeroXml = "<PrivateZeroCtorModel><Value>17</Value></PrivateZeroCtorModel>";
            PrivateZeroCtorModel reflZero = XmlSerializer.Deserialize<PrivateZeroCtorModel>(privZeroXml)!;
            PrivateZeroCtorModel genZero = XmlSerializer.Deserialize<PrivateZeroCtorModel>(privZeroXml, context)!;
            (reflZero.UsedPrivateCtor && genZero.UsedPrivateCtor).ShouldBeTrue();
            reflZero.Value.ShouldBe(17);
            genZero.Value.ShouldBe(17);
            XmlSerializer.Serialize(genZero, context).ShouldBe(XmlSerializer.Serialize(reflZero));

            // 2. Internal parameterized [XmlConstructor] (beats public zero-arg ctor)
            const string intParamXml = "<InternalParamCtorModel><Id>5</Id></InternalParamCtorModel>";
            InternalParamCtorModel reflInt = XmlSerializer.Deserialize<InternalParamCtorModel>(intParamXml)!;
            InternalParamCtorModel genInt = XmlSerializer.Deserialize<InternalParamCtorModel>(intParamXml, context)!;
            reflInt.Id.ShouldBe(5);
            reflInt.Label.ShouldBe("def");
            genInt.Id.ShouldBe(5);
            genInt.Label.ShouldBe("def");

            // 3. Private [XmlConstructor] with in, ref, ref readonly, out, and optional in parameters
            const string byRefXml = "<ByRefCtorModel><Id>7</Id><Tag>hi</Tag><Active>true</Active><AfterProp>33</AfterProp></ByRefCtorModel>";
            ByRefCtorModel reflByRef = XmlSerializer.Deserialize<ByRefCtorModel>(byRefXml)!;
            ByRefCtorModel genByRef = XmlSerializer.Deserialize<ByRefCtorModel>(byRefXml, context)!;
            foreach (ByRefCtorModel actual in new[] { reflByRef, genByRef })
            {
                actual.Id.ShouldBe(7);
                actual.Tag.ShouldBe("hi");
                actual.Active.ShouldBeTrue();
                actual.Optional.ShouldBe(99);
                actual.ComputedFromCtor.ShouldBe(70);
                actual.AfterProp.ShouldBe(33);
            }
            XmlSerializer.Serialize(genByRef, context).ShouldBe(XmlSerializer.Serialize(reflByRef));

            // Verify out parameter is NOT in ConstructorParameters, and required constructor parameters check respects in/ref/ref readonly
            context.ByRefCtorModel.ConstructorParameters.Count.ShouldBe(4);
            context.ByRefCtorModel.RequiredConstructorParameters.Count.ShouldBe(3);
            var reqOptions = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ByRefCtorModel>("<ByRefCtorModel><Id>7</Id></ByRefCtorModel>", reqOptions));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ByRefCtorModel>("<ByRefCtorModel><Id>7</Id></ByRefCtorModel>", new LegacyP7EGenContext(new XmlSerializerOptions { RespectRequiredConstructorParameters = true })));

            // 4. Out-only constructor activates via CreateObject and matching writable property receives XML value after construction
            const string outOnlyXml = "<OutOnlyCtorModel><Name>alpha</Name><Token>555</Token></OutOnlyCtorModel>";
            OutOnlyCtorModel reflOut = XmlSerializer.Deserialize<OutOnlyCtorModel>(outOnlyXml)!;
            OutOnlyCtorModel genOut = XmlSerializer.Deserialize<OutOnlyCtorModel>(outOnlyXml, context)!;
            foreach (OutOnlyCtorModel actual in new[] { reflOut, genOut })
            {
                actual.CreatedByOutCtor.ShouldBeTrue();
                actual.Name.ShouldBe("alpha");
                actual.Token.ShouldBe(555);
            }

            // 5. Unattributed private constructor remains rejected
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize<UnattributedPrivateCtorOnly>("<UnattributedPrivateCtorOnly/>"));
        }

        [Test]
        public async Task PreserveInitOnlyPropertyDefaults_PreservesLegacyDefault_And_OptInSeedPreservation_MatchesAcrossReflectionGeneratorAndAsync()
        {
            const string partialXml = "<SeededInitConfig><Port>9090</Port></SeededInitConfig>";

            // 1. Default (PreserveInitOnlyPropertyDefaults = false): deliberate backward-compatible legacy seed-overwrite behavior
            SeededInitConfig legacyRefl = XmlSerializer.Deserialize<SeededInitConfig>(partialXml)!;
            SeededInitConfig legacyGen = XmlSerializer.Deserialize<SeededInitConfig>(partialXml, LegacyP7EGenContext.Default)!;
            legacyRefl.Host.ShouldBeNull();
            legacyRefl.Port.ShouldBe(9090);
            legacyRefl.SetTrace.ShouldBe(["Host", "Port"]);
            legacyGen.Host.ShouldBeNull();
            legacyGen.Port.ShouldBe(9090);
            legacyGen.SetTrace.ShouldBe(["Host", "Port"]);

            // 2. Opt-in (PreserveInitOnlyPropertyDefaults = true): absent init-only seed preserved & setter NOT called
            var preserveOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
            var preserveGen = SeedPreservingP7EGenContext.Default;
            preserveGen.Options.PreserveInitOnlyPropertyDefaults.ShouldBeTrue();

            SeededInitConfig optInRefl = XmlSerializer.Deserialize<SeededInitConfig>(partialXml, preserveOpts)!;
            SeededInitConfig optInGen = XmlSerializer.Deserialize<SeededInitConfig>(partialXml, preserveGen)!;
            foreach (SeededInitConfig actual in new[] { optInRefl, optInGen })
            {
                actual.Host.ShouldBe("localhost");
                actual.Port.ShouldBe(9090);
                actual.SetTrace.ShouldBe(["Port"]);
            }

            // Async PipeReader + Stream with opt-in seed preservation
            var pipe = new Pipe();
            await pipe.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes(partialXml));
            await pipe.Writer.CompleteAsync();
            SeededInitConfig asyncPipe = (await XmlSerializer.DeserializeAsync<SeededInitConfig>(pipe.Reader, preserveGen))!;
            await pipe.Reader.CompleteAsync();
            asyncPipe.Host.ShouldBe("localhost");
            asyncPipe.Port.ShouldBe(9090);
            asyncPipe.SetTrace.ShouldBe(["Port"]);

            // 3. Parameterized constructor + additional init-only properties preserve omitted seeds under opt-in
            const string paramPartialXml = "<ParamPlusInitConfig><Name>api</Name></ParamPlusInitConfig>";
            ParamPlusInitConfig legacyParam = XmlSerializer.Deserialize<ParamPlusInitConfig>(paramPartialXml, LegacyP7EGenContext.Default)!;
            legacyParam.Name.ShouldBe("api");
            legacyParam.Port.ShouldBe(0);
            legacyParam.Region.ShouldBeNull();

            ParamPlusInitConfig optInParamRefl = XmlSerializer.Deserialize<ParamPlusInitConfig>(paramPartialXml, preserveOpts)!;
            ParamPlusInitConfig optInParamGen = XmlSerializer.Deserialize<ParamPlusInitConfig>(paramPartialXml, preserveGen)!;
            foreach (ParamPlusInitConfig actual in new[] { optInParamRefl, optInParamGen })
            {
                actual.Name.ShouldBe("api");
                actual.Port.ShouldBe(8443);
                actual.Region.ShouldBe("us-east");
            }

            // 4. Nested object, collection, and [XmlIncludeMember] private init preserve seeds when absent and bind when present
            const string nestedPartialXml = "<NestedCollectionInitConfig><SecretPort>9443</SecretPort></NestedCollectionInitConfig>";
            NestedCollectionInitConfig nestedRefl = XmlSerializer.Deserialize<NestedCollectionInitConfig>(nestedPartialXml, preserveOpts)!;
            NestedCollectionInitConfig nestedGen = XmlSerializer.Deserialize<NestedCollectionInitConfig>(nestedPartialXml, preserveGen)!;
            foreach (NestedCollectionInitConfig actual in new[] { nestedRefl, nestedGen })
            {
                actual.Nested.Name.ShouldBe("seed-nested");
                actual.Tags.ShouldBe(["seed-tag"]);
                actual.SecretPort.ShouldBe(9443);
            }

            // 5. C# required init-only property enforces presence on the wire while preserving other omitted init-only seeds
            const string reqOkXml = "<RequiredInitConfig><ApiKey>secret-key</ApiKey></RequiredInitConfig>";
            RequiredInitConfig reqRefl = XmlSerializer.Deserialize<RequiredInitConfig>(reqOkXml, preserveOpts)!;
            RequiredInitConfig reqGen = XmlSerializer.Deserialize<RequiredInitConfig>(reqOkXml, preserveGen)!;
            reqRefl.ApiKey.ShouldBe("secret-key");
            reqRefl.TimeoutSeconds.ShouldBe(30);
            reqGen.ApiKey.ShouldBe("secret-key");
            reqGen.TimeoutSeconds.ShouldBe(30);

            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<RequiredInitConfig>("<RequiredInitConfig/>", preserveOpts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<RequiredInitConfig>("<RequiredInitConfig/>", preserveGen));
        }

        [Test]
        public void ImportedPeAssembly_UnsafeAccessors_ByRefConstructor_And_SeedPreservation_WorkAcrossAssemblyBoundaries()
        {
            const string importedSource = """
                using System.Runtime.CompilerServices;
                using CoreXml.Serialization;
                [assembly: InternalsVisibleTo("ConsumerP7EApp")]
                namespace ImportedModels;

                // Exercises default csc MetadataImportOptions.Public (protected + InternalsVisibleTo internal members/ctors)
                public class CrossAssemblyProtectedAndInternal
                {
                    [XmlConstructor]
                    protected CrossAssemblyProtectedAndInternal(in int id, out int computed)
                    {
                        Id = id;
                        computed = id + 1;
                    }

                    public int Id { get; }

                    [XmlIncludeMember]
                    protected string ProtectedProp { get; set; } = "default-prot";

                    [XmlIncludeMember]
                    internal int _internalField = 5;

                    [XmlIncludeMember]
                    public string ProtectedSetProp { get; protected set; } = "default-pset";

                    public string ReadProtectedProp() => ProtectedProp;
                    public int ReadInternalField() => _internalField;
                }

                // Exercises private members/ctor across PE boundary when MetadataImportOptions.All is enabled
                public sealed class CrossAssemblyPrivateSecret
                {
                    [XmlConstructor]
                    private CrossAssemblyPrivateSecret(in int id, out int computed)
                    {
                        Id = id;
                        computed = id + 1;
                    }

                    public int Id { get; }

                    [XmlIncludeMember]
                    private string Hidden { get; set; } = "default-hidden";

                    [XmlIncludeMember]
                    private int _hiddenField = 5;

                    public string ReadHidden() => Hidden;
                    public int ReadHiddenField() => _hiddenField;
                }

                public sealed class CrossAssemblyInitSeed
                {
                    public string Name { get; init; } = "pe-seed";
                    public int Count { get; init; } = 12;
                }
                """;

            const string consumerPublicImportSource = """
                using System;
                using CoreXml;
                using CoreXml.Serialization;
                using ImportedModels;

                namespace ConsumerApp;

                [XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
                [XmlSerializable(typeof(CrossAssemblyProtectedAndInternal))]
                [XmlSerializable(typeof(CrossAssemblyInitSeed))]
                public partial class CrossAsmPublicImportContext : XmlSerializerContext;

                public static class Runner
                {
                    public static string Run()
                    {
                        var ctx = CrossAsmPublicImportContext.Default;
                        var typed = ctx.Options.GetTypeInfo<CrossAssemblyProtectedAndInternal>();
                        if (!ReferenceEquals(typed, ctx.CrossAssemblyProtectedAndInternal))
                            throw new InvalidOperationException("GetTypeInfo<T> identity mismatch");

                        var obj = XmlSerializer.Deserialize<CrossAssemblyProtectedAndInternal>(
                            "<CrossAssemblyProtectedAndInternal><Id>41</Id><ProtectedProp>from-xml</ProtectedProp><_internalField>77</_internalField><ProtectedSetProp>pset-xml</ProtectedSetProp></CrossAssemblyProtectedAndInternal>",
                            ctx)!;
                        if (obj.Id != 41 || obj.ReadProtectedProp() != "from-xml" || obj.ReadInternalField() != 77 || obj.ProtectedSetProp != "pset-xml")
                            throw new InvalidOperationException("Imported protected/internal members/ctor failed");

                        var seed = XmlSerializer.Deserialize<CrossAssemblyInitSeed>(
                            "<CrossAssemblyInitSeed><Count>99</Count></CrossAssemblyInitSeed>",
                            ctx)!;
                        if (seed.Name != "pe-seed" || seed.Count != 99)
                            throw new InvalidOperationException("Imported init seed preservation failed");

                        return "ok";
                    }
                }
                """;

            const string consumerAllImportSource = """
                using System;
                using CoreXml;
                using CoreXml.Serialization;
                using ImportedModels;

                namespace ConsumerAllApp;

                [XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
                [XmlSerializable(typeof(CrossAssemblyPrivateSecret))]
                public partial class CrossAsmPrivateContext : XmlSerializerContext;

                public static class Runner
                {
                    public static string Run()
                    {
                        var ctx = CrossAsmPrivateContext.Default;
                        var secret = XmlSerializer.Deserialize<CrossAssemblyPrivateSecret>(
                            "<CrossAssemblyPrivateSecret><Id>41</Id><Hidden>from-xml</Hidden><_hiddenField>77</_hiddenField></CrossAssemblyPrivateSecret>",
                            ctx)!;
                        if (secret.Id != 41 || secret.ReadHidden() != "from-xml" || secret.ReadHiddenField() != 77)
                            throw new InvalidOperationException("Imported private members/ctor failed");
                        return "ok";
                    }
                }
                """;

            var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
            var baseRefs = CoreXml.TestSupport.RoslynTestReferences.Full.ToList();

            var importedComp = CSharpCompilation.Create(
                "ImportedP7EModels",
                [CSharpSyntaxTree.ParseText(importedSource, parseOptions)],
                baseRefs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            using var importedStream = new MemoryStream();
            var importedEmit = importedComp.Emit(importedStream);
            importedEmit.Success.ShouldBeTrue(string.Join("\n", importedEmit.Diagnostics));
            byte[] importedBytes = importedStream.ToArray();

            var consumerRefs = baseRefs.Concat([MetadataReference.CreateFromImage(importedBytes)]).ToList();
            var generator = new CoreXml.SourceGeneration.XmlSerializerGenerator();

            // 1. Default MetadataImportOptions.Public (real csc default: protected + InternalsVisibleTo internal + init seeds)
            ExecuteConsumer("ConsumerP7EApp", consumerPublicImportSource, "ConsumerApp.Runner", MetadataImportOptions.Public);

            // 2. MetadataImportOptions.All (cross-assembly private members + private [XmlConstructor])
            ExecuteConsumer("ConsumerP7EAllApp", consumerAllImportSource, "ConsumerAllApp.Runner", MetadataImportOptions.All);

            void ExecuteConsumer(string assemblyName, string source, string runnerType, MetadataImportOptions importOptions)
            {
                var consumerComp = CSharpCompilation.Create(
                    assemblyName,
                    [CSharpSyntaxTree.ParseText(source, parseOptions)],
                    consumerRefs,
                    new CSharpCompilationOptions(
                        OutputKind.DynamicallyLinkedLibrary,
                        nullableContextOptions: NullableContextOptions.Enable,
                        metadataImportOptions: importOptions));

                GeneratorDriver driver = CSharpGeneratorDriver.Create(
                    generators: [generator.AsSourceGenerator()],
                    parseOptions: parseOptions);
                driver.RunGeneratorsAndUpdateCompilation(consumerComp, out Compilation updatedComp, out var genDiagnostics);
                genDiagnostics.ShouldBeEmpty();

                using var consumerStream = new MemoryStream();
                var consumerEmit = updatedComp.Emit(consumerStream);
                consumerEmit.Success.ShouldBeTrue(string.Join("\n", consumerEmit.Diagnostics));
                consumerEmit.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();

                var alc = new AssemblyLoadContext("P7EImportedPeTest_" + assemblyName, isCollectible: true);
                try
                {
                    alc.LoadFromStream(new MemoryStream(importedBytes));
                    Assembly consumerAsm = alc.LoadFromStream(new MemoryStream(consumerStream.ToArray()));
                    object? result = consumerAsm.GetType(runnerType, throwOnError: true)!
                        .GetMethod("Run")!
                        .Invoke(null, null);
                    result.ShouldBe("ok");
                }
                finally
                {
                    alc.Unload();
                }
            }
        }

        [Test]
        public void Review_Regression_EdgeCases_Reflection_And_SourceGen_Parity()
        {
            // 1. ReflectionFastRead must not bypass [XmlConstructor] out-only ctor when a public zero-arg ctor exists
            const string outXml = "<PreferOutOverZeroModel><Value>12</Value></PreferOutOverZeroModel>";
            var reflOut = XmlSerializer.Deserialize<PreferOutOverZeroModel>(outXml)!;
            var genOut = XmlSerializer.Deserialize<PreferOutOverZeroModel>(outXml, LegacyP7EGenContext.Default)!;
            reflOut.ChosenCtor.ShouldBe("right-out");
            reflOut.Value.ShouldBe(12);
            genOut.ChosenCtor.ShouldBe("right-out");
            genOut.Value.ShouldBe(12);

            // 2. FastWrite bypass: serializing null required init attribute must throw XmlProcessingException
            var preserveOpts = new XmlSerializerOptions { PreserveInitOnlyPropertyDefaults = true };
            var nullRequired = new RequiredInitAttrModel { ApiKey = null! };
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(nullRequired, preserveOpts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Serialize(nullRequired, SeedPreservingP7EGenContext.Default));

            // 3. Nested generic declaring types (Outer.GenericBase<T> and GenericOuter<T>.InnerBase)
            var nestedGen = new DerivedFromNestedGenericBase { Id = 5 };
            nestedGen.WriteSecret("nested-secret");
            string nestedGenXml = XmlSerializer.Serialize(nestedGen, LegacyP7EGenContext.Default);
            nestedGenXml.ShouldBe(XmlSerializer.Serialize(nestedGen));
            var nestedGenRoundTrip = XmlSerializer.Deserialize<DerivedFromNestedGenericBase>(nestedGenXml, LegacyP7EGenContext.Default)!;
            nestedGenRoundTrip.Id.ShouldBe(5);
            nestedGenRoundTrip.ReadSecret().ShouldBe("nested-secret");

            var outerGen = new DerivedFromGenericOuterInner { Code = 8 };
            outerGen.WriteOuterSecret("outer-secret");
            string outerGenXml = XmlSerializer.Serialize(outerGen, LegacyP7EGenContext.Default);
            outerGenXml.ShouldBe(XmlSerializer.Serialize(outerGen));
            var outerGenRoundTrip = XmlSerializer.Deserialize<DerivedFromGenericOuterInner>(outerGenXml, LegacyP7EGenContext.Default)!;
            outerGenRoundTrip.Code.ShouldBe(8);
            outerGenRoundTrip.ReadOuterSecret().ShouldBe("outer-secret");

            // 4. Overloaded public [XmlConstructor] with out parameter uses typed out discard
            const string overloadedOutXml = "<OverloadedOutCtorModel><Value>33</Value></OverloadedOutCtorModel>";
            var reflOver = XmlSerializer.Deserialize<OverloadedOutCtorModel>(overloadedOutXml)!;
            var genOver = XmlSerializer.Deserialize<OverloadedOutCtorModel>(overloadedOutXml, LegacyP7EGenContext.Default)!;
            reflOver.Overload.ShouldBe("int-out");
            reflOver.Value.ShouldBe(33);
            genOver.Overload.ShouldBe("int-out");
            genOver.Value.ShouldBe(33);

            // 5. Parameterized ctor with readonly [XmlIncludeMember] field rejects cleanly in reflection
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize<ParamCtorWithReadOnlyIncludedField>("<ParamCtorWithReadOnlyIncludedField><Id>1</Id></ParamCtorWithReadOnlyIncludedField>"));

            // 6. Inherited [XmlIncludeMember] on overridden virtual property (reflection vs source-gen parity)
            const string virtXml = "<VirtualIncludedDerived><Secret>updated-secret</Secret></VirtualIncludedDerived>";
            var reflVirt = XmlSerializer.Deserialize<VirtualIncludedDerived>(virtXml)!;
            var genVirt = XmlSerializer.Deserialize<VirtualIncludedDerived>(virtXml, LegacyP7EGenContext.Default)!;
            reflVirt.Secret.ShouldBe("updated-secret");
            genVirt.Secret.ShouldBe("updated-secret");
        }

        [Test]
        public void Review_Regression_SourceGen_CompileTime_STXG002_Diagnostics()
        {
            var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
            var refs = CoreXml.TestSupport.RoslynTestReferences.Full.ToList();
            var generator = new CoreXml.SourceGeneration.XmlSerializerGenerator();

            string[] rejectedSources =
            [
                // Param ctor + readonly [XmlIncludeMember] field
                """
                using CoreXml.Serialization;
                public sealed class BadModel
                {
                    [XmlConstructor]
                    private BadModel(int id) => Id = id;
                    public int Id { get; }
                    [XmlIncludeMember]
                    private readonly string _tag = "ro";
                }
                [XmlSerializable(typeof(BadModel))]
                public partial class BadCtx : XmlSerializerContext;
                """,
                // required + [XmlIgnore(Condition = WhenReading)] under PreserveInitOnlyPropertyDefaults = true
                """
                using CoreXml.Serialization;
                public sealed class BadModel
                {
                    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
                    public required string ApiKey { get; init; }
                }
                [XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]
                [XmlSerializable(typeof(BadModel))]
                public partial class BadCtx : XmlSerializerContext;
                """,
                // Non-public [XmlIncludeMember] polymorphic discriminator attribute conflict
                """
                using CoreXml.Serialization;
                [XmlDerivedType(typeof(SubModel), "sub")]
                public class BaseModel
                {
                    [XmlIncludeMember]
                    [XmlAttribute("type", Namespace = "urn:system-text-xml:polymorphism:v1")]
                    private string Kind { get; set; } = "";
                }
                public sealed class SubModel : BaseModel;
                [XmlSerializable(typeof(BaseModel))]
                public partial class BadCtx : XmlSerializerContext;
                """,
            ];

            foreach (string src in rejectedSources)
            {
                var comp = CSharpCompilation.Create(
                    "P7ERegressionDiagCheck",
                    [CSharpSyntaxTree.ParseText(src, parseOptions)],
                    refs,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
                GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);
                driver.RunGeneratorsAndUpdateCompilation(comp, out _, out var genDiags);
                genDiags.Any(d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal)).ShouldBeTrue();
            }
        }
    }
}
