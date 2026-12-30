// The living plant: an animated drawing of the line, driven only by MES data.
// Live: machine states, the last diameter sample, the lot and its hold. Replay: the same drawing fed with this shift's
// timeline and SPC samples. The eye is the AI: it shows up where the calls from the MCP server are looking (/api/activity).
"use strict";
{
const NS = { "FORM-01": "form", "WELD-01": "weld", "CUT-01": "cut" };
const REPLAY_MS = 20000;
let shift, timeline, samples, hourly, lot, held = false, pending = null, at = Infinity, raf = 0, alarmMm = 0.09, specMm = 0.15;

// ---------- drawing ----------
const roller = (x, y) => `<g class="spin fast"><circle cx="${x}" cy="${y}" r="21" class="pl" stroke="var(--p-ink)" stroke-width="4"/><path d="M${x - 13} ${y}h26" class="ln"/></g>`;
const andon = (id, x, y) => `<g id="an-${id}" class="andon"><path d="M${x + 6} ${y + 30}v14h4V${y + 30}z" class="pk"/><rect x="${x}" y="${y}" width="16" height="9" rx="2" class="r"/><rect x="${x}" y="${y + 10}" width="16" height="9" rx="2" class="a"/><rect x="${x}" y="${y + 20}" width="16" height="9" rx="2" class="g"/></g>`;
const RACK = [[346, 5, 12.5], [321, 5, 12.5], [295, 4, 14.5], [267, 4, 14.5]].flatMap(([y, n, r]) => Array.from({ length: n }, (_, k) => [1123 + (k - (n - 1) / 2) * (r * 2 - 0.5), y, r]));
const angle = (v) => -120 + ((Math.max(-0.15, Math.min(0.2, v)) + 0.15) / 0.35) * 240;
const onDial = (v, r) => { const a = ((angle(v) - 90) * Math.PI) / 180; return `${(972 + r * Math.cos(a)).toFixed(1)} ${(138 + r * Math.sin(a)).toFixed(1)}`; };
const arc = (a, b, cls) => `<path class="${cls}" d="M${onDial(a, 53)}A53 53 0 ${angle(b) - angle(a) > 180 ? 1 : 0} 1 ${onDial(b, 53)}" fill="none" stroke-width="12"/>`;

function draw() {
  $("plant").innerHTML = `<svg viewBox="0 26 1330 420" role="img" aria-label="Steel coil, forming, welding, cutting and gauge, finished tube lot">
  <defs>
    <linearGradient id="g-wall" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="var(--p-wall2)"/><stop offset="1" stop-color="var(--p-wall)"/></linearGradient>
    <linearGradient id="g-tube" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="var(--p-steel3)"/><stop offset=".35" stop-color="var(--p-steel)"/><stop offset="1" stop-color="var(--p-steel2)"/></linearGradient>
    <linearGradient id="g-lamp" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="var(--p-lamp)" stop-opacity=".2"/><stop offset="1" stop-color="var(--p-lamp)" stop-opacity="0"/></linearGradient>
    <radialGradient id="g-arc"><stop offset="0" stop-color="#fff"/><stop offset=".3" stop-color="#ffd9a0"/><stop offset="1" stop-color="#ff9a3d" stop-opacity="0"/></radialGradient>
  </defs>
  <rect y="0" width="1330" height="372" fill="url(#g-wall)"/>
  <g class="win">${[30, 250, 1050].map((x) => `<path d="M${x} 46h190v62H${x}z"/>`).join("")}</g><g class="mull">${[30, 250, 1050].map((x) => `<path d="M${x + 63} 46v62M${x + 127} 46v62M${x} 77h190"/>`).join("")}</g>
  ${[200, 500, 755, 1123].map((x) => `<path d="M${x} 26v14" class="wire"/><path d="M${x - 24} 52l10-13h28l10 13z" class="pk"/><path d="M${x - 24} 52h48l76 320h-200z" fill="url(#g-lamp)"/>`).join("")}
  <rect y="372" width="1330" height="80" class="floor"/><path d="M0 372H1330" class="edge"/>
  <g class="shadow"><path d="M40 372h170l26 12H66zM300 372h176l26 12H326zM540 372h166l26 12H566zM780 372h256l26 12H806zM1050 372h146l26 12h-146z"/></g>

  <g data-m="FORM-01"><path d="M150 186 335 259v6L150 194z" class="pd"/><path d="M335 259 450 250h390v24H450L335 265z" fill="url(#g-tube)"/><path d="M160 192 335 261M450 262h388" class="flow"/></g>
  <g data-m="FORM-01" id="p-coil"><path d="M50 372 76 326h88l26 46z" class="ps"/>
    <g class="spin"><circle cx="120" cy="270" r="88" class="pc"/><g class="rings"><circle cx="120" cy="270" r="76"/><circle cx="120" cy="270" r="64"/><circle cx="120" cy="270" r="52"/></g><circle cx="120" cy="270" r="38" class="pb"/><path d="M120 238v64M88 270h64" class="hub"/></g>
    <path d="M120 182a88 88 0 0 1 0 176 60 88 0 0 0 0-176z" fill="#000" opacity=".2"/></g>
  <g data-m="FORM-01"><path d="M304 176h162v22H304z" class="pe"/><path d="M304 198h162v12H304z" class="ps"/><path d="M308 210h12v96h-12zM450 210h12v96h-12z" class="ps"/>
    <path d="M300 306h170v66H300z" class="pb"/><path d="M420 306h50v66h-50z" class="ps"/><path d="M300 306h170v6H300z" class="pe"/>${[343, 387, 431].map((x) => roller(x, 232) + roller(x, 292)).join("")}</g>
  <g data-m="WELD-01"><path d="M612 110V26" class="cable"/><path d="M550 104h140v84H550z" class="pb"/><path d="M650 104h40v84h-40z" class="ps"/><path d="M550 104h140v7H550z" class="pe"/>
    <path d="M578 130 566 150h12l-6 20 24-26h-13l10-14z" class="pl"/><path d="M596 188h12v46h-12zM628 188h12v46h-12z" class="pk"/>
    <g class="copper"><ellipse cx="602" cy="262" rx="8" ry="27"/><ellipse cx="618" cy="262" rx="8" ry="27"/><ellipse cx="634" cy="262" rx="8" ry="27"/></g>
    <g class="arc"><circle cx="664" cy="252" r="46" fill="url(#g-arc)"/><circle cx="664" cy="252" r="8" fill="#fff"/><path d="m680 238 16-18M686 248l26-6M668 228l4-24M650 236l-10-16M688 258l20 10M676 266l8 20"/></g>
    <path d="M540 306h166v66H540z" class="pb"/><path d="M656 306h50v66h-50z" class="ps"/><path d="M540 306h166v6H540z" class="pe"/></g>
  <g id="p-manual"><path d="M724 176h50v66h-50z" class="pk"/><path d="M728 182h42v55h-42z" class="paper"/><path d="M734 196h30M734 206h30M734 216h22" class="ln"/></g>
  <g data-m="CUT-01"><g class="chop"><path d="M822 104h36v80h-36z" class="ps"/><g class="spin blade"><circle cx="840" cy="206" r="40" class="pl teeth"/><path d="M840 178v56M812 206h56" class="ln"/></g><circle cx="840" cy="206" r="9" class="pk"/></g>
    <path d="M800 78h80v68h-80z" class="pb"/><path d="M856 78h24v68h-24z" class="ps"/><path d="M800 78h80v7h-80z" class="pe"/>
    <g class="ride"><rect x="850" y="249" width="84" height="26" fill="url(#g-tube)"/></g>
    <g class="pk">${[876, 912, 948, 984, 1020].map((x) => `<circle cx="${x}" cy="287" r="9"/>`).join("")}</g>
    <path d="M780 298h260v9H780z" class="pe"/><path d="M780 307h176v65H780z" class="pb"/><path d="M906 307h50v65h-50z" class="ps"/><path d="M1016 307h12v65h-12z" class="ps"/></g>
  <a href="#quality" id="p-gauge" aria-label="Diameter gauge, open Quality"><path d="M966 200h12v98h-12z" class="pk"/><circle cx="972" cy="138" r="72" class="pk"/><circle id="p-ring" cx="972" cy="138" r="69"/><circle cx="972" cy="138" r="64" class="face"/>
    ${arc(-0.15, alarmMm, "z0")}${arc(alarmMm, specMm, "z1")}${arc(specMm, 0.2, "z2")}
    <g id="p-needle"><path d="M968 138 972 88l4 50z"/></g><circle cx="972" cy="138" r="7" class="hubk"/><text id="p-od" x="972" y="178" class="od">0.000</text><text x="972" y="193" class="odu">mm off target</text></a>
  <a href="#quality" id="p-lot" aria-label="Finished lot, open Quality">${RACK.map(([x, y, r]) => `<g class="tb"><circle cx="${x}" cy="${y}" r="${r - 2.5}" class="hole"/><circle cx="${x}" cy="${y}" r="${r}" class="rim"/></g>`).join("")}
    <path d="M1052 250h9v122h-9zM1185 250h9v122h-9zM1046 362h154v10h-154z" class="pe"/>
    <g id="p-hold" class="tag"><path d="M1036 296h174v26h-174z" fill="#fff"/><path d="M1036 322l22-26h22l-22 26zM1080 322l22-26h22l-22 26zM1124 322l22-26h22l-22 26zM1168 322l22-26h20v2l-20 24z" fill="var(--bad)"/><rect x="1068" y="190" width="110" height="34" rx="6" fill="var(--bad)"/><path d="M1123 224v22" stroke="var(--bad)" stroke-width="5"/><text x="1123" y="213" fill="#fff">On hold</text></g>
    <g id="p-ask" class="tag"><rect x="1036" y="190" width="174" height="34" rx="6" fill="var(--surface)" stroke="var(--warn)" stroke-width="2.5" stroke-dasharray="7 5"/><text x="1123" y="213" fill="var(--ink)">Hold this lot?</text></g></a>
  <g id="p-person"><path d="M1248 290h46l-4 94h-15l-4-66-5 66h-16z" fill="var(--p-ink)"/><path d="M1240 206q31-14 62 0l-4 92h-54z" fill="var(--p-vest)"/><path d="M1246 204h12v94h-12zM1284 204h12v94h-12zM1244 254h54v8h-54z" fill="#f2f4f6" opacity=".85"/>
    <path d="M1244 212q-26 26-18 52l34 2M1300 212q14 30-2 50l-32 4" fill="none" stroke="var(--p-edge)" stroke-width="14" stroke-linecap="round" stroke-linejoin="round"/><path d="m1246 240 34-5 5 32-34 5z" class="pk"/><path d="m1250 244 27-4 4 24-27 4z" class="paper"/>
    <path d="M1262 186h18v20h-18z" fill="#7d4a2f"/><circle cx="1271" cy="176" r="20" fill="#96593a"/><path d="M1247 172a24 25 0 0 1 48 0z" fill="#eef1f4"/><path d="M1240 170h46v6h-46z" fill="#c3ccd6"/></g>
  ${andon("form", 440, 132)}${andon("weld", 664, 60)}${andon("cut", 806, 34)}
  <g class="cap"><text x="124" y="406">Steel coil</text><text x="385" y="406">Forming</text><text x="623" y="406">Welding</text><text x="890" y="406">Cutting and gauge</text><text x="1123" y="406">Finished lot</text><text x="1271" y="406">Supervisor</text></g>
  <g class="sub"><text x="385" y="428" id="s-form"></text><text x="623" y="428" id="s-weld"></text><text x="890" y="428" id="s-cut"></text><text x="1123" y="428" id="s-lot"></text></g>
  <g id="p-eye"><path id="p-beam"/><circle r="28" class="pk"/><circle r="24" fill="#fff"/><g id="p-iris"><circle r="12" fill="#2f6bff"/><circle cx="-4" cy="-4" r="3.5" fill="#fff"/></g><text y="-35">AI</text></g>
  </svg>`;
}

// ---------- state at a moment ----------
const ms = Date.parse;
const segAt = (code, T) => timeline.find((m) => m.machine_code === code).segments.find((s) => ms(s.start) <= T && T < ms(s.end)) ?? timeline.find((m) => m.machine_code === code).segments.at(-1);
function odAt(T) {
  const k = samples.findLastIndex((p) => p.t <= T);
  if (k < 0) return samples[0]?.v ?? 0;
  const a = samples[k], b = samples[k + 1];
  return b ? a.v + ((b.v - a.v) * (T - a.t)) / (b.t - a.t) : a.v;
}
const cutBy = (T) => hourly.reduce((n, h) => n + h.good * Math.max(0, Math.min(1, (T - h.from) / (h.to - h.from))), 0);
const REASON = (s) => (s.reason_code ? s.reason_code.toLowerCase().replaceAll("_", " ") : "no reason recorded");
const hhmm = (T) => new Date(T).toISOString().slice(11, 16);

function paint() {
  const live = at >= shift.to, T = Math.min(at, shift.to - 1), notes = [];
  for (const code of ORDER) {
    const s = segAt(code, T), run = s.kind === "RUN", id = NS[code];
    const mins = Math.max(1, Math.round((Math.min(at, shift.to) - ms(s.start)) / 60000));
    $("plant").querySelectorAll(`[data-m="${code}"]`).forEach((g) => g.classList.toggle("on", run));
    $("an-" + id).dataset.s = run ? "run" : s.category === "PLANNED" ? "plan" : s.reason_code ? "stop" : "ask";
    $("s-" + id).textContent = run ? "running" : `stopped ${mins} min · ${REASON(s)}`;
    $("s-" + id).setAttribute("class", run ? "" : s.category === "PLANNED" ? "plan" : s.reason_code ? "stop" : "ask");
    if (!run) notes.push([ms(s.start), s.category === "PLANNED" ? `${LABEL[code]}: planned maintenance` : `${LABEL[code]} stopped: ${REASON(s)}`, s.category !== "PLANNED"]);
  }
  const od = odAt(T), n = Math.round(cutBy(T)), over = od > alarmMm;
  $("p-needle").style.transform = `rotate(${angle(od)}deg)`;
  $("p-od").textContent = (od >= 0 ? "+" : "") + od.toFixed(3);
  $("p-gauge").classList.toggle("over", over);
  const full = Math.ceil((n / (lot.good_qty || 1)) * RACK.length);
  $("p-lot").querySelectorAll(".tb").forEach((g, k) => g.classList.toggle("in", k < full));
  $("s-lot").textContent = `${num(n)} tubes`;
  $("p-hold").classList.toggle("show", live && held);
  const ask = live && !held && pending?.type === "PLACE_LOT_HOLD";
  $("p-ask").classList.toggle("show", ask);
  $("p-person").classList.toggle("called", ask);
  $("plant-time").value = (Math.min(at, shift.to) - shift.from) / 60000;
  $("plant-clock").textContent = live ? `${hhmm(shift.to)} · live` : hhmm(at);
  if (over) notes.push([samples.find((p) => p.v > alarmMm)?.t ?? 0, "Tube diameter above its control limit", true]);
  const top = notes.sort((a, b) => b[0] - a[0])[0];
  if (!aiText) note(top?.[1] ?? "Line running normally", top?.[2] ? "warn" : "");
}
function note(text, cls) { const el = $("plant-note"); if (el.textContent !== text) el.textContent = text; el.className = "plant-note " + (cls || ""); }

// ---------- replay ----------
function stop() { cancelAnimationFrame(raf); raf = 0; $("plant-play").textContent = "▶ Replay the shift"; }
function play() {
  if (raf) { stop(); return; }
  if (at >= shift.to) at = shift.from;
  $("plant-play").textContent = "❚❚ Pause";
  let last = performance.now();
  const tick = (now) => {
    at += ((now - last) / REPLAY_MS) * (shift.to - shift.from); last = now;
    if (at >= shift.to) { at = Infinity; stop(); paint(); return; }
    paint(); raf = requestAnimationFrame(tick);
  };
  raf = requestAnimationFrame(tick);
}

// ---------- the AI's eye ----------
const SPOT = { gauge: [1090, 104, 1036, 122], coil: [262, 126, 184, 214], manual: [700, 118, 742, 178], lot: [1123, 116, 1123, 186], "FORM-01": [385, 100, 385, 172], "WELD-01": [755, 90, 694, 130], "CUT-01": [755, 90, 798, 112] };
const LOOK = [
  [/\/spc$/, "gauge", "AI is reading the diameter chart"], [/\/trace$/, "coil", "AI is tracing the steel coils"], [/\/procedures/, "manual", "AI is reading the plant procedures"],
  [/\/changes\/lot-hold$/, "lot", "AI proposes a quality hold"], [/\/changes\/downtime-reason$/, "WELD-01", "AI proposes a stop reason"], [/\/apply$/, "lot", "AI applies the approved change"],
  [/\/(machines|timeline|downtime.*|oee|shift-report)$/, null, "AI is checking the machines"],
];
// On a narrow screen the drawing scrolls sideways: bring the point being talked about into view.
window.panPlant = (x) => { const p = $("plant"), s = p.scrollWidth / 1330; if (p.scrollWidth > p.clientWidth + 4) p.scrollTo({ left: x * s - p.clientWidth / 2, behavior: "smooth" }); };
let aiText = "", aiQueue = [], aiBusy = false, aiSeq = null, aiIdle;
function look(where, text, refused = false) {
  const [x, y, tx, ty] = SPOT[where], dx = tx - x, dy = ty - y, d = Math.hypot(dx, dy) || 1;
  $("p-eye").style.transform = `translate(${x}px,${y}px)`; $("p-eye").classList.add("show");
  $("p-iris").style.transform = `translate(${(dx / d) * 8}px,${(dy / d) * 8}px)`;
  $("p-beam").setAttribute("d", `M0 0L${dx - (dy / d) * 26} ${dy + (dx / d) * 26}L${dx + (dy / d) * 26} ${dy - (dx / d) * 26}z`);
  $("p-eye").classList.toggle("refused", refused);
  panPlant(where === "coil" ? 190 : (x + tx) / 2);
  aiText = text; note(text, refused ? "bad" : "ai");
}
let waiting = null; // pan to a waiting proposal once, not at every refresh
function rest() { aiText = ""; if (pending) { if (waiting !== pending.change_id || !$("p-eye").classList.contains("show")) { waiting = pending.change_id; look("lot", "AI proposal waiting for a person"); } else { aiText = "AI proposal waiting for a person"; note(aiText, "ai"); $("p-eye").classList.remove("refused"); } } else $("p-eye").classList.remove("show"); paint(); }
async function drain() {
  if (aiBusy) return;
  aiBusy = true; clearTimeout(aiIdle);
  while (aiQueue.length) { look(...aiQueue.shift()); await new Promise((r) => setTimeout(r, 1500)); }
  aiBusy = false; aiIdle = setTimeout(rest, 2500);
}
async function pollAi() {
  const r = await get("/api/activity" + (aiSeq == null ? "" : `?after=${aiSeq}`)).catch(() => null);
  if (!r) return;
  aiSeq = r.seq;
  for (const i of r.items) {
    const l = LOOK.find(([re]) => re.test(i.path));
    if (l) aiQueue.push([l[1] ?? (NS[i.machine_code] ? i.machine_code : "WELD-01"), i.status === 409 ? "Refused: a person must approve first" : l[2], i.status === 409]);
  }
  if (aiQueue.length) drain();
}

// ---------- data ----------
window.refreshPlant = async () => {
  if (!shift) return;
  const [t0, c] = await Promise.all([get(`/api/trace?lot_code=${enc(lot.lot_code)}`), get("/api/changes?status=pending&limit=20")]);
  held = t0.on_hold; pending = c.changes.find((x) => x.type === "PLACE_LOT_HOLD") ?? null;
  if (!aiBusy && !aiQueue.length && (pending || !aiIdle)) rest(); else paint();
};
window.initPlant = async () => {
  const to = ms(clock.now), h = +clock.shifts.find((s) => s.startsWith(clock.current_shift + " ")).slice(2, 4);
  let from = Date.parse(clock.now.slice(0, 11) + String(h).padStart(2, "0") + ":00:00Z"); if (from >= to) from -= 864e5;
  shift = { from, to };
  const q = `from=${enc(isoZ(from))}&to=${enc(isoZ(to))}`;
  const [tl, day, oee, order] = await Promise.all([get(`/api/timeline?${q}`), get(`/api/spc?from=${enc(isoZ(to - 864e5))}&to=${enc(isoZ(to))}`),
    get(`/api/oee?machine_code=CUT-01&${q}&granularity=hour`), get("/api/orders?status=in_progress&limit=1")]);
  timeline = tl.machines; alarmMm = day.ucl_mm; specMm = day.usl_mm;
  samples = day.points.map((p) => ({ t: ms(p.at), v: p.deviation_mm })).filter((p) => p.t >= from);
  hourly = oee.machines[0].buckets.map((b) => ({ from: ms(b.from), to: ms(b.to), good: b.oee.good_qty }));
  const code = `${order.orders[0]?.order_code}-${isoZ(from).slice(0, 10).replaceAll("-", "")}-${clock.current_shift}`;
  lot = await get(`/api/trace?lot_code=${enc(code)}`);
  draw();
  $("plant-time").max = (to - from) / 60000;
  $("plant-time").addEventListener("input", (e) => { if (raf) stop(); const m = +e.target.value; at = m >= +e.target.max ? Infinity : from + m * 60000; paint(); });
  $("plant-play").addEventListener("click", play);
  await window.refreshPlant();
  await pollAi(); setInterval(pollAi, 1000);
};
}
