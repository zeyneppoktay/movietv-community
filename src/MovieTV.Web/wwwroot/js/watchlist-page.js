/* Watchlist page: list, filter by status, sort, change status, remove. All data comes from /api/watchlist. */
(function () {
  "use strict";
  const MTC = window.MTC, C = MTC.catalog, esc = MTC.esc, WL = MTC.watchlist;
  const $ = (s) => document.querySelector(s);
  const grid = $("#wl-grid"); if (!grid) return;

  const els = { tools: $("#wl-tools"), filter: $("#wl-filter"), count: $("#wl-count"), sort: $("#wl-sort"), region: $("#wl-region"),
    empty: $("#wl-empty"), filterEmpty: $("#wl-filter-empty"), error: $("#wl-error"), errorText: $("#wl-error-text") };
  const FILTERS = [["all", "All"]].concat(WL.statuses);
  let items = [], counts = { all: 0, planned: 0, watching: 0, watched: 0 }, filter = "all";

  const labelOf = (s) => (WL.statuses.find((x) => x[0] === s) || [])[1] || s;

  function show(state) { // loading | list | empty | filter-empty | error
    els.region.setAttribute("aria-busy", String(state === "loading"));
    els.empty.hidden = state !== "empty";
    els.filterEmpty.hidden = state !== "filter-empty";
    els.error.hidden = state !== "error";
    grid.hidden = state === "empty" || state === "filter-empty" || state === "error";
    els.tools.hidden = state === "loading" || state === "empty" || state === "error";
  }

  function visible() {
    const list = items.filter((i) => filter === "all" || i.status === filter);
    const by = {
      added: () => list, // the server already returns newest first
      az: () => list.slice().sort((a, b) => a.title.localeCompare(b.title)),
      newest: () => list.slice().sort((a, b) => (b.year || 0) - (a.year || 0)),
    };
    return (by[els.sort.value] || by.added)();
  }

  function card(i) {
    const meta = [i.year, C.typeLabel(i.mediaType)].filter(Boolean).join(" · ");
    const opts = WL.statuses.map(([v, l]) => `<option value="${v}"${v === i.status ? " selected" : ""}>${esc(l)}</option>`).join("");
    return `<article class="pcard" data-item="${i.id}">
      <a class="pcard-poster" href="${esc(i.url)}" tabindex="-1" aria-hidden="true">${C.poster(i)}</a>
      <div class="pcard-body"><h3 class="pcard-title"><a href="${esc(i.url)}">${esc(i.title)}</a></h3>
        <p class="meta">${esc(meta)}</p>
        <div class="field wl-field"><label class="sr-only" for="st-${i.id}">Status of ${esc(i.title)}</label>
          <select class="input wl-status" id="st-${i.id}" data-status-for="${i.id}">${opts}</select></div>
        <button class="btn btn-sm" type="button" data-remove="${i.id}" aria-label="Remove ${esc(i.title)} from your watchlist">Remove</button></div></article>`;
  }

  function render() {
    els.filter.innerHTML = FILTERS.map(([k, l]) =>
      `<button type="button" class="chip" data-filter="${k}" aria-pressed="${k === filter}">${esc(l)} <span>${counts[k] || 0}</span></button>`).join("");
    if (counts.all === 0) { show("empty"); return; }
    const list = visible();
    if (list.length === 0) { els.count.textContent = "0 titles"; show("filter-empty"); return; }
    grid.innerHTML = list.map(card).join("");
    els.count.textContent = `${list.length} title${list.length === 1 ? "" : "s"}` + (filter === "all" ? " saved" : ` · ${labelOf(filter)}`);
    show("list");
  }

  function recount() {
    counts = { all: items.length, planned: 0, watching: 0, watched: 0 };
    items.forEach((i) => { counts[i.status]++; });
  }

  async function load() {
    grid.innerHTML = C.skeletons(6); grid.hidden = false; show("loading");
    const r = await MTC.api("/api/watchlist");
    if (!r.ok) {
      if (r.status === 401) { location.href = "/Account/Login?returnUrl=" + encodeURIComponent(location.pathname); return; }
      els.errorText.textContent = r.error; show("error"); return;
    }
    items = r.data.items; recount(); render();
    C.bindImageFallback(grid);
  }

  grid.addEventListener("change", async (e) => {
    const s = e.target.closest("[data-status-for]"); if (!s) return;
    const item = items.find((i) => i.id === +s.dataset.statusFor); if (!item) return;
    const previous = item.status; s.disabled = true;
    const r = await MTC.api(`/api/watchlist/items/${item.id}`, { method: "PUT", body: { status: s.value } });
    if (!r.ok) {
      s.disabled = false; s.value = previous;
      if (r.status === 404) { items = items.filter((i) => i.id !== item.id); recount(); render(); }
      MTC.toast(r.error); return;
    }
    item.status = r.data.status; item.statusLabel = r.data.statusLabel; recount();
    MTC.toast(`“${item.title}” is now “${item.statusLabel}”.`);
    render(); // a title may leave the current filter
  });

  grid.addEventListener("click", async (e) => {
    const b = e.target.closest("[data-remove]"); if (!b) return;
    const item = items.find((i) => i.id === +b.dataset.remove); if (!item) return;
    b.disabled = true;
    const r = await MTC.api(`/api/watchlist/items/${item.id}`, { method: "DELETE" });
    if (!r.ok && r.status !== 404) { b.disabled = false; MTC.toast(r.error); return; }
    items = items.filter((i) => i.id !== item.id); recount();
    MTC.toast(`Removed “${item.title}” from your watchlist.`);
    render();
    const next = grid.querySelector("[data-remove]"); if (next) next.focus();
  });

  els.filter.addEventListener("click", (e) => { const b = e.target.closest("[data-filter]"); if (b) { filter = b.dataset.filter; render(); } });
  els.sort.addEventListener("change", render);
  $("#wl-show-all").addEventListener("click", () => { filter = "all"; render(); });
  $("#wl-retry").addEventListener("click", load);
  load();
})();
