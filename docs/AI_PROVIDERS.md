# AI Provider Pool: research and setup

Official pages were read on **2026-12-04**. Free tiers change often: re-check the linked page before relying on a figure.
"Unknown" means the page read did not state it. This is not a list of every AI provider in existence.

**Current behaviour in short**

| Feature | Order | If nobody can answer | What may leave this machine |
|---|---|---|---|
| Mood Discovery (typed text) | Groq → Ollama → Demo AI | Demo AI in Development/Testing, otherwise HTTP 503 | To Groq only: the scrubbed mood text and public title details |
| Chat | Ollama → Demo AI | Demo AI in Development/Testing, otherwise HTTP 503 | Nothing |
| For you; Compare **with** a question | Ollama only | HTTP 503 (never the Demo AI) | Nothing |
| Compare **without** a question (public catalog data) | Groq → other enabled free cloud providers → local models → Demo AI | Demo AI in Development/Testing, otherwise HTTP 503 | Public catalog facts, to the provider that is asked |
| AI Member Recommendations | Calculated by this server from the interpreted genres | — | Nothing |

With the default `AI:Provider` = `Mock`, every AI page is answered by the rule-based Demo AI and nothing is sent anywhere. There is
**no paid-provider fallback**. Private messages, profile information, ratings and watch history are never sent to a cloud provider.

## 1. Research and decisions

| Provider | Free access found | Key | Documented free limits | Data and use restrictions | Decision |
|---|---|---|---|---|---|
| Ollama (local) | Runs on your machine | No | Your hardware | Prompts stay local; `:cloud` models refused | **Integrated**: public requests, Mood Discovery, Chat and member data |
| LM Studio (local) | Runs on your machine | No (auth is off by default) | Your hardware | [OpenAI-compatible docs](https://lmstudio.ai/docs/developer/openai-compat) | **Integrated**, public requests only |
| llama.cpp server (local) | Open source | No | Your hardware | [Server README](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md), default port 9931 | **Integrated**, public requests only |
| OVHcloud AI Endpoints | Anonymous access, **unreliable in practice (see below)** | No | Documented: [2 requests/min per IP and model](https://docs.ovhcloud.com/en/guides/public-cloud/ai-machine-learning/ai-endpoints-capabilities). Observed: 1 per year | The page says data is not stored; training terms unknown. A keyed account is billed per token | **Integrated**, anonymous only, public requests only; not something to depend on |
| Google Gemini | [Free tier on Flash models and Gemini 4 Hydrogen](https://ai.google.dev/gemini-api/docs/pricing) | Yes | Per-model limits not published; see AI Studio | [Unpaid content is used to improve products and may be read by reviewers](https://ai.google.dev/gemini-api/terms). Users 18+; professional use; **Paid Services required for apps offered in the EEA, Switzerland or UK** | **Integrated**, public requests only |
| Groq | [Free plan](https://console.groq.com/docs/rate-limits) | Yes | 30 req/min, 1,000/day, 8K tokens/min, 200K/day (gpt-oss-20b/120b, qwen3.8-27b). The page's wording about which plan the table shows is ambiguous; your account limits page is authoritative | [No retention by default, up to 30 days for abuse or troubleshooting](https://console.groq.com/docs/your-data); training statement not found | **Integrated**: public requests and Mood Discovery text |
| Cloudflare Workers AI | [10,000 Neurons/day](https://developers.cloudflare.com/workers-ai/platform/pricing/) | Token and account id | 300 req/min text generation | Beyond the allocation is billed **only on the Workers Paid plan** | **Integrated**, public requests only |
| OpenRouter `:free` models | [Free variants](https://openrouter.ai/docs/api/reference/limits) | Yes | 20 req/min; 50/day (1,000 after buying 10 credits) | Aggregator; upstream terms vary; privacy unknown | **Integrated**, `:free` ids only, public requests only |
| SambaNova | [Free tier without a payment method](https://docs.sambanova.ai/docs/en/models/rate-limits): 20 req/min, 20/day, 200K tokens/day | Yes | | Preview models, not for production | Not integrated: use for this project is unconfirmed |
| NVIDIA NIM | Prototyping and evaluation only | Yes | Unknown | Not for production | Not integrated (not re-read on this date) |
| Z.ai | [GLM Flash models priced free](https://docs.z.ai/guides/overview/pricing) | Unknown | Unknown | Terms and DPA review outstanding | Not integrated |
| Cohere | [Trial key: 1,000 calls/month](https://docs.cohere.com/docs/rate-limits) | Yes | | Trial, not for production | Not integrated |
| Cerebras | No renewing free tier: [$5 trial, payment method, 30 days](https://inference-docs.cerebras.ai/support/rate-limits) | Yes | | Trial | Not integrated |
| Mistral API | [Free mode has no API usage](https://docs.mistral.ai/admin/user-management-finops/tier) | Yes | | Paid | Not integrated |
| Hugging Face Inference Providers | [No monthly credit for free accounts](https://huggingface.co/docs/inference-providers/pricing) | Yes | | Paid | Not integrated |
| Together, Fireworks, DeepInfra, Ollama Cloud, Novita, SenseNova | Paid, trial or unverified (from the 2026-11-28 review, not re-read) | | | | Not integrated |
| GitHub Models | Retired (2026-11-28 review) | | | | Not integrated |

**OVHcloud, observed 2026-12-04:** one anonymous request to `Mistral-Small-3.2-24B-Instruct-2506` succeeded. The next ones from the same
address returned HTTP 429 with `x-ratelimit-limit-year: 1`, `x-ratelimit-remaining-year: 0` and `retry-after` of about 27 days. This
contradicts the documented 2 per minute. Other models were not tried. The pool honours the `retry-after` and moves to another provider
(after a restart it learns this again from one rejected call).

## 2. How routing works

**Rotation order for public requests:** Groq (always first) → the other eligible free cloud providers (administrator priority; equal numbers
keep catalog order) → local models (Ollama first) → the labelled Demo AI where allowed.
**Mood Discovery (typed text):** Groq → Ollama → Demo AI where allowed. **Chat:** Ollama → Demo AI where allowed.
**Other member data (For you, Compare with a question):** Ollama only.

1. `AI:Provider` must be `Router`. `Mock` (the default) never calls anything.
2. A provider is called only if it has a configuration entry, is **enabled**, is connected (key present where one is needed),
   is approved for the request class, is healthy, online and inside its known limits.
3. **Only Compare without a typed question is a public-catalog request.** Mood, For you, Chat and Compare with a question carry member data or
   member-typed text. Fixed rules in code (no setting changes them):
   - **Mood Discovery** sends the typed mood text (e-mail addresses, links and phone numbers are replaced) and public title details to Groq,
     then Ollama. The page says so. Ratings, watch history, profile data and messages are not sent; titles the member has seen are removed
     from the answer on this server. This site has not verified how Groq may use the text.
   - **Chat** goes to Ollama, then the Demo AI where allowed. Never to a cloud provider.
   - **For you and Compare with a question** go to Ollama only and return "temporarily unavailable" (HTTP 503) if it cannot answer.
4. **Every eligible provider is tried once**, in order, until one answers; there is no attempt cap. A provider that is passed over is
   recorded with the reason. Providers sharing one capacity group are not retried after that group failed.
5. **Offline:** with no network interface, or after two different cloud providers fail to connect within a minute, cloud providers are
   skipped (for 30 seconds in the second case). Nothing is probed in the background.
6. A Mood Discovery reply from which nothing can be shown counts as a provider failure, so the next provider is tried.
   A rejected key (401/402/403) disables that provider. A provider rejecting the request or the model moves on to the next one. Input with
   nothing valid in it is sent to nobody.
7. If no provider answers a public request, the Demo AI answers in **Development and Testing**. Elsewhere the request returns
   "temporarily unavailable" (HTTP 503), unless `AiProviders:DemoFallbackEnabled=true`.

### Telling an exhausted quota from a rate limit

| Signal | Treated as | Comes back |
|---|---|---|
| Cloudflare 429 with error 3036 | daily quota exhausted | next 00:00 UTC |
| Groq `x-ratelimit-remaining-requests: 0` (requests per day) | daily quota exhausted | after `x-ratelimit-reset-requests` |
| OpenRouter 429, `X-RateLimit-Remaining: 0`, reset an hour or more away | daily quota exhausted | at `X-RateLimit-Reset` |
| `x-ratelimit-remaining-day/month/year: 0` | that quota exhausted | after `Retry-After`; if none, only by administrator reset |
| Any 429 asking for an hour or more | quota exhausted | after the wait |
| Any other 429 (including Gemini `RESOURCE_EXHAUSTED`, Cloudflare 3040) | temporary rate limit | after `Retry-After`, else 60 s |
| A configured or built-in daily / monthly request or token limit reached | used up (this site's own count) | next UTC day / month |
| HTTP 500, timeouts, network errors | outage, **never** quota | circuit breaker cool-down |

Gemini documents that its daily requests reset at midnight Pacific time, but its 429 does not say which limit was hit, so it is retried as a
rate limit. Exhaustion and usage are restored from the database after a restart. **Reset quota record** (admin page) clears only this site's
record; it does not give you more allowance at the provider.

## 3. Paid-usage safeguards

- Paid, trial, blocked and retired providers have no adapter and cannot be enabled.
- Gemini, Groq, Cloudflare and OVHcloud accept only the documented free model ids; OpenRouter only `:free` ids; local providers no cloud ids.
- OVHcloud is never sent a key, even if one is configured.
- A provider that **reports** a charge is switched off until an administrator re-enables it.
- Built-in limits: Groq 30/min, 1,000/day, 200K tokens/day; OpenRouter 20/min, 50/day; OVHcloud 2/min; Cloudflare 300/min and a local cap of
  300,000 tokens/day. Today's counts are restored from the database after a restart.

**What the site cannot see:** whether a Gemini, Groq or Cloudflare account has billing turned on. The same model ids are billed on a paid
account, and most providers report no cost. Use keys from accounts **without billing** (Cloudflare: the Workers Free plan). The dashboard
labels such usage "unknown", not "free". Local limits are estimates, not the provider's remaining quota.

## 4. Setup

Run from the repository root. Keys go in user-secrets or environment variables, never in a committed file or the browser.

```bash
dotnet user-secrets set "AI:Provider" "Router" --project src/MovieTV.Web
```

**Ollama only (no external keys):** install [Ollama](https://ollama.com), `ollama pull granite3.3:2b`. It is already enabled in
`appsettings.Development.json`; elsewhere set `AiProviders:Providers:ollama-local:Enabled` to `true`.

**No key needed:**

```bash
# OVHcloud anonymous (sends public-catalog prompts to OVHcloud)
dotnet user-secrets set "AiProviders:Providers:ovh-anonymous:Enabled" "true" --project src/MovieTV.Web
# LM Studio or llama.cpp: start the server, then name a model it serves
dotnet user-secrets set "AiProviders:Providers:lmstudio-local:Enabled" "true" --project src/MovieTV.Web
dotnet user-secrets set "AiProviders:Providers:lmstudio-local:Models:0" "<model-id>" --project src/MovieTV.Web
```

**With a key** (`<...>` are placeholders):

| Provider id | Register | Settings | Free model ids |
|---|---|---|---|
| `gemini-free` | [Google AI Studio](https://aistudio.google.com/apikey) | `Enabled`, `ApiKey` | gemini-3.5-flash-lite (default), gemini-3.6-flash, gemini-3.8-flash, gemini-4-hydrogen |
| `groq` | [console.groq.com](https://console.groq.com/keys) | `Enabled`, `ApiKey` | openai/gpt-oss-20b (default), openai/gpt-oss-120b, qwen/qwen3.8-27b |
| `cloudflare` | [dash.cloudflare.com](https://developers.cloudflare.com/workers-ai/get-started/rest-api/) | `Enabled`, `ApiKey`, `AccountId` | @cf/openai/gpt-oss-20b (default), @cf/meta/llama-3.2-3b-instruct |
| `openrouter-free` | [openrouter.ai](https://openrouter.ai/keys) | `Enabled`, `ApiKey`, `Models:0` | any current id ending in `:free` ([list](https://openrouter.ai/api/v1/models)) |

```bash
dotnet user-secrets set "AiProviders:Providers:groq:ApiKey" "<your-key>" --project src/MovieTV.Web
dotnet user-secrets set "AiProviders:Providers:groq:Enabled" "true" --project src/MovieTV.Web
```

As environment variables, replace `:` with `__` (for example `AiProviders__Providers__groq__ApiKey`).
Optional per provider: `Priority` (lower first), `TimeoutSeconds` (1-120), `RequestsPerMinute`, `DailyRequestLimit`, `DailyTokenLimit`,
`MonthlyRequestLimit`, `MonthlyTokenLimit`,
`BaseUrl`, `JsonMode`. Restart after changing configuration.

**Enable or disable:** set `Enabled` in configuration, or use **Admin → AI Cost Optimization** (`/Admin/AiCostOptimization`), which can also
reorder providers, choose models (the first usable one is preferred) and run **Test connection** (one fixed prompt, one request of the allowance).

**Nothing configured:** the application starts and runs; AI pages are answered by the labelled Demo AI.

**To use Mood Discovery without any cloud provider,** leave Groq disabled (the default). The Mood page says that typed text goes to
Groq only when Groq is connected and enabled.

**Hosting:** the Development environment listens on this computer only; see "Hosting and security" in `README.md`.

## 5. Verification status

Automated tests use fakes and stubbed HTTP only, including the Groq → Ollama → Demo AI order and the privacy rules.

On 2026-12-05 the running application was checked with the Demo AI, with Ollama unreachable (labelled Demo AI answers) and with real
local Ollama (`granite3.3:2b`: one mood and one chat answer; the chat answer suggested no title). **No cloud provider was called that day.**

Earlier real calls, on 2026-12-04, from the running application:

- **Ollama** (`granite3.3:2b`): connection test, chat and compare answered by the local model.
- **OVHcloud anonymous:** one connection test succeeded; a later compare was rate-limited and the pool fell back to Ollama.
- **Groq:** one key was rejected (HTTP 401); a connection test with a new key succeeded. Later real Mood Discovery requests exposed a
  reply-reading error, which was fixed and covered by stubbed tests. This document records no real re-test after that fix.
- **Gemini, Cloudflare, OpenRouter, LM Studio, llama.cpp:** **not** called for real (no keys, or no server running).

## 6. Limitations

- Free tiers, model names and provider terms change; the figures above are as read on 2026-12-04.
- Whether Groq may use Mood Discovery text for training has not been verified, and the application makes no claim about it.
- Scrubbing replaces e-mail addresses, links and phone-like numbers only. A name or other personal detail a member types into Mood
  Discovery is sent to Groq when Groq is enabled.
- Local quota counts are estimates, and the site cannot see whether a provider account has billing turned on (section 3).
- A CPU-only local model can take a minute or more, handles one request at a time and may return few or no suggestions.
- The Demo AI is rule-based and keyword-only; it is not a language model.
