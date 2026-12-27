using System.IO;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public class OptionsFallbackModel
{
    [XmlElement("Name")] public string? Name { get; set; }
    [XmlElement("Count")] public int Count { get; set; }
}

[XmlSerializable(typeof(OptionsFallbackModel))]
public partial class OptionsFallbackContext : XmlSerializerContext;

// Issue #354 also exercises models with attribute members: the root HasAttributes decline does not apply there,
// so an unmapped attribute would otherwise be silently ignored while UnmappedMemberHandling.Disallow demands a throw.
public class OptionsAttrModel
{
    [XmlElement("A")] public int A { get; set; }
    [XmlAttribute("X")] public string? X { get; set; }
}

[XmlSerializable(typeof(OptionsAttrModel))]
public partial class OptionsAttrContext : XmlSerializerContext;

// Two-level nested graph for the MaxDepth gate: deep enough that a configured shallow limit
// (2) is exceeded by every populated instance and document.
public class DepthOuter
{
    public DepthInner? Inner { get; set; }
}

public class DepthInner
{
    public string? Value { get; set; }
}

[XmlSerializable(typeof(DepthOuter))]
public partial class DepthOuterContext : XmlSerializerContext;

/// <summary>The one-pass fast path must fall back to reflection when it encounters options it does not honor,
/// so it never diverges from the reflection path.</summary>
public sealed class FastPathOptionsFallbackTests
{
    private static readonly byte[] Xml =
        Encoding.UTF8.GetBytes("<OptionsFallbackModel><Name>x</Name><Count>3</Count></OptionsFallbackModel>");

    [Test]
    public void DefaultOptions_FastPathHandlesRead()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions());
        ctx.TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v).ShouldBeTrue();
        var m = (OptionsFallbackModel)v!;
        m.Name.ShouldBe("x");
        m.Count.ShouldBe(3);
    }

    [Test]
    public void PropertyNameCaseInsensitive_ReadEngagesFastPath()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        byte[] mixed = Encoding.UTF8.GetBytes("<OptionsFallbackModel><nAmE>x</nAmE><cOuNt>3</cOuNt></OptionsFallbackModel>");
        ctx.TryDeserialize(typeof(OptionsFallbackModel), mixed, out var v).ShouldBeTrue();
        var m = v.ShouldBeOfType<OptionsFallbackModel>();
        m.Name.ShouldBe("x");
        m.Count.ShouldBe(3);
    }

    [Test]
    public void RespectRequiredConstructorParameters_ReadEngagesFastPath()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions { RespectRequiredConstructorParameters = true });
        ctx.TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v).ShouldBeTrue();
        var m = v.ShouldBeOfType<OptionsFallbackModel>();
        m.Name.ShouldBe("x");
        m.Count.ShouldBe(3);
    }

    [Test]
    public void RespectNullableAnnotations_ReadEngagesFastPath()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions { RespectNullableAnnotations = true });
        ctx.TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v).ShouldBeTrue();
        var m = v.ShouldBeOfType<OptionsFallbackModel>();
        m.Name.ShouldBe("x");
        m.Count.ShouldBe(3);
    }

    [Test]
    public void DictionaryKeyPolicy_WriteEngagesFastPath()
    {
        var opts = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var ctx = new OptionsFallbackContext(opts);
        var m = new OptionsFallbackModel { Name = "x", Count = 3 };
        ctx.TrySerialize(typeof(OptionsFallbackModel), m, out byte[]? bytes).ShouldBeTrue();
        bytes.ShouldNotBeNull();
        Encoding.UTF8.GetString(bytes!).ShouldBe(S.Serialize(m, new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase }));
    }

    [Test]
    public void DefaultOptions_FastPathHandlesWrite()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions());
        var m = new OptionsFallbackModel { Name = "x", Count = 3 };
        ctx.TrySerialize(typeof(OptionsFallbackModel), m, out byte[]? bytes).ShouldBeTrue();
        bytes.ShouldNotBeNull();
    }

    // Oracle rows R1/R2: reflection throws "XML document character limit exceeded." for the over-limit document.
    [Test]
    public void MaxCharactersInDocument_OverLimitDocument_Declined()
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = 10 };
        new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), Xml, out _).ShouldBeFalse();
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<OptionsFallbackModel>(new MemoryStream(Xml), options));
        ex.Message.ShouldContain("character limit exceeded",Shouldly.Case.Sensitive);
    }

    // Oracle rows R5-R7: the default 16 MiB limit is enforced too; a larger document must not slip through.
    [Test]
    public void DefaultLimit_LargeDocument_Declined()
    {
        string unit = "<OptionsFallbackModel><Name>x</Name><Count>3</Count></OptionsFallbackModel>";
        var big = Encoding.UTF8.GetBytes(unit + new string(' ', (int)(16L * 1024 * 1024) - unit.Length + 1));
        new OptionsFallbackContext(new XmlSerializerOptions()).TryDeserialize(typeof(OptionsFallbackModel), big, out _).ShouldBeFalse();
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<OptionsFallbackModel>(new MemoryStream(big), new XmlSerializerOptions()));
        ex.Message.ShouldContain("character limit exceeded",Shouldly.Case.Sensitive);
    }

    // Oracle row R8: a custom limit above the document still engages the fast path (honored, not blanket-declined).
    [Test]
    public void MaxCharactersInDocument_UnderLimitDocument_StillFastPath()
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = 1000 };
        new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v).ShouldBeTrue();
        var m = (OptionsFallbackModel)v!;
        m.Name.ShouldBe("x");
        m.Count.ShouldBe(3);
    }

    // Oracle rows R9/R10: reflection throws "Unmapped XML member '{}Y'."; the fast path must decline instead of ignoring it.
    [Test]
    public void Disallow_UnmappedAttribute_Declined()
    {
        var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var doc = Encoding.UTF8.GetBytes("<OptionsAttrModel Y=\"u\" X=\"v\"><A>3</A></OptionsAttrModel>");
        new OptionsAttrContext(options).TryDeserialize(typeof(OptionsAttrModel), doc, out _).ShouldBeFalse();
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<OptionsAttrModel>(new MemoryStream(doc), options));
        ex.Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
    }

    // Oracle rows R11/R12: under Disallow the context declines wholesale; the reflection fallback still returns the correct value.
    [Test]
    public void Disallow_MappedOnly_StillReadsCorrectly()
    {
        var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var doc = Encoding.UTF8.GetBytes("<OptionsAttrModel X=\"v\"><A>3</A></OptionsAttrModel>");
        new OptionsAttrContext(options).TryDeserialize(typeof(OptionsAttrModel), doc, out _).ShouldBeFalse();
        var m = S.Deserialize<OptionsAttrModel>(new MemoryStream(doc), options)!;
        m.A.ShouldBe(3);
        m.X.ShouldBe("v");
    }

    // Boundary rows (review P3): the gate uses a strict >, so a document exactly at the limit still engages,
    // matching reflection's exact-limit EOF semantics.
    [Test]
    public void MaxCharactersInDocument_ExactLimit_NotOverDeclared()
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = Xml.Length };
        new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v).ShouldBeTrue();
        var m = (OptionsFallbackModel)v!;
        m.Name.ShouldBe("x");
        m.Count.ShouldBe(3);
    }

    // Multibyte boundary: byte length exceeds the limit while character count does not. The gate over-declines,
    // and the reflection fallback counts characters exactly, so the observable result still matches.
    [Test]
    public void MultibyteBytesOverLimitCharacters_FallbackReturnsCorrectValue()
    {
        string docStr = "<OptionsFallbackModel><Name>\u00e9\u00e9</Name><Count>3</Count></OptionsFallbackModel>";
        var doc = Encoding.UTF8.GetBytes(docStr);
        (doc.Length > docStr.Length).ShouldBeTrue("fixture must have bytes over characters");
        var options = new XmlSerializerOptions { MaxCharactersInDocument = docStr.Length };
        new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), doc, out _).ShouldBeFalse();
        var m = S.Deserialize<OptionsFallbackModel>(new MemoryStream(doc), options)!;
        m.Name.ShouldBe("\u00e9\u00e9");
        m.Count.ShouldBe(3);
    }

    // A limit above int.MaxValue compares safely and keeps the fast path engaged for any realistic document.
    [Test]
    public void MaxCharactersInDocument_AboveIntMax_StillFastPath()
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = int.MaxValue + 1L };
        new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v).ShouldBeTrue();
        ((OptionsFallbackModel)v!).Name.ShouldBe("x");
    }

    // The emitted routes carry no depth tracking: any configured MaxDepth declines so reflection
    // enforces its own limit (the bypass was reproduced with a two-level graph before the gate).
    [Test]
    public void NonDefaultMaxDepth_BothRoutesDecline_AndPublicRouteMatchesReflection()
    {
        var model = new DepthOuter { Inner = new DepthInner { Value = "x" } };
        byte[] deepWire = S.SerializeToUtf8Bytes(model, new XmlSerializerOptions());

        var gate = new DepthOuterContext(new XmlSerializerOptions { MaxDepth = 2 });
        gate.TrySerialize(typeof(DepthOuter), model, out _).ShouldBeFalse();
        gate.TryDeserialize(typeof(DepthOuter), deepWire, out _).ShouldBeFalse();

        // Public routes fall back to reflection, whose diagnostics surface unchanged.
        var pub = new DepthOuterContext(new XmlSerializerOptions { MaxDepth = 2 });
        var writeViaCtx = TestRecord.Exception(() => S.SerializeToUtf8Bytes(model, pub));
        var writeViaRef = TestRecord.Exception(() => S.SerializeToUtf8Bytes(model, new XmlSerializerOptions { MaxDepth = 2 }));
        writeViaCtx.ShouldNotBeNull();
        writeViaCtx.Message.ShouldBe(writeViaRef!.Message);
        writeViaCtx.ShouldBeOfType(writeViaRef.GetType());

        var readViaCtx = TestRecord.Exception(() => S.Deserialize<DepthOuter>(deepWire, pub));
        var readViaRef = TestRecord.Exception(() => S.Deserialize<DepthOuter>(deepWire, new XmlSerializerOptions { MaxDepth = 2 }));
        readViaCtx.ShouldNotBeNull();
        readViaCtx.Message.ShouldBe(readViaRef!.Message);
        readViaCtx.ShouldBeOfType(readViaRef.GetType());
    }

    // Pins the gate literal to the library default: at MaxDepth 64 both routes stay fast and byte-exact.
    [Test]
    public void DefaultMaxDepth_KeepsBothRoutesFast()
    {
        var model = new DepthOuter { Inner = new DepthInner { Value = "x" } };
        new XmlSerializerOptions().MaxDepth.ShouldBe(64);
        byte[] wire = S.SerializeToUtf8Bytes(model, new XmlSerializerOptions());
        var ctx = new DepthOuterContext(new XmlSerializerOptions());
        ctx.TrySerialize(typeof(DepthOuter), model, out var bytes).ShouldBeTrue();
        bytes.ShouldBe(wire);
        ctx.TryDeserialize(typeof(DepthOuter), wire, out _).ShouldBeTrue();
    }
    [Test]
    public void SubclassInstance_Declines_AndEveryRouteMatchesReflectionThrow()
    {
        var derived = new WriteDerivedModel { B = "b", D = "d" };
        WriteBaseModel upcast = derived;

        // The generated gate declines instead of emitting truncated base-view bytes.
        var ctx = new WriteBaseContext(new XmlSerializerOptions());
        ctx.TrySerialize(typeof(WriteBaseModel), derived, out var fastBytes).ShouldBeFalse();
        fastBytes.ShouldBeNull();

        // Every public context route and pure reflection throw identically (type and message).
        var viaGenericCtx = TestRecord.Exception(() => S.SerializeToUtf8Bytes(upcast, new WriteBaseContext(new XmlSerializerOptions())));
        var viaObjectCtx = TestRecord.Exception(() => S.SerializeToUtf8Bytes((object)upcast, typeof(WriteBaseModel), new WriteBaseContext(new XmlSerializerOptions())));
        var viaReflection = TestRecord.Exception(() => S.SerializeToUtf8Bytes((object)upcast, typeof(WriteBaseModel), new XmlSerializerOptions()));
        viaGenericCtx.ShouldNotBeNull();
        viaObjectCtx.ShouldNotBeNull();
        viaReflection.ShouldNotBeNull();
        viaReflection!.Message.ShouldBe("Polymorphism requires an explicit converter (not implicit type truncation).");
        viaReflection.ShouldBeOfType<NotSupportedException>();
        viaGenericCtx!.Message.ShouldBe(viaReflection.Message);
        viaGenericCtx.GetType().ShouldBe(viaReflection.GetType());
        viaObjectCtx!.Message.ShouldBe(viaReflection.Message);
        viaObjectCtx.GetType().ShouldBe(viaReflection.GetType());
    }

    [Test]
    public void ModelHidingGetType_SubclassStillDeclines_AndRoutesMatchReflection()
    {
        var derived = new HidingDerivedModel { B = "b", D = "d" };
        HidingBaseModel upcast = derived;

        var ctx = new HidingBaseContext(new XmlSerializerOptions());
        ctx.TrySerialize(typeof(HidingBaseModel), derived, out var fastBytes).ShouldBeFalse();
        fastBytes.ShouldBeNull();

        // Exact instances stay fast even with the hidden member present: the emitted guard casts to
        // System.Object, whose nonvirtual GetType can never be intercepted by the hidden member.
        var exact = new HidingBaseModel { B = "b" };
        byte[] wire = S.SerializeToUtf8Bytes(exact, new XmlSerializerOptions());
        ctx.TrySerialize(typeof(HidingBaseModel), exact, out var exactBytes).ShouldBeTrue();
        exactBytes.ShouldBe(wire);

        // The subclass instance throws identically on every public route (hidden member must not intercept).
        var viaGenericCtx = TestRecord.Exception(() => S.SerializeToUtf8Bytes(upcast, new HidingBaseContext(new XmlSerializerOptions())));
        var viaReflection = TestRecord.Exception(() => S.SerializeToUtf8Bytes((object)upcast, typeof(HidingBaseModel), new XmlSerializerOptions()));
        viaGenericCtx.ShouldNotBeNull();
        viaReflection.ShouldNotBeNull();
        viaReflection.ShouldBeOfType<NotSupportedException>();
        viaReflection!.Message.ShouldBe("Polymorphism requires an explicit converter (not implicit type truncation).");
        viaGenericCtx!.Message.ShouldBe(viaReflection.Message);
        viaGenericCtx.GetType().ShouldBe(viaReflection.GetType());
    }

    [Test]
    public void ExactInstance_StillFastAndByteParity()
    {
        // The identity guard must not affect exact-runtime-type instances: control stays fast and byte-exact.
        var model = new WriteBaseModel { B = "b" };
        byte[] wire = S.SerializeToUtf8Bytes(model, new XmlSerializerOptions());
        var ctx = new WriteBaseContext(new XmlSerializerOptions());
        ctx.TrySerialize(typeof(WriteBaseModel), model, out var bytes).ShouldBeTrue();
        bytes.ShouldBe(wire);
    }
}

// Derived-instance write acceptance (queued #279 investigation candidate): reflection requires exact
// runtime-type identity for object models — an upcast subclass instance throws on every route — so the
// generated TrySerialize must decline rather than silently writing a base view with derived data missing.
public class WriteBaseModel
{
    [XmlElement("B")] public string? B { get; set; }
}

public class WriteDerivedModel : WriteBaseModel
{
    [XmlElement("D")] public string? D { get; set; }
}

[XmlSerializable(typeof(WriteBaseModel))]
public partial class WriteBaseContext : XmlSerializerContext;

// Review P2: a model can hide object.GetType(); the emitted guard binds through an explicit System.Object cast
// so the nonvirtual Object.GetType always observes the runtime type. The hider below returns its own declaring type even
// for subclass instances, which would let an assignability-only or __v-bound check truncate silently.
public class HidingBaseModel
{
    [XmlElement("B")] public string? B { get; set; }
    public new Type GetType() => typeof(HidingBaseModel);
}

public class HidingDerivedModel : HidingBaseModel
{
    [XmlElement("D")] public string? D { get; set; }
}

[XmlSerializable(typeof(HidingBaseModel))]
public partial class HidingBaseContext : XmlSerializerContext;
