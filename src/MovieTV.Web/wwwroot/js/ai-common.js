/* Shared by the AI Discovery pages: the provider label and the result card (a catalog title card plus the match score and the
   explanation). Everything that identifies a title comes from the catalog record; the AI adds only the score and the explanation.
   Loaded after catalog.js. */
(function () {
  "use strict";
  const MTC = window.MTC, esc = MTC.esc, C = MTC.catalog;
  const AI = (MTC.ai = {});

  /* One visible label: "Demo AI" for the rule-based mock, so demo output is never presented as the work of a language model
     (a real provider shows its own name). The full description is only a tooltip; the page's top note explains it in words. */
  AI.providerLine = (p) =>
    `<span class="chip chip-teal static" title="${esc(p.label)}">${esc(p.isMock ? "Demo AI" : p.label)}</span>`;

  AI.resultCard = (r) => {
    const score = Math.max(0, Math.min(100, Math.round(r.score)));
    const signals = (r.matchedSignals || []).map((s) => `<span class="chip chip-teal static">${esc(s)}</span>`).join("");
    return C.cardWith(r.title,
      `<div class="ai-match"><div class="meter teal" style="--v:${score}" role="img" aria-label="Match score: ${score} out of 100">` +
      `<div class="m-label"><span>Match</span><b>${score}%</b></div><div class="m-bar"><i></i></div></div>` +
      `<p class="ai-why">${esc(r.explanation)}</p>${r.evidence ? `<p class="ai-evidence">${esc(r.evidence)}</p>` : ""}` +
      `${signals ? `<div class="chip-row">${signals}</div>` : ""}</div>`);
  };

  /* What was taken from the request, in words. The demo provider only matches keywords to genres, so it is never described as
     "understanding" the request; a real provider's reading is called "Understood". */
  AI.understood = (i, isMock) => {
    const parts = [];
    if (i.moods && i.moods.length) parts.push(`mood: ${i.moods.join(", ")}`);
    if (i.direction) parts.push(`direction: ${i.direction.toLowerCase()}`);
    if (i.genres && i.genres.length) parts.push(`looking for: ${i.genres.join(", ")}`);
    if (i.avoidGenres && i.avoidGenres.length) parts.push(`avoiding: ${i.avoidGenres.join(", ")}`);
    return parts.length ? `${isMock ? "Matched by fixed rules" : "Understood"}: ${parts.join(" · ")}` : "";
  };

  /* ---------- Defensive response handling, shared by the four AI pages ----------
     A page must never be left on a loading skeleton because an answer was missing something. Before drawing, each page checks the
     properties it is about to read (AI.shape.*, which return null when the answer is usable, otherwise a short description of what
     is wrong), and AI.present runs the drawing under try/catch. A bad answer or a drawing failure is logged to the console with the real
     error and reported to the member in plain words; the page's own error state then clears the loader and aria-busy. */
  const isObj = (x) => x !== null && typeof x === "object" && !Array.isArray(x);
  const isArr = Array.isArray;
  const isProvider = (p) => isObj(p) && typeof p.label === "string";
  const isCard = (t) => isObj(t) && typeof t.id === "number" && typeof t.mediaType === "string" && typeof t.title === "string" && typeof t.url === "string" && (t.genres == null || isArr(t.genres));
  const isResult = (r) => isObj(r) && typeof r.score === "number" && typeof r.explanation === "string" && isCard(r.title) && (r.matchedSignals == null || isArr(r.matchedSignals));
  const badItems = (items) => (isArr(items) ? (items.every(isResult) ? null : "an item is missing its title card, score or explanation") : "items is not a list");
  const badCards = (cards) => (cards == null || (isArr(cards) && cards.every(isCard)) ? null : "the fallback titles are not a list of title cards");

  AI.shape = {
    mood(d) {
      if (!isObj(d)) return "the answer is not a JSON object";
      if (!isProvider(d.provider)) return "provider is missing";
      if (!isObj(d.interpretation)) return "interpretation is missing";
      return badItems(d.items);
    },
    personalized(d) {
      if (!isObj(d)) return "the answer is not a JSON object";
      if (!isProvider(d.provider)) return "provider is missing";
      if (!isObj(d.taste)) return "taste is missing";
      if (!isObj(d.collaborative)) return "collaborative is missing";
      return badItems(d.items) || badCards(d.fallback);
    },
    compare(d) {
      if (!isObj(d)) return "the answer is not a JSON object";
      if (!isProvider(d.provider)) return "provider is missing";
      if (!isArr(d.titles) || !d.titles.length || !d.titles.every(isCard)) return "titles is missing or not a list of title cards";
      if (!isArr(d.rows) || !d.rows.every((r) => isObj(r) && isArr(r.values) && isArr(r.available) && typeof r.key === "string" && typeof r.group === "string" && typeof r.label === "string")) return "rows is missing or malformed";
      const a = d.analysis;
      if (!isObj(a) || typeof a.summary !== "string" || !isArr(a.insights) || !a.insights.every((i) => isObj(i) && isArr(i.basis))) return "analysis is missing or malformed";
      return null;
    },
    chat(d) {
      if (!isObj(d)) return "the answer is not a JSON object";
      if (typeof d.reply !== "string") return "reply is missing";
      if (!isProvider(d.provider)) return "provider is missing";
      return d.suggestions == null ? null : badItems(d.suggestions);
    },
  };

  AI.UNREADABLE = "The AI service sent an answer this page could not read. Please try again.";
  AI.RENDER_FAILED = "The answer could not be displayed. Please try again.";

  /* Checks the answer, then draws it. Returns true when it was drawn. Otherwise the problem (or the real exception) goes to the console
     and fail(message) is called so the page can show its error state; nothing is hidden and nothing is reported as a success. */
  AI.present = (label, data, validate, draw, fail) => {
    const problem = validate(data);
    if (problem) { console.error(`${label}: the answer could not be used (${problem}).`, data); fail(AI.UNREADABLE); return false; }
    try { draw(); return true; }
    catch (e) { console.error(`${label}: the answer could not be displayed.`, e); fail(AI.RENDER_FAILED); return false; }
  };

  /* ---------- Long-wait note ----------
     An answer can take a long time. After about 20 seconds the page says who is working on it, asking the server about this very request
     and asking again every few seconds, so a switch to another provider shows up. The name is never guessed: until the server says
     which source is working, and whenever it cannot say, the neutral wording is used. It is information, not a progress bar, and it
     does not touch the request. Every request owns one note: send note.headers with the request; stop() cancels the timers and clears
     the text exactly once, so a late timer or answer can never write into a later request or into a finished answer. */
  AI.LONG_WAIT_MS = 20000;
  AI.PROGRESS_POLL_MS = 3000;
  AI.WAIT_TEXTS = {
    groq: "Still working: Groq is generating your answer...",
    ollama: "Still working: Ollama is generating your answer...",
    demo: "Still working: Demo AI is preparing your simulated answer...",
    unknown: "Still working: your AI provider is generating your answer...",
  };
  AI.waitText = (source) => (Object.prototype.hasOwnProperty.call(AI.WAIT_TEXTS, source) ? AI.WAIT_TEXTS[source] : AI.WAIT_TEXTS.unknown);
  const newRequestId = () => "10000000-1000-4000-8000-100000000000".replace(/[018]/g, (c) => (c ^ (crypto.getRandomValues(new Uint8Array(1))[0] & (15 >> (c / 4)))).toString(16));
  AI.waitNote = (show) => {
    const requestId = newRequestId();
    let active = true, shown = null;
    const say = (text) => { if (text !== shown) { shown = text; show(text); } };
    const ask = async () => {
      const res = await MTC.api("/api/ai/progress/" + requestId, { timeout: 5000 });
      if (!active) return;
      say(AI.waitText(res.ok && res.data ? res.data.source : "unknown"));
      timer = setTimeout(ask, AI.PROGRESS_POLL_MS);
    };
    let timer = setTimeout(ask, AI.LONG_WAIT_MS);
    return { headers: { "X-AI-Request": requestId }, stop() { if (!active) return; active = false; clearTimeout(timer); show(null); } };
  };
})();
