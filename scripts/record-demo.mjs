// Records the README demo: a short, real-time video of the running stack (Chrome screencast frames + timestamps).
// make-video.sh turns the frames into docs/media/demo.mp4 and docs/images/demo.gif.
// Story (about 45 s): what this is -> the plant -> an SPC alarm -> the AI agent investigates over MCP -> it can only
// propose -> a person approves -> applied, audited, lot on hold -> the operator assistant and tour -> takeaways.
// Every number on screen comes from the running stack (simulator seed 42). The MCP calls are sent by this script with the
// alarm agent's client name, exactly as the agent sends them (labelled on screen); the agent's Claude run is not recorded.
// Notes and arrows are placed from the target element's real bounding box, and every placement is checked
// (arrow tip on the target, note on screen, not covering the target or the caption); the run fails if one is off.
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

// ---------- overlay ----------
const OVERLAY = `
#dx-stage{transform-origin:0 0;transition:transform .6s cubic-bezier(.45,.05,.2,1);will-change:transform}
#dx-cap{position:fixed;left:0;right:0;bottom:0;z-index:95;padding:10px 22px 14px;background:#07080a;
  border-top:2px solid #ffd24a;font:15px Inter,system-ui,sans-serif;color:#fff;transform:translateY(100%);transition:transform .4s cubic-bezier(.3,.7,.2,1)}
#dx-cap.on{transform:none}
/* The stepper: every step of the story, the current one highlighted, the done ones ticked. */
#dx-steps{display:flex;align-items:center;gap:6px;margin-bottom:10px}
#dx-steps .st{display:flex;align-items:center;gap:6px;padding:3px 10px 3px 4px;border-radius:999px;font:700 12.5px Inter,system-ui,sans-serif;color:#6f747c;
  border:1px solid #2a2d33;white-space:nowrap;transition:all .3s}
#dx-steps .st i{font-style:normal;width:20px;height:20px;border-radius:50%;display:grid;place-items:center;background:#1d2025;color:#8a8f98;font-size:11.5px}
#dx-steps .st.done{color:#b9bec6;border-color:#3a3e45}
#dx-steps .st.done i{background:#3a3e45;color:#fff}
#dx-steps .st.now{color:#111;background:#ffd24a;border-color:#ffd24a;transform:scale(1.06);box-shadow:0 0 18px rgba(255,210,74,.45)}
#dx-steps .st.now i{background:#111;color:#ffd24a}
#dx-steps .ln{flex:1;height:2px;min-width:8px;background:#2a2d33;border-radius:1px}
#dx-steps .ln.done{background:#ffd24a}
#dx-cap .row{display:flex;align-items:center;gap:14px}
#dx-chip{flex:none;font:850 22px Inter,system-ui,sans-serif;color:#111;background:#ffd24a;border-radius:12px;min-width:44px;height:44px;display:grid;place-items:center;padding:0 8px}
#dx-say{font-size:23px;font-weight:700;line-height:1.25;letter-spacing:-.005em;transition:opacity .2s,transform .2s}
#dx-say.fade{opacity:0;transform:translateY(6px)}
#dx-code{font:13.5px/1.5 ui-monospace,Menlo,monospace;color:#a9d1ff;white-space:pre-wrap}
#dx-code:not(:empty){margin-top:8px;padding:6px 10px;border-radius:8px;background:#121418;border:1px solid #23262c}
#dx-code .k{color:#8a8f98} #dx-code .bad{color:#ff8a8a} #dx-code .ok{color:#7ee08a}
#dx-tag{position:fixed;right:12px;top:64px;z-index:96;pointer-events:none;font:700 12px Inter,system-ui,sans-serif;color:#111;background:#ffd24a;border-radius:6px;padding:4px 8px;opacity:0;transition:opacity .3s}
#dx-tag.on{opacity:.95}
#dx-arrows{position:fixed;left:0;top:0;width:100vw;height:100vh;z-index:57;pointer-events:none}
.dx-note{position:fixed;z-index:58;max-width:300px;padding:9px 12px;border-radius:10px;background:#fff;color:#111;font:650 15px/1.3 Inter,system-ui,sans-serif;
  box-shadow:0 12px 34px rgba(0,0,0,.55);animation:dxin .35s cubic-bezier(.2,.8,.2,1) both}
.dx-note small{display:block;font-weight:500;color:#555;font-size:12.5px;margin-top:3px}
.dx-ring{position:fixed;z-index:56;border:3px solid #ffd24a;border-radius:12px;box-shadow:0 0 0 4px rgba(255,210,74,.2),0 0 26px rgba(255,210,74,.45);pointer-events:none;animation:dxring .35s ease-out both}
#dx-arrows path.a{stroke-dasharray:1;stroke-dashoffset:1;animation:dxdraw .4s ease-out .1s forwards}
@keyframes dxin{from{opacity:0;transform:translateY(8px) scale(.96)}}
@keyframes dxring{from{opacity:0;transform:scale(1.1)}}
@keyframes dxdraw{to{stroke-dashoffset:0}}
#dx-cursor{position:fixed;z-index:99;left:0;top:0;width:28px;height:28px;pointer-events:none;transition:transform .45s cubic-bezier(.45,.05,.2,1);filter:drop-shadow(0 3px 6px rgba(0,0,0,.6))}
#dx-ripple{position:fixed;z-index:98;width:16px;height:16px;border-radius:50%;border:3px solid #ffd24a;pointer-events:none;opacity:0}
#dx-ripple.go{animation:dxr .4s ease-out}
@keyframes dxr{from{transform:scale(.4);opacity:1}to{transform:scale(3.2);opacity:0}}
.dx-card{position:fixed;inset:0;z-index:80;background:radial-gradient(1100px 620px at 50% 38%,#1a1b1f,#08090b);display:flex;align-items:center;justify-content:center;flex-direction:column;
  gap:20px;font:16px Inter,system-ui,sans-serif;color:#eee;text-align:center;opacity:0;transition:opacity .45s;pointer-events:none}
.dx-card.on{opacity:1}
.dx-card .in{opacity:0;transform:translateY(14px) scale(.98);transition:opacity .45s,transform .45s cubic-bezier(.2,.8,.2,1)}
.dx-card.on .in{opacity:1;transform:none}
.dx-card h1{font-size:60px;margin:0;letter-spacing:-.02em;font-weight:800}
.dx-card .lead{font-size:26px;font-weight:650;max-width:940px;line-height:1.25}
.dx-card .stack{font:14px ui-monospace,Menlo,monospace;color:#9dc8f7}
.dx-card .fine{font-size:12.5px;color:#7a7f88;max-width:860px;line-height:1.5}
.dx-flow{display:flex;align-items:flex-start;gap:10px}
.dx-flow .b{display:flex;flex-direction:column;align-items:center;gap:8px;width:170px}
.dx-flow .i{width:56px;height:56px;border-radius:16px;display:grid;place-items:center;border:1px solid rgba(255,255,255,.18);background:rgba(255,255,255,.05)}
.dx-flow .i svg{width:27px;height:27px}
.dx-flow .t{font-weight:700;font-size:16px}
.dx-flow .s{color:#9aa1aa;font-size:13px;line-height:1.35}
.dx-flow .arr{color:#ffd24a;font-size:26px;padding-top:12px}
.dx-list{list-style:none;margin:0;padding:0;display:grid;gap:12px;text-align:left;font-size:21px}
.dx-list li{display:flex;gap:12px;align-items:baseline}
.dx-list li::before{content:"✓";color:#111;background:#ffd24a;border-radius:50%;width:23px;height:23px;flex:none;display:inline-grid;place-items:center;font-size:13px;font-weight:800;transform:translateY(2px)}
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
const esc = (s) => String(s).replace(/[&<>]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;" }[c]));

// Wraps the dashboard in a stage that can zoom, and adds the overlay outside it.
async function install() {
  await page.evaluate((css) => {
    const st = document.createElement("style"); st.textContent = css; document.head.appendChild(st);
    const stage = document.createElement("div"); stage.id = "dx-stage";
    [...document.body.children].filter((e) => e.tagName !== "SCRIPT" && !["tooltip", "copilot", "tour-hole", "tour-pop"].includes(e.id)).forEach((e) => stage.appendChild(e));
    document.body.prepend(stage);
    document.querySelector("header.bar").style.position = "relative";
    document.body.insertAdjacentHTML("beforeend", `
      <div id="dx-cap"><div id="dx-steps"></div><div class="row"><span id="dx-chip"></span><span id="dx-say"></span></div><div id="dx-code"></div></div>
      <div id="dx-tag">MCP calls sent by the demo script as the alarm agent · results are real</div>
      <svg id="dx-arrows"></svg><div id="dx-ripple"></div>
      <svg id="dx-cursor" viewBox="0 0 24 24" style="transform:translate(1300px,700px)"><path d="M4 2l15 9-7 1.6L8.6 20z" fill="#fff" stroke="#111" stroke-width="1.4" stroke-linejoin="round"/></svg>
      <div id="dx-end" class="dx-card"></div>`);
    window.__zoom = { s: 1, tx: 0, ty: 0 };
  }, OVERLAY);
}
const STEPS = ["The plant", "Alarm", "AI investigates", "AI proposes", "Person approves", "Applied + audited", "Assistant"];
async function say(step, text) {
  await page.evaluate(async ([step, text, names]) => {
    const s = document.getElementById("dx-say");
    if (s.textContent) { s.classList.add("fade"); await new Promise((r) => setTimeout(r, 200)); }
    document.getElementById("dx-steps").innerHTML = names.map((n, i) => {
      const k = i + 1, cls = k < step ? "done" : k === step ? "now" : "";
      return (i ? `<span class="ln ${k <= step ? "done" : ""}"></span>` : "") + `<span class="st ${cls}"><i>${k < step ? "✓" : k}</i>${n}</span>`;
    }).join("");
    document.getElementById("dx-chip").textContent = step;
    s.textContent = text; s.classList.remove("fade");
    document.getElementById("dx-cap").classList.add("on");
  }, [step, text, STEPS]);
}
const clearCode = () => page.evaluate(() => (document.getElementById("dx-code").innerHTML = ""));
// Types one line into the caption like a terminal (fast: the point is that it happens, the video can be paused).
async function typeLine(html, ms = 650) {
  await page.evaluate(async ([html, ms]) => {
    const box = document.getElementById("dx-code");
    const line = document.createElement("div"); box.appendChild(line);
    const tmp = document.createElement("div"); tmp.innerHTML = html;
    const plain = tmp.textContent, steps = 18;
    for (let i = 1; i <= steps; i++) { line.textContent = plain.slice(0, Math.ceil((plain.length * i) / steps)); await new Promise((r) => setTimeout(r, ms / steps)); }
    line.innerHTML = html;
  }, [html, ms]);
}
const tag = (on, text) => page.evaluate(([on, text]) => { const t = document.getElementById("dx-tag"); if (text) t.textContent = text; t.classList.toggle("on", on); }, [on, text]);

// Zoom the stage so the element's centre lands in the middle of the area above the caption.
async function zoom(sel, s = 1.35) {
  await page.evaluate(([sel, s]) => {
    const z = window.__zoom, r = document.querySelector(sel).getBoundingClientRect();
    const ux = (r.left + r.width / 2 - z.tx) / z.s, uy = (r.top + r.height / 2 - z.ty) / z.s; // unzoomed centre
    const capTop = document.getElementById("dx-cap").getBoundingClientRect().top;
    let tx = innerWidth / 2 - ux * s, ty = capTop / 2 - uy * s;
    tx = Math.min(0, Math.max(innerWidth - innerWidth * s, tx)); // keep the page edges on screen
    ty = Math.min(0, ty);
    Object.assign(z, { s, tx, ty });
    document.getElementById("dx-stage").style.transform = `translate(${tx}px,${ty}px) scale(${s})`;
  }, [sel, s]);
  await wait(640);
}
async function unzoom() {
  await page.evaluate(() => { Object.assign(window.__zoom, { s: 1, tx: 0, ty: 0 }); document.getElementById("dx-stage").style.transform = ""; });
  await wait(620);
}

// A note with an arrow to the target, placed from the target's real box: the first side with room wins.
// Returns the geometry so the script can check it.
const checks = [];
async function point(target, text, small, prefer = ["right", "left", "below", "above"]) {
  const g = await page.evaluate(([target, text, small, prefer]) => {
    const pad = 6, gapPx = 46;
    let r;
    if (typeof target === "string") r = document.querySelector(target).getBoundingClientRect();
    else r = { left: target.x - 10, top: target.y - 10, width: 20, height: 20 };
    r = { left: r.left, top: r.top, width: r.width, height: r.height, right: r.left + r.width, bottom: r.top + r.height };
    const ring = document.createElement("div"); ring.className = "dx-ring dx-tmp";
    Object.assign(ring.style, { left: `${r.left - pad}px`, top: `${r.top - pad}px`, width: `${r.width + 2 * pad}px`, height: `${r.height + 2 * pad}px` });
    document.body.appendChild(ring);
    const note = document.createElement("div"); note.className = "dx-note dx-tmp";
    note.innerHTML = text + (small ? `<small>${small}</small>` : "");
    note.style.visibility = "hidden"; document.body.appendChild(note);
    const nw = note.offsetWidth, nh = note.offsetHeight;
    const capTop = document.getElementById("dx-cap").getBoundingClientRect().top;
    const box = { x0: 12, y0: 12, x1: innerWidth - 12, y1: capTop - 12 };
    const cx = r.left + r.width / 2, cy = r.top + r.height / 2;
    const clampX = (x) => Math.min(box.x1 - nw, Math.max(box.x0, x)), clampY = (y) => Math.min(box.y1 - nh, Math.max(box.y0, y));
    const cand = {
      right: { x: r.right + pad + gapPx, y: clampY(cy - nh / 2) },
      left: { x: r.left - pad - gapPx - nw, y: clampY(cy - nh / 2) },
      below: { x: clampX(cx - nw / 2), y: r.bottom + pad + gapPx },
      above: { x: clampX(cx - nw / 2), y: r.top - pad - gapPx - nh },
    };
    const fits = (p) => p.x >= box.x0 && p.x + nw <= box.x1 && p.y >= box.y0 && p.y + nh <= box.y1;
    let side = prefer.find((k) => fits(cand[k])) ?? prefer[0];
    const p = fits(cand[side]) ? cand[side] : { x: clampX(cand[side].x), y: clampY(cand[side].y) };
    Object.assign(note.style, { left: `${p.x}px`, top: `${p.y}px`, visibility: "visible" });
    // Arrow: from the middle of the note's facing edge to the middle of the ring's facing edge.
    let sx, sy, tx, ty;
    if (side === "right") { sx = p.x; sy = p.y + nh / 2; tx = r.right + pad + 3; ty = Math.min(r.bottom, Math.max(r.top, sy)); }
    if (side === "left") { sx = p.x + nw; sy = p.y + nh / 2; tx = r.left - pad - 3; ty = Math.min(r.bottom, Math.max(r.top, sy)); }
    if (side === "below") { sx = p.x + nw / 2; sy = p.y; ty = r.bottom + pad + 3; tx = Math.min(r.right, Math.max(r.left, sx)); }
    if (side === "above") { sx = p.x + nw / 2; sy = p.y + nh; ty = r.top - pad - 3; tx = Math.min(r.right, Math.max(r.left, sx)); }
    const horiz = side === "right" || side === "left";
    const mx = horiz ? (sx + tx) / 2 : sx + (tx - sx) * 0.15, my = horiz ? sy + (ty - sy) * 0.15 - 18 : (sy + ty) / 2;
    const id = "h" + Math.random().toString(36).slice(2);
    document.getElementById("dx-arrows").insertAdjacentHTML("beforeend", `<g class="dx-tmp"><defs><marker id="${id}" viewBox="0 0 10 10" refX="7" refY="5" markerWidth="5" markerHeight="5" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="#ffd24a"/></marker></defs>
      <path class="a" pathLength="1" d="M${sx},${sy} Q${mx},${my} ${tx},${ty}" fill="none" stroke="#ffd24a" stroke-width="3.5" stroke-linecap="round" marker-end="url(#${id})"/></g>`);
    return { target: r, note: { x: p.x, y: p.y, w: nw, h: nh }, tip: { x: tx, y: ty }, side, fitted: fits(cand[side]), capTop, vw: innerWidth };
  }, [target, text, small, prefer]);
  // Checks: the tip touches the ring, the note is on screen above the caption and does not cover the target.
  const t = g.target, n = g.note, near = 14;
  const tipOk = g.tip.x >= t.left - near && g.tip.x <= t.right + near && g.tip.y >= t.top - near && g.tip.y <= t.bottom + near;
  const onScreen = n.x >= 0 && n.y >= 0 && n.x + n.w <= g.vw && n.y + n.h <= g.capTop;
  const overlap = !(n.x + n.w < t.left || n.x > t.right || n.y + n.h < t.top || n.y > t.bottom);
  const targetVisible = t.top >= 0 && t.bottom <= g.capTop && t.left >= 0 && t.right <= g.vw;
  checks.push({ text, side: g.side, tipOk, onScreen, overlap, targetVisible });
  if (!tipOk || !onScreen || overlap || !targetVisible) throw new Error(`Bad note placement for "${text}": ${JSON.stringify({ side: g.side, tipOk, onScreen, overlap, targetVisible, t, n })}`);
}
const clearNotes = () => page.evaluate(() => document.querySelectorAll(".dx-tmp").forEach((e) => e.remove()));
const centerOf = async (sel) => { const b = await page.locator(sel).first().boundingBox(); return { x: b.x + b.width / 2, y: b.y + b.height / 2 }; };
async function cursorTo(p) {
  await page.evaluate(({ x, y }) => (document.getElementById("dx-cursor").style.transform = `translate(${x - 4}px,${y - 3}px)`), p);
  await wait(480);
}
async function click(sel) {
  const p = await centerOf(sel);
  await cursorTo(p);
  await page.evaluate(({ x, y }) => { const r = document.getElementById("dx-ripple"); r.style.left = `${x - 8}px`; r.style.top = `${y - 8}px`; r.classList.remove("go"); void r.offsetWidth; r.classList.add("go"); }, p);
  await page.mouse.click(p.x, p.y);
  await wait(120);
}
// The dashboard polls every 4 s; after an MCP write the script asks it to refresh now, as the next poll would.
const refresh = () => page.evaluate(async () => { await Promise.all([renderPending(), renderAudit(), renderLine()]); renderKpis(); });

// ---------- data from the running stack ----------
const clock = (await mcp("get_plant_clock", {})).body;
const weld = (await mcp("get_machine_status", { machine_code: "WELD-01" })).body.machines[0];
const now = clock.now, from = new Date(Date.parse(now) - 8 * 3600e3).toISOString().replace(".000Z", "Z");
const alarmsTxt = existsSync(".demo-alarms.txt") ? readFileSync(".demo-alarms.txt", "utf8") : "";
const lotLine = alarmsTxt.split("\n").find((l) => l.startsWith("[SpcOutOfControl]"));
if (!lotLine) throw new Error("Run `docker compose run --rm -T agent --detect-only > .demo-alarms.txt` first (real detector output).");
const lot = lotLine.match(/target (\S+)\)/)[1];
if (!weld.open_downtime || weld.open_downtime.reason_code) throw new Error("Expected the welder's open stop without a reason: start from a fresh stack.");
const spc = (await mcp("get_spc_chart", { from, to: now })).body;
const beyond = spc.violations.filter((v) => v.rule === "BEYOND_3_SIGMA");

// ---------- the story ----------
// The dashboard loads first (off camera), then the title card plays over it and the page is reloaded under the card,
// so the dashboard's own first-paint animations (KPIs counting, rings, Gantt sweep) are what the viewer sees next.
await page.goto(BASE + "/#line", { waitUntil: "networkidle" });
await page.waitForSelector("body[data-ready=true]");
await page.setContent(`<html><head><style>${OVERLAY} body{margin:0;background:#08090b}</style></head><body><div id="dx-title" class="dx-card"></div></body></html>`);
await cdp.send("Page.startScreencast", { format: "jpeg", quality: 92, everyNthFrame: 1 });
await wait(150);
await page.evaluate(([icon]) => {
  const c = document.getElementById("dx-title");
  const d = (s) => `style="transition-delay:${s}s"`;
  c.innerHTML = `<h1 class="in">MES-MCP</h1>
    <div class="lead in" ${d(0.15)}>An AI agent investigates a factory's MES.<br>It can only propose. A person approves.</div>
    <div class="dx-flow">
      <div class="b in" ${d(0.45)}><div class="i">${icon.machine}</div><div class="t">Shop floor</div><div class="s">3 machines over MQTT</div></div><div class="arr in" ${d(0.6)}>→</div>
      <div class="b in" ${d(0.75)}><div class="i">${icon.ai}</div><div class="t">AI agent</div><div class="s">reads through MCP</div></div><div class="arr in" ${d(0.9)}>→</div>
      <div class="b in" ${d(1.05)}><div class="i">${icon.person}</div><div class="t">Supervisor</div><div class="s">approves with a key</div></div><div class="arr in" ${d(1.2)}>→</div>
      <div class="b in" ${d(1.35)}><div class="i">${icon.mes}</div><div class="t">MES</div><div class="s">applies + audit log</div></div></div>
    <div class="stack in" ${d(1.6)}>C# · .NET 10 · MCP · PostgreSQL · MQTT · fictional plant</div>`;
  requestAnimationFrame(() => c.classList.add("on"));
}, [ICON]);
await wait(2800);
await page.evaluate(() => document.getElementById("dx-title").classList.remove("on"));
await wait(380);
await page.goto(BASE + "/?v=demo#line", { waitUntil: "domcontentloaded" }); // a new URL, so this is a real page load

await install();
await page.waitForSelector("body[data-ready=true]");

// 1. The plant
await say(1, "A fictional tube mill, live in the MES. Grey is normal, colour needs a person.");
await wait(1400);
await zoom(".station.action", 1.45);
await point(".station.action .alert", "Welder stopped. Nobody recorded why.", `stop #${weld.open_downtime.event_id} · ${weld.minutes_in_state} min`, ["right", "below"]);
await wait(1800);
await clearNotes();
await unzoom();

// 2. An alarm fires
await say(2, "Then the tube diameter starts to drift out of control.");
await click(".tabs [data-tab=quality]");
await page.evaluate(() => (document.getElementById("dx-cursor").style.transform = "translate(1300px,700px)"));
await wait(1100);
await zoom("#spc", 1.4);
const last = beyond.at(-1);
const pts = await page.$$eval("#spc circle.sp", (cs) => cs.filter((c) => c.getAttribute("r") === "5.5").map((c) => { const b = c.getBoundingClientRect(); return { x: b.left + b.width / 2, y: b.top + b.height / 2 }; }));
await point(pts.at(-1), `${beyond.length} points beyond the control limit`, `+${last.deviation_mm} mm at ${last.at.slice(11, 16)} UTC`, ["left", "below"]);
await typeLine(`<span class="k">alarm detector →</span> <span class="bad">${esc(lotLine.trim())}</span>`);
await wait(1600);
await clearNotes(); await clearCode();

// 3. The AI agent investigates over MCP
await tag(true);
await say(3, "An AI agent investigates through MCP, read-only.");
await typeLine(`<span class="k">get_spc_chart(8 h) →</span> in_control=${spc.in_control}, ${beyond.length} points beyond 3σ, ${spc.out_of_spec} out of spec`);
const trace = (await mcp("trace_material", { lot_code: lot })).body;
await page.locator("#trace-q").fill(lot);
await page.locator("#trace-form button").click();
await page.waitForSelector("#trace .node.focus");
await typeLine(`<span class="k">trace_material(${lot}) →</span> ${trace.good_qty.toLocaleString("en-US")} good tubes from ${trace.coils.length} steel coils`);
await zoom("#trace .flow3", 1.3);
await point("#trace .node.focus", "The lot made while it drifted", `${trace.good_qty.toLocaleString("en-US")} tubes`, ["below", "left"]);
await wait(1600);
await clearNotes(); await clearCode();
await unzoom();

// 4. It can only propose
await say(4, "It proposes a quality hold. Applying it is refused by the server.");
const reason = `Outer diameter beyond the upper control limit at ${beyond.map((v) => v.at.slice(11, 16)).join(" and ")} UTC (${beyond.map((v) => "+" + v.deviation_mm).join(" and ")} mm, spec ±${spc.usl_mm} mm). Inspect the lot before it ships.`;
const proposal = (await mcp("propose_lot_hold", { lot_code: lot, reason })).body;
const changeId = proposal.change_id;
await typeLine(`<span class="k">propose_lot_hold(${lot}) →</span> ${proposal.status} (nothing changed)`);
const blocked = await mcp("apply_change", { change_id: changeId });
await typeLine(`<span class="k">apply_change →</span> <span class="bad">${blocked.body.error_code}: not approved by a human yet</span>`);
await refresh();
await page.waitForSelector("#flag-approvals:not([hidden])");
await point(".kpi[data-key=pending]", "Waiting for a person", null, ["below", "left"]);
await wait(1700);
await clearNotes(); await clearCode(); await tag(false);

// 5. A person decides
await say(5, "A supervisor reads the evidence and approves, with a key the AI never has.");
await click(".tabs [data-tab=approvals]");
await page.evaluate(() => (document.getElementById("dx-cursor").style.transform = "translate(640px,560px)"));
await page.waitForSelector(`.change[data-id="${changeId}"]`);
await zoom("#approvals", 1.3);
await point(`.change[data-id="${changeId}"] .diff`, "What would change, and why", "proposed by the alarm agent", ["right", "below"]);
await wait(1300);
await clearNotes();
await click("#appr-name");
await page.locator("#appr-name").fill("");
await page.locator("#appr-name").pressSequentially("quality-lead", { delay: 28 });
await click("#appr-key");
await page.locator("#appr-key").pressSequentially(APPROVER_KEY, { delay: 14 });
await click(`.change[data-id="${changeId}"] .approve`);
await page.waitForSelector(`.change[data-id="${changeId}"]`, { state: "detached", timeout: 10000 });
const decided = await (await fetch(`${BASE}/api/changes/${changeId}`)).json();
await typeLine(`<span class="k">approve (approver key) →</span> <span class="ok">${decided.status} by ${decided.decided_by}</span>`);
await unzoom();
await clearCode();

// 6. Applied and audited
await tag(true);
await say(6, "Now the apply goes through, with an audit entry. The lot is on hold.");
const applied = (await mcp("apply_change", { change_id: changeId })).body;
await typeLine(`<span class="k">apply_change →</span> <span class="ok">applied=${applied.applied}, audit entry #${applied.audit_entry_id}</span>`);
await refresh();
await page.waitForSelector("#audit li.fresh");
await point("#audit li:first-child", "Who proposed, who approved, before → after", null, ["left", "below"]);
await wait(1700);
await clearNotes(); await tag(false);
await click(".tabs [data-tab=quality]");
await page.locator("#trace-q").fill("PO-0036");
await page.locator("#trace-form button").click();
await page.waitForSelector("#trace .node.held");
await wait(350);
await point("#trace .node.held", "On hold until inspected", null, ["below", "left"]);
await wait(1500);
await clearNotes(); await clearCode();

// 7. The operator assistant (no AI key in this recording: it answers by procedure search, and says so)
await say(7, "Operators get an assistant: answers from the plant procedures, with the source.");
await tag(true, "No AI key in this recording: the assistant answers by procedure search · results are real");
await page.evaluate(() => (document.getElementById("copilot").style.bottom = `${innerHeight - document.getElementById("dx-cap").getBoundingClientRect().top}px`));
await click("#copilot-open");
await page.waitForFunction(() => document.querySelector("#cp-mode").textContent.includes("no AI key"));
await wait(350);
await click("#cp-q");
await page.locator("#cp-q").pressSequentially("The impeder is overheating, what do I do?", { delay: 16 });
await click("#cp-form button");
await page.waitForSelector(".msg.assistant .cite");
await page.locator(".msg.assistant .cite").first().evaluate((d) => (d.open = true));
await wait(350);
await point(".msg.assistant .cite", "Cites the procedure it comes from", "SOP-02 · impeder failure at the welder", ["left"]);
await wait(2300);
await clearNotes();
await say(7, "And a guided tour shows a new operator around the screen, no AI needed.");
await click(".chip.tour");
await wait(1700);
await click("#tour-pop [data-a=next]");
await wait(1900);
await click("#tour-pop [data-a=end]");
await tag(false);
await wait(250);

// Takeaways
await page.evaluate(() => {
  const c = document.getElementById("dx-end");
  const d = (s) => `style="transition-delay:${s}s"`;
  c.innerHTML = `<div class="lead in">AI on the shop floor, with a person in charge</div>
    <ul class="dx-list">
      <li class="in" ${d(0.2)}>Reads the plant through 17 MCP tools, never the database</li>
      <li class="in" ${d(0.4)}>Can only propose: the server enforces human approval</li>
      <li class="in" ${d(0.6)}>Every change audited: who, when, before → after</li>
      <li class="in" ${d(0.8)}>An operator assistant with cited procedures and a guided tour</li></ul>
    <div class="stack in" ${d(1.0)}>github.com/Iv4nLanna/MES-MCP</div>
    <div class="fine in" ${d(1.1)}>Fictional data. MCP calls sent by the demo script with the alarm agent's client name; every result shown is real.</div>`;
  requestAnimationFrame(() => c.classList.add("on"));
});
await wait(3000);

await cdp.send("Page.stopScreencast");
await wait(150);
const list = frames.map((f, i) => ({ file: f.file, seconds: +(((frames[i + 1]?.ts ?? f.ts + 1.0) - f.ts)).toFixed(4) }));
writeFileSync(`${OUT}/frames.json`, JSON.stringify(list));
writeFileSync(`${OUT}/checks.json`, JSON.stringify(checks, null, 1));
await browser.close();
const total = list.reduce((a, f) => a + f.seconds, 0);
console.log(checks.map((c) => `note ok (${c.side}): ${c.text}`).join("\n"));
console.log(`Recorded ${frames.length} frames, ${total.toFixed(1)} s (avg ${(frames.length / total).toFixed(1)} fps). blocked=${blocked.body.error_code}, applied=${applied.applied}`);
