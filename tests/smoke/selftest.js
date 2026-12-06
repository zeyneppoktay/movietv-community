"use strict";
// Self-test of the smoke driver's failure handling. It starts its OWN throw-away browser (own profile folder under %TEMP%, own DevTools
// port) and checks that the three things that once caused an endless wait are now detected and reported:
//   1. a DevTools command that never gets an answer          -> CdpError "timeout", at the time limit
//   2. the DevTools connection disappearing                    -> CdpError "disconnected", immediately, for every waiting command
//   3. a browser window the test did not open (browser UI)     -> reported, closed through DevTools, and the test page keeps working
// It needs no application and no database and touches nothing outside its own browser. Usage:  node selftest.js [--browser edge|chrome] [--port 9334]
const os = require("os"), path = require("path"), http = require("http");
const { launchBrowser, CdpError, sleep } = require("./lib/cdp");

const arg = (n, d) => { const i = process.argv.indexOf("--" + n); return i > 0 ? process.argv[i + 1] : d; };
const name = arg("browser", "edge"), port = Number(arg("port", 9334));
let failures = 0;
const check = (ok, text, detail = "") => { console.log(`${ok ? "PASS" : "FAIL"}  ${text}${detail ? "  | " + detail : ""}`); if (!ok) failures++; };
const put = (url) => new Promise((res, rej) => { const u = new URL(url); const r = http.request({ host: u.hostname, port: u.port, path: u.pathname + u.search, method: "PUT" }, (x) => { x.resume(); x.on("end", res); }); r.on("error", rej); r.end(); });

(async () => {
  const profile = path.join(os.tmpdir(), `movietv-smoke-selftest-${Date.now()}`);
  const b = await launchBrowser({ name, profileDir: profile, port, commandTimeoutMs: 30000 });
  console.log(`self-test browser: ${b.version}, profile ${profile}\n`);

  // 1. a command with no answer
  let t0 = Date.now(), err = null;
  try { await b.page.cdp.send("Runtime.evaluate", { expression: "new Promise(() => {})", awaitPromise: true }, 1500); } catch (e) { err = e; }
  check(err instanceof CdpError && err.kind === "timeout" && /Runtime\.evaluate got no answer within 2 s/.test(err.message) && Date.now() - t0 < 4000,
    "a command that never answers fails at its time limit with the command named", err ? `${err.kind}: ${err.message} (${Date.now() - t0} ms)` : "no error");
  check((await b.page.ev("1 + 1")) === 2, "the connection is still usable after one command timed out");

  // waitFor must not hide a DevTools failure the way it hides "the page is navigating"
  t0 = Date.now(); err = null;
  try { await b.page.waitFor("new Promise(() => {})", 60000, 50); } catch (e) { err = e; }
  const inTime = Date.now() - t0 < 36000;
  check(err instanceof CdpError && err.kind === "timeout" && inTime, "waitFor() surfaces a hung evaluation as a timeout, not an endless loop", err ? `${err.kind} after ${Date.now() - t0} ms` : "no error");

  // 3. a window the test did not open (browser UI), while the test page keeps working
  await put(`http://127.0.0.1:${port}/json/new?chrome://version`);
  for (let i = 0; i < 40 && !(b.unexpected.length && b.unexpected[0].closed); i++) await sleep(150);
  const u = b.unexpected[0];
  check(!!u && /version/.test(u.url), "an unexpected browser window is detected and reported", u ? u.url : "nothing detected");
  check(!!u && u.closed, "it is closed through DevTools (no process is ended)");
  check((await b.page.ev("document.readyState")) === "complete", "the test page still answers after the unexpected window was handled");

  // 2. the connection disappears while commands are waiting
  const waiting = [b.page.ev("new Promise(() => {})"), b.page.cdp.send("Runtime.evaluate", { expression: "new Promise(() => {})", awaitPromise: true })].map((p) => p.then(() => null, (e) => e));
  await sleep(300);
  t0 = Date.now();
  await b.watcher.send("Target.closeTarget", { targetId: b.ownTargetId });                // the browser drops our tab, as happened with the endless wait
  const results = await Promise.race([Promise.all(waiting), sleep(10000).then(() => "STILL WAITING")]);
  check(Array.isArray(results) && results.every((e) => e instanceof CdpError && e.kind === "disconnected"), "every waiting command fails at once with 'disconnected' (not after the time limit)",
    Array.isArray(results) ? `${results.map((e) => e && e.kind).join(", ")} in ${Date.now() - t0} ms: ${results[0] && results[0].message}` : String(results));
  let later = null; try { await b.page.ev("1"); } catch (e) { later = e; }
  check(later instanceof CdpError && later.kind === "disconnected", "commands sent afterwards fail immediately with the same reason", later ? later.message : "no error");

  await b.close();
  console.log(failures ? `\n${failures} self-test check(s) FAILED` : "\nall self-test checks passed");
  process.exit(failures ? 1 : 0);
})().catch((e) => { console.error("SELF-TEST ERROR:", e.stack || e); process.exit(2); });
