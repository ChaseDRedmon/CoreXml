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
            public string GetCombined(SimpleComplex c, int n) => c.A.ToString() + c.B + n;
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
}
