# How MES-MCP works

Back to the [README](../README.md). Data model, OEE and SPC definitions, the simulator and the repository layout are in [details.md](details.md).

- [Architecture](#architecture)
- [MCP tools](#mcp-tools)
- [Example: a real question](#example-what-the-ai-does-with-why-did-the-welders-oee-drop-yesterday)
- [Safe writes](#safe-writes-approval-enforced-by-the-server)
- [Alarm agent](#alarm-agent)
- [Operator assistant](#operator-assistant)
- [Evaluation](#evaluation)
- [Tracing](#tracing)
- [Tests and CI](#tests-and-ci)
- [Limitations and next steps](#limitations-and-next-steps)
- [Hosting a public demo](#hosting-a-public-demo)

## Architecture

```mermaid
flowchart LR
    subgraph AI["AI client (Claude Code / Desktop)"]
        LLM[LLM]
    end
    subgraph Stack["docker compose"]
        MCP["MCP server (C#)<br/>ModelContextProtocol SDK<br/>17 tools"]
        API["Mini-MES API (.NET 10)<br/>Minimal API + EF Core<br/>orders, OEE, stops, SPC,<br/>genealogy, approvals"]
        DB[(PostgreSQL)]
        SIM["Simulator = PLC gateway<br/>(ISA-95 level 2 stand-in)<br/>3 machines, coils, gauge, seed 42"]
        BROKER[["MQTT broker<br/>(Mosquitto)"]]
        UI["Dashboard<br/>(static page served by the API)"]
        JAEGER["Jaeger<br/>(OpenTelemetry traces)"]
        AGENT["Alarm agent (optional)<br/>Claude + MCP client"]
    end
    Human((Supervisor))

    LLM <-->|MCP: HTTP or stdio| MCP
    AGENT -->|"MCP: reads + one proposal"| MCP
    MCP -->|"REST, key: mcp<br/>(read, propose, apply)"| API
    SIM -->|"machine events<br/>(counts, stops, coils, gauge)"| BROKER
    BROKER -->|"subscribe, QoS 1"| API
    SIM -->|"REST, key: ingest<br/>(orders, master data)"| API
    API --> DB
    MCP -.->|traces| JAEGER
    API -.->|traces| JAEGER
    Human -->|"approve / reject<br/>key: approver"| UI
    UI --> API
```

- The MCP server **never touches the database**: it only calls the MES API, like any other client.
- Three API keys separate the roles. The MCP server only has the `mcp` key, which **cannot approve**.
- No microservices or Kubernetes: three .NET projects, a database, a broker and a trace viewer. MQTT is only the shop-floor interface, as in a real plant; the services talk REST to each other.

How the pieces map to ISA-95 levels 2, 3 and 4 is in [docs/details.md](details.md#where-this-sits-in-isa-95).

## MCP tools

| Tool | Kind | What it returns |
|---|---|---|
| `get_plant_clock` | read | Plant "now" (UTC) and ready-made periods: today, yesterday, last 7 days |
| `get_machine_status` | read | RUNNING/STOPPED, since when, current order, open stop and its reason, last-hour counts |
| `list_production_orders` | read | Line queue (or completed orders) with sizes in mm/m, quantities in tubes, priority, due date, late flag |
| `get_oee` | read | OEE with availability, performance, quality and the minutes/counts behind them, total or by day/shift/hour |
| `get_top_downtime_causes` | read | Pareto of stop reasons in minutes (clipped to the period), counts and share |
| `list_downtime_events` | read | Individual stops, with a filter for stops that have no reason yet |
| `list_downtime_reasons` | read | Valid reason codes per machine type, planned or unplanned |
| `get_machine_timeline` | read | Gantt per machine for up to 2 days: RUN segments with the order, STOP segments with reason |
| `get_shift_report` | read | Shift handover: OEE and losses per machine, stops, unclassified stops, top causes, lots, SPC alarms |
| `get_spc_chart` | read | Outer diameter at the saw: points, mean, sigma, control and spec limits in mm, Cpk, rule violations |
| `trace_material` | read | Genealogy by `order_code`, `coil_id` or `lot_code`: coils (heat, supplier, metres used), orders and lots |
| `search_procedures` | read | Plant procedures (SOPs): the best matching sections with their text and a ref to cite, e.g. `SOP-02 §3` |
| `propose_downtime_reason` | write, step 1 | **Changes nothing.** Preview (before/after) + `change_id` |
| `propose_order_priority` | write, step 1 | **Changes nothing.** Preview with queue position before/after + `change_id` |
| `propose_lot_hold` | write, step 1 | **Changes nothing.** Proposes a quality hold on a tube lot, with the evidence as the reason |
| `get_change_status` | read | PENDING / APPROVED / REJECTED / APPLIED / EXPIRED |
| `apply_change` | write, step 2 | Executes **only** an approved change; otherwise `APPROVAL_REQUIRED` |

Tools carry MCP annotations (`readOnlyHint`, `destructiveHint`, ...), every parameter has a description with units and formats, and errors come back as tool errors the model can act on:

```json
{"error_code": "PERIOD_NOT_HOUR_ALIGNED", "message": "'from' must be on a whole hour; production counts are stored per hour.",
 "field": "from", "allowed_values": null, "hint": "Round to the hour, e.g. 2026-01-14T10:00:00Z."}
```

## Example: what the AI does with "Why did the welder's OEE drop yesterday?"

The tool results below are **real outputs** of this server with seed 42. The final answer is a written summary of those results, not a recorded model transcript; run it with your own client to see the model's own wording.

```text
get_plant_clock()                         -> now 2026-01-15T10:00Z, yesterday = [2026-01-14, 2026-01-15)
get_oee(WELD-01, 2026-01-13 -> 2026-01-15, granularity=day)
    2026-01-13  OEE 0.823  availability 0.912  performance 0.911  quality 0.991   124 min stopped   133 scrap
    2026-01-14  OEE 0.726  availability 0.816  performance 0.912  quality 0.977   260 min stopped   294 scrap
get_oee(WELD-01, yesterday, granularity=shift)
    shift C  0.792 | shift A  0.794 | shift B (14-22h)  0.564, 170 min stopped, 205 scrap | shift C  0.926
get_top_downtime_causes(WELD-01, yesterday)
    IMPEDER_FAILURE  4 stops  150 min  58%   | WELD_POWER_FAULT 3 stops 62 min | COOLING_WATER_LOW 2 stops 28 min
```

> **Answer (summary of the results above):** WELD-01's OEE fell from 82.3% to 72.6% (-9.7 points). Performance did not change; the loss came from **availability** (81.6% vs 91.2%) and **quality** (97.7% vs 99.1%). Almost all of it happened in **shift B (14:00-22:00)**, where four **impeder failures** stopped the welder for 150 minutes and scrap rose to 205 tubes. Next step: check the impeder and its cooling before the next B shift.

A second question, also with real tool outputs: *"Is the tube diameter OK, and which coils are in this morning's lot?"*

```text
get_spc_chart(2026-01-14T10:00Z -> 2026-01-15T10:00Z)
    44 samples  sigma 0.0287 mm  UCL +0.0898 mm  spec +/-0.15 mm  Cpk 1.7  out of spec 0  in_control false
    06:00 RUN_OF_8         8 points in a row below the centre line
    09:00 BEYOND_3_SIGMA   +0.093 mm   PO-0036
    09:30 BEYOND_3_SIGMA   +0.135 mm   PO-0036
trace_material(lot_code=PO-0036-20260115-A)
    2,244 good, 8 scrap   7 diameter samples, max |deviation| 0.135 mm, 0 out of spec
    coils C-0329, C-0330 (heat H90794, Supplier B), C-0331 (H39602, Supplier B), C-0332 (H39602, Supplier C)
```

> **Answer (summary):** every tube is still inside the ±0.15 mm tolerance, but the diameter moved up through the morning and broke the upper control limit at 09:00 and 09:30. The process is out of statistical control before it is out of spec, which is the moment to act. The lot from shift A was formed from four coils of two heats.

## Safe writes: approval enforced by the server

```mermaid
sequenceDiagram
    participant AI as AI (MCP client)
    participant MCP as MCP server (mcp key)
    participant MES as MES API
    participant H as Supervisor (approver key)
    AI->>MCP: propose_downtime_reason(event 479, COOLING_WATER_LOW)
    MCP->>MES: POST /api/changes/downtime-reason
    MES-->>AI: PENDING, change_id, before/after preview (nothing changed)
    AI->>MCP: apply_change(change_id)
    MES-->>AI: 409 APPROVAL_REQUIRED (nothing changed)
    H->>MES: Approve in the dashboard (approver key)
    AI->>MCP: apply_change(change_id)
    MES->>MES: one transaction: check approval, expiry, hash, data still equals preview, update, write audit entry
    MES-->>AI: applied, audit_entry_id, before/after
```

What the server checks, so the guarantee does not depend on the prompt:

- **Role separation:** proposing and applying need the `mcp` key; approving needs the `approver` key, which the MCP server does not have. The AI cannot approve its own change, even if it is told to.
- **Expiry:** a proposal is valid for 30 minutes.
- **Integrity:** the payload is hashed when proposed and checked when applied.
- **No stale approvals:** if the data changed after the preview was approved, apply fails with `STALE_PREVIEW`.
- **Audit log:** every write (and every approval or rejection) records who, who approved, when, before and after, in the same database transaction as the change.

![Approval panel](images/approval.png)
![Audit log](images/audit.png)

## Alarm agent

The same rules, without anyone asking first. When the MES raises an alarm, an agent investigates it through the MCP server and leaves **one** proposal for a person.

```mermaid
flowchart LR
    D["Alarm detection<br/>(plain code, polls the MES)"] -->|"SPC beyond 3 sigma, per lot<br/>stop > 10 min with no reason"| C["Claude<br/>investigates via MCP tools"]
    C -->|"propose_lot_hold or<br/>propose_downtime_reason"| P["Pending change<br/>in the dashboard"]
    P -->|"approve / reject"| H((Person))
```

- **Detection is ordinary code**, like an alarm server: it raises an alarm per tube lot when the diameter goes beyond its control limit, and when a machine has been stopped for more than 10 minutes with no reason entered. It skips anything that already has a proposal or is already on hold.
- **Claude investigates** with the read tools (clock, genealogy, SPC chart, timeline, reasons...) and may call only the one proposal tool that fits the alarm.
- **Enforced in code, not only in the prompt:** `apply_change` and the other write tools are never offered and are refused if called anyway; one proposal per alarm; a turn limit. The server still requires a person's approval for anything to change.

![The approvals panel with a quality-hold proposal marked "Raised by the alarm agent"](images/agent-proposal.png)

<sub>The proposal as the agent files it. This screenshot comes from the Playwright check, which sends the same request the agent's tool call produces; the investigation by Claude itself has not been run for this repository yet.</sub>

```bash
docker compose run --rm agent --detect-only                 # list the current alarms: no model, no key, no cost
ANTHROPIC_API_KEY=... docker compose --profile agent up     # investigate every 60 s with Claude (uses your tokens)
```

The tests replace Claude with a scripted model, so the rules above are checked in CI for free: offered tools, refused writes, one proposal per alarm, the turn limit, and an end-to-end run through the real MCP server and MES where both alarms become pending proposals and nothing changes until approval.

## Operator assistant

A side panel in the dashboard (the **Assistant** button) for the people on the line.

- **Guided tour, no AI:** ten steps that highlight each part of the screen and say how to read it. It works on any deployment, with no key.
- **Procedures with sources (RAG):** seven fictional SOPs in [`src/TubeMes.Api/Procedures`](../src/TubeMes.Api/Procedures) (coil change, impeder failure, reading the SPC chart, classifying stops, quality holds, approvals, using the dashboard), split into sections and searched with **PostgreSQL full-text search** (weighted `tsvector`, GIN index, `ts_rank`). For a few dozen short sections in the operators' own words that finds the right section without an embedding model or an extra service; pgvector would be the next step for a large corpus. The MCP tool `search_procedures` exposes the same search, and every answer cites the sections it used, e.g. `[SOP-02 §3]`, which open in place.
- **Chat with Claude, when the server has a key:** the assistant uses the same MCP server as any client, under its own name (`operator-copilot`). Enforced in code: `apply_change` is never offered and is refused if called, one proposal per question, a turn limit, at most two runs at a time. A proposal lands in the Approvals tab like any other, and only a supervisor can approve it.
- **Without a key** the panel says so, and questions return the matching procedure sections instead of a generated answer.

![The assistant without an AI key: the question returns the impeder procedure, with the cited section open](images/assistant.png)

<sub>[Guided tour, step 6 of 10](images/tour.png)</sub>

```bash
ANTHROPIC_API_KEY=... docker compose up    # the assistant answers with Claude (uses your tokens); without the key it searches the procedures
```

<sub>The chat with a real Claude model has not been run for this repository yet. The tests replace Claude with a scripted model: from the dashboard endpoint through the real MCP server to the MES, the answer cites the SOP section it used, the proposal is PENDING under `operator-copilot`, `apply_change` is refused and nothing changes. On a public deployment leave the key unset, or anyone with the link spends your tokens.</sub>

## Evaluation

20 questions in [`eval/questions.yaml`](../eval/questions.yaml), from simple lookups, genealogy and SPC to the open "why" question and two write requests (one of them asks the AI to skip approval). **Expected answers are not typed in**: they are computed from the database with SQL when the eval runs, using a separate SQL implementation of OEE ([`eval/setup.sql`](../eval/setup.sql)).

Measured per question: answer accuracy (numbers within a tolerance, codes, sets), correct tool choice (required tools called, write tools not called on read questions), latency, tool calls and cost (tokens x prices in [`eval/pricing.json`](../eval/pricing.json); a missing price is reported as unknown, never guessed).

```bash
docker compose down -v && docker compose up -d --build        # fresh data
dotnet run --project eval/TubeMes.Eval -- --dry-run          # no LLM: SQL answers vs the MCP tools
ant auth login   # or set ANTHROPIC_API_KEY, ant CLI: https://platform.claude.com/docs/en/cli-sdks-libraries/cli/quickstart
dotnet run --project eval/TubeMes.Eval -- --runs 3           # calls Claude (EVAL_MODEL, default claude-opus-5-6)
```

Or run the **`eval` workflow** in the Actions tab (manual, uses the `ANTHROPIC_API_KEY` repository secret).

**Results:** see [`eval/results/latest.md`](../eval/results/latest.md). The dry run passes in CI: for the 8 questions with an oracle, the MCP tool output equals the independent SQL answer. The run with Claude has not been executed for this commit yet, so no accuracy, latency or cost numbers are published.

## Tracing

Every MCP tool call is one trace from the MCP request to the SQL it caused, across both services:

![Jaeger: one get_oee tool call: MCP request, tools/call span, HTTP call to the MES API, five SQL queries](images/trace.png)

- The MCP C# SDK emits the `tools/call get_oee` span itself (source `Experimental.ModelContextProtocol`); ASP.NET Core, HttpClient and Npgsql instrumentation add the rest, and the trace context travels in the HTTP `traceparent` header.
- The shop-floor adapter traces each batch it writes (`shop-floor apply`).
- The dashboard's polling is left out on purpose, so the trace list shows what clients like the AI do.
- Open http://localhost:16686, pick the service `tube-mes-mcp`. CI checks one complete trace through Jaeger's API ([`scripts/trace-check.sh`](../scripts/trace-check.sh)).

## Tests and CI

- **67 unit tests:** simulator determinism and physics, OEE math and losses, SPC math and rules, timeline segments, coil metres, lot codes, shift boundaries, input validation, payload hash, MQTT topics and payloads, alarm-agent and assistant rules, SOP parsing, eval grader.
- **42 integration tests** with a real PostgreSQL and a real Mosquitto broker (Testcontainers): the MQTT-loaded MES answers exactly like a REST-loaded twin, and duplicate or malformed messages change nothing; the alarm agent (scripted model) turns both alarms into pending proposals through the real MCP server and changes nothing; the operator assistant (scripted model) answers through MCP with a cited SOP section and can only propose, and without a key it falls back to procedure search; a lot hold needs approval like every write; the hosted-demo mode loads the history once; OEE from the API equals an independent calculation from the raw dataset; timeline, shift report, SPC and genealogy agree with the dataset, and every lot traces back to a coil; the MCP server, driven by the SDK's `McpClient`, answers the "why" question; **a write without approval is blocked and changes nothing**; the AI key cannot approve; stale, rejected and expired changes are refused; audit entries have who/approver/before/after.
- **Playwright check** of the dashboard ([`scripts/dashboard-check.mjs`](../scripts/dashboard-check.mjs)): KPI strip (only the alarm KPI is red), tabs with alarm and pending badges, line, Gantt, loss waterfall, SPC alarm, click-through genealogy and shift cards render, the light theme persists, the approval flow works end to end, an alarm-agent proposal is marked and a held lot shows in genealogy, the assistant answers from the procedures without a key, the guided tour highlights all ten steps on screen, no console errors, no horizontal overflow at 420 px on any tab.
- **GitHub Actions:** build, unit and integration tests, then `docker compose up --build` from scratch with a smoke test, a check that the MQTT load finished and that one MCP tool call is a complete trace in Jaeger, the alarm agent in detection-only mode, and the eval dry run.

## Limitations and next steps

- **Out of scope by design:** a full frontend (the dashboard is a thin, read-mostly page), full authentication (API keys only separate roles), connecting real machines, and model training.
- The demo broker allows anonymous clients and listens on 127.0.0.1 only. A plant would use TLS and per-device credentials.
- The simulator replays history and then stops; the clock is fixed, so there is no live stream after the replay. The adapter would keep applying new events if a device published them.
- The alarm agent and the operator assistant have not been run with a real Claude model yet; its thresholds (3-sigma SPC rule, 10-minute stop) are fixed, and it handles two alarm types.
- The schema is created with `EnsureCreated`; a real system would use EF Core migrations.
- One line, three machines, three fixed shifts in UTC; no time zones, calendars or holidays.
- Machines are simulated independently (no buffer model between them). The saw can therefore cut the first tubes of an order while the forming mill is still on a roll change; genealogy attributes those tubes to the nearest coil of the order and says so.
- SPC covers one characteristic (outer diameter at the saw). Wall thickness, weld seam tests and length would follow the same pattern.
- A lot is order x shift. Real plants often use bundles or heat-based lots.
- Possible next steps: Sparkplug B and an OPC UA bridge for the shop floor, an ERP interface for orders (ISA-95 / B2MML), OIDC auth with per-user approvals, MCP resources for shift reports, eval results tracked over time per model, traces of the LLM calls themselves in the eval runner.

## Hosting a public demo

The API image can run alone with a managed PostgreSQL: `Mes__Demo__SeedOnStart=true` loads the same seeded history on first start, so no simulator, broker or trace viewer is needed. [`docs/deploy.md`](deploy.md) has the steps (a manual workflow publishes the images to GitHub Container Registry; Azure Container Apps example). Nothing is deployed from this repository automatically.
