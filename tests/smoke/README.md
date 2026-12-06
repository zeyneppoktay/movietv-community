# Browser smoke tests

Opt-in, real-browser checks of the AI Discovery pages. They sit **next to** the xUnit tests, which stay the always-on automated
guard (`dotnet test`). Nothing here runs as part of `dotnet test`, and nothing here adds a package: it is PowerShell, Node's built-ins,
.NET's single-file `dotnet run`, and the Edge or Chrome you already have.

## Suites

| Suite | Page | Run |
|---|---|---|
| `mood` (default) | `/AIDiscovery` Mood & Content Discovery | `.\tests\smoke\run-smoke.ps1` |
| `foryou` | `/AIDiscovery/ForYou` Personalized Recommendations | `.\tests\smoke\run-smoke.ps1 -Suite foryou` |
| `compare` | `/AIDiscovery/Compare` Movie & TV Comparison | `.\tests\smoke\run-smoke.ps1 -Suite compare` |
| `chat` | `/AIDiscovery/Chat` AI Chat | `.\tests\smoke\run-smoke.ps1 -Suite chat` |

The `foryou` suite rates four well-known titles as setup data, then asserts structure and behaviour only (never a title). Its error-state check
answers the request with a **simulated** 503 inside the browser; the real 503 path is covered by the xUnit tests.

The `chat` suite signs in a fresh user, sends real messages through the Demo AI, and checks that every suggested title is also named in the reply
(grounding), that the conversation survives a reload (sessionStorage) and is removed by Clear, and the 503 / Try again path (simulated in the browser).

## When the browser misbehaves (hangs, lost connections, surprise windows)

The driver never waits forever. Every DevTools command has a time limit (`-CommandTimeoutSeconds`, default 30) and a whole browser x width
combination has one too (`-ComboTimeoutSeconds`, default 300). If the DevTools connection disappears, everything waiting on it fails at once
with the exact reason (for example "the DevTools connection was closed by the browser (code 1006)"). A browser window the test did not open
(for example Edge's sync-confirmation dialog in a fresh profile) is reported as a NOTE and closed through DevTools; no process is ended for it.

An infrastructure failure is printed as `INFRASTRUCTURE FAILURE` with its reason, and that combination is repeated **once** on a fresh browser.
Failed assertions are never retried. Both attempts and their reasons are kept in `smoke-<suite>-<phase>.json` (`infrastructureFailures`, `notes`)
and the summary table says RETRIED, so a retry can never hide in a green total. If the second attempt fails too, the combination fails with
the check "browser and DevTools infrastructure stayed healthy". `node tests\smoke\selftest.js [--browser edge|chrome]` proves these protections
against a throw-away browser of its own (no app and no database needed).

## What it checks

For **Edge and Chrome at 360, 768, 1280 and 1440 px** (360 and 768 emulate touch with a coarse pointer):

| Area | Examples |
|---|---|
| Structure and navigation | page and tabs, header collapses into a menu at 1240 px or less and the link stays reachable, no horizontal scroll |
| Behaviour | login dialog for visitors, validation (blank / over 400 characters), loading state, results, empty states, error state, Try again, keyboard (Ctrl+Enter, Escape), type toggle, mood chips, add to watchlist, hide seen titles |
| Layout | grid columns suit the width, no card leaves the viewport, tap targets at least 40 px on touch widths |
| Accessibility attributes | page language, one `h1` and one `main`, skip link, labels and accessible names, labelled landmarks, `aria-pressed`, `aria-busy`, `aria-live`, `role=alert`, image `alt`, no duplicate ids |
| Errors | no console errors or warnings, no uncaught exceptions, no failed requests, no HTTP errors except the ones a test provokes on purpose |

**It never asserts a movie or series title.** TMDB data is live and changes; it checks counts, ranges, formats, relations and wording
that belongs to this application.

Two phases: **main** (live TMDB) and **outage** (the app is restarted on the same temporary database with an obviously fake TMDB token,
so every uncached TMDB request fails). The outage phase needs the main phase first, because the main phase fills the TMDB cache that
the "cached search still works during an outage" check relies on.

## Prerequisites

- **Windows** with Windows PowerShell 5.1 or newer, **Node.js 22 or newer** (needs the built-in `WebSocket`), the **.NET 10 SDK**.
- **Microsoft Edge** and/or **Google Chrome** installed (found automatically; override with `SMOKE_EDGE_PATH` / `SMOKE_CHROME_PATH`).
- A TMDB read access token in **User Secrets** under `Tmdb:ReadAccessToken` (the same one the app uses in Development). The scripts only
  check that it exists (yes/no) and never print or store it.
- Ports **5222** (the app) and **9333** (the browser's debugging port) free. Change them with `-Port` and `-DebugPort`.

No `npm install`, no `package.json`, no browser download.

## Run it

From the repository root:

```powershell
.\tests\smoke\run-smoke.ps1                                           # the full matrix, both phases (about 8 minutes)
.\tests\smoke\run-smoke.ps1 -Browsers edge -Widths 1280 -SkipOutage   # one quick combination (about 1 minute)
.\tests\smoke\run-smoke.ps1 -Browsers chrome -Widths 360,768          # a subset
.\tests\smoke\run-smoke.ps1 -ShowAllChecks                            # print every passing check, not only failures
.\tests\smoke\run-smoke.ps1 -Login demo                               # use the Development demo account instead of a fresh user
```

Options: `-Suite mood` `-Browsers edge,chrome` `-Widths 360,768,1280,1440` `-Port 5222` `-DebugPort 9333` `-OutDir <new folder under %TEMP%>`
`-Login register|demo` `-SkipOutage` `-ShowAllChecks`. The exit code is 0 only if every phase passed.

## What the script does, and why it is safe

1. **Guards.** It stops unless the evidence folder is a *new* folder under `%TEMP%` and outside the repository, the temporary database is
   not the real one, the ports are free, no app is already running, and no TMDB token is in the environment.
2. **Proof before the app starts.** `config-probe.cs` builds configuration the way the app does (the project's own `appsettings`, environment
   variables, command-line arguments) and prints which SQLite file the app *would* use. The script requires that without an override
   this is the real development database (confirming the probe reads the real configuration) and that with the override it is the temporary one.
3. **Start with two overrides**: environment variable and command-line argument; the command line wins over every other source.
4. **Verify from the running app before any test**: the temporary database exists and holds the migrations, the app's command line names it,
   the real database is byte-identical to its hash baseline, and no `-wal`/`-shm`/`-journal` appeared next to the real database.
5. **Run the phases**, one fresh browser (own throw-away profile) per browser and width, a **fresh registered user** per run so no run depends on another.
6. **Stop only its own processes** (those whose command line names this run's folder) and compare the real database hash again.

It never opens, modifies, seeds, resets or deletes the real development database, and **it never deletes anything**: the database, logs,
screenshots, JSON results and browser profiles stay in `%TEMP%\movietv-smoke-<timestamp>\`. Clean them up yourself when you no longer need them.
Nothing from that folder is ever written into the repository.

## Reading the result

The console prints, per browser and width, only the failing checks plus a count, and a matrix at the end. In the evidence folder:
`smoke-<suite>-<phase>.json` (every check with its detail), `screenshots/<browser>-<width>-<phase>-<step>.png`, `app-<phase>.log`, `real-db-baseline.sha256`.

## Adding a tab (For you, Compare, Chat)

1. Copy `suites/mood.js` to `suites/<tab>.js`. Keep the exported shape `{ name, run(ctx) }`; `ctx` gives you `page`, `rec`, `base`, `out`, `phase`, `width`, `mobile`, `label`, `login`.
2. Reuse `lib/common.js` (`signIn`, `checkA11y`, `checkNavReachable`, `noHorizontalScroll`, `smallTargets`) and `lib/cdp.js` (`page.ev`, `waitFor`, `goto`, `click`, `typeInto`, `key`, `shot`, `allow`).
3. Run it with `-Suite <tab>`. The runner adds the generic "no JavaScript errors" checks automatically.

## Limitations (read before trusting a green run)

- **Windows-oriented**: `taskkill`, Windows paths and PowerShell 5.1 conventions.
- **Depends on live TMDB** and on a real token. If TMDB is slow, down or changes its data shape, checks can fail for reasons that are not bugs.
  Assertions are structural for this reason, but they are not immune.
- **Coupled to page element ids and classes** (`#mood-submit`, `#res-grid`, `.pcard`, ...). Renaming them means updating `suites/`.
- **Not CI-ready**: no CI exists in this project, it needs desktop browsers and a TMDB token, and it has not been run anywhere but a developer machine.
- **Emulated devices**: 360 and 768 px use the browser's touch and viewport emulation. That is not a real phone or tablet.
- **Chromium family only**: Edge and Chrome share an engine. Firefox and Safari are **not** covered; see `MANUAL-CHECKLIST.md`.
- **Attribute-level accessibility only**: it cannot judge colour contrast, reading order, focus visibility or screen-reader output.
- **Headless**: nothing is drawn on screen. Look at the screenshots in the evidence folder when something fails.

## Troubleshooting

| Symptom | Likely cause and fix |
|---|---|
| `Safety check failed: ... port 5222 is free` | Another app uses the port. Stop it, or pass `-Port 5300`. |
| `... evidence folder does not exist yet` | You passed an existing `-OutDir`. Evidence is never reused: choose a new folder, or omit the parameter. |
| `Node.js 22 or newer` fails | Install a current Node.js LTS. Older versions have no global `WebSocket`. |
| `<browser> was not found` | Install it, or set `SMOKE_EDGE_PATH` / `SMOKE_CHROME_PATH`. |
| `User Secrets holds a TMDB token` fails | `dotnet user-secrets set "Tmdb:ReadAccessToken" <token> --project src\MovieTV.Web\MovieTV.Web.csproj` (type it at a hidden prompt; do not paste it into shared places). |
| The app does not start | Read `app-main.err.log` and `app-main.log` in the evidence folder. Build first with `dotnet build MovieTV.slnx`. |
| A search check fails in the outage phase with "no results" | The main phase did not run first, so nothing was cached. Run both phases. |
| A browser does not start / debug port busy | A leftover browser holds port 9333. End `msedge.exe`/`chrome.exe` processes started with `--remote-debugging-port=9333`. |
| Many checks fail at once | Open `screenshots/` first: an unexpected login page, error page or TMDB outage explains most mass failures. |
