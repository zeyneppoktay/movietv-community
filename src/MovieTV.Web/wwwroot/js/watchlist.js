/* Watchlist buttons shared by every page that shows titles (Browse, Home, Title details).
   Markup contract:
     <button data-wl data-type="movie|tv" data-id="603" data-title="Name">   toggles add / remove
     <select data-wl-status data-type data-id>                               status picker, shown only while the title is saved
   Everything goes through /api/watchlist (fetch + JSON). The server decides who owns what. */
(function () {
  "use strict";
  const MTC = window.MTC, WL = (MTC.watchlist = {});
  const authed = () => MTC.isAuthenticated();
  const map = new Map(); // "movie:603" -> { id, status }
  const key = (t, i) => `${t}:${i}`;
  let loading = null;

  WL.statuses = [["planned", "Plan to watch"], ["watching", "Watching"], ["watched", "Completed"]];

  WL.load = () => {
    if (!authed()) return Promise.resolve();
    if (!loading) {
      loading = MTC.api("/api/watchlist/keys").then((r) => {
        if (r.ok) { map.clear(); r.data.forEach((k) => map.set(key(k.mediaType, k.tmdbId), { id: k.id, status: k.status })); }
        return r;
      });
    }
    return loading;
  };

  function paint(b) {
    const on = map.has(key(b.dataset.type, b.dataset.id));
    b.setAttribute("aria-pressed", String(on));
    b.querySelector(".wl-ico").textContent = on ? "✓" : "+";
    b.querySelector(".wl-label").textContent = on ? "In your watchlist" : "Add to watchlist";
    b.title = on ? "Click to remove from your watchlist" : "";
  }
  function paintStatus(s) {
    const e = map.get(key(s.dataset.type, s.dataset.id));
    s.hidden = !e; if (e) s.value = e.status;
  }
  WL.refresh = (root) => {
    (root || document).querySelectorAll("[data-wl]").forEach(paint);
    (root || document).querySelectorAll("[data-wl-status]").forEach(paintStatus);
  };
  const refreshAll = () => WL.refresh(document);

  async function toggle(b) {
    if (!MTC.requireLogin("save titles to your watchlist")) return;
    if (b.dataset.busy) return;
    const type = b.dataset.type, id = b.dataset.id, name = b.dataset.title || "This title", k = key(type, id);
    b.dataset.busy = "1"; b.disabled = true;
    try {
      const existing = map.get(k);
      if (existing) {
        const r = await MTC.api(`/api/watchlist/items/${existing.id}`, { method: "DELETE" });
        if (r.ok || r.status === 404) { map.delete(k); MTC.toast(`Removed “${name}” from your watchlist.`); }
        else MTC.toast(r.error);
      } else {
        const r = await MTC.api("/api/watchlist/items", { method: "POST", body: { tmdbId: parseInt(id, 10), mediaType: type } });
        if (r.ok) { map.set(k, { id: r.data.id, status: r.data.status }); MTC.toast(`Added “${name}” to your watchlist.`); }
        else if (r.status === 409 && r.data && r.data.item) { map.set(k, { id: r.data.item.id, status: r.data.item.status }); MTC.toast(`“${name}” is already on your watchlist.`); }
        else MTC.toast(r.error);
      }
    } finally { b.disabled = false; delete b.dataset.busy; refreshAll(); }
  }

  async function changeStatus(s) {
    const k = key(s.dataset.type, s.dataset.id), e = map.get(k); if (!e) return;
    const previous = e.status; s.disabled = true;
    const r = await MTC.api(`/api/watchlist/items/${e.id}`, { method: "PUT", body: { status: s.value } });
    s.disabled = false;
    if (r.ok) { e.status = r.data.status; MTC.toast(`Status set to “${r.data.statusLabel}”.`); }
    else { s.value = previous; MTC.toast(r.error); }
  }

  document.addEventListener("click", (e) => { const b = e.target.closest("[data-wl]"); if (b) { e.preventDefault(); toggle(b); } });
  document.addEventListener("change", (e) => { const s = e.target.closest("[data-wl-status]"); if (s) changeStatus(s); });
  // Pages that render cards later (Browse, Home) announce them with this event.
  document.addEventListener("mtc:cards", (e) => { WL.load().then(() => WL.refresh((e.detail && e.detail.root) || document)); });
  document.addEventListener("DOMContentLoaded", () => { WL.load().then(refreshAll); });
})();
