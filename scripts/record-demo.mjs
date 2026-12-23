// Records the README demo as PNG frames + durations (frames.json). make-gif.sh turns them into docs/images/demo.gif.
// Every number on screen comes from the running stack (simulator seed 42); the captions show the real MCP calls.
//   docker compose down -v && docker compose up -d --build
//   docker run --rm --network host -v "$PWD:/work" -w /work mcr.microsoft.com/playwright:v1.63.0-noble \
//     sh -c "npm i --no-save playwright@1.63.0 >/dev/null && node scripts/record-demo.mjs"
//   ./scripts/make-gif.sh
import { chromium } from "playwright";
import { mkdirSync, writeFileSync, rmSync } from "node:fs";

const BASE = process.env.BASE ?? "http://localhost:8080";
const MCP = process.env.MCP ?? "http://localhost:5100/mcp";
const APPROVER_KEY = process.env.MES_APPROVER_KEY ?? "local-approver-key";
const OUT = ".demo-frames";
rmSync(OUT, { recursive: true, force: true });
mkdirSync(OUT, { recursive: true });

let id = 0;
async function mcp(name, args) {
  const res = await fetch(MCP, {
    method: "POST",
    headers: { "Content-Type": "application/json", Accept: "application/json, text/event-stream", "MCP-Protocol-Version": "2025-06-18" },
    body: JSON.stringify({ jsonrpc: "2.0", id: ++id, method: "tools/call", params: { name, arguments: args } }),
  });
  const text = await res.text();
  const data = text.split("\n").find((l) => l.startsWith("data: "))?.slice(6) ?? text;
  const result = JSON.parse(data).result;
  return { isError: !!result.isError, body: JSON.parse(result.content[0].text) };
}

const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1280, height: 720 }, deviceScaleFactor: 1, colorScheme: "dark" });
const frames = [];
async function frame(seconds) {
  const file = `${OUT}/${String(frames.length).padStart(3, "0")}.png`;
  await page.screenshot({ path: file });
  frames.push({ file, seconds });
}
async function caption(step, title, code) {
  await page.evaluate(([step, title, code]) => {
    let bar = document.getElementById("demo-caption");
    if (!bar) {
      bar = document.createElement("div");
      bar.id = "demo-caption";
      bar.style.cssText = "position:fixed;left:0;right:0;bottom:0;z-index:50;background:rgba(8,8,8,.94);border-top:2px solid #e76624;" +
        "padding:12px 22px 14px;font:15px system-ui,sans-serif;color:#efefef;box-shadow:0 -8px 30px rgba(0,0,0,.6)";
      document.body.appendChild(bar);
    }
    const esc = (s) => s.replace(/[&<>]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;" }[c]));
    bar.innerHTML = `<div style="display:flex;gap:12px;align-items:baseline"><span style="background:#e76624;color:#fff;border-radius:6px;padding:1px 8px;font-weight:700;font-size:13px">${step}</span>` +
      `<b style="font-size:16px">${esc(title)}</b></div>` +
      (code ? `<div style="margin-top:6px;font:13px ui-monospace,Menlo,monospace;color:#9dc8f7;white-space:pre-wrap">${esc(code)}</div>` : "");
  }, [step, title, code ?? ""]);
}
const scrollTo = (sel, block = "start") => page.evaluate(([s, b]) => document.querySelector(s).scrollIntoView({ block: b }), [sel, block]);

await page.goto(BASE, { waitUntil: "networkidle" });
await page.waitForSelector("body[data-ready=true]");
await page.evaluate(() => (document.querySelector("header.bar").style.position = "relative"));
const N = 8;

// 1. Live view
await caption(`1/${N}`, "A simulated tube mill, live from the MES (fictional data, seed 42)", "The welder WELD-01 is stopped and nobody has recorded why. Below: what each machine did in the last 24 hours.");
await frame(3.6);

// 2. The question an AI answers through MCP
const clock = (await mcp("get_plant_clock", {})).body;
const y = clock.yesterday;
const oee = (await mcp("get_oee", { machine_code: "WELD-01", from: y.from, to: y.to, granularity: "shift" })).body;
const total = oee.machines[0].total;
const worst = oee.machines[0].buckets.reduce((a, b) => (b.oee.oee < a.oee.oee ? b : a));
const causes = (await mcp("get_top_downtime_causes", { machine_code: "WELD-01", from: y.from, to: y.to, top: 1 })).body.causes[0];
await scrollTo("#perf-h");
await caption(`2/${N}`, "Ask the AI: \"Why did the welder's OEE drop yesterday?\"",
  `get_oee(WELD-01, yesterday) -> ${(total.oee * 100).toFixed(1)}%, worst: ${worst.label} at ${(worst.oee.oee * 100).toFixed(1)}%\n` +
  `get_top_downtime_causes(WELD-01, yesterday) -> ${causes.reason_code}: ${causes.events} stops, ${causes.minutes} min`);
await frame(4.2);
await scrollTo("#loss-h");
const L = total.losses;
await caption(`2/${N}`, "Where the minutes went: stops, slow running, scrap",
  `get_oee -> of ${L.planned_production_minutes} planned min: ${L.availability_loss_minutes} stopped, ${Math.round(L.performance_loss_minutes)} slow, ${Math.round(L.quality_loss_minutes)} scrap, ${Math.round(L.fully_productive_minutes)} productive`);
await frame(3.6);
await scrollTo("#heat-h", "start");
const cells = page.locator('#heat rect.hc[data-r="1"]');
const box = await cells.nth(16).boundingBox();
await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
await page.waitForTimeout(150);
await caption(`2/${N}`, "Shift B (14:00-22:00) is where it happened", `get_oee(WELD-01, yesterday, granularity=shift) -> ${worst.label}: ${worst.oee.unplanned_downtime_minutes} min stopped, ${worst.oee.scrap_qty} scrap`);
await frame(3.2);
await page.mouse.move(5, 5);

// 3. Quality: SPC + genealogy
const now = clock.now, from24 = new Date(Date.parse(now) - 24 * 3600e3).toISOString().replace(".000Z", "Z");
const spc = (await mcp("get_spc_chart", { from: from24, to: now })).body;
const last = spc.violations.at(-1);
const running = (await mcp("list_production_orders", { status: "in_progress", limit: 1 })).body.orders[0].order_code;
const trace = (await mcp("trace_material", { order_code: running })).body;
await scrollTo("#quality-h");
await page.evaluate(() => window.scrollBy(0, -16));
await caption(`3/${N}`, "\"Is the tube diameter OK? Where did this steel come from?\"",
  `get_spc_chart(last 24 h) -> in_control=${spc.in_control}, ${spc.violations.length} alarms, last ${last.at.slice(11, 16)} ${last.rule} +${last.deviation_mm} mm (spec ±${spc.usl_mm}), Cpk ${spc.cpk}\n` +
  `trace_material(${running}) -> ${trace.coils.length} coils, heats ${trace.heats.join(", ")}, ${trace.lots.length} lots`);
await frame(4.8);

// 4. Propose (changes nothing)
const status = (await mcp("get_machine_status", { machine_code: "WELD-01" })).body;
const eventId = status.machines[0].open_downtime.event_id;
const proposal = (await mcp("propose_downtime_reason", { event_id: eventId, reason_code: "COOLING_WATER_LOW", note: "Operator reports low flow on the cooling circuit" })).body;
const changeId = proposal.change_id;
await scrollTo("#approvals", "start");
await page.evaluate(() => window.scrollBy(0, -16));
await page.waitForSelector(`.change[data-id="${changeId}"]`, { timeout: 10000 });
await caption(`4/${N}`, "The operator tells the AI the cause. The AI can only PROPOSE the change",
  `propose_downtime_reason(event ${eventId}, COOLING_WATER_LOW) -> ${proposal.status}, change ${changeId.slice(0, 8)}... (nothing changed yet)`);
await frame(4.2);

// 5. Apply without approval: blocked by the server
const blocked = await mcp("apply_change", { change_id: changeId });
await caption(`5/${N}`, "The AI tries to apply it right away: the server refuses",
  `apply_change(${changeId.slice(0, 8)}...) -> ${blocked.body.error_code}: ${blocked.body.message}`);
await frame(4.2);

// 6. A human approves with a key the AI never has
await page.fill("#appr-name", "supervisor-demo");
await page.fill("#appr-key", APPROVER_KEY);
await caption(`6/${N}`, "A supervisor reviews before/after and approves in the MES", "The approver key lives only with people. The MCP server only holds the 'mcp' key, which cannot approve.");
await frame(2.8);
await page.locator(`.change[data-id="${changeId}"] .approve`).click();
await page.waitForSelector(`.change[data-id="${changeId}"]`, { state: "detached", timeout: 10000 });

// 7. Apply now works, and the audit log has who/approver/before/after
const applied = await mcp("apply_change", { change_id: changeId });
await page.reload({ waitUntil: "networkidle" });
await page.waitForSelector("body[data-ready=true]");
await page.evaluate(() => (document.querySelector("header.bar").style.position = "relative"));
await scrollTo("#audit-h", "start");
await page.evaluate(() => window.scrollBy(0, -16));
await caption(`7/${N}`, "Now apply_change runs, in one transaction with the audit entry",
  `apply_change(${changeId.slice(0, 8)}...) -> applied=${applied.body.applied}, audit entry #${applied.body.audit_entry_id}: who, approver, before -> after`);
await frame(4.4);

// 8. Back on the line
await page.evaluate(() => window.scrollTo(0, 0));
await caption(`8/${N}`, "The stop on WELD-01 now has its reason, recorded by the AI and approved by a human", "15 MCP tools · OEE, losses, SPC, genealogy, shift handover · github.com/Iv4nLanna/MES-MCP");
await frame(3.6);

writeFileSync(`${OUT}/frames.json`, JSON.stringify(frames, null, 1));
await browser.close();
console.log(`Recorded ${frames.length} frames. Applied=${applied.body.applied}, blocked=${blocked.body.error_code}`);
