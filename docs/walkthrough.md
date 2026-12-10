# Walkthrough: what this sample does, in plain words

> Prefer pictures? The same walkthrough, animated: **<https://irobin-dev.github.io/buslens-samples/>**

This sample is a tiny online shop with no shop. Someone places an order, a background worker handles it, and the
worker tells the rest of the system "this order was accepted". Every hand-off goes through
**Azure Service Bus** (running locally in the official emulator), and **BusLens** lets you watch the messages move.

## 1. The words you need

| Word | Think of it as | In this sample |
| --- | --- | --- |
| **Message** | A letter. A small piece of JSON with an envelope (id, time, headers). | `SubmitOrder`, `OrderAccepted`, `SubmitFaultyOrder` |
| **Queue** | A to-do list with **one** reader. Each message is handled once, by one worker. Messages wait in line until someone takes them. | `submit-order`, `faulty-order` |
| **Topic** | A notice board. You pin a message once; you don't know or care who reads it. | `order-accepted` |
| **Subscription** | One reader's copy of the notice board. Every subscription gets its **own copy** of every message on the topic. | `notification-sub` and `audit-sub` (both on `order-accepted`) |
| **Command** | "Please do this." Sent to one queue. | `SubmitOrder` → `submit-order` |
| **Event** | "This happened." Published to a topic; zero, one or many listeners. | `OrderAccepted` → `order-accepted` |
| **Consumer** | The code that reads a message and does the work. | `SubmitOrderConsumer`, `OrderAcceptedConsumer`, `FaultyOrderConsumer` |
| **Retry** | If a consumer throws, MassTransit tries again right away. Here: 3 retries, so **4 attempts** in total. | All three consumers |
| **`_error` queue** | Where MassTransit parks a message that failed every attempt, with the exception in its headers. | `faulty-order_error`, `notification-sub_error` |
| **Dead-letter queue (DLQ)** | Service Bus's own "can't deliver" pile, built into every queue and subscription. | Filled on purpose by a test helper |

## 2. Who's who

```text
            ┌─────────┐  SubmitOrder   ┌──────────────┐            ┌──────────┐
  you ──▶  │   Api   │ ─────────────▶ │ submit-order │ ─────────▶ │  Worker  │
 (Swagger)  │  :5133  │                │   (queue)    │            │  :5140   │
            └─────────┘                └──────────────┘            └────┬─────┘
                 │  SubmitFaultyOrder   ┌──────────────┐                 │ publishes
                 └────────────────────▶ │ faulty-order │ ──────▶ Worker  │ OrderAccepted
                                        │   (queue)    │                 ▼
                                        └──────┬───────┘        ┌────────────────┐
                                  fails 4×     │                │ order-accepted │ (topic)
                                               ▼                └───────┬────────┘
                                   ┌────────────────────┐               │ copy
                                   │ faulty-order_error │               ▼
                                   └────────────────────┘     ┌──────────────────┐
                                                              │ notification-sub │ ──▶ Worker
                                                              │  (subscription)  │
                                                              ├──────────────────┤
                                                              │    audit-sub     │  nobody reads it:
                                                              │  (subscription)  │  every event stays
                                                              └──────────────────┘
   BusLens (:5180) watches every box above, live.
```

| Piece | What it is | Port |
| --- | --- | --- |
| **Api** | Takes your HTTP request and turns it into a message. It never does the work itself. | <http://localhost:5133/swagger> |
| **Worker** | Reads the messages and does the work. Also shows what it has processed. | <http://localhost:5140/swagger> |
| **Service Bus emulator** | The message broker, in a container (plus its SQL Server). | 5672 (messages), 5300 (management) |
| **BusLens** | A web UI that shows every queue, topic and subscription with their messages. | <http://localhost:5180> |
| **Aspire dashboard** | Starts everything; shows logs, traces and health. | Link printed when you run the app |

## 3. What happens to one order

1. You call `POST /orders` on the Api.
2. The Api **sends** a `SubmitOrder` command to the queue **`submit-order`** and answers `202 Accepted` straight away.
   The order is now waiting in the queue.
3. The Worker's `SubmitOrderConsumer` picks it up (the queue count drops back to 0), "processes" it (200 ms), then
   **publishes** an `OrderAccepted` event to the topic **`order-accepted`**.
4. Service Bus drops a copy of the event into every subscription on that topic. Here there are two:
   **`notification-sub`**, which the Worker reads, and **`audit-sub`**, which nobody reads (see below).
5. The Worker's `OrderAcceptedConsumer` reads it from the subscription. The order is done, and shows up at
   `GET /processed` on the Worker.

Same request in the Aspire dashboard's **Traces**: one trace, Api → `submit-order` → Worker → `order-accepted` → Worker.

### Why can't I see successful messages in BusLens?

Because they no longer exist. When a consumer finishes a message it tells Service Bus "done", and Service Bus deletes
it. BusLens shows what is in the broker **right now**: messages still waiting, dead-lettered ones and `_error` queues.
Three ways to see the successful ones anyway:

- **`audit-sub`.** Nobody reads this subscription, so the topic's copy of every `OrderAccepted` event stays there,
  successful orders included. Open it in BusLens. (The emulator expires messages after 1 hour, so it cleans itself up.
  It only sees events; commands such as `SubmitOrder` go to one queue and nobody else gets a copy.)
- **Pause the Worker.** In the Aspire dashboard, stop the `worker` resource and send some orders. They wait in
  `submit-order` where you can open them. Start the Worker again and they drain.
- **History.** The Aspire dashboard's **Traces** and **Structured logs** keep every successful order, and the Worker's
  `GET /processed` lists them.

### When things go wrong (on purpose)

| You call | What happens | Where it ends |
| --- | --- | --- |
| `POST /orders/faulty?failTimes=2` | The consumer throws on attempts 1 and 2, succeeds on attempt 3. | Nowhere: it recovered. Check `GET /faulty/{id}` on the Worker: 3 attempts, succeeded. |
| `POST /orders/faulty?failTimes=99` | Fails all 4 attempts. MassTransit gives up. | **`faulty-order_error`**, with the exception message and stack trace in its headers. |
| `POST /test-helpers/publish-order-accepted?poison=true` | Publishes an `OrderAccepted` with an empty id; the consumer always rejects it. | **`notification-sub_error`** |
| `POST /test-helpers/dead-letter-next` (stop the Worker first, then send an order) | Moves the waiting message to the queue's built-in dead-letter queue. | **`submit-order` → Dead-letter** |

## 4. Run it

You need the .NET 10 SDK and Docker Desktop **or** Podman.

```bash
git clone https://github.com/irobin-dev/buslens-samples
cd buslens-samples

dotnet run --project src/BusLensSample.AppHost                                  # Docker
ASPIRE_CONTAINER_RUNTIME=podman dotnet run --project src/BusLensSample.AppHost  # Podman
```

The first run pulls three images (emulator, SQL Server, BusLens), so give it a minute. The terminal prints the
Aspire dashboard link (with a login token). Wait until every resource there is green.

## 5. Try it: five minutes, three tabs

Open **BusLens** (<http://localhost:5180>), the **Api Swagger** (<http://localhost:5133/swagger>) and the
**Aspire dashboard** side by side.

| # | Do this in Swagger | Look here | You should see |
| --- | --- | --- | --- |
| 1 | `POST /orders` with `{"customer":"alice","amount":42}` | BusLens → `submit-order` | The count blips to 1 and back to 0: the Worker took it. |
| 2 | Same request | Dashboard → **Traces** | One trace across Api and Worker, including the `order-accepted` publish. |
| 3 | `POST /orders/bulk?count=200` | BusLens → `submit-order` | The count climbs, then drains as the Worker catches up. |
| 4 | `POST /orders/faulty?failTimes=2` | Dashboard → **Structured logs** (Worker) | Two "failing attempt" warnings, then "succeeded on attempt 3". |
| 5 | `POST /orders/faulty?failTimes=99` | BusLens → **`faulty-order_error`** | One message. Open it: body, headers, and MassTransit's `MT-Fault-Message` / stack trace. |
| 6 | `POST /test-helpers/publish-order-accepted?poison=true` | BusLens → **`notification-sub_error`** | The rejected event, with the "Poison OrderAccepted" error. |
| 7 | Any of the above | BusLens → `order-accepted` → **`audit-sub`** | A copy of every event, the successful ones too. Click one to read it. |
| 8 | Worker Swagger (<http://localhost:5140/swagger>) → `GET /processed` | — | Every order that made it all the way through. |

**Tip:** in the Aspire dashboard, stop the **worker** resource, send a few orders, and watch them pile up in
`submit-order` in BusLens. Start the worker again and watch the pile drain.

## 6. Where is all this defined?

| What | File |
| --- | --- |
| Queue, topic and subscription names | `src/BusLensSample.Contracts/Messages.cs` (`Entities`) |
| The emulator's entities, BusLens container, ports | `src/BusLensSample.AppHost/AppHost.cs` |
| Endpoints that send messages | `src/BusLensSample.Api/Program.cs` |
| Which consumer reads which queue/subscription, retries | `src/BusLensSample.Worker/Program.cs` (`AddSampleMessaging`) |
| What each consumer does (and when it fails) | `src/BusLensSample.Worker/OrderHandling.cs` |
| Settings MassTransit needs on the emulator | BusLens's [MassTransit guide](https://github.com/irobin-dev/buslens/blob/main/docs/masstransit-guide.md) |

## 7. Stop it

Press `Ctrl+C` in the terminal. The emulator container keeps running so its messages survive the next start; stop
it from Docker Desktop or Podman Desktop when you're done.
