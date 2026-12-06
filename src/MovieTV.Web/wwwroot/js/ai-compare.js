/* AI Discovery: Movie & TV Comparison. Titles are found with the public catalog search (GET /api/titles/browse), then compared with
   POST /api/ai/compare (login is enforced on the server; the login dialog here is only a courtesy). Everything in the table comes from
   the server's response: TMDB facts, community ratings counted from this site's database, and the relation of each row. The page only
   renders it. Films are compared with films and series with series, 2 or 3 titles. */
(function () {
  "use strict";
  const MTC = window.MTC, esc = MTC.esc, C = MTC.catalog, AI = MTC.ai;
  const picker = document.getElementById("cmp-picker"); if (!picker) return;
  const $ = (s) => document.querySelector(s);
  const MAX = 3, MIN = 2, QMAX = 300, HITS = 8;
  const E = {
    typeSeg: $("#cmp-type-seg"), lock: $("#cmp-lock"), form: $("#cmp-search-form"), q: $("#cmp-q"), status: $("#cmp-search-status"),
    hits: $("#cmp-hits"), hitsEmpty: $("#cmp-hits-empty"), hitsEmptyH: $("#cmp-hits-empty-h"), hitsEmptyText: $("#cmp-hits-empty-text"),
    hitsError: $("#cmp-hits-error"), hitsErrorText: $("#cmp-hits-error-text"), hitsRetry: $("#cmp-hits-retry"),
    chips: $("#cmp-chips"), count: $("#cmp-sel-count"), hint: $("#cmp-sel-hint"),
    question: $("#cmp-question"), qErr: $("#cmp-question-error"), qCount: $("#cmp-question-count"), go: $("#cmp-go"), goErr: $("#cmp-go-error"),
    out: $("#cmp-output"), outH: $("#cmp-out-h"), provider: $("#cmp-provider"), catNote: $("#cmp-catalog-note"), region: $("#cmp-region"),
    loading: $("#cmp-loading"), result: $("#cmp-result"), tableWrap: $("#cmp-table-wrap"), summary: $("#cmp-summary"), qa: $("#cmp-qa"),
    insights: $("#cmp-insights"), notice: $("#cmp-notice"), error: $("#cmp-error"), errorText: $("#cmp-error-text"), retry: $("#cmp-retry"),
  };
  let type = "movie", selected = [], hitItems = [], seq = 0, lastQuery = "", comparing = false, timer = null;

  const same = (a, b) => a.id === b.id && a.mediaType === b.mediaType;
  const live = (msg) => { E.status.textContent = msg; };
  const noun = () => (type === "tv" ? "TV series" : "films");

  // ---------------------------------------------------------------- search
  function showHits(state) {                                   // list | loading | empty | error
    E.hitsEmpty.hidden = state !== "empty"; E.hitsError.hidden = state !== "error";
    E.hits.hidden = state === "empty" || state === "error";
    E.hits.setAttribute("aria-busy", String(state === "loading"));
  }

  function hitButton(it) {
    const chosen = selected.some((s) => same(s, it)), full = selected.length >= MAX;
    const label = chosen ? "Added" : full ? "Limit reached" : "Add";
    const aria = chosen ? `${it.title} is already in your comparison` : full ? `You can compare up to ${MAX} titles` : `Add ${it.title} to the comparison`;
    return `<button type="button" class="btn btn-sm${chosen ? "" : " btn-primary"}" data-add aria-label="${esc(aria)}"${chosen || full ? " disabled" : ""}>${label}</button>`;
  }

  function renderHits(items) {
    hitItems = items;
    E.hits.innerHTML = items.map((it, i) => {
      const meta = [it.year, (it.genres || []).slice(0, 2).join(", ")].filter(Boolean).join(" · ");
      const rate = it.rating == null ? "Not rated yet" : `★ ${it.rating} TMDB`;
      return `<li class="cmp-hit" data-i="${i}"><div class="cmp-mini">${C.poster(it)}</div>
        <div class="cmp-hit-info"><b>${esc(it.title)}</b><span class="small muted">${esc(meta)}</span><span class="small faint">${esc(rate)}</span></div>${hitButton(it)}</li>`;
    }).join("");
    showHits("list");
  }

  function syncHits() {                                        // update the buttons in place so keyboard focus is not lost
    E.hits.querySelectorAll(".cmp-hit").forEach((li) => {
      const it = hitItems[+li.dataset.i]; if (!it) return;
      const old = li.querySelector("[data-add]"); const wasFocused = document.activeElement === old;
      old.outerHTML = hitButton(it);
      if (wasFocused) { const b = li.querySelector("[data-add]"); if (b && !b.disabled) b.focus(); }
    });
  }

  async function search(query) {
    const my = ++seq; lastQuery = query;
    showHits("loading");
    E.hits.innerHTML = Array.from({ length: 4 }, () => `<li class="cmp-hit skeleton-hit" aria-hidden="true"><div class="skeleton cmp-sk-mini"></div><div class="skeleton line" style="flex:1"></div></li>`).join("");
    live(query ? `Searching for “${query}”…` : `Loading popular ${noun()}…`);
    const res = await C.browse({ q: query, type, sort: query ? "relevance" : "popular" });
    if (my !== seq) return;                                    // a newer search replaced this one
    if (!res.ok) {
      showHits("error"); E.hitsErrorText.textContent = res.error || "Please try again in a moment."; live("The search failed.");
      return;
    }
    const items = (res.data.items || []).filter((i) => i.mediaType === type).slice(0, HITS);
    if (!items.length) {
      showHits("empty");
      E.hitsEmptyH.textContent = "No matching titles";
      E.hitsEmptyText.textContent = query ? `No ${noun()} match “${query}”. Try a different spelling, or a shorter title.` : `No ${noun()} are available right now.`;
      live("No results.");
      return;
    }
    renderHits(items);
    live(query ? `${items.length} result${items.length === 1 ? "" : "s"} for “${query}”.` : `Showing popular ${noun()}.`);
  }

  E.form.addEventListener("submit", (e) => { e.preventDefault(); runSearch(true); });
  E.q.addEventListener("input", () => { clearTimeout(timer); timer = setTimeout(() => runSearch(false), 350); });
  function runSearch(explicit) {
    const v = E.q.value.trim();
    if (v.length === 1) { if (explicit) live("Type at least 2 characters to search."); return; }
    if (v === lastQuery && !explicit) return;
    search(v);
  }
  E.hitsRetry.addEventListener("click", () => search(lastQuery));

  E.hits.addEventListener("click", (e) => {
    const b = e.target.closest("[data-add]"); if (!b || b.disabled) return;
    const it = hitItems[+b.closest(".cmp-hit").dataset.i]; if (it) add(it);
  });

  E.typeSeg.addEventListener("click", (e) => {
    const b = e.target.closest("button[data-type]"); if (!b || selected.length) return;      // locked once a title is chosen
    type = b.dataset.type;
    E.typeSeg.querySelectorAll("button").forEach((x) => x.setAttribute("aria-pressed", String(x === b)));
    E.q.value = ""; search("");
  });

  // ---------------------------------------------------------------- selection
  function add(it) {
    if (selected.length >= MAX || selected.some((s) => same(s, it))) return;
    selected.push(it); renderSelected(); syncHits();
    live(`Added ${it.title}. ${selected.length} of ${MAX} selected.`);
  }
  function remove(i) {
    const [gone] = selected.splice(i, 1); renderSelected(); syncHits();
    live(`Removed ${gone.title}. ${selected.length} of ${MAX} selected.`);
    const next = E.chips.querySelector("[data-remove]"); (next || E.q).focus();
  }
  E.chips.addEventListener("click", (e) => {
    const b = e.target.closest("[data-remove]"); if (b) remove(+b.closest(".cmp-chip").dataset.i);
  });

  function renderSelected() {
    E.count.textContent = `(${selected.length} of ${MAX})`;
    E.chips.innerHTML = selected.map((it, i) => `<li class="cmp-chip" data-i="${i}"><div class="cmp-mini">${C.poster(it)}</div>
      <div class="cmp-chip-info"><b>${esc(it.title)}</b><span class="small muted">${esc([it.year, C.typeLabel(it.mediaType)].filter(Boolean).join(" · "))}</span></div>
      <button type="button" class="cmp-x" data-remove aria-label="Remove ${esc(it.title)} from the comparison"><span aria-hidden="true">✕</span></button></li>`).join("");
    E.hint.textContent = selected.length === 0 ? `Add at least ${MIN} titles to compare. You can compare up to ${MAX}.`
      : selected.length < MIN ? `Add ${MIN - selected.length} more title to compare.` : selected.length < MAX ? "Ready to compare. You can add one more title." : "Ready to compare. That is the maximum of 3 titles.";
    const locked = selected.length > 0;                        // films with films, series with series
    E.typeSeg.querySelectorAll("button").forEach((b) => { b.disabled = locked && b.dataset.type !== type; b.setAttribute("aria-disabled", String(b.disabled)); });
    E.lock.hidden = !locked;
    E.goErr.textContent = "";
  }

  // ---------------------------------------------------------------- the question
  E.question.addEventListener("input", () => {
    E.qCount.textContent = `${E.question.value.length} / ${QMAX}`;
    if (E.qErr.textContent) validateQuestion();
  });
  E.question.addEventListener("keydown", (e) => { if ((e.ctrlKey || e.metaKey) && e.key === "Enter") { e.preventDefault(); compare(); } });
  function validateQuestion() {
    const tooLong = E.question.value.trim().length > QMAX;
    E.qErr.textContent = tooLong ? `Please keep your question to ${QMAX} characters.` : "";
    E.question.setAttribute("aria-invalid", String(tooLong));
    return !tooLong;
  }

  // ---------------------------------------------------------------- results
  function state(s) {                                          // loading | result | error
    E.region.setAttribute("aria-busy", String(s === "loading"));
    E.loading.hidden = s !== "loading"; E.result.hidden = s !== "result"; E.error.hidden = s !== "error";
  }

  const GROUPS = [["basics", "Basics"], ["ratings", "Ratings"], ["production", "Production"], ["people", "People"], ["story", "Story"]];
  const REL = { same: ["✓", "Same"], overlap: ["≈", "Overlap"], differs: ["≠", "Differs"], partial: ["•", "Only one title has data"], unavailable: ["–", "Not available"] };

  function cell(row, i, titles) {
    const avail = row.available[i], text = row.values[i];
    let content = esc(text);
    if (avail && row.shared && row.shared.length && text.includes(", ")) {                    // list rows: mark the items every title has
      content = text.split(", ").map((x) => (row.shared.some((s) => s.toLowerCase() === x.toLowerCase()) ? `<span class="cmp-shared" title="In every title that has data">${esc(x)}</span>` : esc(x))).join(", ");
    }
    const lead = row.leader === i ? `<span class="cmp-badge">${esc(row.leaderLabel || "Higher")}</span>` : "";
    return `<td role="cell" data-title="${esc(titles[i].title)}" class="${row.leader === i ? "is-leader " : ""}${avail ? "" : "is-na"}">${content}${lead}</td>`;
  }

  function table(d) {
    const n = d.titles.length;
    const head = d.titles.map((t) => `<th scope="col" role="columnheader" class="cmp-th"><div class="cmp-head"><div class="cmp-poster">${C.poster(t)}</div>
      <a href="${esc(t.url)}" class="cmp-title">${esc(t.title)}</a><span class="small muted">${esc([t.year, C.typeLabel(t.mediaType)].filter(Boolean).join(" · "))}</span></div></th>`).join("");
    const body = GROUPS.map(([key, label]) => {
      const rows = d.rows.filter((r) => r.group === key); if (!rows.length) return "";
      return `<tr role="row" class="cmp-group"><th scope="colgroup" colspan="${n + 1}" class="cmp-group-h">${label}</th></tr>` + rows.map((r) => {
        const [icon, text] = REL[r.relation] || REL.unavailable;
        const rel = r.relation === "overlap" && r.shared && r.shared.length ? `${text}: ${r.shared.slice(0, 3).join(", ")}` : text;
        return `<tr role="row" class="cmp-row is-${esc(r.relation)}" data-key="${esc(r.key)}"><th scope="row" role="rowheader" class="cmp-label">${esc(r.label)}
          <span class="cmp-rel is-${esc(r.relation)}"><span aria-hidden="true">${icon}</span> ${esc(rel)}</span>${r.note ? `<small class="cmp-note">${esc(r.note)}</small>` : ""}</th>
          ${r.values.map((_, i) => cell(r, i, d.titles)).join("")}</tr>`;
      }).join("");
    }).join("");
    return `<table class="cmp-table" role="table"><caption class="sr-only">Comparison of ${esc(d.titles.map((t) => t.title).join(", "))}: each row is one attribute</caption>
      <thead><tr role="row"><th scope="col" role="columnheader" class="cmp-corner">Attribute</th>${head}</tr></thead><tbody>${body}</tbody></table>`;
  }

  const KIND = { similarity: "Similarity", difference: "Difference", tradeoff: "Trade-off" };

  function render(d) {
    E.provider.innerHTML = AI.providerLine(d.provider);
    E.catNote.hidden = !d.catalogNotice; E.catNote.textContent = d.catalogNotice || ""; E.catNote.classList.toggle("is-sample", !!d.isSample);
    E.tableWrap.innerHTML = table(d);
    const a = d.analysis;
    E.summary.textContent = a.summary;
    if (a.question) {
      E.qa.hidden = false;
      E.qa.innerHTML = `<div style="flex:1"><div class="small muted">Your question</div><q>${esc(a.question)}</q>
        <p class="cmp-answer">${a.answer ? esc(a.answer) : "No answer could be verified against the data for this question."}</p></div>`;
    } else { E.qa.hidden = true; E.qa.innerHTML = ""; }
    E.insights.innerHTML = a.insights.map((i) => `<li class="cmp-insight is-${esc(i.kind)}"><span class="chip chip-teal static">${esc(KIND[i.kind] || i.kind)}</span>
      <p>${esc(i.text)}</p><p class="small faint">Based on: ${i.basis.map((b) => esc(b.label)).join(" · ")}</p></li>`).join("");
    E.notice.hidden = !a.notice; E.notice.textContent = a.notice || "";
    state("result");
  }

  let lastBody = null;
  async function compare() {
    if (!MTC.requireLogin("compare titles")) return;
    if (comparing) return;
    E.goErr.textContent = "";
    if (selected.length < MIN) { E.goErr.textContent = `Choose at least ${MIN} titles to compare.`; E.q.focus(); return; }
    if (!validateQuestion()) { E.question.focus(); return; }
    comparing = true; E.go.disabled = true; picker.setAttribute("aria-busy", "true");
    lastBody = { titles: selected.map((s) => ({ id: s.id, type: s.mediaType })), question: E.question.value.trim() };

    E.out.hidden = false; E.provider.innerHTML = ""; E.catNote.hidden = true; state("loading");
    const reduce = window.matchMedia && matchMedia("(prefers-reduced-motion: reduce)").matches;
    E.out.scrollIntoView({ behavior: reduce ? "auto" : "smooth", block: "start" });

    let waitEl = null;                                         // after about 20 s: a status line saying that a long wait is expected; removed when the request ends
    const wait = AI.waitNote((t) => {
      if (t) {
        if (!waitEl) { waitEl = document.createElement("p"); waitEl.className = "small muted"; waitEl.setAttribute("role", "status"); E.region.insertBefore(waitEl, E.loading); }
        waitEl.textContent = t;
      } else if (waitEl) { waitEl.remove(); waitEl = null; }
    });
    let res;
    try { res = await MTC.api("/api/ai/compare", { method: "POST", body: lastBody, headers: wait.headers, timeout: 150000 }); }    // 150 s: a CPU-only local model can need over a minute;  the first comparison can need several TMDB calls
    finally { wait.stop(); comparing = false; E.go.disabled = false; picker.removeAttribute("aria-busy"); }

    if (res.ok) {                                              // checked and drawn under try/catch: a bad answer shows an error, never an endless skeleton
      AI.present("AI Discovery (compare)", res.data, AI.shape.compare, () => { render(res.data); E.outH.focus({ preventScroll: true }); },
        (message) => { E.errorText.textContent = message; state("error"); });
      return;
    }
    if (res.status === 400) { state("error"); E.error.hidden = true; E.out.hidden = true; E.goErr.textContent = res.error; return; }   // the server rejected the request itself: show it by the button (the loading state still ends)
    if (res.status === 401) { E.errorText.textContent = "Your session has ended. Please log in again, then press Compare."; state("error"); return; }
    E.errorText.textContent = res.error || "Please try again in a moment."; state("error");
  }
  E.go.addEventListener("click", compare);
  E.retry.addEventListener("click", () => { if (lastBody) compare(); });
  C.bindImageFallback(E.hits); C.bindImageFallback(E.chips); C.bindImageFallback(E.tableWrap);

  renderSelected();
  search("");                                                  // popular titles to start from
})();
