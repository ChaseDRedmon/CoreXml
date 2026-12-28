# CoreXml Runnable Samples

Each project under `samples/` is self-contained, uses **100% synthetic data**, builds cleanly with `TreatWarningsAsErrors=true` on `net10.0` and `net11.0`, and is smoke-verified in CI via `CoreXml.Samples.slnx`.

| Sample | Demonstrates | Run |
| --- | --- | --- |
| [`CoreXml.AspNetCore.Sample`](CoreXml.AspNetCore.Sample/) | ASP.NET Core MVC formatters (`AddCoreXmlFormatters`) + Minimal API `BodyReader`/`BodyWriter` streaming with `AllowSynchronousIO = false` and `CoreXml.Http` client round-trip (`--serve` keeps Kestrel open) | `dotnet run --project samples/CoreXml.AspNetCore.Sample -c Release -f net10.0` |
| [`CoreXml.CoreWCF.Sample`](CoreXml.CoreWCF.Sample/) | Opt-in `[UseCoreXml]` CoreWCF SOAP sample with stock `System.ServiceModel` client (also consumed verbatim by `tests/CoreXml.PublishSmoke/verify_packages.py`) | `dotnet run --project samples/CoreXml.CoreWCF.Sample -c Release -f net10.0` |
| [`CoreXml.CoreWCF.WsSecurity.Sample`](CoreXml.CoreWCF.WsSecurity.Sample/) | CoreWCF `DataContract` source generation (`UseDataContractAttributes = true`) on SOAP 1.1 & 1.2 plus pre-dispatch `UseCoreXmlWsSecurity` (`Soap12SignedBodyAndTimestampStrictClassicalV1`, RSA-3072, replay cache) | `dotnet run --project samples/CoreXml.CoreWCF.WsSecurity.Sample -c Release -f net10.0` |
| [`CoreXml.NativeAot.Sample`](CoreXml.NativeAot.Sample/) | Zero-warning NativeAOT `XmlSerializerContext` (nested types, unwrapped lists, `List<int?>`, `[XmlPolymorphic]`) + direct `Utf8XmlWriter`/`Utf8XmlReader` token I/O | `dotnet run --project samples/CoreXml.NativeAot.Sample -c Release -f net10.0` |
| [`CoreXml.Streaming.Sample`](CoreXml.Streaming.Sample/) | Constant-memory `PipeReader`/`PipeWriter` streaming via `SerializeAsyncEnumerable`/`DeserializeAsyncEnumerable` (`WrappedDocument` & `0x1E` `FramedDocuments`) plus resumable `Utf8XmlReader` (`--count N`) | `dotnet run --project samples/CoreXml.Streaming.Sample -c Release -f net10.0` |
| [`CoreXml.CryptoAndVerticals.Sample`](CoreXml.CryptoAndVerticals.Sample/) | XMLDSig 1.1 enveloped sign/verify (`VerifiedXmlSelection`), SAML 2.0 + replay rejection, FHIR R4 XML↔JSON (`XmlJsonTranscoder.ForFhirR4Directory()`), and ISO 20022 `pain.001.001.09` validate/sign/verify | `dotnet run --project samples/CoreXml.CryptoAndVerticals.Sample -c Release -f net10.0` |

## Build All Samples

```sh
dotnet build CoreXml.Samples.slnx -c Release
```

## Publish NativeAOT Sample

```sh
dotnet publish samples/CoreXml.NativeAot.Sample/CoreXml.NativeAot.Sample.csproj \
  -c Release -f net10.0 -r linux-x64 --self-contained true -p:EnableNativeAotPublish=true \
  -o artifacts/nativeaot-sample
./artifacts/nativeaot-sample/CoreXml.NativeAot.Sample
```
