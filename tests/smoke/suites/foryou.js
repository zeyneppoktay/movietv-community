"use strict";
// Smoke suite for AI Discovery > For you (Personalized Recommendations). Structure and behaviour only: TMDB data is live, so no
// title is ever asserted. The only fixed ids are the titles the test member RATES as setup data (they are also the titles the fictional
// sample members rated, which is what gives the collaborative part something to find).
const path = require("path");
const { call, signIn, noHorizontalScroll, smallTargets, checkNavReachable, checkA11y, loadAllPosters } = require("../lib/common");

// Setup ratings for the test member (type, TMDB id, stars). Not asserted as output.
const SETUP = [["movie", 278, 5], ["movie", 27205, 4.5], ["movie", 157336, 4], ["movie", 129, 5]];

/** Runs in the page: a structural snapshot of the For you results. */
function snapshot() {
  const q = (s) => document.querySelector(s);
  const shown = (e) => !!e && !e.hidden && e.getClientRects().length > 0;
  const grid = q("#fy-grid"), fb = q("#fy-fallback-grid");
  const cards = [...grid.querySelectorAll(".pcard:not(.skeleton-card)")];
  const fbCards = [...fb.querySelectorAll(".pcard")];
  const stats = [...q("#fy-taste").querySelectorAll("div")].map((d) => ({ n: d.querySelector("b").textContent.trim(), label: d.querySelector("span").textContent.trim() }));
  return {
    n: cards.length, gridChildren: grid.children.length, skeletonNodes: grid.querySelectorAll(".skeleton-card").length, gridHidden: grid.hidden,
    ids: cards.map((c) => `${c.dataset.type}:${c.dataset.id}`), types: [...new Set(cards.map((c) => c.dataset.type))],
    scores: cards.map((c) => parseInt(c.querySelector(".meter .m-label b").textContent, 10)),
    why: cards.map((c) => (c.querySelector(".ai-why") || {}).textContent || ""),
    evidence: cards.map((c) => (c.querySelector(".ai-evidence") || {}).textContent || null),
    signals: cards.map((c) => c.querySelectorAll(".ai-match .chip").length),
    meters: cards.filter((c) => c.querySelector('.meter[role="img"][aria-label]')).length,
    hrefs: cards.map((c) => c.querySelector(".pcard-title a").getAttribute("href")),
    imgs: [...grid.querySelectorAll("img")].map((i) => ({ src: i.src, ok: i.complete && i.naturalWidth > 0 })),
    wlPressed: cards.map((c) => { const b = c.querySelector("[data-wl]"); return b ? b.getAttribute("aria-pressed") : null; }),
    fbN: fbCards.length, fbVisible: shown(q("#fy-fallback")), fbMeters: fb.querySelectorAll(".meter").length, fbReason: q("#fy-fallback-reason").textContent.trim(),
    fbBadge: (q("#fy-fallback-h .chip") || {}).textContent || "", fbHrefs: fbCards.map((c) => c.querySelector(".pcard-title a").getAttribute("href")),
    tasteVisible: shown(q("#fy-taste")), stats, leaning: q("#fy-leaning").textContent.trim(), collab: q("#fy-collab").textContent.trim(),
    badge: { text: q("#fy-provider").textContent.trim(), children: q("#fy-provider").children.length, title: (q("#fy-provider .chip") || { getAttribute: () => null }).getAttribute("title") },
    notice: shown(q("#fy-notice")) ? q("#fy-notice").textContent.trim() : null, catNote: shown(q("#fy-catalog-note")) ? q("#fy-catalog-note").textContent.trim() : null,
    emptyVisible: shown(q("#fy-empty")), emptyText: q("#fy-empty-text").textContent.trim(), emptyLink: (q("#fy-empty a") || {}).getAttribute ? q("#fy-empty a").getAttribute("href") : null,
    errorVisible: shown(q("#fy-error")), errorText: q("#fy-error-text").textContent.trim(), retryVisible: shown(q("#fy-retry")),
    busy: q("#fy-region").getAttribute("aria-busy"), submitDisabled: q("#fy-submit").disabled, formBusy: q("#fy-form").getAttribute("aria-busy"),
    focusId: document.activeElement && document.activeElement.id, resultsHidden: q("#fy-results").hidden, count: q("#fy-count").textContent.trim(),
    cols: !grid.hidden && getComputedStyle(grid).display === "grid" ? getComputedStyle(grid).gridTemplateColumns.split(" ").length : 0,
    outside: [...cards, ...fbCards].filter((c) => { const r = c.getBoundingClientRect(); return r.left < -1 || r.right > window.innerWidth + 1; }).length,
    pressed: [...document.querySelectorAll("#fy-type-seg button")].map((b) => `${b.dataset.type}=${b.getAttribute("aria-pressed")}`).join(),
  };
}

const shotPath = (ctx, name) => path.join(ctx.out, "screenshots", `${ctx.label}-foryou-${ctx.phase}-${name}.png`);
const READY = "!document.querySelector('#fy-results').hidden && document.querySelector('#fy-region').getAttribute('aria-busy') === 'false' && !document.querySelector('#fy-grid .skeleton-card')";

async function ready(ctx, timeout = 90000) {
  const ok = await ctx.page.waitFor(READY, timeout, 150);
  if (ok !== false) await loadAllPosters(ctx.page, "#fy-grid img, #fy-fallback-grid img");
  return ok !== false;
}

async function refresh(ctx) {
  await ctx.page.click("#fy-submit");
  await ctx.page.waitFor("document.querySelector('#fy-submit').disabled === true || !document.querySelector('#fy-grid .skeleton-card')", 3000, 20);
  return ready(ctx);
}

// ===========================================================================================================================
async function mainPhase(ctx) {
  const { page, rec, base, width, mobile } = ctx;

  // ---- 1. public page (logged out) ----
  console.log("  [1] public page");
  rec.record("page opens", await page.goto(base, "/AIDiscovery/ForYou"));
  const pub = await call(page, () => ({
    title: document.title, auth: document.body.dataset.auth, h1: document.querySelector("h1").textContent.replace(/\s+/g, " "),
    tabs: [...document.querySelectorAll(".ai-nav > *")].map((t) => `${t.tagName}${t.getAttribute("aria-current") ? ":current" : ""}:${t.getAttribute("href") || ""}`),
    seg: document.querySelectorAll("#fy-type-seg button").length, note: (document.querySelector(".note.sim") || {}).textContent || "",
    resultsHidden: document.querySelector("#fy-results").hidden, loginHint: document.body.textContent.includes("You will be asked to log in first"),
    navCurrent: (document.querySelector("a[data-nav=ai]") || { getAttribute: () => null }).getAttribute("aria-current"),
    sampleNote: !!document.querySelector(".source-note.is-sample"), button: document.querySelector("#fy-submit").textContent.trim(),
  }));
  rec.record("title mentions For you; visitor session", /For you/.test(pub.title) && pub.auth === "0", pub.title);
  rec.record("hero headline is shown", /Picked for your taste/.test(pub.h1));
  rec.record("tabs: Mood and Compare are links, For you is the current link, Chat is a link",
    pub.tabs.join() === "A:/AIDiscovery,A:current:/AIDiscovery/ForYou,A:/AIDiscovery/Compare,A:/AIDiscovery/Chat", pub.tabs.join());
  rec.record("header AI Discovery link is marked current", pub.navCurrent === "page");
  rec.record("top note states the limitation (fixed rules, not a language model) and mentions similar members", /Demo AI/.test(pub.note) && /fixed rules, not a language model/.test(pub.note) && /members whose ratings resemble yours/.test(pub.note));
  rec.record("3 type buttons; results hidden; visitor hint shown; live catalog (no sample note)", pub.seg === 3 && pub.resultsHidden && pub.loginHint && !pub.sampleNote);
  rec.record("no horizontal scroll", await noHorizontalScroll(page));
  await checkNavReachable(page, rec, width, "a[data-nav=ai]", "AI Discovery");
  await checkA11y(page, rec, "public page");
  if (mobile) {
    const small = await call(page, smallTargets, ["#fy-submit", "#fy-type-seg button", ".nav-toggle"], 40);
    rec.record("touch: main controls are at least 40px tall", small.length === 0, small.join(", "));
  }
  await page.shot(shotPath(ctx, "01-public"));

  // ---- 2. logged out: the button opens the login dialog and sends nothing ----
  console.log("  [2] logged-out button");
  const before = page.posts.length;
  await page.click("#fy-submit");
  const dlg = await page.waitFor("(() => { const d = document.getElementById('login-dialog'); return !!d && d.open; })()", 5000);
  const d = await call(page, () => { const x = document.getElementById("login-dialog"); return x ? { text: x.textContent.replace(/\s+/g, " "), links: [...x.querySelectorAll("a")].map((a) => a.getAttribute("href")) } : null; });
  rec.record("login dialog opens, mentions the action, links to Log in / Register", dlg !== false && !!d && /see your recommendations/.test(d.text) && d.links.some((l) => l.startsWith("/Account/Login")) && d.links.some((l) => l.startsWith("/Account/Register")), d && d.text.slice(0, 80));
  rec.record("no request was sent while logged out", page.posts.length === before);
  await page.key("Escape");
  rec.record("Escape closes the dialog", (await page.waitFor("!document.getElementById('login-dialog')", 3000)) !== false);

  // ---- 2b. logged-out preferences panel ----
  const pp = await call(page, () => ({
    open: document.querySelector("#fy-prefs").open, summary: document.querySelector("#fy-prefs-summary").textContent.trim(),
    fav: document.querySelectorAll("#fy-fav .chip").length, avoid: document.querySelectorAll("#fy-avoid .chip").length,
    pressed: document.querySelectorAll("#fy-prefs [aria-pressed=true]").length,
    groups: ["#fy-fav", "#fy-avoid"].map((s) => document.querySelector(s).getAttribute("role") + ":" + !!document.getElementById(document.querySelector(s).getAttribute("aria-labelledby"))).join(),
  }));
  rec.record("PREFS (visitor): panel is collapsed, 17 chips per group, nothing pressed, groups are labelled", !pp.open && pp.fav === 17 && pp.avoid === 17 && pp.pressed === 0 && pp.groups === "group:true,group:true", JSON.stringify(pp));
  await page.ev("document.querySelector('#fy-prefs summary').click()");
  await page.click('#fy-fav .chip[data-genre="Drama"]');
  rec.record("PREFS (visitor): a chip toggles locally and the summary follows", (await page.text("#fy-prefs-summary")).includes("1 favourite") && (await page.ev("document.querySelector('#fy-fav .chip[data-genre=Drama]').getAttribute('aria-pressed')")) === "true");
  const putsBefore = page.posts.length;
  await page.click("#fy-prefs-save");
  const dlg2 = await page.waitFor("(() => { const d = document.getElementById('login-dialog'); return !!d && d.open; })()", 5000);
  rec.record("PREFS (visitor): Save opens the login dialog and sends nothing", dlg2 !== false && page.posts.length === putsBefore);
  await page.key("Escape");
  await page.waitFor("!document.getElementById('login-dialog')", 3000);

  // ---- 3. sign in; a brand-new member sees the labelled fallback ----
  console.log("  [3] new member");
  if (!(await signIn(page, base, rec, ctx.login))) return;
  await page.goto(base, "/AIDiscovery/ForYou");
  rec.record("a member sees no 'asked to log in' hint and the button says 'Refresh'", !(await page.ev("document.body.textContent.includes('You will be asked to log in first')")) && /Refresh/.test(await page.text("#fy-submit")));
  rec.record("recommendations load by themselves for a signed-in member", await ready(ctx));
  const nu = await call(page, snapshot);
  const personalFromDemo = nu.n > 0;                                          // the demo account arrives with a history; a fresh user does not
  if (!personalFromDemo) {
    rec.record("NEW MEMBER: no personal recommendations, no match scores", nu.n === 0 && nu.meters === 0 && nu.fbMeters === 0);
    rec.record("NEW MEMBER: empty state explains what to do and links to Browse", nu.emptyVisible && /Rate a few titles|at least 3/.test(nu.emptyText + nu.fbReason) && nu.emptyLink === "/Browse", nu.emptyText);
    rec.record("NEW MEMBER: fallback is labelled 'Not personalised' and says so in words", nu.fbVisible && /Not personalised/.test(nu.fbBadge) && /not personalised/.test(nu.fbReason) && /You have 0 rated or watched titles/.test(nu.fbReason), nu.fbReason.slice(0, 120));
    rec.record("NEW MEMBER: 1 to 12 popular titles, each linking to /title/<type>/<id>", nu.fbN >= 1 && nu.fbN <= 12 && nu.fbHrefs.every((h) => /^\/title\/(movie|tv)\/\d+$/.test(h)), `${nu.fbN} titles`);
    rec.record("NEW MEMBER: history counts are shown and all zero", nu.tasteVisible && nu.stats.length === 4 && nu.stats.every((s) => s.n === "0"), JSON.stringify(nu.stats));
    rec.record("NEW MEMBER: similar members are explained as not used yet", /only used once you have rated enough/.test(nu.collab), nu.collab);
  }
  rec.record("results header: the badge is the ONLY visible label ('Demo AI')", nu.badge.text === "Demo AI" && nu.badge.children === 1 && /rule-based mock/.test(nu.badge.title || ""), JSON.stringify(nu.badge));
  rec.record("loading ended: no skeleton nodes, button enabled, focus on the results heading", nu.skeletonNodes === 0 && nu.busy === "false" && !nu.submitDisabled && nu.focusId === "fy-h");
  rec.record("no card extends past the viewport; no horizontal scroll", nu.outside === 0 && (await noHorizontalScroll(page)));
  await checkA11y(page, rec, "new member");
  await page.shot(shotPath(ctx, "02-new-member"));

  // ---- 4. loading state (captured in the same tick as the click) ----
  console.log("  [4] loading state");
  const loading = await page.ev(`(() => { document.querySelector('#fy-submit').click(); const q = (s) => document.querySelector(s);
    return { skeletons: document.querySelectorAll('#fy-grid .skeleton-card').length, busy: q('#fy-region').getAttribute('aria-busy'), status: q('#fy-count').textContent,
      submitDisabled: q('#fy-submit').disabled, formBusy: q('#fy-form').getAttribute('aria-busy'), shown: !q('#fy-results').hidden, taste: q('#fy-taste').hidden, fb: q('#fy-fallback').hidden }; })()`);
  rec.record("loading state: skeletons, aria-busy, status text, button disabled; old content cleared", loading.skeletons > 0 && loading.busy === "true" && /Finding titles/.test(loading.status) && loading.submitDisabled && loading.formBusy === "true" && loading.shown && loading.taste && loading.fb, JSON.stringify(loading));
  await ready(ctx);

  // ---- 5. build a history through the real API, then reload ----
  console.log("  [5] personalised results");
  let ratedOk = true;
  for (const [type, id, stars] of SETUP) ratedOk = (await page.ev(`MTC.api('/api/community/${type}/${id}/rating', { method: 'PUT', body: { stars: ${stars} } }).then((r) => r.ok)`)) && ratedOk;
  rec.record("setup: the member rated 4 titles through the community API", ratedOk);
  await page.goto(base, "/AIDiscovery/ForYou");
  rec.record("personalised results load", await ready(ctx));
  const s = await call(page, snapshot);
  const rated = new Set(SETUP.map(([t, id]) => `${t}:${id}`));
  rec.record("1 to 12 recommendations; the fallback and the empty state are gone", s.n >= 1 && s.n <= 12 && !s.fbVisible && !s.emptyVisible && !s.errorVisible, `${s.n} titles`);
  rec.record("none of the 4 titles the member rated is recommended; no repeats", !s.ids.some((k) => rated.has(k)) && new Set(s.ids).size === s.ids.length);
  rec.record("every title links to /title/<type>/<its id>", s.hrefs.every((h, i) => h === `/title/${s.ids[i].replace(":", "/")}`));
  rec.record("match scores are 0-100, best first, each card has a score meter", s.scores.every((x) => x >= 0 && x <= 100) && s.scores.every((x, i) => i === 0 || s.scores[i - 1] >= x) && s.meters === s.n, s.scores.join(","));
  rec.record("scores are NOT all the same (meaningful ranking, not a flat list)", s.n < 3 || new Set(s.scores).size >= 2, s.scores.join(","));
  rec.record("every card has an explanation (names at least one reason)", s.why.every((w) => w.trim().length > 10) && s.signals.every((g) => g >= 1));
  rec.record("no explanation claims similar members unless the card carries server evidence for it", s.why.every((w, i) => !/similar ratings|similar members/i.test(w) || !!s.evidence[i]));
  // Privacy: evidence about REAL members needs at least 2 of them; a lone real member is never described. Fictional members are always labelled.
  const parse = (e) => {
    const sampleOnly = /^(\d+) demo sample members? with similar ratings rated this 4 stars or more\.$/.exec(e);
    if (sampleOnly) return { total: +sampleOnly[1], sample: +sampleOnly[1], real: 0, ok: true };
    const m = /^(\d+) members with similar ratings rated this 4 stars or more(?: \((\d+) of them demo sample members\))?\.$/.exec(e);
    if (!m) return { ok: false };
    return { total: +m[1], sample: +(m[2] || 0), real: +m[1] - +(m[2] || 0), ok: true };
  };
  const ev = s.evidence.filter(Boolean).map(parse);
  rec.record("evidence lines are well formed and name fictional members as 'demo sample members'", ev.every((x) => x.ok), JSON.stringify(s.evidence.filter(Boolean).slice(0, 2)));
  rec.record("PRIVACY: no evidence line ever describes exactly one real member (0 or at least 2 real)", ev.every((x) => x.ok && x.real !== 1), JSON.stringify(ev.slice(0, 3)));
  rec.record("PRIVACY: nothing on the page names a member (no 'user', e-mail or '@' in any evidence or status line)", !/@|user ?name|e-?mail/i.test(s.evidence.filter(Boolean).join(" ") + " " + s.collab));
  rec.record("history counts are shown (4 rated)", s.tasteVisible && s.stats.length === 4 && s.stats[0].n === "4" && /rated/.test(s.stats[0].label), JSON.stringify(s.stats));
  rec.record("'Leaning towards' names at least one genre", /Leaning towards: \S+/.test(s.leaning), s.leaning);
  rec.record("similar-members status line is shown", s.collab.length > 10, s.collab);
  rec.record("count line says how many unseen catalog titles were chosen from", /^\d+ titles? chosen from \d+ real catalog titles? you have not seen/.test(s.count), s.count);
  rec.record("posters: every image comes from the TMDB image CDN and loaded", s.imgs.every((i) => i.src.startsWith("https://image.tmdb.org/t/p/") && i.ok), `${s.imgs.filter((i) => i.ok).length} loaded`);
  const colsOk = width <= 520 ? s.cols === 2 : width >= 1200 ? s.cols >= 4 : s.cols >= 3;
  rec.record("grid columns suit the width (2 at <=520px, 3+ on tablets, 4+ on desktop)", colsOk, `${s.cols} columns at ${width}px`);
  rec.record("no card extends past the viewport; no horizontal scroll", s.outside === 0 && (await noHorizontalScroll(page)));
  await checkA11y(page, rec, "personalised results");
  if (mobile) rec.record("touch: Add to watchlist buttons are at least 40px tall", (await call(page, smallTargets, ["#fy-grid [data-wl]", "#fy-submit"], 40)).length === 0);
  await page.shot(shotPath(ctx, "03-personalised"));

  // ---- 6. type toggle ----
  console.log("  [6] type toggle");
  await page.click("#fy-type-seg button[data-type=tv]");
  rec.record("type toggle: TV series becomes pressed, the others not", (await call(page, snapshot)).pressed === "both=false,movie=false,tv=true");
  await refresh(ctx);
  const tv = await call(page, snapshot);
  rec.record("TV series only: every card is a series (or nothing fits and the page says so)", tv.n === 0 ? tv.emptyVisible || tv.errorVisible : tv.types.join() === "tv", tv.types.join() || "no cards");
  await page.click("#fy-type-seg button[data-type=movie]");
  await refresh(ctx);
  const mv = await call(page, snapshot);
  rec.record("Movies only: every card is a film", mv.n > 0 && mv.types.join() === "movie", `${mv.n} films`);
  await page.click("#fy-type-seg button[data-type=both]");
  await refresh(ctx);

  // ---- 7. a title the member saves is not recommended again ----
  console.log("  [7] watchlist");
  const first = (await call(page, snapshot)).ids[0];
  const [ftype, fid] = first.split(":");
  await page.ev(`document.querySelector('#fy-grid .pcard[data-id="${fid}"][data-type="${ftype}"] [data-wl]').click()`);
  const toast = await page.waitFor("[...document.querySelectorAll('.toast')].some((t) => t.textContent.includes('Added'))", 10000);
  rec.record("Add to watchlist: confirmation toast", toast !== false);
  await refresh(ctx);
  const after = await call(page, snapshot);
  rec.record("a saved title is no longer recommended (it is already on the member's list)", !after.ids.includes(first) && after.n > 0, `${first} gone; ${after.n} titles`);

  // ---- 8. error state (simulated 503) ----
  console.log("  [8] error state");
  page.allow(503, "/api/ai/personalized");
  await page.mockResponse("/api/ai/personalized", 503, { error: "Movie and TV data is temporarily unavailable, so we could not find titles. Please try again in a moment." });
  await refresh(ctx);
  const e1 = await call(page, snapshot);
  rec.record("ERROR (simulated 503): friendly message, no technical detail", e1.errorVisible && /temporarily unavailable/.test(e1.errorText) && !/Exception|rejected|token|stack/i.test(e1.errorText), e1.errorText);
  rec.record("ERROR: loading ended, grid emptied (no skeleton nodes), button enabled, old taste/fallback hidden", e1.skeletonNodes === 0 && e1.gridChildren === 0 && e1.gridHidden && e1.busy === "false" && !e1.submitDisabled && !e1.tasteVisible && !e1.fbVisible);
  rec.record("ERROR: 'Try again' is shown; no horizontal scroll", e1.retryVisible && (await noHorizontalScroll(page)));
  if (mobile) rec.record("touch: 'Try again' is at least 40px tall", (await call(page, smallTargets, ["#fy-retry"], 40)).length === 0);
  await checkA11y(page, rec, "error state");
  await page.shot(shotPath(ctx, "04-error"));
  const posts = page.posts.length;
  await page.click("#fy-retry");
  await page.waitFor("!document.querySelector('#fy-error').hidden && document.querySelector('#fy-submit').disabled === false", 30000);
  rec.record("'Try again' sends the request again (and shows the error again while it fails)", page.posts.length === posts + 1 && (await call(page, snapshot)).errorVisible);
  await page.clearMock();
  await page.click("#fy-retry");
  rec.record("TRANSITION error -> success: recommendations return and the error is gone", await ready(ctx));
  const back = await call(page, snapshot);
  rec.record("after recovery: cards, no skeleton nodes, no error, taste summary visible again", back.n > 0 && back.skeletonNodes === 0 && !back.errorVisible && back.tasteVisible && back.gridChildren === back.n);

  // ---- 9. genre preferences ----
  console.log("  [9] genre preferences");
  await page.goto(base, "/AIDiscovery/ForYou");
  await ready(ctx);
  const p0 = await call(page, () => ({ open: document.querySelector("#fy-prefs").open, summary: document.querySelector("#fy-prefs-summary").textContent.trim(), pressed: document.querySelectorAll("#fy-prefs [aria-pressed=true]").length }));
  rec.record("PREFS (member, none saved): collapsed; summary says none set; nothing pressed", !p0.open && p0.summary === "(none set)" && p0.pressed === 0, JSON.stringify(p0));
  await page.ev("document.querySelector('#fy-prefs summary').click()");
  rec.record("PREFS: the panel opens and shows both chip groups", await page.ev("document.querySelector('#fy-prefs').open && document.querySelector('#fy-fav').getClientRects().length > 0"));
  if (mobile) rec.record("touch: preference chips, the summary and Save are at least 40px tall", (await call(page, smallTargets, ["#fy-prefs .chip", "#fy-prefs summary", "#fy-prefs-save"], 40)).length === 0);
  await checkA11y(page, rec, "preferences panel open");
  await page.shot(shotPath(ctx, "06-prefs-open"));

  await page.click('#fy-avoid .chip[data-genre="Comedy"]');
  await page.click('#fy-fav .chip[data-genre="Comedy"]');                          // choosing it as a favourite must clear it from "avoid"
  const ex = await page.ev("({ fav: document.querySelector('#fy-fav .chip[data-genre=Comedy]').getAttribute('aria-pressed'), avoid: document.querySelector('#fy-avoid .chip[data-genre=Comedy]').getAttribute('aria-pressed') })");
  rec.record("PREFS: a genre can never be both favourite and avoided (the other group's chip is released)", ex.fav === "true" && ex.avoid === "false", JSON.stringify(ex));
  await page.click('#fy-fav .chip[data-genre="Comedy"]');                          // off again
  await page.click('#fy-avoid .chip[data-genre="Comedy"]');
  await page.click('#fy-fav .chip[data-genre="Drama"]');
  rec.record("PREFS: the summary counts favourites and avoided genres", (await page.text("#fy-prefs-summary")).trim() === "(1 favourite · 1 avoided)", await page.text("#fy-prefs-summary"));

  await page.click("#fy-prefs-save");
  await page.waitFor("document.querySelector('#fy-prefs-status').textContent === 'Saved.'", 60000);
  await ready(ctx);
  const saved = await call(page, snapshot);
  rec.record("PREFS: Save confirms ('Saved.') and the recommendations refresh", (await page.text("#fy-prefs-status")) === "Saved." && saved.n > 0 && !saved.errorVisible);
  rec.record("PREFS: the taste summary now names the favourite and the avoided genre", /Your favourite genres: Drama/.test(saved.leaning) && /Avoiding: Comedy/.test(saved.leaning), saved.leaning);
  const comedyCards = await page.ev("[...document.querySelectorAll('#fy-grid .pcard')].filter((c) => /Comedy/.test(c.textContent.split('Match')[0])).length");
  rec.record("PREFS: no recommended card is labelled Comedy any more", comedyCards === 0, String(comedyCards));

  await page.goto(base, "/AIDiscovery/ForYou");
  await ready(ctx);
  const again = await call(page, () => ({
    open: document.querySelector("#fy-prefs").open, summary: document.querySelector("#fy-prefs-summary").textContent.trim(),
    fav: [...document.querySelectorAll("#fy-fav [aria-pressed=true]")].map((c) => c.dataset.genre).join(), avoid: [...document.querySelectorAll("#fy-avoid [aria-pressed=true]")].map((c) => c.dataset.genre).join(),
  }));
  rec.record("PREFS: after a reload the saved choices come back from the server", again.fav === "Drama" && again.avoid === "Comedy" && again.summary === "(1 favourite · 1 avoided)", JSON.stringify(again));

  // too many favourites: the server's message is shown, and nothing is saved
  await page.ev("document.querySelector('#fy-prefs summary').click()");
  page.allow(400, "/api/ai/preferences");
  const genres = ["Action", "Adventure", "Animation", "Crime", "Documentary", "Family", "Fantasy", "History"];       // plus Drama = 9
  for (const g of genres) await page.click(`#fy-fav .chip[data-genre="${g}"]`);
  await page.click("#fy-prefs-save");
  await page.waitFor("document.querySelector('#fy-prefs-status').classList.contains('err')", 15000);
  const bad = await page.ev("({ text: document.querySelector('#fy-prefs-status').textContent, err: document.querySelector('#fy-prefs-status').classList.contains('err'), live: document.querySelector('#fy-prefs-status').getAttribute('aria-live'), enabled: !document.querySelector('#fy-prefs-save').disabled })");
  rec.record("PREFS (error): choosing 9 favourites shows the server's message in the live status area and re-enables Save", bad.err && /at most 8 favourite/.test(bad.text) && bad.live === "polite" && bad.enabled, bad.text);
  await page.goto(base, "/AIDiscovery/ForYou");
  await ready(ctx);
  rec.record("PREFS (error): nothing was saved by the rejected request", (await page.ev("[...document.querySelectorAll('#fy-fav [aria-pressed=true]')].map((c) => c.dataset.genre).join()")) === "Drama");
}

// ===========================================================================================================================
// Outage phase: the app runs with an invalid TMDB token. Whatever the cache can serve is shown; anything else must fail cleanly.
// ===========================================================================================================================
async function outagePhase(ctx) {
  const { page, rec, base } = ctx;
  console.log("  [9] TMDB unavailable");
  if (!(await signIn(page, base, rec, ctx.login))) return;
  page.allow(503, "/api/ai/personalized");
  await page.goto(base, "/AIDiscovery/ForYou");
  rec.record("the page settles (results or a friendly error), it never hangs", await ready(ctx));
  const s = await call(page, snapshot);
  rec.record("either a labelled, non-personalised fallback from the cache, or a friendly error: never a crash",
    (s.errorVisible && /temporarily unavailable/.test(s.errorText) && s.retryVisible) || (s.fbVisible && /Not personalised/.test(s.fbBadge) && s.n === 0), s.errorVisible ? s.errorText : `${s.fbN} cached fallback titles`);
  rec.record("no technical details are shown", !/Exception|rejected|401|stack|token/i.test(s.errorText + s.emptyText + s.fbReason));
  rec.record("loading ended, no skeleton nodes, no horizontal scroll", s.skeletonNodes === 0 && s.busy === "false" && (await noHorizontalScroll(page)));
  await checkA11y(page, rec, "outage");
  await page.shot(shotPath(ctx, "05-outage"));
}

module.exports = { name: "foryou", run: (ctx) => (ctx.phase === "outage" ? outagePhase(ctx) : mainPhase(ctx)) };
