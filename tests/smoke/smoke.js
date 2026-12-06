"use strict";
// Smoke-test runner: for every browser x width it opens a fresh browser (own throw-away profile), runs one suite, and adds the generic
// "no JavaScript errors" checks. Usually started by run-smoke.ps1, which also creates the disposable database and starts the app.
//   node smoke.js --phase main|outage --suite mood|foryou|compare|chat --browsers edge,chrome --widths 360,768,1280,1440
//                 --base http://localhost:5222 --out <evidence folder> [--debug-port 9333] [--login register|demo] [--verbose]
//                 [--command-timeout 30] [--combo-timeout 300]
//
// Infrastructure failures (the browser did not start, its DevTools connection disappeared, a command got no answer, or a combination ran
// longer than --combo-timeout seconds) are never silent and never endless. They are reported with the exact reason; the combination is
// then repeated ONCE on a fresh browser. A failed assertion is never retried. Both attempts and their reasons are kept in the result file.
const fs = require("fs"), path = require("path");
const { launchBrowser, findBrowser, CdpError } = require("./lib/cdp");

function parseArgs(argv) {
  const o = {};
  for (let i = 0; i < argv.length; i++) {
    if (!argv[i].startsWith("--")) continue;
    const key = argv[i].slice(2), next = argv[i + 1];
    if (next === undefined || next.startsWith("--")) o[key] = true; else { o[key] = next; i++; }
  }
  return o;
}

function makeRecorder(verbose) {
  const checks = [];
  return {
    checks,
    record(name, ok, detail) {
      checks.push({ name, ok: !!ok, detail: detail === undefined ? "" : String(detail) });
      if (!ok) console.log(`    FAIL  ${name}${detail ? "  | " + String(detail).slice(0, 240) : ""}`);
      else if (verbose) console.log(`    pass  ${name}`);
    },
  };
}

/** One attempt at one combination. Returns { rec, b, infra, notes }; `infra` is set when the failure was the infrastructure's, not an assertion's. */
async function attempt({ browser, width, mobile, label, phase, out, port, suite, base, args, commandTimeoutMs, comboTimeoutMs }) {
  const rec = makeRecorder(!!args.verbose);
  const notes = [];
  let b = null, infra = null, timer = null;
  try {
    b = await launchBrowser({ name: browser, profileDir: path.join(out, "profiles", `${label}-${phase}`), port, commandTimeoutMs });
    console.log(`\n--- ${label} (${b.version})${mobile ? ", touch emulation" : ""}`);
    const watchdog = new Promise((_, rej) => { timer = setTimeout(() => rej(new CdpError("timeout", `the combination did not finish within ${comboTimeoutMs / 1000} s`)), comboTimeoutMs); });
    await b.page.setViewport(width, mobile);
    await Promise.race([suite.run({ page: b.page, rec, base, out, phase, width, mobile, browser, label, login: args.login || "register" }), watchdog]);
  } catch (e) {
    if (e instanceof CdpError) infra = e;
    else rec.record("suite completed without an unexpected error", false, e.stack || e);
  } finally { clearTimeout(timer); }

  if (b) {
    for (const u of b.unexpected) notes.push(`unexpected browser window${u.closed ? " (closed through DevTools)" : " (could NOT be closed)"}: ${u.title || "(no title)"} ${u.url}`);
    if (infra && b.unexpected.length) infra.message += `. Unexpected browser windows seen: ${b.unexpected.map((u) => u.url).join(", ")}`;
    if (infra) b.page.cdp.abort("the run gave up on this attempt");        // anything still waiting on this connection fails now instead of later
  }
  return { rec, b, infra, notes };
}

async function main() {
  const args = parseArgs(process.argv.slice(2));
  const browsers = String(args.browsers || "edge,chrome").split(",").map((s) => s.trim()).filter(Boolean);
  const widths = String(args.widths || "360,768,1280,1440").split(",").map((s) => Number(s.trim())).filter(Boolean);

  if (args["list-browsers"]) { for (const b of browsers) console.log(`${b}: ${findBrowser(b)}`); return 0; }

  const out = args.out;
  if (!out) throw new Error("--out <evidence folder> is required");
  const base = args.base || "http://localhost:5222";
  const phase = args.phase || "main";
  const suite = require(`./suites/${args.suite || "mood"}.js`);
  const port = Number(args["debug-port"] || 9333);
  const commandTimeoutMs = Number(args["command-timeout"] || 30) * 1000;
  const comboTimeoutMs = Number(args["combo-timeout"] || 300) * 1000;
  const summary = [];

  console.log(`\nSuite '${suite.name}', phase '${phase}', ${browsers.join(" + ")} at ${widths.join(", ")} px  ->  ${base}`);
  for (const browser of browsers) {
    for (const width of widths) {
      const label = `${browser}-${width}`;
      const mobile = width <= 768;                                              // phone/tablet widths emulate touch + a coarse pointer
      const infraFailures = [];
      let result = null;

      for (let attemptNo = 1; attemptNo <= 2; attemptNo++) {
        const t0 = Date.now();
        const a = await attempt({ browser, width, mobile, label, phase, out, port, suite, base, args, commandTimeoutMs, comboTimeoutMs });
        a.notes.forEach((n) => console.log(`    NOTE  ${n}`));
        if (a.infra) {
          const reason = `${a.infra.kind}: ${a.infra.message}`;
          infraFailures.push(`attempt ${attemptNo}: ${reason}`);
          console.log(`    INFRASTRUCTURE FAILURE (attempt ${attemptNo} of 2, after ${Math.round((Date.now() - t0) / 1000)} s)  | ${reason}`);
          if (a.b) await a.b.close();
          if (attemptNo === 1) { console.log(`    retrying ${label} once on a fresh browser`); continue; }
          a.rec.record("browser and DevTools infrastructure stayed healthy", false, infraFailures.join(" || "));
          result = { rec: a.rec, b: null, notes: a.notes, t0 };
          break;
        }
        result = { rec: a.rec, b: a.b, notes: a.notes, t0 };
        break;
      }

      const { rec, b, notes, t0 } = result;
      if (b) {                                                                  // generic checks, the same for every suite
        const problems = b.page.consoleProblems(), unexpected = b.page.unexpectedBad();
        rec.record("no JavaScript errors: no console errors or warnings, no uncaught exceptions", problems.length === 0 && b.page.exceptions.length === 0,
          [...problems.map((p) => p.type + ": " + p.text), ...b.page.exceptions].join(" | "));
        rec.record("no failed network requests", b.page.failed.length === 0, b.page.failed.map((f) => `${f.error} ${f.url}`).join(" | "));
        rec.record("no unexpected HTTP errors (only the ones the test provokes on purpose are allowed)", unexpected.length === 0, unexpected.map((x) => `${x.status} ${x.url}`).join(" | "));
      }
      const failed = rec.checks.filter((c) => !c.ok);
      const retried = infraFailures.length > 0;
      console.log(`    ${rec.checks.length - failed.length} passed, ${failed.length} failed  (${Math.round((Date.now() - t0) / 1000)} s)${retried ? `  [infrastructure failure on ${infraFailures.length} attempt(s)]` : ""}`);
      summary.push({
        label, browser: b ? b.version : browser, width, passed: rec.checks.length - failed.length, failed: failed.length, checks: rec.checks,
        attempts: infraFailures.length + (b ? 1 : 0) || 1, infrastructureFailures: infraFailures, notes,
      });
      if (b) await b.close();
    }
  }

  const totalFailed = summary.reduce((n, s) => n + s.failed, 0);
  console.log(`\n=== ${suite.name.toUpperCase()} / ${phase.toUpperCase()} ===`);
  console.log("combination        browser version              passed  failed  note");
  for (const s of summary)
    console.log(`${s.label.padEnd(18)} ${String(s.browser).padEnd(28)} ${String(s.passed).padStart(6)}  ${String(s.failed).padStart(6)}  ${s.infrastructureFailures.length ? `RETRIED after ${s.infrastructureFailures.length} infrastructure failure(s)` : ""}${s.notes.length ? ` ${s.notes.length} browser note(s)` : ""}`);
  console.log(`TOTAL: ${summary.reduce((n, s) => n + s.passed, 0)} passed, ${totalFailed} failed`);
  const retriedCount = summary.filter((s) => s.infrastructureFailures.length).length;
  if (retriedCount) console.log(`INFRASTRUCTURE: ${retriedCount} combination(s) needed a retry; reasons are in smoke-${suite.name}-${phase}.json`);
  fs.writeFileSync(path.join(out, `smoke-${suite.name}-${phase}.json`), JSON.stringify({ suite: suite.name, phase, when: new Date().toISOString(), commandTimeoutMs, comboTimeoutMs, summary }, null, 2));
  return totalFailed ? 1 : 0;
}

main().then((code) => process.exit(code)).catch((e) => { console.error("RUNNER ERROR:", e.stack || e); process.exit(2); });
