// Screenshot of one MCP tool call in Jaeger for the README. Run scripts/trace-check.sh first (it writes /tmp/trace-id),
// then pass the id: TRACE_ID=... node scripts/trace-screenshot.mjs (in the Playwright image, like dashboard-check.mjs).
import { chromium } from "playwright";
const JAEGER = process.env.JAEGER ?? "http://localhost:16686";
const id = process.env.TRACE_ID;
if (!id) throw new Error("TRACE_ID is not set");
const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1400, height: 540 }, deviceScaleFactor: 2 });
await page.goto(`${JAEGER}/trace/${id}`, { waitUntil: "networkidle" });
await page.getByText("tools/call get_oee").first().waitFor({ timeout: 15000 });
await page.waitForTimeout(500);
await page.screenshot({ path: process.env.OUT ?? "docs/images/trace.png" });
await browser.close();
console.log("Saved trace screenshot for", id);
