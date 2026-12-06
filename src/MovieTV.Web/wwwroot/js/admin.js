/* Moderation page: list reviews, remove one with an optional reason. The server checks the Admin role on every call. */
(function () {
  "use strict";
  const MTC = window.MTC, esc = MTC.esc;
  const list = document.getElementById("admin-list"); if (!list) return;
  const $ = (s) => document.querySelector(s);
  let status = "active", page = 1, data = null;

  const fmt = (iso) => new Date(iso).toLocaleString("en-GB", { day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" });
  const fmtStars = (v) => String(+v.toFixed(1));

  function show(state) { // loading | list | empty | error
    $("#admin-region").setAttribute("aria-busy", String(state === "loading"));
    $("#admin-empty").hidden = state !== "empty";
    $("#admin-error").hidden = state !== "error";
    list.hidden = state !== "list";
  }

  function item(r) {
    const a = r.author;
    const removed = r.isRemoved
      ? `<p class="small muted">Removed ${r.removedUtc ? esc(fmt(r.removedUtc)) : ""} by ${esc(r.removedBy || "an administrator")}${r.removedReason ? " · Reason: " + esc(r.removedReason) : ""}</p>` : "";
    const actions = r.isRemoved ? "" : `<div class="row-actions"><button class="btn btn-sm btn-danger" type="button" data-remove="${r.id}" aria-label="Remove the review of ${esc(r.title)} by ${esc(a.displayName)}">Remove review</button></div>`;
    return `<li class="admin-item${r.isRemoved ? " is-removed" : ""}" data-review="${r.id}">
      <div class="meta-line"><a href="${esc(r.titleUrl)}">${esc(r.title || "Untitled")}</a><span>${r.mediaType === "tv" ? "TV series" : "Film"}</span>
        <span>by ${esc(a.displayName)} (@${esc(a.userName)})</span>${a.isSample ? '<span class="tag-sample">Sample</span>' : ""}
        ${r.rating != null ? `<span aria-label="Rated ${fmtStars(r.rating)} out of 5">★ ${fmtStars(r.rating)}</span>` : ""}<time datetime="${esc(r.createdUtc)}">${esc(fmt(r.createdUtc))}</time></div>
      <p class="text">${esc(r.text)}</p>${removed}${actions}</li>`;
  }

  function render() {
    const c = data;
    const filters = [["active", "Active", c.activeCount], ["removed", "Removed", c.removedCount], ["all", "All", c.activeCount + c.removedCount]];
    $("#admin-filter").innerHTML = filters.map(([k, l, n]) => `<button type="button" class="chip" data-filter="${k}" aria-pressed="${k === status}">${l} <span>${n}</span></button>`).join("");
    $("#admin-count").textContent = `${c.total} review${c.total === 1 ? "" : "s"}`;
    if (!c.items.length) { show("empty"); $("#admin-pager").hidden = true; return; }
    list.innerHTML = c.items.map(item).join(""); show("list");
    const pg = $("#admin-pager");
    pg.hidden = c.totalPages <= 1;
    pg.innerHTML = c.totalPages <= 1 ? "" :
      `<button class="btn btn-sm" type="button" data-page="${c.page - 1}" ${c.page <= 1 ? "disabled" : ""}>← Previous</button><span class="pager-info">Page ${c.page} of ${c.totalPages}</span><button class="btn btn-sm" type="button" data-page="${c.page + 1}" ${c.page >= c.totalPages ? "disabled" : ""}>Next →</button>`;
  }

  async function load() {
    show("loading"); list.hidden = false; list.innerHTML = ""; $("#admin-count").textContent = "Loading…";
    const r = await MTC.api(`/api/admin/reviews?status=${status}&page=${page}`);
    if (!r.ok) { $("#admin-error-text").textContent = r.status === 403 ? "You do not have permission to moderate reviews." : r.error; show("error"); $("#admin-count").textContent = ""; return; }
    data = r.data; render();
  }

  list.addEventListener("click", async (e) => {
    const rm = e.target.closest("[data-remove]");
    if (rm) {
      const li = rm.closest(".admin-item");
      rm.closest(".row-actions").hidden = true;
      li.insertAdjacentHTML("beforeend", `<form class="remove-form" novalidate><label for="why-${rm.dataset.remove}">Reason (optional, shown to the author)</label>
        <input class="input" id="why-${rm.dataset.remove}" maxlength="200" placeholder="For example: spam or abusive language">
        <div class="row-actions"><button class="btn btn-sm btn-danger" type="submit">Confirm removal</button><button class="btn btn-sm btn-ghost" type="button" data-cancel>Cancel</button></div></form>`);
      li.querySelector("input").focus();
      return;
    }
    if (e.target.closest("[data-cancel]")) { const li = e.target.closest(".admin-item"); li.querySelector(".remove-form").remove(); li.querySelector(".row-actions").hidden = false; }
  });

  list.addEventListener("submit", async (e) => {
    e.preventDefault();
    const li = e.target.closest(".admin-item"), id = li.dataset.review, btn = e.target.querySelector("[type=submit]");
    btn.disabled = true;
    const res = await MTC.api(`/api/admin/reviews/${id}/remove`, { method: "POST", body: { reason: e.target.querySelector("input").value.trim() } });
    if (!res.ok) { btn.disabled = false; MTC.toast(res.error); return; }
    MTC.toast("Review removed.");
    await load();
  });

  $("#admin-filter").addEventListener("click", (e) => { const b = e.target.closest("[data-filter]"); if (b) { status = b.dataset.filter; page = 1; load(); } });
  $("#admin-pager").addEventListener("click", (e) => { const b = e.target.closest("[data-page]"); if (b && !b.disabled) { page = +b.dataset.page; load(); } });
  $("#admin-retry").addEventListener("click", load);
  load();
})();
