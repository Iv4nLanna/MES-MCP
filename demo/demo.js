// Online demo: plays back responses recorded from the real system (window.DEMO, see scripts/build-demo.mjs) and tells the
// story in six steps. The dashboard code is the real one; only fetch() is replaced. The visitor is the approver.
"use strict";
{
const D = window.DEMO, KEY = "demo", wait = (ms) => new Promise((r) => setTimeout(r, ms));
let stage = "start", who = "supervisor", seq = 0, step = 0, busy = false, lang = /^pt/i.test(navigator.language) ? "pt" : "en";
const feed = [];
const show = (items) => items.forEach((i) => feed.push({ seq: ++seq, at: new Date().toISOString(), ...i }));

// ---------- the stand-in for the API ----------
const STOP = new Set("the and for are was what when how why with this that does from you can our not its has have".split(" "));
const stem = (w) => w.replace(/(ing|ed|es|s)$/, "");
const words = (t) => (t.toLowerCase().match(/[a-z0-9]+/g) ?? []).filter((w) => w.length > 2 && !STOP.has(w)).map(stem);
function search(q) { // free questions: a small word match over the same procedures (the real system uses PostgreSQL full-text search)
  const ask = [...new Set(words(q))];
  return D.sections.map((s) => { const h = words(s.heading + " " + s.sop_title), b = words(s.text); return { s, n: ask.reduce((n, w) => n + (h.includes(w) ? 3 : 0) + (b.includes(w) ? 1 : 0), 0) }; })
    .filter((x) => x.n).sort((a, b) => b.n - a.n).slice(0, 3).map((x) => x.s);
}
function answer(url, init) {
  const path = new URL(url, "http://demo").pathname, method = init?.method ?? "GET";
  if (path === "/api/activity") { const after = new URL(url, "http://demo").searchParams.get("after"); return [200, { seq, items: after == null ? [] : feed.filter((i) => i.seq > +after) }]; }
  if (path === "/api/copilot/chat") {
    const q = JSON.parse(init.body).messages.at(-1).text, found = search(q);
    return [200, D.chat[q] ?? { mode: "search", answer: found.length ? "These procedure sections match your question:" : "No procedure section matched. Try other words, or take the guided tour.", citations: found, tools_used: ["procedure search (no AI)"], proposals: [], error: null }];
  }
  if (method === "POST") {
    if (init.headers["X-Api-Key"] !== KEY) return [D.wrongKey.status, D.wrongKey.body];
    who = init.headers["X-Actor"] || "supervisor"; stage = path.endsWith("/approve") ? "approved" : "rejected";
    setTimeout(decided, 50);
    return [200, {}];
  }
  const key = canon(url), body = D.stages[stage]?.[key] ?? D.base[key];
  if (!body) return [404, { error_code: "NOT_IN_DEMO", message: "This demo only has recorded answers, and this one was not recorded.", hint: "Try PO-0036, C-0329 or click any box." }];
  if (path === "/api/audit" && who !== "supervisor") return [200, { ...body, entries: body.entries.map((e) => ({ ...e, actor: e.actor === "supervisor" ? who : e.actor, approved_by: e.approved_by && who })) }];
  return [200, body];
}
const realFetch = window.fetch.bind(window);
window.fetch = async (url, init) => {
  if (!String(url).startsWith("/api/")) return realFetch(url, init);
  await wait(40);
  const [status, body] = answer(String(url), init);
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
};

// ---------- the story ----------
const T = {
  pt: {
    tag: "Demo", next: "Continuar", open: "Ver a história", close: "Fechar a história", again: "Recomeçar", tour: "Conhecer o painel", code: "Código no GitHub",
    fine: "Respostas gravadas do sistema real. Nenhum modelo de IA roda aqui, e o que você digita não sai do seu navegador.",
    s: [["Uma fábrica de tubos simulada", "Veja a IA investigar um problema e decida você se ela pode agir.", "Começar"],
      ["A manhã em 20 segundos", "Repare no medidor: os tubos estão ficando mais largos."],
      ["O alarme disparou. A IA investiga", "Siga o olho: ela lê as medidas, rastreia o aço e consulta o procedimento."],
      ["Ela propôs segurar o lote", "Tentou aplicar sozinha e o sistema recusou: falta uma pessoa aprovar.", "Decidir"],
      ["Agora é com você", "Leia o motivo e aprove ou rejeite. A chave do supervisor já está preenchida. A IA nunca tem essa chave."],
      ["Você aprovou", "A IA aplicou a mudança, e o registro guarda quem pediu e quem aprovou.", "Ver na fábrica"],
      ["O lote está separado", "Ele só sai depois da inspeção. A IA investigou, você decidiu."]],
    no: [["Você rejeitou", "Nada mudou na fábrica, e a recusa também ficou registrada.", "Ver na fábrica"], ["O lote segue como estava", "A IA pode sugerir, mas a palavra final é de uma pessoa."]],
  },
  en: {
    tag: "Demo", next: "Continue", open: "See the story", close: "Close the story", again: "Start again", tour: "Tour the dashboard", code: "Code on GitHub",
    fine: "Answers recorded from the real system. No AI model runs here, and what you type stays in your browser.",
    s: [["A simulated tube factory", "Watch the AI investigate a problem, then decide if it may act.", "Start"],
      ["The morning in 20 seconds", "Watch the gauge: the tubes are getting wider."],
      ["The alarm went off. The AI investigates", "Follow the eye: it reads the measurements, traces the steel and checks the procedure."],
      ["It proposed holding the lot", "It tried to apply that alone and the system refused: a person has to approve.", "Decide"],
      ["Now it is up to you", "Read the reason, then approve or reject. The supervisor's key is already filled in. The AI never has it."],
      ["You approved", "The AI applied the change, and the log keeps who asked and who approved.", "See it on the floor"],
      ["The lot is set aside", "It only leaves after inspection. The AI investigated, you decided."]],
    no: [["You rejected it", "Nothing changed on the floor, and the refusal is on record too.", "See it on the floor"], ["The lot stays as it was", "The AI can suggest, but a person has the last word."]],
  },
};
const el = document.createElement("aside");
el.id = "demo"; el.setAttribute("aria-label", "Demo");
document.body.append(el);
const text = () => (stage === "rejected" && step >= 5 ? T[lang].no[step - 5] : T[lang].s[step]);
function render() {
  const L = T[lang], [h, p, go] = text(), last = step === 6, waiting = busy || step === 4;
  el.lang = lang === "pt" ? "pt-BR" : "en";
  el.innerHTML = `<div class="d-top"><span class="d-dots">${L.s.map((_, i) => `<i class="${i <= step ? "on" : ""}"></i>`).join("")}</span>
      <span class="d-lang">${["pt", "en"].map((x) => `<button type="button" data-l="${x}" aria-pressed="${x === lang}">${x.toUpperCase()}</button>`).join("")}</span>
      <button type="button" class="d-x" data-a="close" aria-label="${L.close}">✕</button></div>
    <div class="d-body" aria-live="polite"><b>${h}</b><p>${p}</p></div>
    <div class="d-act">${last ? `<button type="button" class="d-go" data-a="tour">${L.tour}</button><button type="button" data-a="again">${L.again}</button><a href="https://github.com/Iv4nLanna/MES-MCP" target="_blank" rel="noopener">${L.code}</a>`
      : step === 4 ? "" : `<button type="button" class="d-go" data-a="next" ${waiting ? "disabled" : ""}>${go ?? L.next}</button>`}</div>
    ${step === 0 || last ? `<small>${L.fine}</small>` : ""}<button type="button" class="d-pill" data-a="open">▶ ${L.open}</button>`;
}
const go = (n) => { step = n; render(); };
const line = () => { showTab("line"); document.querySelector("section.hero").scrollIntoView({ block: "start", behavior: "smooth" }); };
const refresh = async () => { await Promise.all([renderPending(), renderAudit(), renderTrace($("trace-q").value || "PO-0036")]); renderKpis(); await window.refreshPlant(); };
async function next() {
  if (step === 0) { go(1); line(); await wait(500); if (!/Pause/.test($("plant-play").textContent)) $("plant-play").click(); panPlant(1010); }
  else if (step === 1) { busy = true; go(2); if (/Pause/.test($("plant-play").textContent)) $("plant-play").click(); const r = $("plant-time"); r.value = r.max; r.dispatchEvent(new Event("input")); line(); show(D.feed.look); await wait(6500); busy = false; render(); }
  else if (step === 2) { busy = true; go(3); line(); stage = "proposed"; show(D.feed.propose); await refresh(); await wait(2200); show(D.feed.refused); await wait(1500); busy = false; render(); }
  else if (step === 3) { go(4); showTab("approvals"); $("appr-key").value = KEY; (innerWidth < 700 ? document.querySelector(".change .actions") : $("approvals")).scrollIntoView({ block: "center", behavior: "smooth" }); }
  else if (step === 5) { go(6); line(); panPlant(1123); }
}
async function decided() {
  await refresh();
  if (stage === "approved") { await wait(900); stage = "applied"; show(D.feed.applied); await refresh(); }
  go(5);
}
el.addEventListener("click", (e) => {
  const b = e.target.closest("button"); if (!b) return;
  if (b.dataset.l) { lang = b.dataset.l; render(); return; }
  const a = b.dataset.a;
  if (a === "next") next(); else if (a === "again") { history.replaceState(null, "", location.pathname + location.search); location.reload(); }
  else if (a === "close" || a === "open") el.classList.toggle("min", a === "close");
  else if (a === "tour") { el.classList.add("min"); startTour(); }
});
render();
}
