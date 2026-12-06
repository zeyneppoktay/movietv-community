"use strict";
// Smoke suite for AI Discovery > Chat. Structure and behaviour only: TMDB data is live, so no movie title is ever asserted.
// Suggestions are checked against the reply text instead (the Demo AI names only the catalog titles it suggests).
const path = require("path");
const { call, signIn, noHorizontalScroll, smallTargets, checkNavReachable, checkA11y, loadAllPosters } = require("../lib/common");

const FRIENDLY_503 = "Movie and TV data is temporarily unavailable, so we could not find titles. Please try again in a moment.";
const PROMPT = "I want a funny movie for tonight";

/** Runs in the page: a structural snapshot of the conversation. */
function snapshot() {
  const q = (s) => document.querySelector(s);
  const log = q("#aic-log");
  const users = [...log.querySelectorAll(".aic-msg-user")], bots = [...log.querySelectorAll(".aic-msg-bot")];
  const last = bots[bots.length - 1];
  const cards = last ? [...last.querySelectorAll(".pcard:not(.skeleton-card)")] : [];
  const vis = (e) => !!e && !e.hidden && e.getClientRects().length > 0;
  return {
    users: users.length, bots: bots.length, userTexts: users.map((u) => u.querySelector("p").textContent),
    botText: last ? last.querySelector(":scope > p").textContent : "", cards: cards.length,
    types: [...new Set(cards.map((c) => c.dataset.type))], ids: cards.map((c) => c.dataset.id),
    titles: cards.map((c) => c.querySelector(".pcard-title").textContent.trim()),
    hrefs: cards.map((c) => c.querySelector(".pcard-title a").getAttribute("href")),
    scores: cards.map((c) => parseInt(c.querySelector(".meter .m-label b").textContent, 10)),
    meters: cards.filter((c) => c.querySelector('.meter[role="img"][aria-label]')).length,
    why: cards.map((c) => (c.querySelector(".ai-why") || {}).textContent || ""),
    wlPressed: cards.map((c) => { const b = c.querySelector("[data-wl]"); return b ? b.getAttribute("aria-pressed") : null; }),
    imgs: last ? [...last.querySelectorAll("img")].map((i) => ({ src: i.src, ok: i.complete && i.naturalWidth > 0 })) : [],
    badges: bots.map((b) => ({ text: b.querySelector(".aic-msg-who").textContent.trim(), n: b.querySelector(".aic-msg-who").children.length })),
    provider: q("#aic-provider").textContent.trim(),
    welcomeVisible: vis(q("#aic-welcome")), clearVisible: vis(q("#aic-clear")), typingVisible: vis(q("#aic-typing")),
    errorVisible: vis(q("#aic-error")), errorText: q("#aic-error-text").textContent.trim(), retryVisible: vis(q("#aic-retry")),
    sendDisabled: q("#aic-send").disabled, formBusy: q("#aic-form").getAttribute("aria-busy"), inputValue: q("#aic-input").value,
    focusId: document.activeElement && document.activeElement.id, inputErr: q("#aic-input-error").textContent,
    invalid: q("#aic-input").getAttribute("aria-invalid"), count: q("#aic-count").textContent.trim(),
    catNote: vis(q("#aic-catalog-note")) ? q("#aic-catalog-note").textContent.trim() : null,
    stored: Object.keys(sessionStorage).filter((k) => k.startsWith("mtc.ai.chat.v1:")).length,
    outside: cards.filter((c) => { const r = c.getBoundingClientRect(); return r.left < -1 || r.right > window.innerWidth + 1; }).length,
    logScroll: { top: log.scrollTop, max: log.scrollHeight - log.clientHeight },
  };
}

const shotPath = (ctx, name) => path.join(ctx.out, "screenshots", `${ctx.label}-${ctx.phase}-${name}.png`);

/** Types a message, presses Send, waits until the assistant has answered (or an error is shown). */
async function ask(ctx, text, expectBots) {
  await ctx.page.typeInto("#aic-input", text);
  await ctx.page.click("#aic-send");
  const done = await ctx.page.waitFor(`document.querySelectorAll('#aic-log .aic-msg-bot').length >= ${expectBots} || !document.querySelector('#aic-error').hidden`, 60000, 100);
  await loadAllPosters(ctx.page, "#aic-log img");
  return done !== false;
}

async function mainPhase(ctx) {
  const { page, rec, base, width, mobile } = ctx;

  // ---- 1. public page ----
  console.log("  [1] public page");
  rec.record("page opens", await page.goto(base, "/AIDiscovery/Chat"));
  const pub = await call(page, () => ({
    title: document.title, auth: document.body.dataset.auth, h1: document.querySelector("h1").textContent.replace(/\s+/g, " "),
    nav: (document.querySelector("a[data-nav=ai]") || { getAttribute: () => null }).getAttribute("href"),
    current: (document.querySelector("a[data-nav=ai]") || { getAttribute: () => null }).getAttribute("aria-current"),
    tabs: [...document.querySelectorAll(".ai-nav > *")].map((t) => `${t.tagName}${t.getAttribute("aria-current") ? ":current" : ""}:${t.getAttribute("href") || ""}`),
    soon: document.querySelectorAll(".ai-nav .tab-soon").length,
    examples: document.querySelectorAll("#aic-examples .chip").length, note: (document.querySelector(".note.sim") || {}).textContent || "",
    sampleNote: !!document.querySelector(".source-note.is-sample"), loginHint: document.body.textContent.includes("You will be asked to log in first"),
    log: (() => { const l = document.querySelector("#aic-log"); return { role: l.getAttribute("role"), live: l.getAttribute("aria-live"), label: l.getAttribute("aria-label"), tab: l.tabIndex }; })(),
    maxlen: document.querySelector("#aic-input").getAttribute("maxlength"), labelled: !!document.querySelector("label[for=aic-input]"),
    welcome: !document.querySelector("#aic-welcome").hidden, clearHidden: document.querySelector("#aic-clear").hidden,
    typingHidden: document.querySelector("#aic-typing").hidden, errorHidden: document.querySelector("#aic-error").hidden,
  }));
  rec.record("title mentions Chat and AI Discovery; visitor session", /Chat/.test(pub.title) && /AI Discovery/.test(pub.title) && pub.auth === "0", pub.title);
  rec.record("headline is shown", /Ask about movies and TV/.test(pub.h1), pub.h1);
  rec.record("header link is marked current", pub.nav === "/AIDiscovery" && pub.current === "page");
  rec.record("tabs: Mood, For you, Compare are links; Chat is an ENABLED current link (no disabled label)",
    pub.tabs.join() === "A:/AIDiscovery,A:/AIDiscovery/ForYou,A:/AIDiscovery/Compare,A:current:/AIDiscovery/Chat" && pub.soon === 0, pub.tabs.join());
  rec.record("top note: Demo AI, rule-based, not a language model", /Demo AI/.test(pub.note) && /not a language model/.test(pub.note) && /does not understand full sentences/.test(pub.note));
  rec.record("log region: role=log, polite live region, named, keyboard-focusable", pub.log.role === "log" && pub.log.live === "polite" && !!pub.log.label && pub.log.tab === 0, JSON.stringify(pub.log));
  rec.record("message box is labelled and limited to 1000 characters; 4 example questions; welcome shown; Clear/typing/error hidden",
    pub.labelled && pub.maxlen === "1000" && pub.examples === 4 && pub.welcome && pub.clearHidden && pub.typingHidden && pub.errorHidden);
  rec.record("live catalog: no sample-data note; visitor hint shown", !pub.sampleNote && pub.loginHint);
  rec.record("no horizontal scroll", await noHorizontalScroll(page));
  await checkNavReachable(page, rec, width, "a[data-nav=ai]", "AI Discovery");
  await checkA11y(page, rec, "public page");
  if (mobile) {
    const small = await call(page, smallTargets, ["#aic-send", "#aic-examples .chip", ".nav-toggle"], 40);
    rec.record("touch: Send and example chips are at least 40px tall", small.length === 0, small.join(", "));
  }
  await page.shot(shotPath(ctx, "01-public"));

  // ---- 2. visitor: Send opens the login dialog and sends nothing ----
  console.log("  [2] visitor");
  await page.click("#aic-examples .chip");
  const filled = await page.ev("document.querySelector('#aic-input').value.length");
  rec.record("an example fills the message box (and does not send it)", filled > 10 && page.posts.length === 0, `${filled} characters`);
  const before = page.posts.length;
  await page.click("#aic-send");
  const dlg = await page.waitFor("(() => { const d = document.getElementById('login-dialog'); return !!d && d.open; })()", 5000);
  const d = await call(page, () => { const x = document.getElementById("login-dialog"); return x ? { text: x.textContent.replace(/\s+/g, " "), links: [...x.querySelectorAll("a")].map((a) => a.getAttribute("href")), focusInside: x.contains(document.activeElement) } : null; });
  rec.record("login dialog opens with Log in / Register links that come back to the chat page", dlg !== false && !!d && /Log in to continue/.test(d.text) && d.links.some((l) => l.startsWith("/Account/Login?returnUrl=%2FAIDiscovery%2FChat")) && d.links.some((l) => l.startsWith("/Account/Register?returnUrl=")), d && d.links.join(", "));
  rec.record("keyboard focus moved into the dialog; no request was sent; no conversation was created", !!d && d.focusInside && page.posts.length === before && (await call(page, snapshot)).users === 0);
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
  await page.goto(base, "/AIDiscovery/Chat");
  rec.record("member sees no 'asked to log in' hint", !(await page.ev("document.body.textContent.includes('You will be asked to log in first')")));
  const p0 = page.posts.length;
  await page.click("#aic-send"); await page.waitFor("!!document.querySelector('#aic-input-error').textContent", 2000);
  const blank = await call(page, snapshot);
  rec.record("blank: message (role=alert), field invalid + focused, no request, no message added",
    blank.inputErr === "Type a question before sending." && (await page.ev("document.querySelector('#aic-input-error').getAttribute('role')")) === "alert" && blank.invalid === "true" && blank.focusId === "aic-input" && page.posts.length === p0 && blank.users === 0, blank.inputErr);
  await page.typeInto("#aic-input", "      "); await page.click("#aic-send");
  rec.record("whitespace-only is treated as blank", (await page.text("#aic-input-error")) === "Type a question before sending." && page.posts.length === p0);
  await page.ev("(() => { const t = document.querySelector('#aic-input'); t.value = 'a'.repeat(1050); t.dispatchEvent(new Event('input', { bubbles: true })); })()");
  const counter = (await page.text("#aic-count")).trim();
  await page.click("#aic-send");
  rec.record("1050 characters: counter shows it, message shown, no request", counter === "1050 / 1000" && (await page.text("#aic-input-error")) === "Please keep your message to 1000 characters." && page.posts.length === p0, counter);
  await page.typeInto("#aic-input", "x".repeat(1100));
  rec.record("typing is stopped at 1000 characters", (await page.ev("document.querySelector('#aic-input').value.length")) === 1000);
  page.allow(400, "/api/ai/chat");
  const s1001 = await page.ev("MTC.api('/api/ai/chat', { method: 'POST', body: { message: 'a'.repeat(1001) } }).then((r) => ({ status: r.status, error: r.error }))");
  rec.record("server rejects 1001 characters (HTTP 400, clear message)", s1001.status === 400 && /1000/.test(s1001.error), `${s1001.status} ${s1001.error}`);
  const sBlank = await page.ev("MTC.api('/api/ai/chat', { method: 'POST', body: { message: '   ' } }).then((r) => ({ status: r.status, error: r.error }))");
  rec.record("server rejects a blank message (HTTP 400)", sBlank.status === 400 && sBlank.error === "Your message is required.", `${sBlank.status} ${sBlank.error}`);
  const sNoHeader = await page.ev("fetch('/api/ai/chat', { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ message: 'hi' }) }).then((r) => r.status)");
  rec.record("a request without the antiforgery header is rejected (HTTP 400)", sNoHeader === 400, String(sNoHeader));

  // ---- 5. keyboard: Shift+Enter is a new line, Enter and Ctrl+Enter send ----
  console.log("  [5] keyboard");
  await page.goto(base, "/AIDiscovery/Chat");
  await page.typeInto("#aic-input", "line one");
  const p1 = page.posts.length;
  await page.ev("(() => { const t = document.querySelector('#aic-input'); const e = new KeyboardEvent('keydown', { key: 'Enter', shiftKey: true, bubbles: true, cancelable: true }); t.dispatchEvent(e); window.__shiftPrevented = e.defaultPrevented; })()");
  rec.record("Shift+Enter is left alone (new line) and sends nothing", (await page.ev("window.__shiftPrevented")) === false && page.posts.length === p1);
  await page.typeInto("#aic-input", "hello");
  await page.key("Enter");
  const enter = await page.waitFor("document.querySelectorAll('#aic-log .aic-msg-bot').length >= 1 || !document.querySelector('#aic-error').hidden", 60000);
  rec.record("Enter sends the message and an answer appears", enter !== false && (await call(page, snapshot)).bots === 1);
  await page.typeInto("#aic-input", "asdf qwerty");
  await page.key("Enter", { ctrl: true });
  const ctrlEnter = await page.waitFor("document.querySelectorAll('#aic-log .aic-msg-bot').length >= 2 || !document.querySelector('#aic-error').hidden", 60000);
  rec.record("Ctrl+Enter sends too", ctrlEnter !== false && (await call(page, snapshot)).bots === 2);

  // ---- 6. a real conversation turn ----
  console.log("  [6] conversation");
  await page.goto(base, "/AIDiscovery/Chat");
  await page.ev("document.querySelector('#aic-clear').hidden || document.querySelector('#aic-clear').click()");
  await page.typeInto("#aic-input", PROMPT);
  rec.record("character counter follows the text", (await page.text("#aic-count")).trim() === `${PROMPT.length} / 1000`);
  const loading = await page.ev(`(() => { document.querySelector('#aic-send').click(); const q = (s) => document.querySelector(s);
    return { typing: !q('#aic-typing').hidden, typingRole: q('#aic-typing').getAttribute('role'), sendDisabled: q('#aic-send').disabled, busy: q('#aic-form').getAttribute('aria-busy'),
      user: [...document.querySelectorAll('#aic-log .aic-msg-user p')].map((p) => p.textContent), cleared: q('#aic-input').value === '' }; })()`);
  rec.record("loading state (same tick as the click): typing indicator, Send disabled, aria-busy, own message shown, box emptied",
    loading.typing && loading.typingRole === "status" && loading.sendDisabled && loading.busy === "true" && loading.user.join() === PROMPT && loading.cleared, JSON.stringify(loading));
  await page.waitFor("document.querySelectorAll('#aic-log .aic-msg-bot').length >= 1 || !document.querySelector('#aic-error').hidden", 60000);
  await loadAllPosters(page, "#aic-log img");
  const s = await call(page, snapshot);
  rec.record("one answer; the typing indicator is gone and Send works again", s.bots === 1 && s.users === 1 && !s.typingVisible && !s.sendDisabled && s.formBusy !== "true", JSON.stringify({ bots: s.bots, typing: s.typingVisible }));
  rec.record("answer is labelled 'Demo AI' once (badge only); header shows the provider", s.badges.length === 1 && s.badges[0].text === "Demo AI" && s.badges[0].n === 1 && s.provider === "Demo AI", JSON.stringify(s.badges));
  rec.record("1 to 5 suggestion cards, every one a film (the message says 'movie')", s.cards >= 1 && s.cards <= 5 && s.types.join() === "movie", `${s.cards} cards`);
  rec.record("GROUNDING: every suggested title appears in the reply, and each links to /title/movie/<its id>",
    s.titles.every((t) => s.botText.includes(t)) && s.hrefs.every((h, i) => h === `/title/movie/${s.ids[i]}`), s.botText.slice(0, 120));
  rec.record("cards carry a 0-100 score meter, an explanation and an Add to watchlist button (not pressed)", s.meters === s.cards && s.scores.every((x) => x >= 0 && x <= 100) && s.why.every((w) => w.trim().length > 10) && s.wlPressed.every((x) => x === "false"));
  rec.record("posters come from the TMDB image CDN and loaded (or generated art)", s.imgs.every((i) => i.src.startsWith("https://image.tmdb.org/t/p/") && i.ok), `${s.imgs.filter((i) => i.ok).length} loaded`);
  rec.record("focus stays in the message box; box is empty; no error, no sample note", s.focusId === "aic-input" && s.inputValue === "" && !s.errorVisible && !s.catNote && !s.welcomeVisible && s.clearVisible);
  rec.record("no card extends past the viewport; no horizontal scroll", s.outside === 0 && (await noHorizontalScroll(page)));
  rec.record("the conversation is saved for this tab only (sessionStorage), not on the server", s.stored === 1 && (await page.ev("localStorage.length === 0 || ![...Array(localStorage.length).keys()].some((i) => localStorage.key(i).startsWith('mtc.ai.chat'))")));
  await checkA11y(page, rec, "conversation");
  if (mobile) {
    const small = await call(page, smallTargets, ["#aic-log [data-wl]", "#aic-send", "#aic-clear"], 40);
    rec.record("touch: Add to watchlist, Send and Clear are at least 40px tall", small.length === 0, small.join(", "));
  }
  await page.shot(shotPath(ctx, "03-answer"));

  // ---- 7. watchlist: only the member's own click saves a title ----
  console.log("  [7] watchlist");
  const target = { id: s.ids[0], title: s.titles[0] };
  const wl0 = await page.ev("MTC.api('/api/watchlist').then((r) => (r.data.items || r.data).length)");
  rec.record("asking did not add anything to the watchlist", wl0 === 0, String(wl0));
  await page.ev(`document.querySelector('#aic-log .pcard[data-id="${target.id}"] [data-wl]').click()`);
  const toast = await page.waitFor("[...document.querySelectorAll('.toast')].some((t) => t.textContent.includes('Added'))", 10000);
  rec.record("Add to watchlist: toast, and the button shows it is saved", toast !== false && (await page.ev(`document.querySelector('#aic-log .pcard[data-id="${target.id}"] [data-wl]').getAttribute('aria-pressed')`)) === "true");
  const wl = await page.ev("MTC.api('/api/watchlist').then((r) => (r.data.items || r.data).map((i) => ({ tmdbId: i.tmdbId, status: i.status })))");
  rec.record("the server's watchlist holds exactly that title as 'planned'", wl.length === 1 && String(wl[0].tmdbId) === target.id && wl[0].status === "planned", JSON.stringify(wl));

  // ---- 8. history survives a reload; Clear works ----
  console.log("  [8] reload and clear");
  await page.goto(base, "/AIDiscovery/Chat");
  await page.waitFor("document.querySelectorAll('#aic-log .aic-msg').length >= 2", 10000);
  await loadAllPosters(page, "#aic-log img");
  await page.waitFor("!!document.querySelector('#aic-log .pcard [data-wl][aria-pressed=true]')", 10000);   // the watchlist buttons sync in the background
  const r = await call(page, snapshot);
  rec.record("after a reload the same conversation is back (own message, answer, cards)", r.users === 1 && r.bots === 1 && r.userTexts[0] === PROMPT && r.cards === s.cards && r.ids.join() === s.ids.join(), JSON.stringify({ users: r.users, bots: r.bots, cards: r.cards }));
  rec.record("restored: welcome hidden, Clear shown, provider label shown, saved title still shows as saved, no error",
    !r.welcomeVisible && r.clearVisible && r.provider === "Demo AI" && r.wlPressed[r.ids.indexOf(target.id)] === "true" && !r.errorVisible);
  await page.shot(shotPath(ctx, "04-restored"));
  const p2 = page.posts.length;
  await page.click("#aic-clear");
  await page.waitFor("!document.querySelector('#aic-welcome').hidden", 3000);
  const c1 = await call(page, snapshot);
  rec.record("Clear conversation: messages gone, welcome back, Clear hidden, storage emptied, focus in the box, no request",
    c1.users === 0 && c1.bots === 0 && c1.welcomeVisible && !c1.clearVisible && c1.stored === 0 && c1.focusId === "aic-input" && page.posts.length === p2);
  await page.goto(base, "/AIDiscovery/Chat");
  const c2 = await call(page, snapshot);
  rec.record("after a reload the cleared conversation stays cleared", c2.users === 0 && c2.welcomeVisible);

  // ---- 9. a message with nothing to suggest: a friendly reply, not an error ----
  console.log("  [9] no match");
  const gotEmpty = await ask(ctx, "asdf qwerty", 1);
  const e = await call(page, snapshot);
  rec.record("unreadable message: a normal reply with no cards and no error state", gotEmpty && e.bots === 1 && e.cards === 0 && e.botText.length > 20 && !e.errorVisible, e.botText.slice(0, 80));
  rec.record("the reply says what to try (a mood or a genre) and is labelled Demo AI", /mood|genre/i.test(e.botText) && e.badges[0].text === "Demo AI");
  await page.shot(shotPath(ctx, "05-no-match"));

  // ---- 10. simulated TMDB outage: friendly error, Try again, recovery ----
  console.log("  [10] error and retry");
  await page.click("#aic-clear");
  page.allow(503, "/api/ai/chat");
  await page.mockResponse("/api/ai/chat", 503, { error: FRIENDLY_503 });
  await page.typeInto("#aic-input", "something funny");
  await page.click("#aic-send");
  await page.waitFor("!document.querySelector('#aic-error').hidden", 15000);
  const x = await call(page, snapshot);
  rec.record("503: friendly error with the server's message; no technical detail; typing indicator gone; Send usable",
    x.errorVisible && x.errorText === FRIENDLY_503 && !/Exception|stack|token/i.test(x.errorText) && !x.typingVisible && !x.sendDisabled, x.errorText);
  rec.record("503: the member's message stays visible, no answer was invented, 'Try again' is shown and focused", x.users === 1 && x.bots === 0 && x.retryVisible && x.focusId === "aic-retry");
  rec.record("503: no horizontal scroll", await noHorizontalScroll(page));
  if (mobile) rec.record("touch: 'Try again' is at least 40px tall", (await call(page, smallTargets, ["#aic-retry"], 40)).length === 0);
  await checkA11y(page, rec, "error state");
  await page.shot(shotPath(ctx, "06-error"));
  const p3 = page.posts.length;
  await page.click("#aic-retry");
  await page.waitFor("!document.querySelector('#aic-error').hidden && !document.querySelector('#aic-typing').offsetParent", 15000);
  rec.record("'Try again' sends the request again (still failing while the outage is simulated)", page.posts.length === p3 + 1 && (await call(page, snapshot)).errorVisible);
  await page.clearMock();
  await page.click("#aic-retry");
  await page.waitFor("document.querySelectorAll('#aic-log .aic-msg-bot').length >= 1", 60000);
  const ok = await call(page, snapshot);
  rec.record("RECOVERY: after the outage 'Try again' gets the answer; error gone; the message is not duplicated", ok.bots === 1 && ok.users === 1 && !ok.errorVisible && !ok.typingVisible && ok.userTexts[0] === "something funny");

  // ---- 11. a second turn keeps the conversation ----
  console.log("  [11] second turn");
  await ask(ctx, "and something with sci-fi", 2);
  const t2 = await call(page, snapshot);
  rec.record("second turn: two messages from the member, two answers, in order", t2.users === 2 && t2.bots === 2 && t2.userTexts[1] === "and something with sci-fi");
  rec.record("the log scrolls to the newest message", t2.logScroll.max <= 0 || t2.logScroll.top >= t2.logScroll.max - 2, JSON.stringify(t2.logScroll));
  rec.record("no horizontal scroll with a longer conversation", await noHorizontalScroll(page));
  await page.shot(shotPath(ctx, "07-two-turns"));
  const real = await page.ev("MTC.api('/api/watchlist').then((r) => (r.data.items || r.data).length)");
  rec.record("the whole conversation changed nothing in the watchlist except the title the member added", real === 1, String(real));
}

// Outage phase: the app runs with an invalid TMDB token, so every uncached request to TMDB fails for real.
async function outagePhase(ctx) {
  const { page, rec, base } = ctx;
  console.log("  [12] TMDB unavailable");
  if (!(await signIn(page, base, rec, ctx.login))) return;
  page.allow(503, "/api/ai/chat");
  await page.goto(base, "/AIDiscovery/Chat");
  await ask(ctx, "something romantic", 1);
  const s = await call(page, snapshot);
  rec.record("friendly error state, no crash", s.errorVisible && /temporarily unavailable/.test(s.errorText) && s.bots === 0, s.errorText);
  rec.record("no technical details are shown", !/Exception|rejected|401|stack|token/i.test(s.errorText));
  await ask(ctx, "hello", 1);
  const hi = await call(page, snapshot);
  rec.record("a message that needs no catalog still gets an answer during the outage", hi.bots >= 1 && !hi.errorVisible);
}

module.exports = { name: "chat", run: (ctx) => (ctx.phase === "outage" ? outagePhase(ctx) : mainPhase(ctx)) };
