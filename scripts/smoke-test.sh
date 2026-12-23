#!/usr/bin/env bash
# End-to-end check of a running stack: API data loaded, MCP server answers, write is blocked without approval.
set -euo pipefail
API=${API:-http://localhost:8080}
MCP=${MCP:-http://localhost:5100/mcp}

echo "Waiting for the simulator to load data..."
for i in $(seq 1 60); do
  if curl -fsS "$API/api/clock" >/dev/null 2>&1; then break; fi
  sleep 2
done
curl -fsS "$API/api/clock" | grep -q '"now"' || { echo "API has no data"; exit 1; }
echo "API OK"

curl -fsS "$API/" | grep -qi "<html" || { echo "Dashboard not served"; exit 1; }
echo "Dashboard OK"

H=(-H "Content-Type: application/json" -H "Accept: application/json, text/event-stream")
init=$(curl -fsS "$MCP" "${H[@]}" -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"smoke","version":"1"}}}')
echo "$init" | grep -q '"tube-mes"' || { echo "MCP initialize failed: $init"; exit 1; }
echo "MCP initialize OK"

call() { curl -fsS "$MCP" "${H[@]}" -H "MCP-Protocol-Version: 2025-06-18" -d "$1"; }
tools=$(call '{"jsonrpc":"2.0","id":2,"method":"tools/list"}')
for t in get_oee get_top_downtime_causes propose_downtime_reason apply_change; do
  echo "$tools" | grep -q "\"$t\"" || { echo "missing tool $t"; exit 1; }
done
echo "MCP tools OK"

causes=$(call '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_top_downtime_causes","arguments":{"machine_code":"WELD-01","from":"2026-01-14","to":"2026-01-15","top":1}}}')
echo "$causes" | grep -q 'IMPEDER_FAILURE' || { echo "unexpected top cause: $causes"; exit 1; }
echo "MCP read OK (top weld cause yesterday = IMPEDER_FAILURE)"

proposal=$(call '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"propose_order_priority","arguments":{"order_code":"PO-0042","new_priority":1,"comment":"smoke test"}}}')
change_id=$(echo "$proposal" | grep -oE '[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}' | head -1)
[ -n "$change_id" ] || { echo "no change_id: $proposal"; exit 1; }
blocked=$(call "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"apply_change\",\"arguments\":{\"change_id\":\"$change_id\"}}}")
echo "$blocked" | grep -q 'APPROVAL_REQUIRED' || { echo "write was not blocked: $blocked"; exit 1; }
echo "MCP write without approval blocked OK"
echo "All smoke checks passed."
