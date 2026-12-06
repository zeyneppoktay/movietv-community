/* Admin: AI Cost Optimization. Everything is drawn with textContent (never as markup). The server enforces the Admin role on every call
   (api/admin/ai/*); this page only displays what it is given and sends changes through MTC.api (antiforgery included). */
(function () {
  "use strict";
  const root = document.getElementById("ai-admin");
  if (!root) return;
  const MTC = window.MTC;
  const $ = (id) => document.getElementById(id);

  function h(tag, attrs, ...kids) {
    const e = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === false || v == null) continue;
      if (k === "text") e.textContent = v; else if (k === "class") e.className = v; else e.setAttribute(k, v === true ? "" : String(v));
    }
    for (const kid of kids.flat()) if (kid != null) e.append(kid.nodeType ? kid : document.createTextNode(String(kid)));
    return e;
  }
  const n = (v) => (v == null ? "–" : Number(v).toLocaleString());
  const usd = (v) => (v == null ? "no list price" : "$" + Number(v).toFixed(v < 0.01 && v > 0 ? 5 : 4));
  const when = (v) => (v ? new Date(v).toLocaleString() : "never");
  const badge = (text, kind) => h("span", { class: "aa-badge" + (kind ? " is-" + kind : ""), text });
  const say = (text) => { $("aa-status").textContent = text || ""; };

  function fail(res) {
    const msg = res.status === 401 || res.status === 403 ? "You need to sign in as an administrator to see this page's data." : (res.error || "Please try again.");
    $("aa-error-text").textContent = msg; $("aa-error").hidden = false; say("");
  }

  /* ---- summary tiles ---- */
  function tiles(usage, providers) {
    const t = usage.totals, c = usage.cache;
    const connected = providers.filter((p) => p.integrated).length, enabled = providers.filter((p) => p.integrated && p.enabled).length;
    const ok = t.attempts ? Math.round((100 * (t.attempts - t.failures)) / t.attempts) + "%" : "–";
    const hit = c.hits + c.misses ? Math.round((100 * c.hits) / (c.hits + c.misses)) + "%" : "–";
    const items = [
      ["Providers connected", `${connected} of ${providers.length}`, `${enabled} enabled`],
      ["AI requests", n(t.requests), `${n(t.attempts)} provider attempts`],
      ["Attempt success rate", ok, `${n(t.failures)} failed`],
      ["Answered by the demo AI", n(t.mockAnswers), "no live provider answered"],
      ["Tokens (in / out)", `${n(t.inputTokens)} / ${n(t.outputTokens)}`, `${n(t.estimatedTokenAttempts)} attempts estimated`],
      ["Reference cost", usd(t.referenceCostUsd), `list prices, not incurred${t.unpricedAttempts ? "; " + n(t.unpricedAttempts) + " unpriced attempts" : ""}`],
      ["Billed cost (reported)", usd(t.billedCostUsd), `${n(t.billedReportedAttempts)} attempts reported a cost`],
      ["Free / unknown / paid attempts", `${n(t.freeAttempts)} / ${n(t.unknownCostAttempts)} / ${n(t.paidAttempts)}`, "paid providers can never be selected"],
      ["Rate limits and fallbacks", `${n(t.rateLimited)} / ${n(t.fallbackAnswers)}`, "rate-limit hits / answers after a fallback"],
      ["Public cache", hit + " hit rate", `${c.entries} of ${c.maxEntries} entries, ${c.ttlMinutes} min`],
    ];
    const box = $("aa-tiles"); box.replaceChildren();
    for (const [label, value, sub] of items) box.append(h("div", { class: "aa-tile" }, h("div", { class: "aa-tile-label", text: label }), h("div", { class: "aa-tile-value", text: value }), h("div", { class: "aa-tile-sub", text: sub })));
    box.setAttribute("aria-busy", "false");
  }

  /* ---- providers ---- */
  const healthKind = { paid_blocked: "bad", healthy: "ok", degraded: "warn", recovering: "warn", unavailable: "bad", auth_failed: "bad", unknown: "", not_integrated: "" };

  const costText = { free: "free", paid: "paid (the provider reported a charge)", unknown: "unknown (free tier expected; no cost is reported)" };

  function limitText(p) {
    const parts = [];
    if (p.requestsPerMinute != null) parts.push(`${n(p.requestsPerMinute)} requests/min`);
    if (p.dailyRequestLimit != null) parts.push(`${n(p.dailyRequestLimit)} requests/day`);
    if (p.dailyTokenLimit != null) parts.push(`${n(p.dailyTokenLimit)} tokens/day`);
    return parts.length ? `${parts.join(", ")} (${p.limitSource === "configured" ? "configured" : "built-in default"})` : "unknown";
  }

  function quotaText(p) {
    if (!p.integrated) return "not integrated";
    const q = p.quota; if (!q) return "unknown";
    if (q.state === "reported") return `reported: ${q.reportedRemainingRequests ?? "–"} requests, ${q.reportedRemainingTokens ?? "–"} tokens left`;
    if (q.state === "estimated") return `estimated: ${q.estimatedRemainingRequests ?? "–"} requests, ${q.estimatedRemainingTokens ?? "–"} tokens left (counted by this site against a known limit)`;
    return "unknown (the provider does not expose it and no limit is known)";
  }

  function providerCard(p) {
    const prio = h("input", { type: "number", min: 1, max: 1000, value: p.priority, id: "aa-prio-" + p.id, "aria-label": "Priority for " + p.name, disabled: !p.canEnable });
    const models = h("input", { type: "text", value: p.models.join(", "), id: "aa-models-" + p.id, maxlength: 400, "aria-label": "Model ids for " + p.name, disabled: !p.canEnable, placeholder: "model ids, comma separated" });
    const toggle = h("button", { class: "btn" + (p.enabled ? "" : " btn-primary"), type: "button", disabled: !p.canEnable, "data-act": "toggle" }, p.enabled ? "Disable" : "Enable");
    const save = h("button", { class: "btn", type: "button", disabled: !p.canEnable, "data-act": "save" }, "Save priority and models");
    const msg = h("span", { class: "small muted", role: "status", "aria-live": "polite" });

    const test = p.integrated ? h("button", { class: "btn", type: "button", disabled: !p.enabled, "data-act": "test", title: "Sends one small fixed prompt and uses one request of the allowance" }, "Test connection") : null;
    if (test) test.addEventListener("click", async () => {
      msg.textContent = "Testing…"; test.disabled = true;
      const r = await MTC.api("/api/admin/ai/providers/" + encodeURIComponent(p.id) + "/test", { method: "POST", body: {} });
      if (!r.ok) { msg.textContent = r.error || "The test could not be run."; test.disabled = false; return; }
      const d = r.data;
      const text = d.ok ? `Test passed: ${d.model}, ${n(d.latencyMs)} ms, ${n(d.inputTokens)} in / ${n(d.outputTokens)} out tokens.` : `Test failed (${d.outcome.replaceAll("_", " ")}): ${d.message}`;
      await load(false); say(`${p.name}: ${text}`);
    });

    const act = async (body, ok) => {
      msg.textContent = "Saving…";
      const r = await MTC.api("/api/admin/ai/providers/" + encodeURIComponent(p.id), { method: "POST", body });
      if (!r.ok) { msg.textContent = r.error || "Could not save."; return; }
      msg.textContent = ok; await load(false); say(ok + " (" + p.name + ")");   // the card is redrawn by load(), so the confirmation goes to the page status line
    };
    toggle.addEventListener("click", () => act({ enabled: !p.enabled }, p.enabled ? "Disabled." : "Enabled."));
    save.addEventListener("click", () => act({ priority: Number(prio.value), models: models.value.split(",").map((s) => s.trim()).filter(Boolean) }, "Saved."));

    const eligible = (label, status, reason) => h("li", {}, badge(label + ": " + status, status === "eligible" ? "ok" : "bad"), " ", h("span", { class: "small muted", text: reason }));
    return h("article", { class: "aa-card" + (p.integrated ? "" : " is-idle"), "data-provider": p.id },
      h("header", { class: "aa-card-head" },
        h("h3", { text: p.name }),
        h("div", { class: "aa-badges" },
          badge(p.class), badge("pool: " + p.pool), badge(p.integrated ? "connected" : "not integrated", p.integrated ? "ok" : ""),
          p.integrated ? badge("health: " + p.health.replace("_", " "), healthKind[p.health] || "") : null,
          p.integrated ? badge(p.enabled ? "enabled" : "disabled", p.enabled ? "ok" : "warn") : null,
          p.aggregator ? badge("aggregator (shared capacity)", "warn") : null,
          !p.keyRequired ? (p.canEnable ? badge("no key needed", "ok") : null) : p.keyConfigured ? badge("key configured") : (p.integrated || p.canEnable ? badge("no key configured", "warn") : null))),
      h("p", { class: "small", text: p.freeBasis }),
      p.blockedReason ? h("p", { class: "aa-blocked", role: "note" }, h("b", { text: "Blocked: " }), p.blockedReason) : null,
      h("ul", { class: "aa-elig", "aria-label": "Privacy eligibility" },
        eligible("Public catalog", p.publicEligibility, p.publicReason), eligible("Member-derived", p.memberEligibility, p.memberReason)),
      h("dl", { class: "aa-facts" },
        h("dt", { text: "Models" }), h("dd", { text: p.models.length ? p.models.join(", ") : "none configured" }),
        h("dt", { text: "Documented free models" }), h("dd", { text: p.freeModels.length ? p.freeModels.join(", ") : p.id === "openrouter-free" ? "any id ending in :free" : "your local models" }),
        h("dt", { text: "Limits" }), h("dd", { text: limitText(p) }),
        h("dt", { text: "Quota" }), h("dd", { text: quotaText(p) }),
        h("dt", { text: "Cost (7 days)" }), h("dd", { text: p.attempts ? costText[p.costStatus] : "no usage" }),
        h("dt", { text: "Rate limits / fallback answers (7 days)" }), h("dd", { text: `${n(p.rateLimited)} / ${n(p.fallbackAnswers)}` }),
        h("dt", { text: "Last failure" }), h("dd", { text: when(p.lastFailure) }),
        h("dt", { text: "Last successful request" }), h("dd", { text: when(p.lastSuccess) }),
        h("dt", { text: "Last error" }), h("dd", { text: p.lastError || "none" }),
        h("dt", { text: "Last 7 days" }), h("dd", { text: `${n(p.attempts)} attempts, ${n(p.successes)} ok, ${n(p.failures)} failed, ${n(p.inputTokens)} in / ${n(p.outputTokens)} out tokens` }),
        h("dt", { text: "Capacity group" }), h("dd", { text: p.capacityGroup || "none" }),
        h("dt", { text: "Terms checked" }), h("dd", {}, p.verifiedOn + " · ", h("a", { href: p.docsUrl, rel: "noopener noreferrer", target: "_blank", text: "documentation" }))),
      p.notes ? h("p", { class: "small muted", text: p.notes }) : null,
      h("div", { class: "aa-controls" },
        h("label", { class: "small", for: prio.id }, "Priority (lower runs first)"), prio,
        h("label", { class: "small", for: models.id }, "Model ids (the first usable one is preferred)"), models, toggle, save, test, msg));
  }

  /* A provider that can never be enabled (blocked, trial, paid, retired) gets a compact, collapsed entry: no controls, just why. */
  function compactCard(p) {
    const eligible = (label, status, reason) => h("li", {}, badge(label + ": " + status, status === "eligible" ? "ok" : "bad"), " ", h("span", { class: "small muted", text: reason }));
    return h("details", { class: "aa-card is-idle aa-compact", "data-provider": p.id },
      h("summary", {}, h("b", { text: p.name }), " ", badge(p.class), badge("pool: " + p.pool), p.aggregator ? badge("aggregator (shared capacity)", "warn") : null,
        p.blockedReason ? h("span", { class: "small muted", text: " · " + p.blockedReason }) : h("span", { class: "small muted", text: " · " + p.freeBasis })),
      h("p", { class: "small", text: p.freeBasis }),
      h("ul", { class: "aa-elig", "aria-label": "Privacy eligibility" }, eligible("Public catalog", p.publicEligibility, p.publicReason), eligible("Member-derived", p.memberEligibility, p.memberReason)),
      h("p", { class: "small" }, "Terms checked " + p.verifiedOn + " · ", h("a", { href: p.docsUrl, rel: "noopener noreferrer", target: "_blank", text: "documentation" }), p.capacityGroup ? " · capacity group: " + p.capacityGroup : ""),
      p.notes ? h("p", { class: "small muted", text: p.notes }) : null);
  }

  function providers(list) {
    const box = $("aa-providers"); box.replaceChildren();
    if (!list.length) { box.append(h("p", { class: "muted", text: "No providers are known." })); return; }
    const byName = (a, b) => a.name.localeCompare(b.name);
    const groups = [
      ["Connected", "These can be called now. Enable, disable and reorder them here.", list.filter((p) => p.integrated).sort((a, b) => a.priority - b.priority), providerCard],
      ["Allowed, but not connected", "Approved for a pool but not set up in configuration, so nothing is sent. Add its AiProviders:Providers entry (and key, if it needs one) with user-secrets or environment variables, then restart. Keys are never entered on this page.", list.filter((p) => !p.integrated && p.canEnable).sort(byName), providerCard],
      ["Researched, not available", "Blocked, trial, paid or retired. Listed so nothing looks operational that is not; none of these can be enabled.", list.filter((p) => !p.integrated && !p.canEnable).sort(byName), compactCard],
    ];
    for (const [title, note, items, make] of groups) {
      if (!items.length) continue;
      box.append(h("h3", { class: "aa-h3 aa-group", text: `${title} (${items.length})` }), h("p", { class: "small muted", text: note }), h("div", { class: "aa-grid" + (make === compactCard ? " is-compact" : "") }, items.map(make)));
    }
  }

  /* ---- rotation ---- */
  const classTitle = { PublicCatalog: "Public catalog requests (Compare without a question)", MemberDerived: "Member requests (For you, Chat, Compare with a question)", MoodText: "Mood Discovery (typed mood text)" };

  async function post(url, body, done) {
    say("Saving…");
    const r = await MTC.api(url, { method: "POST", body });
    if (!r.ok) { say(r.error || "Could not save."); return; }
    await load(false); say(done);
  }

  function routing(plans) {
    const box = $("aa-routing"); box.replaceChildren();
    for (const plan of plans) {
      const movable = plan.dataClass === "PublicCatalog" ? plan.steps.filter((s) => s.pool === "Primary" && s.connected && s.providerId !== "groq") : [];   // Groq is always first
      const move = (i, by) => {
        const ids = movable.map((s) => s.providerId); [ids[i], ids[i + by]] = [ids[i + by], ids[i]];
        post("/api/admin/ai/order", { ids }, "Order saved.");
      };
      const shown = plan.steps.filter((s) => s.connected), others = plan.steps.length - shown.length;
      const list = h("ol", { class: "aa-list" }, shown.map((s) => {
        const i = movable.findIndex((m) => m.providerId === s.providerId);
        return h("li", { "data-route": s.providerId },
          h("b", { text: s.name }), " ", badge(s.state === "next" ? "in use next" : s.state, s.state === "next" ? "ok" : s.state === "skipped" ? "warn" : ""),
          s.model ? h("span", { class: "small muted", text: " " + s.model }) : null,
          s.reason ? h("div", { class: "small muted", text: "Skipped: " + s.reason }) : null,
          h("div", {},
            i > 0 ? button("Move up", () => move(i, -1)) : null,
            i >= 0 && i < movable.length - 1 ? button("Move down", () => move(i, 1)) : null,
            button("Reset quota record", () => post("/api/admin/ai/providers/" + encodeURIComponent(s.providerId) + "/reset-quota", {}, "Quota record cleared for " + s.name + "."))));
      }));
      const last = plan.lastAnswered;
      box.append(h("div", {},
        h("h3", { class: "aa-h3", text: classTitle[plan.dataClass] || plan.dataClass }),
        plan.online ? null : h("p", { class: "aa-blocked", text: "No internet connection detected: cloud providers are skipped." }),
        h("p", { class: "small", text: last ? `Last answered by ${last.providerId} (${last.model}) at ${when(last.at)}.` : "No live provider has answered this kind of request since the site started." }),
        shown.length ? list : h("p", { class: "small muted", text: "No provider is connected." }),
        h("p", { class: "small muted", text: `${others ? others + " approved provider(s) are not configured. " : ""}Final fallback: ${plan.demoFallbackEnabled ? "the labelled demo AI." : "a clear error (no demo answer here)."}` })));
    }
  }

  function button(text, onClick) {
    const b = h("button", { class: "btn btn-ghost", type: "button" }, text);
    b.addEventListener("click", onClick);
    return b;
  }

  /* ---- usage ---- */
  function usage(u) {
    const table = $("aa-usage"); table.replaceChildren(table.querySelector("caption"));
    const head = ["Provider", "Model", "Attempts", "OK", "Failed", "Cached", "Tokens in", "Tokens out", "Estimated", "Avg ms", "Reference cost", "Billed (reported)", "Cost status"];
    table.append(h("thead", {}, h("tr", {}, head.map((x) => h("th", { scope: "col", text: x })))));
    const body = h("tbody");
    if (!u.byProvider.length) body.append(h("tr", {}, h("td", { colspan: head.length, class: "muted", text: "No live-provider usage in this period yet. Requests answered by the demo AI do not appear here." })));
    for (const r of u.byProvider) body.append(h("tr", {}, h("th", { scope: "row", text: r.gateway }), h("td", { text: r.model }), h("td", { text: n(r.attempts) }), h("td", { text: n(r.successes) }), h("td", { text: n(r.failures) }),
      h("td", { text: n(r.cached) }), h("td", { text: n(r.inputTokens) }), h("td", { text: n(r.outputTokens) }), h("td", { text: n(r.estimatedAttempts) }), h("td", { text: Math.round(r.avgLatencyMs) }),
      h("td", { text: usd(r.referenceCostUsd), title: r.priceSource || "" }), h("td", { text: r.billedAttempts ? usd(r.billedUsd) : "not reported" }), h("td", { text: r.costStatus })));
    table.append(body);

    const fill = (id, items, fmt, empty) => { const ul = $(id); ul.replaceChildren(); if (!items.length) ul.append(h("li", { class: "muted", text: empty })); for (const i of items) ul.append(h("li", { text: fmt(i) })); };
    fill("aa-outcomes", u.outcomes, (o) => `${o.outcome.replaceAll("_", " ")}: ${n(o.count)}`, "Nothing yet.");
    fill("aa-capabilities", u.byCapability, (c) => `${c.capability} (${c.dataClass}): ${n(c.attempts)} attempts, ${n(c.mock)} by demo AI, ${n(c.tokens)} tokens`, "Nothing yet.");
    fill("aa-fallbacks", u.fallbacks, (f) => `${when(f.at)} · ${f.gateway} / ${f.model} · attempt ${f.attempt} · ${f.outcome.replaceAll("_", " ")}${f.reason ? " (" + f.reason.replace(":", " ") + ")" : ""} · ${f.capability}, ${f.dataClass}`, "No fallbacks in this period.");
  }

  function events(list) {
    const ul = $("aa-events"); ul.replaceChildren();
    if (!list.length) ul.append(h("li", { class: "muted", text: "No events yet." }));
    for (const e of list) ul.append(h("li", {}, badge(e.kind.replaceAll("_", " "), /fail|open/.test(e.kind) ? "bad" : /rate/.test(e.kind) ? "warn" : ""), ` ${when(e.at)} · ${e.provider || "–"}${e.model ? " / " + e.model : ""}${e.byAdmin ? " · by an administrator" : ""} · ${e.detail || ""}`));
  }

  function prices(list, settings) {
    const t = $("aa-prices"); t.replaceChildren(t.querySelector("caption"));
    const head = ["Provider", "Model", "Input $/1M", "Output $/1M", "Effective from", "Verified", "Source"];
    t.append(h("thead", {}, h("tr", {}, head.map((x) => h("th", { scope: "col", text: x })))));
    t.append(h("tbody", {}, list.map((p) => h("tr", {}, h("th", { scope: "row", text: p.provider }), h("td", { text: p.model }), h("td", { text: p.inputUsdPer1M }), h("td", { text: p.outputUsdPer1M }),
      h("td", { text: p.effectiveFrom }), h("td", { text: p.verified }), h("td", {}, h("a", { href: p.source, rel: "noopener noreferrer", target: "_blank", text: "pricing page" }))))));
    const caps = Object.entries(settings.tokenCaps).map(([k, v]) => `${k} ${v}`).join(", ");
    $("aa-settings").textContent = `Output token caps per request: ${caps}. Usage rows are kept ${settings.usageRetentionDays} days. Every eligible provider is tried at most once per request. Privacy evidence expires after ${settings.privacyEvidenceMaxAgeDays} days. Free-only routing is always on. When no provider can answer, ${settings.demoFallbackEnabled ? "the labelled demo AI answers" : "the request fails with a clear message"}.`;
  }

  /* ---- load ---- */
  let loading = false;
  async function load(announce = true) {
    if (loading) return; loading = true;
    if (announce) say("Loading…");
    $("aa-error").hidden = true;
    const days = $("aa-days").value;
    const [p, u, e, pr, s, rt] = await Promise.all([MTC.api("/api/admin/ai/providers"), MTC.api("/api/admin/ai/usage?days=" + days), MTC.api("/api/admin/ai/events?take=30"),
      MTC.api("/api/admin/ai/prices"), MTC.api("/api/admin/ai/settings"), MTC.api("/api/admin/ai/routing")]);
    loading = false;
    for (const r of [p, u, e, pr, s, rt]) if (!r.ok) return fail(r);
    routing(rt.data);
    tiles(u.data, p.data); providers(p.data); usage(u.data); events(e.data); prices(pr.data, s.data);
    say("Updated " + new Date().toLocaleTimeString());
  }

  $("aa-refresh").addEventListener("click", () => load());
  $("aa-days").addEventListener("change", () => load());
  $("aa-clear-cache").addEventListener("click", async () => {
    const r = await MTC.api("/api/admin/ai/cache/clear", { method: "POST", body: {} });
    say(r.ok ? "Public cache cleared." : (r.error || "Could not clear the cache.")); if (r.ok) load(false);
  });
  load();
})();
