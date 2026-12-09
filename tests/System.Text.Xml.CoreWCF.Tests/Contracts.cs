// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// Contracts + service implementations for the standalone System.Text.Xml.CoreWCF
// adapter interop tests.
//
//   - Server (CoreWCF) uses CoreWCF.* attributes. The adapter is opted in per
//     interface via [UseSystemTextXml] (System.Text.Xml.CoreWCF).
//   - Client uses the standard System.ServiceModel client (BCL XmlSerializer).
//
// Both sides share the same complex types and namespaces so they are wire-compatible.
// CoreWCF package types are fully qualified with global::CoreWCF to avoid the
// name clash with the adapter's System.Text.Xml.CoreWCF namespace.
using System;
using System.Text.Xml.CoreWCF;

namespace System.Text.Xml.CoreWCF.Tests
{
    // ---- Shared complex types (flat scalar fields) ----
    public class SimpleComplex
    {
        public int A { get; set; }
        public string B { get; set; }
    }

    // Implements every System.Text.Xml lifecycle callback so the adapter's rebuilt part
    // metadata must preserve them (finding #7 regression target). CallbackTotal is
    // test-observation state, reset by the observing test.
    public class LifecycleComplex :
        global::System.Text.Xml.Serialization.IXmlOnSerializing,
        global::System.Text.Xml.Serialization.IXmlOnSerialized,
        global::System.Text.Xml.Serialization.IXmlOnDeserializing,
        global::System.Text.Xml.Serialization.IXmlOnDeserialized
    {
        public static int CallbackTotal;

        public int Value { get; set; }

        public void OnSerializing() => CallbackTotal++;
        public void OnSerialized() => CallbackTotal++;
        public void OnDeserializing() => CallbackTotal++;
        public void OnDeserialized() => CallbackTotal++;
    }

    // Exercises the creator-plan leg of the finding #7 rebuild: a parameterized constructor
    // with member-matching parameters must still bind through rebuilt part metadata (the
    // legacy 5-arg path dropped creator plans). Get-only properties make the plan load-bearing.
    public class CtorComplex
    {
        public CtorComplex(int Known, string Label)
        {
            this.Known = Known;
            this.Label = Label;
        }

        public int Known { get; }
        public string Label { get; }
    }

    // Exercises the XmlUnmappedMemberHandling leg of the finding #7 rebuild: the Skip policy
    // declared on the type must survive so unknown members are ignored. The engine default is
    // lenient, so the paired StrictComplex (Disallow) below is what discriminates policy loss.
    [global::System.Text.Xml.Serialization.XmlUnmappedMemberHandlingAttribute(global::System.Text.Xml.XmlUnmappedMemberHandling.Skip)]
    public class LenientComplex
    {
        public int Known { get; set; }
    }

    // Counterpart of LenientComplex with the opposite declared policy: the pair discriminates
    // whether the adapter's rebuilt metadata preserved type-level policies at all (the engine
    // default alone is lenient, so Skip-vs-default would prove nothing).
    [global::System.Text.Xml.Serialization.XmlUnmappedMemberHandlingAttribute(global::System.Text.Xml.XmlUnmappedMemberHandling.Disallow)]
    public class StrictComplex
    {
        public int Known { get; set; }
    }

    // Enum shared by the scalar wire conformance and socket tests.
    public enum WireColor { Red = 0, Green = 1, Blue = 2 }
    // Complex body part carrying an enum member: exercises the adapter's delegation of
    // complex-part serialization to the core scalar codec (#365 item 5).
    public class EnumBodyHolder { public WireColor E { get; set; } }

    public class AllPrimitives
    {
        public byte Byte { get; set; }
        public short Short { get; set; }
        public int Int { get; set; }
        public long Long { get; set; }
        public float Float { get; set; }
        public double Double { get; set; }
        public decimal Decimal { get; set; }
        public string String { get; set; }
        public bool Bool { get; set; }
        public DateTime DateTime { get; set; }
        public TimeSpan TimeSpan { get; set; }
    }

    public class NestedComplex
    {
        public SimpleComplex Inner { get; set; }
        public string Label { get; set; }
        public int Count { get; set; }
        public double Ratio { get; set; }
    }

    // ---- Body service: server contract (CoreWCF) ----
    namespace Server
    {
        // [UseSystemTextXml] opts each operation of this contract into the STX adapter.
        // CoreWCF discovers IOperationBehavior attributes on the operation method
        // (not on the contract), so the attribute is applied per operation.
        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
        [global::CoreWCF.XmlSerializerFormat]
        public interface ITypeService
        {
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] byte GetByte(byte b);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] short GetShort(short s);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] int GetInt(int n);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] long GetLong(long n);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] float GetFloat(float f);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] double GetDouble(double d);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] decimal GetDecimal(decimal d);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] string GetString(string s);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] bool GetBool(bool b);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] DateTime GetDateTime(DateTime dt);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] TimeSpan GetTimeSpan(TimeSpan ts);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] SimpleComplex GetSimple(SimpleComplex c);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] AllPrimitives GetAllPrimitives(AllPrimitives p);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] NestedComplex GetNested(NestedComplex c);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] string GetCombined(SimpleComplex c, int n);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] string Ping();
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] char GetChar(char c);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] ushort GetUShort(ushort v);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] uint GetUInt(uint v);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] ulong GetULong(ulong v);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] sbyte GetSByte(sbyte v);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] WireColor GetColor(WireColor c);
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] int? GetNullableInt(int? v);
        }

        // Server implementation: pure echo.
        public class StxTypeService : ITypeService
        {
            public byte GetByte(byte b) => b;
            public short GetShort(short s) => s;
            public int GetInt(int n) => n;
            public long GetLong(long n) => n;
            public float GetFloat(float f) => f;
            public double GetDouble(double d) => d;
            public decimal GetDecimal(decimal d) => d;
            public string GetString(string s) => s;
            public bool GetBool(bool b) => b;
            public DateTime GetDateTime(DateTime dt) => dt;
            public TimeSpan GetTimeSpan(TimeSpan ts) => ts;
            public SimpleComplex GetSimple(SimpleComplex c) => c;
            public AllPrimitives GetAllPrimitives(AllPrimitives p) => p;
            public NestedComplex GetNested(NestedComplex c) => c;
            public string GetCombined(SimpleComplex c, int n) => c.A.ToString(System.Globalization.CultureInfo.InvariantCulture) + c.B + n;
            public string Ping() => "pong";
            public char GetChar(char c) => c;
            public ushort GetUShort(ushort v) => v;
            public uint GetUInt(uint v) => v;
            public ulong GetULong(ulong v) => v;
            public sbyte GetSByte(sbyte v) => v;
            public WireColor GetColor(WireColor c) => c;
            public int? GetNullableInt(int? v) => v;
        }
    }

    // ---- Body service: client contract (standard WCF) ----
    namespace Client
    {
        [System.ServiceModel.ServiceContract(Namespace = "http://tempuri.org/")]
        [System.ServiceModel.XmlSerializerFormat]
        public interface ITypeService
        {
            [System.ServiceModel.OperationContract] byte GetByte(byte b);
            [System.ServiceModel.OperationContract] short GetShort(short s);
            [System.ServiceModel.OperationContract] int GetInt(int n);
            [System.ServiceModel.OperationContract] long GetLong(long n);
            [System.ServiceModel.OperationContract] float GetFloat(float f);
            [System.ServiceModel.OperationContract] double GetDouble(double d);
            [System.ServiceModel.OperationContract] decimal GetDecimal(decimal d);
            [System.ServiceModel.OperationContract] string GetString(string s);
            [System.ServiceModel.OperationContract] bool GetBool(bool b);
            [System.ServiceModel.OperationContract] DateTime GetDateTime(DateTime dt);
            [System.ServiceModel.OperationContract] TimeSpan GetTimeSpan(TimeSpan ts);
            [System.ServiceModel.OperationContract] SimpleComplex GetSimple(SimpleComplex c);
            [System.ServiceModel.OperationContract] AllPrimitives GetAllPrimitives(AllPrimitives p);
            [System.ServiceModel.OperationContract] NestedComplex GetNested(NestedComplex c);
            [System.ServiceModel.OperationContract] string GetCombined(SimpleComplex c, int n);
            [System.ServiceModel.OperationContract] string Ping();
            [System.ServiceModel.OperationContract] char GetChar(char c);
            [System.ServiceModel.OperationContract] ushort GetUShort(ushort v);
            [System.ServiceModel.OperationContract] uint GetUInt(uint v);
            [System.ServiceModel.OperationContract] ulong GetULong(ulong v);
            [System.ServiceModel.OperationContract] sbyte GetSByte(sbyte v);
            [System.ServiceModel.OperationContract] WireColor GetColor(WireColor c);
            [System.ServiceModel.OperationContract] int? GetNullableInt(int? v);
        }
    }

    // ---- Header service: message-contract classes (server/CoreWCF) ----
    namespace Server
    {
        [global::CoreWCF.MessageContract]
        public class HeaderRequest
        {
            [global::CoreWCF.MessageBodyMember] public string Text { get; set; }
            [global::CoreWCF.MessageHeader(Name = "DevKey", Namespace = "http://EchoNamespace.org/Echo")] public string APIKey { get; set; }
        }

        [global::CoreWCF.MessageContract]
        public class HeaderResponse
        {
            [global::CoreWCF.MessageBodyMember] public string Text { get; set; }
            [global::CoreWCF.MessageHeader(Name = "EchoKey", Namespace = "http://EchoNamespace.org/Echo")] public string EchoKey { get; set; }
        }

        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
        [global::CoreWCF.XmlSerializerFormat]
        public interface IHeaderService
        {
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] HeaderResponse EchoHeader(HeaderRequest req);
        }

        public class StxHeaderService : IHeaderService
        {
            public HeaderResponse EchoHeader(HeaderRequest req)
            {
                return new HeaderResponse { Text = req.Text, EchoKey = req.APIKey };
            }
        }

        // Service with a header whose MustUnderstand setting is non-default. The adapter
        // rejects this; it is used to prove CoreWCF actually discovers and applies the
        // adapter (the stock formatter would silently process the header instead).
        [global::CoreWCF.MessageContract]
        public class BadHeaderRequest
        {
            [global::CoreWCF.MessageBodyMember] public string Text { get; set; }
            [global::CoreWCF.MessageHeader(Name = "DevKey", Namespace = "http://EchoNamespace.org/Echo", MustUnderstand = true)] public string APIKey { get; set; }
        }

        [global::CoreWCF.MessageContract]
        public class BadHeaderResponse
        {
            [global::CoreWCF.MessageBodyMember] public string Text { get; set; }
        }

        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
        [global::CoreWCF.XmlSerializerFormat]
        public interface IBadHeaderService
        {
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] BadHeaderResponse Echo(BadHeaderRequest req);
        }

        public class StxBadHeaderService : IBadHeaderService
        {
            public BadHeaderResponse Echo(BadHeaderRequest req) => new BadHeaderResponse { Text = req.Text };
        }

        // Mixed service: one operation opted into the STX adapter ([UseSystemTextXml]) and
        // one left on the stock formatter. Used to assert per-operation formatter selection
        // and to prove the opt-in does not leak onto the stock operation.
        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
        [global::CoreWCF.XmlSerializerFormat]
        public interface IMixedService
        {
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] int GetOptedIn(int n);
            [global::CoreWCF.OperationContract] int GetStock(int n);
        }

        public class MixedService : IMixedService
        {
            public int GetOptedIn(int n) => n;
            public int GetStock(int n) => n;
        }
    }

    // ---- Header service: client contract (standard WCF) ----
    namespace Client
    {
        [System.ServiceModel.MessageContract]
        public class HeaderRequest
        {
            [System.ServiceModel.MessageBodyMember] public string Text { get; set; }
            [System.ServiceModel.MessageHeader(Name = "DevKey", Namespace = "http://EchoNamespace.org/Echo")] public string APIKey { get; set; }
        }

        [System.ServiceModel.MessageContract]
        public class HeaderResponse
        {
            [System.ServiceModel.MessageBodyMember] public string Text { get; set; }
            [System.ServiceModel.MessageHeader(Name = "EchoKey", Namespace = "http://EchoNamespace.org/Echo")] public string EchoKey { get; set; }
        }

        [System.ServiceModel.ServiceContract(Namespace = "http://tempuri.org/")]
        [System.ServiceModel.XmlSerializerFormat]
        public interface IHeaderService
        {
            [System.ServiceModel.OperationContract] HeaderResponse EchoHeader(HeaderRequest req);
        }

        [System.ServiceModel.ServiceContract(Namespace = "http://tempuri.org/")]
        [System.ServiceModel.XmlSerializerFormat]
        public interface IMixedService
        {
            [System.ServiceModel.OperationContract] int GetOptedIn(int n);
            [System.ServiceModel.OperationContract] int GetStock(int n);
        }
    }
    // ---- Task service: verifies [XmlSerializerFormat] discovery on Task-returning methods.
    // The attribute sits on the operation method only (no contract-level attribute), which is
    // the shape CoreWCF exposes for TAP operations: SyncMethod is null and the attribute is
    // discovered on TaskMethod. ----
    namespace TaskServer
    {
        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
        public interface ITaskService
        {
            [UseSystemTextXml]
            [global::CoreWCF.XmlSerializerFormat]
            [global::CoreWCF.OperationContract] System.Threading.Tasks.Task<int> GetIntAsync(int n);
        }

        public class StxTaskService : ITaskService
        {
            public System.Threading.Tasks.Task<int> GetIntAsync(int n) => System.Threading.Tasks.Task.FromResult(n * 2);
        }
    }

    namespace TaskClient
    {
        [System.ServiceModel.ServiceContract(Namespace = "http://tempuri.org/")]
        [System.ServiceModel.XmlSerializerFormat]
        public interface ITaskService
        {
            [System.ServiceModel.OperationContract]
            System.Threading.Tasks.Task<int> GetIntAsync(int n);
        }
    }

    // ---- Encoded marker: exercises the encoded-use rejection at validation time. The adapter
    // does not implement the stock formatter's encoding contributions, so it must reject this
    // contract at host start instead of silently mis-serializing. ----
    namespace EncodedContracts
    {
        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
        [global::CoreWCF.XmlSerializerFormat(Use = global::CoreWCF.OperationFormatUse.Encoded)]
        public interface IEncodedService
        {
            [UseSystemTextXml]
            [global::CoreWCF.OperationContract] string Echo(string s);
        }
    }
}