// Dashboard for the fictional MES. Read-only except the approval buttons, which need the approver key.
"use strict";
const COLORS = { "FORM-01": "var(--s-form)", "WELD-01": "var(--s-weld)", "CUT-01": "var(--s-cut)" };
const ORDER = ["FORM-01", "WELD-01", "CUT-01"];
const $ = (id) => document.getElementById(id);
const esc = (v) => String(v ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const pct = (v, d = 1) => (v == null ? "n/a" : (v * 100).toFixed(d) + "%");
const t = (iso) => iso ? iso.replace("T", " ").slice(0, 16) : "-";
const enc = encodeURIComponent;
const get = async (url) => { const r = await fetch(url); if (!r.ok) throw new Error(`${url}: ${r.status}`); return r.json(); };
let clock, paretoMachine = "";

// ---------- tooltip ----------
const tip = $("tooltip");
function showTip(e, html) { tip.innerHTML = html; tip.hidden = false; const x = Math.min(e.clientX + 14, innerWidth - 270); tip.style.left = x + "px"; tip.style.top = (e.clientY + 14) + "px"; }
function hideTip() { tip.hidden = true; }

// ---------- line status ----------
async function renderLine() {
  const s = await get("/api/machines");
  const cards = ORDER.map((code) => {
    const m = s.machines.find((x) => x.machine_code === code);
    const stopped = m.state === "STOPPED";
    const reason = m.open_downtime
      ? (m.open_downtime.reason_code ? esc(m.open_downtime.reason_code) : `<span class="unclassified">⚠ not classified (event ${m.open_downtime.event_id})</span>`)
      : "-";
    return `<article class="machine" style="--mc:${COLORS[code]}">
      <div class="head"><div><div class="code">${esc(code)}</div><div class="name">${esc(m.machine_name)}</div></div>
      <span class="state ${stopped ? "stopped" : "running"}"><span class="dot"></span>${stopped ? "Stopped" : "Running"}</span></div>
      <dl>
        <dt>${stopped ? "Stopped for" : "Running for"}</dt><dd>${Math.round(m.minutes_in_state)} min (since ${t(m.since).slice(11)})</dd>
        <dt>Order</dt><dd>${esc(m.current_order_code)}</dd>
        <dt>Stop reason</dt><dd>${stopped ? reason : "-"}</dd>
        <dt>Last hour</dt><dd>${m.last_hour.good_qty.toLocaleString()} good · ${m.last_hour.scrap_qty} scrap</dd>
      </dl></article>`;
  });
  $("line").innerHTML = cards.join('<div class="flow" aria-hidden="true">➜</div>');
}

// ---------- KPI tiles ----------
async function renderKpis() {
  const y = clock.yesterday;
  const before = { from: new Date(Date.parse(y.from) - 864e5).toISOString().replace(".000Z", "Z"), to: y.from };
  const [a, b] = await Promise.all([
    get(`/api/oee?from=${enc(y.from)}&to=${enc(y.to)}`),
    get(`/api/oee?from=${enc(before.from)}&to=${enc(before.to)}`),
  ]);
  $("kpi-day").textContent = `(${y.from.slice(0, 10)}, vs the day before)`;
  $("kpis").innerHTML = ORDER.map((code) => {
    const m = a.machines.find((x) => x.machine_code === code), p = b.machines.find((x) => x.machine_code === code);
    const o = m.total, d = o.oee - p.total.oee;
    const dir = d < 0 ? "down" : "up";
    return `<div class="kpi" style="--mc:${COLORS[code]}">
      <div class="top-row"><span><span class="swatch"></span>${esc(code)}</span><span class="delta ${dir}">${d < 0 ? "▼" : "▲"} ${(Math.abs(d) * 100).toFixed(1)} pts</span></div>
      <div class="big">${pct(o.oee)}</div>
      <div class="muted small">${o.unplanned_downtime_minutes} min unplanned stops · ${o.scrap_qty} scrap tubes</div>
      <div class="apq"><div><span>Availability</span><b>${pct(o.availability)}</b></div><div><span>Performance</span><b>${pct(o.performance)}</b></div><div><span>Quality</span><b>${pct(o.quality)}</b></div></div>
    </div>`;
  }).join("");
}

// ---------- daily trend (line chart, one axis, crosshair tooltip) ----------
async function renderTrend() {
  const to = clock.today.from, from = new Date(Date.parse(to) - 14 * 864e5).toISOString().replace(".000Z", "Z");
  const r = await get(`/api/oee?from=${enc(from)}&to=${enc(to)}&granularity=day`);
  const series = ORDER.map((code) => ({ code, pts: r.machines.find((m) => m.machine_code === code).buckets.map((b) => ({ day: b.label, v: b.oee.oee })) }));
  const days = series[0].pts.map((p) => p.day);
  const W = 640, H = 260, L = 40, R = 70, T = 12, B = 28;
  const lo = 0.6, hi = 0.95;
  const x = (i) => L + (i * (W - L - R)) / (days.length - 1);
  const y = (v) => T + (1 - (v - lo) / (hi - lo)) * (H - T - B);
  let g = "";
  for (let v = 0.6; v <= 0.951; v += 0.05) g += `<line x1="${L}" x2="${W - R}" y1="${y(v)}" y2="${y(v)}" stroke="var(--grid)"/><text x="${L - 6}" y="${y(v) + 4}" text-anchor="end">${Math.round(v * 100)}%</text>`;
  days.forEach((d, i) => { if ((days.length - 1 - i) % 2 === 0) g += `<text x="${x(i)}" y="${H - 8}" text-anchor="middle">${d.slice(5)}</text>`; });
  const lines = series.map((s) => `<polyline fill="none" stroke="${COLORS[s.code]}" stroke-width="2" stroke-linejoin="round" points="${s.pts.map((p, i) => `${x(i)},${y(p.v)}`).join(" ")}"/>`).join("");
  // direct labels at line ends, nudged apart
  const ends = series.map((s) => ({ code: s.code, yy: y(s.pts.at(-1).v) })).sort((a, b) => a.yy - b.yy);
  for (let i = 1; i < ends.length; i++) if (ends[i].yy - ends[i - 1].yy < 14) ends[i].yy = ends[i - 1].yy + 14;
  const labels = ends.map((e) => `<text class="lbl" x="${W - R + 8}" y="${e.yy + 4}">${e.code}</text>`).join("");
  const svg = `<svg viewBox="0 0 ${W} ${H}" role="img" aria-label="Daily OEE per machine">
    ${g}<line x1="${L}" x2="${W - R}" y1="${H - B}" y2="${H - B}" stroke="var(--axis)"/>${lines}${labels}
    <line id="xh" x1="0" x2="0" y1="${T}" y2="${H - B}" stroke="var(--text-secondary)" stroke-dasharray="3 3" visibility="hidden"/>
    <rect id="hit" x="${L}" y="${T}" width="${W - L - R}" height="${H - T - B}" fill="transparent"/></svg>`;
  $("trend").innerHTML = svg;
  $("legend").innerHTML = ORDER.map((c) => `<span style="--mc:${COLORS[c]}"><i></i>${c}</span>`).join("");
  const svgEl = $("trend").querySelector("svg"), xh = svgEl.querySelector("#xh");
  svgEl.querySelector("#hit").addEventListener("mousemove", (e) => {
    const pt = svgEl.createSVGPoint(); pt.x = e.clientX; pt.y = e.clientY;
    const p = pt.matrixTransform(svgEl.getScreenCTM().inverse());
    const i = Math.max(0, Math.min(days.length - 1, Math.round(((p.x - L) / (W - L - R)) * (days.length - 1))));
    xh.setAttribute("x1", x(i)); xh.setAttribute("x2", x(i)); xh.setAttribute("visibility", "visible");
    showTip(e, `<b>${days[i]}</b><br>` + series.map((s) => `${s.code}: <b>${pct(s.pts[i].v)}</b>`).join("<br>"));
  });
  svgEl.querySelector("#hit").addEventListener("mouseleave", () => { xh.setAttribute("visibility", "hidden"); hideTip(); });
  $("trend-table").innerHTML = `<table><tr><th>Day</th>${ORDER.map((c) => `<th>${c}</th>`).join("")}</tr>${days.map((d, i) => `<tr><td>${d}</td>${series.map((s) => `<td>${pct(s.pts[i].v)}</td>`).join("")}</tr>`).join("")}</table>`;
}

// ---------- Pareto (horizontal bars, one hue) ----------
async function renderPareto() {
  const y = clock.yesterday;
  const r = await get(`/api/downtime/top-causes?from=${enc(y.from)}&to=${enc(y.to)}&top=6${paretoMachine ? `&machine_code=${paretoMachine}` : ""}`);
  const W = 640, rowH = 34, L = 190, R = 90, H = r.causes.length * rowH + 10;
  const max = Math.max(...r.causes.map((c) => c.minutes), 1);
  const bars = r.causes.map((c, i) => {
    const w = Math.max(4, ((W - L - R) * c.minutes) / max), yy = 6 + i * rowH;
    return `<g class="pbar" data-i="${i}"><rect x="0" y="${yy}" width="${W}" height="${rowH}" fill="transparent"/>
      <text class="lbl" x="${L - 10}" y="${yy + 19}" text-anchor="end">${esc(c.reason_code)}</text>
      <rect x="${L}" y="${yy + 6}" width="${w}" height="${rowH - 14}" rx="4" fill="var(--s-form)"/>
      <text x="${L + w + 8}" y="${yy + 19}">${c.minutes} min · ${(c.share_of_total * 100).toFixed(0)}%</text></g>`;
  }).join("");
  $("pareto").innerHTML = r.causes.length ? `<svg viewBox="0 0 ${W} ${H}" role="img" aria-label="Downtime causes">${bars}</svg>` : `<p class="empty">No unplanned stops.</p>`;
  $("pareto").querySelectorAll(".pbar").forEach((g) => {
    const c = r.causes[+g.dataset.i];
    g.addEventListener("mousemove", (e) => showTip(e, `<b>${esc(c.reason_code)}</b><br>${esc(c.description)}<br>${c.events} stops · ${c.minutes} min<br>Machines: ${c.machines.map(esc).join(", ")}`));
    g.addEventListener("mouseleave", hideTip);
  });
  $("pareto-filter").innerHTML = [["", "All machines"], ...ORDER.map((c) => [c, c])]
    .map(([v, l]) => `<button type="button" data-v="${v}" aria-pressed="${v === paretoMachine}">${l}</button>`).join("");
  $("pareto-filter").querySelectorAll("button").forEach((b) => b.addEventListener("click", () => { paretoMachine = b.dataset.v; renderPareto(); }));
}

// ---------- hourly heatmap (sequential blue) ----------
async function renderHeat() {
  const y = clock.yesterday;
  const r = await get(`/api/oee?from=${enc(y.from)}&to=${enc(y.to)}&granularity=hour`);
  const W = 1200, L = 80, T = 18, cw = (W - L - 10) / 24, ch = 30;
  const steps = ["var(--seq-4)", "var(--seq-3)", "var(--seq-2)", "var(--seq-1)", "var(--seq-0)"];
  const color = (v) => v == null ? "var(--surface-2)" : steps[Math.max(0, Math.min(4, Math.floor((v - 0.4) / 0.12)))];
  let cells = "";
  for (let h = 0; h < 24; h += 2) cells += `<text x="${L + h * cw + cw / 2}" y="12" text-anchor="middle">${String(h).padStart(2, "0")}h</text>`;
  [6, 14, 22].forEach((h) => cells += `<line x1="${L + h * cw}" x2="${L + h * cw}" y1="${T - 2}" y2="${T + 3 * (ch + 4)}" stroke="var(--text-secondary)" stroke-dasharray="2 3"/>`);
  ORDER.forEach((code, row) => {
    const m = r.machines.find((x) => x.machine_code === code);
    cells += `<text class="lbl" x="${L - 8}" y="${T + row * (ch + 4) + 19}" text-anchor="end">${code}</text>`;
    m.buckets.forEach((b, h) => {
      cells += `<rect class="hc" data-r="${row}" data-h="${h}" x="${L + h * cw + 1}" y="${T + row * (ch + 4)}" width="${cw - 2}" height="${ch}" rx="4" fill="${color(b.oee.oee)}"/>`;
    });
  });
  $("heat").innerHTML = `<svg viewBox="0 0 ${W} ${T + 3 * (ch + 4) + 20}" role="img" aria-label="Hourly OEE yesterday">${cells}
    <text x="${L}" y="${T + 3 * (ch + 4) + 14}">Dashed lines: shift changes (A 06-14, B 14-22, C 22-06 UTC)</text></svg>
    <div class="heat-legend">OEE <i style="background:var(--seq-4)"></i>&lt;52% <i style="background:var(--seq-3)"></i>52-64% <i style="background:var(--seq-2)"></i>64-76% <i style="background:var(--seq-1)"></i>76-88% <i style="background:var(--seq-0)"></i>&ge;88% <i style="background:var(--surface-2)"></i>no data</div>`;
  $("heat").querySelectorAll(".hc").forEach((el) => {
    const m = r.machines.find((x) => x.machine_code === ORDER[+el.dataset.r]), b = m.buckets[+el.dataset.h];
    el.addEventListener("mousemove", (e) => showTip(e, `<b>${m.machine_code} · ${esc(b.label)}</b><br>OEE ${pct(b.oee.oee)}<br>A ${pct(b.oee.availability)} · P ${pct(b.oee.performance)} · Q ${pct(b.oee.quality)}<br>${b.oee.unplanned_downtime_minutes} min stopped · ${b.oee.scrap_qty} scrap`));
    el.addEventListener("mouseleave", hideTip);
  });
}

// ---------- order queue ----------
async function renderQueue() {
  const r = await get("/api/orders?status=queue&limit=10");
  $("queue").innerHTML = `<table><tr><th>#</th><th>Order</th><th>Product</th><th>Prio</th><th>Progress</th><th>Due (UTC)</th></tr>${r.orders.map((o) => {
    const prog = Math.min(1, o.quantity_good_cut / o.quantity_planned);
    return `<tr class="${o.status === "IN_PROGRESS" ? "active" : ""}"><td>${o.queue_position}</td><td><b>${esc(o.order_code)}</b><br><span class="muted small">${esc(o.status)}</span></td>
      <td>${esc(o.product)}<br><span class="muted small">Ø${o.outer_diameter_mm} × ${o.wall_thickness_mm} mm · ${o.length_m} m</span></td>
      <td><span class="prio p${o.priority}">${o.priority}</span></td>
      <td><div class="bar"><div style="width:${(prog * 100).toFixed(1)}%"></div></div><span class="muted small">${o.quantity_good_cut.toLocaleString()} / ${o.quantity_planned.toLocaleString()}</span></td>
      <td class="${o.late ? "late" : ""}">${t(o.due_at)}${o.late ? " · late" : ""}</td></tr>`;
  }).join("")}</table>`;
}

// ---------- approvals ----------
function diffTable(before, after) {
  const show = (v) => v == null ? '<span class="muted">empty</span>' : esc(typeof v === "string" && /^\d{4}-\d\d-\d\dT/.test(v) ? t(v) + " UTC" : v);
  const keys = [...new Set([...Object.keys(before), ...Object.keys(after)])];
  const rows = keys.map((k) => {
    const changed = JSON.stringify(before[k]) !== JSON.stringify(after[k]);
    return `<tr class="${changed ? "changed" : ""}"><th>${esc(k)}</th><td>${show(before[k])}</td><td>${changed ? "→ " : ""}${show(after[k])}</td></tr>`;
  });
  return `<table class="difftable"><tr><th></th><th>Before</th><th>After (if approved)</th></tr>${rows.join("")}</table>`;
}
async function renderPending() {
  const r = await get("/api/changes?status=pending");
  $("pending-count").textContent = r.changes.length;
  $("pending").innerHTML = r.changes.length ? r.changes.map((c) => `<div class="change" data-id="${esc(c.change_id)}">
      <div><b>${esc(c.type)}</b> · <span class="tag">${esc(c.target_id)}</span></div>
      <div class="meta">Requested by ${esc(c.requested_by)} at ${t(c.requested_at)} UTC · expires ${t(c.expires_at)} UTC</div>
      ${diffTable(c.before, c.after)}
      <div class="actions"><button class="approve" type="button">Approve</button><button class="reject" type="button">Reject</button></div>
      <div class="err" hidden></div></div>`).join("") : `<p class="empty">Nothing to approve. Ask the AI to classify a stop or move an order, and it will show up here.</p>`;
  $("pending").querySelectorAll(".change").forEach((el) => {
    el.querySelector(".approve").addEventListener("click", () => decide(el, "approve"));
    el.querySelector(".reject").addEventListener("click", () => decide(el, "reject"));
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
function changes(before, after) {
  const v = (x) => x == null ? "empty" : (typeof x === "object" ? JSON.stringify(x) : String(x));
  const keys = [...new Set([...Object.keys(before || {}), ...Object.keys(after || {})])].filter((k) => JSON.stringify(before?.[k]) !== JSON.stringify(after?.[k]));
  return keys.map((k) => `${esc(k)}: ${esc(v(before?.[k]))} → <b>${esc(v(after?.[k]))}</b>`).join("<br>");
}
async function renderAudit() {
  const r = await get("/api/audit?limit=8");
  $("audit").innerHTML = r.entries.map((a) => `<div class="audit-row"><span>${t(a.at)} UTC</span>
    <span><span class="tag">${esc(a.action)}</span><br><span class="muted small">by ${esc(a.actor)}${a.approved_by ? `, approved by ${esc(a.approved_by)}` : ""}</span></span>
    <span>${esc(a.entity_type)} <b>${esc(a.entity_id)}</b><br><code>${changes(a.before, a.after)}</code></span></div>`).join("") || `<p class="empty">No entries yet.</p>`;
}

async function boot() {
  try {
    clock = await get("/api/clock");
  } catch {
    document.querySelector("main").innerHTML = `<p class="empty">The MES has no data yet. The simulator loads it a few seconds after start-up; this page retries.</p>`;
    setTimeout(() => location.reload(), 3000);
    return;
  }
  $("clock").textContent = t(clock.now);
  $("shift").textContent = `Shift ${clock.current_shift}`;
  $("seed").textContent = clock.seed;
  $("appr-key").value = sessionStorage.getItem("approverKey") || "";
  await Promise.all([renderLine(), renderKpis(), renderTrend(), renderPareto(), renderHeat(), renderQueue(), renderPending(), renderAudit()]);
  document.body.dataset.ready = "true";
  setInterval(() => { renderPending(); renderAudit(); renderLine(); renderQueue(); }, 4000);
}
boot();
