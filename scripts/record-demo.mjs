// Records the README demo as PNG frames + durations (frames.json). make-gif.sh turns them into docs/images/demo.gif.
// Story: an alarm on the line -> the AI agent investigates over MCP -> it can only propose -> a person approves -> applied + audited.
// Every number on screen comes from the running stack (simulator seed 42). The MCP calls are made by this script with the
// alarm agent's client name, exactly as the agent sends them; the agent's Claude run itself is not what is recorded.
//
//   docker compose down -v && docker compose up -d --build
//   docker compose run --rm agent --detect-only > .demo-alarms.txt
//   docker run --rm --network host -v "$PWD:/work" -w /work mcr.microsoft.com/playwright:v1.63.0-noble \
//     sh -c "npm i --no-save playwright@1.63.0 >/dev/null && node scripts/record-demo.mjs"
//   ./scripts/make-gif.sh
import { chromium } from "playwright";
import { mkdirSync, writeFileSync, rmSync, readFileSync, existsSync } from "node:fs";

const BASE = process.env.BASE ?? "http://localhost:8080";
const MCP = process.env.MCP ?? "http://localhost:5100/mcp";
const APPROVER_KEY = process.env.MES_APPROVER_KEY ?? "local-approver-key";
const OUT = ".demo-frames";
rmSync(OUT, { recursive: true, force: true });
mkdirSync(OUT, { recursive: true });

// ---------- MCP, as the alarm agent sends it (stateless HTTP, client info in _meta) ----------
let rpcId = 0;
async function mcp(name, args) {
  const res = await fetch(MCP, {
    method: "POST",
    headers: {
      "Content-Type": "application/json", Accept: "application/json, text/event-stream",
      "MCP-Protocol-Version": "2026-07-28", "Mcp-Method": "tools/call", "Mcp-Name": name,
    },
    body: JSON.stringify({
      jsonrpc: "2.0", id: ++rpcId, method: "tools/call",
      params: {
        name, arguments: args,
        _meta: {
          "io.modelcontextprotocol/protocolVersion": "2026-07-28",
          "io.modelcontextprotocol/clientInfo": { name: "alarm-agent", version: "1.0.0" },
          "io.modelcontextprotocol/clientCapabilities": {},
        },
      },
    }),
  });
  const text = await res.text();
  const data = text.split("\n").find((l) => l.startsWith("data: "))?.slice(6) ?? text;
  const result = JSON.parse(data).result;
  return { isError: !!result.isError, body: JSON.parse(result.content[0].text) };
}

// ---------- page + overlay ----------
const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1280, height: 720 }, deviceScaleFactor: 1, colorScheme: "dark" });
const frames = [];
async function frame(seconds) {
  const file = `${OUT}/${String(frames.length).padStart(3, "0")}.png`;
  await page.screenshot({ path: file });
  frames.push({ file, seconds });
}

const OVERLAY = `
#dx-top{position:fixed;left:0;right:0;top:0;z-index:60;height:64px;display:flex;align-items:center;gap:16px;padding:0 22px;
  background:#0b0b0d;border-bottom:1px solid rgba(255,255,255,.08);font:15px Inter,system-ui,sans-serif;color:#eee}
#dx-step{display:flex;align-items:center;gap:12px;min-width:0}
#dx-num{flex:none;width:34px;height:34px;border-radius:50%;background:#e76624;color:#fff;font-weight:700;font-size:17px;display:grid;place-items:center}
#dx-title{font-size:19px;font-weight:650;white-space:nowrap}
#dx-sub{color:#a9a9a9;font-size:13px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
#dx-lanes{margin-left:auto;display:flex;align-items:center;gap:6px;flex:none}
.dx-lane{display:flex;align-items:center;gap:7px;padding:6px 12px;border-radius:999px;border:1px solid rgba(255,255,255,.12);color:#8a8a8a;font-size:13px}
.dx-lane svg{width:16px;height:16px}
.dx-lane.on{color:#fff;border-color:var(--c);background:color-mix(in srgb,var(--c) 22%,transparent);box-shadow:0 0 18px -4px var(--c)}
.dx-sep{color:#555;font-size:14px}
#dx-cap{position:fixed;left:0;right:0;bottom:0;z-index:60;padding:11px 22px 13px;background:rgba(8,8,10,.95);border-top:2px solid #e76624;
  font:13px ui-monospace,Menlo,monospace;color:#9dc8f7;white-space:pre-wrap;line-height:1.45}
#dx-cap:empty{display:none}
#dx-cap b{color:#fff;font:600 14px Inter,system-ui,sans-serif}
#dx-arrows{position:fixed;left:0;top:0;width:100vw;height:100vh;z-index:55;pointer-events:none}
.dx-note{position:fixed;z-index:58;max-width:340px;padding:9px 12px;border-radius:10px;background:#fff;color:#111;font:600 14px/1.35 Inter,system-ui,sans-serif;
  box-shadow:0 10px 30px rgba(0,0,0,.5)}
.dx-note small{display:block;font-weight:500;color:#555;font-size:12px;margin-top:2px}
.dx-ring{position:fixed;z-index:54;border:3px solid #ffd24a;border-radius:12px;box-shadow:0 0 0 4px rgba(255,210,74,.25),0 0 26px rgba(255,210,74,.45);pointer-events:none}
#dx-cursor{position:fixed;z-index:70;left:0;top:0;width:26px;height:26px;pointer-events:none;display:none;transition:transform .5s cubic-bezier(.4,.1,.2,1)}
#dx-ripple{position:fixed;z-index:69;width:14px;height:14px;border-radius:50%;border:3px solid #ffd24a;pointer-events:none;opacity:0}
#dx-ripple.go{animation:dxr .4s ease-out}
@keyframes dxr{from{transform:scale(.4);opacity:1}to{transform:scale(3.2);opacity:0}}
#dx-end{position:fixed;inset:0;z-index:80;background:radial-gradient(1200px 600px at 50% 40%,#1b1410,#09090b);display:none;align-items:center;justify-content:center;flex-direction:column;gap:26px;
  font:16px Inter,system-ui,sans-serif;color:#eee}
`;
const ICON = {
  machine: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M3 21V10l6 4V10l6 4V6l6 4v11z"/></svg>',
  ai: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><rect x="4" y="7" width="16" height="12" rx="3"/><path d="M12 3v4M9 13h.01M15 13h.01"/></svg>',
  person: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="8" r="4"/><path d="M4 21c1.5-4 4.5-6 8-6s6.5 2 8 6"/></svg>',
  mes: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><ellipse cx="12" cy="6" rx="8" ry="3"/><path d="M4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6"/></svg>',
};

async function installOverlay() {
  await page.evaluate(([css, icon]) => {
    document.querySelector("header.bar").style.position = "relative";
    if (document.getElementById("dx-top")) return;
    const st = document.createElement("style"); st.textContent = css; document.head.appendChild(st);
    const lane = (k, label, c) => `<div class="dx-lane" data-k="${k}" style="--c:${c}">${icon[k]}${label}</div>`;
    document.body.insertAdjacentHTML("beforeend", `
      <div id="dx-top"><div id="dx-step"><div id="dx-num">1</div><div><div id="dx-title"></div><div id="dx-sub"></div></div></div>
        <div id="dx-lanes">${lane("machine", "Line", "#3b8ef0")}<span class="dx-sep">→</span>${lane("ai", "AI agent", "#e76624")}<span class="dx-sep">→</span>${lane("person", "Supervisor", "#19c37d")}<span class="dx-sep">→</span>${lane("mes", "MES + audit", "#b48cff")}</div></div>
      <svg id="dx-arrows"></svg><div id="dx-cap"></div><div id="dx-ripple"></div>
      <svg id="dx-cursor" viewBox="0 0 24 24"><path d="M4 2l15 9-7 1.6L8.6 20z" fill="#fff" stroke="#111" stroke-width="1.4" stroke-linejoin="round"/></svg>
      <div id="dx-end"></div>`);
    document.getElementById("dx-cursor").style.transform = "translate(1180px,600px)";
  }, [OVERLAY, ICON]);
}

async function step(num, title, sub, actors, caption = "") {
  await page.evaluate(([num, title, sub, actors, caption]) => {
    document.getElementById("dx-num").textContent = num;
    document.getElementById("dx-title").textContent = title;
    document.getElementById("dx-sub").textContent = sub;
    document.querySelectorAll(".dx-lane").forEach((l) => l.classList.toggle("on", actors.includes(l.dataset.k)));
    document.getElementById("dx-cap").innerHTML = caption;
  }, [num, title, sub, actors, caption]);
}
const esc = (s) => String(s).replace(/[&<>]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;" }[c]));
const cap = (label, lines) => `<b>${esc(label)}</b>\n` + lines.map(esc).join("\n");

// A white note with a curved arrow to the target (a selector or a point), and a glowing ring around the target.
async function point(target, text, small, notePos, pad = 6) {
  await page.evaluate(([target, text, small, notePos, pad]) => {
    const el = typeof target === "string" ? document.querySelector(target) : null;
    const r = el ? el.getBoundingClientRect() : { left: target.x - 12, top: target.y - 12, width: 24, height: 24 };
    const ring = document.createElement("div"); ring.className = "dx-ring dx-tmp";
    Object.assign(ring.style, { left: `${r.left - pad}px`, top: `${r.top - pad}px`, width: `${r.width + 2 * pad}px`, height: `${r.height + 2 * pad}px` });
    document.body.appendChild(ring);
    const note = document.createElement("div"); note.className = "dx-note dx-tmp";
    note.innerHTML = text + (small ? `<small>${small}</small>` : "");
    Object.assign(note.style, { left: `${notePos.x}px`, top: `${notePos.y}px` });
    document.body.appendChild(note);
    const nb = note.getBoundingClientRect();
    // Target point: the side of the ring that faces the note.
    const cx = r.left + r.width / 2, cy = r.top + r.height / 2;
    const ncx = nb.left + nb.width / 2, ncy = nb.top + nb.height / 2;
    let tx = cx, ty = cy;
    if (Math.abs(ncx - cx) / (r.width / 2 + 1) > Math.abs(ncy - cy) / (r.height / 2 + 1)) tx = ncx < cx ? r.left - pad - 4 : r.right + pad + 4;
    else ty = ncy < cy ? r.top - pad - 4 : r.bottom + pad + 4;
    // Start point: the side of the note that faces the target.
    let sx = ncx, sy = ncy;
    if (tx < nb.left) sx = nb.left; else if (tx > nb.right) sx = nb.right;
    if (ty < nb.top) sy = nb.top; else if (ty > nb.bottom) sy = nb.bottom;
    if (sx !== ncx && sy !== ncy) sy = ncy;
    const mx = (sx + tx) / 2, my = Math.min(sy, ty) - 36;
    const id = "h" + Math.random().toString(36).slice(2);
    document.getElementById("dx-arrows").insertAdjacentHTML("beforeend", `<g class="dx-tmp"><defs><marker id="${id}" viewBox="0 0 10 10" refX="7" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="#ffd24a"/></marker></defs>
      <path d="M${sx},${sy} Q${mx},${my} ${tx},${ty}" fill="none" stroke="#ffd24a" stroke-width="3.5" stroke-linecap="round" marker-end="url(#${id})"/></g>`);
  }, [target, text, small, notePos, pad]);
}
const clearNotes = () => page.evaluate(() => document.querySelectorAll(".dx-tmp").forEach((e) => e.remove()));
async function scrollTo(sel, offset = 80) {
  await page.evaluate(([s, o]) => { const el = document.querySelector(s); window.scrollTo(0, el.getBoundingClientRect().top + window.scrollY - o); }, [sel, offset]);
  await page.waitForTimeout(150);
}
const openTab = async (name) => { await page.evaluate((n) => showTab(n), name); await page.waitForSelector(`#tab-${name}:not([hidden])`); await page.waitForTimeout(350); };
const center = async (sel) => { const b = await page.locator(sel).first().boundingBox(); return { x: b.x + b.width / 2, y: b.y + b.height / 2 }; };
async function moveCursor(to) {
  await page.evaluate(({ x, y }) => { const c = document.getElementById("dx-cursor"); c.style.display = "block"; c.style.transform = `translate(${x - 3}px,${y - 2}px)`; }, to);
  for (let i = 0; i < 6; i++) { await page.waitForTimeout(85); await frame(0.08); }
}
async function clickFx(to) {
  await page.evaluate(({ x, y }) => { const r = document.getElementById("dx-ripple"); r.style.left = `${x - 7}px`; r.style.top = `${y - 7}px`; r.classList.remove("go"); void r.offsetWidth; r.classList.add("go"); }, to);
  for (let i = 0; i < 4; i++) { await page.waitForTimeout(90); await frame(0.08); }
}

// ---------- the story ----------
await page.goto(BASE + "/#line", { waitUntil: "networkidle" });
await page.waitForSelector("body[data-ready=true]");
await installOverlay();

const clock = (await mcp("get_plant_clock", {})).body;
const weld = (await mcp("get_machine_status", { machine_code: "WELD-01" })).body.machines[0];
const now = clock.now, from = new Date(Date.parse(now) - 8 * 3600e3).toISOString().replace(".000Z", "Z");
const spc = (await mcp("get_spc_chart", { from, to: now })).body;
const beyond = spc.violations.filter((v) => v.rule === "BEYOND_3_SIGMA");
const alarmsTxt = existsSync(".demo-alarms.txt") ? readFileSync(".demo-alarms.txt", "utf8") : "";
const lotLine = alarmsTxt.split("\n").find((l) => l.startsWith("[SpcOutOfControl]"));
if (!lotLine) throw new Error("Run `docker compose run --rm agent --detect-only > .demo-alarms.txt` first (real detector output).");
const lot = lotLine.match(/target (\S+)\)/)[1];

// 1. The line
await scrollTo(".kpis", 76);
await step(1, "The line, live from the MES", "Fictional tube mill · seed 42 · plant clock 2026-01-15 10:00 UTC", ["machine"],
  cap("What the shop floor reports (PLC events over MQTT):", [`WELD-01 ${weld.state}, ${weld.minutes_in_state} min, stop #${weld.open_downtime.event_id}: ${weld.open_downtime.reason_description}`]));
await point(".station.action .alert", "Welder stopped, nobody recorded why", null, { x: 120, y: 560 }, 4);
await frame(3.4);
await clearNotes();

// 2. Alarm fires
await openTab("quality");
await scrollTo("#quality-h", 84);
const pts = await page.$$eval("#spc circle.sp", (cs) => cs.filter((c) => c.getAttribute("r") === "5.5").map((c) => { const b = c.getBoundingClientRect(); return { x: b.left + b.width / 2, y: b.top + b.height / 2 }; }));
const last = beyond.at(-1);
await step(2, "An alarm fires", "Outer diameter beyond its control limit, the tubes are still inside the spec", ["machine"],
  cap("Alarm detection (plain code; real output of `agent --detect-only`):", [lotLine.trim()]));
await point(pts.at(-1), `${beyond.length} points above the control limit`, `latest ${last.at.slice(11, 16)} UTC, +${last.deviation_mm} mm`, { x: 150, y: 170 }, 8);
await frame(4.2);
await clearNotes();

// 3. AI investigates (MCP)
const trace = (await mcp("trace_material", { lot_code: lot })).body;
await page.fill("#trace-q", lot);
await page.locator("#trace-form button").click();
await page.waitForSelector("#trace .node.focus");
await page.waitForTimeout(150);
await step(3, "The AI agent investigates", "Read-only MCP tools: SPC chart, genealogy", ["ai"],
  cap("MCP calls (real results):", [
    `get_spc_chart(last 8 h) -> in_control=${spc.in_control}, ${beyond.length} points beyond 3σ, Cpk ${spc.cpk}, spec ±${spc.usl_mm} mm, ${spc.out_of_spec} out of spec`,
    `trace_material(${lot}) -> ${trace.good_qty.toLocaleString("en-US")} good tubes, ${trace.coils.length} coils, max |dev| ${trace.od_measurements.max_abs_deviation_mm} mm`,
  ]));
await point("#trace .node.focus", "The lot made while it drifted", `${trace.coils.length} coils traced back to their steel heats`, { x: 760, y: 520 }, 5);
await frame(4.4);
await clearNotes();

// 4. AI proposes, the server blocks apply
const reason = `Outer diameter beyond the upper control limit at ${beyond.map((v) => v.at.slice(11, 16)).join(" and ")} UTC (${beyond.map((v) => "+" + v.deviation_mm).join(" and ")} mm, spec ±${spc.usl_mm} mm). Inspect the lot before it ships.`;
const proposal = (await mcp("propose_lot_hold", { lot_code: lot, reason })).body;
const changeId = proposal.change_id;
const blocked = await mcp("apply_change", { change_id: changeId });
await page.waitForSelector(`.change[data-id="${changeId}"]`, { state: "attached", timeout: 10000 });
await openTab("approvals");
await scrollTo("#approvals", 78);
await step(4, "It can only propose", "The change waits for a person; applying it now is refused by the server", ["ai"],
  cap("MCP calls (real results):", [
    `propose_lot_hold(${lot}) -> ${proposal.status}, change ${changeId.slice(0, 8)}…  (nothing changed)`,
    `apply_change(${changeId.slice(0, 8)}…) -> ${blocked.body.error_code}: ${blocked.body.message}`,
  ]));
await point(`.change[data-id="${changeId}"]`, "Proposed by the AI, with its evidence", "PENDING · nothing changes until a person approves", { x: 150, y: 455 }, 5);
await frame(4.6);
await clearNotes();

// 5. Supervisor approves
await step(5, "A supervisor approves", "With an approver key the AI never has", ["person"], "");
await moveCursor(await center("#appr-name"));
await clickFx(await center("#appr-name"));
await page.fill("#appr-name", "quality-lead");
await frame(0.5);
await moveCursor(await center("#appr-key"));
await clickFx(await center("#appr-key"));
await page.fill("#appr-key", APPROVER_KEY);
await frame(0.6);
const approveBtn = await center(`.change[data-id="${changeId}"] .approve`);
await moveCursor(approveBtn);
await frame(0.6);
await clickFx(approveBtn);
await page.locator(`.change[data-id="${changeId}"] .approve`).click();
await page.waitForSelector(`.change[data-id="${changeId}"]`, { state: "detached", timeout: 10000 });
const decided = await (await fetch(`${BASE}/api/changes/${changeId}`)).json();
await step(5, "A supervisor approves", "With an approver key the AI never has", ["person"],
  cap("Dashboard -> MES (real result):", [`POST /api/changes/${changeId.slice(0, 8)}…/approve  (approver key) -> ${decided.status} by ${decided.decided_by}`]));
await frame(2.2);
await page.evaluate(() => (document.getElementById("dx-cursor").style.display = "none"));

// 6. Applied + audit
const applied = (await mcp("apply_change", { change_id: changeId })).body;
await page.reload({ waitUntil: "networkidle" });
await page.waitForSelector("body[data-ready=true]");
await installOverlay();
await openTab("approvals");
await scrollTo("#audit-h", 78);
await step(6, "Applied, and on the record", "One transaction: the change and its audit entry", ["mes"],
  cap("MCP call (real result):", [`apply_change(${changeId.slice(0, 8)}…) -> applied=${applied.applied}, audit entry #${applied.audit_entry_id}: who, approver, before -> after`]));
await point("#audit li:first-child", "Who proposed, who approved, before → after", null, { x: 760, y: 140 }, 4);
await frame(4.4);
await clearNotes();
await openTab("quality");
await page.fill("#trace-q", "PO-0036");
await page.locator("#trace-form button").click();
await page.waitForSelector("#trace .node.held");
await scrollTo("#quality-h", 84);
await point("#trace .node.held", "Lot on hold: it will not ship until inspected", null, { x: 700, y: 540 }, 5);
await frame(3.6);
await clearNotes();

// 7. The whole loop
await page.evaluate(([icon]) => {
  const box = (k, c, t, s) => `<div style="display:flex;flex-direction:column;align-items:center;gap:10px;width:190px;text-align:center">
    <div style="width:64px;height:64px;border-radius:18px;display:grid;place-items:center;color:${c};background:color-mix(in srgb,${c} 18%,transparent);border:1px solid ${c}">
      ${icon[k].replace("<svg", '<svg width="30" height="30"')}</div>
    <div style="font-weight:650;font-size:17px">${t}</div><div style="color:#a8a8a8;font-size:13px;line-height:1.4">${s}</div></div>`;
  const arrow = `<div style="color:#ffd24a;font-size:30px;padding-top:14px">→</div>`;
  const end = document.getElementById("dx-end");
  end.innerHTML = `<div style="font-size:30px;font-weight:700">AI on the shop floor, with a person in charge</div>
    <div style="display:flex;align-items:flex-start;gap:14px">
      ${box("machine", "#3b8ef0", "Line", "PLC events over MQTT<br>SPC alarm fires")}${arrow}
      ${box("ai", "#e76624", "AI agent", "investigates over MCP<br>can only propose")}${arrow}
      ${box("person", "#19c37d", "Supervisor", "approves with a key<br>the AI never has")}${arrow}
      ${box("mes", "#b48cff", "MES", "applies + audit log<br>who · when · before/after")}</div>
    <div style="color:#9dc8f7;font:14px ui-monospace,monospace">C# · MCP · .NET 10 · PostgreSQL · MQTT · OpenTelemetry · github.com/Iv4nLanna/MES-MCP</div>
    <div style="color:#777;font-size:12px;max-width:820px;text-align:center">Fictional data. The MCP calls in this demo were sent by the recording script with the alarm agent's client name; every result shown is a real output of the running stack.</div>`;
  end.style.display = "flex";
}, [ICON]);
await frame(4.8);

writeFileSync(`${OUT}/frames.json`, JSON.stringify(frames, null, 1));
await browser.close();
console.log(`Recorded ${frames.length} frames, ${frames.reduce((a, f) => a + f.seconds, 0).toFixed(1)} s. blocked=${blocked.body.error_code}, applied=${applied.applied}`);
