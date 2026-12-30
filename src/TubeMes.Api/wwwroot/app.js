// Dashboard for the fictional MES. Read-only except the approval buttons, which need the approver key.
"use strict";
const ORDER = ["FORM-01", "WELD-01", "CUT-01"];
// ISA-101 style: machines are not colour-coded. Normal running is grey; red and amber mean abnormal.
const COLOR = { "FORM-01": "var(--run)", "WELD-01": "var(--run)", "CUT-01": "var(--run)" };
const LABEL = { "FORM-01": "Forming", "WELD-01": "Welding", "CUT-01": "Cutting" };
const ICON = {
  "FORM-01": '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="7" cy="8" r="4"/><circle cx="17" cy="16" r="4"/><path d="M2 20h20"/></svg>',
  "WELD-01": '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"><path d="M13 2 5 14h6l-1 8 8-12h-6z"/></svg>',
  "CUT-01": '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="7"/><circle cx="12" cy="12" r="2"/><path d="M12 2v3M12 19v3M2 12h3M19 12h3M5 5l2 2M17 17l2 2M19 5l-2 2M7 17l-2 2"/></svg>',
};
const COIL = '<svg viewBox="0 0 48 48" fill="none" stroke="currentColor" stroke-width="2.5"><circle cx="24" cy="24" r="18"/><circle cx="24" cy="24" r="11"/><circle cx="24" cy="24" r="4"/></svg>';
const TUBES = '<svg viewBox="0 0 48 48" fill="none" stroke="currentColor" stroke-width="2.5"><circle cx="14" cy="32" r="7"/><circle cx="34" cy="32" r="7"/><circle cx="24" cy="16" r="7"/></svg>';

const $ = (id) => document.getElementById(id);
const enc = encodeURIComponent;
const esc = (v) => String(v ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const pct = (v, d = 1) => (v == null ? "–" : (v * 100).toFixed(d) + "%");
const t = (iso) => (iso ? iso.replace("T", " ").slice(0, 16) : "-");
const DASH = { headers: { "X-Dashboard": "1" } }; // marks polling reads so tracing can leave them out
const get = async (url) => { const r = await fetch(url, DASH); if (!r.ok) throw new Error(`${url}: ${r.status}`); return r.json(); };
const isoZ = (ms) => new Date(ms).toISOString().replace(".000Z", "Z");
let clock, paretoMachine = "", lineState, pendingCount = 0, kpiPrev;

// ---------- motion helpers ----------
// Motion is used for meaning: values count up when they first appear, charts draw in when a tab opens,
// a changed KPI flashes once, and only abnormal states keep moving (pulse). Off when the OS asks for less motion.
const REDUCED = matchMedia("(prefers-reduced-motion: reduce)").matches;
// Polling re-renders only when the HTML really changed, so running animations (belts, pulses) never restart.
function setHtml(el, html) { if (el._html === html) return false; el._html = html; el.innerHTML = html; return true; }
const num = (v, dec = 0) => Number(v).toLocaleString("en-US", { minimumFractionDigits: dec, maximumFractionDigits: dec });
// <span data-count="79.3" data-dec="1" data-suffix="%">79.3%</span> counts up from 0 the first time it is visible.
function countUp(el) {
  const to = +el.dataset.count, dec = +(el.dataset.dec || 0), suf = el.dataset.suffix || "";
  el.dataset.counted = "1";
  if (REDUCED || !isFinite(to)) return;
  const t0 = performance.now(), dur = +(el.dataset.dur || 1100);
  const tick = (now) => {
    const k = Math.min(1, (now - t0) / dur), e = 1 - Math.pow(1 - k, 3);
    el.textContent = num(to * e, dec) + suf;
    if (k < 1) requestAnimationFrame(tick);
  };
  requestAnimationFrame(tick);
}
function animateCounts(root = document) {
  root.querySelectorAll("[data-count]:not([data-counted])").forEach((el) => { if (el.getClientRects().length > 0) countUp(el); });
}
const counter = (v, dec = 0, suf = "", tag = "span") => `<${tag} data-count="${v}" data-dec="${dec}" data-suffix="${suf}">${num(v, dec)}${suf}</${tag}>`;

const tip = $("tooltip");
function showTip(e, html) { tip.innerHTML = html; tip.hidden = false; tip.style.left = Math.min(e.clientX + 14, innerWidth - 270) + "px"; tip.style.top = e.clientY + 14 + "px"; }
function hideTip() { tip.hidden = true; }

function ring(value) {
  const r = 32, c = 2 * Math.PI * r, v = value ?? 0;
  return `<svg class="ring" viewBox="0 0 84 84" role="img" aria-label="OEE today ${pct(value)}">
    <circle class="track" cx="42" cy="42" r="${r}" fill="none" stroke-width="7"/>
    <circle class="arc" cx="42" cy="42" r="${r}" fill="none" stroke-width="7" stroke-linecap="round"
      stroke-dasharray="${(c * v).toFixed(1)} ${c.toFixed(1)}" data-dash="${(c * v).toFixed(1)} ${c.toFixed(1)}" transform="rotate(-90 42 42)"/>
    <text class="val" x="42" y="44" text-anchor="middle">${value == null ? "–" : counter(Math.round(v * 100), 0, "%", "tspan")}</text>
    <text class="cap" x="42" y="56" text-anchor="middle">OEE today</text></svg>`;
}

// ---------- production line ----------
async function renderLine() {
  const [s, today, orders] = await Promise.all([
    get("/api/machines"),
    get(`/api/oee?from=${enc(clock.today.from)}&to=${enc(clock.now)}`),
    get("/api/orders?status=in_progress&limit=1"),
  ]);
  const stations = ORDER.map((code) => {
    const m = s.machines.find((x) => x.machine_code === code);
    const o = today.machines.find((x) => x.machine_code === code).total;
    const stopped = m.state === "STOPPED";
    const ev = m.open_downtime;
    const alert = stopped && ev
      ? (ev.reason_code
          ? `<div class="alert known"><span>■</span><span>Stopped: <b>${esc(ev.reason_code)}</b></span></div>`
          : `<div class="alert"><span>⚠</span><span><b>Reason not recorded</b> · stop #${ev.event_id}</span></div>`)
      : "";
    const action = stopped && ev && !ev.reason_code;
    return `<article class="station ${stopped ? "stopped" : "running"}${action ? " action" : ""}" data-code="${code}">
      <div class="st-top"><div class="st-icon">${ICON[code]}</div>
        <div><div class="st-name">${LABEL[code]}</div><div class="st-sub">${esc(code)} · ${esc(m.machine_name)}</div></div>
        <span class="pill ${stopped ? "stop" : "run"}"><span class="dot"></span>${stopped ? "Stopped" : "Running"}</span></div>
      <div class="st-body">${ring(o.oee)}
        <div class="facts">
          <div><span>${stopped ? "Stopped for" : "Running for"}</span><b>${Math.round(m.minutes_in_state)} min</b></div>
          <div><span>Last hour</span><b>${m.last_hour.good_qty.toLocaleString("en-US")} good</b></div>
          <div><span>Scrap</span><b>${m.last_hour.scrap_qty} tubes</b></div>
        </div></div>${alert}</article>`;
  });
  const belt = (i) => `<div class="belt ${s.machines.find((x) => x.machine_code === ORDER[i]).state === "STOPPED" ? "halt" : ""}" aria-hidden="true"></div>`;
  const intro = !$("line")._html;
  if (setHtml($("line"), `<div class="endcap">${COIL}Steel coil</div>${stations[0]}${belt(0)}${stations[1]}${belt(1)}${stations[2]}<div class="endcap">${TUBES}Tubes</div>`) && intro && !REDUCED) {
    // First paint: stations slide in one after the other and the OEE rings fill.
    $("line").classList.add("intro");
    $("line").querySelectorAll(".ring .arc").forEach((a) => { a.setAttribute("stroke-dasharray", "0 999"); });
    requestAnimationFrame(() => requestAnimationFrame(() => $("line").querySelectorAll(".ring .arc").forEach((a) => a.setAttribute("stroke-dasharray", a.dataset.dash))));
    setTimeout(() => $("line").classList.remove("intro"), 1600);
  }
  animateCounts($("line"));

  lineState = { s, today, order: orders.orders[0] };
  const stoppedList = s.machines.filter((m) => m.state === "STOPPED");
  const unclassified = stoppedList.filter((m) => m.open_downtime && !m.open_downtime.reason_code).length;
  $("line-summary").textContent = stoppedList.length === 0 ? "All three machines are running."
    : `${stoppedList.length} of 3 machines stopped` + (unclassified ? ` · ${unclassified} stop without a reason` : "");

  const o = orders.orders[0];
  if (o) {
    const p = Math.min(1, o.quantity_good_cut / o.quantity_planned);
    setHtml($("current-order"), `<div><div class="muted small">On the line</div><div class="po">${esc(o.order_code)}</div></div>
      <div><div class="meta">${esc(o.product)} · Ø${o.outer_diameter_mm} × ${o.wall_thickness_mm} mm · ${o.length_m} m</div>
        <div class="progress" role="progressbar" aria-valuenow="${Math.round(p * 100)}" aria-valuemin="0" aria-valuemax="100"><div style="width:${(p * 100).toFixed(1)}%"></div></div>
        <div class="meta">${o.quantity_good_cut.toLocaleString("en-US")} of ${o.quantity_planned.toLocaleString("en-US")} tubes cut · ${Math.round(p * 100)}%</div></div>
      <div class="small ${o.late ? "late" : "muted"}">Due ${t(o.due_at).slice(5)} UTC${o.late ? " · late" : ""}</div>`);
  }
}

// ---------- machine tiles: yesterday, delta, A/P/Q, 14-day sparkline ----------
async function renderTiles() {
  const y = clock.yesterday;
  const before = { from: isoZ(Date.parse(y.from) - 864e5), to: y.from };
  const trendFrom = isoZ(Date.parse(clock.today.from) - 14 * 864e5);
  const [a, b, d] = await Promise.all([
    get(`/api/oee?from=${enc(y.from)}&to=${enc(y.to)}`),
    get(`/api/oee?from=${enc(before.from)}&to=${enc(before.to)}`),
    get(`/api/oee?from=${enc(trendFrom)}&to=${enc(clock.today.from)}&granularity=day`),
  ]);
  $("perf-day").textContent = `${y.from.slice(0, 10)} vs the day before`;
  $("machines").innerHTML = ORDER.map((code) => {
    const o = a.machines.find((x) => x.machine_code === code).total;
    const p = b.machines.find((x) => x.machine_code === code).total;
    const diff = (o.oee - p.oee) * 100;
    const bar = (label, v) => `<div class="apq-row"><span>${label}</span><div class="mini"><div style="width:${((v ?? 0) * 100).toFixed(1)}%"></div></div><b>${pct(v)}</b></div>`;
    return `<article class="tile" data-code="${code}">
      <div class="tile-top"><span class="sw"></span>${LABEL[code]} <span class="muted small">${code}</span>
        <span class="delta ${diff < -2 ? "down" : "up"}">${diff < 0 ? "▼" : "▲"} ${Math.abs(diff).toFixed(1)} pts</span></div>
      <div class="big">${counter((o.oee * 100).toFixed(1), 1, "%")}<small>OEE</small></div>
      <div class="spark" data-code="${code}"></div>
      <div class="apq">${bar("Availability", o.availability)}${bar("Performance", o.performance)}${bar("Quality", o.quality)}</div>
      <div class="tile-foot"><span><b>${o.unplanned_downtime_minutes}</b> min stopped</span><span><b>${o.scrap_qty}</b> scrap</span></div>
    </article>`;
  }).join("");

  // Sparklines share one scale so the three tiles compare honestly.
  const lo = 0.6, hi = 0.95, W = 300, H = 54, P = 4;
  ORDER.forEach((code) => {
    const pts = d.machines.find((x) => x.machine_code === code).buckets.map((bk) => ({ day: bk.label, v: bk.oee.oee }));
    const x = (i) => P + (i * (W - 2 * P)) / (pts.length - 1);
    const yy = (v) => P + (1 - (Math.min(hi, Math.max(lo, v)) - lo) / (hi - lo)) * (H - 2 * P);
    const last = pts.at(-1);
    const el = document.querySelector(`.spark[data-code="${code}"]`);
    el.innerHTML = `<svg viewBox="0 0 ${W} ${H}" preserveAspectRatio="none" role="img" aria-label="${code} daily OEE, 14 days">
      <line x1="0" x2="${W}" y1="${yy(0.8)}" y2="${yy(0.8)}" stroke="var(--grid)" stroke-dasharray="3 4"/>
      <polyline class="draw" pathLength="1" fill="none" stroke="var(--ink-2)" stroke-width="1.75" stroke-linejoin="round" points="${pts.map((p, i) => `${x(i)},${yy(p.v)}`).join(" ")}"/>
      <circle class="pop late-in" cx="${x(pts.length - 1)}" cy="${yy(last.v)}" r="3.5" fill="var(--ink)"/>
      <circle class="hov" r="4" fill="var(--surface)" stroke="var(--ink)" stroke-width="2" visibility="hidden"/>
      <rect x="0" y="0" width="${W}" height="${H}" fill="transparent"/></svg>`;
    const svg = el.querySelector("svg"), hov = svg.querySelector(".hov");
    svg.addEventListener("mousemove", (e) => {
      const r = svg.getBoundingClientRect();
      const i = Math.max(0, Math.min(pts.length - 1, Math.round(((e.clientX - r.left) / r.width) * (pts.length - 1))));
      hov.setAttribute("cx", x(i)); hov.setAttribute("cy", yy(pts[i].v)); hov.setAttribute("visibility", "visible");
      showTip(e, `<b>${code}</b> · ${pts[i].day}<br>OEE ${pct(pts[i].v)}`);
    });
    svg.addEventListener("mouseleave", () => { hov.setAttribute("visibility", "hidden"); hideTip(); });
  });
}

// ---------- Pareto ----------
async function renderPareto() {
  const y = clock.yesterday;
  const r = await get(`/api/downtime/top-causes?from=${enc(y.from)}&to=${enc(y.to)}&top=6${paretoMachine ? `&machine_code=${paretoMachine}` : ""}`);
  const W = 560, rowH = 36, L = 170, R = 96, H = r.causes.length * rowH + 4;
  const max = Math.max(...r.causes.map((c) => c.minutes), 1);
  $("pareto").innerHTML = r.causes.length ? `<svg viewBox="0 0 ${W} ${H}" role="img" aria-label="Unplanned stop causes">${r.causes.map((c, i) => {
    const w = Math.max(4, ((W - L - R) * c.minutes) / max), yy = 2 + i * rowH;
    return `<g class="pbar" data-i="${i}"><rect x="0" y="${yy}" width="${W}" height="${rowH}" fill="transparent"/>
      <text class="lbl" x="${L - 12}" y="${yy + 21}" text-anchor="end">${esc(c.reason_code)}</text>
      <rect class="gx" style="--d:${i * 70}ms" x="${L}" y="${yy + 9}" width="${w}" height="${rowH - 18}" rx="4" fill="${i === 0 ? "var(--ink-2)" : "var(--run-2)"}"/>
      <text x="${L + w + 8}" y="${yy + 21}"><tspan class="lbl">${c.minutes}</tspan> min · ${(c.share_of_total * 100).toFixed(0)}%</text></g>`;
  }).join("")}</svg>` : `<p class="empty">No unplanned stops.</p>`;
  $("pareto").querySelectorAll(".pbar").forEach((g) => {
    const c = r.causes[+g.dataset.i];
    g.addEventListener("mousemove", (e) => showTip(e, `<b>${esc(c.reason_code)}</b><br>${esc(c.description)}<br>${c.events} stops · ${c.minutes} min · ${c.machines.map(esc).join(", ")}`));
    g.addEventListener("mouseleave", hideTip);
  });
  $("pareto-filter").innerHTML = [["", "All"], ...ORDER.map((c) => [c, LABEL[c]])]
    .map(([v, l]) => `<button type="button" data-v="${v}" aria-pressed="${v === paretoMachine}">${l}</button>`).join("");
  $("pareto-filter").querySelectorAll("button").forEach((btn) => btn.addEventListener("click", () => { paretoMachine = btn.dataset.v; renderPareto(); }));
}

// ---------- hour-by-hour heatmap ----------
async function renderHeat() {
  const y = clock.yesterday;
  const r = await get(`/api/oee?from=${enc(y.from)}&to=${enc(y.to)}&granularity=hour`);
  const W = document.querySelector("main").clientWidth < 700 ? 640 : 1200, L = 92, T = 18, cw = (W - L) / 24, ch = 30, gap = 8;
  const steps = ["var(--seq-0)", "var(--seq-1)", "var(--seq-2)", "var(--seq-3)", "var(--seq-4)"];
  const color = (v) => (v == null ? "var(--grid)" : steps[Math.max(0, Math.min(4, Math.floor((v - 0.4) / 0.12)))]);
  let g = "";
  [0, 6, 14, 22].forEach((h) => (g += `<text x="${L + h * cw}" y="10">${String(h).padStart(2, "0")}h</text>`));
  [["A", 6, 14], ["B", 14, 22]].forEach(([n, a, b]) => (g += `<rect x="${L + a * cw}" y="${T - 2}" width="${(b - a) * cw}" height="${3 * (ch + gap)}" rx="6" fill="none" stroke="var(--grid)"/>
    <text x="${L + ((a + b) / 2) * cw}" y="${T + 3 * (ch + gap) + 12}" text-anchor="middle">shift ${n}</text>`));
  ORDER.forEach((code, row) => {
    const m = r.machines.find((x) => x.machine_code === code);
    g += `<text class="lbl" x="${L - 10}" y="${T + row * (ch + gap) + ch / 2 + 4}" text-anchor="end">${LABEL[code]}</text>`;
    m.buckets.forEach((b, h) => (g += `<rect class="hc" style="--d:${h * 22 + row * 60}ms" data-r="${row}" data-h="${h}" x="${L + h * cw + 1.5}" y="${T + row * (ch + gap)}" width="${cw - 3}" height="${ch}" rx="4" fill="${color(b.oee.oee)}"/>`));
  });
  $("heat").innerHTML = `<svg viewBox="0 0 ${W} ${T + 3 * (ch + gap) + 16}" role="img" aria-label="Hourly OEE yesterday">${g}</svg>
    <div class="legend">OEE <i style="background:var(--seq-0)"></i>&lt;52% <i style="background:var(--seq-1)"></i>52–64% <i style="background:var(--seq-2)"></i>64–76% <i style="background:var(--seq-3)"></i>76–88% <i style="background:var(--seq-4)"></i>≥88%</div>`;
  $("heat").querySelectorAll(".hc").forEach((el) => {
    const m = r.machines.find((x) => x.machine_code === ORDER[+el.dataset.r]), b = m.buckets[+el.dataset.h];
    el.addEventListener("mousemove", (e) => showTip(e, `<b>${LABEL[m.machine_code]} · ${esc(b.label.slice(11))}</b><br>OEE ${pct(b.oee.oee)} · A ${pct(b.oee.availability, 0)} · P ${pct(b.oee.performance, 0)} · Q ${pct(b.oee.quality, 0)}<br>${b.oee.unplanned_downtime_minutes} min stopped · ${b.oee.scrap_qty} scrap`));
    el.addEventListener("mouseleave", hideTip);
  });
}


// ---------- 24 h Gantt ----------
async function renderGantt() {
  const to = clock.now, from = isoZ(Date.parse(to) - 24 * 3600e3);
  const r = await get(`/api/timeline?from=${enc(from)}&to=${enc(to)}`);
  const W = 1200, L = 92, R = 8, T = 22, rowH = 34, gap = 12, f0 = Date.parse(from), f1 = Date.parse(to);
  const x = (iso) => L + ((Date.parse(iso) - f0) / (f1 - f0)) * (W - L - R);
  let g = "";
  for (let h = 0; h <= 24; h += 2) {
    const ms = f0 + h * 3600e3, xx = L + (h / 24) * (W - L - R);
    g += `<text x="${xx}" y="12" text-anchor="${h === 24 ? "end" : h === 0 ? "start" : "middle"}">${new Date(ms).toISOString().slice(11, 16)}</text><line x1="${xx}" x2="${xx}" y1="16" y2="${T + 3 * (rowH + gap) - gap}" stroke="var(--grid)"/>`;
  }
  const orderIdx = new Map(); let k = 0;
  const segs = [];
  ORDER.forEach((code, row) => {
    const m = r.machines.find((mm) => mm.machine_code === code);
    const y = T + row * (rowH + gap);
    g += `<text class="lbl" x="${L - 10}" y="${y + rowH / 2 + 4}" text-anchor="end">${LABEL[code]}</text>`;
    m.segments.forEach((s) => {
      const x0 = x(s.start), w = Math.max(1, x(s.end) - x0), i = segs.push({ code, s }) - 1;
      if (s.kind === "RUN") {
        if (!orderIdx.has(s.order_code)) orderIdx.set(s.order_code, k++);
        const alt = orderIdx.get(s.order_code) % 2 === 1;
        g += `<rect class="gs" data-i="${i}" x="${x0}" y="${y}" width="${w}" height="${rowH}" fill="${alt ? "var(--run-2)" : "var(--run)"}"/>`;
        if (w > 64) g += `<text x="${x0 + 6}" y="${y + rowH / 2 + 4}" style="fill:var(--on-run);font-size:11px;font-weight:600;pointer-events:none">${esc(s.order_code)}</text>`;
      } else {
        const fill = s.category === "PLANNED" ? "url(#hatch)" : s.reason_code ? "var(--bad)" : "var(--warn)";
        g += `<rect class="gs" data-i="${i}" x="${x0}" y="${y - 3}" width="${w}" height="${rowH + 6}" rx="2" fill="${fill}"/>`;
      }
    });
  });
  const nowX = x(to);
  const Hg = T + 3 * (rowH + gap);
  g += `<line x1="${nowX}" x2="${nowX}" y1="16" y2="${Hg - gap + 4}" stroke="var(--ink)" stroke-width="1.5"/><circle class="live-dot" cx="${nowX}" cy="17" r="3.5" fill="var(--ink)"/>`;
  // The bars sweep in from the left (the clip rectangle grows) every time the tab opens.
  $("gantt").innerHTML = `<svg viewBox="0 0 ${W} ${Hg}" role="img" aria-label="Machine timeline, last 24 hours"><defs><pattern id="hatch" width="6" height="6" patternUnits="userSpaceOnUse" patternTransform="rotate(45)"><rect width="6" height="6" fill="var(--idle)"/><line x1="0" y1="0" x2="0" y2="6" stroke="var(--ink-3)" stroke-width="2"/></pattern>
    <clipPath id="gantt-clip"><rect x="0" y="0" width="${L}" height="${Hg}"/><rect class="sweep" x="${L}" y="0" width="${W - L}" height="${Hg}"/></clipPath></defs><g clip-path="url(#gantt-clip)">${g}</g></svg>`;
  $("gantt-legend").innerHTML = `<span class="sq" style="background:var(--run)"></span>running (shade changes with the order)<span class="sq" style="background:var(--bad)"></span>unplanned stop<span class="sq" style="background:var(--warn)"></span>stop without a reason (needs action)<span class="sq" style="background:repeating-linear-gradient(45deg,var(--idle) 0 3px,var(--ink-3) 3px 5px)"></span>planned maintenance`;
  $("gantt").querySelectorAll(".gs").forEach((el) => {
    const { code, s } = segs[+el.dataset.i];
    el.addEventListener("mousemove", (e) => showTip(e, s.kind === "RUN"
      ? `<b>${LABEL[code]}</b> running ${esc(s.order_code)}<br>${t(s.start).slice(11)}–${t(s.end).slice(11)} UTC · ${Math.round(s.minutes)} min`
      : `<b>${LABEL[code]}</b> stopped · stop #${s.event_id}<br>${esc(s.reason_code ?? "reason not recorded")}<br>${t(s.start).slice(11)}–${t(s.end).slice(11)} UTC · ${Math.round(s.minutes)} min`));
    el.addEventListener("mouseleave", hideTip);
  });
}

// ---------- OEE loss waterfall ----------
let lossMachine = "WELD-01", lossData;
async function renderLosses() {
  const y = clock.yesterday;
  lossData ??= await get(`/api/oee?from=${enc(y.from)}&to=${enc(y.to)}`);
  const m = lossData.machines.find((mm) => mm.machine_code === lossMachine), l = m.total.losses;
  const P = l.planned_production_minutes;
  const bars = [
    { name: "Planned time", from: 0, to: P, fill: "var(--run-2)", v: P },
    { name: "Stops", from: P - l.availability_loss_minutes, to: P, fill: "var(--bad)", v: -l.availability_loss_minutes, tag: "availability" },
    { name: "Slow running", from: P - l.availability_loss_minutes - l.performance_loss_minutes, to: P - l.availability_loss_minutes, fill: "var(--warn)", v: -l.performance_loss_minutes, tag: "performance" },
    { name: "Scrap", from: l.fully_productive_minutes, to: l.fully_productive_minutes + l.quality_loss_minutes, fill: "color-mix(in srgb, var(--bad) 55%, var(--warn))", v: -l.quality_loss_minutes, tag: "quality" },
    { name: "Productive", from: 0, to: l.fully_productive_minutes, fill: "var(--ink-2)", v: l.fully_productive_minutes, tag: `OEE ${pct(m.total.oee)}` },
  ];
  const W = 560, H = 230, B = 40, T = 22, bw = 64, gapW = (W - bars.length * bw) / (bars.length + 1);
  const yv = (v) => T + (1 - v / P) * (H - T - B);
  let g = `<line x1="0" x2="${W}" y1="${yv(0)}" y2="${yv(0)}" stroke="var(--grid)"/>`;
  bars.forEach((b, i) => {
    const x0 = gapW + i * (bw + gapW), top = yv(b.to), h = Math.max(2, yv(b.from) - yv(b.to));
    g += `<rect class="gy" style="--d:${i * 140}ms" x="${x0}" y="${top}" width="${bw}" height="${h}" rx="4" fill="${b.fill}"/>`;
    g += `<text class="lbl" x="${x0 + bw / 2}" y="${top - 6}" text-anchor="middle">${b.v < 0 ? "−" : ""}${Math.abs(b.v).toFixed(0)} min</text>`;
    g += `<text x="${x0 + bw / 2}" y="${H - B + 16}" text-anchor="middle">${b.name}</text>`;
    if (b.tag) g += `<text x="${x0 + bw / 2}" y="${H - B + 30}" text-anchor="middle" style="font-size:10px">${b.tag}</text>`;
    if (i < bars.length - 1) { const nx = gapW + (i + 1) * (bw + gapW); const ly = i === 0 ? yv(P) : yv(b.from); g += `<line x1="${x0 + bw}" x2="${nx}" y1="${ly}" y2="${ly}" stroke="var(--ink-3)" stroke-dasharray="2 3"/>`; }
  });
  $("losses").innerHTML = `<svg viewBox="0 0 ${W} ${H}" role="img" aria-label="OEE loss waterfall for ${lossMachine}">${g}</svg>`;
  $("loss-filter").innerHTML = ORDER.map((c) => `<button type="button" data-v="${c}" aria-pressed="${c === lossMachine}">${LABEL[c]}</button>`).join("");
  $("loss-filter").querySelectorAll("button").forEach((btn) => btn.addEventListener("click", () => { lossMachine = btn.dataset.v; renderLosses(); }));
}

// ---------- SPC chart ----------
let spcState;
async function renderSpc() {
  const to = clock.now, from = isoZ(Date.parse(to) - 24 * 3600e3);
  const r = await get(`/api/spc?from=${enc(from)}&to=${enc(to)}`);
  spcState = r;
  const W = 560, H = 230, L = 44, R = 46, T = 12, B = 24, f0 = Date.parse(from), f1 = Date.parse(to);
  const lim = Math.max(r.usl_mm, ...r.points.map((p) => Math.abs(p.deviation_mm))) * 1.15;
  const x = (iso) => L + ((Date.parse(iso) - f0) / (f1 - f0)) * (W - L - R);
  const y = (v) => T + (1 - (v + lim) / (2 * lim)) * (H - T - B);
  const hl = (v, stroke, dash, label) => `<line x1="${L}" x2="${W - R}" y1="${y(v)}" y2="${y(v)}" stroke="${stroke}" stroke-dasharray="${dash}"/><text x="${W - R + 4}" y="${y(v) + 4}" style="font-size:10px">${label}</text>`;
  const bad = new Set(r.violations.filter((v) => v.rule === "BEYOND_3_SIGMA").map((v) => v.at));
  let g = hl(r.usl_mm, "var(--bad)", "1 3", "USL") + hl(r.lsl_mm, "var(--bad)", "1 3", "LSL") + hl(r.ucl_mm, "var(--ink-2)", "5 4", "UCL") + hl(r.lcl_mm, "var(--ink-2)", "5 4", "LCL") + hl(r.mean_deviation_mm, "var(--grid)", "", "x̄");
  [-0.1, 0, 0.1].forEach((v) => (g += `<text x="${L - 6}" y="${y(v) + 4}" text-anchor="end">${v > 0 ? "+" : ""}${v.toFixed(2)}</text>`));
  for (let h = 0; h <= 24; h += 6) g += `<text x="${L + (h / 24) * (W - L - R)}" y="${H - 6}" text-anchor="middle">${new Date(f0 + h * 3600e3).toISOString().slice(11, 16)}</text>`;
  g += `<polyline class="draw slow" pathLength="1" fill="none" stroke="var(--ink-3)" stroke-width="1.25" points="${r.points.map((p) => `${x(p.at)},${y(p.deviation_mm)}`).join(" ")}"/>`;
  r.points.forEach((p, i) => {
    g += bad.has(p.at)
      ? `<circle class="halo" cx="${x(p.at)}" cy="${y(p.deviation_mm)}" r="5.5" fill="none" stroke="var(--bad)" stroke-width="2"/><circle class="sp pop" style="--d:${Math.round((1400 * i) / r.points.length)}ms" data-i="${i}" cx="${x(p.at)}" cy="${y(p.deviation_mm)}" r="5.5" fill="var(--bad)" stroke="var(--surface)" stroke-width="2"/>`
      : `<circle class="sp pop" style="--d:${Math.round((1400 * i) / r.points.length)}ms" data-i="${i}" cx="${x(p.at)}" cy="${y(p.deviation_mm)}" r="3" fill="var(--ink-2)"/>`;
  });
  $("spc").innerHTML = `<svg viewBox="0 0 ${W} ${H}" role="img" aria-label="Outer diameter control chart">${g}</svg>`;
  $("spc").querySelectorAll(".sp").forEach((el) => {
    const p = r.points[+el.dataset.i];
    el.addEventListener("mousemove", (e) => showTip(e, `<b>${t(p.at).slice(11)} UTC</b> · ${esc(p.order_code)}<br>Ø ${p.value_mm} mm (nominal ${p.nominal_mm})<br>deviation ${p.deviation_mm > 0 ? "+" : ""}${p.deviation_mm} mm`));
    el.addEventListener("mouseleave", hideTip);
  });
  const badge = $("spc-badge");
  badge.className = "badge " + (r.in_control ? "ok" : "alarm");
  badge.textContent = (r.in_control ? "In control" : `Out of control · ${r.violations.length} alarm${r.violations.length > 1 ? "s" : ""}`) + ` · Cpk ${r.cpk ?? "–"}`;
  const last = r.violations.at(-1);
  const stat = (k, v, cls = "") => `<div class="kv ${cls}"><span>${k}</span><b>${v}</b></div>`;
  $("spc-stats").innerHTML = stat("Samples", counter(r.samples)) + stat("σ", `${r.sigma_mm} mm`) + stat("Cpk", r.cpk ?? "–", r.cpk != null && r.cpk < 1.33 ? "warn" : "") + stat("Out of spec", r.out_of_spec, r.out_of_spec ? "warn" : "");
  $("spc-notes").innerHTML = last
    ? `<span class="dot bad"></span>Latest alarm ${t(last.at).slice(11)} UTC: ${esc(last.description.toLowerCase())}, ${last.deviation_mm > 0 ? "+" : ""}${last.deviation_mm} mm. Spec is ±${r.usl_mm} mm, so the tubes are still good, but the process is drifting.`
    : `<span class="dot ok"></span>No alarms. Spec is ±${r.usl_mm} mm.`;
}

// ---------- genealogy ----------
async function renderTrace(q) {
  q = (q || "").trim().toUpperCase();
  $("trace-q").value = q;
  const key = /^C-\d+$/.test(q) ? "coil_id" : /^PO-\d{4}-\d{8}-[ABC]$/.test(q) ? "lot_code" : "order_code";
  const res = await fetch(`/api/trace?${key}=${enc(q)}`, DASH);
  const r = await res.json();
  if (!res.ok) { $("trace").innerHTML = `<p class="err">${esc(r.error_code)}: ${esc(r.message)}${r.hint ? " " + esc(r.hint) : ""}</p>`; return; }
  const coilNode = (c, extra = "", focus = false) => `<button type="button" class="node ${focus ? "focus" : ""}" data-q="${esc(c.coil_id)}"><div class="top"><b>${esc(c.coil_id)}</b><span class="sub">${extra}</span></div><div class="sub">${esc(c.heat_number)} · ${esc(c.supplier)}</div></button>`;
  const lotNode = (l, focus = false) => `<button type="button" class="node ${focus ? "focus" : ""} ${l.on_hold ? "held" : ""}" data-q="${esc(l.lot_code)}"><b>${esc(l.lot_code)}</b><div class="sub">${l.good_qty.toLocaleString("en-US")} good · ${l.scrap_qty} scrap${l.on_hold ? ` <span class="badge alarm">on hold</span>` : ""}</div></button>`;
  const orderNode = (o, sub, focus = false) => `<button type="button" class="node ${focus ? "focus" : ""}" data-q="${esc(o)}"><b>${esc(o)}</b><div class="sub">${esc(sub ?? "")}</div></button>`;
  const cap = (arr, n, fn) => arr.slice(0, n).map(fn).join("") + (arr.length > n ? `<div class="more">+ ${arr.length - n} more</div>` : "");
  let coils, orders, lots;
  if (key === "order_code") {
    coils = cap(r.coils, 4, (c) => coilNode(c.coil, `${Math.round(c.meters_used).toLocaleString("en-US")} m`));
    orders = orderNode(r.order_code, `${r.product} · ${r.status} · ${r.heats.length} heats`, true);
    lots = cap(r.lots, 5, (l) => lotNode(l));
  } else if (key === "coil_id") {
    coils = coilNode(r.coil, `${Math.round(r.meters_used).toLocaleString("en-US")} / ${r.coil.length_m} m`, true) +
      (r.other_coils_same_heat.length ? `<div class="more">same heat: ${r.other_coils_same_heat.map(esc).join(", ")}</div>` : "");
    orders = r.used_in.map((u) => orderNode(u.order_code, `${Math.round(u.meters_used).toLocaleString("en-US")} m · ${t(u.start).slice(5)}`)).join("");
    lots = cap(r.affected_lots, 5, (l) => lotNode(l));
  } else {
    coils = cap(r.coils, 4, (c) => coilNode(c.coil, `${Math.round(c.meters_used_by_order).toLocaleString("en-US")} m`)) + (r.note ? `<div class="more">${esc(r.note)}</div>` : "");
    orders = orderNode(r.order_code, "");
    lots = lotNode(r, true) + `<div class="more">Ø samples ${r.od_measurements.samples} · max |dev| ${r.od_measurements.max_abs_deviation_mm ?? "–"} mm · ${r.od_measurements.out_of_spec} out of spec</div>`;
  }
  $("trace").innerHTML = `<div class="flow3"><div><div class="col-title">Coils</div>${coils}</div><div class="arrow">→</div><div><div class="col-title">Order</div>${orders}</div><div class="arrow">→</div><div><div class="col-title">Tube lots</div>${lots}</div></div>`;
  $("trace").querySelectorAll("button.node").forEach((b) => b.addEventListener("click", () => renderTrace(b.dataset.q)));
}

// ---------- shift handover ----------
let shiftSel;
async function renderShift() {
  const nowStart = Date.parse(clock.now) - ((new Date(clock.now).getUTCHours() + 2) % 8) * 3600e3 - new Date(clock.now).getUTCMinutes() * 60e3;
  const opts = [0, 1, 2, 3].map((i) => {
    const st = new Date(nowStart - i * 8 * 3600e3), h = st.getUTCHours();
    return { date: st.toISOString().slice(0, 10), shift: h === 6 ? "A" : h === 14 ? "B" : "C", label: `${st.toISOString().slice(5, 10)} ${h === 6 ? "A" : h === 14 ? "B" : "C"}${i === 0 ? " (now)" : ""}` };
  });
  shiftSel ??= opts[1];
  const r = await get(`/api/shift-report?date=${shiftSel.date}&shift=${shiftSel.shift}`);
  $("shift-period").textContent = `shift ${r.shift}: ${t(r.period.from).slice(5)}–${t(r.period.to).slice(11)} UTC${r.in_progress ? " · in progress" : ""}`;
  $("shift-filter").innerHTML = opts.map((o, i) => `<button type="button" data-i="${i}" aria-pressed="${o.date === shiftSel.date && o.shift === shiftSel.shift}">${o.label}</button>`).join("");
  $("shift-filter").querySelectorAll("button").forEach((b) => b.addEventListener("click", () => { shiftSel = opts[+b.dataset.i]; renderShift(); }));
  const cards = ORDER.map((code) => {
    const m = r.machines.find((x) => x.machine_code === code), top = m.top_causes[0];
    return `<div class="sr"><div class="head"><span class="sw"></span>${LABEL[code]}</div>
      <div class="oee">${pct(m.oee.oee)}</div>
      <ul><li><b>${m.stops}</b> stops · <b>${m.oee.unplanned_downtime_minutes}</b> min unplanned</li>
      <li>${m.unclassified_stops ? `<b class="w">${m.unclassified_stops}</b> without a reason` : "all stops classified"}</li>
      <li>top cause: <b>${top ? `${esc(top.reason_code)}</b> (${top.minutes} min)` : "none</b>"}</li>
      <li><b>${m.oee.good_qty.toLocaleString("en-US")}</b> good · <b>${m.oee.scrap_qty}</b> scrap</li></ul></div>`;
  }).join("");
  const q = r.quality.violations;
  $("shift-report").innerHTML = `<div class="shift-grid">${cards}<div class="sr"><div class="head">Lots and quality</div>
    <ul>${r.lots.map((l) => `<li><b>${esc(l.lot_code)}</b>${l.on_hold ? ` <span class="badge alarm">on hold</span>` : ""} · ${l.good_qty.toLocaleString("en-US")} good · ${l.scrap_qty} scrap</li>`).join("") || "<li>no lots</li>"}</ul>
    <ul><li>${q.length ? `<b class="a">${q.length} SPC alarm${q.length > 1 ? "s" : ""}</b> on Ø: ${esc(q.at(-1).description.toLowerCase())}` : "Ø in control during the shift"}</li></ul></div></div>`;
}

// ---------- queue ----------
async function renderQueue() {
  const r = await get("/api/orders?status=queue&limit=6");
  setHtml($("queue"), r.orders.filter((o) => o.status !== "IN_PROGRESS").map((o) => `<li>
    <span class="pos">${o.queue_position}</span>
    <div><span class="po">${esc(o.order_code)}</span> <span class="status-chip">${esc(o.status)}</span><div class="prod">${esc(o.product)} · ${o.quantity_planned.toLocaleString("en-US")} tubes</div></div>
    <span class="prio p${o.priority}" title="Priority, 1 = highest">P${o.priority}</span>
    <span class="due ${o.late ? "late" : ""}">due ${t(o.due_at).slice(5)}</span></li>`).join(""));
}

// ---------- approvals ----------
function diff(before, after) {
  const show = (v) => (v == null ? "empty" : typeof v === "string" && /^\d{4}-\d\d-\d\dT/.test(v) ? t(v) + " UTC" : String(v));
  const keys = [...new Set([...Object.keys(before), ...Object.keys(after)])];
  const changed = keys.filter((k) => JSON.stringify(before[k]) !== JSON.stringify(after[k]));
  const same = keys.filter((k) => !changed.includes(k) && ["machine_code", "event_id", "order_code", "status"].includes(k));
  return `<div class="diff">${changed.map((k) => `<div class="diff-row"><span class="k">${esc(k)}</span><span><span class="from">${esc(show(before[k]))}</span><span class="to">${esc(show(after[k]))}</span></span></div>`).join("")}
    ${same.map((k) => `<div class="diff-row same"><span class="k">${esc(k)}</span><span class="v">${esc(show(after[k]))}</span></div>`).join("")}</div>`;
}
const TITLE = {
  SET_DOWNTIME_REASON: (id) => `Set the reason of stop #${esc(id)}`,
  SET_ORDER_PRIORITY: (id) => `Change the priority of ${esc(id)}`,
  PLACE_LOT_HOLD: (id) => `Put lot ${esc(id)} on quality hold`,
};
async function renderPending() {
  const r = await get("/api/changes?status=pending");
  pendingCount = r.changes.length;
  $("pending-count").textContent = r.changes.length;
  $("pending-count").classList.toggle("has", r.changes.length > 0);
  const changed = setHtml($("pending"), r.changes.length ? r.changes.map((c) => `<div class="change" data-id="${esc(c.change_id)}">
      <div class="ttl">${TITLE[c.type]?.(c.target_id) ?? esc(c.type)}${/alarm-agent/.test(c.requested_by) ? ` <span class="badge alarm">Raised by the alarm agent</span>` : ""}</div>
      <div class="meta">Proposed by ${esc(c.requested_by)} · ${t(c.requested_at).slice(11)} UTC · expires ${t(c.expires_at).slice(11)} UTC</div>
      ${diff(c.before, c.after)}
      <div class="actions"><button class="btn approve approve-btn" type="button">Approve</button><button class="btn reject reject-btn" type="button">Reject</button></div>
      <div class="err" hidden></div></div>`).join("") : `<p class="empty">Nothing waiting. When the AI proposes a change, it appears here.</p>`);
  if (!changed) return;
  $("pending").querySelectorAll(".change").forEach((el) => {
    el.querySelector(".approve-btn").addEventListener("click", () => decide(el, "approve"));
    el.querySelector(".reject-btn").addEventListener("click", () => decide(el, "reject"));
  });
}
async function decide(el, action) {
  const key = $("appr-key").value.trim(), err = el.querySelector(".err");
  if (!key) { err.hidden = false; err.textContent = "Enter the approver key first."; return; }
  try { sessionStorage.setItem("approverKey", key); } catch {}
  const res = await fetch(`/api/changes/${el.dataset.id}/${action}`, {
    method: "POST", headers: { "Content-Type": "application/json", "X-Api-Key": key, "X-Actor": $("appr-name").value.trim() || "supervisor" },
    body: JSON.stringify({ comment: action === "approve" ? "approved in dashboard" : "rejected in dashboard" }),
  });
  if (!res.ok) { const b = await res.json().catch(() => ({})); err.hidden = false; err.textContent = `${b.error_code || res.status}: ${b.message || ""}`; return; }
  await Promise.all([renderPending(), renderAudit()]);
  renderKpis();
}

// ---------- audit ----------
const ACCENT = { INGEST: "var(--ink-3)", APPROVE_CHANGE: "var(--ink)", REJECT_CHANGE: "var(--ink-3)", PLACE_LOT_HOLD: "var(--bad)" };
const ACTION = { INGEST: "Plant history loaded", APPROVE_CHANGE: "Change approved", REJECT_CHANGE: "Change rejected", SET_DOWNTIME_REASON: "Stop reason set", SET_ORDER_PRIORITY: "Order priority changed", PLACE_LOT_HOLD: "Lot put on quality hold" };
function changes(before, after) {
  const v = (x) => (x == null ? "empty" : typeof x === "object" ? JSON.stringify(x) : String(x));
  return [...new Set([...Object.keys(before || {}), ...Object.keys(after || {})])]
    .filter((k) => JSON.stringify(before?.[k]) !== JSON.stringify(after?.[k]))
    .map((k) => `${esc(k)}: ${esc(v(before?.[k]))} → <b>${esc(v(after?.[k]))}</b>`).join("<br>");
}
async function renderAudit() {
  const r = await get("/api/audit?limit=6");
  const key = (a) => `${a.at}|${a.action}|${a.entity_id}`;
  const fresh = (a) => auditSeen && !auditSeen.has(key(a)); // new since the last poll: flash it once
  const html = r.entries.map((a) => `<li class="${fresh(a) ? "fresh" : ""}" style="--ac:${ACCENT[a.action] ?? "var(--ink-2)"}">
    <div class="t">${t(a.at)} UTC</div>
    <div class="what">${esc(ACTION[a.action] ?? a.action)} <span class="muted small">· ${esc(a.entity_type)} ${esc(a.entity_id.length > 12 ? a.entity_id.slice(0, 8) + "…" : a.entity_id)}</span> <span class="muted small">(${esc(a.action)})</span></div>
    <div class="who">by ${esc(a.actor)}${a.approved_by ? ` · approved by ${esc(a.approved_by)}` : ""}</div>
    <div class="chg">${changes(a.before, a.after)}</div></li>`).join("") || `<p class="empty">No entries yet.</p>`;
  if (!auditSeen || r.entries.some(fresh)) setHtml($("audit"), html);
  auditSeen = new Set(r.entries.map(key));
}
let auditSeen;

// ---------- KPI strip: the six numbers a supervisor checks first ----------
function renderKpis() {
  if (!lineState) return;
  const { s, today, order } = lineState;
  const running = s.machines.filter((m) => m.state === "RUNNING").length;
  const unclassified = s.machines.filter((m) => m.state === "STOPPED" && m.open_downtime && !m.open_downtime.reason_code);
  const oees = ORDER.map((c) => ({ c, v: today.machines.find((x) => x.machine_code === c).total.oee }));
  const worst = oees.reduce((a, b) => ((b.v ?? 1) < (a.v ?? 1) ? b : a));
  const cut = today.machines.find((x) => x.machine_code === "CUT-01").total;
  const spcAlarm = spcState && !spcState.in_control;
  const alarms = unclassified.length + (spcAlarm ? 1 : 0);
  const alarmText = [...unclassified.map((m) => `stop #${m.open_downtime.event_id} no reason`), spcAlarm ? "SPC Ø" : ""].filter(Boolean).join(" · ") || "none active";
  const p = order ? Math.min(1, order.quantity_good_cut / order.quantity_planned) : 0;
  $("flag-quality").hidden = !spcAlarm;
  $("flag-approvals").hidden = pendingCount === 0;
  $("flag-approvals").textContent = pendingCount;
  const first = !kpiPrev;
  const val = (v, dec = 0, suf = "") => (first ? counter(v, dec, suf) : num(v, dec) + suf);
  const tiles = [
    ["running", "line", "Machines running", `${val(running)}<small>/ 3</small>`, running === 3 ? "all running" : `${3 - running} stopped`, running < 3 ? "warn" : ""],
    ["oee", "performance", "OEE today", val(Math.round((worst.v ?? 0) * 100), 0, "%"), `lowest station · ${LABEL[worst.c]}`, ""],
    ["good", "performance", "Good tubes today", val(cut.good_qty), `${cut.scrap_qty} scrap at the saw`, ""],
    ["order", "line", "Order on the line", order ? esc(order.order_code) : "–", order ? `${Math.round(p * 100)}% · due ${t(order.due_at).slice(5)}${order.late ? " · late" : ""}` : "no order", order?.late ? "warn" : "",
      `<span class="bar-mini"><div style="width:${(p * 100).toFixed(1)}%"></div></span>`],
    ["alarms", spcAlarm ? "quality" : "line", "Active alarms", val(alarms), alarmText, alarms ? "bad" : ""],
    ["pending", "approvals", "Waiting for approval", val(pendingCount), pendingCount ? "proposed, not applied" : "nothing waiting", pendingCount ? "warn" : ""],
  ];
  // A KPI whose value changed since the last poll flashes once, so a new alarm or proposal is noticed.
  const sig = Object.fromEntries(tiles.map(([key, , , v, sub, cls]) => [key, v.replace(/<[^>]+>/g, "") + "|" + sub + "|" + cls]));
  const changed = first ? [] : tiles.map((x) => x[0]).filter((key) => sig[key] !== kpiPrev[key]);
  if (!first && changed.length === 0) return;
  kpiPrev = sig;
  $("kpis").innerHTML = tiles.map(([key, go, k, v, sub, cls, extra = ""], i) =>
    `<button type="button" class="kpi ${cls} ${first ? "intro" : ""} ${changed.includes(key) ? "bump" : ""}" style="--d:${i * 70}ms" data-key="${key}" data-go="${go}"><span class="k">${k}</span><span class="v">${v}</span>${extra}<span class="s">${sub}</span></button>`).join("");
  animateCounts($("kpis"));
  $("kpis").querySelectorAll(".kpi").forEach((b) => b.addEventListener("click", () => showTab(b.dataset.go)));
}

// ---------- tabs and theme ----------
const TABS = ["line", "performance", "quality", "approvals"];
function showTab(name, push = true) {
  if (!TABS.includes(name)) name = "line";
  document.querySelectorAll(".tabs [role=tab]").forEach((b) => b.setAttribute("aria-selected", String(b.dataset.tab === name)));
  document.querySelectorAll(".tabpanel").forEach((p) => (p.hidden = p.dataset.tab !== name));
  if (push && location.hash !== "#" + name) history.replaceState(null, "", "#" + name);
  moveTabIndicator();
  animateCounts($("tab-" + name));
}
// A pill slides under the selected tab.
function moveTabIndicator() {
  const sel = document.querySelector(".tabs [aria-selected=true]"), ind = $("tab-ind");
  if (!sel || !ind) return;
  ind.style.width = sel.offsetWidth + "px";
  ind.style.transform = `translateX(${sel.offsetLeft - 3}px)`;
}
addEventListener("resize", moveTabIndicator);
document.querySelectorAll(".tabs [role=tab]").forEach((b) => b.addEventListener("click", () => showTab(b.dataset.tab)));
document.querySelector(".tabs").addEventListener("keydown", (e) => {
  if (e.key !== "ArrowRight" && e.key !== "ArrowLeft") return;
  const cur = TABS.indexOf(document.querySelector(".tabs [aria-selected=true]").dataset.tab);
  const next = TABS[(cur + (e.key === "ArrowRight" ? 1 : TABS.length - 1)) % TABS.length];
  showTab(next); document.querySelector(`.tabs [data-tab=${next}]`).focus();
});
addEventListener("hashchange", () => showTab(location.hash.slice(1), false));
$("theme").addEventListener("click", () => {
  const cur = document.documentElement.dataset.theme || (matchMedia("(prefers-color-scheme: light)").matches ? "light" : "dark");
  const next = cur === "light" ? "dark" : "light";
  document.documentElement.dataset.theme = next;
  try { localStorage.setItem("theme", next); } catch {}
});
showTab(location.hash.slice(1), false);

// ---------- operator assistant (chat) ----------
// The chat goes to /api/copilot/chat: with an AI key on the server, Claude answers through the MCP tools and the plant
// procedures and can only propose changes; without one, the same box searches the procedures. The tour below needs no AI.
const chat = [];
let cpReady = false;
function openCopilot(open = true) {
  const el = $("copilot");
  el.classList.toggle("open", open);
  el.setAttribute("aria-hidden", String(!open));
  $("copilot-open").setAttribute("aria-expanded", String(open));
  if (open) { initCopilot(); setTimeout(() => $("cp-q").focus(), 250); }
}
async function initCopilot() {
  if (cpReady) return;
  cpReady = true;
  const st = await get("/api/copilot/status").catch(() => ({ ai: false, message: "The assistant is not reachable." }));
  $("cp-mode").textContent = st.ai ? `AI on · ${st.model}` : "Search only · no AI key";
  $("cp-mode").classList.toggle("on", !!st.ai);
  addMsg("assistant", { answer: `Hi! I can explain this screen and the plant procedures${st.ai ? ", and look things up in the MES for you. I can propose a change, but only a supervisor can approve it." : ". " + st.message}`, citations: [], tools_used: [], proposals: [] }, true);
  $("cp-chips").innerHTML = [["tour", "Show me around"], ["ask", "Why is the welder stopped?"], ["ask", "How do I read the SPC chart?"], ["ask", "The impeder is overheating, what do I do?"]]
    .map(([k, t]) => `<button type="button" class="chip ${k === "tour" ? "tour" : ""}" data-k="${k}">${k === "tour" ? "▶ " : ""}${esc(t)}</button>`).join("");
  $("cp-chips").querySelectorAll(".chip").forEach((b) => b.addEventListener("click", () => (b.dataset.k === "tour" ? startTour() : ask(b.textContent))));
}
function fmt(text) {
  // Escape, then light formatting: **bold**, line breaks, and [SOP-02 §3] refs as buttons that open the cited section.
  return esc(text).replace(/\*\*(.+?)\*\*/g, "<b>$1</b>").replace(/\n/g, "<br>")
    .replace(/\[?(SOP-\d+ §\d+)\]?/g, (_, ref) => `<button type="button" class="ref" data-ref="${ref}">${ref}</button>`);
}
function addMsg(role, r, intro = false) {
  const div = document.createElement("div");
  div.className = `msg ${role}`;
  if (role === "user") div.textContent = r;
  else {
    const cites = (r.citations || []).map((c) => `<details class="cite" data-ref="${esc(c.ref)}"><summary><b>${esc(c.ref)}</b> ${esc(c.heading)} <span class="muted">· ${esc(c.sop_title)}</span></summary><p>${esc(c.text)}</p></details>`).join("");
    const props = (r.proposals || []).map((id) => `<button type="button" class="prop" data-id="${esc(id)}">Proposal ${esc(id.slice(0, 8))}… waits for a supervisor · open Approvals →</button>`).join("");
    const tools = (r.tools_used || []).length && !intro ? `<div class="tools">Looked at: ${r.tools_used.map(esc).join(", ")}</div>` : "";
    div.innerHTML = `<div class="txt">${fmt(r.answer || "")}</div>${r.error ? `<div class="err">${esc(r.error)}</div>` : ""}${cites ? `<div class="cites">${cites}</div>` : ""}${props}${tools}`;
    div.querySelectorAll(".ref").forEach((b) => b.addEventListener("click", () => { const d = div.querySelector(`details[data-ref="${b.dataset.ref}"]`); if (d) { d.open = true; d.scrollIntoView({ block: "nearest", behavior: "smooth" }); } }));
    div.querySelectorAll(".prop").forEach((b) => b.addEventListener("click", () => { showTab("approvals"); if (innerWidth < 900) openCopilot(false); }));
  }
  $("cp-log").appendChild(div);
  $("cp-log").scrollTop = $("cp-log").scrollHeight;
  return div;
}
async function ask(q) {
  q = q.trim();
  if (!q) return;
  $("cp-q").value = "";
  addMsg("user", q);
  chat.push({ role: "user", text: q.slice(0, 600) });
  const wait = addMsg("assistant", { answer: "…" });
  wait.classList.add("thinking");
  try {
    const res = await fetch("/api/copilot/chat", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ messages: chat.slice(-12) }) });
    const r = await res.json();
    wait.remove();
    if (!res.ok) { addMsg("assistant", { answer: r.message || "Something went wrong.", error: r.error_code }); chat.pop(); return; }
    addMsg("assistant", r);
    if (r.answer) chat.push({ role: "assistant", text: r.answer.slice(0, 600) });
    if (r.proposals?.length) { await renderPending(); renderKpis(); }
  } catch (e) { wait.remove(); addMsg("assistant", { answer: "The assistant is not reachable.", error: String(e.message || e) }); chat.pop(); }
}
$("copilot-open").addEventListener("click", () => openCopilot(!$("copilot").classList.contains("open")));
$("copilot-close").addEventListener("click", () => openCopilot(false));
$("cp-form").addEventListener("submit", (e) => { e.preventDefault(); ask($("cp-q").value); });

// ---------- guided tour (no AI, works offline) ----------
const TOUR = [
  { tab: "line", sel: ".kpis", title: "Start with these six numbers", text: "Grey means normal. Amber needs attention, red means act now. Click a number to open the tab it belongs to." },
  { tab: "line", sel: "section.hero", title: "The production line", text: "The three machines in line order: state, OEE today and the last hour. An amber card is a stop nobody explained yet: classify it (SOP-04)." },
  { tab: "line", sel: "#gantt", up: "section", title: "The last 24 hours", text: "Each row is a machine. Grey is production (the shade changes with the order), red is a stop, amber a stop without a reason, hatched is planned maintenance. Hover a bar for details." },
  { tab: "performance", sel: "#machines", title: "Yesterday's OEE", text: "OEE = availability × performance × quality. The badge compares with the day before; the line shows the last 14 days." },
  { tab: "performance", sel: "#pareto", up: "section", title: "Where the time went", text: "Unplanned stop causes, biggest first. Fix the top bar and you win the most minutes." },
  { tab: "quality", sel: "#spc", up: "section", title: "Is the process stable?", text: "Outer diameter against its control limits (dashed) and spec (dotted). A red point is an SPC alarm: the process changed, even if the tubes are still good (SOP-03)." },
  { tab: "quality", sel: "#trace", up: "section", title: "Genealogy", text: "Type an order, coil or lot to see which steel coils went into which tubes. Click any box to follow it." },
  { tab: "approvals", sel: "#approvals", title: "Nothing changes without a person", text: "The AI can only propose. A supervisor approves here with a key the AI never has (SOP-06)." },
  { tab: "approvals", sel: "#audit", up: "section", title: "Audit log", text: "Every change: who proposed it, who approved it, and the values before and after." },
  { tab: null, sel: "#copilot-open", title: "Ask the assistant", text: "Questions about this screen, the procedures or the line go here. You can restart this tour from it." },
];
let tourAt = -1;
function tourTarget(step) { const el = document.querySelector(step.sel); return step.up ? el.closest(step.up) ?? el : el; }
function startTour() { openCopilot(false); tourAt = 0; $("tour-hole").hidden = false; $("tour-pop").hidden = false; document.body.classList.add("touring"); showStep(); }
function endTour() { tourAt = -1; $("tour-hole").hidden = true; $("tour-pop").hidden = true; document.body.classList.remove("touring"); }
async function showStep() {
  const step = TOUR[tourAt];
  if (step.tab) showTab(step.tab);
  const el = tourTarget(step);
  el.scrollIntoView({ block: "center", behavior: REDUCED ? "auto" : "smooth" });
  $("tour-pop").innerHTML = `<div class="tp-count">${tourAt + 1} / ${TOUR.length}</div><div class="tp-title">${esc(step.title)}</div><p>${esc(step.text)}</p>
    <div class="tp-actions"><button type="button" class="btn reject" data-a="end">Close</button><span></span>
      ${tourAt > 0 ? `<button type="button" class="btn reject" data-a="back">Back</button>` : ""}
      <button type="button" class="btn approve" data-a="next">${tourAt === TOUR.length - 1 ? "Done" : "Next"}</button></div>`;
  $("tour-pop").querySelectorAll("button").forEach((b) => b.addEventListener("click", () => tourGo(b.dataset.a)));
  await new Promise((r) => setTimeout(r, REDUCED ? 30 : 420)); // let the scroll settle
  placeTour();
  $("tour-pop").querySelector("[data-a=next]").focus({ preventScroll: true });
}
function tourGo(a) {
  if (a === "end" || (a === "next" && tourAt === TOUR.length - 1)) return endTour();
  tourAt += a === "back" ? -1 : 1;
  showStep();
}
function placeTour() {
  if (tourAt < 0) return;
  const r = tourTarget(TOUR[tourAt]).getBoundingClientRect(), pad = 8, hole = $("tour-hole"), pop = $("tour-pop");
  const hl = Math.max(3, r.left - pad), hr = Math.min(innerWidth - 3, r.right + pad); // keep the ring on screen
  Object.assign(hole.style, { left: `${hl}px`, top: `${r.top - pad}px`, width: `${hr - hl}px`, height: `${r.height + 2 * pad}px` });
  const pw = pop.offsetWidth, ph = pop.offsetHeight, gap = 16;
  let top = r.bottom + pad + gap;
  if (top + ph > innerHeight - 12) top = r.top - pad - gap - ph;          // above if no room below
  if (top < 12) top = Math.max(12, Math.min(innerHeight - ph - 12, r.top + 16)); // inside the target if neither fits
  const left = Math.min(innerWidth - pw - 12, Math.max(12, r.left + r.width / 2 - pw / 2));
  Object.assign(pop.style, { left: `${left}px`, top: `${top}px` });
}
addEventListener("resize", placeTour);
addEventListener("scroll", placeTour, { passive: true });
addEventListener("keydown", (e) => {
  if (tourAt >= 0 && e.key === "Escape") endTour();
  else if (tourAt >= 0 && e.key === "ArrowRight") tourGo("next");
  else if (tourAt >= 0 && e.key === "ArrowLeft" && tourAt > 0) tourGo("back");
  else if (e.key === "Escape" && $("copilot").classList.contains("open")) openCopilot(false);
});
window.startTour = startTour;

async function boot() {
  try { clock = await get("/api/clock"); }
  catch {
    document.querySelector("main").innerHTML = `<p class="empty">The MES has no data yet. The simulator loads it a few seconds after start-up; this page retries.</p>`;
    setTimeout(() => location.reload(), 3000);
    return;
  }
  $("clock").textContent = t(clock.now) + " UTC";
  $("shift").textContent = `Shift ${clock.current_shift}`;
  $("seed").textContent = clock.seed;
  try { $("appr-key").value = sessionStorage.getItem("approverKey") || ""; } catch {}
  const current = (await get("/api/orders?status=in_progress&limit=1")).orders[0];
  await Promise.all([renderLine(), renderGantt(), renderTiles(), renderLosses(), renderPareto(), renderHeat(), renderSpc(), renderTrace(current?.order_code ?? "PO-0001"), renderShift(), renderQueue(), renderPending(), renderAudit()]);
  if (spcState && !spcState.in_control) $("line-summary").textContent += " · outer diameter out of control";
  renderKpis();
  animateCounts();
  moveTabIndicator();
  $("trace-form").addEventListener("submit", (e) => { e.preventDefault(); renderTrace($("trace-q").value); });
  await window.initPlant?.();
  document.body.dataset.ready = "true";
  setInterval(async () => {
    await Promise.all([renderPending(), renderAudit(), renderLine(), renderQueue()]);
    if (spcState && !spcState.in_control && !$("line-summary").textContent.includes("diameter")) $("line-summary").textContent += " · outer diameter out of control";
    renderKpis();
    window.refreshPlant?.();
  }, 4000);
}
boot();
