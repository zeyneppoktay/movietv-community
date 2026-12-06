/* Shared catalog helpers: the title card (one template used by Browse, Home and, later, the AI pages),
   generated poster art for titles without a poster image, and the browse API call. */
(function () {
  "use strict";
  const MTC = (window.MTC = window.MTC || {});
  const esc = MTC.esc;
  const C = (MTC.catalog = {});

  C.typeLabel = (t) => (t === "tv" ? "TV series" : "Film");

  // Same look as the original prototype's generated posters: a hue derived from the title, two soft circles.
  C.posterArt = (title) => {
    let h = 0; for (let i = 0; i < title.length; i++) h = (h * 31 + title.charCodeAt(i)) % 360;
    const bg = `linear-gradient(165deg,hsl(${h} 38% 30%),hsl(${(h + 24) % 360} 36% 11%))`;
    const svg = `<svg class="art" viewBox="0 0 200 300" preserveAspectRatio="xMidYMid slice" aria-hidden="true"><circle cx="${60 + (h % 90)}" cy="${90 + (h % 40)}" r="55" fill="hsl(${h} 55% 62%)" opacity=".22"/><circle cx="${140 - (h % 50)}" cy="${150 + (h % 30)}" r="34" fill="hsl(${(h + 24) % 360} 50% 70%)" opacity=".12"/></svg>`;
    return { bg, svg };
  };

  C.poster = (it) => {
    const art = C.posterArt(it.title);
    const img = it.posterUrl ? `<img src="${esc(it.posterUrl)}" alt="Poster of ${esc(it.title)}" loading="lazy" decoding="async">` : "";
    return `<div class="poster" role="img" aria-label="Poster for ${esc(it.title)}" style="background:${art.bg}">${art.svg}${img}` +
      `<span class="p-year">${it.year || ""}</span><span class="p-type">${it.mediaType === "tv" ? "SERIES" : "FILM"}</span>` +
      (img ? "" : `<span class="p-title">${esc(it.title)}</span>`) + `</div>`;
  };

  C.rating = (it) => {
    if (it.rating == null) return `<p class="pcard-rate"><span>Not rated yet</span></p>`;
    const count = it.ratingCount ? ` <span>(${it.ratingCount.toLocaleString("en-US")})</span>` : "";
    const sample = it.isSample ? ` <span class="tag-sample">Sample</span>` : "";
    return `<p class="pcard-rate" aria-label="TMDB rating ${it.rating} out of 10${it.isSample ? " (sample data)" : ""}"><b>★ ${it.rating}</b> <span>TMDB</span>${count}${sample}</p>`;
  };

  C.wlButton = (it) => `<button class="btn btn-sm wl-btn" type="button" data-wl data-type="${esc(it.mediaType)}" data-id="${it.id}" data-title="${esc(it.title)}" aria-pressed="false" aria-label="Add or remove ${esc(it.title)} on your watchlist"><span class="wl-ico" aria-hidden="true">+</span><span class="wl-label">Add to watchlist</span></button>`;

  /* The title card. `extra` is trusted HTML (already escaped by the caller) placed between the rating and the watchlist button,
     used by the AI pages for the match score and explanation. */
  C.cardWith = (it, extra) => {
    const meta = [it.year, C.typeLabel(it.mediaType), (it.genres || []).slice(0, 2).join(", ")].filter(Boolean).join(" · ");
    return `<article class="pcard" data-id="${it.id}" data-type="${esc(it.mediaType)}">
      <a class="pcard-poster" href="${esc(it.url)}" tabindex="-1" aria-hidden="true">${C.poster(it)}</a>
      <div class="pcard-body"><h3 class="pcard-title"><a href="${esc(it.url)}">${esc(it.title)}</a></h3>
        <p class="meta">${esc(meta)}</p>${C.rating(it)}${extra || ""}${C.wlButton(it)}</div></article>`;
  };
  // One argument only: callers use it as items.map(C.card), which would pass the array index as a second argument.
  C.card = (it) => C.cardWith(it, "");

  C.skeletons = (n) => Array.from({ length: n }, () => `<div class="pcard skeleton-card" aria-hidden="true"><div class="poster skeleton"></div><div class="skeleton line"></div><div class="skeleton line short"></div></div>`).join("");

  // A broken poster image falls back to the generated art (the image is simply removed).
  C.bindImageFallback = (root) => {
    root.addEventListener("error", (e) => {
      const t = e.target;
      if (t && t.tagName === "IMG" && t.closest(".poster")) {
        const p = t.closest(".poster"); t.remove();
        if (!p.querySelector(".p-title")) { const s = document.createElement("span"); s.className = "p-title"; s.textContent = (p.getAttribute("aria-label") || "").replace(/^Poster for /, ""); p.appendChild(s); }
      }
    }, true);
  };

  /** GET /api/titles/browse. params: plain object of q,type,genre,year,rating,sort,page (empty values are skipped). */
  C.browse = (params) => {
    const qs = new URLSearchParams();
    Object.entries(params).forEach(([k, v]) => { if (v !== undefined && v !== null && String(v) !== "") qs.set(k, v); });
    return MTC.api("/api/titles/browse" + (qs.toString() ? "?" + qs : ""));
  };
})();
