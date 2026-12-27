using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Serialization.Tests;

public sealed class ConcurrentChildDto
{
    [XmlAttribute("code")]
    public string? Code { get; set; }

    public int Id { get; set; }
    public string? Label { get; set; }
}

public sealed class ConcurrentParentDto
{
    public string? Title { get; set; }
    public ConcurrentChildDto? Primary { get; set; }
    public List<ConcurrentChildDto>? Items { get; set; }
}

public sealed class ConcurrentCyclicAlphaDto
{
    public string? Tag { get; set; }
    public ConcurrentCyclicBetaDto? Next { get; set; }
}

public sealed class ConcurrentCyclicBetaDto
{
    public int Code { get; set; }
    public ConcurrentCyclicAlphaDto? Back { get; set; }
}

public struct ConcurrentMetricStruct : IEquatable<ConcurrentMetricStruct>
{
    [XmlAttribute("unit")]
    public string? Unit { get; set; }

    public int Value { get; set; }
    public long Stamp { get; set; }

    public bool Equals(ConcurrentMetricStruct other) =>
        string.Equals(Unit, other.Unit, StringComparison.Ordinal) &&
        Value == other.Value &&
        Stamp == other.Stamp;

    public override bool Equals(object? obj) => obj is ConcurrentMetricStruct other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Unit, Value, Stamp);
}

public sealed class ConcurrentStructHostDto
{
    public ConcurrentMetricStruct Primary { get; set; }
    public ConcurrentMetricStruct? Optional { get; set; }
}

public sealed class ConcurrentCoreWriterDto
{
    [XmlAttribute("key")]
    public string? Key { get; set; }

    public string? Name { get; set; }
    public int Count { get; set; }
    public long Total { get; set; }
    public bool Active { get; set; }
    public decimal Amount { get; set; }
    public int[]? Numbers { get; set; }
}

[StructLayout(LayoutKind.Auto)]
public readonly struct ConcurrentBoxingFreeUnion : IEquatable<ConcurrentBoxingFreeUnion>
{
    private readonly byte _tag;
    private readonly int _intVal;
    private readonly string? _strVal;

    public ConcurrentBoxingFreeUnion(int value)
    {
        _tag = 1;
        _intVal = value;
        _strVal = null;
    }

    public ConcurrentBoxingFreeUnion(string value)
    {
        _tag = 2;
        _intVal = 0;
        _strVal = value;
    }

    public bool HasValue => _tag != 0;
    public Type? CaseType => _tag switch { 1 => typeof(int), 2 => typeof(string), _ => null };
    public object? Value => _tag switch { 1 => _intVal, 2 => _strVal, _ => null };

    public bool TryGetValue(out int value)
    {
        if (_tag == 1)
        {
            value = _intVal;
            return true;
        }
        value = default;
        return false;
    }

    public bool TryGetValue(out string value)
    {
        if (_tag == 2)
        {
            value = _strVal!;
            return true;
        }
        value = default!;
        return false;
    }

    public bool Equals(ConcurrentBoxingFreeUnion other) =>
        _tag == other._tag &&
        _intVal == other._intVal &&
        string.Equals(_strVal, other._strVal, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is ConcurrentBoxingFreeUnion other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(_tag, _intVal, _strVal);
}

internal sealed class ConcurrentUnionTestContext : XmlSerializerContext
{
    private readonly XmlTypeInfo _unionInfo = XmlTypeInfo.CreateUnion<ConcurrentBoxingFreeUnion>(
        "ConcurrentUnion",
        [
            new XmlUnionCaseInfo(typeof(int), "Num"),
            new XmlUnionCaseInfo(typeof(string), "Text"),
        ],
        static (t, v) =>
            t == typeof(int) ? new ConcurrentBoxingFreeUnion((int)v!) :
            new ConcurrentBoxingFreeUnion((string)v!),
        static u => (u.CaseType, u.Value),
        representation: XmlUnionRepresentation.Tagged);

    protected override XmlSerializerOptions? CreateGeneratedOptions() => null;

    public override XmlTypeInfo? GetTypeInfo(Type type) =>
        type == typeof(ConcurrentBoxingFreeUnion) ? _unionInfo : null;
}

public sealed class ConcurrentColdPublishChildDto
{
    [XmlAttribute("code")]
    public string? Code { get; set; }

    public int Value { get; set; }
}

public sealed class ConcurrentColdPublishDto
{
    public string? Name { get; set; }
    public ConcurrentColdPublishChildDto? Child { get; set; }
    public List<ConcurrentColdPublishChildDto>? Items { get; set; }
}

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(ConcurrentColdPublishDto))]
[XmlSerializable(typeof(ConcurrentColdPublishChildDto))]
public partial class ConcurrentColdPublishContext : XmlSerializerContext;

// Runs multi-threaded Barrier stress loops; serialized so barrier workers do not contend with
// timing-sensitive async tests on the shared runner.
[NonParallelizable]
public sealed class FastPathConcurrentCompilationTests
{
    private const int Iterations = 24;
    private static readonly int WorkerCount = Math.Clamp(Environment.ProcessorCount, 8, 12);

    private static XmlSerializerOptions CreateOptionsScopedFastOptions()
    {
        // UseCollectionPropertyNameAsItemName forces strict options-scoped FastReadPlan/FastWritePlan
        // instances per XmlSerializerOptions so every stress iteration begins from CompilationState == 0.
        var opts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        opts.MakeReadOnly();
        return opts;
    }

    [Test]
    public async Task ConcurrentFirstCompilation_ClassReadWriteAndParentChildPrecompile_NeverObservesNullDelegate()
    {
        var childSample = new ConcurrentChildDto { Code = "C-1", Id = 42, Label = "alpha & beta" };
        var parentSample = new ConcurrentParentDto
        {
            Title = "Root",
            Primary = childSample,
            Items =
            [
                new ConcurrentChildDto { Code = "I-1", Id = 1, Label = "one" },
                new ConcurrentChildDto { Code = "I-2", Id = 2, Label = "two" },
            ],
        };

        var baselineOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true, IgnoreReferenceCycles = true };
        baselineOpts.MakeReadOnly();
        byte[] expectedParent = XmlSerializer.SerializeToUtf8Bytes(parentSample, baselineOpts);
        byte[] expectedChild = XmlSerializer.SerializeToUtf8Bytes(childSample, baselineOpts);

        for (int iter = 0; iter < Iterations; iter++)
        {
            XmlSerializerOptions opts = CreateOptionsScopedFastOptions();

            ReflectionFastWrite.TryGetEligiblePlan(parentSample, typeof(ConcurrentParentDto), opts, rootInfo: null, out var parentWritePlan).ShouldBeTrue();
            ReflectionFastWrite.TryGetEligiblePlan(childSample, typeof(ConcurrentChildDto), opts, rootInfo: null, out var childWritePlan).ShouldBeTrue();
            ReflectionFastRead.TryGetEligiblePlan(typeof(ConcurrentParentDto), opts, rootInfo: null, out var parentReadPlan).ShouldBeTrue();
            ReflectionFastRead.TryGetEligiblePlan(typeof(ConcurrentChildDto), opts, rootInfo: null, out var childReadPlan).ShouldBeTrue();

            Volatile.Read(ref parentWritePlan!.CompilationState).ShouldBe(ReflectionFastWrite.CompilationUncompiled);
            Volatile.Read(ref childWritePlan!.CompilationState).ShouldBe(ReflectionFastWrite.CompilationUncompiled);
            Volatile.Read(ref parentReadPlan!.CompilationState).ShouldBe(ReflectionFastRead.CompilationUncompiled);
            Volatile.Read(ref childReadPlan!.CompilationState).ShouldBe(ReflectionFastRead.CompilationUncompiled);

            using var barrier = new Barrier(WorkerCount);
            var tasks = new Task[WorkerCount];
            for (int w = 0; w < WorkerCount; w++)
            {
                int workerIndex = w;
                tasks[w] = Task.Factory.StartNew(() =>
                {
                    barrier.SignalAndWait();
                    if ((workerIndex & 1) == 0)
                    {
                        for (int call = 0; call < 3; call++)
                        {
                            byte[] written = XmlSerializer.SerializeToUtf8Bytes(parentSample, opts);
                            written.ShouldBe(expectedParent);

                            ConcurrentParentDto? parsed = XmlSerializer.Deserialize<ConcurrentParentDto>(expectedParent.AsSpan(), opts);
                            parsed.ShouldNotBeNull();
                            parsed.Title.ShouldBe("Root");
                            parsed.Primary!.Id.ShouldBe(42);
                            parsed.Items!.Count.ShouldBe(2);
                        }

                        if (RuntimeFeature.IsDynamicCodeSupported)
                        {
                            parentWritePlan.CompiledBody.ShouldNotBeNull();
                            parentReadPlan.CompiledReader.ShouldNotBeNull();
                        }
                    }
                    else
                    {
                        for (int call = 0; call < 3; call++)
                        {
                            byte[] written = XmlSerializer.SerializeToUtf8Bytes(childSample, opts);
                            written.ShouldBe(expectedChild);

                            ConcurrentChildDto? parsed = XmlSerializer.Deserialize<ConcurrentChildDto>(expectedChild.AsSpan(), opts);
                            parsed.ShouldNotBeNull();
                            parsed.Code.ShouldBe("C-1");
                            parsed.Id.ShouldBe(42);
                            parsed.Label.ShouldBe("alpha & beta");
                        }

                        if (RuntimeFeature.IsDynamicCodeSupported)
                        {
                            childWritePlan.CompiledBody.ShouldNotBeNull();
                            childReadPlan.CompiledReader.ShouldNotBeNull();
                        }
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            await Task.WhenAll(tasks);

            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                parentWritePlan.CompiledBody.ShouldNotBeNull();
                childWritePlan.CompiledBody.ShouldNotBeNull();
                parentReadPlan.CompiledReader.ShouldNotBeNull();
                childReadPlan.CompiledReader.ShouldNotBeNull();
                Volatile.Read(ref parentWritePlan.CompilationState).ShouldBe(ReflectionFastWrite.CompilationCompleted);
                Volatile.Read(ref childWritePlan.CompilationState).ShouldBe(ReflectionFastWrite.CompilationCompleted);
                Volatile.Read(ref parentReadPlan.CompilationState).ShouldBe(ReflectionFastRead.CompilationCompleted);
                Volatile.Read(ref childReadPlan.CompilationState).ShouldBe(ReflectionFastRead.CompilationCompleted);
            }
        }
    }

    [Test]
    public async Task ConcurrentFirstCompilation_MutuallyRecursiveCyclicClassRead_NoDeadlockAndCompilesBothPlans()
    {
        var alphaSample = new ConcurrentCyclicAlphaDto
        {
            Tag = "A1",
            Next = new ConcurrentCyclicBetaDto
            {
                Code = 7,
                Back = new ConcurrentCyclicAlphaDto { Tag = "A2" },
            },
        };
        var betaSample = new ConcurrentCyclicBetaDto
        {
            Code = 9,
            Back = new ConcurrentCyclicAlphaDto
            {
                Tag = "A3",
                Next = new ConcurrentCyclicBetaDto { Code = 11 },
            },
        };

        var baselineOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        baselineOpts.MakeReadOnly();
        byte[] alphaXml = XmlSerializer.SerializeToUtf8Bytes(alphaSample, baselineOpts);
        byte[] betaXml = XmlSerializer.SerializeToUtf8Bytes(betaSample, baselineOpts);

        for (int iter = 0; iter < Iterations; iter++)
        {
            XmlSerializerOptions opts = CreateOptionsScopedFastOptions();

            ReflectionFastRead.TryGetEligiblePlan(typeof(ConcurrentCyclicAlphaDto), opts, rootInfo: null, out var alphaPlan).ShouldBeTrue();
            ReflectionFastRead.TryGetEligiblePlan(typeof(ConcurrentCyclicBetaDto), opts, rootInfo: null, out var betaPlan).ShouldBeTrue();

            Volatile.Read(ref alphaPlan!.CompilationState).ShouldBe(ReflectionFastRead.CompilationUncompiled);
            Volatile.Read(ref betaPlan!.CompilationState).ShouldBe(ReflectionFastRead.CompilationUncompiled);

            using var barrier = new Barrier(WorkerCount);
            var tasks = new Task[WorkerCount];
            for (int w = 0; w < WorkerCount; w++)
            {
                int workerIndex = w;
                tasks[w] = Task.Factory.StartNew(() =>
                {
                    barrier.SignalAndWait();
                    if ((workerIndex & 1) == 0)
                    {
                        for (int call = 0; call < 3; call++)
                        {
                            ConcurrentCyclicAlphaDto? parsed = XmlSerializer.Deserialize<ConcurrentCyclicAlphaDto>(alphaXml.AsSpan(), opts);
                            parsed.ShouldNotBeNull();
                            parsed.Tag.ShouldBe("A1");
                            parsed.Next!.Code.ShouldBe(7);
                            parsed.Next.Back!.Tag.ShouldBe("A2");
                        }

                        if (RuntimeFeature.IsDynamicCodeSupported)
                            alphaPlan.CompiledReader.ShouldNotBeNull();
                    }
                    else
                    {
                        for (int call = 0; call < 3; call++)
                        {
                            ConcurrentCyclicBetaDto? parsed = XmlSerializer.Deserialize<ConcurrentCyclicBetaDto>(betaXml.AsSpan(), opts);
                            parsed.ShouldNotBeNull();
                            parsed.Code.ShouldBe(9);
                            parsed.Back!.Tag.ShouldBe("A3");
                            parsed.Back.Next!.Code.ShouldBe(11);
                        }

                        if (RuntimeFeature.IsDynamicCodeSupported)
                            betaPlan.CompiledReader.ShouldNotBeNull();
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));

            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                alphaPlan.CompiledReader.ShouldNotBeNull();
                betaPlan.CompiledReader.ShouldNotBeNull();
                Volatile.Read(ref alphaPlan.CompilationState).ShouldBe(ReflectionFastRead.CompilationCompleted);
                Volatile.Read(ref betaPlan.CompilationState).ShouldBe(ReflectionFastRead.CompilationCompleted);
            }
        }
    }

    [Test]
    public async Task ConcurrentFirstCompilation_TypedStructNullableStructAndChildStruct_NeverObservesNullDelegate()
    {
        var metric = new ConcurrentMetricStruct { Unit = "ms", Value = 123, Stamp = 9876543210L };
        ConcurrentMetricStruct? nullableMetric = metric;
        ConcurrentMetricStruct? nullMetric = null;
        var host = new ConcurrentStructHostDto
        {
            Primary = metric,
            Optional = new ConcurrentMetricStruct { Unit = "us", Value = 456, Stamp = 55L },
        };

        var baselineOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true, IgnoreReferenceCycles = true };
        baselineOpts.MakeReadOnly();
        byte[] expectedMetric = XmlSerializer.SerializeToUtf8Bytes(metric, baselineOpts);
        byte[] expectedNullableMetric = XmlSerializer.SerializeToUtf8Bytes(nullableMetric, baselineOpts);
        byte[] expectedNullMetric = XmlSerializer.SerializeToUtf8Bytes(nullMetric, baselineOpts);
        byte[] expectedHost = XmlSerializer.SerializeToUtf8Bytes(host, baselineOpts);

        for (int iter = 0; iter < Iterations; iter++)
        {
            XmlSerializerOptions opts = CreateOptionsScopedFastOptions();

            ReflectionFastWrite.TryGetEligibleStructPlan(typeof(ConcurrentMetricStruct), typeof(ConcurrentMetricStruct), opts, rootInfo: null, out var structWritePlan).ShouldBeTrue();
            ReflectionFastRead.TryGetEligibleStructPlan(typeof(ConcurrentMetricStruct), typeof(ConcurrentMetricStruct), opts, rootInfo: null, out var structReadPlan).ShouldBeTrue();
            ReflectionFastWrite.TryGetEligiblePlan(host, typeof(ConcurrentStructHostDto), opts, rootInfo: null, out var hostWritePlan).ShouldBeTrue();
            ReflectionFastRead.TryGetEligiblePlan(typeof(ConcurrentStructHostDto), opts, rootInfo: null, out var hostReadPlan).ShouldBeTrue();

            Volatile.Read(ref structWritePlan!.StructCompilationState).ShouldBe(ReflectionFastWrite.CompilationUncompiled);
            Volatile.Read(ref structWritePlan.NullableStructCompilationState).ShouldBe(ReflectionFastWrite.CompilationUncompiled);
            Volatile.Read(ref structReadPlan!.TypedStructCompilationState).ShouldBe(ReflectionFastRead.CompilationUncompiled);
            Volatile.Read(ref structReadPlan.TypedNullableStructCompilationState).ShouldBe(ReflectionFastRead.CompilationUncompiled);
            Volatile.Read(ref hostWritePlan!.CompilationState).ShouldBe(ReflectionFastWrite.CompilationUncompiled);
            Volatile.Read(ref hostReadPlan!.CompilationState).ShouldBe(ReflectionFastRead.CompilationUncompiled);

            using var barrier = new Barrier(WorkerCount);
            var tasks = new Task[WorkerCount];
            for (int w = 0; w < WorkerCount; w++)
            {
                int lane = w % 3;
                tasks[w] = Task.Factory.StartNew(() =>
                {
                    barrier.SignalAndWait();
                    if (lane == 0)
                    {
                        for (int call = 0; call < 3; call++)
                        {
                            XmlSerializer.SerializeToUtf8Bytes(metric, opts).ShouldBe(expectedMetric);
                            XmlSerializer.Deserialize<ConcurrentMetricStruct>(expectedMetric.AsSpan(), opts).ShouldBe(metric);
                        }

                        if (RuntimeFeature.IsDynamicCodeSupported)
                        {
                            structWritePlan.CompiledStructRoot.ShouldNotBeNull();
                            structWritePlan.CompiledStructAttrs.ShouldNotBeNull();
                            structWritePlan.CompiledStructBody.ShouldNotBeNull();
                            structReadPlan.CompiledTypedStructReader.ShouldNotBeNull();
                        }
                    }
                    else if (lane == 1)
                    {
                        for (int call = 0; call < 3; call++)
                        {
                            XmlSerializer.SerializeToUtf8Bytes(nullableMetric, opts).ShouldBe(expectedNullableMetric);
                            XmlSerializer.SerializeToUtf8Bytes(nullMetric, opts).ShouldBe(expectedNullMetric);
                            XmlSerializer.Deserialize<ConcurrentMetricStruct?>(expectedNullableMetric.AsSpan(), opts).ShouldBe(metric);
                            XmlSerializer.Deserialize<ConcurrentMetricStruct?>(expectedNullMetric.AsSpan(), opts).ShouldBeNull();
                        }

                        if (RuntimeFeature.IsDynamicCodeSupported)
                        {
                            structWritePlan.CompiledNullableStructRoot.ShouldNotBeNull();
                            structWritePlan.CompiledStructRoot.ShouldNotBeNull();
                            structReadPlan.CompiledTypedNullableStructReader.ShouldNotBeNull();
                        }
                    }
                    else
                    {
                        for (int call = 0; call < 3; call++)
                        {
                            XmlSerializer.SerializeToUtf8Bytes(host, opts).ShouldBe(expectedHost);
                            ConcurrentStructHostDto? parsed = XmlSerializer.Deserialize<ConcurrentStructHostDto>(expectedHost.AsSpan(), opts);
                            parsed.ShouldNotBeNull();
                            parsed.Primary.ShouldBe(metric);
                            parsed.Optional.ShouldBe(host.Optional);
                        }

                        if (RuntimeFeature.IsDynamicCodeSupported)
                        {
                            hostWritePlan.CompiledBody.ShouldNotBeNull();
                            hostReadPlan.CompiledReader.ShouldNotBeNull();
                        }
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            await Task.WhenAll(tasks);

            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                structWritePlan.CompiledStructRoot.ShouldNotBeNull();
                structWritePlan.CompiledStructAttrs.ShouldNotBeNull();
                structWritePlan.CompiledStructBody.ShouldNotBeNull();
                structWritePlan.CompiledNullableStructRoot.ShouldNotBeNull();
                structReadPlan.CompiledTypedStructReader.ShouldNotBeNull();
                structReadPlan.CompiledTypedNullableStructReader.ShouldNotBeNull();
                Volatile.Read(ref structWritePlan.StructCompilationState).ShouldBe(ReflectionFastWrite.CompilationCompleted);
                Volatile.Read(ref structWritePlan.NullableStructCompilationState).ShouldBe(ReflectionFastWrite.CompilationCompleted);
                Volatile.Read(ref structReadPlan.TypedStructCompilationState).ShouldBe(ReflectionFastRead.CompilationCompleted);
                Volatile.Read(ref structReadPlan.TypedNullableStructCompilationState).ShouldBe(ReflectionFastRead.CompilationCompleted);
            }
        }
    }

    [Test]
    public async Task ConcurrentFirstCompilation_CustomBoxingFreeUnionStruct_CompilesStructUnionWriterSafely()
    {
        var intUnion = new ConcurrentBoxingFreeUnion(42);
        var strUnion = new ConcurrentBoxingFreeUnion("hello & world");
        ConcurrentBoxingFreeUnion emptyUnion = default;

        var baselineOpts = new XmlSerializerOptions
        {
            TypeInfoResolver = new ConcurrentUnionTestContext(),
            IgnoreReferenceCycles = true,
        };
        baselineOpts.MakeReadOnly();
        byte[] expectedInt = XmlSerializer.SerializeToUtf8Bytes(intUnion, baselineOpts);
        byte[] expectedStr = XmlSerializer.SerializeToUtf8Bytes(strUnion, baselineOpts);
        byte[] expectedEmpty = XmlSerializer.SerializeToUtf8Bytes(emptyUnion, baselineOpts);

        for (int iter = 0; iter < Iterations; iter++)
        {
            var opts = new XmlSerializerOptions { TypeInfoResolver = new ConcurrentUnionTestContext() };
            opts.MakeReadOnly();

            ReflectionFastWrite.TryGetEligibleStructPlan(typeof(ConcurrentBoxingFreeUnion), typeof(ConcurrentBoxingFreeUnion), opts, rootInfo: null, out var unionWritePlan).ShouldBeTrue();
            Volatile.Read(ref unionWritePlan!.StructCompilationState).ShouldBe(ReflectionFastWrite.CompilationUncompiled);
            unionWritePlan.CompiledStructRoot.ShouldBeNull();

            using var barrier = new Barrier(WorkerCount);
            var tasks = new Task[WorkerCount];
            for (int w = 0; w < WorkerCount; w++)
            {
                int lane = w % 3;
                tasks[w] = Task.Factory.StartNew(() =>
                {
                    barrier.SignalAndWait();
                    for (int call = 0; call < 3; call++)
                    {
                        if (lane == 0)
                            XmlSerializer.SerializeToUtf8Bytes(intUnion, opts).ShouldBe(expectedInt);
                        else if (lane == 1)
                            XmlSerializer.SerializeToUtf8Bytes(strUnion, opts).ShouldBe(expectedStr);
                        else
                            XmlSerializer.SerializeToUtf8Bytes(emptyUnion, opts).ShouldBe(expectedEmpty);
                    }

                    if (RuntimeFeature.IsDynamicCodeSupported)
                        unionWritePlan.CompiledStructRoot.ShouldNotBeNull();
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            await Task.WhenAll(tasks);

            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                unionWritePlan.CompiledStructRoot.ShouldNotBeNull();
                Volatile.Read(ref unionWritePlan.StructCompilationState).ShouldBe(ReflectionFastWrite.CompilationCompleted);
            }
        }
    }

    [Test]
    public async Task ConcurrentFirstCompilation_CoreXmlWriterBody_NeverObservesNullDelegate()
    {
        var sample = new ConcurrentCoreWriterDto
        {
            Key = "K-99",
            Name = "CoreWriter Stress",
            Count = 17,
            Total = 1234567890123L,
            Active = true,
            Amount = 49.95m,
            Numbers = [3, 1, 4, 1, 5],
        };

        var baselineOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true, IgnoreReferenceCycles = true };
        baselineOpts.MakeReadOnly();
        byte[] expectedBytes = XmlSerializer.SerializeToUtf8Bytes(sample, baselineOpts);

        for (int iter = 0; iter < Iterations; iter++)
        {
            XmlSerializerOptions opts = CreateOptionsScopedFastOptions();

            ReflectionFastWrite.TryGetEligiblePlan(sample, typeof(ConcurrentCoreWriterDto), opts, rootInfo: null, out var writePlan).ShouldBeTrue();
            Volatile.Read(ref writePlan!.CoreWriterCompilationState).ShouldBe(ReflectionFastWrite.CompilationUncompiled);
            writePlan.CompiledCoreWriter.ShouldBeNull();

            using var barrier = new Barrier(WorkerCount);
            var tasks = new Task[WorkerCount];
            for (int w = 0; w < WorkerCount; w++)
            {
                tasks[w] = Task.Factory.StartNew(() =>
                {
                    barrier.SignalAndWait();
                    for (int call = 0; call < 3; call++)
                    {
                        var sink = new ArrayBufferWriter<byte>();
                        using (CoreXmlWriter cw = opts.CreateCandidateWriter(sink))
                            XmlSerializer.Serialize(cw, sample, opts);
                        sink.WrittenSpan.ToArray().ShouldBe(expectedBytes);
                    }

                    if (RuntimeFeature.IsDynamicCodeSupported)
                        writePlan.CompiledCoreWriter.ShouldNotBeNull();
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            await Task.WhenAll(tasks);

            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                writePlan.CompiledCoreWriter.ShouldNotBeNull();
                Volatile.Read(ref writePlan.CoreWriterCompilationState).ShouldBe(ReflectionFastWrite.CompilationCompleted);
            }
        }
    }

    [Test]
    public async Task ConcurrentColdPlanPublication_SharedOptionsAndTypeInfo_ReturnsSingleCanonicalPlanInstance()
    {
        var sample = new ConcurrentColdPublishDto
        {
            Name = "Canonical",
            Child = new ConcurrentColdPublishChildDto { Code = "A", Value = 10 },
            Items =
            [
                new ConcurrentColdPublishChildDto { Code = "B", Value = 20 },
                new ConcurrentColdPublishChildDto { Code = "C", Value = 30 },
            ],
        };

        var baselineContextOpts = new XmlSerializerOptions
        {
            TypeInfoResolver = ConcurrentColdPublishContext.Default,
            IgnoreReferenceCycles = true,
        };
        baselineContextOpts.MakeReadOnly();
        byte[] expectedContextXml = XmlSerializer.SerializeToUtf8Bytes(sample, baselineContextOpts);

        var baselineScopedOpts = new XmlSerializerOptions
        {
            UseCollectionPropertyNameAsItemName = true,
            IgnoreReferenceCycles = true,
        };
        baselineScopedOpts.MakeReadOnly();
        byte[] expectedScopedXml = XmlSerializer.SerializeToUtf8Bytes(sample, baselineScopedOpts);

        var contextOpts = new XmlSerializerOptions { TypeInfoResolver = ConcurrentColdPublishContext.Default };
        contextOpts.MakeReadOnly();
        XmlTypeInfo ctxDtoInfo = contextOpts.GetTypeInfoCore(typeof(ConcurrentColdPublishDto));
        XmlTypeInfo ctxChildInfo = contextOpts.GetTypeInfoCore(typeof(ConcurrentColdPublishChildDto));

        var reflOpts = new XmlSerializerOptions();
        reflOpts.MakeReadOnly();
        XmlTypeInfo reflDtoInfo = reflOpts.GetTypeInfoCore(typeof(ConcurrentColdPublishDto));
        XmlTypeInfo reflChildInfo = reflOpts.GetTypeInfoCore(typeof(ConcurrentColdPublishChildDto));

        for (int iter = 0; iter < Iterations; iter++)
        {
            // Reset dedicated ConcurrentColdPublishDto plans to cold null before each barrier
            // so every iteration exercises concurrent cold GetOrBuildPlan publication (CAS) on
            // both source-generated Metadata context and default reflection XmlTypeInfo.
            Volatile.Write(ref ctxDtoInfo.FastWritePlan, null);
            Volatile.Write(ref ctxDtoInfo.FastReadPlan, null);
            Volatile.Write(ref ctxChildInfo.FastWritePlan, null);
            Volatile.Write(ref ctxChildInfo.FastReadPlan, null);
            Volatile.Write(ref reflDtoInfo.FastWritePlan, null);
            Volatile.Write(ref reflDtoInfo.FastReadPlan, null);
            Volatile.Write(ref reflChildInfo.FastWritePlan, null);
            Volatile.Write(ref reflChildInfo.FastReadPlan, null);

            // Cold options-scoped GetOrBuildOptionsScopedPlan publication.
            XmlSerializerOptions scopedOpts = CreateOptionsScopedFastOptions();

            var ctxWritePlans = new ReflectionFastWrite.FastWritePlan[WorkerCount];
            var ctxReadPlans = new ReflectionFastRead.FastReadPlan[WorkerCount];
            var reflWritePlans = new ReflectionFastWrite.FastWritePlan[WorkerCount];
            var reflReadPlans = new ReflectionFastRead.FastReadPlan[WorkerCount];
            var scopedWritePlans = new ReflectionFastWrite.FastWritePlan[WorkerCount];
            var scopedReadPlans = new ReflectionFastRead.FastReadPlan[WorkerCount];

            using var barrier = new Barrier(WorkerCount);
            var tasks = new Task[WorkerCount];
            for (int w = 0; w < WorkerCount; w++)
            {
                int workerIndex = w;
                tasks[w] = Task.Factory.StartNew(() =>
                {
                    barrier.SignalAndWait();

                    ReflectionFastWrite.TryGetEligiblePlan(sample, typeof(ConcurrentColdPublishDto), contextOpts, rootInfo: null, out var cwPlan).ShouldBeTrue();
                    ReflectionFastRead.TryGetEligiblePlan(typeof(ConcurrentColdPublishDto), contextOpts, rootInfo: null, out var crPlan).ShouldBeTrue();
                    ReflectionFastWrite.TryGetEligiblePlan(sample, typeof(ConcurrentColdPublishDto), reflOpts, rootInfo: null, out var rwPlan).ShouldBeTrue();
                    ReflectionFastRead.TryGetEligiblePlan(typeof(ConcurrentColdPublishDto), reflOpts, rootInfo: null, out var rrPlan).ShouldBeTrue();
                    ReflectionFastWrite.TryGetEligiblePlan(sample, typeof(ConcurrentColdPublishDto), scopedOpts, rootInfo: null, out var swPlan).ShouldBeTrue();
                    ReflectionFastRead.TryGetEligiblePlan(typeof(ConcurrentColdPublishDto), scopedOpts, rootInfo: null, out var srPlan).ShouldBeTrue();

                    ctxWritePlans[workerIndex] = cwPlan!;
                    ctxReadPlans[workerIndex] = crPlan!;
                    reflWritePlans[workerIndex] = rwPlan!;
                    reflReadPlans[workerIndex] = rrPlan!;
                    scopedWritePlans[workerIndex] = swPlan!;
                    scopedReadPlans[workerIndex] = srPlan!;

                    for (int call = 0; call < 3; call++)
                    {
                        XmlSerializer.SerializeToUtf8Bytes(sample, contextOpts).ShouldBe(expectedContextXml);
                        ConcurrentColdPublishDto? ctxParsed = XmlSerializer.Deserialize<ConcurrentColdPublishDto>(expectedContextXml.AsSpan(), contextOpts);
                        ctxParsed.ShouldNotBeNull();
                        ctxParsed.Name.ShouldBe("Canonical");
                        ctxParsed.Child!.Value.ShouldBe(10);
                        ctxParsed.Items!.Count.ShouldBe(2);

                        XmlSerializer.SerializeToUtf8Bytes(sample, reflOpts).ShouldBe(expectedContextXml);
                        ConcurrentColdPublishDto? reflParsed = XmlSerializer.Deserialize<ConcurrentColdPublishDto>(expectedContextXml.AsSpan(), reflOpts);
                        reflParsed.ShouldNotBeNull();
                        reflParsed.Name.ShouldBe("Canonical");
                        reflParsed.Child!.Value.ShouldBe(10);
                        reflParsed.Items!.Count.ShouldBe(2);

                        XmlSerializer.SerializeToUtf8Bytes(sample, scopedOpts).ShouldBe(expectedScopedXml);
                        ConcurrentColdPublishDto? scopedParsed = XmlSerializer.Deserialize<ConcurrentColdPublishDto>(expectedScopedXml.AsSpan(), scopedOpts);
                        scopedParsed.ShouldNotBeNull();
                        scopedParsed.Name.ShouldBe("Canonical");
                        scopedParsed.Child!.Value.ShouldBe(10);
                        scopedParsed.Items!.Count.ShouldBe(2);
                    }

                    if (RuntimeFeature.IsDynamicCodeSupported)
                    {
                        cwPlan!.CompiledBody.ShouldNotBeNull();
                        crPlan!.CompiledReader.ShouldNotBeNull();
                        rwPlan!.CompiledBody.ShouldNotBeNull();
                        rrPlan!.CompiledReader.ShouldNotBeNull();
                        swPlan!.CompiledBody.ShouldNotBeNull();
                        srPlan!.CompiledReader.ShouldNotBeNull();
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            await Task.WhenAll(tasks);

            for (int w = 1; w < WorkerCount; w++)
            {
                ctxWritePlans[w].ShouldBeSameAs(ctxWritePlans[0]);
                ctxReadPlans[w].ShouldBeSameAs(ctxReadPlans[0]);
                reflWritePlans[w].ShouldBeSameAs(reflWritePlans[0]);
                reflReadPlans[w].ShouldBeSameAs(reflReadPlans[0]);
                scopedWritePlans[w].ShouldBeSameAs(scopedWritePlans[0]);
                scopedReadPlans[w].ShouldBeSameAs(scopedReadPlans[0]);
            }

            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                for (int w = 1; w < WorkerCount; w++)
                {
                    ctxWritePlans[w].CompiledBody.ShouldBeSameAs(ctxWritePlans[0].CompiledBody);
                    ctxReadPlans[w].CompiledReader.ShouldBeSameAs(ctxReadPlans[0].CompiledReader);
                    reflWritePlans[w].CompiledBody.ShouldBeSameAs(reflWritePlans[0].CompiledBody);
                    reflReadPlans[w].CompiledReader.ShouldBeSameAs(reflReadPlans[0].CompiledReader);
                    scopedWritePlans[w].CompiledBody.ShouldBeSameAs(scopedWritePlans[0].CompiledBody);
                    scopedReadPlans[w].CompiledReader.ShouldBeSameAs(scopedReadPlans[0].CompiledReader);
                }
            }
        }
    }
}
