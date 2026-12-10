# BusLens Samples

[![CI](https://github.com/irobin-dev/buslens-samples/actions/workflows/ci.yml/badge.svg)](https://github.com/irobin-dev/buslens-samples/actions/workflows/ci.yml)
[![Walkthrough](https://img.shields.io/badge/walkthrough-animated-5eead4)](https://irobin-dev.github.io/buslens-samples/)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A runnable .NET Aspire app that sends real traffic through the
[Azure Service Bus emulator](https://learn.microsoft.com/azure/service-bus-messaging/test-locally-with-service-bus-emulator)
and lets you watch it in [BusLens](https://github.com/irobin-dev/buslens).

It also answers a practical question: **can MassTransit and the plain Azure SDK run their full flow on the emulator
under Aspire?** Yes, with a few settings that are easy to miss. [docs/FINDINGS.md](docs/FINDINGS.md) has the
measurements, the settings and the pitfalls. To apply them to your own app, follow BusLens's
[MassTransit step-by-step guide](https://github.com/irobin-dev/buslens/blob/main/docs/masstransit-guide.md).

> **New here? Start with the walkthrough.** [Animated version](https://irobin-dev.github.io/buslens-samples/) ·
> [plain text](docs/walkthrough.md). What a queue, topic and subscription are, what happens to one order, which
> endpoint to call and where to look.

## What's inside

| Project | Role |
| --- | --- |
| `BusLensSample.AppHost` | Aspire app host: the emulator (plus its SQL Server), the Api, the Worker and BusLens |
| `BusLensSample.Api` | Minimal API that sends orders (`POST /orders`, `/orders/faulty`, `/orders/bulk`), with Swagger |
| `BusLensSample.Worker` | Consumes orders, publishes `OrderAccepted`, fails on demand to fill the error and dead-letter queues |
| `BusLensSample.Contracts` | Message types shared by the Api and the Worker |
| `BusLensSample.ServiceDefaults` | Aspire service defaults: health checks, OpenTelemetry |
| `BusLensSample.IntegrationTests` | End-to-end scenarios against a fresh emulator, per track |

## How BusLens is used here: the container image

BusLens is not part of this code. The app host runs its public image, `ghcr.io/irobin-dev/buslens:1.0.0`, next to the
emulator, with Docker or Podman. No package and no BusLens source are referenced. The wiring is a dozen lines at the
end of [`src/BusLensSample.AppHost/AppHost.cs`](src/BusLensSample.AppHost/AppHost.cs):

```csharp
builder.AddContainer("buslens", "irobin-dev/buslens", "1.0.0")
    .WithImageRegistry("ghcr.io")
    .WithHttpEndpoint(port: 5180, targetPort: 8080, name: "http")
    .WithEnvironment("ConnectionStrings__messaging", EmulatorConnectionString(messaging))      // emulator AMQP
    .WithEnvironment("ConnectionStrings__management", EmulatorConnectionString(management))   // emulator port 5300
    .WaitFor(sb)
    .WithHttpHealthCheck("/health");
```

Copy those lines into your own AppHost and you have BusLens. Without Aspire, the same image runs with one
`docker run` or `podman run`; every option is in BusLens's
**[container image reference](https://github.com/irobin-dev/buslens/blob/main/docs/container-image.md)**.

## Requirements

- .NET 10 SDK
- Docker Desktop or Podman. The emulator needs about 2–4 GB of memory for itself and SQL Server. On Apple silicon with
  Podman, see [BusLens's Podman notes](https://github.com/irobin-dev/buslens/blob/main/docs/podman.md).

## Run it

With Docker:

```bash
dotnet run --project src/BusLensSample.AppHost
```

With Podman, tell Aspire to use it:

```bash
ASPIRE_CONTAINER_RUNTIME=podman dotnet run --project src/BusLensSample.AppHost
```

Either way Aspire pulls and starts three images: the emulator, its SQL Server, and BusLens.

- **BusLens:** <http://localhost:5180>, also linked from the Aspire dashboard.
- **Api:** <http://localhost:5133/swagger>. Try `POST /orders/faulty?failTimes=99` to fill an `_error` queue.
- **Successful messages:** Service Bus deletes a message once it's handled, so BusLens can't show it. The topic
  `order-accepted` has a second subscription, `audit-sub`, that nobody reads: open it in BusLens to see a copy of every
  event, successful ones included.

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
