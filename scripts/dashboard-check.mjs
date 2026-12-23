// Playwright check of the dashboard + screenshots for the README.
// Run against a running stack (docker compose up):
//   docker run --rm --network host -v "$PWD:/work" -w /work mcr.microsoft.com/playwright:v1.63.0-noble \
//     sh -c "npm i --no-save playwright@1.63.0 >/dev/null && node scripts/dashboard-check.mjs"
import { chromium } from "playwright";

const BASE = process.env.BASE ?? "http://localhost:8080";
const MCP_KEY = process.env.MES_MCP_KEY ?? "local-mcp-key";
const APPROVER_KEY = process.env.MES_APPROVER_KEY ?? "local-approver-key";
const OUT = process.env.OUT ?? "docs/images";
const assert = (cond, msg) => { if (!cond) { throw new Error("CHECK FAILED: " + msg); } console.log("ok -", msg); };

const browser = await chromium.launch();
// Reduced motion keeps screenshots deterministic; the motion itself is checked on a second page at the end.
const page = await browser.newPage({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 2, colorScheme: "dark", reducedMotion: "reduce" });
const errors = [];
page.on("pageerror", (e) => errors.push(e.message));
page.on("console", (m) => { if (m.type() === "error") errors.push(m.text()); });

await page.goto(BASE, { waitUntil: "networkidle" });
await page.waitForSelector("body[data-ready=true]", { timeout: 15000 });
// The sticky header would cover element screenshots.
const unstick = () => page.evaluate(() => (document.querySelector("header.bar").style.position = "relative"));
await unstick();
const tab = async (name) => { await page.locator(`.tabs [data-tab=${name}]`).click(); await page.waitForSelector(`#tab-${name}:not([hidden])`); };
assert((await page.locator(".kpis .kpi").count()) === 6, "KPI strip shows six numbers");
assert((await page.locator(".kpis .kpi.bad").count()) === 1, "only the active-alarms KPI is red");
assert(await page.locator("#tab-line").isVisible() && !(await page.locator("#tab-quality").isVisible()), "Line tab is open by default, the others are hidden");
assert(await page.locator("#flag-quality").isVisible(), "Quality tab carries an alarm dot while SPC is out of control");
assert((await page.locator(".station.action").count()) === 1, "exactly one station is flagged as needing action (stop without a reason)");
assert((await page.locator(".station").count()) === 3, "three stations on the line view");
assert((await page.locator(".station.stopped").count()) >= 1, "at least one station shows as stopped");
assert((await page.locator(".tile").count()) === 3, "three OEE tiles");
assert(await page.locator("#machines polyline").count() === 3, "one 14-day sparkline per machine");
assert(await page.locator("#heat rect.hc").count() === 72, "heatmap has 3 x 24 hourly cells");
assert(await page.locator("#pareto text.lbl").first().textContent() === "IMPEDER_FAILURE", "top cause yesterday is IMPEDER_FAILURE");
assert(await page.locator("#gantt rect.gs").count() > 20, "24 h Gantt draws run and stop segments");
assert((await page.locator("#losses rect").count()) === 5, "OEE loss waterfall has five bars");
assert((await page.locator("#spc-badge").getAttribute("class")).includes("alarm"), "SPC flags the diameter drift");
assert(await page.locator("#spc circle.sp").count() >= 40, "SPC chart plots the 24 h samples");
assert((await page.locator("#shift-report .sr").count()) >= 3, "shift handover shows one card per machine");
await page.screenshot({ path: `${OUT}/dashboard.png`, fullPage: true });
const ganttBottom = await page.evaluate(() => document.querySelector("#gantt").closest("section").getBoundingClientRect().bottom + scrollY);
await page.screenshot({ path: `${OUT}/line.png`, clip: { x: 0, y: 0, width: 1440, height: Math.ceil(ganttBottom) + 20 } });
await page.locator(".kpis .kpi.bad").click();
await page.waitForSelector("#tab-quality:not([hidden])");
assert(new URL(page.url()).hash === "#quality", "clicking the alarm KPI opens the Quality tab");
assert(await page.locator("#trace button.node").count() >= 3, "genealogy shows coils, order and lots");
const coil = await page.locator("#trace .col-title + button.node").first().getAttribute("data-q");
await page.locator("#trace .col-title + button.node").first().click();
await page.waitForFunction((c) => document.querySelector("#trace .node.focus")?.dataset.q === c, coil);
assert(true, `clicking coil ${coil} traces it forward`);
const errsBefore = errors.length;
await page.fill("#trace-q", ""); await page.locator("#trace-form button").click();
await page.waitForSelector("#trace .err");
errors.splice(errsBefore); // the 400 above is the point of this step
assert(true, "empty genealogy query shows the API's error");
await page.locator("#trace-q").fill((await page.locator("#current-order").textContent()).match(/PO-\d{4}/)[0]);
await page.locator("#trace-form button").click();
await page.waitForSelector("#trace .node.focus");
await page.locator("#quality").screenshot({ path: `${OUT}/quality.png` });
await tab("performance");

// Hover the trend chart to prove the tooltip works.
await page.locator("#machines .spark svg").first().scrollIntoViewIfNeeded();
const box = await page.locator("#machines .spark svg").first().boundingBox();
await page.mouse.move(box.x + box.width * 0.85, box.y + box.height * 0.5);
assert(await page.locator("#tooltip").isVisible(), "sparkline tooltip appears on hover");

// An AI proposal (sent the way the MCP server sends it) must appear as a pending card...
const status = await (await fetch(`${BASE}/api/machines?machine_code=WELD-01`)).json();
const eventId = status.machines[0].open_downtime?.event_id;
assert(eventId, "welder has an open stop to classify");
const proposal = await fetch(`${BASE}/api/changes/downtime-reason`, {
  method: "POST",
  headers: { "Content-Type": "application/json", "X-Api-Key": MCP_KEY, "X-Actor": "ai-agent via mcp (playwright check)" },
  body: JSON.stringify({ event_id: eventId, reason_code: "COOLING_WATER_LOW", note: "Operator reports low flow on the cooling circuit" }),
});
assert(proposal.status === 201, "proposal accepted by the MES");
const change = await proposal.json();
await page.waitForSelector("#flag-approvals:not([hidden])", { timeout: 10000 });
assert(await page.locator("#flag-approvals").textContent() === "1", "Approvals tab shows the pending count");
assert((await page.locator(".kpi[data-key=pending]").getAttribute("class")).includes("bump"), "the pending KPI flashes when the proposal arrives");
await tab("approvals");
await page.waitForSelector(`.change[data-id="${change.change_id}"]`, { timeout: 10000 });
assert(true, "pending change shows up on the dashboard");
await page.locator("#approvals").screenshot({ path: `${OUT}/approval.png` });

// ...and apply must still be blocked before a human clicks Approve.
const blocked = await fetch(`${BASE}/api/changes/${change.change_id}/apply`, { method: "POST", headers: { "X-Api-Key": MCP_KEY } });
assert(blocked.status === 409, "apply before approval returns 409");

// Approve without a key -> visible error, still pending.
await page.fill("#appr-key", "");
await page.locator(`.change[data-id="${change.change_id}"] .approve`).click();
assert(await page.locator(`.change[data-id="${change.change_id}"] .err`).isVisible(), "approving without a key shows an error");

// Human approves in the UI.
await page.fill("#appr-name", "supervisor-demo");
await page.fill("#appr-key", APPROVER_KEY);
await page.locator(`.change[data-id="${change.change_id}"] .approve`).click();
await page.waitForSelector(`.change[data-id="${change.change_id}"]`, { state: "detached", timeout: 10000 });
assert(true, "approved change leaves the pending list");

const applied = await fetch(`${BASE}/api/changes/${change.change_id}/apply`, { method: "POST", headers: { "X-Api-Key": MCP_KEY, "X-Actor": "ai-agent via mcp (playwright check)" } });
assert(applied.status === 200, "apply after approval succeeds");
await page.reload({ waitUntil: "networkidle" });
await page.waitForSelector("body[data-ready=true]");
await unstick();
assert(await page.locator("#tab-approvals").isVisible(), "the open tab survives a reload (URL hash)");
assert((await page.locator("#audit").textContent()).includes("SET_DOWNTIME_REASON"), "audit log shows the applied change");
assert((await page.locator("#audit").textContent()).includes("supervisor-demo"), "audit log names the approver");
await page.locator("#audit").screenshot({ path: `${OUT}/audit.png` });

// A lot hold proposed the way the alarm agent files it (its MCP client name ends up in requested_by), then approved and applied.
const holdRes = await fetch(`${BASE}/api/changes/lot-hold`, {
  method: "POST",
  headers: { "Content-Type": "application/json", "X-Api-Key": MCP_KEY, "X-Actor": "ai-agent via mcp (alarm-agent)" },
  body: JSON.stringify({ lot_code: "PO-0036-20260115-A", reason: "Outer diameter beyond the upper control limit at 09:00 and 09:30 UTC (+0.093 and +0.135 mm, spec ±0.15 mm). Inspect the lot before it ships." }),
});
assert(holdRes.status === 201, "lot hold proposal accepted");
const hold = await holdRes.json();
await page.locator("#approvals").scrollIntoViewIfNeeded();
await page.waitForSelector(`.change[data-id="${hold.change_id}"] .badge.alarm`, { timeout: 10000 });
assert(true, "alarm-agent proposals carry their badge in the approvals panel");
await page.locator("#approvals").screenshot({ path: `${OUT}/agent-proposal.png` });
await page.fill("#appr-name", "quality-lead");
await page.fill("#appr-key", APPROVER_KEY);
await page.locator(`.change[data-id="${hold.change_id}"] .approve`).click();
await page.waitForSelector(`.change[data-id="${hold.change_id}"]`, { state: "detached", timeout: 10000 });
const holdApplied = await fetch(`${BASE}/api/changes/${hold.change_id}/apply`, { method: "POST", headers: { "X-Api-Key": MCP_KEY, "X-Actor": "ai-agent via mcp (alarm-agent)" } });
assert(holdApplied.status === 200, "approved lot hold applies");
await tab("quality");
await page.fill("#trace-q", "PO-0036"); await page.locator("#trace-form button").click();
await page.waitForSelector('#trace .node.held', { timeout: 10000 });
assert(true, "genealogy shows the lot on hold");

// Light theme from the header toggle, kept across reloads.
await page.locator("#theme").click();
assert(await page.evaluate(() => document.documentElement.dataset.theme) === "light", "theme toggle switches to light");
await tab("performance");
await page.waitForTimeout(300);
await page.screenshot({ path: `${OUT}/performance-light.png`, fullPage: true });
await page.reload({ waitUntil: "networkidle" }); await page.waitForSelector("body[data-ready=true]");
assert(await page.evaluate(() => document.documentElement.dataset.theme) === "light", "light theme survives a reload");
await page.locator("#theme").click();

// Motion: counters count up on first paint, charts draw in, and reduced motion shows final values at once.
const moving = await browser.newPage({ viewport: { width: 1280, height: 800 }, colorScheme: "dark" });
await moving.goto(BASE + "/#line"); await moving.waitForSelector("body[data-ready=true]");
const early = await moving.locator(".kpi[data-key=good] .v").textContent();
await moving.waitForTimeout(1600);
const final = await moving.locator(".kpi[data-key=good] .v").textContent();
assert(early !== final && Number(early.replace(/,/g, "")) < Number(final.replace(/,/g, "")), `KPI counts up on first paint (${early} → ${final})`);
assert(await moving.evaluate(() => getComputedStyle(document.querySelector("#gantt .sweep")).animationName) === "sweep", "Gantt sweeps in");
await moving.locator(".tabs [data-tab=quality]").click();
assert(await moving.evaluate(() => getComputedStyle(document.querySelector("#spc polyline.draw")).animationName) === "draw", "SPC line draws in when its tab opens");
assert(await moving.locator("#spc .halo").count() >= 2, "SPC violations get a pulsing halo");
assert(await page.evaluate(() => getComputedStyle(document.querySelector("#gantt .sweep")).animationName) === "none", "reduced motion turns the animations off");
assert(await page.evaluate(() => [...document.querySelectorAll(".draw")].every((l) => getComputedStyle(l).strokeDashoffset === "0px" || getComputedStyle(l).strokeDashoffset === "0")), "with reduced motion the SPC line and sparklines are fully drawn");
await moving.close();

// Operator assistant without an AI key: says so, and answers from the plant procedures with the section cited.
await page.locator(".tabs [data-tab=line]").click();
await page.locator("#copilot-open").click();
await page.waitForFunction(() => document.querySelector("#cp-mode").textContent.includes("no AI key"));
assert(true, "assistant panel opens and says the AI is off (no key in this check)");
await page.locator("#cp-q").fill("The impeder is overheating, what do I do?");
await page.locator("#cp-form button").click();
await page.waitForSelector(".msg.assistant .cite");
assert((await page.locator(".msg.assistant .cite summary b").first().textContent()).startsWith("SOP-02 §"), "procedure search cites the impeder SOP");
await page.locator(".msg.assistant .cite").first().click();
await page.screenshot({ path: `${OUT}/assistant.png` });

// Guided tour: ten steps, each highlights its target on the right tab; works without AI.
await page.locator(".chip.tour").click();
const tourSteps = await page.evaluate(() => window.TOUR_LENGTH ?? document.querySelector("#tour-pop .tp-count").textContent.split("/")[1].trim());
for (let i = 1; i <= Number(tourSteps); i++) {
  await page.waitForFunction((n) => document.querySelector("#tour-pop .tp-count")?.textContent.startsWith(n + " /"), i);
  await page.waitForTimeout(80);
  const ok = await page.evaluate(() => {
    const h = document.querySelector("#tour-hole").getBoundingClientRect(), p = document.querySelector("#tour-pop").getBoundingClientRect();
    const onScreen = p.left >= 0 && p.top >= 0 && p.right <= innerWidth && p.bottom <= innerHeight;
    return { onScreen, ring: h.width > 20 && h.height > 20 };
  });
  assert(ok.onScreen && ok.ring, `tour step ${i}: highlight shown and the card is on screen`);
  if (i === 6) await page.screenshot({ path: `${OUT}/tour.png` });
  await page.locator("#tour-pop [data-a=next]").click();
}
assert(await page.locator("#tour-pop").isHidden(), "tour closes after the last step");

// Narrow screen.
const mobile = await browser.newPage({ viewport: { width: 420, height: 900 }, deviceScaleFactor: 2, colorScheme: "dark", reducedMotion: "reduce" });
await mobile.goto(BASE, { waitUntil: "networkidle" });
await mobile.waitForSelector("body[data-ready=true]");
for (const name of ["line", "performance", "quality", "approvals"]) {
  await mobile.locator(`.tabs [data-tab=${name}]`).click();
  await mobile.waitForSelector(`#tab-${name}:not([hidden])`);
  const overflow = await mobile.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
  assert(!overflow, `no horizontal overflow at 420px on the ${name} tab`);
}
await mobile.locator(".tabs [data-tab=line]").click();
await mobile.waitForTimeout(600); // let the tab fade-in finish
await mobile.screenshot({ path: `${OUT}/mobile.png` });

assert(errors.length === 0, "no console or page errors" + (errors.length ? ": " + errors.join(" | ") : ""));
await browser.close();
console.log("Dashboard check passed.");
