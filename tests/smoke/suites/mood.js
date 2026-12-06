"use strict";
// Smoke suite for AI Discovery > Mood. Structure and behaviour only: TMDB data is live, so no movie title is ever asserted.
// To add a tab (For you, Compare, Chat): copy this file to suites/<tab>.js, keep the run(ctx) shape, and reuse ../lib/common.js.
const path = require("path");
const { call, signIn, noHorizontalScroll, smallTargets, checkNavReachable, checkA11y, loadAllPosters } = require("../lib/common");

const PROMPT = "I feel stressed and want a hopeful movie with a happy ending";
const NO_SIGNAL = "I couldn't tell what you're in the mood for";
const HORROR_TV = "The genre “Horror” does not exist for TV series on TMDB.";         // application wording, not TMDB data
const HORROR_BOTH = "“Horror” is a film genre only, so TV series are not included.";

/** Runs in the page: a structural snapshot of the results area. */
function snapshot() {
  const q = (s) => document.querySelector(s);
  const grid = q("#res-grid");
  const cards = [...grid.querySelectorAll(".pcard:not(.skeleton-card)")];
  const visible = (e) => !e.hidden;
  return {
    n: cards.length, gridChildren: grid.children.length, skeletonNodes: grid.querySelectorAll(".skeleton-card").length, gridHidden: grid.hidden,
    types: [...new Set(cards.map((c) => c.dataset.type))], ids: cards.map((c) => c.dataset.id),
    titles: cards.map((c) => c.querySelector(".pcard-title").textContent.trim()),
    scores: cards.map((c) => parseInt(c.querySelector(".meter .m-label b").textContent, 10)),
    why: cards.map((c) => (c.querySelector(".ai-why") || {}).textContent || ""),
    signals: cards.map((c) => c.querySelectorAll(".ai-match .chip").length),
    hrefs: cards.map((c) => c.querySelector(".pcard-title a").getAttribute("href")),
    imgs: [...grid.querySelectorAll("img")].map((i) => ({ src: i.src, ok: i.complete && i.naturalWidth > 0 })),
    meters: cards.filter((c) => c.querySelector('.meter[role="img"][aria-label]')).length,
    wlPressed: cards.map((c) => { const b = c.querySelector("[data-wl]"); return b ? b.getAttribute("aria-pressed") : null; }),
    badge: { text: q("#res-provider").textContent.trim(), children: q("#res-provider").children.length, title: (q("#res-provider .chip") || { getAttribute: () => null }).getAttribute("title") },
    understood: q("#res-understood").textContent.trim(), count: q("#res-count").textContent.trim(),
    echoHidden: q("#res-echo").hidden, echoDisplay: getComputedStyle(q("#res-echo")).display, echoText: q("#res-echo").textContent.trim(), echoHtml: q("#res-echo").innerHTML.trim(),
    notice: visible(q("#res-notice")) ? q("#res-notice").textContent.trim() : null, catNote: visible(q("#res-catalog-note")) ? q("#res-catalog-note").textContent.trim() : null,
    emptyVisible: visible(q("#res-empty")), emptyText: q("#res-empty-text").textContent.trim(),
    errorVisible: visible(q("#res-error")), errorText: q("#res-error-text").textContent.trim(),
    busy: q("#res-region").getAttribute("aria-busy"), submitDisabled: q("#mood-submit").disabled, formBusy: q("#mood-form").getAttribute("aria-busy"),
    focusId: document.activeElement && document.activeElement.id, resultsHidden: q("#mood-results").hidden,
    cols: !grid.hidden && getComputedStyle(grid).display === "grid" ? getComputedStyle(grid).gridTemplateColumns.split(" ").length : 0,
    outside: cards.filter((c) => { const r = c.getBoundingClientRect(); return r.left < -1 || r.right > window.innerWidth + 1; }).length,
    emptyBars: [...q("#mood-results").children].filter((c) => c.offsetHeight > 0 && c.textContent.trim() === "" && !c.querySelector("img,button,input") && c.id !== "res-region").map((c) => c.id || c.className),
  };
}

const shotPath =(ctx, name) => path.join(ctx.out, "screenshots", `${ctx.label}-${ctx.phase}-${name}.png`);

async function submitAndWait(ctx, prompt, timeout = 60000) {
  await ctx.page.typeInto("#prompt", prompt);
  await ctx.page.click("#mood-submit");
  const done = await ctx.page.waitFor("document.querySelectorAll('#res-grid .pcard:not(.skeleton-card)').length > 0 || !document.querySelector('#res-empty').hidden || !document.querySelector('#res-error').hidden", timeout, 100);
  await loadAllPosters(ctx.page, "#res-grid img");
  return done !== false;
}

// ===========================================================================================================================
async function mainPhase(ctx) {
  const { page, rec, base, width, mobile } = ctx;

  // ---- 1. public page, navigation, layout, accessibility (logged out) ----
  console.log("  [1] public page");
  rec.record("page opens", await page.goto(base, "/AIDiscovery"));
  const pub = await call(page, () => ({
    title: document.title, auth: document.body.dataset.auth, h1: document.querySelector("h1").textContent.replace(/\s+/g, " "),
    nav: (document.querySelector("a[data-nav=ai]") || { getAttribute: () => null }).getAttribute("href"),
    current: (document.querySelector("a[data-nav=ai]") || { getAttribute: () => null }).getAttribute("aria-current"),
    footer: [...document.querySelectorAll("footer a")].filter((a) => a.getAttribute("href") === "/AIDiscovery").length,
    tabs: [...document.querySelectorAll(".ai-nav > *")].map((t) => `${t.tagName}${t.getAttribute("aria-current") ? ":current" : ""}:${t.getAttribute("href") || ""}`),
    seg: document.querySelectorAll("#type-seg button").length, chips: document.querySelectorAll("#chips .chip").length, examples: document.querySelectorAll("#examples .example").length,
    note: (document.querySelector(".note.sim") || {}).textContent || "", sampleNote: !!document.querySelector(".source-note.is-sample"),
    resultsHidden: document.querySelector("#mood-results").hidden, loginHint: document.body.textContent.includes("You will be asked to log in first"),
    maxlen: document.querySelector("#prompt").getAttribute("maxlength"),
  }));
  rec.record("title mentions AI Discovery; visitor session", /AI Discovery/.test(pub.title) && pub.auth === "0", pub.title);
  rec.record("hero headline is shown", /Tell us how you feel/.test(pub.h1));
  rec.record("header link goes to /AIDiscovery and is marked current; footer link too", pub.nav === "/AIDiscovery" && pub.current === "page" && pub.footer === 1);
  rec.record("tabs: Mood (current), For you and Compare are links to their own pages; Chat is a link too",
    pub.tabs.join() === "A:current:/AIDiscovery,A:/AIDiscovery/ForYou,A:/AIDiscovery/Compare,A:/AIDiscovery/Chat", pub.tabs.join());
  rec.record("controls: 3 type buttons, 9 chips, 6 examples, 400-character limit", pub.seg === 3 && pub.chips === 9 && pub.examples === 6 && pub.maxlen === "400");
  rec.record("top note states the limitation (keywords to genres, does not understand moods)", /Demo AI/.test(pub.note) && /does not understand moods or full sentences/.test(pub.note));
  rec.record("live catalog: no sample-data note; results area hidden; visitor hint shown", !pub.sampleNote && pub.resultsHidden && pub.loginHint);
  rec.record("no horizontal scroll", await noHorizontalScroll(page));
  await checkNavReachable(page, rec, width, "a[data-nav=ai]", "AI Discovery");
  await checkA11y(page, rec, "public page");
  if (mobile) {
    const small = await call(page, smallTargets, ["#mood-submit", "#chips .chip", "#type-seg button", "#examples .example", ".nav-toggle"], 40);
    rec.record("touch: main controls are at least 40px tall", small.length === 0, small.join(", "));
    const check = await call(page, smallTargets, ["label.check"], 24);
    rec.record("touch: the 'hide seen' checkbox row is at least 24px tall", check.length === 0, check.join(", "));
  }
  await page.shot(shotPath(ctx, "01-public"));

  // ---- 2. logged out: Discover opens the login dialog ----
  console.log("  [2] logged-out Discover");
  await page.click("#examples .example");
  const filled = await page.ev("document.querySelector('#prompt').value.length");
  rec.record("an example fills the prompt box", filled > 20 && (await page.ev("!!document.querySelector('#examples .example.on')")), `${filled} characters`);
  const before = page.posts.length;
  await page.click("#mood-submit");
  const dlg = await page.waitFor("(() => { const d = document.getElementById('login-dialog'); return !!d && d.open; })()", 5000);
  const d = await call(page, () => { const x = document.getElementById("login-dialog"); return x ? { text: x.textContent.replace(/\s+/g, " "), links: [...x.querySelectorAll("a")].map((a) => a.getAttribute("href")), labelled: !!document.getElementById(x.getAttribute("aria-labelledby") || "none"), focusInside: x.contains(document.activeElement) } : null; });
  rec.record("login dialog opens, explains why, links to Log in / Register with a way back", dlg !== false && d && /Log in to continue/.test(d.text) && d.links.some((l) => l.startsWith("/Account/Login?returnUrl=%2FAIDiscovery")) && d.links.some((l) => l.startsWith("/Account/Register?returnUrl=")), d && d.links.join(", "));
  rec.record("dialog is labelled and keyboard focus moved into it", !!d && d.labelled && d.focusInside);
  rec.record("no request was sent while logged out", page.posts.length === before);
  await page.shot(shotPath(ctx, "02-login-dialog"));
  await page.key("Escape");
  const closed = await page.waitFor("!document.getElementById('login-dialog')", 3000);
  rec.record("Escape closes the dialog", closed !== false);
  if (closed === false) await page.ev("document.querySelector('#login-dialog button[value=cancel]').click()");

  // ---- 3. sign in ----
  console.log("  [3] sign in");
  if (!(await signIn(page, base, rec, ctx.login))) return;

  // ---- 4. validation ----
  console.log("  [4] validation");
  await page.goto(base, "/AIDiscovery");
  rec.record("member sees no 'asked to log in' hint", !(await page.ev("document.body.textContent.includes('You will be asked to log in first')")));
  const posts0 = page.posts.length;
  await page.click("#mood-submit"); await page.waitFor("!!document.querySelector('#prompt-error').textContent", 2000);
  const blank = await page.ev("({ err: document.querySelector('#prompt-error').textContent, role: document.querySelector('#prompt-error').getAttribute('role'), invalid: document.querySelector('#prompt').getAttribute('aria-invalid'), focus: document.activeElement.id, hidden: document.querySelector('#mood-results').hidden })");
  rec.record("blank input: message (role=alert), field invalid + focused, no request", blank.err === "Describe what you want to watch before searching." && blank.role === "alert" && blank.invalid === "true" && blank.focus === "prompt" && blank.hidden && page.posts.length === posts0, blank.err);
  await page.typeInto("#prompt", "      "); await page.click("#mood-submit");
  rec.record("whitespace-only is treated as blank", (await page.text("#prompt-error")) === "Describe what you want to watch before searching." && page.posts.length === posts0);
  await page.ev("(() => { const t = document.querySelector('#prompt'); t.value = 'a'.repeat(450); t.dispatchEvent(new Event('input', { bubbles: true })); })()");
  const counter = (await page.text("#char-count")).trim();
  await page.click("#mood-submit");
  rec.record("450 characters: counter shows it, message shown, no request", counter === "450 / 400" && (await page.text("#prompt-error")) === "Please keep your request to 400 characters." && page.posts.length === posts0, counter);
  await page.typeInto("#prompt", "x".repeat(450));
  rec.record("typing is stopped at 400 characters", (await page.ev("document.querySelector('#prompt').value.length")) === 400);
  page.allow(400, "/api/ai/mood");                                                  // the next two requests are rejected on purpose
  const s401 = await page.ev("MTC.api('/api/ai/mood', { method: 'POST', body: { prompt: 'a'.repeat(401) } }).then((r) => ({ status: r.status, error: r.error }))");
  rec.record("server rejects 401 characters (HTTP 400, clear message)", s401.status === 400 && /400/.test(s401.error), `${s401.status} ${s401.error}`);
  const sBlank = await page.ev("MTC.api('/api/ai/mood', { method: 'POST', body: { prompt: '   ' } }).then((r) => ({ status: r.status, error: r.error }))");
  rec.record("server rejects a blank prompt (HTTP 400)", sBlank.status === 400 && sBlank.error === "Your request is required.", `${sBlank.status} ${sBlank.error}`);

  // ---- 5. interactions ----
  console.log("  [5] interactions");
  const pressed = () => page.ev("[...document.querySelectorAll('#type-seg button')].map((b) => b.dataset.type + '=' + b.getAttribute('aria-pressed')).join()");
  await page.click("#type-seg button[data-type=tv]");
  rec.record("type toggle: TV series becomes pressed, the others not", (await pressed()) === "both=false,movie=false,tv=true", await pressed());
  await page.click("#type-seg button[data-type=both]");
  await page.typeInto("#prompt", "");
  await page.click('#chips .chip[data-phrase="funny"]');
  const on = await page.ev("({ v: document.querySelector('#prompt').value, p: document.querySelector('#chips .chip[data-phrase=funny]').getAttribute('aria-pressed') })");
  await page.click('#chips .chip[data-phrase="funny"]');
  const off = await page.ev("({ v: document.querySelector('#prompt').value, p: document.querySelector('#chips .chip[data-phrase=funny]').getAttribute('aria-pressed') })");
  rec.record("mood chip: adds its words and is pressed; clicking again removes them", on.v === "funny" && on.p === "true" && off.v === "" && off.p === "false", `${JSON.stringify(on)} / ${JSON.stringify(off)}`);
  await page.typeInto("#prompt", "something funny");
  await page.key("Enter", { ctrl: true });
  const kb = await page.waitFor("document.querySelectorAll('#res-grid .pcard:not(.skeleton-card)').length > 0 || !document.querySelector('#res-error').hidden", 60000);
  const ks = await call(page, snapshot);
  rec.record("Ctrl+Enter submits the request and results appear", kb !== false && ks.n > 0 && ks.echoText.includes("something funny"), `${ks.n} titles`);

  // ---- 6. successful results ----
  console.log("  [6] results");
  await page.goto(base, "/AIDiscovery");
  await page.typeInto("#prompt", PROMPT);
  rec.record("character counter follows the text", (await page.text("#char-count")).trim() === `${PROMPT.length} / 400`);
  const loading = await page.ev(`(() => { document.querySelector('#mood-submit').click(); const q = (s) => document.querySelector(s);
    return { skeletons: document.querySelectorAll('#res-grid .skeleton-card').length, busy: q('#res-region').getAttribute('aria-busy'), status: q('#res-count').textContent,
      submitDisabled: q('#mood-submit').disabled, formBusy: q('#mood-form').getAttribute('aria-busy'), shown: !q('#mood-results').hidden, echo: q('#res-echo').textContent }; })()`);
  rec.record("loading state (captured in the same tick as the click): skeletons, aria-busy, status text, button disabled, request echoed",
    loading.skeletons > 0 && loading.busy === "true" && /Finding titles/.test(loading.status) && loading.submitDisabled && loading.formBusy === "true" && loading.shown && loading.echo.includes(PROMPT), JSON.stringify({ skeletons: loading.skeletons, busy: loading.busy }));
  await page.waitFor("document.querySelectorAll('#res-grid .pcard:not(.skeleton-card)').length > 0", 60000);
  await loadAllPosters(page, "#res-grid img");
  const s = await call(page, snapshot);
  rec.record("1 to 12 titles, every one a film (the request says 'movie')", s.n >= 1 && s.n <= 12 && s.types.join() === "movie", `${s.n} titles`);
  rec.record("every title links to /title/movie/<its id>", s.hrefs.every((h, i) => h === `/title/movie/${s.ids[i]}`));
  rec.record("match scores are 0-100 and best first; each card has a score meter", s.scores.every((x) => x >= 0 && x <= 100) && s.scores.every((x, i) => i === 0 || s.scores[i - 1] >= x) && s.meters === s.n, s.scores.join(","));
  rec.record("every card has an explanation and at least one matched signal", s.why.every((w) => w.trim().length > 10) && s.signals.every((g) => g >= 1));
  rec.record("posters: every image comes from the TMDB image CDN and loaded; cards without a poster use the generated art", s.imgs.every((i) => i.src.startsWith("https://image.tmdb.org/t/p/") && i.ok), `${s.imgs.filter((i) => i.ok).length} loaded, ${s.n - s.imgs.length} without poster`);
  rec.record("results header: the badge is the ONLY visible label ('Demo AI'); description is the tooltip", s.badge.text === "Demo AI" && s.badge.children === 1 && /rule-based mock/.test(s.badge.title || ""), JSON.stringify(s.badge));
  rec.record("interpretation line says 'Matched by fixed rules', never 'Understood'", /^Matched by fixed rules: /.test(s.understood) && !/Understood/.test(s.understood), s.understood);
  rec.record("count line: how many titles were chosen from how many real catalog titles", /^\d+ titles? chosen from \d+ real catalog titles?/.test(s.count), s.count);
  rec.record("request echo visible with the prompt; no notice, no sample note, no error", !s.echoHidden && s.echoText.includes(PROMPT) && !s.notice && !s.catNote && !s.errorVisible && !s.emptyVisible);
  rec.record("loading ended: no skeleton nodes, grid holds exactly the cards, button enabled, focus on the results heading", s.skeletonNodes === 0 && s.gridChildren === s.n && s.busy === "false" && !s.submitDisabled && s.focusId === "res-h");
  rec.record("every card has an Add to watchlist button (not pressed for a new user)", s.wlPressed.length === s.n && s.wlPressed.every((x) => x === "false"));
  const colsOk = width <= 520 ? s.cols === 2 : width >= 1200 ? s.cols >= 4 : s.cols >= 3;
  rec.record("grid columns suit the width (2 at <=520px, 3+ on tablets, 4+ on desktop)", colsOk, `${s.cols} columns at ${width}px`);
  rec.record("no card extends past the viewport; no horizontal scroll", s.outside === 0 && (await noHorizontalScroll(page)));
  rec.record("live aria regions: results status is polite; the request box and error are announced", (await page.ev("document.querySelector('#res-count').getAttribute('aria-live')")) === "polite" && (await page.ev("document.querySelector('#res-error').getAttribute('role')")) === "alert");
  await checkA11y(page, rec, "results");
  if (mobile) {
    const small = await call(page, smallTargets, ["#res-grid [data-wl]", "#mood-submit"], 40);
    rec.record("touch: Add to watchlist buttons are at least 40px tall", small.length === 0, small.join(", "));
  }
  await page.shot(shotPath(ctx, "03-results"));
  const first = await page.ev(`fetch(${JSON.stringify(s.hrefs[0])}).then((r) => r.text().then((t) => ({ status: r.status, hasTitle: t.includes(${JSON.stringify(s.titles[0])}), tmdb: /is provided by\\s*TMDB/.test(t), sample: /Sample data: no TMDB/.test(t) })))`);
  rec.record("the first result's detail page is a live TMDB page showing the same title", first.status === 200 && first.hasTitle && first.tmdb && !first.sample, JSON.stringify(first));

  // ---- 7. empty results ----
  console.log("  [7] empty results");
  await submitAndWait(ctx, "asdf qwerty");
  const e1 = await call(page, snapshot);
  rec.record("unrecognised request: empty state with the 'name a mood or a genre' message", e1.emptyVisible && e1.emptyText.startsWith(NO_SIGNAL) && e1.n === 0 && !e1.errorVisible, e1.emptyText.slice(0, 60));
  rec.record("EMPTY: grid emptied (no skeleton nodes), request echo visible with its text, no empty bar", e1.gridChildren === 0 && e1.skeletonNodes === 0 && !e1.echoHidden && e1.echoText.includes("asdf qwerty") && e1.emptyBars.length === 0);
  rec.record("EMPTY: no horizontal scroll", await noHorizontalScroll(page));
  await page.shot(shotPath(ctx, "04-empty"));
  await page.click("#type-seg button[data-type=tv]");
  await submitAndWait(ctx, "something scary");
  const e2 = await call(page, snapshot);
  rec.record("horror on TV (a film-only genre): empty state and the exact corrected catalog notice", e2.emptyVisible && e2.n === 0 && e2.catNote === HORROR_TV, e2.catNote);
  await page.click("#type-seg button[data-type=both]");
  await submitAndWait(ctx, "something scary");
  const e3 = await call(page, snapshot);
  rec.record("films + TV: the film-only notice reads correctly and films are still shown", e3.catNote === HORROR_BOTH && e3.n > 0 && e3.types.join() === "movie", `${e3.n} films`);

  // ---- 8. watchlist and 'unseen titles' ----
  console.log("  [8] watchlist");
  await page.goto(base, "/AIDiscovery");
  await submitAndWait(ctx, PROMPT);
  const r1 = await call(page, snapshot);
  rec.record("TRANSITION empty -> success: layout is correct again", r1.n > 0 && r1.gridChildren === r1.n && r1.skeletonNodes === 0 && !r1.echoHidden && r1.echoText.includes(PROMPT));
  const target = { id: r1.ids[0], title: r1.titles[0] };
  await page.ev(`document.querySelector('#res-grid .pcard[data-id="${target.id}"] [data-wl]').click()`);
  const toast = await page.waitFor("[...document.querySelectorAll('.toast')].some((t) => t.textContent.includes('Added'))", 10000);
  rec.record("Add to watchlist: confirmation toast and the button shows it is saved", toast !== false && (await page.ev(`document.querySelector('#res-grid .pcard[data-id="${target.id}"] [data-wl]').getAttribute('aria-pressed')`)) === "true");
  await page.goto(base, "/AIDiscovery");
  await submitAndWait(ctx, PROMPT);
  const r2 = await call(page, snapshot);
  const at = r2.ids.indexOf(target.id);
  rec.record("after a reload the saved title is still recommended (planned titles stay visible) and shows as saved", at >= 0 && r2.wlPressed[at] === "true", `position ${at + 1}`);
  const api = await page.ev("MTC.api('/api/watchlist').then((r) => ({ ok: r.ok, items: (r.data.items || r.data).map((i) => ({ id: i.id, tmdbId: i.tmdbId, status: i.status })) }))");
  const saved = api.items.find((i) => String(i.tmdbId) === target.id);
  rec.record("the server's watchlist holds it with status 'planned'", api.ok && !!saved && saved.status === "planned", JSON.stringify(saved));
  await page.goto(base, "/Watchlist");
  await page.waitFor("document.querySelectorAll('.pcard').length > 0", 10000);
  rec.record("the Watchlist page lists it", (await page.ev("document.body.textContent")).includes(target.title));
  rec.record("Watchlist page: no horizontal scroll", await noHorizontalScroll(page));
  await page.shot(shotPath(ctx, "05-watchlist"));
  if (saved) {
    await page.ev(`(() => { const s = document.querySelector('select.wl-status[data-status-for="${saved.id}"]'); s.value = 'watched'; s.dispatchEvent(new Event('change', { bubbles: true })); })()`);
    await page.waitFor("[...document.querySelectorAll('.toast')].some((t) => t.textContent.includes('Status set'))", 10000);
  }
  await page.goto(base, "/AIDiscovery");
  await submitAndWait(ctx, PROMPT);
  const r3 = await call(page, snapshot);
  rec.record("once marked as watched the title is hidden, and the page says how many were hidden", !r3.ids.includes(target.id) && /1 hidden because you have already seen it/.test(r3.count), r3.count);
  await page.click("#hide-seen");
  await submitAndWait(ctx, PROMPT);
  const r4 = await call(page, snapshot);
  rec.record("switching 'Hide titles I have already...' off shows it again", r4.ids.includes(target.id) && !/hidden because/.test(r4.count));

  // ---- 9. error state (simulated 503) and recovery, without needing the outage phase ----
  console.log("  [9] simulated 503 and recovery");
  page.allow(503, "/api/ai/mood");
  await page.mockResponse("/api/ai/mood", 503, { error: "Movie and TV data is temporarily unavailable, so we could not find titles. Please try again in a moment." });
  await submitAndWait(ctx, PROMPT);
  const s503 = await call(page, snapshot);
  rec.record("ERROR (simulated 503): friendly message, no technical detail, no cards", s503.errorVisible && /temporarily unavailable/.test(s503.errorText) && !/Exception|rejected|token|stack/i.test(s503.errorText) && s503.n === 0, s503.errorText);
  rec.record("ERROR (simulated): loading ended, no skeleton nodes, button enabled, echo hidden, no empty bar", s503.skeletonNodes === 0 && s503.gridChildren === 0 && s503.busy === "false" && !s503.submitDisabled && s503.echoHidden && s503.emptyBars.length === 0);
  rec.record("ERROR (simulated): 'Try again' is shown; no horizontal scroll", (await page.ev("(() => { const b = document.querySelector('#res-retry'); return !!b && b.getClientRects().length > 0; })()")) && (await noHorizontalScroll(page)));
  if (mobile) rec.record("touch (simulated error): 'Try again' is at least 40px tall", (await call(page, smallTargets, ["#res-retry"], 40)).length === 0);
  const posts503 = page.posts.length;
  await page.click("#res-retry");
  await page.waitFor("!document.querySelector('#res-error').hidden && document.querySelector('#mood-submit').disabled === false", 30000);
  rec.record("'Try again' re-sends the request (error shown again while it fails)", page.posts.length === posts503 + 1 && (await call(page, snapshot)).errorVisible);
  await page.clearMock();
  await page.click("#res-retry");
  await page.waitFor("document.querySelectorAll('#res-grid .pcard:not(.skeleton-card)').length > 0 || !document.querySelector('#res-empty').hidden", 60000, 100);
  await loadAllPosters(page, "#res-grid img");
  const back503 = await call(page, snapshot);
  rec.record("TRANSITION error -> success via 'Try again': cards, no skeletons, error gone, echo shown", back503.n > 0 && back503.gridChildren === back503.n && back503.skeletonNodes === 0 && !back503.errorVisible && !back503.echoHidden && back503.emptyBars.length === 0);
}

// ===========================================================================================================================
// Outage phase: the app was restarted with an invalid TMDB token, so every UNCACHED TMDB request fails. Needs the main phase first.
// ===========================================================================================================================
async function outagePhase(ctx) {
  const { page, rec, base, width, mobile } = ctx;
  console.log("  [9] TMDB unavailable");
  if (!(await signIn(page, base, rec, ctx.login))) return;
  page.allow(503, "/api/ai/mood");                                                  // the outage produces HTTP 503 on purpose
  await page.goto(base, "/AIDiscovery");
  await submitAndWait(ctx, "something romantic");                                    // never searched before, so it is not cached
  const s = await call(page, snapshot);
  rec.record("friendly error state, no crash", s.errorVisible && /temporarily unavailable/.test(s.errorText) && s.n === 0, s.errorText);
  rec.record("no technical details are shown", !/Exception|rejected|401|stack|token/i.test(s.errorText + s.emptyText));
  rec.record("ERROR: loading ended, grid emptied (no skeleton nodes), button enabled", s.skeletonNodes === 0 && s.gridChildren === 0 && s.gridHidden && s.busy === "false" && !s.submitDisabled);
  rec.record("ERROR: request echo is hidden (display:none, empty) and no empty bar is rendered", s.echoHidden && s.echoDisplay === "none" && s.echoHtml === "" && s.emptyBars.length === 0);
  rec.record("ERROR: no horizontal scroll", await noHorizontalScroll(page));
  rec.record("'Try again' button is shown", await page.ev("(() => { const b = document.querySelector('#res-retry'); return !!b && b.getClientRects().length > 0; })()"));
  if (mobile) rec.record("touch: 'Try again' is at least 40px tall", (await call(page, smallTargets, ["#res-retry"], 40)).length === 0);
  await checkA11y(page, rec, "error state");
  await page.shot(shotPath(ctx, "06-error"));
  const before = page.posts.length;
  await page.click("#res-retry");
  await page.waitFor("!document.querySelector('#res-error').hidden && document.querySelector('#mood-submit').disabled === false", 30000);
  rec.record("'Try again' sends the request again and shows the error again while TMDB is down", page.posts.length === before + 1 && (await call(page, snapshot)).errorVisible);

  await submitAndWait(ctx, "asdf qwerty");
  const nc = await call(page, snapshot);
  rec.record("a request that needs no catalog still works during the outage", nc.emptyVisible && nc.emptyText.startsWith(NO_SIGNAL) && !nc.errorVisible);

  await submitAndWait(ctx, PROMPT);                                                  // cached by the main phase
  const c = await call(page, snapshot);
  rec.record("a search cached earlier still returns results during the outage (cache resilience)", c.n > 0 && !c.errorVisible, c.n ? `${c.n} titles` : "no results: run the main phase first, it fills the TMDB cache");
  rec.record("TRANSITION error -> success: cards, no skeleton nodes, request echo visible again, error gone", c.n > 0 && c.gridChildren === c.n && c.skeletonNodes === 0 && !c.echoHidden && c.echoText.includes(PROMPT) && !c.errorVisible && c.emptyBars.length === 0);
  await submitAndWait(ctx, "something romantic");
  const again = await call(page, snapshot);
  rec.record("TRANSITION success -> error again: grid emptied and request echo hidden once more", again.errorVisible && again.gridChildren === 0 && again.skeletonNodes === 0 && again.echoHidden && again.emptyBars.length === 0);
  await page.shot(shotPath(ctx, "07-error-again"));
}

module.exports = { name: "mood", run: (ctx) => (ctx.phase === "outage" ? outagePhase(ctx) : mainPhase(ctx)) };
