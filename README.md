# BusLens Samples

A runnable .NET Aspire app that sends real traffic through the
[Azure Service Bus emulator](https://learn.microsoft.com/azure/service-bus-messaging/test-locally-with-service-bus-emulator)
and lets you watch it in [BusLens](https://github.com/irobin-dev/buslens).

It also answers a practical question: **can MassTransit and the plain Azure SDK run their full flow on the emulator
under Aspire?** Yes, with a few settings that are easy to miss. [docs/FINDINGS.md](docs/FINDINGS.md) has the
measurements, the settings and the pitfalls.

## What's inside

| Project | Role |
| --- | --- |
| `BusLensSample.AppHost` | Aspire app host: the emulator (plus its SQL Server), the Api, the Worker and BusLens |
| `BusLensSample.Api` | Minimal API that sends orders (`POST /orders`, `/orders/faulty`, `/orders/bulk`), with Swagger |
| `BusLensSample.Worker` | Consumes orders, publishes `OrderAccepted`, fails on demand to fill the error and dead-letter queues |
| `BusLensSample.Contracts` | Message types shared by the Api and the Worker |
| `BusLensSample.ServiceDefaults` | Aspire service defaults: health checks, OpenTelemetry |
| `BusLensSample.IntegrationTests` | End-to-end scenarios against a fresh emulator, per track |

BusLens runs from its public image `ghcr.io/irobin-dev/buslens`, wired in `AppHost.cs` with `AddContainer`.
The [`BusLens.Hosting`](https://github.com/irobin-dev/buslens) package does the same in one line.

## Requirements

- .NET 10 SDK
- Docker Desktop or Podman. The emulator needs about 2–4 GB of memory for itself and SQL Server. On Apple silicon with
  Podman, see [BusLens's Podman notes](https://github.com/irobin-dev/buslens/blob/main/docs/podman.md).

## Run it

```bash
dotnet run --project src/BusLensSample.AppHost
```

- **BusLens:** <http://localhost:5180>, also linked from the Aspire dashboard.
- **Api:** <http://localhost:5133/swagger>. Try `POST /orders/faulty?failTimes=99` to fill an `_error` queue.

The emulator keeps running between runs, so its messages survive a restart of the app host. Stop it from Docker or
Podman when you're done.

## Tracks

The app host runs one messaging stack at a time. Pick it with `Messaging:Track`:

| Track | What it runs |
| --- | --- |
| `MassTransitV8` (default) | MassTransit 8.5 (Apache 2.0) on the emulator |
| `MassTransitV9` | MassTransit 9 on the emulator. Needs a MassTransit licence (`MT_LICENSE`) and `-p:MassTransitMajor=9` |
| `Sdk` | The plain Azure SDK (`Azure.Messaging.ServiceBus`) on the emulator |
| `RabbitMq` | MassTransit 8 on RabbitMQ, for comparison |

```bash
dotnet run --project src/BusLensSample.AppHost -- Messaging:Track=Sdk
```

## Tests

```bash
SAMPLE_TRACK=MassTransitV8 dotnet test --project tests/BusLensSample.IntegrationTests
```

Each run starts its own emulator and gives BusLens a random port, so it doesn't clash with a running app.

## License

[MIT](LICENSE). The emulator and SQL Server images have their own licences, which you accept when you run them.
