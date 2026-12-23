#!/usr/bin/env bash
# Checks that one MCP tool call shows up in Jaeger as a single trace: MCP server -> MES API -> PostgreSQL,
# and that the shop-floor (MQTT) load reached the MES. Run after smoke-test.sh against `docker compose up`.
set -euo pipefail
API=${API:-http://localhost:8080}
MCP=${MCP:-http://localhost:5100/mcp}
JAEGER=${JAEGER:-http://localhost:16686}
INGEST_KEY=${MES_INGEST_KEY:-local-ingest-key}

status=$(curl -fsS -H "X-Api-Key: $INGEST_KEY" "$API/api/ingest/status")
echo "$status" | python3 -c 'import json,sys; s=json.load(sys.stdin); assert s["mqtt_enabled"] and s["history_loaded"] and s["messages_applied"] > 0, s; print("MQTT OK (%d shop-floor messages applied)" % s["messages_applied"])'

H=(-H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" -H "MCP-Protocol-Version: 2025-06-18")
curl -fsS "$MCP" "${H[@]}" -d '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"get_oee","arguments":{"machine_code":"WELD-01","from":"2026-01-14","to":"2026-01-15","granularity":"shift"}}}' >/dev/null

for i in $(seq 1 20); do
  sleep 2
  from=$(date -u -d '-30 min' +%Y-%m-%dT%H:%M:%SZ); to=$(date -u -d '+1 min' +%Y-%m-%dT%H:%M:%SZ)
  curl -fsS "$JAEGER/api/v3/traces?query.service_name=tube-mes-mcp&query.operation_name=tools/call%20get_oee&query.start_time_min=$from&query.start_time_max=$to&query.search_depth=5" -o /tmp/traces.json 2>/dev/null || continue
  if python3 - <<'PY'
import json, sys
spans = {}
for r in json.load(open("/tmp/traces.json")).get("result", {}).get("resourceSpans", []):
    svc = next(a["value"]["stringValue"] for a in r["resource"]["attributes"] if a["key"] == "service.name")
    for ss in r["scopeSpans"]:
        for s in ss["spans"]:
            spans.setdefault(s["traceId"], []).append((svc, s["name"]))
ok = [t for t, ss in spans.items()
      if ("tube-mes-mcp", "tools/call get_oee") in ss
      and any(svc == "tube-mes-api" and name.startswith("GET /api/oee") for svc, name in ss)
      and any(svc == "tube-mes-api" and name == "postgresql" for svc, name in ss)]
if not ok: sys.exit(1)
t = ok[0]
print(f"Trace OK: {t} has {len(spans[t])} spans across {sorted(set(s for s, _ in spans[t]))}")
open("/tmp/trace-id", "w").write(t)
PY
  then exit 0; fi
done
echo "No complete MCP -> API -> SQL trace found in Jaeger"; exit 1
