/* AI Discovery: Chat. Each message goes to POST /api/ai/chat (login is enforced on the server; the login dialog here is only a courtesy).
   The conversation lives ONLY in this browser tab (sessionStorage): the server stores nothing. Every suggested title is a real catalog
   record, so the usual Add to watchlist button works, and the page never draws a title the server did not send. */
(function () {
  "use strict";
  const MTC = window.MTC, esc = MTC.esc, AI = MTC.ai;
  const form = document.getElementById("aic-form"); if (!form) return;
  const $ = (s) => document.querySelector(s);
  const MAX = 1000, SEND_HISTORY = 20, KEEP = 40;
  const root = $("#aic"), log = $("#aic-log"), input = $("#aic-input"), err = $("#aic-input-error"), count = $("#aic-count"), send = $("#aic-send"),
    clear = $("#aic-clear"), typing = $("#aic-typing"), errBox = $("#aic-error"), errText = $("#aic-error-text"), retry = $("#aic-retry"),
    welcome = $("#aic-welcome"), provider = $("#aic-provider"), catNote = $("#aic-catalog-note");
  const user = root.dataset.user || "";
  const KEY = "mtc.ai.chat.v1:" + user;
  let turns = [], busy = false, pending = -1;                  // pending: index of the user turn waiting for an answer

  // ---------- the conversation lives in this tab only ----------
  function load() {
    if (!user) return [];                                       // visitors have no conversation
    try {
      const v = JSON.parse(sessionStorage.getItem(KEY) || "null");
      return v && v.v === 1 && Array.isArray(v.turns) ? v.turns.filter((t) => t && (t.role === "user" || t.role === "assistant") && typeof t.text === "string") : [];
    } catch (e) { return []; }
  }
  function save() {
    if (!user) return;
    try {
      if (turns.length) sessionStorage.setItem(KEY, JSON.stringify({ v: 1, turns: turns.slice(-KEEP) }));
      else sessionStorage.removeItem(KEY);
    } catch (e) { /* storage unavailable or full: the chat still works, it just is not kept across a reload */ }
  }

  // ---------- rendering ----------
  const scrollEnd = () => { log.scrollTop = log.scrollHeight; };

  function bubble(t) {
    if (t.role === "user") return `<div class="aic-msg aic-msg-user"><span class="sr-only">You: </span><p>${esc(t.text)}</p></div>`;
    let cards = "", broken = false;
    try { cards = (t.items || []).map(AI.resultCard).join(""); }
    catch (e) { broken = true; console.error("AI Discovery (chat): suggested titles could not be displayed.", e); }   // keep the reply text, say what is missing
    return `<div class="aic-msg aic-msg-bot"><div class="aic-msg-who">${t.provider ? AI.providerLine(t.provider) : ""}</div><p>${esc(t.text)}</p>` +
      `${broken ? `<p class="small muted">Some suggested titles could not be displayed.</p>` : ""}` +
      `${cards ? `<div class="pgrid aic-suggestions">${cards}</div>` : ""}</div>`;
  }

  function appendTurn(t) {
    welcome.hidden = true;
    log.insertAdjacentHTML("beforeend", bubble(t));
    const last = log.lastElementChild;
    if (t.items && t.items.length) document.dispatchEvent(new CustomEvent("mtc:cards", { detail: { root: last } }));   // syncs the watchlist buttons
    scrollEnd();
  }

  function syncChrome() {
    welcome.hidden = turns.length > 0;
    clear.hidden = turns.length === 0;
    const lastBot = [...turns].reverse().find((t) => t.role === "assistant" && t.provider);
    provider.innerHTML = lastBot ? AI.providerLine(lastBot.provider) : "";
    const note = lastBot && lastBot.catalogNotice;
    catNote.hidden = !note; catNote.textContent = note || "";
    catNote.classList.toggle("is-sample", !!(lastBot && lastBot.isSample));
  }

  function renderAll() {
    log.setAttribute("aria-live", "off");                       // restoring an earlier conversation must not be read out again
    log.querySelectorAll(".aic-msg").forEach((n) => n.remove());
    turns.forEach((t) => {                                      // one message that cannot be drawn must not break the rest of the conversation
      try { appendTurn(t); }
      catch (e) {
        console.error("AI Discovery (chat): a saved message could not be displayed.", e);
        log.insertAdjacentHTML("beforeend", `<div class="aic-msg aic-msg-bot"><p class="small muted">This message could not be displayed.</p></div>`);
      }
    });
    try { syncChrome(); }
    catch (e) { console.error("AI Discovery (chat): the provider label could not be displayed.", e); provider.innerHTML = ""; }
    requestAnimationFrame(() => log.setAttribute("aria-live", "polite"));
  }

  // ---------- the message box ----------
  function syncBox() { count.textContent = `${input.value.length} / ${MAX}`; }
  function validate(show) {
    const v = input.value.trim(); let msg = "";
    if (!v) msg = "Type a question before sending.";
    else if (v.length > MAX) msg = `Please keep your message to ${MAX} characters.`;
    err.textContent = msg; input.setAttribute("aria-invalid", String(!!msg));
    if (msg && show) input.focus();
    return !msg;
  }
  input.addEventListener("input", () => { syncBox(); if (err.textContent) validate(false); });
  input.addEventListener("keydown", (e) => {
    if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); form.requestSubmit(); }   // Enter and Ctrl+Enter send; Shift+Enter is a new line
  });
  document.querySelectorAll("#aic-examples .chip").forEach((b) => b.addEventListener("click", () => {
    input.value = b.dataset.text; syncBox(); validate(false); input.focus();
  }));

  // ---------- talking to the server ----------
  function setBusy(on) {
    busy = on; send.disabled = on; clear.disabled = on; form.setAttribute("aria-busy", String(on)); typing.hidden = !on;
    if (on) scrollEnd();
  }
  function showError(message, focus) { errText.textContent = message || "Please try again in a moment."; errBox.hidden = false; if (focus !== false) retry.focus(); }

  async function ask(index) {
    if (busy) return;
    pending = index; errBox.hidden = true;
    const text = turns[index].text;
    const history = turns.slice(Math.max(0, index - SEND_HISTORY), index).map((t) => ({ role: t.role, text: t.text }));
    setBusy(true);
    const typingText = typing.querySelector("span:last-child"), typingDefault = typingText.textContent;
    const wait = AI.waitNote((t) => { typingText.textContent = t || typingDefault; });   // after about 20 s: say that a long wait is expected; restored when the request ends
    let res;
    try { res = await MTC.api("/api/ai/chat", { method: "POST", body: { message: text, history }, headers: wait.headers, timeout: 150000 }); }   // 150 s: a CPU-only local model can need over a minute;  the first catalog search can take several TMDB calls
    finally { wait.stop(); setBusy(false); }

    if (res.ok) {                                              // checked first: nothing is stored or drawn from an answer the page cannot read
      const d = res.data;
      AI.present("AI Discovery (chat)", d, AI.shape.chat, () => {
        const bot = { role: "assistant", text: d.reply, items: d.suggestions || [], provider: d.provider, catalogNotice: d.catalogNotice || null, isSample: !!d.isSample };
        bubble(bot);                                           // build it before storing it: an answer that cannot be drawn is reported and never saved
        turns.push(bot); pending = -1; save(); appendTurn(bot); syncChrome();
      }, showError);
      return;
    }
    if (res.status === 400) {                                   // the server rejected the message itself: take it back out and show why next to the box
      turns.splice(index, 1); pending = -1; save(); renderAll();
      input.value = text; syncBox(); err.textContent = res.error; input.setAttribute("aria-invalid", "true"); input.focus();
      return;
    }
    if (res.status === 401) { showError("Your session has ended. Please log in again, then press Try again."); return; }
    showError(res.error);
  }

  function submit() {
    if (!MTC.requireLogin("chat with the AI assistant")) return;
    if (busy || !validate(true)) return;
    const text = input.value.trim();
    errBox.hidden = true;
    const replaced = pending >= 0;
    if (replaced) { turns.splice(pending, 1); pending = -1; }            // an unanswered message is replaced by the new one
    const turn = { role: "user", text };
    turns.push(turn); save();
    if (replaced) renderAll(); else { appendTurn(turn); syncChrome(); }
    input.value = ""; syncBox();
    ask(turns.length - 1);
  }

  form.addEventListener("submit", (e) => { e.preventDefault(); submit(); });
  retry.addEventListener("click", () => { if (pending >= 0) ask(pending); else errBox.hidden = true; });
  clear.addEventListener("click", () => {
    turns = []; pending = -1; save(); errBox.hidden = true; renderAll();
    MTC.toast("Conversation cleared."); input.focus();
  });

  MTC.catalog.bindImageFallback(log);
  turns = load();
  renderAll(); syncBox();
  if (turns.length && turns[turns.length - 1].role === "user") pending = turns.length - 1;   // reloaded while waiting: offer to ask again
  if (pending >= 0) showError("That message did not get an answer.", false);
})();
