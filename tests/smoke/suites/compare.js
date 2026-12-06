"use strict";
// Smoke suite for AI Discovery > Compare. Live TMDB data changes, so it never asserts a title: only structure, behaviour, wording
// rules (no verdicts, no zeros for missing data), accessibility attributes and layout.
const path = require("path");
const { call, signIn, noHorizontalScroll, smallTargets, checkNavReachable, checkA11y } = require("../lib/common");
const { sleep } = require("../lib/cdp");

const VERDICT = /\b(better|worse|best|worst|winner|masterpiece)\b/i;
const shotPath = (ctx, name) => path.join(ctx.out, "screenshots", `${ctx.label}-compare-${ctx.phase}-${name}.png`);
const HITS_READY = "document.querySelectorAll('#cmp-hits .cmp-hit:not(.skeleton-hit)').length > 0 || !document.querySelector('#cmp-hits-empty').hidden || !document.querySelector('#cmp-hits-error').hidden";
const OUT_READY = "!document.querySelector('#cmp-result').hidden || !document.querySelector('#cmp-error').hidden || document.querySelector('#cmp-go-error').textContent !== ''";

/** Runs in the page: a structural snapshot of the selection and of the comparison table. */
function snap() {
  const q = (s) => document.querySelector(s);
  const shown = (e) => !!e && !e.hidden && e.getClientRects().length > 0;
  const rows = [...document.querySelectorAll("#cmp-table-wrap tr.cmp-row")].map((r) => ({
    key: r.dataset.key, rel: (r.querySelector(".cmp-rel") || {}).textContent.trim(), label: r.querySelector("th").childNodes[0].textContent.trim(),
    cells: [...r.querySelectorAll("td")].map((c) => ({ text: c.textContent.trim(), title: c.dataset.title, na: c.classList.contains("is-na"), leader: c.classList.contains("is-leader"), badge: (c.querySelector(".cmp-badge") || {}).textContent || "" })),
  }));
  const table = q("#cmp-table-wrap table");
  const after = (td) => getComputedStyle(td, "::before").content;
  return {
    hits: document.querySelectorAll("#cmp-hits .cmp-hit:not(.skeleton-hit)").length, hitBusy: q("#cmp-hits").getAttribute("aria-busy"),
    hitsEmpty: shown(q("#cmp-hits-empty")), hitsError: shown(q("#cmp-hits-error")), hitsErrorText: q("#cmp-hits-error-text").textContent.trim(), hitsEmptyText: q("#cmp-hits-empty-text").textContent.trim(),
    addStates: [...document.querySelectorAll("#cmp-hits [data-add]")].map((b) => (b.disabled ? "off:" : "on:") + b.textContent.trim()),
    addNamed: [...document.querySelectorAll("#cmp-hits [data-add]")].every((b) => (b.getAttribute("aria-label") || "").length > 5),
    chips: [...document.querySelectorAll("#cmp-chips .cmp-chip")].map((c) => c.querySelector("b").textContent), count: q("#cmp-sel-count").textContent.trim(), hint: q("#cmp-sel-hint").textContent.trim(),
    removeNamed: [...document.querySelectorAll("#cmp-chips [data-remove]")].every((b) => /^Remove .+ from the comparison$/.test(b.getAttribute("aria-label") || "")),
    seg: [...document.querySelectorAll("#cmp-type-seg button")].map((b) => `${b.dataset.type}:${b.getAttribute("aria-pressed")}:${b.disabled ? "off" : "on"}`).join(), lock: shown(q("#cmp-lock")),
    status: q("#cmp-search-status").textContent.trim(), goErr: q("#cmp-go-error").textContent.trim(), qErr: q("#cmp-question-error").textContent.trim(),
    outHidden: q("#cmp-output").hidden, busy: q("#cmp-region").getAttribute("aria-busy"), loading: shown(q("#cmp-loading")), result: shown(q("#cmp-result")),
    error: shown(q("#cmp-error")), errorText: q("#cmp-error-text").textContent.trim(), retry: shown(q("#cmp-retry")), goDisabled: q("#cmp-go").disabled,
    provider: q("#cmp-provider").textContent.trim(), badgeChildren: q("#cmp-provider").children.length,
    summary: q("#cmp-summary").textContent.trim(), notice: shown(q("#cmp-notice")) ? q("#cmp-notice").textContent.trim() : null,
    qaShown: shown(q("#cmp-qa")), qaText: q("#cmp-qa").textContent.trim(), qaHasHtml: !!q("#cmp-qa b, #cmp-qa script, #cmp-qa img"),
    insights: [...document.querySelectorAll("#cmp-insights li")].map((l) => ({ kind: l.querySelector(".chip").textContent.trim(), text: l.querySelector("p").textContent.trim(), basis: l.querySelectorAll("p")[1].textContent.trim() })),
    caveat: q("#cmp-caveat").textContent.trim(), legend: shown(q("#cmp-legend")),
    table: table ? {
      role: table.getAttribute("role"), caption: !!table.querySelector("caption"), headCols: table.querySelectorAll("thead th").length,
      scopes: [...table.querySelectorAll("th")].every((t) => t.hasAttribute("scope")), rowRoles: [...table.querySelectorAll("tr")].every((t) => t.getAttribute("role") === "row"),
      groups: [...table.querySelectorAll(".cmp-group-h")].map((g) => g.textContent.trim()),
      theadHidden: (() => { const r = table.querySelector("thead").getBoundingClientRect(); return r.width <= 2 && r.height <= 2; })(),
      cellDisplay: getComputedStyle(table.querySelector("tr.cmp-row td")).display, labels: [...table.querySelectorAll("tr.cmp-row td")].map((td) => after(td)).slice(0, 3),
      outside: [...table.querySelectorAll("td, th")].filter((e) => { const r = e.getBoundingClientRect(); return r.right > window.innerWidth + 1 || r.left < -1; }).length,
    } : null,
    rows, focus: document.activeElement && (document.activeElement.id || document.activeElement.getAttribute("aria-label") || document.activeElement.tagName),
  };
}

async function waitHits(page, timeout = 60000) { return (await page.waitFor(HITS_READY, timeout, 150)) !== false && (await page.waitFor("document.querySelector('#cmp-hits').getAttribute('aria-busy') !== 'true'", 20000, 100)) !== false; }
async function waitOut(page, timeout = 90000) { return (await page.waitFor(OUT_READY, timeout, 150)) !== false && (await page.waitFor("document.querySelector('#cmp-region').getAttribute('aria-busy') === 'false'", 10000, 100)) !== false; }
const addHit = (page, i) => page.ev(`document.querySelector('#cmp-hits .cmp-hit:nth-child(${i}) [data-add]').click()`);

async function search(page, text) {
  await page.typeInto("#cmp-q", text);
  await page.ev("document.querySelector('#cmp-search-form').requestSubmit()");
  await sleep(150);
  return waitHits(page);
}

// ===========================================================================================================================
async function mainPhase(ctx) {
  const { page, rec, base, width, mobile } = ctx;
  const stacked = width <= 760;

  // ---- 1. public page ----
  console.log("  [1] public page and search");
  rec.record("page opens", await page.goto(base, "/AIDiscovery/Compare"));
  rec.record("popular titles load by themselves", await waitHits(page));
  const p = await call(page, snap);
  const pub = await call(page, () => ({
    title: document.title, auth: document.body.dataset.auth, h1: document.querySelector("h1").textContent.replace(/\s+/g, " "),
    tabs: [...document.querySelectorAll(".ai-nav > *")].map((t) => `${t.tagName}${t.getAttribute("aria-current") ? ":current" : ""}`).join(),
    note: (document.querySelector(".note.sim") || {}).textContent || "", hint: document.body.textContent.includes("You will be asked to log in first"),
    labels: ["cmp-q", "cmp-question"].every((id) => !!document.querySelector(`label[for=${id}]`)), live: !!document.querySelector("#cmp-search-status[aria-live=polite]"),
  }));
  rec.record("title says Compare; visitor session", /Compare/.test(pub.title) && pub.auth === "0", pub.title);
  rec.record("tabs: Mood and For you are links, Compare is current, Chat is a link", pub.tabs === "A,A,A:current,A", pub.tabs);
  rec.record("top note: demo, rule-based, not a language model", /Demo AI/.test(pub.note) && /not a language model/.test(pub.note));
  rec.record("search and question fields are labelled; status is a polite live region; visitor hint shown", pub.labels && pub.live && pub.hint);
  rec.record("popular list: 1 to 8 films, each with a named Add button", p.hits >= 1 && p.hits <= 8 && p.addNamed && p.addStates.every((s) => s === "on:Add"), p.addStates.join());
  rec.record("selection starts empty with an instruction; the results area is hidden", p.chips.length === 0 && /Add at least 2 titles/.test(p.hint) && p.outHidden && p.count === "(0 of 3)");
  rec.record("type: Movies pressed, TV series available; no lock note", /^movie:true:on,tv:false:on$/.test(p.seg) && !p.lock, p.seg);
  rec.record("no horizontal scroll", await noHorizontalScroll(page));
  await checkNavReachable(page, rec, width, "a[data-nav=ai]", "AI Discovery");
  await checkA11y(page, rec, "compare page");
  if (mobile) rec.record("touch: Search, Add, type and Compare controls are at least 40px tall", (await call(page, smallTargets, ["#cmp-search-btn", "#cmp-hits [data-add]", "#cmp-type-seg button", "#cmp-go"], 40)).length === 0);
  await page.shot(shotPath(ctx, "01-public"));

  // search states
  const loading = await page.ev(`(() => { const i = document.querySelector('#cmp-q'); i.value = 'matrix'; document.querySelector('#cmp-search-form').requestSubmit();
    return { busy: document.querySelector('#cmp-hits').getAttribute('aria-busy'), sk: document.querySelectorAll('#cmp-hits .skeleton-hit').length, status: document.querySelector('#cmp-search-status').textContent }; })()`);
  rec.record("search loading state: placeholders, aria-busy, status text", loading.busy === "true" && loading.sk > 0 && /Searching for/.test(loading.status), JSON.stringify(loading));
  await waitHits(page);
  const found = await call(page, snap);
  rec.record("search results: films only, the status says how many were found", found.hits >= 1 && /result/.test(found.status) && !found.hitsEmpty && !found.hitsError, found.status);
  await search(page, "zzzqqqxxyy");
  const none = await call(page, snap);
  rec.record("no results: a clear empty state (not an error), no list", none.hitsEmpty && !none.hitsError && none.hits === 0 && /No .* match/.test(none.hitsEmptyText), none.hitsEmptyText);
  rec.record("no results: no horizontal scroll", await noHorizontalScroll(page));
  await page.shot(shotPath(ctx, "02-no-results"));
  await page.typeInto("#cmp-q", "m");
  await page.ev("document.querySelector('#cmp-search-form').requestSubmit()");
  await sleep(300);
  rec.record("one character is not searched: the status asks for at least 2", /at least 2 characters/.test((await call(page, snap)).status));

  // search failure, then retry
  page.allow(503, "/api/titles/browse");
  await page.mockResponse("/api/titles/browse", 503, { error: "Movie and TV data is temporarily unavailable. Please try again in a moment." });
  await search(page, "inception");
  const sErr = await call(page, snap);
  rec.record("search error (simulated 503): friendly message with a Try again button, no list", sErr.hitsError && /temporarily unavailable/.test(sErr.hitsErrorText) && sErr.hits === 0);
  await page.clearMock();
  await page.click("#cmp-hits-retry");
  rec.record("Try again recovers the search", await waitHits(page) && (await call(page, snap)).hits >= 1);

  // ---- 2. the type switch and selection rules ----
  console.log("  [2] selection");
  await search(page, "");
  await page.click("#cmp-type-seg button[data-type=tv]");
  await waitHits(page);
  const tv = await call(page, snap);
  rec.record("switching to TV series shows series and marks it pressed", /^movie:false:on,tv:true:on$/.test(tv.seg) && tv.hits >= 1 && /series/.test(tv.status), tv.seg + " / " + tv.status);
  await page.click("#cmp-type-seg button[data-type=movie]");
  await waitHits(page);

  await addHit(page, 1);
  const one = await call(page, snap);
  rec.record("adding a title: it appears as a chip, the count updates, the button says Added and is disabled", one.chips.length === 1 && one.count === "(1 of 3)" && one.addStates[0] === "off:Added", one.addStates.join());
  rec.record("one title: the hint asks for one more; the other type is locked with an explanation", /Add 1 more title/.test(one.hint) && /^movie:true:on,tv:false:off$/.test(one.seg) && one.lock, one.seg);
  rec.record("remove buttons are named after the title", one.removeNamed);
  await page.click("#cmp-go");
  const lg = await page.waitFor("(() => { const d = document.getElementById('login-dialog'); return !!d && d.open; })()", 5000);
  rec.record("logged out: Compare opens the login dialog and sends nothing", lg !== false && !page.posts.some((u) => u.includes("/api/ai/compare")));
  await page.key("Escape"); await sleep(300);

  await addHit(page, 2); await addHit(page, 3);
  const three = await call(page, snap);
  rec.record("three titles is the limit: the remaining Add buttons say so and are disabled", three.chips.length === 3 && three.count === "(3 of 3)" && three.addStates.slice(3).every((s) => s === "off:Limit reached"), three.addStates.join());
  await page.ev("document.querySelector('#cmp-chips .cmp-chip:nth-child(2) [data-remove]').click()");
  const two = await call(page, snap);
  rec.record("removing a title updates the chips and the count, re-enables Add, and keeps focus on the page's controls", two.chips.length === 2 && two.count === "(2 of 3)" && two.addStates.some((s) => s === "on:Add") && /Remove .* from the comparison|cmp-q/.test(two.focus || ""), two.focus);
  await checkA11y(page, rec, "selection");
  await page.shot(shotPath(ctx, "03-selected"));

  // ---- 3. validation, sign in, compare ----
  console.log("  [3] sign in and validate");
  if (!(await signIn(page, base, rec, ctx.login))) return;
  await page.goto(base, "/AIDiscovery/Compare");
  await waitHits(page);
  rec.record("a member sees no 'asked to log in' hint", !(await page.ev("document.body.textContent.includes('You will be asked to log in first')")));
  await addHit(page, 1);
  const before = page.posts.length;
  await page.click("#cmp-go");
  const v1 = await call(page, snap);
  rec.record("one title: 'Choose at least 2 titles' next to the button, nothing is sent", /Choose at least 2 titles/.test(v1.goErr) && page.posts.length === before && v1.outHidden, v1.goErr);
  await addHit(page, 2);
  await page.ev("(() => { const q = document.querySelector('#cmp-question'); q.value = 'x'.repeat(301); q.dispatchEvent(new Event('input', { bubbles: true })); })()");
  await page.click("#cmp-go");
  const v2 = await call(page, snap);
  rec.record("question over 300 characters: message under the box (role alert), field marked invalid, nothing is sent", /300 characters/.test(v2.qErr) && page.posts.length === before && (await page.ev("document.querySelector('#cmp-question').getAttribute('aria-invalid')")) === "true");
  await page.typeInto("#cmp-question", "");

  // ---- 4. a real comparison of two films ----
  console.log("  [4] compare two films");
  const loadingState = await page.ev(`(() => { document.querySelector('#cmp-go').click(); const q = (s) => document.querySelector(s);
    return { shown: !q('#cmp-output').hidden, busy: q('#cmp-region').getAttribute('aria-busy'), skeleton: q('#cmp-loading').getClientRects().length > 0, disabled: q('#cmp-go').disabled }; })()`);
  rec.record("loading state (captured in the same tick): results area open, aria-busy, skeleton, button disabled", loadingState.shown && loadingState.busy === "true" && loadingState.skeleton && loadingState.disabled, JSON.stringify(loadingState));
  rec.record("the comparison arrives", await waitOut(page));
  const r = await call(page, snap);
  rec.record("result is shown: no error, no loading, button enabled, focus moved to the results heading", r.result && !r.error && !r.loading && !r.goDisabled && r.busy === "false" && r.focus === "cmp-out-h");
  rec.record("the provider badge is the only label: 'Demo AI'", r.provider === "Demo AI" && r.badgeChildren === 1, r.provider);
  const T = r.table;
  rec.record("table: real table semantics (role, caption, scoped headers, row roles), one column per title", !!T && T.role === "table" && T.caption && T.scopes && T.rowRoles && T.headCols === 3, JSON.stringify(T && { role: T.role, caption: T.caption, cols: T.headCols }));
  rec.record("table: grouped (Basics, Ratings, People, Story at least) and has the core rows", ["Basics", "Ratings", "People", "Story"].every((g) => T.groups.includes(g)) && ["release", "genres", "length", "tmdb_score", "credits", "cast", "story"].every((k) => r.rows.some((x) => x.key === k)), T.groups.join());
  rec.record("table: TMDB score and community rating are separate rows", r.rows.some((x) => x.key === "tmdb_score") && r.rows.some((x) => x.key === "community_rating"));
  rec.record("every row states how the titles relate (Same, Overlap, Differs, Only one title has data, Not available) and has one cell per title",
    r.rows.every((x) => /^[✓≈≠•–]\s*(Same|Overlap|Differs|Only one title has data|Not available)/.test(x.rel) && x.cells.length === 2), r.rows.map((x) => x.key + ":" + x.rel).join(" "));
  rec.record("cells name their title (used by the phone layout) and the table matches the selection", r.rows.every((x) => x.cells.every((c, i) => c.title === r.chips[i])), r.chips.join());
  rec.record("missing data is 'Not available' / 'Not rated' / 'No ratings yet', never a zero", r.rows.every((x) => x.cells.every((c) => !/^(0|0 min|0\.0\/10|0\.0\/5|\$0)$/.test(c.text) && (!c.na || /Not available|Not rated|No ratings yet/.test(c.text)))));
  rec.record("a highlighted 'higher' value appears only on comparable metrics and says so in words", r.rows.every((x) => x.cells.every((c) => !c.leader || (["tmdb_score", "community_rating", "revenue"].includes(x.key) && /^Higher /.test(c.badge)))), JSON.stringify(r.rows.flatMap((x) => x.cells.filter((c) => c.leader).map((c) => x.key + ":" + c.badge))));
  rec.record("a length or release row never names a 'better' title", r.rows.filter((x) => ["length", "release", "budget"].includes(x.key)).every((x) => x.cells.every((c) => !c.leader)));
  rec.record("the legend explains Same, Overlap, Differs and Not available", r.legend);
  rec.record("AI analysis: a summary naming the compared titles", r.summary.length > 30 && /Compared 2 films/.test(r.summary), r.summary.slice(0, 80));
  rec.record("observations each show a kind and the facts they are based on", r.insights.length >= 1 && r.insights.every((i) => /^(Similarity|Difference|Trade-off)$/.test(i.kind) && /^Based on: \S/.test(i.basis) && i.text.length > 10), JSON.stringify(r.insights.map((i) => i.kind)));
  rec.record("no verdict language in the summary or the observations", !VERDICT.test(r.summary + " " + r.insights.map((i) => i.text).join(" ")));
  rec.record("the caveat states that no overall winner is declared and that the two scales are never mixed", /No overall winner/.test(r.caveat) && /never mixed/.test(r.caveat));
  rec.record("no unverifiable-text notice for the demo's own output", !r.notice || !/could not be checked/.test(r.notice), r.notice);
  if (stacked) {
    rec.record("PHONE layout: the table becomes stacked cards (no sideways scroll), the header row is visually hidden and every value is labelled with its title",
      T.cellDisplay === "block" && T.theadHidden && T.labels.every((l) => l && l !== "none" && l !== "normal"), JSON.stringify({ d: T.cellDisplay, h: T.theadHidden, l: T.labels }));
  } else {
    rec.record("DESKTOP/TABLET layout: a real table with a header row of the titles", T.cellDisplay === "table-cell" && !T.theadHidden, T.cellDisplay);
  }
  rec.record("nothing in the table extends past the viewport; no horizontal scroll", T.outside === 0 && (await noHorizontalScroll(page)), String(T.outside));
  await checkA11y(page, rec, "comparison result");
  await page.shot(shotPath(ctx, "04-result-two"));

  // ---- 5. three titles and a question ----
  console.log("  [5] three titles and a question");
  await page.ev("window.scrollTo(0, 0)");
  await addHit(page, 3);
  await page.typeInto("#cmp-question", "Which one is the shortest? <b>bold</b>");
  await page.key("Enter", { ctrl: true });
  rec.record("Ctrl+Enter in the question box starts the comparison", await waitOut(page));
  const r3 = await call(page, snap);
  rec.record("three titles: three value columns in every row", r3.result && r3.table.headCols === 4 && r3.rows.every((x) => x.cells.length === 3));
  rec.record("the question is shown back with an answer, as plain text (markup is not interpreted)", r3.qaShown && !r3.qaHasHtml && r3.qaText.includes("<b>bold</b>") && r3.qaText.length > 40, r3.qaText.slice(0, 120));
  rec.record("the answer only restates table facts and uses no verdict words", !VERDICT.test(r3.qaText.replace(/Which one is the shortest\? <b>bold<\/b>/, "")));
  rec.record("three titles: no horizontal scroll", r3.table.outside === 0 && (await noHorizontalScroll(page)));
  await page.shot(shotPath(ctx, "05-result-three"));

  // ---- 6. failures ----
  console.log("  [6] error states");
  page.allow(503, "/api/ai/compare"); page.allow(400, "/api/ai/compare");
  await page.mockResponse("/api/ai/compare", 503, { error: "Movie and TV data is temporarily unavailable, so we could not find titles. Please try again in a moment." });
  await page.click("#cmp-go");
  await waitOut(page);
  const e1 = await call(page, snap);
  rec.record("ERROR (simulated 503): friendly message, no technical detail, Try again shown, button enabled, old results hidden", e1.error && /temporarily unavailable/.test(e1.errorText) && !/Exception|stack|token/i.test(e1.errorText) && e1.retry && !e1.goDisabled && !e1.result && e1.busy === "false");
  rec.record("ERROR: no horizontal scroll and the page stays usable", await noHorizontalScroll(page));
  await checkA11y(page, rec, "comparison error");
  await page.shot(shotPath(ctx, "06-error"));
  const posts = page.posts.length;
  await page.click("#cmp-retry");
  await waitOut(page);
  rec.record("Try again sends the request again (and shows the error again while it fails)", page.posts.length === posts + 1 && (await call(page, snap)).error);
  await page.mockResponse("/api/ai/compare", 400, { error: "Compare films with films, or TV series with TV series." });
  await page.click("#cmp-go");
  await waitOut(page);
  const e2 = await call(page, snap);
  rec.record("a server-side 400 is shown next to the button (role alert) and the results area is closed", /films with films/.test(e2.goErr) && e2.outHidden);
  await page.clearMock();
  await page.click("#cmp-go");
  rec.record("TRANSITION error -> success: the comparison returns", await waitOut(page) && (await call(page, snap)).result);
}

// ===========================================================================================================================
async function outagePhase(ctx) {
  const { page, rec, base } = ctx;
  console.log("  [7] TMDB unavailable");
  if (!(await signIn(page, base, rec, ctx.login))) return;
  page.allow(503, "/api/titles/browse"); page.allow(503, "/api/ai/compare"); page.allow(401, "/api/");
  await page.goto(base, "/AIDiscovery/Compare");
  rec.record("the page settles (a list or a friendly error), it never hangs", await waitHits(page));
  const s = await call(page, snap);
  rec.record("either cached popular titles or a friendly error with Try again: never a crash",
    (s.hits > 0) || (s.hitsError && /temporarily unavailable/.test(s.hitsErrorText)) || s.hitsEmpty, s.hitsError ? s.hitsErrorText : `${s.hits} cached titles`);
  rec.record("no technical details are shown", !/Exception|rejected|401|stack|token/i.test(s.hitsErrorText + s.hitsEmptyText + s.status));
  rec.record("no horizontal scroll", await noHorizontalScroll(page));
  if (s.hits >= 2) {
    await addHit(page, 1); await addHit(page, 2);
    await page.click("#cmp-go");
    await waitOut(page);
    const o = await call(page, snap);
    rec.record("compare during the outage: a result (served from the cache) or a friendly error, never a crash", o.result || (o.error && /temporarily unavailable|could not/.test(o.errorText) && o.retry), o.error ? o.errorText : "served from cache");
    rec.record("no technical details after the attempt", !/Exception|rejected|stack|token/i.test(o.errorText));
  }
  await checkA11y(page, rec, "outage");
  await page.shot(shotPath(ctx, "07-outage"));
}

module.exports = { name: "compare", run: (ctx) => (ctx.phase === "outage" ? outagePhase(ctx) : mainPhase(ctx)) };
