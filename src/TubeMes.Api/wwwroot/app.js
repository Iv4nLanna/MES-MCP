// Dashboard for the fictional MES. Read-only except the approval buttons, which need the approver key.
"use strict";
const ORDER = ["FORM-01", "WELD-01", "CUT-01"];
const COLOR = { "FORM-01": "var(--s-form)", "WELD-01": "var(--s-weld)", "CUT-01": "var(--s-cut)" };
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
const get = async (url) => { const r = await fetch(url); if (!r.ok) throw new Error(`${url}: ${r.status}`); return r.json(); };
const isoZ = (ms) => new Date(ms).toISOString().replace(".000Z", "Z");
let clock, paretoMachine = "";

const tip = $("tooltip");
function showTip(e, html) { tip.innerHTML = html; tip.hidden = false; tip.style.left = Math.min(e.clientX + 14, innerWidth - 270) + "px"; tip.style.top = e.clientY + 14 + "px"; }
function hideTip() { tip.hidden = true; }

function ring(value, color) {
  const r = 32, c = 2 * Math.PI * r, v = value ?? 0;
  return `<svg class="ring" viewBox="0 0 84 84" role="img" aria-label="OEE today ${pct(value)}">
    <circle class="track" cx="42" cy="42" r="${r}" fill="none" stroke-width="7"/>
    <circle cx="42" cy="42" r="${r}" fill="none" stroke="${color}" stroke-width="7" stroke-linecap="round"
      stroke-dasharray="${(c * v).toFixed(1)} ${c.toFixed(1)}" transform="rotate(-90 42 42)"/>
    <text class="val" x="42" y="44" text-anchor="middle">${value == null ? "–" : Math.round(v * 100) + "%"}</text>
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
    return `<article class="station ${stopped ? "stopped" : "running"}" style="--mc:${COLOR[code]}" data-code="${code}">
      <div class="st-top"><div class="st-icon">${ICON[code]}</div>
        <div><div class="st-name">${LABEL[code]}</div><div class="st-sub">${esc(code)} · ${esc(m.machine_name)}</div></div>
        <span class="pill ${stopped ? "stop" : "run"}"><span class="dot"></span>${stopped ? "Stopped" : "Running"}</span></div>
      <div class="st-body">${ring(o.oee, COLOR[code])}
        <div class="facts">
          <div><span>${stopped ? "Stopped for" : "Running for"}</span><b>${Math.round(m.minutes_in_state)} min</b></div>
          <div><span>Last hour</span><b>${m.last_hour.good_qty.toLocaleString("en-US")} good</b></div>
          <div><span>Scrap</span><b>${m.last_hour.scrap_qty} tubes</b></div>
        </div></div>${alert}</article>`;
  });
  const belt = (i) => `<div class="belt ${s.machines.find((x) => x.machine_code === ORDER[i]).state === "STOPPED" ? "halt" : ""}" aria-hidden="true"></div>`;
  $("line").innerHTML = `<div class="endcap">${COIL}Steel coil</div>${stations[0]}${belt(0)}${stations[1]}${belt(1)}${stations[2]}<div class="endcap">${TUBES}Tubes</div>`;

  const stoppedList = s.machines.filter((m) => m.state === "STOPPED");
  const unclassified = stoppedList.filter((m) => m.open_downtime && !m.open_downtime.reason_code).length;
  $("line-summary").textContent = stoppedList.length === 0 ? "All three machines are running."
    : `${stoppedList.length} of 3 machines stopped` + (unclassified ? ` · ${unclassified} stop without a reason` : "");

  const o = orders.orders[0];
  if (o) {
    const p = Math.min(1, o.quantity_good_cut / o.quantity_planned);
    $("current-order").innerHTML = `<div><div class="muted small">On the line</div><div class="po">${esc(o.order_code)}</div></div>
      <div><div class="meta">${esc(o.product)} · Ø${o.outer_diameter_mm} × ${o.wall_thickness_mm} mm · ${o.length_m} m</div>
        <div class="progress" role="progressbar" aria-valuenow="${Math.round(p * 100)}" aria-valuemin="0" aria-valuemax="100"><div style="width:${(p * 100).toFixed(1)}%"></div></div>
        <div class="meta">${o.quantity_good_cut.toLocaleString("en-US")} of ${o.quantity_planned.toLocaleString("en-US")} tubes cut · ${Math.round(p * 100)}%</div></div>
      <div class="small ${o.late ? "late" : "muted"}">Due ${t(o.due_at).slice(5)} UTC${o.late ? " · late" : ""}</div>`;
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
    return `<article class="tile" style="--mc:${COLOR[code]}" data-code="${code}">
      <div class="tile-top"><span class="sw"></span>${LABEL[code]} <span class="muted small">${code}</span>
        <span class="delta ${diff < 0 ? "down" : "up"}">${diff < 0 ? "▼" : "▲"} ${Math.abs(diff).toFixed(1)} pts</span></div>
      <div class="big">${pct(o.oee)}<small>OEE</small></div>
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
      <polyline fill="none" stroke="${COLOR[code]}" stroke-width="2" stroke-linejoin="round" vector-effect="non-scaling-stroke" points="${pts.map((p, i) => `${x(i)},${yy(p.v)}`).join(" ")}"/>
      <circle cx="${x(pts.length - 1)}" cy="${yy(last.v)}" r="3.5" fill="${COLOR[code]}"/>
      <circle class="hov" r="4" fill="var(--surface)" stroke="${COLOR[code]}" stroke-width="2" visibility="hidden"/>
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
      <rect x="${L}" y="${yy + 9}" width="${w}" height="${rowH - 18}" rx="4" fill="${i === 0 ? "var(--s-form)" : "color-mix(in srgb, var(--s-form) 55%, var(--surface))"}"/>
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
  const W = 560, L = 64, T = 16, cw = (W - L) / 24, ch = 44, gap = 8;
  const steps = ["var(--seq-0)", "var(--seq-1)", "var(--seq-2)", "var(--seq-3)", "var(--seq-4)"];
  const color = (v) => (v == null ? "var(--grid)" : steps[Math.max(0, Math.min(4, Math.floor((v - 0.4) / 0.12)))]);
  let g = "";
  [0, 6, 14, 22].forEach((h) => (g += `<text x="${L + h * cw}" y="10">${String(h).padStart(2, "0")}h</text>`));
  [["A", 6, 14], ["B", 14, 22]].forEach(([n, a, b]) => (g += `<rect x="${L + a * cw}" y="${T - 2}" width="${(b - a) * cw}" height="${3 * (ch + gap)}" rx="6" fill="none" stroke="var(--grid)"/>
    <text x="${L + ((a + b) / 2) * cw}" y="${T + 3 * (ch + gap) + 12}" text-anchor="middle">shift ${n}</text>`));
  ORDER.forEach((code, row) => {
    const m = r.machines.find((x) => x.machine_code === code);
    g += `<text class="lbl" x="${L - 10}" y="${T + row * (ch + gap) + ch / 2 + 4}" text-anchor="end">${LABEL[code]}</text>`;
    m.buckets.forEach((b, h) => (g += `<rect class="hc" data-r="${row}" data-h="${h}" x="${L + h * cw + 1.5}" y="${T + row * (ch + gap)}" width="${cw - 3}" height="${ch}" rx="4" fill="${color(b.oee.oee)}"/>`));
  });
  $("heat").innerHTML = `<svg viewBox="0 0 ${W} ${T + 3 * (ch + gap) + 16}" role="img" aria-label="Hourly OEE yesterday">${g}</svg>
    <div class="legend">OEE <i style="background:var(--seq-0)"></i>&lt;52% <i style="background:var(--seq-1)"></i>52–64% <i style="background:var(--seq-2)"></i>64–76% <i style="background:var(--seq-3)"></i>76–88% <i style="background:var(--seq-4)"></i>≥88%</div>`;
  $("heat").querySelectorAll(".hc").forEach((el) => {
    const m = r.machines.find((x) => x.machine_code === ORDER[+el.dataset.r]), b = m.buckets[+el.dataset.h];
    el.addEventListener("mousemove", (e) => showTip(e, `<b>${LABEL[m.machine_code]} · ${esc(b.label.slice(11))}</b><br>OEE ${pct(b.oee.oee)} · A ${pct(b.oee.availability, 0)} · P ${pct(b.oee.performance, 0)} · Q ${pct(b.oee.quality, 0)}<br>${b.oee.unplanned_downtime_minutes} min stopped · ${b.oee.scrap_qty} scrap`));
    el.addEventListener("mouseleave", hideTip);
  });
}

// ---------- queue ----------
async function renderQueue() {
  const r = await get("/api/orders?status=queue&limit=6");
  $("queue").innerHTML = r.orders.filter((o) => o.status !== "IN_PROGRESS").map((o) => `<li>
    <span class="pos">${o.queue_position}</span>
    <div><span class="po">${esc(o.order_code)}</span> <span class="status-chip">${esc(o.status)}</span><div class="prod">${esc(o.product)} · ${o.quantity_planned.toLocaleString("en-US")} tubes</div></div>
    <span class="prio p${o.priority}" title="Priority, 1 = highest">P${o.priority}</span>
    <span class="due ${o.late ? "late" : ""}">due ${t(o.due_at).slice(5)}</span></li>`).join("");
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
async function renderPending() {
  const r = await get("/api/changes?status=pending");
  $("pending-count").textContent = r.changes.length;
  $("pending-count").classList.toggle("has", r.changes.length > 0);
  $("pending").innerHTML = r.changes.length ? r.changes.map((c) => `<div class="change" data-id="${esc(c.change_id)}">
      <div class="ttl">${c.type === "SET_DOWNTIME_REASON" ? `Set the reason of stop #${esc(c.target_id)}` : `Change the priority of ${esc(c.target_id)}`}</div>
      <div class="meta">Proposed by ${esc(c.requested_by)} · ${t(c.requested_at).slice(11)} UTC · expires ${t(c.expires_at).slice(11)} UTC</div>
      ${diff(c.before, c.after)}
      <div class="actions"><button class="btn approve approve-btn" type="button">Approve</button><button class="btn reject reject-btn" type="button">Reject</button></div>
      <div class="err" hidden></div></div>`).join("") : `<p class="empty">Nothing waiting. When the AI proposes a change, it appears here.</p>`;
  $("pending").querySelectorAll(".change").forEach((el) => {
    el.querySelector(".approve-btn").addEventListener("click", () => decide(el, "approve"));
    el.querySelector(".reject-btn").addEventListener("click", () => decide(el, "reject"));
  });
}
async function decide(el, action) {
  const key = $("appr-key").value.trim(), err = el.querySelector(".err");
  if (!key) { err.hidden = false; err.textContent = "Enter the approver key first."; return; }
  sessionStorage.setItem("approverKey", key);
  const res = await fetch(`/api/changes/${el.dataset.id}/${action}`, {
    method: "POST", headers: { "Content-Type": "application/json", "X-Api-Key": key, "X-Actor": $("appr-name").value.trim() || "supervisor" },
    body: JSON.stringify({ comment: action === "approve" ? "approved in dashboard" : "rejected in dashboard" }),
  });
  if (!res.ok) { const b = await res.json().catch(() => ({})); err.hidden = false; err.textContent = `${b.error_code || res.status}: ${b.message || ""}`; return; }
  await Promise.all([renderPending(), renderAudit()]);
}

// ---------- audit ----------
const ACCENT = { INGEST: "var(--ink-3)", APPROVE_CHANGE: "var(--good)", REJECT_CHANGE: "var(--bad)" };
const ACTION = { INGEST: "Plant history loaded", APPROVE_CHANGE: "Change approved", REJECT_CHANGE: "Change rejected", SET_DOWNTIME_REASON: "Stop reason set", SET_ORDER_PRIORITY: "Order priority changed" };
function changes(before, after) {
  const v = (x) => (x == null ? "empty" : typeof x === "object" ? JSON.stringify(x) : String(x));
  return [...new Set([...Object.keys(before || {}), ...Object.keys(after || {})])]
    .filter((k) => JSON.stringify(before?.[k]) !== JSON.stringify(after?.[k]))
    .map((k) => `${esc(k)}: ${esc(v(before?.[k]))} → <b>${esc(v(after?.[k]))}</b>`).join("<br>");
}
async function renderAudit() {
  const r = await get("/api/audit?limit=6");
  $("audit").innerHTML = r.entries.map((a) => `<li style="--ac:${ACCENT[a.action] ?? "var(--s-form)"}">
    <div class="t">${t(a.at)} UTC</div>
    <div class="what">${esc(ACTION[a.action] ?? a.action)} <span class="muted small">· ${esc(a.entity_type)} ${esc(a.entity_id.length > 12 ? a.entity_id.slice(0, 8) + "…" : a.entity_id)}</span> <span class="muted small">(${esc(a.action)})</span></div>
    <div class="who">by ${esc(a.actor)}${a.approved_by ? ` · approved by ${esc(a.approved_by)}` : ""}</div>
    <div class="chg">${changes(a.before, a.after)}</div></li>`).join("") || `<p class="empty">No entries yet.</p>`;
}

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
  $("appr-key").value = sessionStorage.getItem("approverKey") || "";
  await Promise.all([renderLine(), renderTiles(), renderPareto(), renderHeat(), renderQueue(), renderPending(), renderAudit()]);
  document.body.dataset.ready = "true";
  setInterval(() => { renderPending(); renderAudit(); renderLine(); renderQueue(); }, 4000);
}
boot();
