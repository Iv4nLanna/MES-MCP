// One spelling per request, shared by the recorder (Node) and the page: sorted parameters, dates as UTC without milliseconds.
globalThis.canon = (url) => {
  const u = new URL(url, "http://demo");
  const p = [...u.searchParams].map(([k, v]) => [k, (k === "from" || k === "to") && !isNaN(Date.parse(v)) ? new Date(v).toISOString().slice(0, 19) + "Z" : v]);
  return u.pathname + (p.length ? "?" + p.sort(([a], [b]) => (a < b ? -1 : 1)).map((x) => x.join("=")).join("&") : "");
};
