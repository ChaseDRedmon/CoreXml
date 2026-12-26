using System.IO;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Xunit;
using S = CoreXml.XmlSerializer;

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

    [Fact]
    public void DefaultOptions_FastPathHandlesRead()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions());
        Assert.True(ctx.TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v));
        var m = (OptionsFallbackModel)v!;
        Assert.Equal("x", m.Name);
        Assert.Equal(3, m.Count);
    }

    [Fact]
    public void PropertyNameCaseInsensitive_ReadEngagesFastPath()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        byte[] mixed = Encoding.UTF8.GetBytes("<OptionsFallbackModel><nAmE>x</nAmE><cOuNt>3</cOuNt></OptionsFallbackModel>");
        Assert.True(ctx.TryDeserialize(typeof(OptionsFallbackModel), mixed, out var v));
        var m = Assert.IsType<OptionsFallbackModel>(v);
        Assert.Equal("x", m.Name);
        Assert.Equal(3, m.Count);
    }

    [Fact]
    public void RespectRequiredConstructorParameters_ReadEngagesFastPath()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions { RespectRequiredConstructorParameters = true });
        Assert.True(ctx.TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v));
        var m = Assert.IsType<OptionsFallbackModel>(v);
        Assert.Equal("x", m.Name);
        Assert.Equal(3, m.Count);
    }

    [Fact]
    public void RespectNullableAnnotations_ReadEngagesFastPath()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions { RespectNullableAnnotations = true });
        Assert.True(ctx.TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v));
        var m = Assert.IsType<OptionsFallbackModel>(v);
        Assert.Equal("x", m.Name);
        Assert.Equal(3, m.Count);
    }

    [Fact]
    public void DictionaryKeyPolicy_WriteEngagesFastPath()
    {
        var opts = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var ctx = new OptionsFallbackContext(opts);
        var m = new OptionsFallbackModel { Name = "x", Count = 3 };
        Assert.True(ctx.TrySerialize(typeof(OptionsFallbackModel), m, out byte[]? bytes));
        Assert.NotNull(bytes);
        Assert.Equal(S.Serialize(m, new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase }), Encoding.UTF8.GetString(bytes!));
    }

    [Fact]
    public void DefaultOptions_FastPathHandlesWrite()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions());
        var m = new OptionsFallbackModel { Name = "x", Count = 3 };
        Assert.True(ctx.TrySerialize(typeof(OptionsFallbackModel), m, out byte[]? bytes));
        Assert.NotNull(bytes);
    }

    // Oracle rows R1/R2: reflection throws "XML document character limit exceeded." for the over-limit document.
    [Fact]
    public void MaxCharactersInDocument_OverLimitDocument_Declined()
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = 10 };
        Assert.False(new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), Xml, out _));
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<OptionsFallbackModel>(new MemoryStream(Xml), options));
        Assert.Contains("character limit exceeded", ex.Message);
    }

    // Oracle rows R5-R7: the default 16 MiB limit is enforced too; a larger document must not slip through.
    [Fact]
    public void DefaultLimit_LargeDocument_Declined()
    {
        string unit = "<OptionsFallbackModel><Name>x</Name><Count>3</Count></OptionsFallbackModel>";
        var big = Encoding.UTF8.GetBytes(unit + new string(' ', (int)(16L * 1024 * 1024) - unit.Length + 1));
        Assert.False(new OptionsFallbackContext(new XmlSerializerOptions()).TryDeserialize(typeof(OptionsFallbackModel), big, out _));
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<OptionsFallbackModel>(new MemoryStream(big), new XmlSerializerOptions()));
        Assert.Contains("character limit exceeded", ex.Message);
    }

    // Oracle row R8: a custom limit above the document still engages the fast path (honored, not blanket-declined).
    [Fact]
    public void MaxCharactersInDocument_UnderLimitDocument_StillFastPath()
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = 1000 };
        Assert.True(new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v));
        var m = (OptionsFallbackModel)v!;
        Assert.Equal("x", m.Name);
        Assert.Equal(3, m.Count);
    }

    // Oracle rows R9/R10: reflection throws "Unmapped XML member '{}Y'."; the fast path must decline instead of ignoring it.
    [Fact]
    public void Disallow_UnmappedAttribute_Declined()
    {
        var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var doc = Encoding.UTF8.GetBytes("<OptionsAttrModel Y=\"u\" X=\"v\"><A>3</A></OptionsAttrModel>");
        Assert.False(new OptionsAttrContext(options).TryDeserialize(typeof(OptionsAttrModel), doc, out _));
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<OptionsAttrModel>(new MemoryStream(doc), options));
        Assert.Contains("Unmapped XML member", ex.Message);
    }

    // Oracle rows R11/R12: under Disallow the context declines wholesale; the reflection fallback still returns the correct value.
    [Fact]
    public void Disallow_MappedOnly_StillReadsCorrectly()
    {
        var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var doc = Encoding.UTF8.GetBytes("<OptionsAttrModel X=\"v\"><A>3</A></OptionsAttrModel>");
        Assert.False(new OptionsAttrContext(options).TryDeserialize(typeof(OptionsAttrModel), doc, out _));
        var m = S.Deserialize<OptionsAttrModel>(new MemoryStream(doc), options)!;
        Assert.Equal(3, m.A);
        Assert.Equal("v", m.X);
    }

    // Boundary rows (review P3): the gate uses a strict >, so a document exactly at the limit still engages,
    // matching reflection's exact-limit EOF semantics.
    [Fact]
    public void MaxCharactersInDocument_ExactLimit_NotOverDeclared()
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = Xml.Length };
        Assert.True(new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v));
        var m = (OptionsFallbackModel)v!;
        Assert.Equal("x", m.Name);
        Assert.Equal(3, m.Count);
    }

    // Multibyte boundary: byte length exceeds the limit while character count does not. The gate over-declines,
    // and the reflection fallback counts characters exactly, so the observable result still matches.
    [Fact]
    public void MultibyteBytesOverLimitCharacters_FallbackReturnsCorrectValue()
    {
        string docStr = "<OptionsFallbackModel><Name>\u00e9\u00e9</Name><Count>3</Count></OptionsFallbackModel>";
        var doc = Encoding.UTF8.GetBytes(docStr);
        Assert.True(doc.Length > docStr.Length, "fixture must have bytes over characters");
        var options = new XmlSerializerOptions { MaxCharactersInDocument = docStr.Length };
        Assert.False(new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), doc, out _));
        var m = S.Deserialize<OptionsFallbackModel>(new MemoryStream(doc), options)!;
        Assert.Equal("\u00e9\u00e9", m.Name);
        Assert.Equal(3, m.Count);
    }

    // A limit above int.MaxValue compares safely and keeps the fast path engaged for any realistic document.
    [Fact]
    public void MaxCharactersInDocument_AboveIntMax_StillFastPath()
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = int.MaxValue + 1L };
        Assert.True(new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v));
        Assert.Equal("x", ((OptionsFallbackModel)v!).Name);
    }

    // The emitted routes carry no depth tracking: any configured MaxDepth declines so reflection
    // enforces its own limit (the bypass was reproduced with a two-level graph before the gate).
    [Fact]
    public void NonDefaultMaxDepth_BothRoutesDecline_AndPublicRouteMatchesReflection()
    {
        var model = new DepthOuter { Inner = new DepthInner { Value = "x" } };
        byte[] deepWire = S.SerializeToUtf8Bytes(model, new XmlSerializerOptions());

        var gate = new DepthOuterContext(new XmlSerializerOptions { MaxDepth = 2 });
        Assert.False(gate.TrySerialize(typeof(DepthOuter), model, out _));
        Assert.False(gate.TryDeserialize(typeof(DepthOuter), deepWire, out _));

        // Public routes fall back to reflection, whose diagnostics surface unchanged.
        var pub = new DepthOuterContext(new XmlSerializerOptions { MaxDepth = 2 });
        var writeViaCtx = Xunit.Record.Exception(() => S.SerializeToUtf8Bytes(model, pub));
        var writeViaRef = Xunit.Record.Exception(() => S.SerializeToUtf8Bytes(model, new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.NotNull(writeViaCtx);
        Assert.Equal(writeViaRef!.Message, writeViaCtx.Message);
        Assert.IsType(writeViaRef.GetType(), writeViaCtx);

        var readViaCtx = Xunit.Record.Exception(() => S.Deserialize<DepthOuter>(deepWire, pub));
        var readViaRef = Xunit.Record.Exception(() => S.Deserialize<DepthOuter>(deepWire, new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.NotNull(readViaCtx);
        Assert.Equal(readViaRef!.Message, readViaCtx.Message);
        Assert.IsType(readViaRef.GetType(), readViaCtx);
    }

    // Pins the gate literal to the library default: at MaxDepth 64 both routes stay fast and byte-exact.
    [Fact]
    public void DefaultMaxDepth_KeepsBothRoutesFast()
    {
        var model = new DepthOuter { Inner = new DepthInner { Value = "x" } };
        Assert.Equal(64, new XmlSerializerOptions().MaxDepth);
        byte[] wire = S.SerializeToUtf8Bytes(model, new XmlSerializerOptions());
        var ctx = new DepthOuterContext(new XmlSerializerOptions());
        Assert.True(ctx.TrySerialize(typeof(DepthOuter), model, out var bytes));
        Assert.Equal(wire, bytes);
        Assert.True(ctx.TryDeserialize(typeof(DepthOuter), wire, out _));
    }
    [Fact]
    public void SubclassInstance_Declines_AndEveryRouteMatchesReflectionThrow()
    {
        var derived = new WriteDerivedModel { B = "b", D = "d" };
        WriteBaseModel upcast = derived;

        // The generated gate declines instead of emitting truncated base-view bytes.
        var ctx = new WriteBaseContext(new XmlSerializerOptions());
        Assert.False(ctx.TrySerialize(typeof(WriteBaseModel), derived, out var fastBytes));
        Assert.Null(fastBytes);

        // Every public context route and pure reflection throw identically (type and message).
        var viaGenericCtx = Xunit.Record.Exception(() => S.SerializeToUtf8Bytes(upcast, new WriteBaseContext(new XmlSerializerOptions())));
        var viaObjectCtx = Xunit.Record.Exception(() => S.SerializeToUtf8Bytes((object)upcast, typeof(WriteBaseModel), new WriteBaseContext(new XmlSerializerOptions())));
        var viaReflection = Xunit.Record.Exception(() => S.SerializeToUtf8Bytes((object)upcast, typeof(WriteBaseModel), new XmlSerializerOptions()));
        Assert.NotNull(viaGenericCtx);
        Assert.NotNull(viaObjectCtx);
        Assert.NotNull(viaReflection);
        Assert.Equal("Polymorphism requires an explicit converter (not implicit type truncation).", viaReflection!.Message);
        Assert.IsType<NotSupportedException>(viaReflection);
        Assert.Equal(viaReflection.Message, viaGenericCtx!.Message);
        Assert.Equal(viaReflection.GetType(), viaGenericCtx.GetType());
        Assert.Equal(viaReflection.Message, viaObjectCtx!.Message);
        Assert.Equal(viaReflection.GetType(), viaObjectCtx.GetType());
    }

    [Fact]
    public void ModelHidingGetType_SubclassStillDeclines_AndRoutesMatchReflection()
    {
        var derived = new HidingDerivedModel { B = "b", D = "d" };
        HidingBaseModel upcast = derived;

        var ctx = new HidingBaseContext(new XmlSerializerOptions());
        Assert.False(ctx.TrySerialize(typeof(HidingBaseModel), derived, out var fastBytes));
        Assert.Null(fastBytes);

        // Exact instances stay fast even with the hidden member present: the emitted guard casts to
        // System.Object, whose nonvirtual GetType can never be intercepted by the hidden member.
        var exact = new HidingBaseModel { B = "b" };
        byte[] wire = S.SerializeToUtf8Bytes(exact, new XmlSerializerOptions());
        Assert.True(ctx.TrySerialize(typeof(HidingBaseModel), exact, out var exactBytes));
        Assert.Equal(wire, exactBytes);

        // The subclass instance throws identically on every public route (hidden member must not intercept).
        var viaGenericCtx = Xunit.Record.Exception(() => S.SerializeToUtf8Bytes(upcast, new HidingBaseContext(new XmlSerializerOptions())));
        var viaReflection = Xunit.Record.Exception(() => S.SerializeToUtf8Bytes((object)upcast, typeof(HidingBaseModel), new XmlSerializerOptions()));
        Assert.NotNull(viaGenericCtx);
        Assert.NotNull(viaReflection);
        Assert.IsType<NotSupportedException>(viaReflection);
        Assert.Equal("Polymorphism requires an explicit converter (not implicit type truncation).", viaReflection!.Message);
        Assert.Equal(viaReflection.Message, viaGenericCtx!.Message);
        Assert.Equal(viaReflection.GetType(), viaGenericCtx.GetType());
    }

    [Fact]
    public void ExactInstance_StillFastAndByteParity()
    {
        // The identity guard must not affect exact-runtime-type instances: control stays fast and byte-exact.
        var model = new WriteBaseModel { B = "b" };
        byte[] wire = S.SerializeToUtf8Bytes(model, new XmlSerializerOptions());
        var ctx = new WriteBaseContext(new XmlSerializerOptions());
        Assert.True(ctx.TrySerialize(typeof(WriteBaseModel), model, out var bytes));
        Assert.Equal(wire, bytes);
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
