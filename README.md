# Movie/TV Community

**Author:** Zeynep Oktay ([@zeyneppoktay](https://github.com/zeyneppoktay))

© 2026 Zeynep Oktay. All rights reserved. This repository is published for viewing only; see [LICENSE](LICENSE).
No part of it may be used, copied, modified or distributed without the author's prior written permission.

## What this is

Movie/TV Community is a social discovery web application for movies and TV series. Members browse a catalog, rate and review titles,
keep a watchlist, follow other members, see their activity in a feed, compare tastes, exchange messages and try an **AI Discovery** area
(mood search, personalised picks, comparison and chat). It is the full-stack successor of an earlier front-end prototype: the same
design and navigation, now backed by an ASP.NET Core MVC server, a relational database, JSON APIs called with `fetch`, and a local
AI provider pool.

Catalog data comes from [TMDB](https://www.themoviedb.org/). Without a TMDB token the app runs in a clearly labelled **sample-data mode**,
so everything can be tried offline. All members, ratings, reviews and messages that come with the demo are **fictional**.

## Implemented features

| Area | What it does |
|---|---|
| **Catalog** | Browse and search movies and TV series (type, genre, year, rating, sorting, paging) and open a title page. TMDB data, or a small labelled sample catalog when no token is configured. TMDB responses are cached in the database. |
| **Accounts** | Register, log in and log out (ASP.NET Core Identity, cookie authentication, antiforgery protection). `User` and `Admin` roles. |
| **Watchlist** | A personal watchlist with the statuses *Planned*, *Watching* and *Watched*. |
| **Ratings and reviews** | Rate a title (0.5–5 stars), write one review per title, edit or delete your own. Community averages count real members only. |
| **Moderation** | Administrators can remove reviews (soft removal with a reason); the author is told. |
| **Profiles and privacy** | Public profile pages (`/u/{username}`), editable profile settings, a public/private switch and a "show in taste matching" switch. A private profile is invisible to other members. |
| **Members and Follow** | Member directory with search, follow/unfollow, follower and following lists, counts that respect privacy. The six labelled "Fictional Character" members and, in Development, the six labelled "(Sample)" members used by the Matches demo can also be followed by real members. A followed sample member appears, labelled Sample, in your own Following list and Following count; sample members never count as real followers, never enter real-member matching or statistics, and cannot be messaged. Other sample members cannot be followed. |
| **Feed** | `/Feed` shows the recent activity (ratings, reviews, new follows) of the members you follow, computed on every load from the current follow relationships, with likes. Unfollow a member and their activity disappears. |
| **Taste matching** | `/Matches` ranks members by how similar their ratings are to yours, with the shared titles behind each score. |
| **Messaging** | One-to-one messages between members (`/Messages`), unread counts, blocking, reporting a message, and an administrator review screen (`/AdminReports`). |
| **AI Discovery** | `/AIDiscovery` (Mood), `/AIDiscovery/ForYou`, `/AIDiscovery/Compare`, `/AIDiscovery/Chat`. Every title in an answer is a real catalog title; the AI only ranks and explains. See "AI Discovery" below. |
| **AI Cost Optimization (admin)** | `/Admin/AiCostOptimization`: provider inventory, health, usage and token counts, and controls to enable, disable or reorder providers. |

## Architecture and technologies

- **Server:** ASP.NET Core MVC on **.NET 10** (C#). Controllers (`Controllers/`, JSON endpoints in `Controllers/Api/`) are thin; business
  rules live in services (`Services/`): catalog, accounts, community, social (follow, privacy, visibility), feed, matching, messaging, AI.
- **Database:** SQLite through **Entity Framework Core**. Schema changes are EF Core migrations (`Data/Migrations`, five migrations).
  SQL creation scripts generated from them are in `database/`.
  The AI pool keeps its own tables and migration history (`Data/AiMigrations`, history table `__AiMigrationsHistory`).
- **Client:** Razor views, hand-written CSS and JavaScript. The pages talk to the server with the **Fetch API**: JSON requests and
  responses, an antiforgery header on every unsafe request, loading skeletons, empty states and error messages, no full page reloads.
- **Security:** server-side validation on every endpoint, role and ownership checks, antiforgery on all unsafe requests, rate limiting
  on JSON APIs, AI, log-in and registration, security response headers, a Host allowlist, privacy rules in one shared visibility rule.
- **AI:** a provider pool with routing, health checks, retries and a labelled rule-based fallback (see below).
- **Tests:** xUnit (unit, API and page tests against a stubbed TMDB and temporary SQLite databases).

## Prerequisites

- **.NET SDK 10** (`dotnet --version` must report 10.x). The projects target `net10.0`.
- Internet access for the first `dotnet restore` (NuGet packages). SQLite is a NuGet package; nothing else is installed.
- Optional: a free **TMDB read access token** (live catalog), and **Ollama** (local AI model). Neither is needed to run the app.

## Installation

```powershell
# from the folder that contains MovieTV.slnx
dotnet restore
dotnet build
```

## Run it

```powershell
dotnet run --project src/MovieTV.Web
```

The app starts in the `Development` environment at **http://localhost:5222** (see `Properties/launchSettings.json`). To use another
port: `dotnet run --project src/MovieTV.Web --urls http://localhost:5300`.

## Database creation, migrations and sample data

The database is **SQLite**, accessed through **Entity Framework Core 10.0.15** (`Microsoft.EntityFrameworkCore.Sqlite`).

### Automatic (recommended)

Nothing has to be run by hand. On start-up the app:

1. creates `src/MovieTV.Web/App_Data/movietv.db` if it does not exist;
2. applies all EF Core migrations (the application schema and the AI pool schema);
3. creates the `Admin` and `User` roles;
4. **in Development only**, seeds the demo accounts and the fictional sample community. Seeding is idempotent: it only adds what is
   missing and never overwrites an existing account.

To start again from an empty database, stop the app and delete `src/MovieTV.Web/App_Data/movietv.db`. To use a different file
(for example to leave an existing database untouched), set the connection string before `dotnet run`:

```powershell
$env:ConnectionStrings__Default = "Data Source=App_Data/another.db"
```

### SQL scripts

| Script | Contents |
|---|---|
| `database/01-app-schema.sql` | Application schema: the five `AppDbContext` migrations, including the `__EFMigrationsHistory` rows. |
| `database/02-ai-schema.sql` | AI pool schema: the `AiDbContext` migration, including the `__AiMigrationsHistory` row. |

Run both, in this order, **once, against a new empty database file** (they are not safe to run twice; SQLite scripts cannot be made
idempotent by EF Core). With the `sqlite3` command-line shell, from the folder that contains `MovieTV.slnx`:

```powershell
New-Item -ItemType Directory -Force src/MovieTV.Web/App_Data
sqlite3 src/MovieTV.Web/App_Data/movietv.db ".read database/01-app-schema.sql"
sqlite3 src/MovieTV.Web/App_Data/movietv.db ".read database/02-ai-schema.sql"
```

Without the `sqlite3` shell, the same two scripts can be run with Python 3 (this is the route that was tested):

```powershell
New-Item -ItemType Directory -Force src/MovieTV.Web/App_Data
python -c "import sqlite3; c=sqlite3.connect('src/MovieTV.Web/App_Data/movietv.db'); [c.executescript(open('database/'+f, encoding='utf-8').read()) for f in ('01-app-schema.sql','02-ai-schema.sql')]; c.close()"
```

Then start the app as usual: it sees that the migrations are already applied and only adds roles and sample data.

**Sample data** has no separate script. It is defined in code (`Data/DatabaseSeeder.cs`, `Data/SampleCommunitySeeder.cs`,
`Data/SampleCommunityData.cs`, `Data/FictionalCharacterData.cs`) and inserted by the app on first start in Development, which also
hashes the demo passwords properly. No real user data is part of the project.

**Matches demo data (Development only).** The `/Matches` page needs members who rated at least 3 of the same titles as you. In
Development, with demo mode on, the app therefore also adds six clearly labelled "(Sample)" members and their star ratings of seven
well-known titles (`Data/SampleMatchDemoData.cs`, `Data/SampleMatchDemoSeeder.cs`, called from `Program.cs`). Their user names start
with `match_demo_`; they have no password, are locked out, are flagged as sample members, and are shown only in the separate
"Demo community (fictional)" group, never in the real-member list or in any real statistic. The seeder is additive and idempotent:
it adds only what is missing and never changes or deletes an existing row. It does not run in the `Testing` environment or in any
non-Development environment. To see matches, rate three or more of the titles they rated (for example The Office, Ozark,
Criminal Minds or Breaking Bad) on an account that has a public profile and the "Show me in similarity matches" setting on.

### Reproducing the sample data from a clean database

1. Stop the app.
2. Remove the local database. **This erases everything stored locally**; skip it if there is no database yet.

   ```powershell
   Remove-Item src/MovieTV.Web/App_Data/movietv.db* -ErrorAction SilentlyContinue
   ```

3. Optional: create the empty schema with the SQL scripts (above) or with `dotnet ef database update` (below). Without this step
   the app creates the schema itself.
4. Start the app in Development: `dotnet run --project src/MovieTV.Web`. Seeding runs before the first request is served and needs
   no TMDB token, AI model or internet connection.

A clean database then contains:

| Data | Count |
|---|---|
| Roles (`Admin`, `User`) | 2 |
| Demo accounts (`mia_reels`, `reel_admin`) | 2 |
| Fictional sample members, 6 of them "Fictional Character" members | 15 |
| Sample ratings / sample reviews | 62 / 44 |
| Extra in Development only: Matches-demo sample members / their sample ratings | 6 / 32 |
| Watchlist items, follows, conversations, messages | 0 |

Restarting adds nothing. The sample activity cards on the Feed page are defined in code and are never written to the database.

### Migrations with the EF Core tool

The tool version is pinned in `dotnet-tools.json`.

```powershell
dotnet tool restore
dotnet ef migrations list  --project src/MovieTV.Web --context AppDbContext
dotnet ef database update  --project src/MovieTV.Web --context AppDbContext
dotnet ef database update  --project src/MovieTV.Web --context AiDbContext
```

To regenerate the scripts after a new migration:

```powershell
dotnet ef migrations script --project src/MovieTV.Web --context AppDbContext -o database/01-app-schema.sql
dotnet ef migrations script --project src/MovieTV.Web --context AiDbContext  -o database/02-ai-schema.sql
```

## Demo accounts (Development only)

| Account | Role | Username | Password |
|---|---|---|---|
| Demo user (Mia Alvarez) | User | `mia_reels` | `DemoUser2026` |
| Demo admin (Alex Moreno) | Admin | `reel_admin` | `DemoAdmin2026` |

- The log-in page also has a **Continue as Demo User** button. The administrator has no shortcut: log in with the username and password.
- **Type the username** (`mia_reels` or `reel_admin`) into the Username box. The log-in form does not accept an e-mail address
  (`mia@demo.invalid`, `alex@demo.invalid`).
- **Which password applies.** The table shows the defaults in `src/MovieTV.Web/appsettings.Development.json`. They are used only if you
  have not set your own. If your own local .NET User Secrets set `Demo:UserPassword` or `Demo:AdminPassword`, those override the
  defaults, and the README password will not work. Also, a demo account keeps the password it was **created** with: if your database was
  seeded earlier with another one, that password still applies. To see which keys you have set (the values are shown on your own
  screen only):

  ```powershell
  dotnet user-secrets list --project src/MovieTV.Web
  ```

- **Sign out first.** While you are signed in as another member (for example `mia_reels`), the log-in page shows only "You are logged
  in" and a Log out button, and `/Admin` answers "Access denied". Log out (or use a private window), then sign in as `reel_admin`.
  After a successful administrator sign-in the Admin, Reports and AI Costs links appear in the navigation and `/Admin` opens.
- Repeated failed log-ins cause a short temporary wait ("Too many attempts"); there is no account lockout.
- The defaults in `appsettings.Development.json` are fictional local credentials, not real secrets. Do not put real passwords in that file.
- Demo mode exists **only** in the `Development` (and automated `Testing`) environment. In any other environment it is forced off.
- Anyone can also register on the **Create an account** page (password: 8+ characters with a letter and a number).
- A built-in fictional community (sample members and six "Fictional Character" members) is always labelled *Sample*. Sample ratings are
  shown separately and never counted in community averages, and sample activity is never mixed into a member's own feed. The only
  sample members a real member can follow are the six "Fictional Character" members and the six Development-only Matches-demo members;
  those appear, labelled Sample, in that member's own Following list and Following count.

## Configuration (TMDB and optional AI providers)

Secrets never go into a file that is committed or submitted. Use .NET User Secrets or environment variables.

**TMDB (live catalog).** Copy your *API Read Access Token* from your TMDB account settings, then:

```powershell
dotnet user-secrets set "Tmdb:ReadAccessToken" "<your token>" --project src/MovieTV.Web
```

(or set the environment variable `Tmdb__ReadAccessToken`), and restart the app. Without a token the sample catalog is used.
If TMDB is unreachable, pages show a friendly message and cached data keeps working.

**AI Discovery** runs in one of two modes chosen by `AI:Provider`:

- **`Mock` (default):** a deterministic, rule-based demo AI (keyword matching, fixed scores). It is not a language model, needs no network
  and is labelled "Demo AI" wherever it answers.
- **`Router` (the AI pool):** real models, with the routing rules below. [Ollama](https://ollama.com) runs locally on the CPU and is only
  called on a loopback address.

```powershell
ollama pull granite3.3:2b                                   # about 1.5 GB, one time
dotnet user-secrets set "AI:Provider" "Router" --project src/MovieTV.Web
```

| Request | Order in `Router` mode | What leaves this computer |
|---|---|---|
| Mood Discovery | Groq, then Ollama, then Demo AI | To Groq only: the typed mood text (e-mail addresses, links and phone numbers replaced) and public title details. The page says so. |
| Chat | Ollama, then Demo AI | Nothing |
| For You; Compare with a typed question | Ollama only; otherwise "temporarily unavailable" | Nothing |
| Compare without a question (public catalog data) | Groq, other configured free providers, local models, then Demo AI | Public catalog data only |

Private messages, profile information, personal ratings and watch history are never sent to a cloud provider. Paid providers can never
be enabled. The Demo AI fallback is on in Development and Testing; elsewhere it must be enabled with
`AiProviders:DemoFallbackEnabled=true`.

**Cloud providers are optional and off unless you configure them.** To enable Groq, store your own key in User Secrets (never in a file):

```powershell
dotnet user-secrets set "AiProviders:Providers:groq:ApiKey" "<your-key>" --project src/MovieTV.Web
dotnet user-secrets set "AiProviders:Providers:groq:Enabled" "true"      --project src/MovieTV.Web
```

User Secrets are read only in the Development environment. Elsewhere use environment variables, with `__` in place of `:`
(for example `AiProviders__Providers__groq__ApiKey`). Gemini, Cloudflare, OpenRouter `:free` models, OVHcloud anonymous access,
LM Studio and llama.cpp are set up the same way: see [docs/AI_PROVIDERS.md](docs/AI_PROVIDERS.md). The local Ollama provider is
enabled for Development in `appsettings.Development.json` with a **120 second timeout**; the app uses the configured model (default
`granite3.3:2b`) or the best small installed one, and never downloads anything.

**AI Member Recommendations:** under a Mood Discovery answer, members who opted in to similarity matching (public profile) and whose public
ratings, reviews and favourite genres fit the mood at 80% or more are listed. The AI interprets the mood; the percentage is calculated by the
server, and no member data is sent to an AI provider. It is separate from the Follow-based match percentage.

**Sample content:** in demo mode the Feed and some title pages also show invented activity under invented usernames, labelled
"Sample / Demo". It exists only in code (`Services/Feed/`): it is not a set of accounts or database rows and never reaches community
averages, matching, Mood Discovery, follows or messages.

**AI Discovery limits:** Mood Discovery ranks 15 candidate titles and returns up to 6; For you returns up to 12 (from a pool of 30);
Chat keeps a pool of 30. Expect roughly one to two minutes for a Mood answer on a laptop CPU; the pages show a loading state and a
"Still working" note after 20 seconds and allow up to 150 seconds.

## Run the tests

Stop a running copy of the app first (it locks the build output), then:

```powershell
$env:AI__Provider = "Mock"                          # in case your User Secrets select the real AI pool
$env:AiProviders__Providers__groq__Enabled = "false"
dotnet test
```

The tests use a stubbed TMDB, stubbed AI providers and temporary databases and key rings; they never touch your development database.
The optional browser smoke tests in `tests/smoke` need extra tools and a TMDB token: read `tests/smoke/README.md` first.

## Author

Designed and developed by **Zeynep Oktay**, including the AI Provider Pool, which routes AI requests across free and local
providers with privacy rules, health checks, quotas and a rule-based fallback, to avoid relying on paid AI APIs.

**AI assistance.** An AI coding assistant, Claude Code (Anthropic), was used during development to help write and revise source code,
automated tests and documentation, under the author's direction.

## Troubleshooting

| Problem | What to do |
|---|---|
| `dotnet` is not recognised or builds fail with "framework net10.0" errors | Install the **.NET 10 SDK** and open a new terminal. |
| `dotnet restore` fails | It needs internet access once to fetch NuGet packages. |
| Port 5222 is already in use | Run with `--urls http://localhost:5300`. |
| The log-in page has no demo buttons | Start the app in the `Development` environment (`dotnet run --project src/MovieTV.Web` does). |
| Catalog shows only about a dozen "Sample" titles | No TMDB token is configured. Add one (see Configuration). |
| AI answers say "Demo AI" | `AI:Provider` is `Mock`, Ollama is not running or has no suitable model, or the local model timed out. This is the expected fallback. |
| AI Discovery is slow | A CPU-only local model needs 1–2 minutes for Mood Discovery. Ollama handles one request at a time, so wait for a request to finish before starting another. |
| "Bad Request" after a long idle tab | The page's security token no longer matches your sign-in (for example you signed in elsewhere in the same browser). Reload the page. |
| You want a fresh database | See "Reproducing the sample data from a clean database". |

## Known limitations

- The Demo AI is rule-based and keyword-only. A small local model gives short and sometimes generic explanations; the server therefore
  builds every statement about a member's own taste itself and uses the model mainly to rank real catalog titles.
- **The local model can be slow** on a CPU-only laptop (a Mood request has taken from about 20 seconds in sample mode to about
  1.5 minutes with the live catalog), and only one local request runs at a time. A local chat answer may contain no title suggestions.
- Cloud AI providers need your own account and key, and their limits and terms can change. This application has not verified how Groq
  may use the Mood Discovery text.

## Hosting and security

**Response headers** (every environment):

```text
Content-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self'; style-src-attr 'unsafe-inline';
  img-src 'self' https://image.tmdb.org; font-src 'self'; connect-src 'self'; object-src 'none'; frame-src 'none';
  base-uri 'self'; form-action 'self'; frame-ancestors 'none'
X-Content-Type-Options: nosniff
Referrer-Policy: strict-origin-when-cross-origin
```

The image host follows `Tmdb:ImageBaseUrl`.

**Local only.** In `Development` (and `Testing`) the app refuses to start if it is told to listen on anything but `localhost`,
`127.0.0.1` or `[::1]` (for example `--urls http://0.0.0.0:5222`, or `ASPNETCORE_HTTP_PORTS` without a URL), and it answers requests
from other machines with 403. It also answers 403 to requests that carry proxy or tunnel headers (`Forwarded`, `X-Forwarded-*`,
`X-Real-IP`, `Via` and similar), and `AllowedHosts` may only name this computer there.

**Limitation:** a tunnel or proxy that forwards raw TCP, or strips those headers and rewrites `Host`, cannot be told apart from a local
browser. Never publish a `Development` instance.

**Demo accounts.** Outside `Development` and `Testing` the accounts `mia_reels` and `reel_admin` cannot log in, keep a session or be
registered, even in a database copied from Development. Start a real deployment with a new database; the project has no built-in way
to create a production administrator.

**Sign-in limits.** Limits are temporary and answer HTTP 429 with `Retry-After`; accounts are never locked. Defaults (section
`AuthLimits`, for example `AuthLimits__LoginAttemptsPerAddress`):

| What | Default | Setting (and its `...WindowSeconds`) |
|---|---|---|
| Log-in submissions per client address | 30 in 5 minutes | `LoginAttemptsPerAddress` (`LoginAddressWindowSeconds`) |
| Failed log-ins per username and address | 5 in 5 minutes | `LoginFailuresPerAccountAndAddress` (`LoginFailureWindowSeconds`) |
| Failed log-ins per username, all addresses | 50 in 15 minutes | `LoginFailuresPerAccount` (`LoginAccountWindowSeconds`) |
| Registration submissions per address | 30 in 10 minutes | `RegisterAttemptsPerAddress` (`RegisterWindowSeconds`) |
| Accounts created per address | 10 per hour | `AccountsPerAddress` (`AccountsWindowSeconds`) |
| Username availability checks per address | 30 per minute | `UsernameChecksPerAddress` (`UsernameCheckWindowSeconds`) |

Counters are held in memory: a restart clears them, and several app instances do not share them. Behind a reverse proxy all visitors
share the proxy's address, because forwarded address headers are not trusted; raise the per-address limits accordingly.

**Host names.** `AllowedHosts` is `localhost;127.0.0.1;[::1]`; any other `Host` header gets 400. An empty value or a wildcard stops the
app at start-up. The app does not trust `X-Forwarded-Host`.

**Production host name.** An administrator must name it explicitly, as an environment variable or in an uncommitted
`appsettings.Production.json`, replacing the placeholder:

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Production"
$env:AllowedHosts = "movies.example.org"
dotnet run --project src/MovieTV.Web --no-launch-profile --urls http://localhost:5000
```

Several names are separated by `;`. Behind a reverse proxy, the proxy must pass the original `Host` header through, and TLS must be set
up there or in Kestrel. A production deployment has not been performed or tested for this project.

## Development-mode security caveats

`dotnet run` starts the app in the `Development` environment, which is meant for a local demonstration only. It is limited to this
computer (see "Hosting and security"). Do not publish it through a proxy or tunnel.

- The **Continue as Demo User** button needs no password, and both demo passwords, including the administrator's, are published in this
  file. Outside `Development` and `Testing` these accounts cannot be used.
- An unexpected server error shows the framework's detailed error page, with internal details, to users of this computer. The security
  policy may leave that page without its styling.
- There is no HTTPS redirection or HSTS, and the sign-in cookie is only marked `Secure` when the request itself uses HTTPS.
- When every AI provider fails, public AI requests may be answered by the labelled Demo AI.

These apply in **every** environment:

- Usernames can be discovered: they are public on profiles and the Members page, and registration must say that one is taken (also
  for a private member). The checks are rate limited, not removed.
- Registration no longer says that an e-mail address is registered, but without e-mail confirmation a refusal for otherwise valid
  details still lets someone infer it, within the registration limits.
- Someone guessing from many addresses can make one username wait up to 15 minutes. Guessing spread across addresses and usernames is
  only slowed; there is no CAPTCHA, second factor or password reset.
- The Content-Security-Policy allows inline style attributes (`style-src-attr 'unsafe-inline'`), because pages set per-item colours,
  meters and backdrop images that way. Inline scripts and style blocks are not allowed.
- Other programs and users on the same computer can reach a locally running app.

## Project layout

```
MovieTV.slnx                     solution
dotnet-tools.json                pins the EF Core command-line tool
src/MovieTV.Web/                 the ASP.NET Core MVC application
  Controllers/ (+ Api/)          pages and JSON APIs
  Data/                          EF Core contexts, entities, migrations, seeders
  Services/                      catalog, accounts, community, social, feed, matching, messaging, AI
  Models/, Options/              view models, DTOs, strongly typed settings
  Views/, wwwroot/               Razor views, CSS, JavaScript
tests/MovieTV.Tests/             xUnit tests
tests/smoke/                     optional browser smoke tests
database/                        SQL schema scripts generated from the migrations
docs/                            AI provider notes
```

## Verification status

Last full automated run on **2026-12-06** (Windows 11, .NET SDK 10.0.403):

| Total | Passed | Failed | Skipped |
|---|---|---|---|
| 1629 | 1629 | 0 | 0 |

Also checked with disposable databases: scripted HTTP checks against the running app (accounts, catalog, watchlist, ratings and
reviews, follow, feed, messaging, authorization, CSRF, injection input, Demo AI, persistence after a restart, TMDB outage, AI fallback,
real local Ollama answers), headless Chrome and Edge checks at 1280, 768 and 360 px, security headers and Host filtering, sign-in
limits, and the SQL scripts compared with a database created by the EF Core migrations. The site was also inspected by hand in a browser.

**Not verified:** Firefox, Safari, real mobile devices, screen readers, non-Windows systems and real cloud AI provider requests.
