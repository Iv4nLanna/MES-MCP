# MES-MCP

**An AI that can read a factory's production system, and can't change anything until a person says yes.**

[![ci](https://github.com/Iv4nLanna/MES-MCP/actions/workflows/ci.yml/badge.svg)](https://github.com/Iv4nLanna/MES-MCP/actions/workflows/ci.yml)

![Narrated demo: the plant, an SPC alarm, the AI agent investigating over MCP, its proposal refused until a supervisor approves, the change applied and audited, the operator assistant citing a procedure, and the guided tour](docs/images/demo.gif)

<sub>49-second demo recorded from a fresh `docker compose up`. Every number on screen is a real output of the running stack. [Full quality MP4 (4 MB)](docs/media/demo.mp4)</sub>

> All data is fictional, made by a seeded simulator of a small tube mill. No real company, plant, product or rule is used.

## The idea in 30 seconds

- In a factory, the answers to "why did the welder stop?" or "is this lot OK?" live in the **MES**, the system that tracks production. Getting them out takes screens, reports and SQL.
- This project connects an AI assistant to a simulated MES through an **MCP server written in C#**. The AI asks the MES and answers with real numbers.
- The AI can also **propose** a change, such as putting a lot on hold. **The server refuses to apply it until a supervisor approves**, and every change is written to an audit log.

## What is in the box

| | |
|---|---|
| **Mini-MES** (.NET 10 + PostgreSQL) | Orders, OEE and its losses, stops, SPC on the tube diameter, coil-to-lot genealogy, quality holds |
| **MCP server** (C#) | 17 tools: 13 reads and 4 writes that can only propose, or apply what a person approved |
| **Line simulator** | 3 machines sending events over MQTT, like a PLC gateway |
| **Alarm agent** | When SPC or an unexplained stop raises an alarm, Claude investigates and leaves one proposal |
| **Operator assistant** | A chat in the dashboard that answers from the plant procedures and cites them, plus a guided tour |
| **Dashboard** | ISA-101 style: grey when normal, colour only when something needs a person |
| **Tracing** | Each AI tool call is one OpenTelemetry trace, from MCP down to SQL, in Jaeger |

![Line tab: six KPIs on top, the three machines with only the welder's unexplained stop highlighted, and a 24-hour Gantt](docs/images/line.png)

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
| **Tested on every push** | 67 unit and 42 integration tests (real PostgreSQL and MQTT), a Playwright check of the dashboard, and a full `docker compose up` smoke test |
| **Not run yet** | The 20-question evaluation with Claude, and the alarm agent and assistant with a real Claude model. The tests use a scripted model, so no accuracy, latency or cost figures are claimed |

## Learn more

- [How it works](docs/how-it-works.md): every MCP tool, the approval rules, the alarm agent, the assistant, the evaluation, tracing, tests and limitations.
- [Details](docs/details.md): ISA-95 mapping, the MQTT interface, data model, OEE and SPC definitions, the simulator, design decisions, repository layout.
- [Hosting a public demo](docs/deploy.md).

Built with .NET 10, the official MCP C# SDK, EF Core + PostgreSQL 17, MQTTnet + Mosquitto, OpenTelemetry + Jaeger and the Anthropic C# SDK. MIT license.
