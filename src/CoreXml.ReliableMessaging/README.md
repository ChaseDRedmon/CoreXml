# CoreXml.ReliableMessaging

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

NativeAOT-compatible (`IsAotCompatible=true`) OASIS WS-ReliableMessaging (WS-RM 1.1/1.2) streaming UTF-8 header codec and bounded sequence lifecycle manager built directly on `Utf8XmlReader` and `Utf8XmlWriter`, targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml` only (zero `System.Xml` or third-party runtime dependencies)

## Usage

```csharp
using CoreXml.ReliableMessaging;

var manager = new WsRmSequenceManager();
WsRmCreateSequenceResponse created = manager.CreateSequence();
WsRmDeliveryResult first = manager.RecordInboundMessage(created.Identifier, 1);
WsRmDeliveryResult third = manager.RecordInboundMessage(created.Identifier, 3); // Buffered
WsRmDeliveryResult second = manager.RecordInboundMessage(created.Identifier, 2); // Delivers 2, 3 in order
WsRmSequenceAcknowledgement ack = manager.BuildAcknowledgement(created.Identifier);

byte[] wire = WsRmHeaderCodec.SerializeSequenceAcknowledgement(ack);
WsRmHeaderSet parsed = WsRmHeaderCodec.Parse(wire);
```

## Features

- Streaming UTF-8 codec (`WsRmHeaderCodec`) for `CreateSequence`, `CreateSequenceResponse`, `Sequence`, `SequenceAcknowledgement`, `AckRequested`, `CloseSequence`, and `TerminateSequence` (bare headers or wrapped in SOAP 1.1/1.2 `Header`).
- Bounded sequence manager (`WsRmSequenceManager`) with acknowledgements, gap/Nack reporting, duplicate suppression, in-order delivery draining, outbound ack tracking, and close/terminate lifecycle transitions.
- Hard caps on header bytes, XML depth, identifier length, active sequences, window size, acknowledgement range count, Nack count, and `MaxMessageNumber` with `ulong` overflow safety.
- Rejects DTD/XXE declarations fail-closed and skips unknown extension child elements safely.

## Documentation

- [OASIS WS-ReliableMessaging 1.2](https://docs.oasis-open.org/ws-rx/wsrm/200702/wsrm-1.2-spec-os.html)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
