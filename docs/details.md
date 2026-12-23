# MES-MCP in detail

Back to the [README](../README.md). How the pieces work together (tools, approvals, agent, assistant, eval, tests) is in [how-it-works.md](how-it-works.md).

## Getting started in detail

```bash
docker compose up --build
```

| What | Where |
|---|---|
| Dashboard (read-only + approval panel) | http://localhost:8080 |
| MES REST API | http://localhost:8080/api/clock |
| MCP endpoint (Streamable HTTP) | http://localhost:5100/mcp |
| PostgreSQL | localhost:5432, db `mes`, user `mes` |
| Traces (Jaeger) | http://localhost:16686 |
| MQTT broker (shop floor) | localhost:1883, topics `tubemill/plant-1/line-1/#` |

The simulator replays 14 days of history on start-up (seed 42): orders over REST, then 2,557 machine events over MQTT, which takes a few seconds. The plant clock is **fixed at 2026-01-15 10:00 UTC**, so "yesterday" is always 2026-01-14 and every answer is reproducible. The local demo keys are defaults in `docker-compose.yml` (`local-approver-key` is the approval key); override them with a `.env` file (see [`.env.example`](../.env.example)).

**Claude Code** (HTTP):

```bash
claude mcp add --transport http tube-mes http://localhost:5100/mcp
```

**Claude Desktop** (stdio, the server runs as a process). Add to `claude_desktop_config.json`, with the stack already running:

```json
{
  "mcpServers": {
    "tube-mes": {
      "command": "docker",
      "args": ["compose", "-f", "/absolute/path/to/MES-MCP/docker-compose.yml", "run", "--rm", "-T", "mcp", "--stdio"]
    }
  }
}
```

**MCP Inspector:** `npx @modelcontextprotocol/inspector`, transport *Streamable HTTP*, URL `http://localhost:5100/mcp`.

Then ask: *"Why did the welding machine's OEE drop yesterday?"*

## Where this sits in ISA-95

The project is a small **level 3** system (manufacturing operations). The simulator stands in for level 2 (it publishes machine events over MQTT like a PLC gateway), and the orders it sends over REST stand in for what level 4 (the ERP) would send.

| ISA-95 | In this project | API / MCP tool |
|---|---|---|
| **Level 4**, business planning (ERP) | Production orders with product, quantity and due date are created by the simulator. A real ERP interface (e.g. B2MML) is a next step | `list_production_orders` |
| **Level 3**, production dispatching | The line queue: order sequence by priority and due date; a priority change is a two-step write a person approves | `list_production_orders`, `propose_order_priority` |
| **Level 3**, production execution and tracking | Hourly good/scrap counts per machine and order; a run/stop timeline per machine; shift handover with lots (order x shift) | `get_machine_status`, `get_machine_timeline`, `get_shift_report` |
| **Level 3**, production performance analysis | OEE (A x P x Q) by day/shift/hour, the minutes lost to each factor, a Pareto of stop reasons | `get_oee`, `get_top_downtime_causes`, `list_downtime_events` |
| **Level 3**, quality operations | Outer diameter measured at the saw every 30 minutes; I-MR control chart with 3-sigma and run-of-8 rules, Cpk; quality hold of a lot (two-step write) | `get_spc_chart`, `propose_lot_hold` |
| **Level 3**, material genealogy | Steel coil (heat, supplier) -> order -> tube lot, in both directions | `trace_material` |
| **Level 3**, downtime management | Reason codes per machine type; classifying an open stop is a two-step write | `list_downtime_reasons`, `propose_downtime_reason`, `apply_change` |
| **Level 2**, control (PLC/SCADA) | Simulated PLC gateway: machine states, counts, stops, coil changes and gauge readings published over **MQTT**; the MES subscribes. OPC UA and Sparkplug B are next steps | MQTT `tubemill/plant-1/line-1/#` |

## Shop floor over MQTT (ISA-95 level 2)

The simulator does not write to the MES database. It behaves like a line's PLC gateway: every machine event goes to an MQTT broker, and the MES has an adapter that subscribes and stores the events. Orders and master data are not shop-floor data, so they come over REST, as from an ERP.

| Topic (under `tubemill/plant-1/line-1/`) | Payload (JSON) | Retained |
|---|---|---|
| `{machine}/counts` | good and scrap tubes for one order in one hour | no |
| `{machine}/stops` | one stop: start, end (null while ongoing), reason entered on the HMI (null if none) | no |
| `FORM-01/coil` | a coil loaded on the forming mill (heat, supplier, size) and the metres it fed into an order | no |
| `CUT-01/quality/OD` | one outer-diameter reading from the gauge | no |
| `{machine}/state` | RUNNING/STOPPED, since when, current order, open stop | yes |
| `replay` | end of a history replay, with how many events of each kind were sent | no |

- The topic tree follows the ISA-95 equipment hierarchy (site, line, machine), Unified Namespace style. Plain JSON keeps it readable in any MQTT client; Sparkplug B would add birth/death certificates and protobuf.
- Delivery is QoS 1 (at least once), so every event carries its own id and the adapter writes it **at most once**. A test sends the whole history twice plus a broken message: nothing changes, and the broken message is reported.
- The adapter keeps a persistent session, writes in small batches, and gives the plant its clock only when every event announced by the `replay` marker is stored. Until then the API answers as if there were no data yet.
- **Same data, either way:** a test loads one MES over MQTT and a twin over REST and compares nine API answers byte for byte.

Look at it with any MQTT client: `docker compose exec mqtt mosquitto_sub -t 'tubemill/#' -v` shows the retained machine states right away. The replay is over a few seconds after start-up. To watch it: `docker compose down -v && docker compose up -d mqtt`, run the `mosquitto_sub` command in a second terminal, then `docker compose up`.

## Data model

```mermaid
erDiagram
    machines ||--o{ production_records : produces
    machines ||--o{ downtime_events : stops
    production_orders ||--o{ production_records : "counted on"
    downtime_reasons |o--o{ downtime_events : classifies
    machines ||--|| machine_status : "state now"
    coils ||--o{ coil_usages : "loaded on FORM-01"
    production_orders ||--o{ coil_usages : consumes
    production_orders ||--o{ quality_measurements : "measured on"
    production_orders ||--o{ quality_holds : "lot held"
    change_requests ||--o{ audit_log : "applied as"

    machines { text code PK "FORM-01, WELD-01, CUT-01"
               float ideal_cycle_time_seconds "s per tube" }
    production_orders { text code PK
                        text product
                        float outer_diameter_mm
                        float wall_thickness_mm
                        float length_m
                        int quantity_planned "tubes"
                        int priority "1 highest .. 5"
                        text status "Planned, Released, InProgress, Completed"
                        timestamptz due_at }
    production_records { bigint id PK
                         text machine_code FK
                         text order_code FK
                         timestamptz start "one row per machine, order and hour"
                         int good_qty
                         int scrap_qty }
    downtime_events { bigint id PK
                      text machine_code FK
                      timestamptz start
                      timestamptz end_ts "column end, null while ongoing"
                      text reason_code FK "null = not classified" }
    downtime_reasons { text code PK
                       text category "Planned or Unplanned" }
    coils { text coil_id PK
            text heat_number
            text supplier
            float thickness_mm
            float width_mm
            float length_m }
    coil_usages { bigint id PK
                  text coil_id FK
                  text order_code FK
                  timestamptz start
                  float meters_used }
    quality_measurements { bigint id PK
                           text order_code FK
                           text characteristic "OD"
                           timestamptz measured_at
                           float value_mm
                           float nominal_mm
                           float tolerance_mm }
    quality_holds { text lot_code PK "ORDER-yyyyMMdd-SHIFT"
                    text order_code FK
                    text reason
                    text held_by
                    text approved_by }
    change_requests { uuid id PK
                      text type
                      jsonb before_json
                      jsonb after_json
                      text payload_hash
                      text status }
    audit_log { bigint id PK
                text actor
                text approved_by
                jsonb before_json
                jsonb after_json }
```

**OEE** = Availability x Performance x Quality, per machine and period:

- Availability = run time / planned production time (planned stops, here preventive maintenance, are excluded from planned time)
- Performance = ideal cycle time x total count / run time
- Quality = good count / total count

The API also returns the **losses in minutes** of planned time (stops, slow running, scrap and fully productive time), so a waterfall like the dashboard's adds up to the planned time.

**SPC** uses an individuals (I-MR) chart: sigma = average moving range / 1.128, control limits at ±3 sigma around the mean, and two rules (a point beyond 3 sigma, 8 points in a row on one side). Cpk uses the ±0.15 mm spec.

## The simulator

A deterministic, minute-by-minute simulation of a three-machine line (roll forming, HF welding, flying cut-off), 2026-01-01 to 2026-01-15 10:00 UTC:

- Random stops per machine from a reason profile (some left unclassified, as operators often do), 30-minute daily preventive maintenance, roll changes when the tube size changes, speed between 86% and 96% of ideal, and a small scrap rate.
- **A scripted incident** on 2026-01-14: four impeder failures on the welder in shift B, with seam scrap rising to 6%. This is the story behind "why did the OEE drop yesterday?".
- **Now:** the welder is stopped with an unclassified stop, so there is something to classify through the approval flow.
- **Material and quality:** steel coils (2,500 to 4,000 m, heats of 2 to 4 coils, three fictional suppliers) are loaded on the forming mill as metres are consumed; the saw's gauge measures the outer diameter every 30 minutes. From 06:30 today the diameter drifts up, so the SPC chart has something to catch.
- Same seed, same dataset, byte for byte (tested).

## Design decisions

| Decision | Why |
|---|---|
| MCP server calls the API, never the DB | Same rules for every client; the AI gets no more power than the API gives the `mcp` key |
| Approval by a separate key, outside MCP | A prompt can be ignored or injected; a key the server never holds cannot be. Elicitation in MCP depends on the client, so it is not used as the guarantee |
| Fixed plant clock + seed | "Yesterday" and every number are reproducible, so tests and the eval are stable |
| Hourly production records | Simple and close to how counts are reported; periods must be hour-aligned and the API says so in its errors |
| Expected eval answers from SQL | Answers cannot drift from the data, and a second implementation catches bugs in the first |
| Minimal API + EF Core + PostgreSQL | Small, readable, typical .NET stack |
| Machine events over MQTT, orders over REST | Matches who owns the data in a plant: the shop floor publishes events, the ERP sends orders |
| One event per message, each with an id | QoS 1 can deliver twice; ids make the writes idempotent without extra state |
| JSON topics instead of Sparkplug B | Readable in any client and easy to test; Sparkplug is the next step for real devices |
| Tracing exported only when configured | Zero cost in tests; one environment variable turns it on |
| Dashboard in the ISA-101 high-performance HMI style | Grey for normal, red for "act now", amber for "look at this". When everything is colourful, nothing stands out; here the one stop that needs a person is the only amber card on the line |
| Tabs instead of one long page | A supervisor checks the six KPIs first, then opens one area. Alarm and pending badges on the tabs show where to look |
| Procedure search with PostgreSQL full-text, not embeddings | Seven short SOPs in the operators' words: keyword search with stemming finds the right section, runs in the database the MES already has, and needs no model or API call. Answers cite the section, so a wrong match is easy to spot |
| The assistant uses MCP, like any other client | Same tools, same limits: it cannot do anything the `mcp` key cannot, and its proposals carry its own name in the audit log |

## Repository layout

```
src/TubeMes.Domain      entities, OEE and loss calculator, SPC, catalog (fictional master data)
src/TubeMes.Simulator   deterministic generator (machines, coils, gauge), REST loader and MQTT replay
src/TubeMes.Api         mini-MES REST API, MQTT shop-floor adapter, approvals, audit, procedures (SOPs + full-text search),
                        operator assistant endpoint, dashboard (wwwroot)
src/TubeMes.Mcp         MCP server (HTTP and --stdio), tools over the API
src/TubeMes.Agent       alarm agent and operator assistant: detection, tool loops with their rules, Claude model
eval/                   questions, SQL oracle, runner, prices, results
tests/                  unit and integration tests
scripts/                smoke test, trace check, Playwright dashboard check, demo video recorder
deploy/                 Mosquitto config
docs/                   how it works, details, deploy guide, images, demo video
```
