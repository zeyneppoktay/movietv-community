/* Title page: community rating, "your rating" stars, and reviews (create / edit / delete your own).
   All data goes through /api/community (fetch + JSON). The server enforces validation, ownership and login. */
(function () {
  "use strict";
  const MTC = window.MTC, esc = MTC.esc;
  const sec = document.getElementById("reviews"); if (!sec) return;
  const $ = (s) => document.querySelector(s);
  const type = sec.dataset.type, id = sec.dataset.id, name = sec.dataset.title;
  const base = `/api/community/${type}/${id}`;
  const MIN = 20, MAX = 1000;
  const authed = () => MTC.isAuthenticated();
  const fmtStars = (v) => String(+v.toFixed(1));

  const list = $("#review-list"), form = $("#review-form"), ta = $("#review-text"), err = $("#review-error"),
    submit = $("#review-submit"), cancel = $("#review-cancel"), more = $("#reviews-more");
  let page = 1, totalPages = 0, mine = null, editing = false, busy = false;

  // ---------- stats (community rating only; the TMDB score is rendered by the server and never touched here) ----------
  function renderStats(c, myRating) {
    $("#stat-avg").textContent = c.average == null ? "–" : c.average.toFixed(1);
    $("#stat-big").setAttribute("aria-label", c.average == null ? "No community rating yet" : `Community rating ${c.average.toFixed(1)} out of 5`);
    $("#stat-count").textContent = c.count;
    $("#stat-count-label").textContent = c.count === 1 ? "member rating" : "member ratings";
    // Sample (fictional) members' ratings are shown separately and are never part of the average above.
    $("#stat-sample").hidden = !c.sampleCount; $("#stat-sample-n").textContent = c.sampleCount;
    $("#stat-sample-label").textContent = c.sampleCount === 1 ? "rating" : "ratings";
    $("#stat-sample-avg").textContent = c.sampleAverage == null ? "" : c.sampleAverage.toFixed(1);
    $("#stat-you").textContent = !authed() ? "Log in to rate this title." : myRating != null ? `Your rating: ★ ${fmtStars(myRating)}` : "You haven't rated this title yet.";
  }

  // ---------- half-star input ----------
  const stars = Array.from(document.querySelectorAll(".star"));
  function paintStars(v) {
    stars.forEach((el, i) => { const n = i + 1; el.classList.toggle("full", v != null && v >= n); el.classList.toggle("half", v != null && v >= n - 0.5 && v < n); });
    document.querySelectorAll("#rating-group input").forEach((r) => { r.checked = v != null && parseFloat(r.value) === v; });
    $("#rating-clear").hidden = v == null;
    $("#rating-status").textContent = v == null ? "Not rated" : `${fmtStars(v)} out of 5`;
  }

  document.querySelectorAll("#rating-group input").forEach((r) => r.addEventListener("change", async () => {
    if (!MTC.requireLogin("rate titles")) { paintStars(mine ? mine.rating : null); return; }
    const v = parseFloat(r.value), before = mine ? mine.rating : null;
    paintStars(v);
    const res = await MTC.api(`${base}/rating`, { method: "PUT", body: { stars: v } });
    if (!res.ok) { paintStars(before); MTC.toast(res.error); return; }
    MTC.toast(`Rating saved: ★ ${fmtStars(v)} for “${name}”.`);
    await load(true);
  }));
  $("#rating-clear").addEventListener("click", async () => {
    const res = await MTC.api(`${base}/rating`, { method: "DELETE" });
    if (!res.ok && res.status !== 404) { MTC.toast(res.error); return; }
    MTC.toast("Your rating was removed.");
    await load(true);
  });

  // ---------- reviews ----------
  const hue = (s) => { let h = 0; for (let i = 0; i < s.length; i++) h = (h * 31 + s.charCodeAt(i)) % 360; return h; };
  const initials = (n) => n.split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0].toUpperCase()).join("");
  const avatar = (n, u) => { const h = hue(u); return `<span class="avatar sm" style="background:linear-gradient(135deg,hsl(${h} 42% 38%),hsl(${(h + 40) % 360} 38% 24%))" role="img" aria-label="Avatar of ${esc(n)}">${esc(initials(n))}</span>`; };
  const fmtDate = (iso) => new Date(iso).toLocaleDateString("en-GB", { day: "numeric", month: "short", year: "numeric" });

  function reviewHTML(r) {
    const a = r.author;
    return `<li class="review" data-review="${r.id}">${avatar(a.displayName, a.userName)}<div><div class="review-head"><span class="review-author">${esc(a.displayName)}</span>` +
      `${a.isSample ? '<span class="tag-sample" title="Fictional sample member">Sample</span>' : ""}` +
      `${r.rating != null ? `<span class="review-rate" aria-label="Rated ${fmtStars(r.rating)} out of 5">★ ${fmtStars(r.rating)}</span>` : ""}` +
      `<time datetime="${esc(r.createdUtc)}">${esc(fmtDate(r.createdUtc))}</time></div><p>${esc(r.text)}</p></div></li>`;
  }

  // Invented demonstration content: no account behind it, always tagged, kept in its own list below the members' reviews.
  function sampleHTML(r) {
    return `<li class="review">${avatar(r.userName, r.userName)}<div><div class="review-head"><span class="review-author">${esc(r.userName)}</span>` +
      `<span class="tag-sample" title="Invented sample content">Sample / Demo</span>` +
      `${r.rating != null ? `<span class="review-rate" aria-label="Rated ${fmtStars(r.rating)} out of 5">★ ${fmtStars(r.rating)}</span>` : ""}` +
      `<time datetime="${esc(r.createdUtc)}">${esc(fmtDate(r.createdUtc))}</time></div>${r.text ? `<p>${esc(r.text)}</p>` : '<p class="muted small">Rating only.</p>'}</div></li>`;
  }

  function renderSamples(s) {
    $("#sample-reviews").hidden = !s;
    $("#sample-list").innerHTML = s ? s.entries.map(sampleHTML).join("") : "";
    const line = $("#stat-showcase");
    line.hidden = !(s && s.average != null);
    if (!line.hidden) line.textContent = `Sample / Demo rating: ${s.average.toFixed(1)} / 5 from ${s.ratingCount} invented ${s.ratingCount === 1 ? "entry" : "entries"} (not counted above)`;
    $("#no-reviews").textContent = s ? `No reviews from members yet. Be the first to review ${name}.` : `No reviews yet. Be the first to review ${name}.`;
  }

  function myReviewHTML(m) {
    const rating = mine && mine.rating != null ? `<span class="review-rate" aria-label="Your rating ${fmtStars(mine.rating)} out of 5">★ ${fmtStars(mine.rating)}</span>` : "";
    return `<li class="review mine" id="my-review" tabindex="-1" data-review="${m.id}"><span class="avatar sm" aria-hidden="true" style="background:linear-gradient(135deg,hsl(170 42% 32%),hsl(200 38% 22%))">You</span><div>` +
      `<div class="review-head"><span class="review-author">You</span>${rating}<time datetime="${esc(m.createdUtc)}">${esc(fmtDate(m.createdUtc))}</time>${m.updatedUtc ? '<span class="tagline">edited</span>' : ""}</div>` +
      `<p>${esc(m.text)}</p><div class="review-actions"><button class="btn btn-sm" type="button" data-edit>Edit</button><button class="btn btn-sm" type="button" data-del>Delete</button></div></div></li>`;
  }

  const removedHTML = (m) => `<li class="removed-note" role="status">Your review of this title was removed by a moderator${m.removedReason ? ": " + esc(m.removedReason) : "."}</li>`;

  function render(data, append) {
    const m = data.mine && data.mine.review;
    let head = "";
    if (m && m.removed) head = removedHTML(m);
    else if (m) head = myReviewHTML(m);
    const rows = data.reviews.map(reviewHTML).join("");
    list.innerHTML = append ? list.innerHTML + rows : head + rows;

    $("#review-count").textContent = data.reviewCount;
    $("#no-reviews").hidden = data.reviewCount > 0;
    more.hidden = data.page >= data.totalPages;
    // Visitors see the form with a login hint. Members see it only when they have no review yet (or are editing it).
    // A removed review cannot be re-posted or edited.
    const removed = !!(m && m.removed);
    form.hidden = authed() ? (!!m && !editing) || removed : false;
    $("#review-heading").textContent = editing ? "Edit your review" : "Write a review";
    $("#review-login-hint").hidden = authed();
    ta.disabled = !authed(); submit.disabled = !authed();
    submit.textContent = editing ? "Save changes" : "Post review";
    cancel.hidden = !editing;
  }

  async function load(reset) {
    if (reset) { page = 1; }
    $("#reviews-error").hidden = true;
    const res = await MTC.api(`${base}?page=${page}`);
    if (!res.ok) {
      if (!reset && page > 1) page--;
      $("#reviews-error-text").textContent = res.error; $("#reviews-error").hidden = false;
      return;
    }
    const d = res.data;
    totalPages = d.totalPages;
    if (page === 1) { mine = d.mine ? { rating: d.mine.rating, review: d.mine.review } : null; paintStars(mine ? mine.rating : null); renderStats(d.community, mine ? mine.rating : null); }
    if (page === 1) renderSamples(d.samples);
    render(d, page > 1);
  }

  // ---------- review form ----------
  const count = () => { $("#review-chars").textContent = `${ta.value.length} / ${MAX}`; };
  function validate(show) {
    const v = ta.value.trim(); let msg = "";
    if (!v) msg = "Write something about the title before posting.";
    else if (v.length < MIN) msg = `Please write at least ${MIN} characters (${v.length} so far).`;
    else if (v.length > MAX) msg = `Reviews can be at most ${MAX} characters.`;
    err.textContent = msg; ta.setAttribute("aria-invalid", String(!!msg));
    if (msg && show) ta.focus();
    return !msg;
  }
  ta.addEventListener("input", () => { count(); if (err.textContent) validate(false); });

  form.addEventListener("submit", async (e) => {
    e.preventDefault();
    if (!MTC.requireLogin("write reviews")) return;
    if (busy || !validate(true)) return;
    busy = true; submit.disabled = true;
    const wasEditing = editing, reviewId = mine && mine.review ? mine.review.id : null;
    const res = wasEditing
      ? await MTC.api(`/api/community/reviews/${reviewId}`, { method: "PUT", body: { text: ta.value.trim() } })
      : await MTC.api(`${base}/review`, { method: "POST", body: { text: ta.value.trim() } });
    busy = false; submit.disabled = false;
    if (!res.ok) {
      err.textContent = res.error; ta.setAttribute("aria-invalid", "true");
      if (res.status === 409 || res.status === 403) await load(true);   // the server's view is different (already reviewed / removed): resync
      MTC.toast(res.error); return;
    }
    editing = false; ta.value = ""; count(); err.textContent = "";
    MTC.toast(wasEditing ? "Your review was updated." : "Your review was posted.");
    await load(true);
    const el = document.getElementById("my-review"); if (el) el.focus();
  });
  cancel.addEventListener("click", () => { editing = false; ta.value = ""; count(); err.textContent = ""; load(true); });

  list.addEventListener("click", async (e) => {
    const b = e.target.closest("button"); if (!b) return;
    const m = mine && mine.review;
    if (b.hasAttribute("data-edit") && m) { editing = true; await load(true); ta.value = m.text; count(); ta.focus(); }
    else if (b.hasAttribute("data-del")) {
      const box = b.parentElement;
      box.innerHTML = `<span class="small muted">Delete your review?</span><button class="btn btn-sm" type="button" data-del-yes>Yes, delete</button><button class="btn btn-sm btn-ghost" type="button" data-del-no>Keep it</button>`;
      box.querySelector("[data-del-yes]").focus();
    } else if (b.hasAttribute("data-del-no")) { load(true); }
    else if (b.hasAttribute("data-del-yes") && m) {
      b.disabled = true;
      const res = await MTC.api(`/api/community/reviews/${m.id}`, { method: "DELETE" });
      if (!res.ok && res.status !== 404) { b.disabled = false; MTC.toast(res.error); return; }
      editing = false; MTC.toast("Your review was deleted."); await load(true);
    }
  });

  more.addEventListener("click", () => { page++; load(false); });
  $("#reviews-retry").addEventListener("click", () => load(page === 1));

  count();
  load(true);
})();
