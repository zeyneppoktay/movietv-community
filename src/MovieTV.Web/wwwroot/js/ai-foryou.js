/* AI Discovery: Personalized Recommendations ("For you"). The request goes to POST /api/ai/personalized (login is enforced on the
   server; the login dialog here is only a courtesy). The request carries no user id: the server uses the signed-in member only.
   Every title in the answer is a real catalog record, so the usual Add to watchlist button works. */
(function () {
  "use strict";
  const MTC = window.MTC, esc = MTC.esc, C = MTC.catalog, AI = MTC.ai;
  const form = document.getElementById("fy-form"); if (!form) return;
  const $ = (s) => document.querySelector(s);
  const submit = $("#fy-submit"), typeBtns = Array.from(document.querySelectorAll("#fy-type-seg button"));
  const R = {
    box: $("#fy-results"), head: $("#fy-h"), provider: $("#fy-provider"), taste: $("#fy-taste"), leaning: $("#fy-leaning"), collab: $("#fy-collab"),
    catNote: $("#fy-catalog-note"), notice: $("#fy-notice"), region: $("#fy-region"), count: $("#fy-count"), grid: $("#fy-grid"),
    empty: $("#fy-empty"), emptyText: $("#fy-empty-text"), error: $("#fy-error"), errorText: $("#fy-error-text"), retry: $("#fy-retry"),
    fb: $("#fy-fallback"), fbReason: $("#fy-fallback-reason"), fbGrid: $("#fy-fallback-grid"),
  };
  let type = "both", busy = false;

  typeBtns.forEach((b) => b.addEventListener("click", () => {
    type = b.dataset.type;
    typeBtns.forEach((x) => x.setAttribute("aria-pressed", String(x === b)));
  }));

  function show(state) {                                       // loading | list | empty | error
    R.region.setAttribute("aria-busy", String(state === "loading"));
    if (state === "empty" || state === "error") R.grid.innerHTML = "";   // no stale skeleton placeholders once loading has ended
    R.grid.hidden = !(state === "loading" || state === "list");
    R.empty.hidden = state !== "empty";
    R.error.hidden = state !== "error";
  }

  function resetNotes() {
    R.provider.innerHTML = ""; R.leaning.textContent = ""; R.collab.textContent = ""; R.count.textContent = "";
    R.taste.innerHTML = ""; R.taste.hidden = true; R.catNote.hidden = true; R.notice.hidden = true;
    R.fb.hidden = true; R.fbGrid.innerHTML = ""; R.fbReason.textContent = "";
  }

  const stat = (n, label) => `<div><b>${n}</b><span>${esc(label)}</span></div>`;

  function renderTaste(t) {
    R.taste.innerHTML = stat(t.ratedCount, "rated") + stat(t.watchedCount, "watched") + stat(t.plannedCount, "saved to watch") + stat(t.reviewedCount, "reviewed");
    R.taste.hidden = false;
    const parts = [];
    if (t.topGenres && t.topGenres.length) parts.push(`Leaning towards: ${t.topGenres.join(", ")}`);
    if (t.favoriteGenres && t.favoriteGenres.length) parts.push(`Your favourite genres: ${t.favoriteGenres.join(", ")}`);
    if (t.avoidGenres && t.avoidGenres.length) parts.push(`Avoiding: ${t.avoidGenres.join(", ")}`);
    R.leaning.textContent = parts.join(" · ");
  }

  function render(d) {
    R.provider.innerHTML = AI.providerLine(d.provider);
    renderTaste(d.taste);
    R.collab.textContent = d.collaborative.status || "";
    R.catNote.hidden = !d.catalogNotice; R.catNote.textContent = d.catalogNotice || ""; R.catNote.classList.toggle("is-sample", !!d.isSample);
    R.notice.hidden = !d.notice; R.notice.textContent = d.notice || "";

    const fb = d.fallback || [];
    if (fb.length) {                                           // too little history: popular titles, never scored, never called personal
      R.fbReason.textContent = d.fallbackReason || "";
      R.fbGrid.innerHTML = fb.map(C.card).join("");
      R.fb.hidden = false;
    }

    const n = d.items.length;
    if (!n) {
      show("empty");
      R.emptyText.textContent = d.notice || "Rate a few titles you loved and we will find more like them.";
      R.notice.hidden = true;                                  // the same sentence is already shown in the empty state
      R.count.textContent = "";
    } else {
      let line = `${n} title${n === 1 ? "" : "s"} chosen from ${d.candidateCount} real catalog title${d.candidateCount === 1 ? "" : "s"} you have not seen`;
      if (d.hiddenSeenCount) line += ` · ${d.hiddenSeenCount} left out because you already have ${d.hiddenSeenCount === 1 ? "it" : "them"}`;
      R.count.textContent = line;
      R.grid.innerHTML = d.items.map(AI.resultCard).join("");
      show("list");
    }
    document.dispatchEvent(new CustomEvent("mtc:cards", { detail: { root: R.box } }));   // syncs the watchlist buttons
  }

  function showError(message) {
    resetNotes(); show("error");
    R.errorText.textContent = message || "Please try again in a moment.";
  }

  async function run() {
    if (!MTC.requireLogin("see your recommendations")) return;
    if (busy) return;
    busy = true; submit.disabled = true; form.setAttribute("aria-busy", "true");

    R.box.hidden = false; resetNotes();
    R.grid.innerHTML = C.skeletons(8); show("loading"); R.count.textContent = "Finding titles for you…";

    const wait = AI.waitNote((t) => { R.count.textContent = t || ""; });   // after about 20 s: say that a long wait is expected; cleared when the request ends
    let res;
    try { res = await MTC.api("/api/ai/personalized", { method: "POST", body: { type: type === "both" ? "" : type }, headers: wait.headers, timeout: 150000 }); }   // 150 s: a CPU-only local model can need over a minute;  the first run can take several TMDB calls
    finally { wait.stop(); busy = false; submit.disabled = false; form.removeAttribute("aria-busy"); }

    if (res.ok) {                                              // checked and drawn under try/catch: a bad answer shows an error, never an endless skeleton
      AI.present("AI Discovery (for you)", res.data, AI.shape.personalized, () => { render(res.data); R.head.focus({ preventScroll: true }); }, showError);
      return;
    }
    if (res.status === 401) { showError("Your session has ended. Please log in again, then refresh."); return; }
    showError(res.error);
  }

  // ---------- genre preferences ----------
  const favBox = $("#fy-fav"), avoidBox = $("#fy-avoid"), prefSave = $("#fy-prefs-save"), prefStatus = $("#fy-prefs-status"), prefSummary = $("#fy-prefs-summary");
  const chipsOf = (box) => Array.from(box.querySelectorAll(".chip"));
  const picked = (box) => chipsOf(box).filter((c) => c.getAttribute("aria-pressed") === "true").map((c) => c.dataset.genre);
  const summarise = () => {
    const f = picked(favBox).length, a = picked(avoidBox).length;
    prefSummary.textContent = f || a ? "(" + f + " favourite · " + a + " avoided)" : "(none set)";
  };
  const hasPrefs = (d) => !!d && Array.isArray(d.favorite) && Array.isArray(d.avoid);
  function setPicked(box, names) { chipsOf(box).forEach((c) => c.setAttribute("aria-pressed", String(names.includes(c.dataset.genre)))); }
  function bindChips(box, other) {
    box.addEventListener("click", (e) => {
      const chip = e.target.closest(".chip"); if (!chip) return;
      const on = chip.getAttribute("aria-pressed") !== "true";
      chip.setAttribute("aria-pressed", String(on));
      if (on) { const twin = other.querySelector('.chip[data-genre="' + chip.dataset.genre + '"]'); if (twin) twin.setAttribute("aria-pressed", "false"); }   // never both
      prefStatus.classList.remove("err"); prefStatus.textContent = ""; summarise();
    });
  }
  bindChips(favBox, avoidBox); bindChips(avoidBox, favBox);

  prefSave.addEventListener("click", async () => {
    if (!MTC.requireLogin("save your genre preferences")) return;
    prefSave.disabled = true; prefStatus.classList.remove("err"); prefStatus.textContent = "Saving…";
    const res = await MTC.api("/api/ai/preferences", { method: "PUT", body: { favorite: picked(favBox), avoid: picked(avoidBox) } });
    prefSave.disabled = false;
    if (!res.ok) { prefStatus.classList.add("err"); prefStatus.textContent = res.error || "We could not save your preferences."; return; }
    if (!hasPrefs(res.data)) {                                  // saved, but the answer cannot be shown: say so instead of leaving "Saving…" on screen
      console.error("AI Discovery (preferences): the answer could not be used.", res.data);
      prefStatus.classList.add("err"); prefStatus.textContent = "Your preferences may have been saved, but the page could not read the answer. Please reload the page."; return;
    }
    setPicked(favBox, res.data.favorite); setPicked(avoidBox, res.data.avoid); summarise();
    prefStatus.textContent = "Saved. Updating your recommendations…";
    await run();
    prefStatus.textContent = "Saved.";
  });

  async function loadPrefs() {
    const res = await MTC.api("/api/ai/preferences");
    if (!res.ok) return;
    if (!hasPrefs(res.data)) { console.error("AI Discovery (preferences): the answer could not be used.", res.data); return; }
    setPicked(favBox, res.data.favorite); setPicked(avoidBox, res.data.avoid); summarise();
  }

  form.addEventListener("submit", (e) => { e.preventDefault(); run(); });
  R.retry.addEventListener("click", run);
  C.bindImageFallback(R.grid); C.bindImageFallback(R.fbGrid);
  summarise();
  if (document.body.dataset.auth === "1") { loadPrefs(); run(); }               // a signed-in member sees their recommendations straight away
})();
