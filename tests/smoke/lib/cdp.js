"use strict";
// Minimal Chrome DevTools Protocol client for the smoke tests. No npm packages: it needs Node >= 22 (built-in WebSocket)
// and an installed Edge or Chrome. Each browser gets its own throw-away profile folder; it never touches a user profile.
//
// Failure handling (so a run can never wait forever):
//  * every DevTools command has a time limit (default 30 s) and fails with a CdpError of kind "timeout";
//  * if the DevTools connection closes, every pending and later command fails at once with kind "disconnected";
//  * a second, browser-level connection watches for windows the test did not open (for example Edge's sync-confirmation dialog in a fresh
//    profile) and closes them through DevTools; they are reported, never ignored.
// The browser process the driver started is only ever ended by close(), by its own process id.
const { spawn, execSync } = require("child_process");
const fs = require("fs"), path = require("path"), http = require("http");

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const getJson = (url) => new Promise((res, rej) => http.get(url, (r) => {
  let d = ""; r.on("data", (c) => (d += c)); r.on("end", () => { try { res(JSON.parse(d)); } catch (e) { rej(e); } });
}).on("error", rej));

/** An infrastructure problem (not a failed test assertion). kind: "disconnected" | "timeout" | "aborted" | "launch". */
class CdpError extends Error {
  constructor(kind, message) { super(message); this.name = "CdpError"; this.kind = kind; }
}

const LOCAL = process.env.LOCALAPPDATA || "";
const PATHS = {
  edge: [process.env.SMOKE_EDGE_PATH, "C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe", "C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe"],
  chrome: [process.env.SMOKE_CHROME_PATH, "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe", "C:\\Program Files (x86)\\Google\\Chrome\\Application\\chrome.exe", path.join(LOCAL, "Google\\Chrome\\Application\\chrome.exe")],
};

function findBrowser(name) {
  const p = (PATHS[name] || []).find((x) => x && fs.existsSync(x));
  if (!p) throw new Error(`${name} was not found. Install it or set SMOKE_${String(name).toUpperCase()}_PATH to its executable.`);
  return p;
}

class CDP {
  constructor(url, { label = "page", timeoutMs = 30000 } = {}) {
    this.label = label; this.timeoutMs = timeoutMs; this.id = 0; this.pending = new Map(); this.handlers = []; this.failure = null;
    this.ws = new WebSocket(url);
    this.isOpen = false;
    this.opened = new Promise((res, rej) => {
      this.ws.onopen = () => { this.isOpen = true; res(); };
      // A socket error before the connection opened means it could not be opened. After that, the close event that follows says what happened.
      this.ws.onerror = () => { if (this.isOpen) return; const e = new CdpError("disconnected", `${label}: the DevTools connection could not be opened`); this._fail(e); rej(e); };
    });
    this.ws.onclose = (ev) => this._fail(new CdpError("disconnected", `${label}: the DevTools connection was closed by the browser${ev && ev.code ? ` (code ${ev.code})` : ""}`));
    this.ws.onmessage = (m) => {
      const msg = JSON.parse(m.data);
      if (msg.id && this.pending.has(msg.id)) {
        const p = this.pending.get(msg.id); this.pending.delete(msg.id); clearTimeout(p.timer);
        msg.error ? p.rej(new Error(msg.error.message)) : p.res(msg.result);
      } else if (msg.method) this.handlers.forEach((h) => h(msg));
    };
  }

  /** Marks the connection as failed and rejects everything waiting on it. Later sends fail immediately with the same error. */
  _fail(err) {
    if (this.failure) return;
    this.failure = err;
    for (const p of this.pending.values()) { clearTimeout(p.timer); p.rej(err); }
    this.pending.clear();
    this.handlers.forEach((h) => { try { h({ method: "CDP.failed", params: { error: err } }); } catch { /* ignore */ } });
  }

  /** Gives up on this connection on purpose (for example when a whole combination exceeded its time limit). */
  abort(reason) { this._fail(new CdpError("aborted", `${this.label}: ${reason}`)); try { this.ws.close(); } catch { /* already closed */ } }

  send(method, params = {}, timeoutMs = this.timeoutMs) {
    if (this.failure) return Promise.reject(this.failure);
    const id = ++this.id;
    return new Promise((res, rej) => {
      const timer = setTimeout(() => {
        this.pending.delete(id);
        rej(new CdpError("timeout", `${this.label}: ${method} got no answer within ${Math.round(timeoutMs / 1000)} s`));
      }, timeoutMs);
      this.pending.set(id, { res, rej, timer });
      try { this.ws.send(JSON.stringify({ id, method, params })); }
      catch { clearTimeout(timer); this.pending.delete(id); rej(this.failure || new CdpError("disconnected", `${this.label}: could not send ${method}, the connection is closed`)); }
    });
  }
  on(fn) { this.handlers.push(fn); }
}

/** One browser tab: evaluate, wait, navigate, type, click, screenshot, and a record of everything that went wrong in the page. */
class Page {
  constructor(wsUrl, options) {
    this.cdp = new CDP(wsUrl, options);
    this.console = []; this.exceptions = []; this.bad = []; this.failed = []; this.posts = []; this.allowed = [];
    this._reqs = new Map();
  }

  async init() {
    await this.cdp.opened;
    this.cdp.on((m) => {
      const p = m.params;
      if (m.method === "Runtime.consoleAPICalled") this.console.push({ type: p.type, text: p.args.map((a) => a.value ?? a.description ?? "").join(" ") });
      else if (m.method === "Runtime.exceptionThrown") this.exceptions.push(p.exceptionDetails.exception?.description || p.exceptionDetails.text);
      else if (m.method === "Network.requestWillBeSent") { this._reqs.set(p.requestId, { url: p.request.url, method: p.request.method }); if (p.request.method === "POST") this.posts.push(p.request.url); }
      else if (m.method === "Network.responseReceived" && p.response.status >= 400) this.bad.push({ status: p.response.status, url: p.response.url });
      else if (m.method === "Fetch.requestPaused") this._answerPaused(p);
      else if (m.method === "Network.loadingFailed" && p.errorText !== "net::ERR_ABORTED") this.failed.push({ url: (this._reqs.get(p.requestId) || {}).url, error: p.errorText });
    });
    for (const d of ["Page", "Runtime", "Network"]) await this.cdp.send(d + ".enable");
  }

  /** Width in CSS px. Narrow widths emulate a phone or tablet: touch input and a coarse pointer, like a real device. */
  async setViewport(width, mobile) {
    await this.cdp.send("Emulation.setDeviceMetricsOverride", { width, height: mobile ? 900 : 1000, deviceScaleFactor: 1, mobile });
    await this.cdp.send("Emulation.setTouchEmulationEnabled", mobile ? { enabled: true, maxTouchPoints: 5 } : { enabled: false });
    await this.cdp.send("Emulation.setEmulatedMedia", { features: mobile ? [{ name: "pointer", value: "coarse" }, { name: "hover", value: "none" }] : [] });
  }

  async ev(expr) {
    const r = await this.cdp.send("Runtime.evaluate", { expression: expr, awaitPromise: true, returnByValue: true });
    if (r.exceptionDetails) throw new Error("eval failed: " + (r.exceptionDetails.exception?.description || r.exceptionDetails.text));
    return r.result.value;
  }

  /**
   * Polls a JavaScript expression until it is truthy. Returns the milliseconds waited, or false on timeout. An error thrown by the page
   * while it navigates is ignored; a DevTools failure (disconnected, no answer) is NOT: it propagates so the run can report it.
   */
  async waitFor(expr, timeout = 15000, step = 100) {
    const t0 = Date.now();
    while (Date.now() - t0 < timeout) {
      try { if (await this.ev(expr)) return Date.now() - t0; } catch (e) { if (e instanceof CdpError) throw e; /* the page is navigating */ }
      await sleep(step);
    }
    return false;
  }

  async goto(base, p) {
    await this.cdp.send("Page.navigate", { url: base + p });
    await sleep(300);
    const ok = await this.waitFor(`location.pathname === ${JSON.stringify(p.split("?")[0])} && document.readyState === 'complete'`, 30000);
    await sleep(300);
    return ok !== false;
  }

  async shot(file) {
    fs.mkdirSync(path.dirname(file), { recursive: true });
    const r = await this.cdp.send("Page.captureScreenshot", { format: "png", captureBeyondViewport: true }, 60000);
    fs.writeFileSync(file, Buffer.from(r.data, "base64"));
  }

  async typeInto(sel, text) {
    await this.ev(`(() => { const e = document.querySelector(${JSON.stringify(sel)}); e.focus(); e.value = ""; e.dispatchEvent(new Event("input", { bubbles: true })); })()`);
    if (text) await this.cdp.send("Input.insertText", { text });
  }

  click(sel) { return this.ev(`document.querySelector(${JSON.stringify(sel)}).click()`); }
  text(sel) { return this.ev(`(document.querySelector(${JSON.stringify(sel)}) || {}).textContent`); }

  async key(key, { ctrl = false } = {}) {
    const base = { key, code: key, windowsVirtualKeyCode: key === "Enter" ? 13 : key === "Escape" ? 27 : 0, modifiers: ctrl ? 2 : 0 };
    await this.cdp.send("Input.dispatchKeyEvent", { type: "keyDown", ...base });
    await this.cdp.send("Input.dispatchKeyEvent", { type: "keyUp", ...base });
  }

  /**
   * Answers requests whose URL contains <urlPart> with a fixed JSON response (for example a 503) instead of sending them, so a UI error
   * state can be exercised on demand. This simulates a server answer; it does not prove the server produces it (the xUnit tests do).
   */
  async mockResponse(urlPart, status, bodyObject) {
    this._mock = { urlPart, status, body: JSON.stringify(bodyObject) };
    await this.cdp.send("Fetch.enable", { patterns: [{ urlPattern: "*" + urlPart + "*" }] });
  }
  async clearMock() { this._mock = null; await this.cdp.send("Fetch.disable"); }
  _answerPaused(p) {
    const m = this._mock;
    const done = (promise) => promise.catch(() => { /* the connection is gone: the run reports that itself */ });
    if (m && p.request.url.includes(m.urlPart))
      done(this.cdp.send("Fetch.fulfillRequest", { requestId: p.requestId, responseCode: m.status, responseHeaders: [{ name: "Content-Type", value: "application/json" }], body: Buffer.from(m.body).toString("base64") }));
    else done(this.cdp.send("Fetch.continueRequest", { requestId: p.requestId }));
  }

  /** Declare an HTTP error the test provokes on purpose (so it is not reported as unexpected). */
  allow(status, urlPart) { this.allowed.push({ status, urlPart }); }
  unexpectedBad() { return this.bad.filter((b) => !this.allowed.some((a) => a.status === b.status && b.url.includes(a.urlPart))); }
  consoleProblems() { return this.console.filter((c) => c.type === "error" || c.type === "warning"); }
}

function killTree(proc) { try { execSync(`taskkill /PID ${proc.pid} /T /F`, { stdio: "ignore" }); } catch { /* already closed */ } }

/** Browser-owned windows (settings, sign-in and sync dialogs, version pages) that a test never opens. */
const BROWSER_UI = /^(edge|chrome|chrome-untrusted|devtools):\/\//i;

/**
 * Starts a browser with its own throw-away profile and attaches to its first page. Returns
 * { version, page, unexpected, close }: `unexpected` lists windows the test did not open (with whether they were closed again).
 * Options: commandTimeoutMs (per DevTools command), extraArgs.
 */
async function launchBrowser({ name, profileDir, port, commandTimeoutMs = 30000, extraArgs = [] }) {
  const exe = findBrowser(name);
  fs.mkdirSync(profileDir, { recursive: true });
  const proc = spawn(exe, ["--headless=new", `--remote-debugging-port=${port}`, `--user-data-dir=${profileDir}`, "--no-first-run",
    "--no-default-browser-check", "--disable-extensions", "--disable-gpu", "--disable-sync", "--window-size=1280,1000", ...extraArgs, "about:blank"], { stdio: "ignore" });
  const fail = (message) => { killTree(proc); return new CdpError("launch", message); };

  let info;
  for (let i = 0; i < 60 && !info; i++) { try { info = await getJson(`http://127.0.0.1:${port}/json/version`); } catch { await sleep(500); } }
  if (!info) throw fail(`${name} did not start (nothing answered on the DevTools port ${port})`);

  // Our page: prefer the blank tab we asked for, so a browser-owned window can never be mistaken for it.
  let targets = [];
  for (let i = 0; i < 20; i++) { targets = (await getJson(`http://127.0.0.1:${port}/json/list`)).filter((t) => t.type === "page"); if (targets.length) break; await sleep(250); }
  const own = targets.find((t) => t.url === "about:blank") || targets[0];
  if (!own) throw fail(`${name} started but offered no page to drive`);

  const unexpected = [];
  const page = new Page(own.webSocketDebuggerUrl, { label: `${name} page`, timeoutMs: commandTimeoutMs });
  const watcher = new CDP(info.webSocketDebuggerUrl, { label: `${name} browser`, timeoutMs: 10000 });
  try {
    await page.init();
    await watcher.opened;
    watcher.on((m) => {
      if (m.method !== "Target.targetCreated") return;
      const t = m.params.targetInfo;
      if (t.type !== "page" || t.targetId === own.id) return;
      const entry = { url: t.url, title: t.title, closed: false };
      unexpected.push(entry);
      // Only browser-owned UI is closed, and only through DevTools: the test's own page and every process are left alone.
      if (BROWSER_UI.test(t.url) || t.url === "" || t.url === "about:blank")
        watcher.send("Target.closeTarget", { targetId: t.targetId }).then((r) => { entry.closed = !!(r && r.success); }).catch(() => { /* reported as not closed */ });
    });
    await watcher.send("Target.setDiscoverTargets", { discover: true });
  } catch (e) { page.cdp.abort("start-up failed"); watcher.abort("start-up failed"); killTree(proc); throw e; }

  const close = async () => {
    try { watcher.abort("closing"); } catch { /* ignore */ }
    try { page.cdp.abort("closing"); } catch { /* ignore */ }
    killTree(proc); await sleep(700);
  };
  return { version: info.Browser, page, unexpected, watcher, ownTargetId: own.id, close };
}

module.exports = { findBrowser, launchBrowser, sleep, CdpError, CDP };
