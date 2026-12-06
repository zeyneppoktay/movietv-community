/* Message-report review (administrators). Shows only the report snapshot the server returns: reporter, reported member, reason,
   the one reported message and its status. The server checks the Admin role on every call; text goes in with textContent only. */
(function () {
  "use strict";
  const MTC = window.MTC;
  const root = document.getElementById("mr-root");
  if (!MTC || !root) return;
  const $ = (s) => document.querySelector(s);
  const list = $("#mr-list");
  let status = "open", page = 1;

  function el(tag, props, ...kids) {
    const n = document.createElement(tag);
    for (const [k, v] of Object.entries(props || {})) {
      if (v == null || v === false) continue;
      if (k === "class") n.className = v; else if (k === "text") n.textContent = v; else n.setAttribute(k, v === true ? "" : v);
    }
    for (const c of kids) if (c) n.append(c);
    return n;
  }
  const fmt = (iso) => new Date(iso).toLocaleString("en-GB", { day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" });

  function show(state) {
    $("#mr-region").setAttribute("aria-busy", String(state === "loading"));
    $("#mr-empty").hidden = state !== "empty";
    $("#mr-error").hidden = state !== "error";
    list.hidden = state !== "list";
  }

  function item(r) {
    const head = el("div", { class: "meta-line" },
      el("b", { text: r.reason }),
      el("span", { text: "reported by @" + r.reporterUserName }),
      el("span", { text: "about @" + r.reportedUserName }),
      el("time", { datetime: r.reportedUtc, text: fmt(r.reportedUtc) }),
      el("span", { class: "badge st-" + (r.status === "open" ? "open" : r.status === "actioned" ? "removed" : "dismissed"), text: r.status }));
    const li = el("li", { class: "admin-item mr-item", "data-report": r.id }, head,
      el("blockquote", { class: "mr-snapshot" }, el("p", { text: r.snapshotBody }), el("p", { class: "small muted", text: "Message sent " + fmt(r.snapshotSentUtc) })));
    if (r.note) li.append(el("p", { class: "small", text: "Reporter's note: " + r.note }));
    if (r.status !== "open") {
      li.append(el("p", { class: "small muted", text: `Resolved ${r.reviewedUtc ? fmt(r.reviewedUtc) : ""} by ${r.reviewedBy || "an administrator"}${r.resolutionNote ? " · " + r.resolutionNote : ""}` }));
      return li;
    }
    const lbl = el("label", { for: "mr-note-" + r.id, text: "Note (optional)" });
    const note = el("input", { class: "input", id: "mr-note-" + r.id, maxlength: "500" });
    const msg = el("p", { class: "field-error", role: "alert" });
    const dismiss = el("button", { class: "btn btn-sm", type: "button", text: "Dismiss report", "data-outcome": "dismissed" });
    const action = el("button", { class: "btn btn-sm btn-danger", type: "button", text: "Mark action taken", "data-outcome": "actioned" });
    for (const b of [dismiss, action]) b.addEventListener("click", async () => {
      dismiss.disabled = action.disabled = true;
      const res = await MTC.api(`/api/admin/message-reports/${r.id}/resolve`, { method: "POST", body: { outcome: b.dataset.outcome, note: note.value } });
      if (res.ok) { MTC.toast("Report updated."); load(); }
      else { msg.textContent = (res.data && res.data.errors && Object.values(res.data.errors)[0]) || res.error; dismiss.disabled = action.disabled = false; }
    });
    li.append(el("div", { class: "field" }, lbl, note), msg, el("div", { class: "row-actions" }, dismiss, action));
    return li;
  }

  function filters() {
    const f = $("#mr-filter");
    f.replaceChildren(...[["open", "Open"], ["dismissed", "Dismissed"], ["actioned", "Action taken"], ["all", "All"]].map(([k, l]) => {
      const b = el("button", { type: "button", class: "chip", "aria-pressed": String(k === status), text: l });
      b.addEventListener("click", () => { status = k; page = 1; load(); });
      return b;
    }));
  }

  async function load() {
    filters(); show("loading"); list.hidden = false; list.replaceChildren(); $("#mr-count").textContent = "Loading…";
    const r = await MTC.api(`/api/admin/message-reports?status=${status}&page=${page}`);
    if (!r.ok) {
      $("#mr-error-text").textContent = r.status === 403 ? "You do not have permission to review reports." : r.error;
      show("error"); $("#mr-count").textContent = ""; return;
    }
    const d = r.data;
    $("#mr-count").textContent = `${d.total} report${d.total === 1 ? "" : "s"}`;
    if (!d.items.length) { show("empty"); $("#mr-pager").hidden = true; return; }
    list.replaceChildren(...d.items.map(item)); show("list");
    const pages = Math.max(1, Math.ceil(d.total / d.pageSize)), pager = $("#mr-pager");
    pager.hidden = pages <= 1; pager.replaceChildren();
    if (pages > 1) {
      const prev = el("button", { class: "btn btn-sm", type: "button", text: "← Previous", disabled: d.page <= 1 });
      const next = el("button", { class: "btn btn-sm", type: "button", text: "Next →", disabled: d.page >= pages });
      prev.addEventListener("click", () => { page = d.page - 1; load(); });
      next.addEventListener("click", () => { page = d.page + 1; load(); });
      pager.append(prev, el("span", { class: "pager-info", text: `Page ${d.page} of ${pages}` }), next);
    }
  }
  $("#mr-retry").addEventListener("click", load);
  load();
})();
