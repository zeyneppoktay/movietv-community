/* Direct messages: one chat screen (conversation list and the members you follow on the left, the open conversation on the right)
   plus the Message / Block controls on a public profile.
   Every rule (who may message whom, limits, blocking) is enforced by the server; this file only calls the JSON API and shows the result.
   Message text is ONLY ever put on the page with textContent (never as markup), so it cannot inject anything. */
(function () {
  "use strict";
  const MTC = window.MTC;
  if (!MTC) return;
  const $ = (s, r) => (r || document).querySelector(s);

  /* Tiny DOM builder: el("p", {class: "x", text: "safe text"}, child, ...) */
  function el(tag, props, ...kids) {
    const n = document.createElement(tag);
    for (const [k, v] of Object.entries(props || {})) {
      if (v == null || v === false) continue;
      if (k === "class") n.className = v;
      else if (k === "text") n.textContent = v;
      else n.setAttribute(k, v === true ? "" : v);
    }
    for (const c of kids) if (c) n.append(c);
    return n;
  }
  const fmt = (iso) => new Date(iso).toLocaleString("en-GB", { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" });
  const fmtTime = (iso) => new Date(iso).toLocaleTimeString("en-GB", { hour: "2-digit", minute: "2-digit" });
  const fmtDay = (iso) => new Date(iso).toLocaleDateString("en-GB", { weekday: "short", day: "numeric", month: "short", year: "numeric" });
  const dayKey = (iso) => { const d = new Date(iso); return d.getFullYear() + "-" + d.getMonth() + "-" + d.getDate(); };
  const token = () => (window.crypto && crypto.randomUUID ? crypto.randomUUID() : "t" + Date.now() + "-" + Math.random().toString(36).slice(2, 12));
  const initials = (name) => (String(name || "?").split(/\s+/).filter(Boolean).slice(0, 2).map((p) => Array.from(p)[0].toUpperCase()).join("") || "?");
  const say = (node, text) => { if (node) node.textContent = text || ""; };

  /* Plain-language message for a failed call (never raw server text for unexpected codes). */
  function failText(r) {
    if (r.status === 429) {
      const wait = r.data && r.data.retryAfterSeconds;
      return wait ? `You're sending messages too quickly. Please wait ${wait} seconds and try again.` : "You're sending too quickly. Please wait a moment and try again.";
    }
    if (r.status === 403) return (r.data && r.data.error) || "That isn't possible right now.";
    if (r.status === 404) return "We couldn't find that. It may no longer be available.";
    return r.error;
  }

  /* In-page confirmation for block, unblock and unsend. The browser's own popup boxes are never used: they cannot be styled, they block
     the page, and phones handle them badly. The dialog is part of the chat page; any other page (a profile) gets the same one built here. */
  function ensureConfirmDialog() {
    let dlg = $("#mc-confirm");
    if (dlg) return dlg;
    dlg = el("dialog", { class: "dlg", id: "mc-confirm", "aria-labelledby": "mc-confirm-title" },
      el("form", { method: "dialog", id: "mc-confirm-form" },
        el("h2", { id: "mc-confirm-title", text: "Are you sure?" }),
        el("p", { id: "mc-confirm-text" }),
        el("div", { class: "dlg-actions" },
          el("button", { class: "btn btn-primary", type: "submit", value: "ok", id: "mc-confirm-ok", text: "Confirm" }),
          el("button", { class: "btn btn-ghost", type: "submit", value: "cancel", id: "mc-confirm-cancel", text: "Cancel" }))));
    document.body.append(dlg);
    return dlg;
  }

  function confirmDialog(text, okLabel) {
    const dlg = ensureConfirmDialog();
    const ok = $("#mc-confirm-ok"), cancel = $("#mc-confirm-cancel");
    say($("#mc-confirm-text"), text); say(ok, okLabel || "Confirm");
    return new Promise((resolve) => {
      const finish = (answer) => {
        ok.removeEventListener("click", onOk); cancel.removeEventListener("click", onCancel); dlg.removeEventListener("cancel", onCancel);
        if (typeof dlg.close === "function") dlg.close(); else dlg.removeAttribute("open");
        resolve(answer);
      };
      const onOk = (e) => { e.preventDefault(); finish(true); };
      const onCancel = (e) => { e.preventDefault(); finish(false); };      // the Cancel button and the Escape key
      ok.addEventListener("click", onOk); cancel.addEventListener("click", onCancel); dlg.addEventListener("cancel", onCancel);
      if (typeof dlg.showModal === "function") dlg.showModal(); else dlg.setAttribute("open", "");
      cancel.focus();
    });
  }

  /* The navigation's unread badge (present when the layout has one). */
  async function updateNavBadge() {
    const b = $("#nav-unread");
    if (!b) return;
    const r = await MTC.api("/api/messages/unread-count");
    if (!r.ok) return;
    const n = r.data.unreadCount || 0;
    b.textContent = n > 0 ? String(n) : ""; b.hidden = n === 0;
  }

  /* ------------------------------------------------------------------ the chat screen */
  function initChat(root) {
    const view = $("#mc-root"), max = +root.dataset.max || 2000, pageSize = +root.dataset.pageSize || 30;
    const list = $("#mc-list"), contactsList = $("#mc-contacts-list");
    const pane = $("#mc-pane"), placeholder = $("#mc-placeholder"), scroller = $("#mc-scroll"), thread = $("#mc-thread");
    const form = $("#mc-form"), body = $("#mc-body"), sendBtn = $("#mc-send"), blockBtn = $("#mc-block-btn");
    const dlg = $("#msg-report-dlg");

    const convs = new Map();                 // id -> conversation summary
    let convPage = 1, convTotal = 0, convSize = 20;
    let contacts = [], contactsPage = 1, contactsTotal = 0, contactsSize = 20, viewerCanStart = true;
    let sel = null;                          // { kind: "conv"|"new", id, userName, displayName }
    let messages = new Map(), pending = [], nextBefore = null, otherRead = null, canSend = true, iBlocked = false, loaded = false, lastMarked = 0, reportId = null, loadSeq = 0;

    const setView = (v) => { view.dataset.view = v; };
    const stick = () => scroller.scrollHeight - scroller.scrollTop - scroller.clientHeight < 80;
    const toBottom = () => { scroller.scrollTop = scroller.scrollHeight; };

    /* ---------------- left: conversations */
    function convRow(c) {
      const unread = c.unreadCount > 0, active = !!sel && sel.kind === "conv" && sel.id === c.id;
      const a = el("a", { class: "mc-item" + (unread ? " is-unread" : "") + (active ? " is-active" : ""), href: "/Messages/" + c.id, "data-conv": c.id, "aria-current": active ? "true" : null },
        el("span", { class: "avatar", "aria-hidden": "true", text: initials(c.other.displayName) }),
        el("span", { class: "mc-item-main" },
          el("span", { class: "mc-item-name" }, el("b", { text: c.other.displayName }), el("span", { class: "small muted", text: " @" + c.other.userName })),
          el("span", { class: "mc-item-preview", text: c.lastPreview })),
        el("span", { class: "mc-item-meta" },
          el("time", { class: "small muted", datetime: c.lastMessageUtc, text: fmtTime(c.lastMessageUtc) }),
          unread ? el("span", { class: "badge msg-unread", "aria-label": c.unreadCount + " unread", text: String(c.unreadCount) }) : null));
      return el("li", null, a);
    }

    function renderConvs() {
      const items = Array.from(convs.values()).sort((a, b) => (a.lastMessageUtc < b.lastMessageUtc ? 1 : a.lastMessageUtc > b.lastMessageUtc ? -1 : b.id - a.id));
      list.replaceChildren(...items.map(convRow));
      $("#mc-list-empty").hidden = items.length > 0;
      say($("#mc-list-status"), "");
      $("#mc-list-more").hidden = convs.size >= convTotal;
    }

    async function loadConvs(page) {
      const r = await MTC.api("/api/messages/conversations?page=" + page);
      if (!r.ok) { if (convs.size === 0) { say($("#mc-list-error-text"), "We couldn't load your conversations. " + failText(r)); $("#mc-list-error").hidden = false; say($("#mc-list-status"), ""); } return; }
      $("#mc-list-error").hidden = true;
      r.data.items.forEach((c) => convs.set(c.id, c));
      convTotal = r.data.total; convSize = r.data.pageSize;
      renderConvs();
      updateNavBadge();
    }

    /* ---------------- left: the members I follow */
    function contactRow(c) {
      const active = !!sel && sel.userName && sel.userName.toLowerCase() === c.userName.toLowerCase();
      let action;
      if (c.conversationId) action = el("button", { class: "btn btn-sm", type: "button", text: "Open", "data-conv": c.conversationId, "aria-label": "Open the conversation with " + c.displayName });
      else if (c.canMessage) action = el("button", { class: "btn btn-sm btn-primary", type: "button", text: "Message", "data-new": c.userName, "data-name": c.displayName, "aria-label": "Message " + c.displayName });
      else action = null;
      return el("li", null, el("div", { class: "mc-item mc-contact" + (active ? " is-active" : "") },
        el("span", { class: "avatar", "aria-hidden": "true", text: initials(c.displayName) }),
        el("span", { class: "mc-item-main" },
          el("span", { class: "mc-item-name" }, el("a", { href: "/u/" + encodeURIComponent(c.userName), text: c.displayName }), c.isFictional ? el("span", { class: "tag-sample", text: "Fictional" }) : null),
          el("span", { class: "mc-item-preview", text: c.isFictional && !c.conversationId ? "Fictional character, can't be messaged" : "@" + c.userName })),
        action));
    }

    function renderContacts() {
      contactsList.replaceChildren(...contacts.map(contactRow));
      $("#mc-contacts-empty").hidden = contactsTotal !== 0;
      const note = $("#mc-contacts-note");
      note.hidden = viewerCanStart || contacts.length === 0;
      if (!note.hidden) say(note, "To start a new conversation, make your profile public in your profile settings.");
      $("#mc-contacts-more").hidden = contacts.length >= contactsTotal;
    }

    async function loadContacts(page) {
      const r = await MTC.api("/api/messages/contacts?page=" + page);
      const note = $("#mc-contacts-note");
      if (!r.ok) { say(note, "We couldn't load the members you follow. " + failText(r)); note.hidden = false; return; }
      const d = r.data;
      viewerCanStart = d.viewerCanStart; contactsTotal = d.total; contactsSize = d.pageSize;
      if (page === 1) contacts = d.items.concat(contacts.slice(d.items.length)); else contacts = contacts.concat(d.items);
      renderContacts();
    }

    async function loadBlocked() {
      const r = await MTC.api("/api/blocks");
      const box = $("#mc-blocked"), ul = $("#mc-blocked-list");
      if (!r.ok || !r.data.items.length) { box.hidden = true; return; }
      box.hidden = false;
      ul.replaceChildren(...r.data.items.map((b) => {
        const btn = el("button", { class: "btn btn-sm", type: "button", text: "Unblock", "aria-label": "Unblock " + b.displayName });
        btn.addEventListener("click", async () => {
          btn.disabled = true;
          const res = await MTC.api("/api/blocks/" + encodeURIComponent(b.userName), { method: "DELETE" });
          if (res.ok) { MTC.toast("Unblocked " + b.displayName + "."); loadBlocked(); loadContacts(1); if (sel && sel.userName === b.userName && sel.kind === "conv") loadLatest(false); }
          else { MTC.toast(failText(res)); btn.disabled = false; }
        });
        return el("li", null, el("div", { class: "mc-item" }, el("span", { class: "avatar", "aria-hidden": "true", text: initials(b.displayName) }),
          el("span", { class: "mc-item-main" }, el("span", { class: "mc-item-name" }, el("b", { text: b.displayName })), el("span", { class: "mc-item-preview", text: "@" + b.userName })), btn));
      }));
    }

    /* ---------------- right: the open conversation */
    function paintHeader(userName, displayName, linkable) {
      say($("#mc-avatar"), initials(displayName));
      const t = $("#mc-title");
      say(t, displayName || userName);
      if (linkable && userName) t.setAttribute("href", "/u/" + encodeURIComponent(userName)); else t.removeAttribute("href");
      say($("#mc-sub"), userName ? "@" + userName : "");
    }

    function resetPane() {
      messages = new Map(); pending = []; nextBefore = null; otherRead = null; canSend = true; iBlocked = false; loaded = false; lastMarked = 0; loadSeq++;
      thread.replaceChildren();
      for (const id of ["mc-thread-empty", "mc-error", "mc-ineligible", "mc-unavailable", "mc-blocked-note", "mc-older"]) $("#" + id).hidden = true;
      form.hidden = false; blockBtn.hidden = true; body.value = ""; sizeBody(); counter(); say($("#mc-body-err"), ""); say($("#mc-status"), "");
    }

    function showPane() { pane.hidden = false; placeholder.hidden = true; }
    function showNone() {
      sel = null; resetPane(); pane.hidden = true; placeholder.hidden = false; setView("list"); renderConvs(); renderContacts();
    }

    function applyState(d) {
      otherRead = d.otherLastReadMessageId;
      canSend = d.canSend; iBlocked = d.youBlockedThem;
      $("#mc-unavailable").hidden = canSend || iBlocked;
      $("#mc-blocked-note").hidden = !iBlocked;
      form.hidden = !canSend;
      blockBtn.hidden = false;
      say(blockBtn, iBlocked ? "Unblock" : "Block"); blockBtn.setAttribute("aria-pressed", String(iBlocked));
    }

    function bubble(m) {
      const mine = m.fromMe;
      const foot = el("div", { class: "mc-foot" }, el("time", { class: "small muted", datetime: m.sentUtc, text: fmtTime(m.sentUtc), title: fmt(m.sentUtc) }));
      if (mine && !m.isDeleted && m._status) foot.append(el("span", { class: "small muted mc-state", text: m._status }));
      if (!m.isDeleted) foot.append(el("button", { class: "mc-act", type: "button", text: mine ? "Unsend" : "Report", "data-act": mine ? "unsend" : "report", "data-id": m.id,
        "aria-label": (mine ? "Unsend" : "Report") + " the message from " + fmt(m.sentUtc) }));
      const text = m.isDeleted ? el("p", { class: "mc-text mc-unsent", text: mine ? "You unsent this message." : "This message was unsent." }) : el("p", { class: "mc-text", text: m.body });
      return el("li", { class: "mc-msg " + (mine ? "from-me" : "from-them"), "data-id": m.id }, el("div", { class: "mc-bubble" }, text, foot));
    }

    function pendingBubble(p) {
      const foot = el("div", { class: "mc-foot" });
      if (p.state === "sending") foot.append(el("span", { class: "small muted mc-state", text: "Sending…" }));
      else {
        foot.append(el("span", { class: "small mc-state mc-failed", text: "Not sent. " + (p.error || "") }));
        foot.append(el("button", { class: "mc-act", type: "button", text: "Retry", "data-retry": p.token }));
        foot.append(el("button", { class: "mc-act", type: "button", text: "Discard", "data-discard": p.token }));
      }
      return el("li", { class: "mc-msg from-me is-pending" + (p.state === "failed" ? " is-failed" : "") }, el("div", { class: "mc-bubble" }, el("p", { class: "mc-text", text: p.body }), foot));
    }

    function renderThread(keepPos) {
      const all = Array.from(messages.values()).sort((a, b) => a.id - b.id);
      const lastMine = [...all].reverse().find((m) => m.fromMe && !m.isDeleted);
      all.forEach((m) => { m._status = lastMine && m.id === lastMine.id ? (otherRead != null && otherRead >= m.id ? "Seen" : "Sent") : ""; });
      const wasBottom = stick(), prevHeight = scroller.scrollHeight, prevTop = scroller.scrollTop;
      const nodes = []; let lastDay = null;
      all.forEach((m) => { const k = dayKey(m.sentUtc); if (k !== lastDay) { nodes.push(el("li", { class: "mc-day", role: "separator" }, el("span", { text: fmtDay(m.sentUtc) }))); lastDay = k; } nodes.push(bubble(m)); });
      pending.forEach((p) => nodes.push(pendingBubble(p)));
      thread.replaceChildren(...nodes);
      $("#mc-older").hidden = nextBefore == null;
      $("#mc-thread-empty").hidden = !(loaded && all.length === 0 && pending.length === 0);
      if (keepPos) scroller.scrollTop = prevTop + (scroller.scrollHeight - prevHeight); else if (wasBottom) toBottom();
    }

    const merge = (items) => items.forEach((m) => messages.set(m.id, m));

    async function loadLatest(initial) {
      if (!sel || sel.kind !== "conv") return false;
      const mine = sel, seq = loadSeq;
      const r = await MTC.api(`/api/messages/conversations/${mine.id}/messages?limit=${pageSize}`);
      if (seq !== loadSeq || sel !== mine) return false;                 // the member opened something else meanwhile
      if (!r.ok) {
        if (initial) { say($("#mc-error-text"), failText(r)); $("#mc-error").hidden = false; say($("#mc-status"), ""); }
        return false;
      }
      $("#mc-error").hidden = true;
      const first = !loaded, known = messages.size;
      merge(r.data.items);
      if (!first && messages.size !== known) loadConvs(1);               // something new arrived: bring the left-hand preview up to date
      if (first) nextBefore = r.data.nextBefore;
      paintHeader(r.data.other.userName, r.data.other.displayName, r.data.other.profileAvailable);
      mine.userName = r.data.other.userName; mine.displayName = r.data.other.displayName;
      applyState(r.data); loaded = true;
      renderThread(false);
      if (first) { toBottom(); say($("#mc-status"), ""); }
      markRead();
      return true;
    }

    async function markRead() {
      if (document.hidden || !sel || sel.kind !== "conv") return;
      const incoming = Array.from(messages.values()).filter((m) => !m.fromMe).map((m) => m.id);
      const top = incoming.length ? Math.max(...incoming) : 0;
      if (top > lastMarked) {
        lastMarked = top;
        const r = await MTC.api(`/api/messages/conversations/${sel.id}/read`, { method: "POST", body: { upToMessageId: top } });
        if (r.ok) { const c = convs.get(sel.id); if (c) { c.unreadCount = 0; renderConvs(); } updateNavBadge(); }
      }
    }

    async function openConversation(id, how) {
      const known = convs.get(id);
      sel = { kind: "conv", id, userName: known ? known.other.userName : "", displayName: known ? known.other.displayName : "" };
      resetPane(); showPane(); setView("chat");
      paintHeader(sel.userName, sel.displayName, !!sel.userName);
      if (how === "push") history.pushState({ conv: id }, "", "/Messages/" + id); else if (how === "replace") history.replaceState({ conv: id }, "", "/Messages/" + id);
      renderConvs(); renderContacts();
      say($("#mc-status"), "Loading messages…");
      const ok = await loadLatest(true);
      if (ok && canSend) body.focus({ preventScroll: true });
    }

    function openNew(userName, displayName, how) {
      sel = { kind: "new", userName, displayName: displayName || userName };
      resetPane(); showPane(); setView("chat");
      paintHeader(userName, sel.displayName, true);
      loaded = true; $("#mc-thread-empty").hidden = false;
      say($("#mc-sub"), "@" + userName + " · your first message starts the conversation");
      if (how === "push") history.pushState({ nu: userName }, "", "/Messages/New/" + encodeURIComponent(userName));
      else if (how === "replace") history.replaceState({ nu: userName }, "", "/Messages/New/" + encodeURIComponent(userName));
      renderConvs(); renderContacts();
      body.focus({ preventScroll: true });
    }

    function showIneligible(status) {
      sel = { kind: "none" }; resetPane(); showPane(); setView("chat"); paintHeader("", "New message", false);
      form.hidden = true; $("#mc-thread-empty").hidden = true; $("#mc-ineligible").hidden = false;
      const link = $("#mc-ineligible-link");
      if (status === "self") { say($("#mc-ineligible-title"), "That's you"); say($("#mc-ineligible-text"), "You can't message yourself."); link.hidden = true; }
      else { say($("#mc-ineligible-title"), "Make your profile public first"); say($("#mc-ineligible-text"), "To keep messaging between members who chose to be visible, you can start conversations once your own profile is public."); link.hidden = false; }
    }

    /* ---------------- sending: optimistic, with a client token so a retry can never create a duplicate ---------------- */
    async function send(p) {
      const mine = sel;
      p.state = "sending"; renderThread(false); toBottom();
      const r = mine.kind === "new"
        ? await MTC.api("/api/messages/conversations", { method: "POST", body: { userName: mine.userName, body: p.body, clientToken: p.token } })
        : await MTC.api(`/api/messages/conversations/${mine.id}/messages`, { method: "POST", body: { body: p.body, clientToken: p.token } });
      if (sel !== mine) { if (r.ok) loadConvs(1); return; }               // the member moved on; the message itself was sent
      if (r.ok) {
        pending = pending.filter((x) => x !== p);
        messages.set(r.data.message.id, r.data.message);
        if (mine.kind === "new") {                                         // the first message created the conversation: continue in it
          mine.kind = "conv"; mine.id = r.data.conversation.id; loaded = true;
          history.replaceState({ conv: mine.id }, "", "/Messages/" + mine.id);
          blockBtn.hidden = false; say($("#mc-sub"), "@" + mine.userName);
          convs.set(r.data.conversation.id, r.data.conversation); renderConvs(); loadContacts(1);
          loadLatest(false);
        } else { const c = convs.get(mine.id); if (c) { c.lastPreview = "You: " + p.body.replace(/\s+/g, " ").slice(0, 80); c.lastMessageUtc = r.data.message.sentUtc; renderConvs(); } }
        renderThread(false); toBottom(); say($("#mc-status"), "");
        return;
      }
      if (r.status === 400) {                                              // not retryable as is: give the text back to edit
        pending = pending.filter((x) => x !== p);
        body.value = p.body; sizeBody(); counter();
        say($("#mc-body-err"), (r.data && r.data.errors && (r.data.errors.body || r.data.errors.clientToken)) || r.error);
        body.setAttribute("aria-invalid", "true"); renderThread(false); body.focus();
        return;
      }
      if (r.status === 403 || r.status === 404) { pending = pending.filter((x) => x !== p); body.value = p.body; sizeBody(); counter(); if (mine.kind === "conv") loadLatest(false); MTC.toast(failText(r)); renderThread(false); return; }
      p.state = "failed"; p.error = failText(r); renderThread(false);
      say($("#mc-status"), "Your message was not sent.");
    }

    function counter() { say($("#mc-count"), String(body.value.length)); }
    function sizeBody() { body.style.height = "auto"; const h = body.scrollHeight; body.style.height = h > 0 ? Math.min(h, 150) + "px" : ""; }   // hidden (height 0): leave it to the stylesheet
    body.addEventListener("input", () => { counter(); sizeBody(); say($("#mc-body-err"), ""); body.removeAttribute("aria-invalid"); });
    body.addEventListener("keydown", (e) => { if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); form.requestSubmit(); } });
    form.addEventListener("submit", (e) => {
      e.preventDefault();
      if (!sel || (sel.kind !== "conv" && sel.kind !== "new")) return;
      const text = body.value.trim();
      if (!text) { say($("#mc-body-err"), "Write a message first."); body.setAttribute("aria-invalid", "true"); body.focus(); return; }
      if (text.length > max) { say($("#mc-body-err"), `A message can be at most ${max} characters.`); body.setAttribute("aria-invalid", "true"); return; }
      const p = { token: token(), body: text, state: "sending" };
      pending.push(p); body.value = ""; sizeBody(); counter(); send(p);
    });

    /* ---------------- actions inside the thread (event delegation) ---------------- */
    thread.addEventListener("click", async (e) => {
      const btn = e.target.closest("button"); if (!btn) return;
      if (btn.dataset.retry) { const p = pending.find((x) => x.token === btn.dataset.retry); if (p) send(p); return; }
      if (btn.dataset.discard) { pending = pending.filter((x) => x.token !== btn.dataset.discard); renderThread(false); return; }
      const mid = btn.dataset.id, mine = sel;
      if (!mine || mine.kind !== "conv") return;
      if (btn.dataset.act === "unsend") {
        if (!(await confirmDialog("Unsend this message? It will be removed for both of you.", "Unsend"))) return;
        btn.disabled = true;
        const r = await MTC.api(`/api/messages/conversations/${mine.id}/messages/${mid}`, { method: "DELETE" });
        if (r.ok) { const m = messages.get(+mid); if (m) { m.body = ""; m.isDeleted = true; } renderThread(false); say($("#mc-status"), "Message unsent."); loadConvs(1); }
        else { MTC.toast(failText(r)); btn.disabled = false; }
      } else if (btn.dataset.act === "report") {
        reportId = mid; say($("#msg-report-err"), ""); $("#msg-report-note").value = "";
        typeof dlg.showModal === "function" ? dlg.showModal() : dlg.setAttribute("open", "");
        $("#msg-report-reason").focus();
      }
    });

    $("#msg-report-cancel").addEventListener("click", () => dlg.close());
    $("#msg-report-form").addEventListener("submit", async (e) => {
      e.preventDefault();
      if (!sel || sel.kind !== "conv") return;
      const r = await MTC.api(`/api/messages/conversations/${sel.id}/messages/${reportId}/report`, {
        method: "POST", body: { reason: $("#msg-report-reason").value, note: $("#msg-report-note").value } });
      if (r.ok) { dlg.close(); MTC.toast(r.data.alreadyReported ? "You already reported this message." : "Thanks. The message was reported to the moderators."); }
      else say($("#msg-report-err"), (r.data && r.data.errors && Object.values(r.data.errors)[0]) || failText(r));
    });

    blockBtn.addEventListener("click", async () => {
      if (!sel || sel.kind !== "conv") return;
      if (!iBlocked && !(await confirmDialog("Block this member? They won't be able to send you messages and won't be told.", "Block"))) return;
      blockBtn.disabled = true;
      const r = await MTC.api("/api/blocks/" + encodeURIComponent(sel.userName), { method: iBlocked ? "DELETE" : "POST" });
      blockBtn.disabled = false;
      if (!r.ok) { MTC.toast(failText(r)); return; }
      MTC.toast(r.data.isBlocked ? "Member blocked." : "Member unblocked.");
      loadLatest(false); loadBlocked(); loadContacts(1);
    });

    $("#mc-older").addEventListener("click", async (e) => {
      const btn = e.currentTarget; btn.disabled = true;
      const r = await MTC.api(`/api/messages/conversations/${sel.id}/messages?limit=${pageSize}&before=${nextBefore}`);
      btn.disabled = false;
      if (!r.ok) { MTC.toast(failText(r)); return; }
      merge(r.data.items); nextBefore = r.data.nextBefore; renderThread(true);
    });
    $("#mc-retry").addEventListener("click", () => { $("#mc-error").hidden = true; say($("#mc-status"), "Loading messages…"); loadLatest(true); });

    /* ---------------- left-hand clicks, mobile back button, history ---------------- */
    list.addEventListener("click", (e) => {
      const a = e.target.closest("a[data-conv]");
      if (!a || e.metaKey || e.ctrlKey || e.shiftKey || e.button !== 0) return;
      e.preventDefault(); openConversation(+a.dataset.conv, "push");
    });
    contactsList.addEventListener("click", (e) => {
      const b = e.target.closest("button"); if (!b) return;
      if (b.dataset.conv) openConversation(+b.dataset.conv, "push");
      else if (b.dataset.new) openNew(b.dataset.new, b.dataset.name, "push");
    });
    $("#mc-back").addEventListener("click", () => { history.pushState({}, "", "/Messages"); showNone(); });
    $("#mc-list-retry").addEventListener("click", () => loadConvs(1));
    $("#mc-list-more").addEventListener("click", () => { convPage = Math.floor(convs.size / convSize) + 1; loadConvs(convPage); });
    $("#mc-contacts-more").addEventListener("click", () => { contactsPage = Math.floor(contacts.length / contactsSize) + 1; loadContacts(contactsPage); });

    window.addEventListener("popstate", () => {
      const m = location.pathname.match(/^\/Messages\/(\d+)$/i), n = location.pathname.match(/^\/Messages\/New\/([^/]+)$/i);
      if (m) openConversation(+m[1], null);
      else if (n) { const u = decodeURIComponent(n[1]); const c = contacts.find((x) => x.userName.toLowerCase() === u.toLowerCase()); openNew(u, c ? c.displayName : u, null); }
      else showNone();
    });

    /* ---------------- keep everything fresh while the tab is visible ---------------- */
    setInterval(() => { if (!document.hidden && loaded && sel && sel.kind === "conv") loadLatest(false); }, 8000);
    setInterval(() => { if (!document.hidden) { loadConvs(1); loadContacts(1); } }, 20000);
    document.addEventListener("visibilitychange", () => { if (!document.hidden) { loadConvs(1); if (loaded && sel && sel.kind === "conv") loadLatest(false); } });

    /* ---------------- start ---------------- */
    counter();
    const startId = root.dataset.conversationId, newStatus = root.dataset.newStatus;
    (async () => {
      const lists = Promise.all([loadConvs(1), loadContacts(1), loadBlocked()]);
      if (startId) await openConversation(+startId, "replace");
      else if (newStatus === "ready") openNew(root.dataset.newUser, root.dataset.newName, "replace");
      else if (newStatus) showIneligible(newStatus);
      else showNone();
      await lists;
      renderConvs(); renderContacts();
    })();
  }

  /* ------------------------------------------------------------------ profile controls (the Message / Block buttons on a public profile) */
  function initProfileActions(box) {
    const user = box.dataset.user, btn = $("#msg-profile-block", box), st = $("[data-msg-status]", box);
    if (!btn) return;
    let blocked = false;
    const paint = () => { btn.textContent = blocked ? "Unblock" : "Block"; btn.setAttribute("aria-pressed", String(blocked)); };
    MTC.api("/api/blocks").then((r) => {
      if (r.ok) { blocked = r.data.items.some((b) => b.userName.toLowerCase() === user.toLowerCase()); paint(); }
    });
    btn.addEventListener("click", async () => {
      if (!blocked && !(await confirmDialog("Block this member? They won't be able to message you and won't be told.", "Block"))) return;
      btn.disabled = true;
      const r = await MTC.api("/api/blocks/" + encodeURIComponent(user), { method: blocked ? "DELETE" : "POST" });
      btn.disabled = false;
      if (r.ok) { blocked = r.data.isBlocked; paint(); say(st, blocked ? "Member blocked." : "Member unblocked."); }
      else say(st, failText(r));
    });
  }

  document.addEventListener("DOMContentLoaded", () => {
    const chat = $("#mc");
    if (chat) initChat(chat);
    // The profile partial loads this file with "defer", so it runs before DOMContentLoaded and this handler still fires once.
    document.querySelectorAll("[data-msg-actions]").forEach(initProfileActions);
  });
})();
