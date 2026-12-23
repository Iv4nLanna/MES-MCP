// Records the README demo as a real-time video of the running stack (Chrome screencast frames + timestamps).
// make-video.sh turns the frames into docs/media/demo.mp4 (full quality) and docs/images/demo.gif (README).
// Story: what this is -> the plant -> an SPC alarm -> the AI agent investigates over MCP -> it can only propose
// -> a person approves -> applied and audited -> takeaways.
// Every number on screen comes from the running stack (simulator seed 42). The MCP calls are sent by this script
// with the alarm agent's client name, exactly as the agent sends them; the agent's Claude run itself is not recorded.
//
//   docker compose down -v && docker compose up -d --build
//   docker compose run --rm -T agent --detect-only > .demo-alarms.txt
//   docker run --rm --network host -v "$PWD:/work" -w /work mcr.microsoft.com/playwright:v1.63.0-noble \
//     sh -c "npm i --no-save playwright@1.63.0 >/dev/null && node scripts/record-demo.mjs"
//   ./scripts/make-video.sh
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

// ---------- overlay: title/end cards, narrated caption bar, notes with arrows, cursor ----------
const OVERLAY = `
#dx-cap{position:fixed;left:0;right:0;bottom:0;z-index:60;padding:14px 26px 16px;background:linear-gradient(180deg,rgba(8,9,11,.88),rgba(8,9,11,.97));
  border-top:1px solid rgba(255,255,255,.08);font:15px Inter,system-ui,sans-serif;color:#eee;transform:translateY(100%);transition:transform .5s cubic-bezier(.3,.7,.2,1)}
#dx-cap.on{transform:none}
#dx-cap .row{display:flex;align-items:center;gap:14px}
#dx-chip{flex:none;font:700 12px Inter,system-ui,sans-serif;letter-spacing:.06em;text-transform:uppercase;color:#111;background:#ffd24a;border-radius:6px;padding:4px 8px}
#dx-say{font-size:19px;font-weight:600;line-height:1.3;transition:opacity .35s}
#dx-say.fade{opacity:0}
#dx-code{margin-top:8px;font:13px/1.5 ui-monospace,Menlo,monospace;color:#9dc8f7;white-space:pre-wrap;min-height:0}
#dx-code .k{color:#8a8f98}
#dx-code .bad{color:#ff8a8a}
#dx-code .ok{color:#7ee08a}
#dx-bar{position:fixed;left:0;bottom:0;height:3px;background:#ffd24a;z-index:61;width:0;transition:width .8s linear}
#dx-tag{position:fixed;right:14px;top:66px;z-index:59;font:600 11px Inter,system-ui,sans-serif;color:#111;background:#ffd24a;border-radius:6px;padding:4px 8px;opacity:0;transition:opacity .4s}
#dx-tag.on{opacity:.95}
#dx-arrows{position:fixed;left:0;top:0;width:100vw;height:100vh;z-index:55;pointer-events:none}
.dx-note{position:fixed;z-index:58;max-width:330px;padding:10px 13px;border-radius:11px;background:#fff;color:#111;font:600 15px/1.35 Inter,system-ui,sans-serif;
  box-shadow:0 12px 34px rgba(0,0,0,.55);animation:dxin .45s cubic-bezier(.2,.8,.2,1) both}
.dx-note small{display:block;font-weight:500;color:#555;font-size:12.5px;margin-top:3px}
.dx-ring{position:fixed;z-index:54;border:3px solid #ffd24a;border-radius:12px;box-shadow:0 0 0 4px rgba(255,210,74,.22),0 0 28px rgba(255,210,74,.45);pointer-events:none;animation:dxring .5s ease-out both}
#dx-arrows path.a{stroke-dasharray:1;stroke-dashoffset:1;animation:dxdraw .55s ease-out .15s forwards}
@keyframes dxin{from{opacity:0;transform:translateY(8px) scale(.97)}}
@keyframes dxring{from{opacity:0;transform:scale(1.08)}}
@keyframes dxdraw{to{stroke-dashoffset:0}}
#dx-cursor{position:fixed;z-index:70;left:0;top:0;width:28px;height:28px;pointer-events:none;transition:transform .75s cubic-bezier(.45,.05,.2,1);filter:drop-shadow(0 3px 6px rgba(0,0,0,.6))}
#dx-ripple{position:fixed;z-index:69;width:16px;height:16px;border-radius:50%;border:3px solid #ffd24a;pointer-events:none;opacity:0}
#dx-ripple.go{animation:dxr .45s ease-out}
@keyframes dxr{from{transform:scale(.4);opacity:1}to{transform:scale(3.4);opacity:0}}
.dx-card{position:fixed;inset:0;z-index:80;background:radial-gradient(1100px 620px at 50% 38%,#1a1b1f,#08090b);display:flex;align-items:center;justify-content:center;flex-direction:column;
  gap:22px;font:16px Inter,system-ui,sans-serif;color:#eee;text-align:center;opacity:0;transition:opacity .7s;pointer-events:none}
.dx-card.on{opacity:1}
.dx-card .in{opacity:0;transform:translateY(12px);transition:opacity .6s,transform .6s cubic-bezier(.2,.8,.2,1)}
.dx-card.on .in{opacity:1;transform:none}
.dx-card h1{font-size:54px;margin:0;letter-spacing:-.02em;font-weight:750}
.dx-card .lead{font-size:24px;font-weight:600;max-width:900px;line-height:1.3}
.dx-card .body{font-size:17px;color:#b9bec6;max-width:820px;line-height:1.5}
.dx-card .stack{font:14px ui-monospace,Menlo,monospace;color:#9dc8f7}
.dx-card .fine{font-size:12.5px;color:#7a7f88;max-width:860px;line-height:1.5}
.dx-flow{display:flex;align-items:flex-start;gap:12px;margin-top:6px}
.dx-flow .b{display:flex;flex-direction:column;align-items:center;gap:9px;width:180px}
.dx-flow .i{width:58px;height:58px;border-radius:16px;display:grid;place-items:center;border:1px solid rgba(255,255,255,.18);background:rgba(255,255,255,.05)}
.dx-flow .i svg{width:28px;height:28px}
.dx-flow .t{font-weight:650;font-size:16px}
.dx-flow .s{color:#9aa1aa;font-size:13px;line-height:1.4}
.dx-flow .arr{color:#ffd24a;font-size:28px;padding-top:12px}
.dx-list{list-style:none;margin:0;padding:0;display:grid;gap:12px;text-align:left;font-size:19px}
.dx-list li{display:flex;gap:12px;align-items:baseline}
.dx-list li::before{content:"✓";color:#111;background:#ffd24a;border-radius:50%;width:22px;height:22px;flex:none;display:inline-grid;place-items:center;font-size:13px;font-weight:800;transform:translateY(2px)}
`;
const ICON = {
  machine: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M3 21V10l6 4V10l6 4V6l6 4v11z"/></svg>',
  ai: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><rect x="4" y="7" width="16" height="12" rx="3"/><path d="M12 3v4M9 13h.01M15 13h.01"/></svg>',
  person: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="8" r="4"/><path d="M4 21c1.5-4 4.5-6 8-6s6.5 2 8 6"/></svg>',
  mes: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><ellipse cx="12" cy="6" rx="8" ry="3"/><path d="M4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6"/></svg>',
};

// ---------- browser + screencast ----------
const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1280, height: 720 }, deviceScaleFactor: 1, colorScheme: "dark" });
const cdp = await page.context().newCDPSession(page);
const frames = [];
cdp.on("Page.screencastFrame", async (f) => {
  const file = `${OUT}/${String(frames.length).padStart(5, "0")}.jpg`;
  writeFileSync(file, Buffer.from(f.data, "base64"));
  frames.push({ file, ts: f.metadata.timestamp });
  try { await cdp.send("Page.screencastFrameAck", { sessionId: f.sessionId }); } catch {}
});
const wait = (ms) => page.waitForTimeout(ms);

async function install() {
  await page.evaluate(([css, icon]) => {
    const st = document.createElement("style"); st.textContent = css; document.head.appendChild(st);
    document.body.insertAdjacentHTML("beforeend", `
      <div id="dx-cap"><div class="row"><span id="dx-chip"></span><span id="dx-say"></span></div><div id="dx-code"></div></div>
      <div id="dx-bar"></div><div id="dx-tag">MCP calls sent by the demo script as the alarm agent · all results are real</div>
      <svg id="dx-arrows"></svg><div id="dx-ripple"></div>
      <svg id="dx-cursor" viewBox="0 0 24 24" style="transform:translate(1320px,640px)"><path d="M4 2l15 9-7 1.6L8.6 20z" fill="#fff" stroke="#111" stroke-width="1.4" stroke-linejoin="round"/></svg>
      <div id="dx-title" class="dx-card"></div><div id="dx-end" class="dx-card"></div>`);
    window.__icon = icon;
  }, [OVERLAY, ICON]);
}
const STEPS = 6;
async function say(step, text) {
  await page.evaluate(async ([step, text, n]) => {
    const s = document.getElementById("dx-say");
    if (s.textContent) { s.classList.add("fade"); await new Promise((r) => setTimeout(r, 330)); }
    document.getElementById("dx-chip").textContent = `Step ${step} of ${n}`;
    s.textContent = text; s.classList.remove("fade");
    document.getElementById("dx-cap").classList.add("on");
    document.getElementById("dx-bar").style.width = `${(step / n) * 100}%`;
  }, [step, text, STEPS]);
}
const clearCode = () => page.evaluate(() => (document.getElementById("dx-code").innerHTML = ""));
// Types one line into the caption's code area, like a terminal.
async function typeLine(html, cps = 70) {
  await page.evaluate(async ([html, cps]) => {
    const box = document.getElementById("dx-code");
    const line = document.createElement("div"); box.appendChild(line);
    const tmp = document.createElement("div"); tmp.innerHTML = html;
    const plain = tmp.textContent;
    for (let i = 1; i <= plain.length; i += 2) { line.textContent = plain.slice(0, i); await new Promise((r) => setTimeout(r, 2000 / cps)); }
    line.innerHTML = html;
  }, [html, cps]);
}
const esc = (s) => String(s).replace(/[&<>]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;" }[c]));
const tag = (on) => page.evaluate((on) => document.getElementById("dx-tag").classList.toggle("on", on), on);

// A white note with an arrow that draws itself to the target (a selector or a point), and a glowing ring around it.
async function point(target, text, small, notePos, pad = 6) {
  await page.evaluate(([target, text, small, notePos, pad]) => {
    const el = typeof target === "string" ? document.querySelector(target) : null;
    const r = el ? el.getBoundingClientRect() : { left: target.x - 12, top: target.y - 12, width: 24, height: 24, right: target.x + 12, bottom: target.y + 12 };
    const ring = document.createElement("div"); ring.className = "dx-ring dx-tmp";
    Object.assign(ring.style, { left: `${r.left - pad}px`, top: `${r.top - pad}px`, width: `${r.width + 2 * pad}px`, height: `${r.height + 2 * pad}px` });
    document.body.appendChild(ring);
    const note = document.createElement("div"); note.className = "dx-note dx-tmp";
    note.innerHTML = text + (small ? `<small>${small}</small>` : "");
    Object.assign(note.style, { left: `${notePos.x}px`, top: `${notePos.y}px` });
    document.body.appendChild(note);
    const nb = note.getBoundingClientRect();
    const cx = r.left + r.width / 2, cy = r.top + r.height / 2, ncx = nb.left + nb.width / 2, ncy = nb.top + nb.height / 2;
    let tx = cx, ty = cy;
    if (Math.abs(ncx - cx) / (r.width / 2 + 1) > Math.abs(ncy - cy) / (r.height / 2 + 1)) tx = ncx < cx ? r.left - pad - 4 : r.left + r.width + pad + 4;
    else ty = ncy < cy ? r.top - pad - 4 : r.top + r.height + pad + 4;
    let sx = ncx, sy = ncy;
    if (tx < nb.left) sx = nb.left; else if (tx > nb.right) sx = nb.right;
    if (ty < nb.top) sy = nb.top; else if (ty > nb.bottom) sy = nb.bottom;
    if (sx !== ncx && sy !== ncy) sy = ncy;
    const mx = (sx + tx) / 2, my = Math.min(sy, ty) - 36, id = "h" + Math.random().toString(36).slice(2);
    document.getElementById("dx-arrows").insertAdjacentHTML("beforeend", `<g class="dx-tmp"><defs><marker id="${id}" viewBox="0 0 10 10" refX="7" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="#ffd24a"/></marker></defs>
      <path class="a" pathLength="1" d="M${sx},${sy} Q${mx},${my} ${tx},${ty}" fill="none" stroke="#ffd24a" stroke-width="3.5" stroke-linecap="round" marker-end="url(#${id})"/></g>`);
  }, [target, text, small, notePos, pad]);
}
const clearNotes = () => page.evaluate(() => document.querySelectorAll(".dx-tmp").forEach((e) => e.remove()));
async function smoothScroll(y) {
  await page.evaluate((y) => window.scrollTo({ top: y, behavior: "smooth" }), y);
  await wait(900);
}
const centerOf = async (sel) => { const b = await page.locator(sel).first().boundingBox(); return { x: b.x + b.width / 2, y: b.y + b.height / 2 }; };
async function cursorTo(p) {
  await page.evaluate(({ x, y }) => (document.getElementById("dx-cursor").style.transform = `translate(${x - 4}px,${y - 3}px)`), p);
  await wait(820);
}
async function click(sel) {
  const p = await centerOf(sel);
  await cursorTo(p);
  await page.evaluate(({ x, y }) => { const r = document.getElementById("dx-ripple"); r.style.left = `${x - 8}px`; r.style.top = `${y - 8}px`; r.classList.remove("go"); void r.offsetWidth; r.classList.add("go"); }, p);
  await page.mouse.click(p.x, p.y);
  await wait(250);
}
async function card(id, html, holdMs) {
  await page.evaluate(([id, html]) => { const c = document.getElementById(id); c.innerHTML = html; requestAnimationFrame(() => c.classList.add("on")); }, [id, html]);
  await wait(holdMs);
}
const hideCard = (id) => page.evaluate((id) => document.getElementById(id).classList.remove("on"), id);

// ---------- data from the running stack ----------
const clock = (await mcp("get_plant_clock", {})).body;
const weld = (await mcp("get_machine_status", { machine_code: "WELD-01" })).body.machines[0];
const now = clock.now, from = new Date(Date.parse(now) - 8 * 3600e3).toISOString().replace(".000Z", "Z");
const alarmsTxt = existsSync(".demo-alarms.txt") ? readFileSync(".demo-alarms.txt", "utf8") : "";
const lotLine = alarmsTxt.split("\n").find((l) => l.startsWith("[SpcOutOfControl]"));
if (!lotLine) throw new Error("Run `docker compose run --rm -T agent --detect-only > .demo-alarms.txt` first (real detector output).");
const lot = lotLine.match(/target (\S+)\)/)[1];
if (!weld.open_downtime || weld.open_downtime.reason_code) throw new Error("Expected the welder's open stop without a reason: start from a fresh stack.");

// ---------- the story ----------
await page.setContent(`<html><head><style>${OVERLAY} body{margin:0;background:#08090b}</style></head><body><div id="dx-title" class="dx-card"></div></body></html>`);
await cdp.send("Page.startScreencast", { format: "jpeg", quality: 92, everyNthFrame: 1 });
await wait(400);
await card("dx-title", `
  <h1 class="in">MES-MCP</h1>
  <div class="lead in" style="transition-delay:.25s">An AI agent on the factory floor, with a person in charge</div>
  <div class="body in" style="transition-delay:.6s">A fictional tube mill runs a small MES. An AI agent can read it and propose changes through MCP
    (the Model Context Protocol). Nothing changes until a person approves it, and the server enforces that.</div>
  <div class="dx-flow in" style="transition-delay:1s">
    <div class="b"><div class="i">${ICON.machine}</div><div class="t">Shop floor</div><div class="s">3 machines, live over MQTT</div></div><div class="arr">→</div>
    <div class="b"><div class="i">${ICON.ai}</div><div class="t">AI agent</div><div class="s">investigates over MCP<br>can only propose</div></div><div class="arr">→</div>
    <div class="b"><div class="i">${ICON.person}</div><div class="t">Supervisor</div><div class="s">approves with a key<br>the AI never has</div></div><div class="arr">→</div>
    <div class="b"><div class="i">${ICON.mes}</div><div class="t">MES</div><div class="s">applies it and writes<br>the audit log</div></div></div>
  <div class="stack in" style="transition-delay:1.4s">C# · .NET 10 · MCP · PostgreSQL · MQTT · OpenTelemetry</div>`, 8200);
await hideCard("dx-title");
await wait(800);
// The dashboard loads on camera, so its first-paint animations (KPIs counting, stations, Gantt sweep) are in the video.
await page.goto(BASE + "/#line", { waitUntil: "domcontentloaded" });
await install();
await page.waitForSelector("body[data-ready=true]");
await wait(1400);

// 1. The plant
await say(1, "This is the MES of a fictional tube mill. Three machines report their state live from the shop floor.");
await wait(3200);
await point(".kpis", "Grey means normal. Colour means a person should look.", "amber: needs attention · red: act now", { x: 380, y: 210 }, 6);
await wait(3600);
await clearNotes();
await point(".station.action .alert", "The welder stopped and nobody recorded why", `stop #${weld.open_downtime.event_id} · ${weld.minutes_in_state} min · the only amber card`, { x: 70, y: 470 }, 5);
await typeLine(`<span class="k">shop floor →</span> WELD-01 ${weld.state} for ${weld.minutes_in_state} min, stop #${weld.open_downtime.event_id}: ${esc(weld.open_downtime.reason_description)}`);
await wait(3200);
await clearNotes(); await clearCode();
await say(1, "The last 24 hours of every machine: grey is production, red is a stop, amber is a stop nobody explained.");
await smoothScroll(560);
await wait(3400);
await smoothScroll(0);

// 2. An alarm fires
await say(2, "Meanwhile the tube diameter starts drifting. The quality tab shows it on an SPC chart.");
await click(".tabs [data-tab=quality]");
await wait(2600);
const spc = (await mcp("get_spc_chart", { from, to: now })).body;
const beyond = spc.violations.filter((v) => v.rule === "BEYOND_3_SIGMA");
const last = beyond.at(-1);
const pts = await page.$$eval("#spc circle.sp", (cs) => cs.filter((c) => c.getAttribute("r") === "5.5").map((c) => { const b = c.getBoundingClientRect(); return { x: b.left + b.width / 2, y: b.top + b.height / 2 }; }));
await point(pts.at(-1), `${beyond.length} points beyond the control limit`, `latest ${last.at.slice(11, 16)} UTC: +${last.deviation_mm} mm. Tubes still in spec (±${spc.usl_mm} mm), the process is not.`, { x: 130, y: 200 }, 10);
await typeLine(`<span class="k">alarm detector (plain code, real output) →</span> <span class="bad">${esc(lotLine.trim())}</span>`);
await wait(4600);
await clearNotes(); await clearCode();

// 3. The AI agent investigates over MCP
await tag(true);
await say(3, "An AI agent picks up the alarm and investigates through MCP, with read-only tools.");
await wait(1200);
await typeLine(`<span class="k">get_spc_chart(last 8 h) →</span> in_control=${spc.in_control}, ${beyond.length} points beyond 3σ, Cpk ${spc.cpk}, ${spc.out_of_spec} out of spec`);
const trace = (await mcp("trace_material", { lot_code: lot })).body;
await page.locator("#trace-q").fill(lot);
await page.locator("#trace-form button").click();
await page.waitForSelector("#trace .node.focus");
await typeLine(`<span class="k">trace_material(${lot}) →</span> ${trace.good_qty.toLocaleString("en-US")} good tubes from ${trace.coils.length} steel coils, max |dev| ${trace.od_measurements.max_abs_deviation_mm} mm`);
await point("#trace .node.focus", "The lot made while the diameter drifted", `${trace.good_qty.toLocaleString("en-US")} tubes, traced back to ${trace.coils.length} coils and their steel heats`, { x: 690, y: 470 }, 5);
await wait(4400);
await clearNotes(); await clearCode();

// 4. It can only propose
await say(4, "The agent proposes a quality hold on that lot. It cannot apply it: the server says no.");
const reason = `Outer diameter beyond the upper control limit at ${beyond.map((v) => v.at.slice(11, 16)).join(" and ")} UTC (${beyond.map((v) => "+" + v.deviation_mm).join(" and ")} mm, spec ±${spc.usl_mm} mm). Inspect the lot before it ships.`;
const proposal = (await mcp("propose_lot_hold", { lot_code: lot, reason })).body;
const changeId = proposal.change_id;
await typeLine(`<span class="k">propose_lot_hold(${lot}) →</span> ${proposal.status}, change ${changeId.slice(0, 8)}… (nothing changed yet)`);
const blocked = await mcp("apply_change", { change_id: changeId });
await typeLine(`<span class="k">apply_change(${changeId.slice(0, 8)}…) →</span> <span class="bad">${blocked.body.error_code}: ${esc(blocked.body.message)}</span>`);
await page.waitForSelector("#flag-approvals:not([hidden])", { timeout: 10000 });
await wait(400);
await point(".kpi[data-key=pending]", "Now it waits for a person", "the dashboard picked up the proposal by itself", { x: 760, y: 250 }, 5);
await wait(4200);
await clearNotes(); await clearCode(); await tag(false);

// 5. A person decides
await say(5, "A supervisor opens the proposal, reads the evidence and approves it with a key the AI never has.");
await click(".tabs [data-tab=approvals]");
await page.waitForSelector(`.change[data-id="${changeId}"]`);
await wait(700);
await point(`.change[data-id="${changeId}"] .diff`, "Exactly what would change, and why", "proposed by ai-agent via mcp (alarm-agent)", { x: 700, y: 440 }, 5);
await wait(3400);
await clearNotes();
await click("#appr-name");
await page.locator("#appr-name").fill("");
await page.locator("#appr-name").pressSequentially("quality-lead", { delay: 70 });
await click("#appr-key");
await page.locator("#appr-key").pressSequentially(APPROVER_KEY, { delay: 35 });
await wait(300);
await click(`.change[data-id="${changeId}"] .approve`);
await page.waitForSelector(`.change[data-id="${changeId}"]`, { state: "detached", timeout: 10000 });
const decided = await (await fetch(`${BASE}/api/changes/${changeId}`)).json();
await typeLine(`<span class="k">dashboard → MES (approver key) →</span> <span class="ok">${decided.status} by ${decided.decided_by}</span>`);
await wait(2200);
await clearCode();

// 6. Applied and audited
await tag(true);
await say(6, "Now the agent's apply goes through, in one transaction with its audit entry.");
const applied = (await mcp("apply_change", { change_id: changeId })).body;
await typeLine(`<span class="k">apply_change(${changeId.slice(0, 8)}…) →</span> <span class="ok">applied=${applied.applied}, audit entry #${applied.audit_entry_id}</span>`);
await page.waitForSelector("#audit li.fresh .what:has-text('quality hold')", { timeout: 10000 }).catch(() => {});
await wait(300);
await point("#audit li:first-child", "Who proposed, who approved, before → after", null, { x: 160, y: 470 }, 4);
await wait(4200);
await clearNotes(); await clearCode(); await tag(false);
await click(".tabs [data-tab=quality]");
await page.locator("#trace-q").fill("PO-0036");
await page.locator("#trace-form button").click();
await page.waitForSelector("#trace .node.held");
await wait(500);
await say(6, "The lot is on hold: it will not ship until someone inspects it.");
await point("#trace .node.held", "Lot on hold", "applied only after a person said yes", { x: 690, y: 500 }, 5);
await wait(3800);
await clearNotes();

// Takeaways
await card("dx-end", `
  <div class="lead in">What you just saw</div>
  <ul class="dx-list in" style="transition-delay:.3s">
    <li>The AI reads the plant through 16 MCP tools, never the database</li>
    <li>It can only propose. A person approves, and the server enforces it</li>
    <li>Every change is audited: who, when, before → after</li>
    <li>Shop floor over MQTT, traces in OpenTelemetry, 99 automated tests</li></ul>
  <div class="stack in" style="transition-delay:.7s">github.com/Iv4nLanna/MES-MCP</div>
  <div class="fine in" style="transition-delay:.9s">Fictional data. The agent's MCP calls in this video were sent by the recording script with the alarm agent's client name;
    every number and result on screen is a real output of the running stack.</div>`, 7800);

await cdp.send("Page.stopScreencast");
await wait(200);
// Durations from Chrome's frame timestamps; the last frame is held briefly.
const list = frames.map((f, i) => ({ file: f.file, seconds: +(((frames[i + 1]?.ts ?? f.ts + 1.2) - f.ts)).toFixed(4) }));
writeFileSync(`${OUT}/frames.json`, JSON.stringify(list));
await browser.close();
const total = list.reduce((a, f) => a + f.seconds, 0);
console.log(`Recorded ${frames.length} frames, ${total.toFixed(1)} s (avg ${(frames.length / total).toFixed(1)} fps). blocked=${blocked.body.error_code}, applied=${applied.applied}`);
