/* Browse & search page. State lives in the address bar (so links, the header search box and the home page genre chips all
   work); results come from /api/titles/browse. Handles loading, empty, error and pagination states. */
(function () {
  "use strict";
  const MTC = window.MTC, C = MTC.catalog, esc = MTC.esc;
  const $ = (s) => document.querySelector(s);
  const grid = $("#grid"); if (!grid) return;

  const f = { q: $("#f-q"), type: $("#f-type"), genre: $("#f-genre"), year: $("#f-year"), rating: $("#f-rating"), sort: $("#f-sort") };
  const els = { count: $("#result-count"), chips: $("#active-filters"), reset: $("#f-reset"), empty: $("#no-results"), error: $("#browse-error"),
    errorText: $("#browse-error-text"), notice: $("#source-note"), pager: $("#pager"), results: $("#results") };
  const LABEL = { type: { movie: "Films", tv: "TV series" }, rating: (v) => `★ ${v}+ (TMDB)` };
  const FILTERS = ["q", "type", "genre", "year", "rating"];

  let page = 1, reqId = 0, sortTouched = false;

  function pick(el, v) { if (v != null && Array.from(el.options).some((o) => o.value === v)) el.value = v; }
  function readUrl() {
    const p = new URLSearchParams(location.search);
    f.q.value = (p.get("q") || "").slice(0, 80);
    ["type", "genre", "year", "rating"].forEach((k) => pick(f[k], p.get(k)));
    sortTouched = p.has("sort");
    pick(f.sort, p.get("sort") || (f.q.value.trim() ? "relevance" : "popular"));
    page = Math.max(1, parseInt(p.get("page"), 10) || 1);
  }
  function params() {
    return { q: f.q.value.trim(), type: f.type.value, genre: f.genre.value, year: f.year.value, rating: f.rating.value, sort: f.sort.value, page };
  }
  function syncUrl() {
    const qs = new URLSearchParams(), p = params();
    FILTERS.forEach((k) => { if (p[k]) qs.set(k, p[k]); });
    if (p.sort !== (p.q ? "relevance" : "popular")) qs.set("sort", p.sort);
    if (page > 1) qs.set("page", page);
    try { history.replaceState(null, "", location.pathname + (qs.toString() ? "?" + qs : "")); } catch (e) { /* harmless */ }
  }

  function show(state) { // state: loading | results | empty | error
    els.error.hidden = state !== "error";
    els.empty.hidden = state !== "empty";
    grid.hidden = state === "empty" || state === "error";
    els.results.setAttribute("aria-busy", String(state === "loading"));
  }

  function chips() {
    const out = [], p = params();
    if (p.q) out.push(["q", `Search: ${p.q}`]);
    if (p.type) out.push(["type", LABEL.type[p.type]]);
    if (p.genre) out.push(["genre", p.genre]);
    if (p.year) out.push(["year", p.year === "pre1990" ? "Before 1990" : p.year]);
    if (p.rating) out.push(["rating", LABEL.rating(p.rating)]);
    els.chips.innerHTML = out.map(([k, l]) => `<button type="button" class="chip on" data-clear="${k}" aria-label="Remove filter: ${esc(l)}">${esc(l)} <span aria-hidden="true">×</span></button>`).join("");
    els.reset.hidden = out.length === 0;
  }

  function renderPager(r) {
    if (r.totalPages <= 1) { els.pager.hidden = true; els.pager.innerHTML = ""; return; }
    els.pager.hidden = false;
    els.pager.innerHTML = `<button class="btn btn-sm" type="button" data-page="${r.page - 1}" ${r.page <= 1 ? "disabled" : ""}>← Previous</button>` +
      `<span class="pager-info" aria-live="polite">Page ${r.page} of ${r.totalPages.toLocaleString("en-US")}</span>` +
      `<button class="btn btn-sm" type="button" data-page="${r.page + 1}" ${r.page >= r.totalPages ? "disabled" : ""}>Next →</button>`;
  }

  async function load(opts) {
    opts = opts || {};
    const id = ++reqId;
    chips(); syncUrl();
    grid.innerHTML = C.skeletons(8); show("loading");
    els.count.textContent = "Loading…";
    const res = await C.browse(params());
    if (id !== reqId) return; // a newer request replaced this one

    if (!res.ok) {
      els.count.textContent = "Could not load results";
      els.errorText.textContent = res.status === 429 ? "Too many requests. Please wait a moment and try again." : res.error;
      els.pager.hidden = true; show("error"); return;
    }
    const d = res.data;
    els.notice.hidden = !d.notice; els.notice.textContent = d.notice || "";
    els.notice.classList.toggle("is-sample", d.source === "sample");
    if (d.items.length === 0) {
      els.count.textContent = "0 titles found"; els.pager.hidden = true; grid.innerHTML = ""; show("empty"); return;
    }
    grid.innerHTML = d.items.map(C.card).join("");
    const q = params().q;
    els.count.textContent = `${d.totalResults.toLocaleString("en-US")} title${d.totalResults === 1 ? "" : "s"}` + (q ? ` match “${q}”` : "") + (d.source === "sample" ? " (sample data)" : "");
    renderPager(d); show("results");
    if (opts.scroll) els.results.scrollIntoView({ behavior: "smooth", block: "start" });
    document.dispatchEvent(new CustomEvent("mtc:cards", { detail: { root: grid } })); // later phases hook the watchlist buttons here
  }

  function resetAll() { FILTERS.forEach((k) => { f[k].value = ""; }); f.sort.value = "popular"; sortTouched = false; page = 1; load(); f.q.focus(); }

  let timer;
  f.q.addEventListener("input", () => {
    clearTimeout(timer);
    timer = setTimeout(() => { if (!sortTouched) f.sort.value = f.q.value.trim() ? "relevance" : "popular"; page = 1; load(); }, 350);
  });
  FILTERS.slice(1).concat("sort").forEach((k) => f[k].addEventListener("change", () => { if (k === "sort") sortTouched = true; page = 1; load(); }));
  $("#filters").addEventListener("submit", (e) => { e.preventDefault(); page = 1; load(); });
  els.chips.addEventListener("click", (e) => { const b = e.target.closest("[data-clear]"); if (!b) return; f[b.dataset.clear].value = ""; page = 1; load(); });
  els.reset.addEventListener("click", resetAll);
  $("#no-results-reset").addEventListener("click", resetAll);
  $("#browse-retry").addEventListener("click", () => load());
  els.pager.addEventListener("click", (e) => { const b = e.target.closest("[data-page]"); if (!b || b.disabled) return; page = parseInt(b.dataset.page, 10); load({ scroll: true }); });
  window.addEventListener("popstate", () => { readUrl(); load(); });

  C.bindImageFallback(grid);
  readUrl();
  load();
})();
