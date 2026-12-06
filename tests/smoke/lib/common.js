"use strict";
// Page-level checks that any Discovery tab can reuse. They look at structure and behaviour, never at TMDB data (titles change).
const { sleep } = require("./cdp");

/** Runs a function inside the page: call(page, fn, arg1, arg2) */
const call = (page, fn, ...args) => page.ev(`(${fn.toString()})(${args.map((a) => JSON.stringify(a)).join(",")})`);

// ---------------------------------------------------------------------------------------------------------------------------
// Signing in. By default every run registers a brand-new user, so no run can depend on, or disturb, what an earlier run left behind.
// ---------------------------------------------------------------------------------------------------------------------------
async function signIn(page, base, rec, mode) {
  let who;
  if (mode === "demo") {
    await page.goto(base, "/Account/Login");
    await page.click("#demo-login");
    who = "the Development demo account";
  } else {
    const user = "smk" + Math.random().toString(36).slice(2, 10);
    await page.goto(base, "/Account/Register");
    await page.typeInto("#r-name", "Smoke Tester");
    await page.typeInto("#r-user", user);
    await page.typeInto("#r-email", `${user}@example.com`);
    await page.typeInto("#r-pass", "Passw0rdOK1");
    await page.typeInto("#r-conf", "Passw0rdOK1");
    await page.ev("(() => { const t = document.querySelector('#r-terms'); if (!t.checked) t.click(); })()");
    await sleep(900);                                              // the username-availability check runs in the background
    await page.click("#register-form button[type=submit]");
    who = `fresh user ${user}`;
  }
  await page.waitFor("!['/Account/Register', '/Account/Login'].includes(location.pathname)", 20000);
  await sleep(400);
  const authed = await page.ev("document.body.dataset.auth === '1'");
  rec.record(`signed in as ${who}`, authed);
  return authed;
}

// ---------------------------------------------------------------------------------------------------------------------------
// Layout
// ---------------------------------------------------------------------------------------------------------------------------
const noHorizontalScroll = (page) => page.ev("document.documentElement.scrollWidth <= window.innerWidth + 1");

/** Tap targets on touch devices: every visible element matching the selectors must be at least `min` CSS px tall. */
function smallTargets(selectors, min) {
  const found = [];
  for (const s of selectors) for (const e of document.querySelectorAll(s)) {
    if (e.getClientRects().length === 0) continue;
    const h = e.getBoundingClientRect().height;
    if (h < min) found.push(`${s} ${Math.round(h)}px`);
  }
  return found;
}

/** Below 1240 px the header collapses into a menu: the page's own link must still be reachable through it. */
async function checkNavReachable(page, rec, width, linkSelector, label) {
  const link = `(() => { const a = document.querySelector(${JSON.stringify(linkSelector)}); return !!a && a.getClientRects().length > 0; })()`;
  if (width > 1240) { rec.record(`${label} link is visible in the header`, await page.ev(link)); return; }
  const toggleVisible = await page.ev("(() => { const t = document.querySelector('.nav-toggle'); return !!t && t.getClientRects().length > 0; })()");
  rec.record("menu button is shown (header collapses at this width)", toggleVisible);
  if (!toggleVisible) return;
  rec.record(`${label} link is hidden until the menu is opened`, !(await page.ev(link)));
  await page.click(".nav-toggle");
  const open = await page.waitFor("document.querySelector('#main-nav').classList.contains('open')", 3000);
  rec.record(`menu opens (aria-expanded=true) and shows the ${label} link`, open !== false && (await page.ev("document.querySelector('.nav-toggle').getAttribute('aria-expanded')")) === "true" && (await page.ev(link)));
  await page.click(".nav-toggle");
}

// ---------------------------------------------------------------------------------------------------------------------------
// Accessibility attributes (structure only; this is not a replacement for a Lighthouse or screen-reader review)
// ---------------------------------------------------------------------------------------------------------------------------
function pageA11y() {
  const visible = (e) => e.getClientRects().length > 0 && getComputedStyle(e).visibility !== "hidden";
  const nameOf = (e) => {
    const lb = e.getAttribute("aria-labelledby");
    if (lb) return lb.split(/\s+/).map((id) => (document.getElementById(id) || {}).textContent || "").join(" ").trim();
    return (e.getAttribute("aria-label") || e.textContent || e.getAttribute("title") || (e.querySelector("img[alt]") || {}).alt || "").replace(/\s+/g, " ").trim();
  };
  const ids = {}; document.querySelectorAll("[id]").forEach((e) => { ids[e.id] = (ids[e.id] || 0) + 1; });
  const labelled = (e) => (e.labels && e.labels.length > 0) || e.getAttribute("aria-label") || e.getAttribute("aria-labelledby");
  const skip = document.querySelector("a.skip-link");
  return {
    lang: document.documentElement.lang,
    h1: document.querySelectorAll("h1").length,
    main: document.querySelectorAll("main").length,
    skipOk: !!skip && !!document.querySelector(skip.getAttribute("href")),
    dupIds: Object.keys(ids).filter((k) => ids[k] > 1),
    unnamed: [...document.querySelectorAll("button, a[href], [role=button]")].filter(visible).filter((e) => !nameOf(e)).map((e) => e.outerHTML.slice(0, 90)),
    unlabelled: [...document.querySelectorAll("input:not([type=hidden]), textarea, select")].filter(visible).filter((e) => !labelled(e)).map((e) => e.outerHTML.slice(0, 90)),
    navsUnlabelled: [...document.querySelectorAll("nav")].filter((n) => !n.getAttribute("aria-label") && !n.getAttribute("aria-labelledby")).length,
    imgsNoAlt: [...document.querySelectorAll("img")].filter((i) => !i.hasAttribute("alt")).length,
    badPressed: [...document.querySelectorAll("[aria-pressed]")].filter((e) => !["true", "false"].includes(e.getAttribute("aria-pressed"))).length,
  };
}

async function checkA11y(page, rec, where) {
  const a = await call(page, pageA11y);
  const r = (name, ok, detail) => rec.record(`a11y (${where}): ${name}`, ok, detail);
  r("page language is set", !!a.lang, a.lang);
  r("exactly one h1 and one main landmark", a.h1 === 1 && a.main === 1, `h1=${a.h1} main=${a.main}`);
  r("'Skip to content' link points at an existing target", a.skipOk);
  r("no duplicate element ids", a.dupIds.length === 0, a.dupIds.join(", "));
  r("every visible button and link has an accessible name", a.unnamed.length === 0, a.unnamed.join(" | "));
  r("every visible form field has a label", a.unlabelled.length === 0, a.unlabelled.join(" | "));
  r("every nav landmark is labelled", a.navsUnlabelled === 0, `${a.navsUnlabelled} without a label`);
  r("every image has an alt attribute", a.imgsNoAlt === 0, `${a.imgsNoAlt} without alt`);
  r("aria-pressed is always true or false", a.badPressed === 0);
}

/** Posters are lazy-loaded: scroll down one screen at a time so every row passes through the viewport, wait for them, return to the top. */
async function loadAllPosters(page, imgSelector) {
  await page.ev(`(async () => { const step = Math.max(200, window.innerHeight - 100);
    for (let y = 0; y < document.body.scrollHeight; y += step) { window.scrollTo(0, y); await new Promise((r) => setTimeout(r, 150)); }
    window.scrollTo(0, document.body.scrollHeight); })()`);
  await page.waitFor(`[...document.querySelectorAll(${JSON.stringify(imgSelector)})].every((i) => i.complete)`, 15000, 100);
  await page.ev("window.scrollTo(0, 0)");
}

module.exports = { call, signIn, noHorizontalScroll, smallTargets, checkNavReachable, checkA11y, loadAllPosters };
