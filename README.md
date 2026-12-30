# MES-MCP

**A case study of AI on the factory floor: the AI investigates and proposes, a person decides.**

[![ci](https://github.com/Iv4nLanna/MES-MCP/actions/workflows/ci.yml/badge.svg)](https://github.com/Iv4nLanna/MES-MCP/actions/workflows/ci.yml)

![The animated plant replays the morning: steel becomes tube, the diameter gauge climbs into the alarm, the AI proposes holding the lot and is refused, a supervisor approves, and the lot is taped off](docs/images/plant.gif)

**[▶ Try the live demo](https://iv4nlanna.github.io/MES-MCP/)**: you are the supervisor, approve or reject what the AI proposes (Portuguese or English, works on a phone)

**[Watch the full video](docs/media/showcase.mp4)** (2 min, captions in Portuguese and English)

<sub>Both were recorded on the running system, and a script sent the MCP calls you see: no AI model runs in the demo or in the video.</sub>

> This is not a product. It is a study of how to put AI inside an industrial system without losing control of it. The factory is a simulated tube mill, and all data is fictional.

## The story in the video

1. A steel coil becomes tube. During the morning, the tubes get slightly wider.
2. They are still within tolerance, but the alarm goes off: something in the process is changing.
3. The AI reads the measurements, traces the steel and checks the plant procedure, which says to hold the lot.
4. It **proposes** the hold. When it tries to apply it alone, **the server refuses**.
5. A supervisor approves, the lot is held, and the audit log keeps who asked and who approved.

## What this case shows

| A factory would ask | The answer here |
|---|---|
| Does the AI use real data, or guess? | It asks the production system (the **MES**) through an **MCP server written in C#**, with 17 tools |
| Can it break something? | Nothing changes until a person approves. The approval key is one it never has, so the rule does not depend on the prompt |
| Can I see what it is doing? | The dashboard shows where the AI is looking, live, and each tool call can be traced down to the SQL |
| Where does an answer come from? | The operator assistant cites the plant procedure it used |
| How do you know it works? | 110 automated tests and a browser check of the dashboard. A [20-question evaluation](docs/how-it-works.md#evaluation) with Claude is ready but [not run yet](#status) |

## What is in the box

| | |
|---|---|
| **Mini-MES** (.NET 10 + PostgreSQL) | Orders, OEE and its losses, stops, SPC on the tube diameter, coil-to-lot genealogy, quality holds |
| **MCP server** (C#) | 17 tools: 13 reads and 4 writes that can only propose, or apply what a person approved |
| **Line simulator** | 3 machines sending events over MQTT, like a PLC gateway |
| **Alarm agent** | When SPC or an unexplained stop raises an alarm, Claude investigates and leaves one proposal |
| **Operator assistant** | A chat in the dashboard that answers from the plant procedures and cites them, plus a guided tour |
| **Dashboard** | An animated plant driven by the MES data, with a replay of the shift. ISA-101 style: grey when normal, colour only when something needs a person |
| **Tracing** | Each AI tool call is one OpenTelemetry trace, from MCP down to SQL, in Jaeger |

![Line tab: six KPIs on top, then the animated plant with a light on each machine, the diameter gauge in alarm and the finished lot](docs/images/line.png)

## How it works

```mermaid
flowchart LR
    SIM["Line simulator<br/>(machines)"] -->|MQTT| MES["Mini-MES<br/>API + PostgreSQL"]
    AI["AI client<br/>(Claude)"] <-->|MCP| MCP["MCP server<br/>(C#)"]
    MCP -->|"REST: read, propose, apply"| MES
    P((Supervisor)) -->|approve in the dashboard| MES
```

1. The simulator plays the shop floor and sends machine events to the MES.
2. The AI talks only to the MCP server. The MCP server talks only to the MES API, never to the database.
3. A write is two steps: the AI proposes, a person approves in the dashboard, then the change is applied.
4. The approval key is one the AI never has, so the rule holds even if the AI is told to skip it.

## Try it

```bash
docker compose up --build
claude mcp add --transport http tube-mes http://localhost:5100/mcp
```

Ask Claude *"Why did the welding machine's OEE drop yesterday?"*, then open the dashboard at **http://localhost:8080** to approve what it proposes.

| What | Where |
|---|---|
| Dashboard | http://localhost:8080 |
| MCP endpoint | http://localhost:5100/mcp |
| Traces (Jaeger) | http://localhost:16686 |

The plant clock is fixed at 2026-01-15 10:00 UTC with seed 42, so every answer is the same on every machine. Claude Desktop, MCP Inspector, keys and the other endpoints: [getting started in detail](docs/details.md#getting-started-in-detail).

## Example answer

For *"Why did the welder's OEE drop yesterday?"* the AI calls `get_plant_clock`, `get_oee` by day and by shift, and `get_top_downtime_causes`. From those real tool results:

> WELD-01's OEE fell from 82.3% to 72.6%. Speed did not change: the loss came from **availability** and **quality**, almost all in **shift B (14:00-22:00)**, where four **impeder failures** stopped the welder for 150 minutes and scrap rose to 205 tubes.

<sub>This answer is a summary of the real tool outputs, not a recorded model transcript. The raw outputs are in [How it works](docs/how-it-works.md#example-what-the-ai-does-with-why-did-the-welders-oee-drop-yesterday).</sub>

## Status

| | |
|---|---|
| **Tested on every push to main** | 67 unit and 43 integration tests (real PostgreSQL and MQTT), a Playwright check of the dashboard, and a full `docker compose up` smoke test |
| **Not run yet** | The 20-question evaluation with Claude, and the alarm agent and assistant with a real Claude model. The tests use a scripted model, so no accuracy, latency or cost figures are claimed |

## Learn more

- [How it works](docs/how-it-works.md): every MCP tool, the approval rules, the alarm agent, the assistant, the evaluation, tracing, tests and limitations.
- [Details](docs/details.md): ISA-95 mapping, the MQTT interface, data model, OEE and SPC definitions, the simulator, design decisions, repository layout.
- [Hosting a public demo](docs/deploy.md).

Built with .NET 10, the official MCP C# SDK, EF Core + PostgreSQL 17, MQTTnet + Mosquitto, OpenTelemetry + Jaeger and the Anthropic C# SDK. MIT license.
