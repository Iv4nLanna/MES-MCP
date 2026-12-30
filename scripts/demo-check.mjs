// Walks through the built online demo (_site) like a visitor: approve, reject, wrong key, phone, both languages.
// Serves the folder under /MES-MCP/, as GitHub Pages does. Needs playwright (see .github/workflows/demo.yml).
import { createServer } from "node:http";
import { readFile } from "node:fs/promises";
import { createRequire } from "node:module";
const { chromium } = createRequire(import.meta.url)("playwright");
const SITE = process.env.OUT ?? "_site", TYPES = { html: "text/html", js: "text/javascript", css: "text/css", jpg: "image/jpeg" };
const server = createServer(async (req, res) => {
  const path = new URL(req.url, "http://x").pathname.replace(/^\/MES-MCP\//, "/").replace(/\/$/, "/index.html");
  try { const body = await readFile(SITE + path); res.writeHead(200, { "Content-Type": TYPES[path.split(".").pop()] ?? "text/plain" }); res.end(body); } catch { res.writeHead(404); res.end(); }
});
await new Promise((r) => server.listen(0, r));
const URL_ = `http://localhost:${server.address().port}/MES-MCP/`;
const assert = (ok, msg) => { if (!ok) throw new Error("CHECK FAILED: " + msg); console.log("ok -", msg); };
const browser = await chromium.launch();

async function visit(name, options, story) {
  const page = await (await browser.newContext(options)).newPage(), errors = [];
  page.on("pageerror", (e) => errors.push(e.message));
  page.on("response", (r) => { if (r.status() >= 400 && !r.url().endsWith("favicon.ico")) errors.push(`${r.status()} ${r.url()}`); });
  await page.goto(URL_); await page.waitForSelector("body[data-ready=true]");
  const next = () => page.click("#demo [data-a=next]:not([disabled])", { timeout: 20000 });
  const title = (t) => page.waitForFunction((t) => document.querySelector("#demo b").textContent === t, t, { timeout: 15000 });
  for (let i = 0; i < 4; i++) await next();
  await page.waitForSelector(".change .approve-btn");
  await story(page, { next, title });
  await page.waitForTimeout(4500); // one round of the dashboard's own polling
  assert(errors.length === 0, `${name}: no errors ${errors.slice(0, 3).join(" | ")}`);
}
const has = (page, id) => page.evaluate((id) => document.getElementById(id).classList.contains("show"), id);

await Promise.all([
  visit("approve", { viewport: { width: 1280, height: 800 }, locale: "pt-BR" }, async (page, { next, title }) => {
    await page.fill("#appr-key", "wrong"); await page.click(".approve-btn"); await page.waitForSelector(".change .err:not([hidden])");
    assert((await page.textContent(".change .err")).includes("FORBIDDEN"), "approve: a wrong key gets the real refusal");
    await page.fill("#appr-key", "demo"); await page.click(".approve-btn"); await title("Você aprovou");
    assert((await page.textContent("#audit")).includes("Lot put on quality hold"), "approve: the change is in the audit log");
    await next(); await page.waitForFunction(() => document.getElementById("p-hold").classList.contains("show"));
    assert(true, "approve: the lot is taped off on the floor");
    for (const q of ["C-0104", "PO-0012", "PO-0036"]) { await page.evaluate((q) => renderTrace(q), q); assert(!(await page.textContent("#trace")).includes("NOT_IN_DEMO"), `approve: genealogy of ${q} was recorded`); }
  }),
  visit("reject", { viewport: { width: 1280, height: 800 }, locale: "en-US" }, async (page, { next, title }) => {
    await page.click(".reject-btn"); await title("You rejected it");
    assert((await page.textContent("#audit")).includes("Change rejected"), "reject: the refusal is in the audit log");
    await next(); await page.waitForTimeout(800); assert(!(await has(page, "p-hold")) && !(await has(page, "p-ask")), "reject: the lot stays as it was");
    await page.click("#demo [data-a=close]"); await page.click("#copilot-open"); await page.fill("#cp-q", "When do I hold a lot?"); await page.click("#cp-form button");
    assert((await page.getAttribute(".msg.assistant .cite", "data-ref")) === "SOP-05 §1", "reject: a free question finds the right procedure");
  }),
  visit("phone", { viewport: { width: 390, height: 844 }, locale: "pt-BR", isMobile: true, hasTouch: true }, async (page) => {
    assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), "phone: no sideways overflow");
    await page.waitForTimeout(700);
    assert(await page.evaluate(() => document.querySelector(".approve-btn").getBoundingClientRect().bottom < document.getElementById("demo").getBoundingClientRect().top), "phone: the story card does not cover the Approve button");
    await page.click("#demo [data-l=en]"); assert((await page.textContent("#demo b")) === "Now it is up to you", "phone: the language switch works");
  }),
]);
await browser.close(); server.close();
console.log("All demo checks passed.");
