using System.IO.Pipelines;
using System.Text.Xml.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace System.Text.Xml.Tests.PolymorphismModels
{
    [XmlDerivedType(typeof(DirectDerived<>), "direct")]
    [XmlDerivedType(typeof(MultiLevelGrandChild<>), "grand")]
    public abstract class OpenGenBase<T>
    {
        public string Tag { get; set; } = string.Empty;
    }

    public sealed class DirectDerived<T> : OpenGenBase<T>
    {
        public T? Payload { get; set; }
    }

    public abstract class MultiLevelMid<T> : OpenGenBase<T>
    {
        public int Level { get; set; }
    }

    public sealed class MultiLevelGrandChild<T> : MultiLevelMid<T>
    {
        public T? Value { get; set; }
    }

    [XmlDerivedType(typeof(SwappedPair<,>), "swapped")]
    [XmlDerivedType(typeof(FixedRightPair<>), "fixedRight")]
    public abstract class PairBase<TLeft, TRight>
    {
        public string Label { get; set; } = string.Empty;
    }

    public sealed class SwappedPair<TU, TV> : PairBase<TV, TU>
    {
        public TU? First { get; set; }
        public TV? Second { get; set; }
    }

    public sealed class FixedRightPair<T> : PairBase<T, int>
    {
        public T? Item { get; set; }
    }

    [XmlDerivedType(typeof(ListPayload<>), "list")]
    public abstract class NestedListBase<TContainer>
    {
        public string Name { get; set; } = string.Empty;
    }

    public sealed class ListPayload<T> : NestedListBase<List<T>>
    {
        public T? Head { get; set; }
    }

    [XmlDerivedType(typeof(ArrayPayload<>), "arr")]
    public abstract class NestedArrayBase<TContainer>
    {
        public string Name { get; set; } = string.Empty;
    }

    public sealed class ArrayPayload<T> : NestedArrayBase<T[]>
    {
        public T? First { get; set; }
    }

    [XmlDerivedType(typeof(StructConstrainedDerived<>), "structVal")]
    public abstract class ConstrainedBase<T>
    {
        public string Kind { get; set; } = string.Empty;
    }

    public sealed class StructConstrainedDerived<T> : ConstrainedBase<T> where T : struct
    {
        public T Number { get; set; }
    }

    [XmlDerivedType(typeof(InterfaceImpl<>), "impl")]
    public interface IOpenGenContract<T>
    {
        T? Data { get; set; }
    }

    public sealed class InterfaceImpl<T> : IOpenGenContract<T>
    {
        public T? Data { get; set; }
    }

    [XmlInclude(typeof(IncludeGenericDerived<>))]
    public abstract class IncludeOpenGenBase<T>
    {
        public string Title { get; set; } = string.Empty;
    }

    public sealed class IncludeGenericDerived<T> : IncludeOpenGenBase<T>
    {
        public T? Content { get; set; }
    }

    // Negative / invalid reflection models
    [XmlPolymorphic(InferClosedTypePolymorphism = true)]
    public class NonClosedOptInBase
    {
        public string Name { get; set; } = string.Empty;
    }

    [XmlDerivedType(typeof(UnboundExtraParam<,>), "unbound")]
    public abstract class UnboundBase<T>;

    public sealed class UnboundExtraParam<T, TExtra> : UnboundBase<T>
    {
        public T? A { get; set; }
        public TExtra? B { get; set; }
    }

    [XmlDerivedType(typeof(DirectDerived<>), "badNonGen")]
    public abstract class NonGenericWithOpenDerived;

    public sealed class DualBox<T>
    {
        public T? Inner { get; set; }
    }

    [XmlDerivedType(typeof(AmbiguousDualImpl<>), "ambig")]
    public interface IDualContract<T>;

    public sealed class AmbiguousDualImpl<T> : IDualContract<T>, IDualContract<DualBox<T>>
    {
        public T? Value { get; set; }
    }

    public sealed class UnregisteredDerived<T> : OpenGenBase<T>
    {
        public T? Secret { get; set; }
    }

    // 8. Review-hardening models: self-registered open generic, base [XmlRoot], variant interface, constraints
    [XmlDerivedType(typeof(SelfRegisteredBase<>), "self")]
    public class SelfRegisteredBase<T>
    {
        public T? Value { get; set; }
    }

    [XmlRoot("CustomBaseRoot")]
    [XmlDerivedType(typeof(RootBaseDerivedA<>))]
    [XmlDerivedType(typeof(RootBaseDerivedB<>))]
    public abstract class CustomRootPolyBase<T>
    {
        public T? Payload { get; set; }
    }

    public sealed class RootBaseDerivedA<T> : CustomRootPolyBase<T>
    {
        public int ExtraA { get; set; }
    }

    public sealed class RootBaseDerivedB<T> : CustomRootPolyBase<T>
    {
        public string ExtraB { get; set; } = string.Empty;
    }

    [XmlDerivedType(typeof(StringProducer), "str")]
    public interface IVariantProducer<out T>
    {
        T? Item { get; }
    }

    public sealed class StringProducer : IVariantProducer<string>
    {
        public string? Item { get; set; }
    }

    [XmlDerivedType(typeof(ComparableSub<>), "cmp")]
    public abstract class ComparableBase<T>;

    public sealed class ComparableSub<T> : ComparableBase<T> where T : IComparable<T>
    {
        public T? Value { get; set; }
    }

    [XmlDerivedType(typeof(UnmanagedSub<>), "unm")]
    public abstract class UnmanagedBase<T>;

    public sealed class UnmanagedSub<T> : UnmanagedBase<T> where T : unmanaged
    {
        public T Value { get; set; }
    }

    [XmlDerivedType(typeof(NotNullSub<>), "nn")]
    public abstract class NotNullBase<T>;

    public sealed class NotNullSub<T> : NotNullBase<T> where T : notnull
    {
        public T? Value { get; set; }
    }

    [XmlDerivedType(typeof(ArrayConstraintSub<,>), "arrC")]
    public abstract class ArrayConstraintBase<TList, TElem>;

    public sealed class ArrayConstraintSub<TList, TElem> : ArrayConstraintBase<TList, TElem> where TList : IEnumerable<TElem[]>
    {
        public int Count { get; set; }
    }

    public static class ConstraintFamily<T>
    {
        public interface ITag<TItem> { }
        public interface IKey<TKey> { }
    }

    public sealed class NestedTag : ConstraintFamily<NestedTag>.ITag<NestedTag>, ConstraintFamily<NestedTag>.IKey<int> { }

    [XmlDerivedType(typeof(NestedConstraintSub<>), "nestedC")]
    public abstract class NestedConstraintBase<T>;

    public sealed class NestedConstraintSub<T> : NestedConstraintBase<T>
        where T : ConstraintFamily<T>.ITag<T>, ConstraintFamily<T>.IKey<int>
    {
        public int Count { get; set; }
    }

    public sealed class NoDefaultCtorClass
    {
        public NoDefaultCtorClass(int x) { X = x; }
        public int X { get; }
    }

    [XmlDerivedType(typeof(NewConstraintSub<>), "newC")]
    public abstract class NewConstraintBase<T>;

    public sealed class NewConstraintSub<T> : NewConstraintBase<T> where T : new()
    {
        public int Marker { get; set; }
    }

    [XmlSerializable(typeof(OpenGenBase<int>), TypeInfoPropertyName = "OpenGenIntBase")]
    [XmlSerializable(typeof(OpenGenBase<string>), TypeInfoPropertyName = "OpenGenStringBase")]
    [XmlSerializable(typeof(PairBase<string, int>), TypeInfoPropertyName = "PairStringIntBase")]
    [XmlSerializable(typeof(NestedListBase<List<int>>), TypeInfoPropertyName = "NestedListIntBase")]
    [XmlSerializable(typeof(NestedArrayBase<int[]>), TypeInfoPropertyName = "NestedArrayIntBase")]
    [XmlSerializable(typeof(ConstrainedBase<int>), TypeInfoPropertyName = "ConstrainedIntBase")]
    [XmlSerializable(typeof(IOpenGenContract<int>), TypeInfoPropertyName = "OpenGenInterfaceInt")]
    [XmlSerializable(typeof(IncludeOpenGenBase<int>), TypeInfoPropertyName = "IncludeGenIntBase")]
    [XmlSerializable(typeof(CustomRootPolyBase<int>), TypeInfoPropertyName = "CustomRootPolyIntBase")]
    [XmlSerializable(typeof(IVariantProducer<object>), TypeInfoPropertyName = "VariantProducerObject")]
    [XmlSerializable(typeof(ComparableBase<int>), TypeInfoPropertyName = "ComparableIntBase")]
    [XmlSerializable(typeof(UnmanagedBase<int>), TypeInfoPropertyName = "UnmanagedIntBase")]
    [XmlSerializable(typeof(NotNullBase<int>), TypeInfoPropertyName = "NotNullIntBase")]
    [XmlSerializable(typeof(NotNullBase<string>), TypeInfoPropertyName = "NotNullStringBase")]
    [XmlSerializable(typeof(ArrayConstraintBase<List<int[]>, int>), TypeInfoPropertyName = "ArrayConstraintIntBase")]
    [XmlSerializable(typeof(NestedConstraintBase<NestedTag>), TypeInfoPropertyName = "NestedConstraintTagBase")]
    public partial class OpenGenericPolyContext : XmlSerializerContext;
}

namespace System.Text.Xml.Tests
{
    using System.Text.Xml.Tests.PolymorphismModels;

    public sealed class PolymorphismClosedHierarchyTests
    {
        [Fact]
        public void OpenGenericDerivedTypes_Direct_Reordered_PartiallyConcrete_Nested_Array_Interface_And_XmlInclude_AgreeBetweenReflectionAndGenerator()
        {
            var context = OpenGenericPolyContext.Default;

            // 1. Direct binding + multi-level generic inheritance
            OpenGenBase<int> direct = new DirectDerived<int> { Tag = "d1", Payload = 42 };
            string reflDirect = XmlSerializer.Serialize(direct);
            string genDirect = XmlSerializer.Serialize(direct, context);
            Assert.Equal(reflDirect, genDirect);
            var backDirectRefl = Assert.IsType<DirectDerived<int>>(XmlSerializer.Deserialize<OpenGenBase<int>>(reflDirect));
            var backDirectGen = Assert.IsType<DirectDerived<int>>(XmlSerializer.Deserialize<OpenGenBase<int>>(genDirect, context));
            Assert.Equal(42, backDirectRefl.Payload);
            Assert.Equal(42, backDirectGen.Payload);

            OpenGenBase<string> grand = new MultiLevelGrandChild<string> { Tag = "g1", Level = 3, Value = "hi" };
            string reflGrand = XmlSerializer.Serialize(grand);
            string genGrand = XmlSerializer.Serialize(grand, context);
            Assert.Equal(reflGrand, genGrand);
            var backGrand = Assert.IsType<MultiLevelGrandChild<string>>(XmlSerializer.Deserialize<OpenGenBase<string>>(genGrand, context));
            Assert.Equal(3, backGrand.Level);
            Assert.Equal("hi", backGrand.Value);

            // 2. Reordered parameters + partially concrete parameters on PairBase<string, int>
            PairBase<string, int> swapped = new SwappedPair<int, string> { Label = "sw", First = 7, Second = "seven" };
            string reflSwapped = XmlSerializer.Serialize(swapped);
            string genSwapped = XmlSerializer.Serialize(swapped, context);
            Assert.Equal(reflSwapped, genSwapped);
            var backSwapped = Assert.IsType<SwappedPair<int, string>>(XmlSerializer.Deserialize<PairBase<string, int>>(genSwapped, context));
            Assert.Equal(7, backSwapped.First);
            Assert.Equal("seven", backSwapped.Second);

            PairBase<string, int> fixedRight = new FixedRightPair<string> { Label = "fr", Item = "ok" };
            string reflFixed = XmlSerializer.Serialize(fixedRight);
            string genFixed = XmlSerializer.Serialize(fixedRight, context);
            Assert.Equal(reflFixed, genFixed);
            var backFixed = Assert.IsType<FixedRightPair<string>>(XmlSerializer.Deserialize<PairBase<string, int>>(genFixed, context));
            Assert.Equal("ok", backFixed.Item);

            // 3. Nested generic argument (List<T>) and array argument (T[])
            NestedListBase<List<int>> listObj = new ListPayload<int> { Name = "nl", Head = 99 };
            Assert.Equal(XmlSerializer.Serialize(listObj), XmlSerializer.Serialize(listObj, context));
            var listBack = Assert.IsType<ListPayload<int>>(XmlSerializer.Deserialize<NestedListBase<List<int>>>(XmlSerializer.Serialize(listObj, context), context));
            Assert.Equal(99, listBack.Head);

            NestedArrayBase<int[]> arrObj = new ArrayPayload<int> { Name = "na", First = 123 };
            Assert.Equal(XmlSerializer.Serialize(arrObj), XmlSerializer.Serialize(arrObj, context));
            var arrBack = Assert.IsType<ArrayPayload<int>>(XmlSerializer.Deserialize<NestedArrayBase<int[]>>(XmlSerializer.Serialize(arrObj, context), context));
            Assert.Equal(123, arrBack.First);

            // 4. Generic constraint satisfied (where T : struct with int)
            ConstrainedBase<int> constrained = new StructConstrainedDerived<int> { Kind = "num", Number = 55 };
            Assert.Equal(XmlSerializer.Serialize(constrained), XmlSerializer.Serialize(constrained, context));
            var constrainedBack = Assert.IsType<StructConstrainedDerived<int>>(XmlSerializer.Deserialize<ConstrainedBase<int>>(XmlSerializer.Serialize(constrained, context), context));
            Assert.Equal(55, constrainedBack.Number);

            // 5. Generic interface base
            IOpenGenContract<int> ifaceVal = new InterfaceImpl<int> { Data = 88 };
            string reflIface = XmlSerializer.Serialize(ifaceVal);
            string genIface = XmlSerializer.Serialize(ifaceVal, context);
            Assert.Equal(reflIface, genIface);
            var ifaceBack = Assert.IsType<InterfaceImpl<int>>(XmlSerializer.Deserialize<IOpenGenContract<int>>(genIface, context));
            Assert.Equal(88, ifaceBack.Data);

            // 6. Existing [XmlInclude(typeof(IncludeGenericDerived<>))] binds open generics too
            IncludeOpenGenBase<int> incVal = new IncludeGenericDerived<int> { Title = "inc", Content = 11 };
            string reflInc = XmlSerializer.Serialize(incVal);
            string genInc = XmlSerializer.Serialize(incVal, context);
            Assert.Equal(reflInc, genInc);
            Assert.Contains("IncludeGenericDerived", genInc, StringComparison.Ordinal);
            var incBack = Assert.IsType<IncludeGenericDerived<int>>(XmlSerializer.Deserialize<IncludeOpenGenBase<int>>(genInc, context));
            Assert.Equal(11, incBack.Content);

            // 7. Unknown runtime derived type is rejected by both reflection and generator
            OpenGenBase<int> unregistered = new UnregisteredDerived<int> { Tag = "bad", Secret = 1 };
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(unregistered));
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(unregistered, context));
        }

        [Fact]
        public async Task OpenGenericDerivedTypes_AsyncStreamAndPipe_AndXsiTypeMode_RoundTrip()
        {
            var xsiOptions = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
            var xsiContext = new OpenGenericPolyContext(xsiOptions);

            OpenGenBase<int> original = new DirectDerived<int> { Tag = "async", Payload = 321 };

            // Async Stream
            using var ms = new MemoryStream();
            await XmlSerializer.SerializeAsync(ms, original, xsiContext);
            ms.Position = 0;
            var fromStream = Assert.IsType<DirectDerived<int>>(await XmlSerializer.DeserializeAsync<OpenGenBase<int>>(ms, xsiContext));
            Assert.Equal(321, fromStream.Payload);

            // Async PipeWriter / PipeReader
            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, original, xsiContext);
            await pipe.Writer.CompleteAsync();
            var fromPipe = Assert.IsType<DirectDerived<int>>(await XmlSerializer.DeserializeAsync<OpenGenBase<int>>(pipe.Reader, xsiContext));
            await pipe.Reader.CompleteAsync();
            Assert.Equal(321, fromPipe.Payload);
        }

        [Fact]
        public void OpenGenericDerivedTypes_InvalidBindingsAndNonClosedOptIn_ThrowInvalidOperationException_InReflection()
        {
            // Non-closed type opting into InferClosedTypePolymorphism = true
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(new NonClosedOptInBase { Name = "x" }));

            // Generic constraint violation (where T : struct with string)
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize<ConstrainedBase<string>>(null!));

            // Ground-type mismatch (FixedRightPair<T> : PairBase<T, int> on PairBase<int, string>)
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize<PairBase<int, string>>(null!));

            // Unbound type parameter (UnboundExtraParam<T, TExtra> : UnboundBase<T>)
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize<UnboundBase<int>>(null!));

            // Non-generic base with open generic derived type
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize<NonGenericWithOpenDerived>(null!));

            // Ambiguous interface binding (AmbiguousDualImpl<T> : IDualContract<T>, IDualContract<DualBox<T>> on IDualContract<DualBox<int>>)
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize<IDualContract<DualBox<int>>>(null!));

            // Self-registered open generic must fail cleanly (no StackOverflowException)
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(new SelfRegisteredBase<int> { Value = 1 }));

            // Nullable<int> violates interface (IComparable<T>), unmanaged, and notnull constraints; class without public parameterless ctor violates new()
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize<ComparableBase<int?>>(null!));
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize<UnmanagedBase<int?>>(null!));
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize<NotNullBase<int?>>(null!));
            Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize<NewConstraintBase<NoDefaultCtorClass>>(null!));
        }

        [Fact]
        public void BaseXmlRoot_VariantInterface_And_ExtendedGenericConstraints_AgreeBetweenReflectionAndGenerator()
        {
            var context = OpenGenericPolyContext.Default;

            // 1. Base [XmlRoot] is NOT inherited as derived discriminator token
            CustomRootPolyBase<int> a = new RootBaseDerivedA<int> { Payload = 10, ExtraA = 20 };
            CustomRootPolyBase<int> b = new RootBaseDerivedB<int> { Payload = 30, ExtraB = "hi" };
            string reflA = XmlSerializer.Serialize(a);
            string genA = XmlSerializer.Serialize(a, context);
            Assert.Equal(reflA, genA);
            Assert.Contains("CustomBaseRoot", genA, StringComparison.Ordinal);
            Assert.Contains("RootBaseDerivedA", genA, StringComparison.Ordinal);
            Assert.Equal(20, Assert.IsType<RootBaseDerivedA<int>>(XmlSerializer.Deserialize<CustomRootPolyBase<int>>(genA, context)).ExtraA);

            string reflB = XmlSerializer.Serialize(b);
            string genB = XmlSerializer.Serialize(b, context);
            Assert.Equal(reflB, genB);
            Assert.Contains("RootBaseDerivedB", genB, StringComparison.Ordinal);
            Assert.Equal("hi", Assert.IsType<RootBaseDerivedB<int>>(XmlSerializer.Deserialize<CustomRootPolyBase<int>>(genB, context)).ExtraB);

            // 2. Covariant generic interface base with concrete implementer
            IVariantProducer<object> prod = new StringProducer { Item = "covariant" };
            string reflProd = XmlSerializer.Serialize(prod);
            string genProd = XmlSerializer.Serialize(prod, context);
            Assert.Equal(reflProd, genProd);
            Assert.Equal("covariant", Assert.IsType<StringProducer>(XmlSerializer.Deserialize<IVariantProducer<object>>(genProd, context)).Item);

            // 3. Self-referential IComparable<T>, unmanaged, notnull, and array-in-constraint
            ComparableBase<int> cmp = new ComparableSub<int> { Value = 7 };
            Assert.Equal(XmlSerializer.Serialize(cmp), XmlSerializer.Serialize(cmp, context));
            Assert.Equal(7, Assert.IsType<ComparableSub<int>>(XmlSerializer.Deserialize<ComparableBase<int>>(XmlSerializer.Serialize(cmp, context), context)).Value);

            UnmanagedBase<int> unm = new UnmanagedSub<int> { Value = 9 };
            Assert.Equal(XmlSerializer.Serialize(unm), XmlSerializer.Serialize(unm, context));
            Assert.Equal(9, Assert.IsType<UnmanagedSub<int>>(XmlSerializer.Deserialize<UnmanagedBase<int>>(XmlSerializer.Serialize(unm, context), context)).Value);

            NotNullBase<int> nnInt = new NotNullSub<int> { Value = 11 };
            Assert.Equal(XmlSerializer.Serialize(nnInt), XmlSerializer.Serialize(nnInt, context));
            NotNullBase<string> nnStr = new NotNullSub<string> { Value = "ok" };
            Assert.Equal(XmlSerializer.Serialize(nnStr), XmlSerializer.Serialize(nnStr, context));

            ArrayConstraintBase<List<int[]>, int> arrC = new ArrayConstraintSub<List<int[]>, int> { Count = 4 };
            Assert.Equal(XmlSerializer.Serialize(arrC), XmlSerializer.Serialize(arrC, context));
            Assert.Equal(4, Assert.IsType<ArrayConstraintSub<List<int[]>, int>>(XmlSerializer.Deserialize<ArrayConstraintBase<List<int[]>, int>>(XmlSerializer.Serialize(arrC, context), context)).Count);

            // Rebinding a nested constraint must preserve both substituted and fixed local arguments.
            NestedConstraintBase<NestedTag> nested = new NestedConstraintSub<NestedTag> { Count = 6 };
            string nestedXml = XmlSerializer.Serialize(nested, context);
            Assert.Equal(XmlSerializer.Serialize(nested), nestedXml);
            Assert.Equal(6, Assert.IsType<NestedConstraintSub<NestedTag>>(
                XmlSerializer.Deserialize<NestedConstraintBase<NestedTag>>(nestedXml, context)).Count);

            // 4. Unconstrained open generic derived type MUST still bind Nullable<int> in reflection
            OpenGenBase<int?> nullableUnconstrained = new DirectDerived<int?> { Tag = "n", Payload = 42 };
            string reflNullable = XmlSerializer.Serialize(nullableUnconstrained);
            var nullableBack = Assert.IsType<DirectDerived<int?>>(XmlSerializer.Deserialize<OpenGenBase<int?>>(reflNullable));
            Assert.Equal(42, nullableBack.Payload);
        }

        [Fact]
        public void SourceGenerator_RejectsSelfRegistration_ConstraintViolations_And_RuntimePolymorphicProhibitions()
        {
            // STXG009: self-registered open generic (must not StackOverflow)
            const string selfReg = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                [XmlDerivedType(typeof(SelfBase<>), "self")]
                public class SelfBase<T> { public T? V { get; set; } }

                [XmlSerializable(typeof(SelfBase<int>), TypeInfoPropertyName = "SelfInt")]
                public partial class SelfCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(selfReg), d => string.Equals(d.Id, "STXG009", StringComparison.Ordinal));

            // STXG009: Nullable<int> violating IComparable, unmanaged, and notnull
            const string nullableInterface = """
                using System;
                using System.Text.Xml.Serialization;
                namespace GenTest;

                [XmlDerivedType(typeof(CmpSub<>), "cmp")]
                public abstract class CmpBase<T>;
                public sealed class CmpSub<T> : CmpBase<T> where T : IComparable { public T? V { get; set; } }

                [XmlSerializable(typeof(CmpBase<int?>), TypeInfoPropertyName = "CmpNullable")]
                public partial class CmpCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(nullableInterface), d => string.Equals(d.Id, "STXG009", StringComparison.Ordinal));

            const string nullableUnmanaged = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                [XmlDerivedType(typeof(UnmSub<>), "unm")]
                public abstract class UnmBase<T>;
                public sealed class UnmSub<T> : UnmBase<T> where T : unmanaged { public T V { get; set; } }

                [XmlSerializable(typeof(UnmBase<int?>), TypeInfoPropertyName = "UnmNullable")]
                public partial class UnmCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(nullableUnmanaged), d => string.Equals(d.Id, "STXG009", StringComparison.Ordinal));

            const string nullableNotNull = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                [XmlDerivedType(typeof(NnSub<>), "nn")]
                public abstract class NnBase<T>;
                public sealed class NnSub<T> : NnBase<T> where T : notnull { public T? V { get; set; } }

                [XmlSerializable(typeof(NnBase<int?>), TypeInfoPropertyName = "NnNullable")]
                public partial class NnCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(nullableNotNull), d => string.Equals(d.Id, "STXG009", StringComparison.Ordinal));

            // STXG009: class without public parameterless constructor violating new()
            const string noCtorClass = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                public sealed class NoCtor { public NoCtor(int x) { X = x; } public int X { get; } }
                [XmlDerivedType(typeof(NewSub<>), "n")]
                public abstract class NewBase<T>;
                public sealed class NewSub<T> : NewBase<T> where T : new() { public int M { get; set; } }

                [XmlSerializable(typeof(NewBase<NoCtor>), TypeInfoPropertyName = "NewNoCtor")]
                public partial class NewCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(noCtorClass), d => string.Equals(d.Id, "STXG009", StringComparison.Ordinal));

            // STXG002: derived type with parameterized constructor (rejected by WithDerivedTypes at runtime)
            const string derivedParamCtor = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                [XmlDerivedType(typeof(ParamDerived), "p")]
                public abstract class PlainBase;
                public sealed class ParamDerived : PlainBase { public ParamDerived(int x) { X = x; } public int X { get; } }

                [XmlSerializable(typeof(PlainBase))]
                public partial class ParamDerivedCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(derivedParamCtor), d => string.Equals(d.Id, "STXG002", StringComparison.Ordinal));

            // STXG002: non-polymorphic abstract derived type registered alongside a concrete derived type
            const string strayAbstractDerived = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                [XmlDerivedType(typeof(ConcreteLeaf), "leaf")]
                [XmlDerivedType(typeof(EmptyAbstractDerived), "abs")]
                public abstract class MixedBase;
                public sealed class ConcreteLeaf : MixedBase { public int A { get; set; } }
                public abstract class EmptyAbstractDerived : MixedBase { public int B { get; set; } }

                [XmlSerializable(typeof(MixedBase))]
                public partial class StrayAbstractCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(strayAbstractDerived), d => string.Equals(d.Id, "STXG002", StringComparison.Ordinal));

            // STXG002: mapped discriminator attribute collision
            const string discriminatorCollision = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                [XmlDerivedType(typeof(CollidingDerived), "c")]
                public abstract class DiscBase;
                public sealed class CollidingDerived : DiscBase
                {
                    [XmlAttribute("type", Namespace = "urn:system-text-xml:polymorphism:v1")]
                    public string? Kind { get; set; }
                }

                [XmlSerializable(typeof(DiscBase))]
                public partial class DiscCollisionCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(discriminatorCollision), d => string.Equals(d.Id, "STXG002", StringComparison.Ordinal));

            // STXG003: reserved __xmlInfo0Create member collision on polymorphic context
            const string reservedHelperCollision = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                [XmlDerivedType(typeof(ResChild), "c")]
                public abstract class ResBase;
                public sealed class ResChild : ResBase { public int A { get; set; } }

                [XmlSerializable(typeof(ResBase))]
                public partial class ReservedMemberCtx : XmlSerializerContext
                {
                    private static void __xmlInfo0Create() { }
                }
                """;
            Assert.Contains(RunGenerator(reservedHelperCollision), d => string.Equals(d.Id, "STXG003", StringComparison.Ordinal));
        }

        [Fact]
        public void SourceGenerator_ReportsSTXG007_And_STXG009_ForInvalidClosedOptInAndUnbindableOpenGenerics()
        {
            // STXG007: InferClosedTypePolymorphism = true on a non-closed type
            const string nonClosedSource = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                [XmlPolymorphic(InferClosedTypePolymorphism = true)]
                public class NotClosed { public int X { get; set; } }

                [XmlSerializable(typeof(NotClosed))]
                public partial class BadClosedCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(nonClosedSource), d => string.Equals(d.Id, "STXG007", StringComparison.Ordinal));

            // STXG009: constraint violation (where T : struct with string)
            const string constraintViolation = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                [XmlDerivedType(typeof(StructSub<>), "sub")]
                public abstract class BaseC<T>;
                public sealed class StructSub<T> : BaseC<T> where T : struct { public T V { get; set; } }

                [XmlSerializable(typeof(BaseC<string>), TypeInfoPropertyName = "BaseCString")]
                public partial class BadConstraintCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(constraintViolation), d => string.Equals(d.Id, "STXG009", StringComparison.Ordinal));

            // STXG009: unbound extra parameter
            const string unboundParam = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                [XmlDerivedType(typeof(ExtraSub<,>), "sub")]
                public abstract class BaseU<T>;
                public sealed class ExtraSub<T, U> : BaseU<T> { public T? A { get; set; } public U? B { get; set; } }

                [XmlSerializable(typeof(BaseU<int>), TypeInfoPropertyName = "BaseUInt")]
                public partial class BadUnboundCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(unboundParam), d => string.Equals(d.Id, "STXG009", StringComparison.Ordinal));

            // STXG009: ambiguous interface match
            const string ambiguousIface = """
                using System.Text.Xml.Serialization;
                namespace GenTest;

                public sealed class Box<T> { public T? Inner { get; set; } }

                [XmlDerivedType(typeof(DualImpl<>), "dual")]
                public interface IDual<T>;
                public sealed class DualImpl<T> : IDual<T>, IDual<Box<T>> { public T? Val { get; set; } }

                [XmlSerializable(typeof(IDual<Box<int>>), TypeInfoPropertyName = "DualBoxInt")]
                public partial class BadAmbigCtx : XmlSerializerContext;
                """;
            Assert.Contains(RunGenerator(ambiguousIface), d => string.Equals(d.Id, "STXG009", StringComparison.Ordinal));
        }

        private static IReadOnlyList<Diagnostic> RunGenerator(string source)
        {
            var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions);
            var references = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
                .Select(a => MetadataReference.CreateFromFile(a.Location))
                .Cast<MetadataReference>()
                .ToList();
            var compilation = CSharpCompilation.Create(
                "PolymorphismGeneratorTest",
                [tree],
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var generator = new System.Text.Xml.SourceGeneration.XmlSerializerGenerator();
            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: [generator.AsSourceGenerator()],
                parseOptions: parseOptions);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var genDiagnostics);
            return genDiagnostics;
        }
    }
}
