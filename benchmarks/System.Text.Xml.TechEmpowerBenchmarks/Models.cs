using System.Buffers;
using System.Globalization;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using System.Xml;
using BclXml = System.Xml.Serialization;
using Stj = System.Text.Json.Serialization;
using StxXml = System.Text.Xml.Serialization;

namespace SystemTextXml.TechEmpowerBenchmarks;

/// <summary>Compact TechEmpower XML payload: &lt;message&gt;Hello, World!&lt;/message&gt; (32 B) vs JSON (27 B).</summary>
[BclXml.XmlRoot("message")]
[StxXml.XmlRoot("message")]
public sealed class TfbCompactHelloMessage
{
    [Stj.JsonPropertyName("message")]
    [BclXml.XmlText]
    [StxXml.XmlText]
    public string Message { get; set; } = string.Empty;
}

/// <summary>Element-wrapped TechEmpower XML payload: {"message":"Hello, World!"} (27 B) vs &lt;Message&gt;&lt;message&gt;Hello, World!&lt;/message&gt;&lt;/Message&gt; (51 B).</summary>
[DataContract(Name = "Message", Namespace = "")]
[BclXml.XmlRoot("Message")]
[StxXml.XmlRoot("Message")]
public sealed class TfbHelloMessage
{
    [DataMember(Name = "message", Order = 0)]
    [Stj.JsonPropertyName("message")]
    [BclXml.XmlElement("message")]
    [StxXml.XmlElement("message")]
    public string Message { get; set; } = string.Empty;
}

public readonly record struct TfbHelloStruct(string Message);

[DataContract(Name = "Worlds", Namespace = "")]
[BclXml.XmlRoot("Worlds")]
[StxXml.XmlRoot("Worlds")]
public sealed class TfbWorldsResponse
{
    [DataMember(Name = "worlds", Order = 0)]
    [Stj.JsonPropertyName("worlds")]
    [BclXml.XmlArrayItem("World")]
    [StxXml.XmlArrayItem("World")]
    public List<TfbWorldRow> Worlds { get; set; } = [];
}

[DataContract(Name = "World", Namespace = "")]
[BclXml.XmlType("World")]
public sealed class TfbWorldRow
{
    [DataMember(Name = "id", Order = 0)]
    [Stj.JsonPropertyName("id")]
    [BclXml.XmlElement("id")]
    [StxXml.XmlElement("id")]
    public int Id { get; set; }

    [DataMember(Name = "randomNumber", Order = 1)]
    [Stj.JsonPropertyName("randomNumber")]
    [BclXml.XmlElement("randomNumber")]
    [StxXml.XmlElement("randomNumber")]
    public int RandomNumber { get; set; }
}

[DataContract(Name = "Fortunes", Namespace = "")]
[BclXml.XmlRoot("Fortunes")]
[StxXml.XmlRoot("Fortunes")]
public sealed class TfbFortunesResponse
{
    [DataMember(Name = "fortunes", Order = 0)]
    [Stj.JsonPropertyName("fortunes")]
    [BclXml.XmlArrayItem("Fortune")]
    [StxXml.XmlArrayItem("Fortune")]
    public List<TfbFortuneRow> Fortunes { get; set; } = [];
}

[DataContract(Name = "Fortune", Namespace = "")]
[BclXml.XmlType("Fortune")]
public sealed class TfbFortuneRow
{
    [DataMember(Name = "id", Order = 0)]
    [Stj.JsonPropertyName("id")]
    [BclXml.XmlElement("id")]
    [StxXml.XmlElement("id")]
    public int Id { get; set; }

    [DataMember(Name = "message", Order = 1)]
    [Stj.JsonPropertyName("message")]
    [BclXml.XmlElement("message")]
    [StxXml.XmlElement("message")]
    public string Message { get; set; } = string.Empty;
}

[DataContract(Name = "BkToCstmrStmt", Namespace = "")]
[BclXml.XmlRoot("BkToCstmrStmt")]
[StxXml.XmlRoot("BkToCstmrStmt")]
public sealed class Camt053Message
{
    [DataMember(Name = "msgId", Order = 0)]
    [Stj.JsonPropertyName("msgId")]
    [BclXml.XmlElement("MsgId")]
    [StxXml.XmlElement("MsgId")]
    public string MsgId { get; set; } = string.Empty;

    [DataMember(Name = "creDtTm", Order = 1)]
    [Stj.JsonPropertyName("creDtTm")]
    [BclXml.XmlElement("CreDtTm")]
    [StxXml.XmlElement("CreDtTm")]
    public string CreDtTm { get; set; } = string.Empty;

    [DataMember(Name = "accountIban", Order = 2)]
    [Stj.JsonPropertyName("accountIban")]
    [BclXml.XmlElement("AccountIban")]
    [StxXml.XmlElement("AccountIban")]
    public string AccountIban { get; set; } = string.Empty;

    [DataMember(Name = "currency", Order = 3)]
    [Stj.JsonPropertyName("currency")]
    [BclXml.XmlElement("Currency")]
    [StxXml.XmlElement("Currency")]
    public string Currency { get; set; } = string.Empty;

    [DataMember(Name = "entries", Order = 4)]
    [Stj.JsonPropertyName("entries")]
    [BclXml.XmlArrayItem("Ntry")]
    [StxXml.XmlArrayItem("Ntry")]
    public List<Camt053Entry> Entries { get; set; } = [];
}

[DataContract(Name = "Ntry", Namespace = "")]
[BclXml.XmlType("Ntry")]
public sealed class Camt053Entry
{
    [DataMember(Name = "entryRef", Order = 0)]
    [Stj.JsonPropertyName("entryRef")]
    [BclXml.XmlElement("NtryRef")]
    [StxXml.XmlElement("NtryRef")]
    public string EntryRef { get; set; } = string.Empty;

    [DataMember(Name = "amount", Order = 1)]
    [Stj.JsonPropertyName("amount")]
    [BclXml.XmlElement("Amt")]
    [StxXml.XmlElement("Amt")]
    public decimal Amount { get; set; }

    [DataMember(Name = "currency", Order = 2)]
    [Stj.JsonPropertyName("currency")]
    [BclXml.XmlElement("Ccy")]
    [StxXml.XmlElement("Ccy")]
    public string Currency { get; set; } = string.Empty;

    [DataMember(Name = "creditDebit", Order = 3)]
    [Stj.JsonPropertyName("creditDebit")]
    [BclXml.XmlElement("CdtDbtInd")]
    [StxXml.XmlElement("CdtDbtInd")]
    public string CreditDebit { get; set; } = string.Empty;

    [DataMember(Name = "status", Order = 4)]
    [Stj.JsonPropertyName("status")]
    [BclXml.XmlElement("Sts")]
    [StxXml.XmlElement("Sts")]
    public string Status { get; set; } = string.Empty;

    [DataMember(Name = "bookingDate", Order = 5)]
    [Stj.JsonPropertyName("bookingDate")]
    [BclXml.XmlElement("BookgDt")]
    [StxXml.XmlElement("BookgDt")]
    public string BookingDate { get; set; } = string.Empty;

    [DataMember(Name = "endToEndId", Order = 6)]
    [Stj.JsonPropertyName("endToEndId")]
    [BclXml.XmlElement("EndToEndId")]
    [StxXml.XmlElement("EndToEndId")]
    public string EndToEndId { get; set; } = string.Empty;

    [DataMember(Name = "counterpartyName", Order = 7)]
    [Stj.JsonPropertyName("counterpartyName")]
    [BclXml.XmlElement("CounterpartyName")]
    [StxXml.XmlElement("CounterpartyName")]
    public string CounterpartyName { get; set; } = string.Empty;

    [DataMember(Name = "remittanceInfo", Order = 8)]
    [Stj.JsonPropertyName("remittanceInfo")]
    [BclXml.XmlElement("RmtInf")]
    [StxXml.XmlElement("RmtInf")]
    public string RemittanceInfo { get; set; } = string.Empty;
}

[DataContract(Name = "CstmrCdtTrfInitn", Namespace = "")]
[BclXml.XmlRoot("CstmrCdtTrfInitn")]
[StxXml.XmlRoot("CstmrCdtTrfInitn")]
public sealed class Pain001Message
{
    [DataMember(Name = "msgId", Order = 0)]
    [Stj.JsonPropertyName("msgId")]
    [BclXml.XmlElement("MsgId")]
    [StxXml.XmlElement("MsgId")]
    public string MsgId { get; set; } = string.Empty;

    [DataMember(Name = "creDtTm", Order = 1)]
    [Stj.JsonPropertyName("creDtTm")]
    [BclXml.XmlElement("CreDtTm")]
    [StxXml.XmlElement("CreDtTm")]
    public string CreDtTm { get; set; } = string.Empty;

    [DataMember(Name = "debtorName", Order = 2)]
    [Stj.JsonPropertyName("debtorName")]
    [BclXml.XmlElement("DbtrNm")]
    [StxXml.XmlElement("DbtrNm")]
    public string DebtorName { get; set; } = string.Empty;

    [DataMember(Name = "debtorIban", Order = 3)]
    [Stj.JsonPropertyName("debtorIban")]
    [BclXml.XmlElement("DbtrIban")]
    [StxXml.XmlElement("DbtrIban")]
    public string DebtorIban { get; set; } = string.Empty;

    [DataMember(Name = "transactions", Order = 4)]
    [Stj.JsonPropertyName("transactions")]
    [BclXml.XmlArrayItem("CdtTrfTxInf")]
    [StxXml.XmlArrayItem("CdtTrfTxInf")]
    public List<Pain001Tx> Transactions { get; set; } = [];
}

[DataContract(Name = "CdtTrfTxInf", Namespace = "")]
[BclXml.XmlType("CdtTrfTxInf")]
public sealed class Pain001Tx
{
    [DataMember(Name = "instructionId", Order = 0)]
    [Stj.JsonPropertyName("instructionId")]
    [BclXml.XmlElement("InstrId")]
    [StxXml.XmlElement("InstrId")]
    public string InstructionId { get; set; } = string.Empty;

    [DataMember(Name = "endToEndId", Order = 1)]
    [Stj.JsonPropertyName("endToEndId")]
    [BclXml.XmlElement("EndToEndId")]
    [StxXml.XmlElement("EndToEndId")]
    public string EndToEndId { get; set; } = string.Empty;

    [DataMember(Name = "amount", Order = 2)]
    [Stj.JsonPropertyName("amount")]
    [BclXml.XmlElement("InstdAmt")]
    [StxXml.XmlElement("InstdAmt")]
    public decimal Amount { get; set; }

    [DataMember(Name = "currency", Order = 3)]
    [Stj.JsonPropertyName("currency")]
    [BclXml.XmlElement("Ccy")]
    [StxXml.XmlElement("Ccy")]
    public string Currency { get; set; } = string.Empty;

    [DataMember(Name = "creditorName", Order = 4)]
    [Stj.JsonPropertyName("creditorName")]
    [BclXml.XmlElement("CdtrNm")]
    [StxXml.XmlElement("CdtrNm")]
    public string CreditorName { get; set; } = string.Empty;

    [DataMember(Name = "creditorIban", Order = 5)]
    [Stj.JsonPropertyName("creditorIban")]
    [BclXml.XmlElement("CdtrIban")]
    [StxXml.XmlElement("CdtrIban")]
    public string CreditorIban { get; set; } = string.Empty;

    [DataMember(Name = "remittanceInfo", Order = 6)]
    [Stj.JsonPropertyName("remittanceInfo")]
    [BclXml.XmlElement("RmtInf")]
    [StxXml.XmlElement("RmtInf")]
    public string RemittanceInfo { get; set; } = string.Empty;
}

[Stj.JsonSerializable(typeof(TfbCompactHelloMessage))]
[Stj.JsonSerializable(typeof(TfbHelloMessage))]
[Stj.JsonSerializable(typeof(TfbWorldsResponse))]
[Stj.JsonSerializable(typeof(TfbWorldRow))]
[Stj.JsonSerializable(typeof(TfbFortunesResponse))]
[Stj.JsonSerializable(typeof(TfbFortuneRow))]
[Stj.JsonSerializable(typeof(Camt053Message))]
[Stj.JsonSerializable(typeof(Camt053Entry))]
[Stj.JsonSerializable(typeof(Pain001Message))]
[Stj.JsonSerializable(typeof(Pain001Tx))]
public partial class TfbJsonContext : Stj.JsonSerializerContext
{
}

[StxXml.XmlSerializable(typeof(TfbCompactHelloMessage))]
[StxXml.XmlSerializable(typeof(TfbHelloMessage))]
[StxXml.XmlSerializable(typeof(TfbWorldsResponse))]
[StxXml.XmlSerializable(typeof(TfbWorldRow))]
[StxXml.XmlSerializable(typeof(TfbFortunesResponse))]
[StxXml.XmlSerializable(typeof(TfbFortuneRow))]
[StxXml.XmlSerializable(typeof(Camt053Message))]
[StxXml.XmlSerializable(typeof(Camt053Entry))]
[StxXml.XmlSerializable(typeof(Pain001Message))]
[StxXml.XmlSerializable(typeof(Pain001Tx))]
public partial class TfbXmlContext : StxXml.XmlSerializerContext
{
}

internal static class TfbFixtures
{
    public static readonly TfbWorldsResponse Queries20 = CreateQueries(20);
    public static readonly TfbFortunesResponse Fortunes = CreateFortunes();
    public static readonly Camt053Message Camt053_1 = CreateCamt053(1);
    public static readonly Camt053Message Camt053_10 = CreateCamt053(10);
    public static readonly Camt053Message Camt053_100 = CreateCamt053(100);
    public static readonly Pain001Message Pain001_10 = CreatePain001(10);

    public static TfbWorldsResponse CreateQueries(int count)
    {
        var list = new List<TfbWorldRow>(count);
        for (int i = 1; i <= count; i++)
        {
            // Deterministic LCG avoiding System.Random analyzer warning (CA5394).
            int rnd = (int)(((unchecked((uint)i * 1103515245u) + 12345u) & 0x7FFFu) % 10000u) + 1;
            list.Add(new TfbWorldRow { Id = i, RandomNumber = rnd });
        }
        return new TfbWorldsResponse { Worlds = list };
    }

    public static TfbFortunesResponse CreateFortunes()
    {
        List<TfbFortuneRow> list =
        [
            new() { Id = 1, Message = "fortune: No such file or directory" },
            new() { Id = 2, Message = "A computer scientist is someone who fixes things that aren't broken." },
            new() { Id = 3, Message = "After enough decimal places, nobody gives a damn." },
            new() { Id = 4, Message = "A bad random number generator: 1, 1, 1, 1, 1, 4.33e+67, 1, 1, 1" },
            new() { Id = 5, Message = "A computer program does what you tell it to do, not what you want it to do." },
            new() { Id = 6, Message = "Emacs is a nice operating system, but I prefer UNIX. — Tom Christaensen" },
            new() { Id = 7, Message = "Any program that runs right is obsolete." },
            new() { Id = 8, Message = "A list is only as strong as its weakest link. — Donald Knuth" },
            new() { Id = 9, Message = "Feature: A bug with seniority." },
            new() { Id = 10, Message = "Computers make very fast, very accurate mistakes." },
            new() { Id = 11, Message = "<script>alert(\"This should not be displayed in a browser alert box.\");</script>" },
            new() { Id = 12, Message = "フレームワークのベンチマーク" },
            new() { Id = 0, Message = "Additional fortune added at request time." },
        ];
        list.Sort(static (a, b) => string.Compare(a.Message, b.Message, StringComparison.Ordinal));
        return new TfbFortunesResponse { Fortunes = list };
    }

    public static Camt053Message CreateCamt053(int count)
    {
        var entries = new List<Camt053Entry>(count);
        for (int i = 1; i <= count; i++)
        {
            entries.Add(new Camt053Entry
            {
                EntryRef = string.Create(CultureInfo.InvariantCulture, $"NTRY-{i:D6}"),
                Amount = 100.00m + (i * 1.25m),
                Currency = "EUR",
                CreditDebit = (i & 1) == 0 ? "CRDT" : "DBIT",
                Status = "BOOK",
                BookingDate = "2026-12-19",
                EndToEndId = string.Create(CultureInfo.InvariantCulture, $"E2E-CAMT-{i:D6}"),
                CounterpartyName = "Acme Industrial Payments GmbH",
                RemittanceInfo = string.Create(CultureInfo.InvariantCulture, $"Invoice INV-2026-{i:D6} settlement"),
            });
        }
        return new Camt053Message
        {
            MsgId = string.Create(CultureInfo.InvariantCulture, $"CAMT053-BENCH-{count}"),
            CreDtTm = "2026-12-19T12:00:00Z",
            AccountIban = "DE89370400440532013000",
            Currency = "EUR",
            Entries = entries,
        };
    }

    public static Pain001Message CreatePain001(int count)
    {
        var txs = new List<Pain001Tx>(count);
        for (int i = 1; i <= count; i++)
        {
            txs.Add(new Pain001Tx
            {
                InstructionId = string.Create(CultureInfo.InvariantCulture, $"INSTR-{i:D6}"),
                EndToEndId = string.Create(CultureInfo.InvariantCulture, $"E2E-PAIN-{i:D6}"),
                Amount = 250.50m + (i * 0.75m),
                Currency = "EUR",
                CreditorName = "Contoso Supply Chain SA",
                CreditorIban = "FR7630006000011234567890189",
                RemittanceInfo = string.Create(CultureInfo.InvariantCulture, $"PO-2026-{i:D6} batch payment"),
            });
        }
        return new Pain001Message
        {
            MsgId = string.Create(CultureInfo.InvariantCulture, $"PAIN001-BENCH-{count}"),
            CreDtTm = "2026-12-19T12:00:00Z",
            DebtorName = "Northwind Treasury BV",
            DebtorIban = "NL91ABNA0417164300",
            Transactions = txs,
        };
    }
}

internal static class TfbSerializers
{
    public static readonly XmlSerializerOptions StxOptions = CreateFrozenStxOptions();
    public static readonly JsonSerializerOptions StjOptions = new();
    public static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    public static readonly XmlWriterSettings BclWriterSettings = new()
    {
        OmitXmlDeclaration = true,
        Encoding = Utf8NoBom,
        CloseOutput = false,
        CheckCharacters = true,
    };
    public static readonly BclXml.XmlSerializerNamespaces EmptyNamespaces = CreateEmptyNamespaces();

    public static readonly BclXml.XmlSerializer BclCompactHello = new(typeof(TfbCompactHelloMessage));
    public static readonly BclXml.XmlSerializer BclHello = new(typeof(TfbHelloMessage));
    public static readonly BclXml.XmlSerializer BclWorlds = new(typeof(TfbWorldsResponse));
    public static readonly BclXml.XmlSerializer BclFortunes = new(typeof(TfbFortunesResponse));
    public static readonly BclXml.XmlSerializer BclCamt053 = new(typeof(Camt053Message));
    public static readonly BclXml.XmlSerializer BclPain001 = new(typeof(Pain001Message));

    public static readonly DataContractSerializer DcsHello = new(typeof(TfbHelloMessage));
    public static readonly DataContractSerializer DcsWorlds = new(typeof(TfbWorldsResponse));
    public static readonly DataContractSerializer DcsFortunes = new(typeof(TfbFortunesResponse));
    public static readonly DataContractSerializer DcsCamt053 = new(typeof(Camt053Message));
    public static readonly DataContractSerializer DcsPain001 = new(typeof(Pain001Message));

    // Pre-encoded names for direct writers (Utf8JsonWriter vs Utf8XmlWriter).
    private static readonly JsonEncodedText s_jsonMessage = JsonEncodedText.Encode("message");
    private static readonly JsonEncodedText s_jsonWorlds = JsonEncodedText.Encode("worlds");
    private static readonly JsonEncodedText s_jsonId = JsonEncodedText.Encode("id");
    private static readonly JsonEncodedText s_jsonRandomNumber = JsonEncodedText.Encode("randomNumber");
    private static readonly JsonEncodedText s_jsonFortunes = JsonEncodedText.Encode("fortunes");
    private static readonly JsonEncodedText s_jsonMsgId = JsonEncodedText.Encode("msgId");
    private static readonly JsonEncodedText s_jsonCreDtTm = JsonEncodedText.Encode("creDtTm");
    private static readonly JsonEncodedText s_jsonAccountIban = JsonEncodedText.Encode("accountIban");
    private static readonly JsonEncodedText s_jsonCurrency = JsonEncodedText.Encode("currency");
    private static readonly JsonEncodedText s_jsonEntries = JsonEncodedText.Encode("entries");
    private static readonly JsonEncodedText s_jsonEntryRef = JsonEncodedText.Encode("entryRef");
    private static readonly JsonEncodedText s_jsonAmount = JsonEncodedText.Encode("amount");
    private static readonly JsonEncodedText s_jsonCreditDebit = JsonEncodedText.Encode("creditDebit");
    private static readonly JsonEncodedText s_jsonStatus = JsonEncodedText.Encode("status");
    private static readonly JsonEncodedText s_jsonBookingDate = JsonEncodedText.Encode("bookingDate");
    private static readonly JsonEncodedText s_jsonEndToEndId = JsonEncodedText.Encode("endToEndId");
    private static readonly JsonEncodedText s_jsonCounterpartyName = JsonEncodedText.Encode("counterpartyName");
    private static readonly JsonEncodedText s_jsonRemittanceInfo = JsonEncodedText.Encode("remittanceInfo");
    private static readonly JsonEncodedText s_jsonDebtorName = JsonEncodedText.Encode("debtorName");
    private static readonly JsonEncodedText s_jsonDebtorIban = JsonEncodedText.Encode("debtorIban");
    private static readonly JsonEncodedText s_jsonTransactions = JsonEncodedText.Encode("transactions");
    private static readonly JsonEncodedText s_jsonInstructionId = JsonEncodedText.Encode("instructionId");
    private static readonly JsonEncodedText s_jsonCreditorName = JsonEncodedText.Encode("creditorName");
    private static readonly JsonEncodedText s_jsonCreditorIban = JsonEncodedText.Encode("creditorIban");

    private static readonly XmlEncodedText s_xmlMessageRoot = XmlEncodedText.EncodeName("Message");
    private static readonly XmlEncodedText s_xmlMessage = XmlEncodedText.EncodeName("message");
    private static readonly XmlEncodedText s_xmlWorldsRoot = XmlEncodedText.EncodeName("Worlds");
    private static readonly XmlEncodedText s_xmlWorlds = XmlEncodedText.EncodeName("Worlds");
    private static readonly XmlEncodedText s_xmlWorld = XmlEncodedText.EncodeName("World");
    private static readonly XmlEncodedText s_xmlId = XmlEncodedText.EncodeName("id");
    private static readonly XmlEncodedText s_xmlRandomNumber = XmlEncodedText.EncodeName("randomNumber");
    private static readonly XmlEncodedText s_xmlFortunesRoot = XmlEncodedText.EncodeName("Fortunes");
    private static readonly XmlEncodedText s_xmlFortunes = XmlEncodedText.EncodeName("Fortunes");
    private static readonly XmlEncodedText s_xmlFortune = XmlEncodedText.EncodeName("Fortune");
    private static readonly XmlEncodedText s_xmlCamtRoot = XmlEncodedText.EncodeName("BkToCstmrStmt");
    private static readonly XmlEncodedText s_xmlMsgId = XmlEncodedText.EncodeName("MsgId");
    private static readonly XmlEncodedText s_xmlCreDtTm = XmlEncodedText.EncodeName("CreDtTm");
    private static readonly XmlEncodedText s_xmlAccountIban = XmlEncodedText.EncodeName("AccountIban");
    private static readonly XmlEncodedText s_xmlCurrency = XmlEncodedText.EncodeName("Currency");
    private static readonly XmlEncodedText s_xmlEntries = XmlEncodedText.EncodeName("Entries");
    private static readonly XmlEncodedText s_xmlNtry = XmlEncodedText.EncodeName("Ntry");
    private static readonly XmlEncodedText s_xmlNtryRef = XmlEncodedText.EncodeName("NtryRef");
    private static readonly XmlEncodedText s_xmlAmt = XmlEncodedText.EncodeName("Amt");
    private static readonly XmlEncodedText s_xmlCcy = XmlEncodedText.EncodeName("Ccy");
    private static readonly XmlEncodedText s_xmlCdtDbtInd = XmlEncodedText.EncodeName("CdtDbtInd");
    private static readonly XmlEncodedText s_xmlSts = XmlEncodedText.EncodeName("Sts");
    private static readonly XmlEncodedText s_xmlBookgDt = XmlEncodedText.EncodeName("BookgDt");
    private static readonly XmlEncodedText s_xmlEndToEndId = XmlEncodedText.EncodeName("EndToEndId");
    private static readonly XmlEncodedText s_xmlCounterpartyName = XmlEncodedText.EncodeName("CounterpartyName");
    private static readonly XmlEncodedText s_xmlRmtInf = XmlEncodedText.EncodeName("RmtInf");
    private static readonly XmlEncodedText s_xmlPainRoot = XmlEncodedText.EncodeName("CstmrCdtTrfInitn");
    private static readonly XmlEncodedText s_xmlDbtrNm = XmlEncodedText.EncodeName("DbtrNm");
    private static readonly XmlEncodedText s_xmlDbtrIban = XmlEncodedText.EncodeName("DbtrIban");
    private static readonly XmlEncodedText s_xmlTransactions = XmlEncodedText.EncodeName("Transactions");
    private static readonly XmlEncodedText s_xmlCdtTrfTxInf = XmlEncodedText.EncodeName("CdtTrfTxInf");
    private static readonly XmlEncodedText s_xmlInstrId = XmlEncodedText.EncodeName("InstrId");
    private static readonly XmlEncodedText s_xmlInstdAmt = XmlEncodedText.EncodeName("InstdAmt");
    private static readonly XmlEncodedText s_xmlCdtrNm = XmlEncodedText.EncodeName("CdtrNm");
    private static readonly XmlEncodedText s_xmlCdtrIban = XmlEncodedText.EncodeName("CdtrIban");

    [ThreadStatic] private static Utf8JsonWriter? t_jsonWriter;
    [ThreadStatic] private static Utf8XmlWriter? t_xmlWriter;
    [ThreadStatic] private static MemoryStream? t_bclStream;

    private static XmlSerializerOptions CreateFrozenStxOptions()
    {
        var opts = new XmlSerializerOptions();
        opts.MakeReadOnly();
        return opts;
    }

    private static BclXml.XmlSerializerNamespaces CreateEmptyNamespaces()
    {
        var ns = new BclXml.XmlSerializerNamespaces();
        ns.Add(string.Empty, string.Empty);
        return ns;
    }

    private static Utf8JsonWriter RentJsonWriter(IBufferWriter<byte> destination)
    {
        Utf8JsonWriter? writer = t_jsonWriter;
        if (writer is null)
        {
            writer = new Utf8JsonWriter(destination);
            t_jsonWriter = writer;
        }
        else
        {
            writer.Reset(destination);
        }
        return writer;
    }

    private static Utf8XmlWriter RentXmlWriter(IBufferWriter<byte> destination)
    {
        Utf8XmlWriter? writer = t_xmlWriter;
        if (writer is null)
        {
            writer = new Utf8XmlWriter(destination);
            t_xmlWriter = writer;
        }
        else
        {
            writer.Reset(destination);
        }
        return writer;
    }

    private static MemoryStream RentBclStream()
    {
        MemoryStream? ms = t_bclStream;
        if (ms is null)
        {
            ms = new MemoryStream(8192);
            t_bclStream = ms;
        }
        else
        {
            ms.SetLength(0);
            ms.Position = 0;
        }
        return ms;
    }

    // ---- Direct writer methods (Utf8JsonWriter vs Utf8XmlWriter) ----

    public static void WriteJsonHello(IBufferWriter<byte> destination, TfbHelloStruct value)
    {
        Utf8JsonWriter w = RentJsonWriter(destination);
        w.WriteStartObject();
        w.WriteString(s_jsonMessage, value.Message);
        w.WriteEndObject();
        w.Flush();
    }

    public static void WriteXmlCompactHello(IBufferWriter<byte> destination, TfbHelloStruct value)
    {
        Utf8XmlWriter w = RentXmlWriter(destination);
        w.StartElement(s_xmlMessage);
        w.Text(value.Message);
        w.EndElement();
        w.Complete();
    }

    public static void WriteXmlHello(IBufferWriter<byte> destination, TfbHelloStruct value)
    {
        Utf8XmlWriter w = RentXmlWriter(destination);
        w.StartElement(s_xmlMessageRoot);
        w.StartElement(s_xmlMessage);
        w.Text(value.Message);
        w.EndElement();
        w.EndElement();
        w.Complete();
    }

    public static void WriteJsonWorlds(IBufferWriter<byte> destination, TfbWorldsResponse value)
    {
        Utf8JsonWriter w = RentJsonWriter(destination);
        w.WriteStartObject();
        w.WriteStartArray(s_jsonWorlds);
        foreach (TfbWorldRow row in value.Worlds)
        {
            w.WriteStartObject();
            w.WriteNumber(s_jsonId, row.Id);
            w.WriteNumber(s_jsonRandomNumber, row.RandomNumber);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        w.Flush();
    }

    public static void WriteXmlWorlds(IBufferWriter<byte> destination, TfbWorldsResponse value)
    {
        Utf8XmlWriter w = RentXmlWriter(destination);
        w.StartElement(s_xmlWorldsRoot);
        w.StartElement(s_xmlWorlds);
        foreach (TfbWorldRow row in value.Worlds)
        {
            w.StartElement(s_xmlWorld);
            w.StartElement(s_xmlId);
            w.TextValue(row.Id);
            w.EndElement();
            w.StartElement(s_xmlRandomNumber);
            w.TextValue(row.RandomNumber);
            w.EndElement();
            w.EndElement();
        }
        w.EndElement();
        w.EndElement();
        w.Complete();
    }

    public static void WriteJsonFortunes(IBufferWriter<byte> destination, TfbFortunesResponse value)
    {
        Utf8JsonWriter w = RentJsonWriter(destination);
        w.WriteStartObject();
        w.WriteStartArray(s_jsonFortunes);
        foreach (TfbFortuneRow row in value.Fortunes)
        {
            w.WriteStartObject();
            w.WriteNumber(s_jsonId, row.Id);
            w.WriteString(s_jsonMessage, row.Message);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        w.Flush();
    }

    public static void WriteXmlFortunes(IBufferWriter<byte> destination, TfbFortunesResponse value)
    {
        Utf8XmlWriter w = RentXmlWriter(destination);
        w.StartElement(s_xmlFortunesRoot);
        w.StartElement(s_xmlFortunes);
        foreach (TfbFortuneRow row in value.Fortunes)
        {
            w.StartElement(s_xmlFortune);
            w.StartElement(s_xmlId);
            w.TextValue(row.Id);
            w.EndElement();
            w.StartElement(s_xmlMessage);
            w.Text(row.Message);
            w.EndElement();
            w.EndElement();
        }
        w.EndElement();
        w.EndElement();
        w.Complete();
    }

    public static void WriteJsonCamt053(IBufferWriter<byte> destination, Camt053Message value)
    {
        Utf8JsonWriter w = RentJsonWriter(destination);
        w.WriteStartObject();
        w.WriteString(s_jsonMsgId, value.MsgId);
        w.WriteString(s_jsonCreDtTm, value.CreDtTm);
        w.WriteString(s_jsonAccountIban, value.AccountIban);
        w.WriteString(s_jsonCurrency, value.Currency);
        w.WriteStartArray(s_jsonEntries);
        foreach (Camt053Entry e in value.Entries)
        {
            w.WriteStartObject();
            w.WriteString(s_jsonEntryRef, e.EntryRef);
            w.WriteNumber(s_jsonAmount, e.Amount);
            w.WriteString(s_jsonCurrency, e.Currency);
            w.WriteString(s_jsonCreditDebit, e.CreditDebit);
            w.WriteString(s_jsonStatus, e.Status);
            w.WriteString(s_jsonBookingDate, e.BookingDate);
            w.WriteString(s_jsonEndToEndId, e.EndToEndId);
            w.WriteString(s_jsonCounterpartyName, e.CounterpartyName);
            w.WriteString(s_jsonRemittanceInfo, e.RemittanceInfo);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        w.Flush();
    }

    public static void WriteXmlCamt053(IBufferWriter<byte> destination, Camt053Message value)
    {
        Utf8XmlWriter w = RentXmlWriter(destination);
        w.StartElement(s_xmlCamtRoot);
        WriteElement(w, s_xmlMsgId, value.MsgId);
        WriteElement(w, s_xmlCreDtTm, value.CreDtTm);
        WriteElement(w, s_xmlAccountIban, value.AccountIban);
        WriteElement(w, s_xmlCurrency, value.Currency);
        w.StartElement(s_xmlEntries);
        foreach (Camt053Entry e in value.Entries)
        {
            w.StartElement(s_xmlNtry);
            WriteElement(w, s_xmlNtryRef, e.EntryRef);
            w.StartElement(s_xmlAmt);
            w.TextValue(e.Amount);
            w.EndElement();
            WriteElement(w, s_xmlCcy, e.Currency);
            WriteElement(w, s_xmlCdtDbtInd, e.CreditDebit);
            WriteElement(w, s_xmlSts, e.Status);
            WriteElement(w, s_xmlBookgDt, e.BookingDate);
            WriteElement(w, s_xmlEndToEndId, e.EndToEndId);
            WriteElement(w, s_xmlCounterpartyName, e.CounterpartyName);
            WriteElement(w, s_xmlRmtInf, e.RemittanceInfo);
            w.EndElement();
        }
        w.EndElement();
        w.EndElement();
        w.Complete();
    }

    public static void WriteJsonPain001(IBufferWriter<byte> destination, Pain001Message value)
    {
        Utf8JsonWriter w = RentJsonWriter(destination);
        w.WriteStartObject();
        w.WriteString(s_jsonMsgId, value.MsgId);
        w.WriteString(s_jsonCreDtTm, value.CreDtTm);
        w.WriteString(s_jsonDebtorName, value.DebtorName);
        w.WriteString(s_jsonDebtorIban, value.DebtorIban);
        w.WriteStartArray(s_jsonTransactions);
        foreach (Pain001Tx tx in value.Transactions)
        {
            w.WriteStartObject();
            w.WriteString(s_jsonInstructionId, tx.InstructionId);
            w.WriteString(s_jsonEndToEndId, tx.EndToEndId);
            w.WriteNumber(s_jsonAmount, tx.Amount);
            w.WriteString(s_jsonCurrency, tx.Currency);
            w.WriteString(s_jsonCreditorName, tx.CreditorName);
            w.WriteString(s_jsonCreditorIban, tx.CreditorIban);
            w.WriteString(s_jsonRemittanceInfo, tx.RemittanceInfo);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        w.Flush();
    }

    public static void WriteXmlPain001(IBufferWriter<byte> destination, Pain001Message value)
    {
        Utf8XmlWriter w = RentXmlWriter(destination);
        w.StartElement(s_xmlPainRoot);
        WriteElement(w, s_xmlMsgId, value.MsgId);
        WriteElement(w, s_xmlCreDtTm, value.CreDtTm);
        WriteElement(w, s_xmlDbtrNm, value.DebtorName);
        WriteElement(w, s_xmlDbtrIban, value.DebtorIban);
        w.StartElement(s_xmlTransactions);
        foreach (Pain001Tx tx in value.Transactions)
        {
            w.StartElement(s_xmlCdtTrfTxInf);
            WriteElement(w, s_xmlInstrId, tx.InstructionId);
            WriteElement(w, s_xmlEndToEndId, tx.EndToEndId);
            w.StartElement(s_xmlInstdAmt);
            w.TextValue(tx.Amount);
            w.EndElement();
            WriteElement(w, s_xmlCcy, tx.Currency);
            WriteElement(w, s_xmlCdtrNm, tx.CreditorName);
            WriteElement(w, s_xmlCdtrIban, tx.CreditorIban);
            WriteElement(w, s_xmlRmtInf, tx.RemittanceInfo);
            w.EndElement();
        }
        w.EndElement();
        w.EndElement();
        w.Complete();
    }

    private static void WriteElement(Utf8XmlWriter writer, XmlEncodedText name, string value)
    {
        writer.StartElement(name);
        writer.Text(value);
        writer.EndElement();
    }

    // ---- BCL XmlSerializer & DataContractSerializer via reusable MemoryStream ----

    public static void WriteBclXml<T>(IBufferWriter<byte> destination, BclXml.XmlSerializer serializer, T value)
    {
        MemoryStream ms = RentBclStream();
        using (var xw = XmlWriter.Create(ms, BclWriterSettings))
        {
            serializer.Serialize(xw, value, EmptyNamespaces);
        }
        destination.Write(ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }

    public static void WriteDcs<T>(IBufferWriter<byte> destination, DataContractSerializer serializer, T value)
    {
        MemoryStream ms = RentBclStream();
        using (var xw = XmlWriter.Create(ms, BclWriterSettings))
        {
            serializer.WriteObject(xw, value);
        }
        destination.Write(ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }

    public static T? ReadBclXml<T>(ReadOnlyMemory<byte> utf8Bytes, BclXml.XmlSerializer serializer)
    {
        MemoryStream ms = RentBclStream();
        ms.Write(utf8Bytes.Span);
        ms.Position = 0;
        using var xr = XmlReader.Create(ms, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return (T?)serializer.Deserialize(xr);
    }

    public static T? ReadStxSourceGen<T>(ReadOnlySpan<byte> utf8Bytes) =>
        XmlSerializer.Deserialize<T>(utf8Bytes, TfbXmlContext.Default);

    public static T? ReadStxReflection<T>(ReadOnlySpan<byte> utf8Bytes) =>
        XmlSerializer.Deserialize<T>(utf8Bytes, StxOptions);

    public static T? ReadStjSourceGen<T>(ReadOnlySpan<byte> utf8Bytes) =>
        JsonSerializer.Deserialize(utf8Bytes, (Stj.Metadata.JsonTypeInfo<T>)TfbJsonContext.Default.GetTypeInfo(typeof(T))!);

    public static T? ReadStjReflection<T>(ReadOnlySpan<byte> utf8Bytes) =>
        JsonSerializer.Deserialize<T>(utf8Bytes, StjOptions);

    // ---- STJ SourceGen helpers ----

    public static void WriteStjSourceGen<T>(IBufferWriter<byte> destination, T value, Stj.Metadata.JsonTypeInfo<T> typeInfo)
    {
        Utf8JsonWriter w = RentJsonWriter(destination);
        JsonSerializer.Serialize(w, value, typeInfo);
        w.Flush();
    }

    public static void WriteStjReflection<T>(IBufferWriter<byte> destination, T value)
    {
        Utf8JsonWriter w = RentJsonWriter(destination);
        JsonSerializer.Serialize(w, value, StjOptions);
        w.Flush();
    }
}
