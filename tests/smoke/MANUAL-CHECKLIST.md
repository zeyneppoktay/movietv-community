# Manual browser and accessibility checklist

The automated smoke tests (`README.md`) cover **Edge and Chrome** with emulated phone and tablet widths. They do **not** cover the
items below. **Nothing on this page has been performed yet.** Do not record a result until you have actually done the check, and
write down the browser version, device, date and who did it.

Use the same account and a fresh temporary database as the smoke tests where possible (see "Preparing" at the end). Pages to visit
for the AI Discovery Mood tab: `/AIDiscovery` (public), then log in and use it.

## A. Firefox (current release) — not yet performed

- [ ] `/AIDiscovery` loads; layout matches the original prototype's look (hero, prompt box, chips, examples, tabs)
- [ ] Logged out: Discover opens the login dialog; **Esc** closes it; keyboard focus lands inside the dialog
- [ ] Logged in: blank input and a 450-character request show the messages and send nothing
- [ ] A request such as "I want a hopeful movie" shows the loading placeholders, then real posters, match bars, and "Demo AI" as the single badge
- [ ] Empty state ("asdf qwerty") and the TV-only horror notice read correctly
- [ ] **Ctrl+Enter** submits; type toggle and mood chips change state
- [ ] Add to watchlist: toast, button state, and the title is on `/Watchlist`
- [ ] No errors in the developer console (F12), and no horizontal scrolling at a narrow window (about 360 px wide)

Result: ☐ not performed   ☐ passed   ☐ failed — Firefox version: ______  Date: ______  Tester: ______  Notes: ______

## B. Safari (macOS or iOS) — not yet performed

Safari needs an Apple device; none was available when this was written.

- [ ] Same list as Firefox
- [ ] The `<dialog>` login prompt opens, closes with Esc (macOS), and its buttons are reachable
- [ ] Poster images load; `aspect-ratio`/grid layout is intact; the sticky header and menu work
- [ ] Form fields do not zoom the page on iOS (text size at least 16 px) and the keyboard does not hide the Discover button

Result: ☐ not performed   ☐ passed   ☐ failed — Safari/iOS version: ______  Date: ______  Tester: ______  Notes: ______

## C. A real mobile device (phone, and a tablet if available) — not yet performed

Open the site from the device (same network as the development machine; run the app with `ASPNETCORE_URLS=http://0.0.0.0:5222`,
allow it through the firewall for the test, and **use only a temporary database**).

- [ ] Header collapses into the menu button; the AI Discovery link is reachable
- [ ] Prompt box, type toggle, chips and **Discover** are comfortable to tap (no mis-taps), and the on-screen keyboard does not cover them
- [ ] Results: 2 columns on a phone, posters sharp, text readable, Add to watchlist is easy to tap
- [ ] Rotate the device: layout holds; no horizontal scrolling
- [ ] Pull-down scrolling and the browser back button behave normally after a search
- [ ] Screen reader on the device (VoiceOver or TalkBack): the request box, Discover, the results region and errors are announced sensibly

Result: ☐ not performed   ☐ passed   ☐ failed — Device and OS: ______  Browser: ______  Date: ______  Tester: ______  Notes: ______

## D. Edge DevTools Lighthouse — accessibility review (optional at this stage) — not yet performed

In Edge: open `/AIDiscovery`, log in, press **F12** → **Lighthouse** → category **Accessibility** → *Analyze page load*.
Do it for desktop and for mobile, and once more with results on screen (run a search first, then use the *Snapshot* mode).

- [ ] Score and every failed audit recorded
- [ ] Colour contrast on the muted text, chips and notes reviewed (the smoke tests cannot judge contrast)
- [ ] Keyboard-only pass: Tab order is logical, focus is always visible, no keyboard trap in the dialog
- [ ] Heading outline and landmarks make sense (Lighthouse "Navigation" and "Names and labels" groups)

Result: ☐ not performed   ☐ done — Desktop score: ____  Mobile score: ____  Failed audits: ______  Date: ______  Tester: ______

## Preparing a safe session

```powershell
# Easiest: let the smoke runner create and prove a fresh temporary database, then keep the app for manual use is NOT supported.
# For manual testing use a disposable database yourself:
$db = Join-Path $env:TEMP "movietv-manual\movietv.db"       # a NEW file under %TEMP%, never src\MovieTV.Web\App_Data\movietv.db
$env:ASPNETCORE_ENVIRONMENT = "Development"; $env:ASPNETCORE_URLS = "http://localhost:5222"
dotnet run --project src\MovieTV.Web\MovieTV.Web.csproj --no-launch-profile -- "--ConnectionStrings:Default=Data Source=$db"
```

Confirm the temporary file appears before you click anything, and never point the app at the real development database for tests.
