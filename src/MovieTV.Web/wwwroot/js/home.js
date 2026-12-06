/* Home page rails: popular films and popular TV series, loaded from the same browse API as the Browse page. */
(function () {
  "use strict";
  const MTC = window.MTC, C = MTC.catalog;
  document.querySelectorAll("[data-rail]").forEach(async (rail) => {
    const grid = rail.querySelector(".pgrid"), status = rail.querySelector(".rail-status");
    grid.innerHTML = C.skeletons(6);
    const res = await C.browse({ type: rail.dataset.rail, sort: "popular" });
    if (!res.ok) { grid.innerHTML = ""; status.textContent = "Couldn't load titles right now."; status.hidden = false; return; }
    if (!res.data.items.length) { grid.innerHTML = ""; status.textContent = "No titles to show."; status.hidden = false; return; }
    grid.innerHTML = res.data.items.slice(0, 6).map(C.card).join("");
    if (res.data.source === "sample") { status.textContent = "Sample data (no TMDB token configured)."; status.hidden = false; }
    C.bindImageFallback(grid);
    document.dispatchEvent(new CustomEvent("mtc:cards", { detail: { root: grid } }));
  });
})();
