# Findings

What we learned running the Azure Service Bus emulator with MassTransit and .NET Aspire (measured December 2026).

## Verdict

**Go.** MassTransit **v8.5.12** (free, Apache 2.0) runs the full flow on the emulator under Aspire,
with MassTransit creating its own topology through port 5300. Two non-obvious settings are needed
(see "Required configuration"). Without them, fault handling breaks silently.

## Environment

- macOS 27.0.1, Apple Silicon (arm64); Docker Desktop, engine 29.7.2
- .NET SDK 10.0.302
- Aspire 17.0.1 (`Aspire.AppHost.Sdk`, `Aspire.Hosting.Azure.ServiceBus`, `Aspire.Hosting.RabbitMQ`, `Aspire.Azure.Messaging.ServiceBus`, `Aspire.Hosting.Testing`)
- Emulator image `mcr.microsoft.com/azure-messaging/servicebus-emulator:2.0.1`, SQL `mcr.microsoft.com/mssql/server:2022-latest`
- Azure.Messaging.ServiceBus 7.21.0
- MassTransit 8.5.12 (Track B, C) and 9.3.0 (Track A)
- Message viewers compared during the evaluation: SolidCode.Aspire.Hosting.ServiceBusViewer 17.0.0 (app v1.3.0) and QueueView.Hosting 1.0.1; both since replaced by BusLens
- xunit.v3 4.0.4 on Microsoft.Testing.Platform

## Results

All scenarios are automated in `tests/BusLensSample.IntegrationTests` and were run per track with
`SAMPLE_TRACK=<track> dotnet test --project tests/BusLensSample.IntegrationTests` (default track MassTransitV8; add `-p:MassTransitMajor=9` to the build for v9).

| Track | T1 start-up | T2 queue | T3 topic | T4 retry | T5 dead-letter | T6 trace | T7 bulk 50 | Notes |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 0 Azure SDK | ✅ | ✅ | ✅ | ✅ | ✅ native DLQ after 3 deliveries | ✅ | ✅ | Needs the Azure SDK ActivitySource switch for T6 |
| A MassTransit v9.3.0 | ❌ | – | – | – | – | – | – | **Not tested:** no licence. Bus fails start-up: "License must be specified with SetLicense/SetLicenseLocation or by setting the MT_LICENSE/MT_LICENSE_PATH environment variables" |
| B MassTransit v8.5.12 | ✅ | ✅ | ✅ | ✅ | ✅ `faulty-order_error` after 4 attempts | ✅ | ✅ | Topology **on**, created by MassTransit via port 5300 |
| C RabbitMQ (MT v8) | ✅ | ✅ | ✅ | ✅ | ✅ `faulty-order_error` after 4 attempts | ✅ | ✅ | Not needed, since Track B works |

Recommended track (B) only:

| ID | Result |
| --- | --- |
| T8 restart | `docker restart` of the emulator: healthy again in ~4 s; Api and Worker stay healthy and **reconnect without a restart**; next order processed in 3 s. **Lost:** every entity not in the Aspire-generated config (`faulty-order_error`, the Fault topics) and every message, including dead-lettered ones. MassTransit re-creates its entities on demand. The first failed message after a restart needed one extra delivery (8 attempts instead of 4) because the move to the vanished `_error` queue failed once. No message was lost. |
| T9 automated test | ✅ `SubmitOrder_FlowsThroughToNotification` and the other 4 scenarios pass from a clean (session-lifetime) emulator; one run takes about 1–2 min including emulator start-up. |

T6 was verified by trace ID: the Api's request trace ID is the current trace in both the `SubmitOrder`
and the `OrderAccepted` consumer, on all three working tracks. Not checked by eye in the dashboard UI
(the dashboard telemetry HTTP API returned 401 to a scripted login).

## Required configuration (Track B)

1. **Admin connection string on port 5300.** Aspire 17.0.1 still exposes none (aspire#14041). The AppHost builds
   `sb-admin` from the emulator's `emulatorhealth` endpoint, which maps container port 5300:
   `Endpoint=sb://{host}:{port};SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;`
2. **Give MassTransit both clients.** `cfg.Host(new Uri("sb://localhost/"), new ServiceBusClient(sb), new ServiceBusAdministrationClient(sbAdmin))`.
   This overload exists in v8 and v9; with it v8 honours `UseDevelopmentEmulator` (no port 443 problem).
3. **Cap entity TTL at 1 hour.** `MassTransit.AzureServiceBusTransport.Defaults.DefaultMessageTimeToLive = TimeSpan.FromHours(1)` (and `BasicMessageTimeToLive`).
   MassTransit creates entities with a 366-day TTL; the emulator rejects that with
   `400 SubCode=40000 The value supplied must be between 00:00:01 and 01:00:00 (Parameter 'DefaultMessageTimeToLive')`.
   Queues and subscriptions declared in Aspire are unaffected, so the happy path works without this. Only
   `faulty-order_error` and the `Fault<T>` topics fail. Symptoms without it: the Fault topic creation retries every
   ~10 s with nothing logged above Debug, and failed messages end up in the native DLQ after 12 attempts instead of the `_error` queue.
4. Commands: `ConfigureConsumeTopology = false` on receive endpoints. Events: `SubscriptionEndpoint<T>("notification-sub")`
   and `Message<OrderAccepted>(m => m.SetEntityName("order-accepted"))`. No auto-forwarding is needed.
5. Track 0 only: `AppContext.SetSwitch("Azure.Experimental.EnableActivitySource", true)`. Aspire does not set it,
   and without it the SDK emits no spans.

## Errors and fixes

| # | Error | Cause | Fix |
| --- | --- | --- | --- |
| 1 | First run: AppHost failed to start | Docker Desktop not running | Started Docker |
| 2 | `dotnet test`: "Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK" | xunit.v3 4.x uses MTP | `global.json` `"test": { "runner": "Microsoft.Testing.Platform" }` |
| 3 | Track 0 T6: consumers had no trace ID | Azure SDK ActivitySource is experimental and off | AppContext switch (above) |
| 4 | Track A: bus unhealthy, licence error | MassTransit v9 needs a licence | None; record as not tested |
| 5 | Track B T5: failed message disappeared from `faulty-order`, no `_error` queue | MassTransit stuck creating Fault topics (TTL 366 days rejected) | TTL cap (above). Slashes and upper case in names were checked and are **not** a problem: the emulator accepts both, stores names lower-cased, and supports subscription `ForwardTo`. |
| 6 | One `dotnet test` run exited with code 139 (crash) 1 s into AppHost start-up, zero tests run | Unknown; did not reproduce. It happened right after force-killing leftover Api/Worker processes from a manual run | Re-ran: 5/5 pass |

## Other observations

- **MaxDeliveryCount is 3, not 10.** Aspire generates the emulator config with `MaxDeliveryCount: 3` for declared queues and subscriptions.
- **Emulator runtime counts are unreliable.** `GetQueuesRuntimePropertiesAsync` reported `active=0` for `faulty-order_error` while a peek returned the message. Do not use counts in tests; peek instead.
- The emulator logs a harmless warning: namespace `sb` is replaced by `sbemulatorns`.
- SQL Server ran on Apple Silicon **without** Rosetta.
- `ContainerLifetime.Persistent` works: the emulator survives AppHost restarts, and with the emulator already running the AppHost is healthy in ~15 s.
- Aspire's SQL health check logs `SqlException ... pre-login handshake` several times while SQL starts. This is noise, not a failure.
- Aspire 17 marks `Aspire.AppHost.Sdk` (ASPIRE012) and `AddProject<T>` (CS0618) obsolete in favour of `Microsoft.NET.Sdk` + `AddDotnetProject(name, path)`. The sample keeps the old API, which still works; migrate in the real project.
- MassTransit v9.3.0 has `EmulatorHost(...)` and recognises emulator connection strings, but this was not exercised (no licence).
- **Message viewers** (tested on Track B with the Worker stopped, messages seeded in each location):

  | Capability | QueueView.Hosting 1.0.1 (`sb-viewer`) | SolidCode.Aspire.Hosting.ServiceBusViewer 17.0.0 (`sb-explorer`, app v1.3.0) |
  | --- | --- | --- |
  | List entities | ❌ "Queue listing is not supported by this ServiceBus instance" (on emulator 2.0.1) | ✅ All queues, topics and subscriptions, MassTransit-created ones included (uses port 5300) |
  | Peek a queue (`submit-order`) | ✅ by typed name | ✅ |
  | Peek MassTransit `_error` queue | ✅ by typed name | ✅ |
  | Peek a subscription (`notification-sub`) | ❌ HTTP 500 | ✅ |
  | Peek native dead-letter queue | ❌ HTTP 500 | ✅ with `deadLetterReason` and description |
  | Republish from dead-letter queue | ❌ | ✅ verified: message moved from DLQ back to `submit-order` |
  | Also | read-only | receive, send, drop DLQ messages; entity message counts not shown on the emulator |
  | Apple Silicon | runs natively | image is **linux/amd64 only**: needs `.WithContainerRuntimeArgs("--platform", "linux/amd64")` (runs under Docker's x64 emulation) |

  **Superseded: both viewers have been replaced by [BusLens](https://github.com/irobin-dev/buslens)** (image `ghcr.io/irobin-dev/buslens:1.0.0`, wired in `AppHost.cs` with
  `AddContainer`, opens on <http://localhost:5180>; the `BusLens.Hosting` package does the same in one line).
  Why: we wanted a viewer built only on Microsoft packages, pinned to a version, native on Apple silicon and limited to
  the emulator. BusLens uses only Microsoft packages (Azure.Messaging.ServiceBus, Fluent UI Blazor) plus its own code,
  refuses any connection string that isn't the emulator, and adds what the viewers lacked: live counts, search across all
  entities, one-click resend of MassTransit `_error` and dead-letter messages, send/clone, deep links and dark mode.
  The emulator's runtime counts are unreliable, so counts come from peeking (capped at 5000, shown as "5000+").
- **The emulator throttles the whole namespace when anything reads too much.** Peeking more than ~100 messages a second,
  or ~1,000 in one burst, returns `ServiceBusy` (50002) and the SDK backs off ~10 s, for every client, the app under test
  included. Sends count too: bulk-sending flat out trips it. Measured (emulator 2.0.1): 500 in one burst and 40/s for
  2 minutes were clean; 1,000 in one burst, 100/s, and 50/s plus bursts over minutes of searching were not. The first
  Message Explorer re-peeked every message every second, so with ~150 messages on the bus, Live alone halved the app's
  throughput and caused 13 s stalls (2,000 messages: one round trip took 83 s). It now counts incrementally and shares a
  peek budget (40/s, burst 300, with reserves so clicks stay instant); see `PeekBudget` and `SubQueueTracker`.
  Anything else that reads or sends in bulk against the emulator (load tests, seeding scripts) should pace itself the same way.
- Messages on the emulator expire after **1 hour** by default (queue default TTL), which matters for long manual tests.
- FluentAssertions is not used: v8 is commercially licensed, and plain xUnit asserts are enough.

## Answers to the open questions

- Faults go to MassTransit's own `<queue>_error` queue (after 1 + 3 immediate retries), not the native DLQ. The same happens on the emulator once the TTL cap is in place. Track 0 (no MassTransit) uses the native DLQ.
- Aspire 17.0.1 does not expose port 5300 as a connection string; the endpoint is named `emulatorhealth`.
- Still open: which MassTransit version the target project uses, whether a v9 licence is available, and whether the test should run in CI (it needs Docker on the agent; one run takes about 1–2 min).

## How to run

```bash
cd BusLens.Samples
# Track B (recommended, and the default: MassTransit v8)
dotnet run --project src/BusLensSample.AppHost
dotnet test --project tests/BusLensSample.IntegrationTests
# Another track
dotnet run --project src/BusLensSample.AppHost -- Messaging:Track=Sdk
SAMPLE_TRACK=Sdk dotnet test --project tests/BusLensSample.IntegrationTests
```

Tracks: `MassTransitV8` (default), `Sdk`, `MassTransitV9` (needs `MT_LICENSE` and `-p:MassTransitMajor=9`), `RabbitMq`.
BusLens opens on http://localhost:5180 (also linked from the Aspire dashboard); its animated guide is at http://localhost:5180/guide (the `?` button).
Api `POST /orders`, `POST /orders/faulty?failTimes=N`, `POST /orders/bulk?count=N` on http://localhost:5133;
Worker `GET /processed`, `GET /faulty/{id}` on http://localhost:5140.
Swagger UI (Development only): http://localhost:5133/swagger and http://localhost:5140/swagger, also linked from each resource in the Aspire dashboard.
The Api's Swagger also has dev-only test helpers: `POST /test-helpers/publish-order-accepted` and `POST /test-helpers/dead-letter-next` (moves the next waiting queue message to the native dead-letter queue; stop the worker first).

## Recommendation

Use MassTransit v8 on the Service Bus emulator for local development and CI, with the five settings above in a
shared `AddSampleMessaging`-style extension used only when the connection string has `UseDevelopmentEmulator=true`.
Keep RabbitMQ as a fallback only; it adds nothing now that the emulator works. If you move to MassTransit v9
(licensed), repeat Track A: the same `Host(uri, client, adminClient)` overload and TTL defaults exist there.
Known limits: v8 receives only security and critical fixes; emulator state (and MassTransit-created entities)
is lost on container restart; the emulator has no SLA and is for dev and CI only.
