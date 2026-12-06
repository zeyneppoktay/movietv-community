/* AI Discovery: Mood & Content Discovery. The request goes to POST /api/ai/mood (login is enforced on the server; the login
   dialog here is only a courtesy). Every title in the answer is a real catalog record, so the usual Add to watchlist button works. */
(function () {
  "use strict";
  const MTC = window.MTC, esc = MTC.esc, C = MTC.catalog, AI = MTC.ai;
  const form = document.getElementById("mood-form"); if (!form) return;
  const $ = (s) => document.querySelector(s);
  const MAX = 400;
  const ta = $("#prompt"), err = $("#prompt-error"), count = $("#char-count"), submit = $("#mood-submit"), hideSeen = $("#hide-seen");
  const typeBtns = Array.from(document.querySelectorAll("#type-seg button")), chips = Array.from(document.querySelectorAll("#chips .chip"));
  const R = {
    box: $("#mood-results"), head: $("#res-h"), provider: $("#res-provider"), echo: $("#res-echo"), understood: $("#res-understood"),
    catNote: $("#res-catalog-note"), notice: $("#res-notice"), region: $("#res-region"), count: $("#res-count"), grid: $("#res-grid"),
    empty: $("#res-empty"), emptyText: $("#res-empty-text"), error: $("#res-error"), errorText: $("#res-error-text"), retry: $("#res-retry"),
  };
  let type = "both", busy = false;

  // ---------- the request box ----------
  const hasPhrase = (p) => ta.value.toLowerCase().includes(p.toLowerCase());
  function syncBox() {
    count.textContent = `${ta.value.length} / ${MAX}`;
    chips.forEach((b) => b.setAttribute("aria-pressed", String(hasPhrase(b.dataset.phrase))));
  }
  ta.addEventListener("input", () => { syncBox(); if (err.textContent) validate(false); });
  ta.addEventListener("keydown", (e) => { if ((e.ctrlKey || e.metaKey) && e.key === "Enter") { e.preventDefault(); form.requestSubmit(); } });

  typeBtns.forEach((b) => b.addEventListener("click", () => {
    type = b.dataset.type;
    typeBtns.forEach((x) => x.setAttribute("aria-pressed", String(x === b)));
  }));

  chips.forEach((b) => b.addEventListener("click", () => {
    const phrase = b.dataset.phrase;
    if (hasPhrase(phrase)) {                                   // toggle off: remove the phrase and its separator
      const re = new RegExp("(,\\s*)?" + phrase.replace(/[.*+?^${}()|[\]\\]/g, "\\$&") + "(\\s*,)?", "i");
      ta.value = ta.value.replace(re, (m, before, after) => (before && after ? ", " : "")).replace(/^\s*,\s*|\s*,\s*$/g, "").trim();
    } else {
      const base = ta.value.trim().replace(/[.,;\s]+$/, "");
      const next = (base ? base + ", " : "") + phrase;
      if (next.length > MAX) { MTC.toast(`That would make your request longer than ${MAX} characters.`); return; }
      ta.value = next;
    }
    syncBox(); if (err.textContent) validate(false);
  }));

  document.querySelectorAll("#examples .example").forEach((b) => b.addEventListener("click", () => {
    document.querySelectorAll("#examples .example").forEach((x) => x.classList.toggle("on", x === b));
    ta.value = b.dataset.text; syncBox(); validate(false); ta.focus();
  }));

  function validate(show) {
    const v = ta.value.trim(); let msg = "";
    if (!v) msg = "Describe what you want to watch before searching.";
    else if (v.length > MAX) msg = `Please keep your request to ${MAX} characters.`;
    err.textContent = msg; ta.setAttribute("aria-invalid", String(!!msg));
    if (msg && show) ta.focus();
    return !msg;
  }

  // ---------- the results area ----------
  function show(state) {                                       // loading | list | empty | error
    R.region.setAttribute("aria-busy", String(state === "loading"));
    if (state === "empty" || state === "error") R.grid.innerHTML = "";   // no stale skeleton placeholders once loading has ended
    R.grid.hidden = !(state === "loading" || state === "list");
    R.empty.hidden = state !== "empty";
    R.error.hidden = state !== "error";
  }

  function resetNotes() {
    R.echo.innerHTML = ""; R.echo.hidden = true;                // an empty request box must never show as a bar
    R.understood.textContent = ""; R.provider.innerHTML = "";
    R.catNote.hidden = true; R.notice.hidden = true; R.count.textContent = "";
  }

  function echo(payload) {
    const prompt = ((payload && payload.prompt) || "").trim();
    R.echo.hidden = !prompt;                                    // shown only while it has text to show
    if (!prompt) { R.echo.innerHTML = ""; return; }
    const t = payload.type === "movie" ? "Movies" : payload.type === "tv" ? "TV series" : "Movies + TV";
    R.echo.innerHTML = `<div style="flex:1"><div class="small muted">Your request · ${t}${payload.hideSeen ? " · hiding titles you have seen" : ""}</div><q>${esc(prompt)}</q></div>`;
  }

  function render(d, payload) {
    R.provider.innerHTML = AI.providerLine(d.provider);
    echo(payload);
    R.understood.textContent = AI.understood(d.interpretation, d.provider.isMock);
    R.catNote.hidden = !d.catalogNotice; R.catNote.textContent = d.catalogNotice || ""; R.catNote.classList.toggle("is-sample", !!d.isSample);
    R.notice.hidden = !d.notice; R.notice.textContent = d.notice || "";

    const n = d.items.length;
    if (!n) {
      show("empty");
      R.emptyText.textContent = d.notice || "Try describing it differently, or pick a mood chip.";
      R.notice.hidden = true;                                  // the same sentence is already shown in the empty state
      R.count.textContent = "";
      return;
    }
    let line = `${n} title${n === 1 ? "" : "s"} chosen from ${d.candidateCount} real catalog title${d.candidateCount === 1 ? "" : "s"}`;
    if (d.hiddenSeenCount) line += ` · ${d.hiddenSeenCount} hidden because you have already seen ${d.hiddenSeenCount === 1 ? "it" : "them"}`;
    R.count.textContent = line;
    R.grid.innerHTML = d.items.map(AI.resultCard).join("");
    show("list");
    document.dispatchEvent(new CustomEvent("mtc:cards", { detail: { root: R.grid } }));   // syncs the watchlist buttons
  }

  function showError(message) {
    resetNotes(); show("error"); document.dispatchEvent(new CustomEvent("mtc:mood", { detail: null }));
    R.errorText.textContent = message || "Please try again in a moment.";
  }

  let lastPayload = null;
  async function run() {
    if (!MTC.requireLogin("use AI Discovery")) return;
    if (busy || !validate(true)) return;
    busy = true; submit.disabled = true; form.setAttribute("aria-busy", "true");
    const payload = { prompt: ta.value.trim(), type: type === "both" ? "" : type, hideSeen: hideSeen.checked };
    lastPayload = payload;

    R.box.hidden = false; resetNotes(); echo(payload); document.dispatchEvent(new CustomEvent("mtc:mood", { detail: null }));
    R.grid.innerHTML = C.skeletons(8); show("loading"); R.count.textContent = "Finding titles…";
    const reduce = window.matchMedia && matchMedia("(prefers-reduced-motion: reduce)").matches;
    R.box.scrollIntoView({ behavior: reduce ? "auto" : "smooth", block: "start" });

    const wait = AI.waitNote((t) => { R.count.textContent = t || ""; });   // after about 20 s: say that a long wait is expected; cleared when the request ends
    let res;
    try { res = await MTC.api("/api/ai/mood", { method: "POST", body: payload, headers: wait.headers, timeout: 150000 }); }   // 150 s: a CPU-only local model can need over a minute;  the first search can take several TMDB calls
    finally { wait.stop(); busy = false; submit.disabled = false; form.removeAttribute("aria-busy"); }

    if (res.ok) {                                              // checked and drawn under try/catch: a bad answer shows an error, never an endless skeleton
      AI.present("AI Discovery (mood)", res.data, AI.shape.mood, () => { render(res.data, payload); R.head.focus({ preventScroll: true }); document.dispatchEvent(new CustomEvent("mtc:mood", { detail: res.data.interpretation })); }, showError);
      return;
    }
    if (res.status === 400) {                                  // the server rejected the request itself: show it next to the box
      R.region.setAttribute("aria-busy", "false"); R.grid.innerHTML = ""; R.count.textContent = "";   // the loading state ends here too
      R.box.hidden = true; err.textContent = res.error; ta.setAttribute("aria-invalid", "true"); ta.focus(); return;
    }
    if (res.status === 401) { showError("Your session has ended. Please log in again, then press Discover."); return; }
    showError(res.error);
  }

  form.addEventListener("submit", (e) => { e.preventDefault(); run(); });
  R.retry.addEventListener("click", () => { if (lastPayload) run(); });
  C.bindImageFallback(R.grid);
  syncBox();
})();
