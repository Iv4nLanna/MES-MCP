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
const page = await browser.newPage({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 2 });
const errors = [];
page.on("pageerror", (e) => errors.push(e.message));
page.on("console", (m) => { if (m.type() === "error") errors.push(m.text()); });

await page.goto(BASE, { waitUntil: "networkidle" });
await page.waitForSelector("body[data-ready=true]", { timeout: 15000 });
assert((await page.locator(".machine").count()) === 3, "three machine cards");
assert((await page.locator(".state.stopped").count()) >= 1, "at least one machine shows as stopped");
assert((await page.locator(".kpi").count()) === 3, "three OEE tiles");
assert(await page.locator("#trend polyline").count() === 3, "trend chart has one line per machine");
assert(await page.locator("#heat rect.hc").count() === 72, "heatmap has 3 x 24 hourly cells");
assert(await page.locator("#pareto text.lbl").first().textContent() === "IMPEDER_FAILURE", "top cause yesterday is IMPEDER_FAILURE");
await page.screenshot({ path: `${OUT}/dashboard.png`, fullPage: true });

// Hover the trend chart to prove the tooltip works.
const box = await page.locator("#trend svg").boundingBox();
await page.mouse.move(box.x + box.width * 0.85, box.y + box.height * 0.5);
assert(await page.locator("#tooltip").isVisible(), "trend tooltip appears on hover");
await page.locator("#trend").screenshot({ path: `${OUT}/trend.png` });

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
assert((await page.locator("#audit").textContent()).includes("SET_DOWNTIME_REASON"), "audit log shows the applied change");
assert((await page.locator("#audit").textContent()).includes("supervisor-demo"), "audit log names the approver");
await page.locator("#audit").screenshot({ path: `${OUT}/audit.png` });

// Narrow screen.
const mobile = await browser.newPage({ viewport: { width: 420, height: 900 }, deviceScaleFactor: 2 });
await mobile.goto(BASE, { waitUntil: "networkidle" });
await mobile.waitForSelector("body[data-ready=true]");
const overflow = await mobile.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
assert(!overflow, "no horizontal overflow at 420px");

assert(errors.length === 0, "no console or page errors" + (errors.length ? ": " + errors.join(" | ") : ""));
await browser.close();
console.log("Dashboard check passed.");
