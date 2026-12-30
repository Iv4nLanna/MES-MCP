// Builds the online demo: the real dashboard as a static site, answering from responses recorded on a running stack.
// Nothing is typed in by hand: every GET is recorded at each stage of one real story (proposed, rejected, approved, applied),
// and demo/demo.js plays them back in the browser. No server, no database and no AI model behind the page.
//   docker compose up -d --build   (a fresh stack with its history loaded; smoke-test.sh leaves a proposal waiting)
//   node scripts/build-demo.mjs   → _site/ (serve it with any static server)
import { cpSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from "node:fs";
import "../demo/canon.js"; // defines canon()

const API = process.env.BASE ?? "http://localhost:8080", MCP = process.env.MCP ?? "http://localhost:5100/mcp";
const KEY = process.env.MES_APPROVER_KEY ?? "local-approver-key", OUT = process.env.OUT ?? "_site";
const SITE = (process.env.SITE ?? "https://iv4nlanna.github.io/MES-MCP").replace(/\/$/, "");
const WEB = "src/TubeMes.Api/wwwroot", SOPS = "src/TubeMes.Api/Procedures";

const enc = encodeURIComponent, isoZ = (ms) => new Date(ms).toISOString().replace(".000Z", "Z");
const read = async (url) => { const r = await fetch(API + url, { headers: { "X-Dashboard": "1" } }); if (!r.ok) throw new Error(`${url}: ${r.status}`); return r.json(); };
const post = async (url, body, key) => { const r = await fetch(API + url, { method: "POST", headers: { "Content-Type": "application/json", ...(key ? { "X-Api-Key": key, "X-Actor": "supervisor" } : {}) }, body: JSON.stringify(body) }); return { status: r.status, body: await r.json() }; };
let rpc = 0;
async function mcp(name, args) {
  const r = await fetch(MCP, {
    method: "POST",
    headers: { "Content-Type": "application/json", Accept: "application/json, text/event-stream", "MCP-Protocol-Version": "2026-07-28", "Mcp-Method": "tools/call", "Mcp-Name": name },
    body: JSON.stringify({ jsonrpc: "2.0", id: ++rpc, method: "tools/call", params: { name, arguments: args, _meta: { "io.modelcontextprotocol/protocolVersion": "2026-07-28", "io.modelcontextprotocol/clientInfo": { name: "alarm-agent", version: "1.0.0" }, "io.modelcontextprotocol/clientCapabilities": {} } } }),
  });
  const text = await r.text();
  return JSON.parse(JSON.parse(text.split("\n").find((l) => l.startsWith("data: "))?.slice(6) ?? text).result.content[0].text);
}

// ---------- every GET the dashboard makes (app.js and plant.js) ----------
const clock = await read("/api/clock"), now = Date.parse(clock.now), day = 864e5;
if ((await read("/api/changes?status=pending")).changes.length) throw new Error("A change is already waiting for approval: start from a fresh stack.");
const period = (from, to) => `from=${enc(isoZ(from))}&to=${enc(isoZ(to))}`;
const today = Date.parse(clock.today.from), y = [today - day, today];
const h = +clock.shifts.find((s) => s.startsWith(clock.current_shift + " ")).slice(2, 4);
let shiftFrom = Date.parse(isoZ(now).slice(0, 11) + String(h).padStart(2, "0") + ":00:00Z"); if (shiftFrom >= now) shiftFrom -= day;
const urls = new Set(["/api/clock", "/api/machines", "/api/orders?status=in_progress&limit=1", "/api/orders?status=queue&limit=6", "/api/changes?status=pending", "/api/changes?status=pending&limit=20", "/api/audit?limit=6", "/api/copilot/status",
  `/api/oee?${period(today, now)}`, `/api/oee?${period(...y)}`, `/api/oee?${period(y[0] - day, y[0])}`, `/api/oee?${period(...y)}&granularity=hour`,
  `/api/oee?${period(today - 14 * day, today)}&granularity=day`,
  ...["", "FORM-01", "WELD-01", "CUT-01"].map((m) => `/api/downtime/top-causes?${period(...y)}&top=6${m && `&machine_code=${m}`}`),
  `/api/timeline?${period(now - day, now)}`, `/api/timeline?${period(shiftFrom, now)}`, `/api/spc?${period(now - day, now)}`, `/api/oee?machine_code=CUT-01&${period(shiftFrom, now)}&granularity=hour`]);
for (let i = 0; i < 4; i++) { const s = new Date(shiftFrom - i * 8 * 36e5); urls.add(`/api/shift-report?date=${isoZ(s).slice(0, 10)}&shift=${{ 6: "A", 14: "B", 22: "C" }[s.getUTCHours()]}`); }
for (const o of (await read("/api/orders?status=all&limit=100")).orders) {
  const u = `/api/trace?order_code=${o.order_code}`, r = await read(u).catch(() => null); if (!r) continue;
  urls.add(u); r.lots.forEach((l) => urls.add(`/api/trace?lot_code=${l.lot_code}`)); r.coils.forEach((c) => urls.add(`/api/trace?coil_id=${c.coil.coil_id}`));
}
const list = [...urls];
async function snapshot() {
  const out = {};
  for (let i = 0; i < list.length; i += 12) await Promise.all(list.slice(i, i + 12).map(async (u) => (out[canon(u)] = await read(u))));
  return out;
}

// ---------- one real story, recorded stage by stage ----------
const base = await snapshot(), auditUrl = canon("/api/audit?limit=6");
let skip = null; // the rejected proposal must not show up in the approved story
const changed = async () => {
  const s = await snapshot();
  if (skip) s[auditUrl].entries = s[auditUrl].entries.filter((e) => e.entity_id !== skip);
  return Object.fromEntries(Object.entries(s).filter(([k, v]) => JSON.stringify(v) !== JSON.stringify(base[k])));
};
let seq = (await read("/api/activity")).seq;
const seen = async () => { const r = await read(`/api/activity?after=${seq}`); seq = r.seq; return r.items.map(({ method, path, machine_code, status }) => ({ method, path, machine_code, status })); };

const order = base[canon("/api/orders?status=in_progress&limit=1")].orders[0].order_code;
const lot = `${order}-${isoZ(shiftFrom).slice(0, 10).replaceAll("-", "")}-${clock.current_shift}`;
const spc = await mcp("get_spc_chart", { from: isoZ(now - day), to: isoZ(now) });
await mcp("trace_material", { lot_code: lot }); await mcp("search_procedures", { query: "When do I hold a lot?" });
const feed = { look: await seen() };
const beyond = spc.violations.filter((v) => v.rule === "BEYOND_3_SIGMA");
const reason = `Outer diameter beyond the upper control limit at ${beyond.map((v) => v.at.slice(11, 16)).join(" and ")} UTC (${beyond.map((v) => "+" + v.deviation_mm).join(" and ")} mm, spec ±${spc.usl_mm} mm). Inspect the lot before it ships.`;
const must = (ok, what) => { if (!ok) throw new Error(what); };
const propose = async () => { const r = await mcp("propose_lot_hold", { lot_code: lot, reason }); must(r.change_id, `the hold was not accepted (${r.error_code}): start from a fresh stack`); return r.change_id; };

const stages = {};
skip = await propose();
const wrongKey = await post(`/api/changes/${skip}/approve`, { comment: "x" }, "wrong-key"); must(wrongKey.status >= 400, "a wrong key was accepted");
must((await post(`/api/changes/${skip}/reject`, { comment: "rejected in dashboard" }, KEY)).status < 300, "reject failed");
const rejectedId = skip; skip = null; stages.rejected = await changed(); skip = rejectedId;
await seen();
const id = await propose(); feed.propose = await seen(); stages.proposed = await changed();
must((await mcp("apply_change", { change_id: id })).error_code === "APPROVAL_REQUIRED", "apply was not refused"); feed.refused = await seen();
must((await post(`/api/changes/${id}/approve`, { comment: "approved in dashboard" }, KEY)).status < 300, "approve failed"); stages.approved = await changed();
must((await mcp("apply_change", { change_id: id })).applied, "apply failed after approval"); feed.applied = await seen(); stages.applied = await changed();
// The visitor decides on proposal `id`, so the recorded rejection is shown under that id.
stages.rejected = JSON.parse(JSON.stringify(stages.rejected).replaceAll(rejectedId, id));

const chat = {};
for (const q of ["Why is the welder stopped?", "How do I read the SPC chart?", "The impeder is overheating, what do I do?"]) chat[q] = (await post("/api/copilot/chat", { messages: [{ role: "user", text: q }] })).body;
const sections = readdirSync(SOPS).filter((f) => f.endsWith(".md")).sort().flatMap((f) => {
  const md = readFileSync(`${SOPS}/${f}`, "utf8").replaceAll("\r", ""), [, sop_id, sop_title] = md.match(/^#\s+(SOP-\d+)\s*·\s*(.+)$/m);
  return md.split(/^##\s+/m).slice(1).map((b) => { const [, n, heading] = b.match(/^(\d+)\.\s+(.+)/); return { ref: `${sop_id} §${n}`, sop_id, sop_title, section: +n, heading, text: b.split("\n").slice(1).map((l) => l.trim()).filter(Boolean).join(" ") }; });
});

// ---------- the site ----------
rmSync(OUT, { recursive: true, force: true }); mkdirSync(OUT, { recursive: true });
cpSync(WEB, OUT, { recursive: true }); for (const f of ["demo.js", "demo.css", "canon.js", "og.jpg"]) cpSync(`demo/${f}`, `${OUT}/${f}`);
const json = JSON.stringify({ base, stages, feed, chat, sections, change: id, wrongKey }).replaceAll("<", "\\u003c");
must(!json.includes(KEY), "the approver key leaked into the demo data");
writeFileSync(`${OUT}/demo-data.js`, `window.DEMO=${json};\n`);
let html = readFileSync(`${OUT}/index.html`, "utf8");
const swap = (a, b) => { must(html.includes(a), `index.html changed: ${a}`); html = html.replace(a, b); };
const title = "AI on the factory floor · live demo", text = "A simulated tube mill. The AI investigates and proposes, you decide.";
swap("<title>Tube Mill · MES</title>", `<title>${title}</title>
  <meta name="description" content="${text}">
  <meta property="og:type" content="website"><meta property="og:url" content="${SITE}/">
  <meta property="og:title" content="${title}"><meta property="og:description" content="${text}">
  <meta property="og:image" content="${SITE}/og.jpg"><meta name="twitter:card" content="summary_large_image">`);
swap('<link rel="stylesheet" href="app.css">', '<link rel="stylesheet" href="app.css">\n  <link rel="stylesheet" href="demo.css">');
swap('<a href="/api/clock">REST API</a> · MCP at <code>:5100/mcp</code>', '<a href="https://github.com/Iv4nLanna/MES-MCP">code on GitHub</a>');
swap('  <script src="app.js"></script>', '  <script src="demo-data.js"></script>\n  <script src="canon.js"></script>\n  <script src="demo.js"></script>\n  <script src="app.js"></script>');
writeFileSync(`${OUT}/index.html`, html);
writeFileSync(`${OUT}/.nojekyll`, "");
console.log(`${list.length} answers recorded; changed per stage: ${Object.entries(stages).map(([k, v]) => `${k} ${Object.keys(v).length}`).join(", ")}; data ${(statSync(`${OUT}/demo-data.js`).size / 1e6).toFixed(1)} MB → ${OUT}/`);
