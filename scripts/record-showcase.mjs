// Records the showcase video (captions in Portuguese and English, for people outside the field): the living plant, the AI looking around,
// its proposal, a person's approval, the audit log, the assistant and the tour.
// The dashboard runs inside a stage page (an iframe with a camera, a cursor and a caption bar), so nothing covers it.
// Every number comes from the running stack. No model runs here: the MCP calls are sent by this script under the alarm
// agent's client name, and the assistant answers by procedure search. Both are said on screen.
//   node scripts/record-showcase.mjs            (fresh stack on BASE and MCP) → .showcase/frames.txt for ffmpeg
//   CUT=feed node scripts/record-showcase.mjs   the 40-second vertical cut for LinkedIn
import { mkdirSync, rmSync, writeFileSync } from "node:fs";
import { createRequire } from "node:module";
const { chromium } = createRequire(import.meta.url)("playwright");

const BASE = process.env.BASE ?? "http://localhost:8080", MCP = process.env.MCP ?? "http://localhost:5100/mcp";
const KEY = process.env.MES_APPROVER_KEY ?? "local-approver-key", OUT = process.env.OUT ?? ".showcase";
const LOT = "PO-0036-20260115-A", FEED = process.env.CUT === "feed";
// The page is laid out 1280 wide and drawn at 1920x1080, or at 1080x1350 for the short LinkedIn cut (CUT=feed).
const W = 1280, [H, BAR, K] = FEED ? [1600, 440, 0.84375] : [720, 88, 1.5];
rmSync(OUT, { recursive: true, force: true }); mkdirSync(OUT, { recursive: true });

let rpc = 0;
async function mcp(name, args = {}) {
  const res = await fetch(MCP, {
    method: "POST",
    headers: { "Content-Type": "application/json", Accept: "application/json, text/event-stream", "MCP-Protocol-Version": "2026-07-28", "Mcp-Method": "tools/call", "Mcp-Name": name },
    body: JSON.stringify({ jsonrpc: "2.0", id: ++rpc, method: "tools/call", params: { name, arguments: args, _meta: {
      "io.modelcontextprotocol/protocolVersion": "2026-07-28", "io.modelcontextprotocol/clientInfo": { name: "alarm-agent", version: "1.0.0" }, "io.modelcontextprotocol/clientCapabilities": {} } } }),
  });
  const text = await res.text(), r = JSON.parse(text.split("\n").find((l) => l.startsWith("data: "))?.slice(6) ?? text).result;
  return JSON.parse(r.content[0].text);
}

const STAGE = `<!doctype html><meta charset="utf-8"><style>
*{box-sizing:border-box}html{overflow:hidden}body{margin:0;position:fixed;inset:0;overflow:clip;background:#07090b;font-family:Inter,system-ui,sans-serif;color:#fff}
#view{position:absolute;inset:0 0 ${BAR * K}px;overflow:clip}#cam{width:${W}px;height:${H - BAR}px;transform-origin:0 0;transform:scale(${K});transition:transform 1s cubic-bezier(.45,.05,.2,1)}
iframe{border:0;width:100%;height:100%;display:block}
#bar,.card{zoom:${K}}#cur,#rip{pointer-events:none}#bar{position:absolute;left:0;right:0;bottom:0;height:${BAR}px;background:#07090b;border-top:1px solid #262c34;padding:0 32px;display:flex;align-items:center;justify-content:space-between;gap:28px}
#say{font-size:21px;font-weight:600;letter-spacing:-.005em;line-height:1.2;display:grid;gap:7px;transition:opacity .22s}#say.off{opacity:0}#say>div{display:flex;align-items:center;gap:12px}#say b{font-size:12px;font-weight:700;letter-spacing:.04em;width:30px;text-align:center;padding:3px 0;border-radius:4px;background:#2b323b;color:#fff}[lang=en]{color:#9cc0ff}#say [lang] b{background:#1d3563;color:#9cc0ff}
#fine{font-size:12px;line-height:1.5;color:#94a0ae;white-space:pre-line;text-align:right;flex:none;transition:opacity .3s}
#prog{position:absolute;left:0;top:-2px;height:3px;width:0;background:#5b8cff;transition:width .8s}
#cur{position:absolute;left:0;top:0;width:44px;height:44px;z-index:9;transition:transform .7s cubic-bezier(.45,.05,.2,1);filter:drop-shadow(0 3px 5px rgba(0,0,0,.6))}
#rip{position:absolute;width:18px;height:18px;border-radius:50%;border:3px solid #8fb2ff;opacity:0;z-index:8}#rip.go{animation:r .5s ease-out}@keyframes r{from{transform:scale(.4);opacity:1}to{transform:scale(3.4);opacity:0}}
.card{position:absolute;inset:0;z-index:20;background:#0a0d11;display:grid;grid-template-columns:1fr 1fr;align-content:center;padding:0 72px;opacity:0;pointer-events:none;transition:opacity .6s}.card.on{opacity:1}
.card section{padding:4px 48px 4px 0}.card section+section{padding:4px 0 4px 48px;border-left:2px solid #262c34}.card b{font-size:15px;letter-spacing:.06em;opacity:.75}
.card h1{font-size:58px;line-height:1.04;letter-spacing:-.03em;margin:14px 0 22px;font-weight:800}.card p{font-size:25px;line-height:1.38;margin:0}
#t1 h1{font-size:40px}.card ul{list-style:none;margin:0;padding:0;display:grid;gap:18px;font-size:23px;font-weight:550;line-height:1.3}.card li{min-height:60px}.card small{grid-column:1/3;margin-top:36px;font-size:17px;color:#94a0ae}
${FEED ? `#bar{flex-direction:column;align-items:flex-start;justify-content:center;gap:22px;padding:0 44px}#say{font-size:52px;line-height:1.16;gap:20px}#say span,.card h1{text-wrap:balance}#say>div{align-items:flex-start;gap:22px}#say b{font-size:25px;width:58px;padding:7px 0;margin-top:9px;flex:none;border-radius:8px}#fine{font-size:25px;text-align:left}#fine:empty{display:none}#prog{height:6px;top:-4px}.card{grid-template-columns:1fr;padding:0 84px}.card section{padding:0 0 64px}.card section+section{border-left:0;border-top:3px solid #262c34;padding:64px 0 0}.card b{font-size:30px}.card h1,#t1 h1{font-size:100px;margin:22px 0 0}.card small{grid-column:1;margin-top:90px;font-size:32px;line-height:1.6}` : ""}
</style><div id="view"><div id="cam"><iframe id="app"></iframe></div></div>
<svg id="cur" viewBox="0 0 24 24" style="transform:translate(1300px,900px)"><path d="M4 2l15 9-7 1.6L8.6 20z" fill="#fff" stroke="#111" stroke-width="1.4" stroke-linejoin="round"/></svg><div id="rip"></div>
<div id="bar"><div id="prog"></div><div id="say"><div><b>PT</b><span></span></div><div lang="en"><b>EN</b><span></span></div></div><div id="fine"></div></div>
${FEED ? `<div id="t0" class="card on"><section><b>PT</b><h1>Você deixaria uma IA mexer na sua fábrica?</h1></section><section lang="en"><b>EN</b><h1>Would you let an AI touch your factory?</h1></section></div>
<div id="t1" class="card"><section><b>PT</b><h1>A IA investiga.<br>A pessoa decide.</h1></section><section lang="en"><b>EN</b><h1>The AI investigates.<br>A person decides.</h1></section><small>Estudo de caso com dados simulados · Case study, simulated data<br>github.com/Iv4nLanna/MES-MCP</small></div>` : `<div id="t0" class="card on"><section><b>PT</b><h1>IA no chão<br>de fábrica</h1><p>Estudo de caso: a IA investiga e propõe. Uma pessoa decide.</p></section><section lang="en"><b>EN</b><h1>AI on the<br>factory floor</h1><p>Case study: the AI investigates and proposes. A person decides.</p></section></div>
<div id="t1" class="card"><section><b>PT</b><h1>O que este caso mostra</h1><ul><li>IA conectada a um sistema industrial por MCP, com 17 ferramentas</li><li>Ela propõe, uma pessoa aprova, e o servidor garante a regra</li><li>Tudo fica registrado: quem pediu e quem aprovou</li></ul></section><section lang="en"><b>EN</b><h1>What this case shows</h1><ul><li>AI connected to an industrial system over MCP, with 17 tools</li><li>It proposes, a person approves, and the server enforces the rule</li><li>Everything is recorded: who asked and who approved</li></ul></section><small>C#, .NET 10, PostgreSQL, MQTT, MCP · github.com/Iv4nLanna/MES-MCP</small></div>`}`;

const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: W * K, height: H * K }, deviceScaleFactor: 1, colorScheme: "dark" });
const errors = []; page.on("pageerror", (e) => errors.push(e.message));
await page.route("**/__stage", (r) => r.fulfill({ contentType: "text/html", body: STAGE }));
const cdp = await page.context().newCDPSession(page), frames = [];
cdp.on("Page.screencastFrame", (f) => {
  cdp.send("Page.screencastFrameAck", { sessionId: f.sessionId }).catch(() => {});
  const file = `${String(frames.length).padStart(5, "0")}.jpg`;
  frames.push({ file, ts: f.metadata.timestamp }); writeFileSync(`${OUT}/${file}`, Buffer.from(f.data, "base64"));
});
const wait = (ms) => page.waitForTimeout(ms), app = page.frameLocator("#app");
let chapter = 0; const CHAPTERS = FEED ? 7 : 24, t0 = Date.now(), log = [];
async function say(text, en, fine) {
  log.push(`${((Date.now() - t0) / 1000).toFixed(1)}s ${text}`);
  await page.evaluate(async ([text, en, fine, w]) => {
    const s = document.getElementById("say"), f = document.getElementById("fine");
    s.classList.add("off"); await new Promise((r) => setTimeout(r, 200)); s.firstChild.lastChild.textContent = text; s.lastChild.lastChild.textContent = en; s.classList.remove("off");
    if (fine !== undefined) f.textContent = fine; document.getElementById("prog").style.width = w + "%";
  }, [text, en, fine, (++chapter / CHAPTERS) * 100]);
}
// Camera: centre an element of the dashboard at a zoom, never showing outside the page.
async function cam(sel, z = 1.5, bottom = false) {
  await page.evaluate(([sel, z, vw, vh, k, bottom, feed]) => {
    const c = document.getElementById("cam"); let x = 0, y = 0;
    if (sel) { const b = document.getElementById("app").contentDocument.querySelector(sel).getBoundingClientRect();
      const v = feed && sel.startsWith("#p-") ? document.getElementById("app").contentDocument.getElementById("plant").getBoundingClientRect() : b; // the tall cut keeps the whole drawing in height
      x = Math.min(0, Math.max(vw - vw * z, vw / 2 - (b.left + b.width / 2) * z)); y = Math.min(0, Math.max(vh - vh * z, vh / 2 - (v.top + v.height / 2) * z)); if (bottom) y = vh - vh * z; } else z = 1;
    c.style.transform = `translate(${x * k}px,${y * k}px) scale(${z * k})`;
  }, [sel, z, W, H - BAR, K, bottom, FEED]);
  if (!sel) await wait(1050);
}
const move = async (x, y) => { await page.evaluate(([x, y]) => (document.getElementById("cur").style.transform = `translate(${x - 8}px,${y - 4}px)`), [x, y]); await page.mouse.move(x, y); await wait(720); };
// The iframe is scaled by the camera, so a point is worked out here: position in the page x camera.
const where = (sel) => page.evaluate((sel) => {
  const f = document.getElementById("app"), o = f.getBoundingClientRect(), b = [...f.contentDocument.querySelectorAll(sel)].find((e) => e.getClientRects().length).getBoundingClientRect(), z = o.width / f.offsetWidth;
  return { x: o.left + (b.left + b.width / 2) * z, y: o.top + (b.top + b.height / 2) * z };
}, sel);
async function settled(sel) { for (let a = await where(sel); ; ) { await wait(120); const b = await where(sel); if (Math.hypot(a.x - b.x, a.y - b.y) < 1) return b; a = b; } }
async function click(sel) {
  const { x, y } = await settled(sel);
  if (y > (H - BAR) * K || y < 0) throw new Error(`${sel} is off camera (y=${y})`);
  await move(x, y);
  const now = await where(sel); if (Math.hypot(now.x - x, now.y - y) > 3) return click(sel); // it moved meanwhile
  await page.evaluate(([x, y]) => { const r = document.getElementById("rip"); r.style.left = x - 9 + "px"; r.style.top = y - 9 + "px"; r.classList.remove("go"); void r.offsetWidth; r.classList.add("go"); }, [x, y]);
  await page.mouse.click(x, y); await wait(180);
}
const type = async (sel, text, delay = 45) => { await click(sel); await app.locator(sel).pressSequentially(text, { delay }); };
const scrollTo = (sel, top) => page.evaluate(([sel, top]) => { const w = document.getElementById("app").contentWindow; w.scrollTo({ top: w.scrollY + w.document.querySelector(sel).getBoundingClientRect().top - top, behavior: "smooth" }); }, [sel, top]);
const shiftClock = () => app.locator("#plant-clock").textContent();
const until = async (hhmm) => { for (;;) { const c = await shiftClock(); if (c.includes("live") || c >= hhmm) return; await wait(60); } };

await page.goto(BASE + "/__stage");
await page.evaluate(() => (document.getElementById("app").src = "/#line"));
await app.locator("body[data-ready=true]").waitFor(); await wait(1200);
await cdp.send("Page.startScreencast", { format: "jpeg", quality: 93, maxWidth: W * K, maxHeight: H * K, everyNthFrame: 1 });

if (FEED) {
  const doc = (f, ...a) => page.evaluate(f, a), fine = "Chamadas MCP reais, enviadas por roteiro, sem modelo de IA\nReal MCP calls, sent by a script, no AI model";
  await scrollTo("section.hero", 300); await wait(700); await cam("#p-coil", 1.9); await wait(2600);
  await doc(() => { const w = document.getElementById("app").contentWindow, r = w.document.getElementById("plant-time"); r.value = 105; r.dispatchEvent(new w.Event("input")); w.document.getElementById("plant-play").click(); document.getElementById("t0").classList.remove("on"); });
  await say("Esta fábrica simulada transforma aço em tubo.", "This simulated factory turns steel into tube.", ""); await wait(1500); await cam("#p-manual", 1.9); await wait(1900);
  await cam("#p-gauge", 2.2); await say("Os tubos começam a sair do padrão, e o alarme dispara.", "The tubes drift off target, and the alarm goes off."); await until("live"); await wait(500);
  const seen = (t) => app.locator("#plant-note", { hasText: t }).waitFor({ timeout: 6000 }), from = "2026-01-14T10:00:00Z", to = "2026-01-15T10:00:00Z";
  const say2 = say("A IA investiga: lê as medidas, rastreia o aço e consulta o procedimento.", "The AI investigates: it reads the data, traces the steel, checks the procedure.", fine);
  const spc = await mcp("get_spc_chart", { from, to }); await seen("diameter"); await say2; await wait(1300);
  await mcp("trace_material", { lot_code: LOT }); await seen("coils"); await cam("#p-coil", 1.9); await wait(1600);
  await mcp("search_procedures", { query: "When do I hold a lot?" }); await seen("procedures"); await cam("#p-manual", 2.1); await wait(2000);
  const beyond = spc.violations.filter((v) => v.rule === "BEYOND_3_SIGMA");
  const reason = `Outer diameter beyond the upper control limit at ${beyond.map((v) => v.at.slice(11, 16)).join(" and ")} UTC (${beyond.map((v) => "+" + v.deviation_mm).join(" and ")} mm, spec ±${spc.usl_mm} mm). Inspect the lot before it ships.`;
  const { change_id: id } = await mcp("propose_lot_hold", { lot_code: LOT, reason }); await seen("proposes"); await cam("#p-lot", 2.2); await doc(() => document.getElementById("app").contentWindow.refreshPlant());
  await say("Ela propõe segurar o lote.", "It proposes holding the lot."); await wait(2600);
  const no = await mcp("apply_change", { change_id: id }); if (no.error_code !== "APPROVAL_REQUIRED") throw new Error("apply was not refused"); await seen("Refused");
  await say("Mas não pode agir sozinha: o sistema recusa.", "But it can't act alone: the system refuses."); await wait(3000);
  await doc(() => document.getElementById("app").contentWindow.showTab("approvals")); await app.locator(`.change[data-id="${id}"]`).waitFor(); await scrollTo("#approvals", 200); await wait(500); await cam("#approvals", 1.95);
  await say("Uma pessoa lê o motivo e aprova.", "A person reads the reason and approves.", ""); await wait(2200);
  await type("#appr-key", KEY, 30); await wait(300); await click(`.change[data-id="${id}"] .approve`); await app.locator(`.change[data-id="${id}"]`).waitFor({ state: "detached" }); await wait(500);
  if (!(await mcp("apply_change", { change_id: id })).applied) throw new Error("apply failed after approval");
  await doc(() => { const w = document.getElementById("app").contentWindow; w.showTab("line"); w.refreshPlant(); }); await scrollTo("section.hero", 300); await wait(500); await cam("#p-lot", 2.2);
  await say("Só então o lote é separado.", "Only then is the lot set aside."); await wait(3000);
} else {
// 1. The plant, moving with the shift's data
await wait(3600);
await say("Esta é a fábrica. A bobina de aço vira tubo.", "This is the factory. A steel coil becomes tube.", "Fábrica fictícia, dados simulados\nFictional plant, simulated data");
await scrollTo("section.hero", 66); await wait(300);
await page.evaluate(() => document.getElementById("t0").classList.remove("on")); await wait(1900);
await click("#plant-play"); await app.locator("#plant-play", { hasText: "Pause" }).waitFor({ timeout: 2000 }); await move(1700, 900);
await say("O desenho repete a manhã inteira, com os dados do sistema.", "The drawing replays the whole morning, from the system's data.");
await until("07:15"); await say("Forma, solda, corta, mede. O lote vai enchendo.", "Form, weld, cut, measure. The lot fills up.");
await until("07:52"); await say("Quando uma máquina para, a luz avisa e o motivo aparece.", "When a machine stops, its light warns and the reason shows up.");
await until("08:36"); await cam("#p-gauge", 1.75); await say("Agora repare no medidor: os tubos estão ficando mais largos.", "Now watch the gauge: the tubes are getting wider.");
await until("09:06"); await say("Ainda dentro do limite, mas o alarme dispara.", "Still within tolerance, but the alarm goes off.");
await until("live"); await wait(500);
await cam(null); await click(".tabs [data-tab=quality]"); await wait(300); await cam("#spc", 1.7); await say("No gráfico de qualidade, a subida fica clara.", "The quality chart makes the climb clear."); await wait(2900);
await cam(null); await click(".tabs [data-tab=line]"); await scrollTo("section.hero", 66); await wait(600);

// 2. The AI looks around: real MCP calls, shown live by the dashboard
const fineAi = "Chamadas MCP reais, enviadas pelo roteiro, sem modelo de IA\nReal MCP calls, sent by the script, no AI model";
const seen = async (t) => { await app.locator("#plant-note", { hasText: t }).waitFor({ timeout: 6000 }); };
const from = "2026-01-14T10:00:00Z", to = "2026-01-15T10:00:00Z";
await cam(null); await say("É aqui que a IA entra. O olho mostra o que ela está consultando.", "This is where the AI comes in. The eye shows what it is reading.", fineAi); await wait(1500);
const spc = await mcp("get_spc_chart", { from, to }); await seen("diameter"); await cam("#p-gauge", 1.5);
const beyond = spc.violations.filter((v) => v.rule === "BEYOND_3_SIGMA");
await say(`Ela lê as medidas: ${beyond.length === 2 ? "duas" : beyond.length} passaram do sinal de alerta.`, `It reads the measurements: ${beyond.length === 2 ? "two" : beyond.length} are past the warning limit.`); await wait(2300);
const tr = await mcp("trace_material", { lot_code: LOT }); await seen("coils"); await cam("#p-coil", 1.5);
await say(`Rastreia o aço: ${tr.coils.length} bobinas, ${tr.good_qty.toLocaleString("pt-BR")} tubos feitos.`, `It traces the steel: ${tr.coils.length} coils, ${tr.good_qty.toLocaleString("en-US")} tubes made.`); await wait(2300);
const sop = await mcp("search_procedures", { query: "When do I hold a lot?" }); await seen("procedures"); await cam("#p-manual", 1.6);
if (!JSON.stringify(sop).includes("SOP-05")) throw new Error("procedure search changed");
await say("E consulta o manual: lote com alarme deve ser segurado.", "And it checks the procedure: a lot with an alarm must be held."); await wait(2500);

// 3. It can only propose
const reason = `Outer diameter beyond the upper control limit at ${beyond.map((v) => v.at.slice(11, 16)).join(" and ")} UTC (${beyond.map((v) => "+" + v.deviation_mm).join(" and ")} mm, spec ±${spc.usl_mm} mm). Inspect the lot before it ships.`;
const { change_id: id } = await mcp("propose_lot_hold", { lot_code: LOT, reason }); await seen("proposes"); await cam("#p-lot", 1.6);
await page.evaluate(() => document.getElementById("app").contentWindow.refreshPlant());
await say("Então propõe: segurar este lote até a inspeção.", "So it proposes: hold this lot until it is inspected."); await wait(2600);
const no = await mcp("apply_change", { change_id: id }); await seen("Refused"); if (no.error_code !== "APPROVAL_REQUIRED") throw new Error("apply was not refused");
await say("Se tentar aplicar sozinha, o sistema recusa.", "If it tries to apply it alone, the system refuses."); await wait(2600);

// 4. A person decides
await cam(null); await say("A decisão é de uma pessoa.", "The decision belongs to a person.", ""); await page.evaluate(() => document.getElementById("app").contentWindow.scrollTo({ top: 0, behavior: "smooth" })); await wait(700);
await click(".kpi[data-key=pending]"); await wait(500); await scrollTo("#approvals", 74); await wait(800);
await app.locator(`.change[data-id="${id}"]`).waitFor(); await cam("#approvals", 1.45); await wait(900);
await say("O supervisor lê o que muda e o motivo, com as evidências.", "The supervisor reads what changes and why, with the evidence."); await wait(3000);
await say("E aprova com uma chave que a IA nunca recebe.", "And approves with a key the AI never gets.");
await type("#appr-key", KEY, 40); await wait(500); await click(`.change[data-id="${id}"] .approve`); await app.locator(`.change[data-id="${id}"]`).waitFor({ state: "detached" });
const done = await mcp("apply_change", { change_id: id }); if (!done.applied) throw new Error("apply failed after approval");
await app.locator("#audit li.fresh").first().waitFor({ timeout: 8000 }); await cam("#audit", 1.4);
await say("Tudo fica registrado: quem pediu, quem aprovou, o que mudou.", "Everything is recorded: who asked, who approved, what changed."); await wait(3000);
await cam(null); await click(".tabs [data-tab=line]"); await page.evaluate(() => document.getElementById("app").contentWindow.refreshPlant());
await scrollTo("section.hero", 66); await wait(700); await cam("#p-lot", 1.6); await say("Na fábrica, o lote fica separado.", "On the floor, the lot is set aside."); await wait(2600);

// 5. The assistant
await cam(null); await say("O operador também tem um assistente dentro da tela.", "The operator also has an assistant on the screen.", "Sem chave de IA: ele busca nos procedimentos\nNo AI key: it searches the procedures");
await click("#copilot-open"); await wait(1100); await wait(700); await cam("#copilot", 1.3, true); await wait(1050);
await say("Ele pergunta com as próprias palavras.", "They ask in their own words."); await type("#cp-q", "The impeder is overheating, what do I do?", 42); await click("#cp-form button");
await app.locator(".msg.assistant .cite").first().waitFor(); await wait(900);
await say("A resposta vem do procedimento da fábrica, com a fonte.", "The answer comes from the plant procedure, with its source."); await click(".msg.assistant .cite summary"); await wait(3000);
await type("#cp-q", "How do I read the SPC chart?", 38); await click("#cp-form button"); await app.locator(".msg.assistant").nth(2).waitFor(); await wait(700);
await say("Serve para resolver um problema ou para aprender o processo.", "Useful to solve a problem or to learn the process."); await click(".msg.assistant:last-child .cite summary"); await wait(2500);
await cam(null); await say("E para quem nunca viu o sistema, um tour guiado.", "And for anyone new to the system, a guided tour.", ""); await click(".chip.tour"); await wait(2000);
for (let i = 0; i < 4; i++) { await click("#tour-pop [data-a=next]"); await wait(i === 0 ? 1200 : 1350); if (i === 1) await say("Ele explica cada parte: produção, paradas, perdas.", "It explains each part: production, stops, losses."); }
await wait(900); await click("#tour-pop [data-a=end]"); await wait(400);

}

// 6. Close
await page.evaluate(() => { document.getElementById("t1").classList.add("on"); document.getElementById("cur").style.opacity = 0; }); await wait(FEED ? 4800 : 6500);
await cdp.send("Page.stopScreencast"); await browser.close();
const lines = frames.map((f, i) => `file '${f.file}'\nduration ${Math.max(0.001, (frames[i + 1]?.ts ?? f.ts + 0.05) - f.ts).toFixed(4)}`);
writeFileSync(`${OUT}/frames.txt`, lines.join("\n") + `\nfile '${frames.at(-1).file}'\n`);
console.log(log.join("\n")); console.log(`captions ${chapter}, frames ${frames.length}, ${(frames.at(-1).ts - frames[0].ts).toFixed(1)}s, page errors: ${errors.length ? errors.join("; ") : "none"}`);
