using System.IO.Pipelines;
using System.Runtime.Serialization;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Fuzzing.Targets;

[Flags]
public enum FuzzPermissions : uint
{
    None = 0,
    Read = 1,
    Write = 2,
    Execute = 4,
    HighBit = 0x8000_0000u,
}

[XmlRoot("FuzzComplex")]
public sealed class FuzzComplexDto
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    public string? Name { get; set; }
    public bool Flag { get; set; }
    public decimal Amount { get; set; }
    public double Ratio { get; set; }
    public Half Small { get; set; }
    public Int128 Wide { get; set; }
    public DateOnly? Day { get; set; }
    public TimeOnly? Clock { get; set; }
    public DateTimeOffset? Timestamp { get; set; }
    public TimeSpan? Duration { get; set; }
    public Guid? CorrelationId { get; set; }
    public FuzzPermissions Permissions { get; set; }
    public byte[]? Binary { get; set; }
    public List<string>? Tags { get; set; }
    public Dictionary<string, int>? Counts { get; set; }
    public FuzzNestedDto? Nested { get; set; }
}

public sealed class FuzzNestedDto
{
    public string? Key { get; set; }
    public int Value { get; set; }
}

public sealed record FuzzRecordDto(string Key, int Value);

[DataContract(Name = "FuzzDc", Namespace = "urn:fuzz:dc")]
public sealed class FuzzDataContractDto
{
    [DataMember(Order = 0)]
    public string? Label { get; set; }

    [DataMember(Order = 1)]
    public int Number { get; set; }

    [DataMember(Order = 2)]
    public FuzzDataContractDto? Next { get; set; }
}

[XmlSerializable(typeof(FuzzComplexDto))]
[XmlSerializable(typeof(FuzzNestedDto))]
[XmlSerializable(typeof(FuzzRecordDto))]
public sealed partial class FuzzSerializerContext : XmlSerializerContext;

internal static class SerializerFuzzTarget
{
    private static readonly XmlSerializerOptions s_fastOptions = new()
    {
        AllowDtd = false,
        MaxDepth = 32,
        MaxCharactersInDocument = 65_536,
        MaxCharactersFromEntities = 8_192,
    };

    private static readonly XmlSerializerOptions s_generalOptions = new()
    {
        AllowDtd = false,
        MaxDepth = 32,
        MaxCharactersInDocument = 65_536,
        MaxCharactersFromEntities = 8_192,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly XmlSerializerOptions s_dataContractOptions = new()
    {
        AllowDtd = false,
        MaxDepth = 32,
        MaxCharactersInDocument = 65_536,
        MaxCharactersFromEntities = 8_192,
        ReferenceHandler = XmlReferenceHandler.Preserve,
        TypeInfoResolver = new DataContractXmlTypeInfoResolver(),
    };

    public static void Run(FuzzInput input)
    {
        byte[] payload = input.Payload.ToArray();
        int chunkSize = input.EffectiveChunkSize;
        byte mode = (byte)(input.MutationSelector & 0x03);

        switch (mode)
        {
            case 0:
                ExerciseComplexDto(payload, chunkSize);
                break;

            case 1:
                ExerciseDataContract(payload, chunkSize);
                break;

            case 2:
                ExerciseComplexDto(payload, chunkSize);
                ExerciseDataContract(payload, chunkSize);
                break;

            default:
                ExerciseRoundTripAndSourceGen(payload, chunkSize);
                break;
        }
    }

    private static void ExerciseComplexDto(byte[] payload, int chunkSize)
    {
        bool refOk = false;
        FuzzComplexDto? refValue = null;
        try
        {
            refValue = XmlSerializer.Deserialize<FuzzComplexDto>(payload, s_fastOptions);
            refOk = true;
        }
        catch (Exception ex) when (IsExpectedSerializerException(ex))
        {
        }

        bool sgOk = false;
        FuzzComplexDto? sgValue = null;
        try
        {
            sgValue = XmlSerializer.Deserialize<FuzzComplexDto>(payload, FuzzSerializerContext.Default);
            sgOk = true;
        }
        catch (Exception ex) when (IsExpectedSerializerException(ex))
        {
        }

        if (refOk && sgOk && refValue is not null && sgValue is not null &&
            (refValue.Id != sgValue.Id ||
             refValue.Flag != sgValue.Flag ||
             !string.Equals(refValue.Name, sgValue.Name, StringComparison.Ordinal) ||
             refValue.Permissions != sgValue.Permissions))
        {
            throw new FuzzOracleViolationException(
                $"Reflection vs SourceGen differential mismatch: Id=({refValue.Id},{sgValue.Id}), Flag=({refValue.Flag},{sgValue.Flag}), Name=({refValue.Name},{sgValue.Name}), Permissions=({refValue.Permissions},{sgValue.Permissions}).");
        }

        // General options (case-insensitive, bypasses reflection fast path)
        try
        {
            _ = XmlSerializer.Deserialize<FuzzComplexDto>(payload, s_generalOptions);
        }
        catch (Exception ex) when (IsExpectedSerializerException(ex))
        {
        }

        // PipeReader async deserialization over chunked stream
        PipeFuzzTarget.RunAsyncBounded(async () =>
        {
            var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048, useSynchronizationContext: false));
            Task producer = ChunkedSequenceHelper.WriteChunkedToPipeAsync(pipe.Writer, payload, chunkSize);
            try
            {
                _ = await XmlSerializer.DeserializeAsync<FuzzComplexDto>(pipe.Reader, s_fastOptions).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsExpectedSerializerException(ex))
            {
            }
            finally
            {
                await pipe.Reader.CompleteAsync().ConfigureAwait(false);
                await producer.ConfigureAwait(false);
            }
        });
    }

    private static void ExerciseDataContract(byte[] payload, int chunkSize)
    {
        try
        {
            _ = XmlSerializer.Deserialize<FuzzDataContractDto>(payload, s_dataContractOptions);
        }
        catch (Exception ex) when (IsExpectedSerializerException(ex))
        {
        }

        PipeFuzzTarget.RunAsyncBounded(async () =>
        {
            var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 4096, resumeWriterThreshold: 2048, useSynchronizationContext: false));
            Task producer = ChunkedSequenceHelper.WriteChunkedToPipeAsync(pipe.Writer, payload, chunkSize);
            try
            {
                _ = await XmlSerializer.DeserializeAsync<FuzzDataContractDto>(pipe.Reader, s_dataContractOptions).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsExpectedSerializerException(ex))
            {
            }
            finally
            {
                await pipe.Reader.CompleteAsync().ConfigureAwait(false);
                await producer.ConfigureAwait(false);
            }
        });
    }

    private static void ExerciseRoundTripAndSourceGen(byte[] payload, int chunkSize)
    {
        try
        {
            FuzzComplexDto? dto = XmlSerializer.Deserialize<FuzzComplexDto>(payload, FuzzSerializerContext.Default);
            if (dto is not null)
            {
                byte[] reencoded = XmlSerializer.SerializeToUtf8Bytes(dto, FuzzSerializerContext.Default);
                FuzzComplexDto? roundTripped = XmlSerializer.Deserialize<FuzzComplexDto>(reencoded, s_fastOptions);
                if (roundTripped is null || roundTripped.Id != dto.Id || roundTripped.Flag != dto.Flag)
                    throw new FuzzOracleViolationException("SourceGen serialize -> Reflection deserialize round-trip mismatch.");
            }
        }
        catch (Exception ex) when (IsExpectedSerializerException(ex))
        {
        }

        ExerciseComplexDto(payload, chunkSize);
    }

    internal static bool IsExpectedSerializerException(Exception ex) =>
        ReaderFuzzTarget.IsExpectedXmlException(ex) || ex is SerializationException;
}
