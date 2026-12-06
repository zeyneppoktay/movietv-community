/* Friends activity feed. The server decides everything (who is visible, like counts, who can be followed);
   this file only renders what /api/feed returns and sends like / follow clicks. All text goes through textContent. */
(function () {
  "use strict";
  const page = document.getElementById("feed-page");
  if (!page) return;
  const MTC = window.MTC;
  const $ = (id) => document.getElementById(id);
  const list = $("fd-list"), status = $("fd-status"), more = $("fd-more"), moreWrap = $("fd-more-wrap");
  let nextPage = 1, shown = 0, epoch = 0, busyMore = false, dirty = false, lastLoadedAt = 0;
  const seen = new Set();            // activity keys already on the page: an activity is never listed twice

  /* Tell the other open pages (Matches, a profile, another tab) that who I follow has changed. */
  function signalFollowChange() {
    try { const c = new BroadcastChannel("mtc-follow"); c.postMessage("changed"); c.close(); } catch (e) { /* not supported: the storage signal still works */ }
    try { localStorage.setItem("mtc-follow-changed", String(Date.now())); } catch (e) { /* storage blocked: the feed still refreshes when it is shown again */ }
  }

  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const fmtStars = (v) => String(+Number(v).toFixed(1));
  const fmtTime = (iso) => { const d = new Date(iso); return isNaN(d) ? "" : d.toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" }); };

  function link(href, text) { const a = el("a", null, text); a.href = href; return a; }

  function explain(res) {
    switch (res.status) {
      case 401: return "Please sign in again.";
      case 404: return "That activity is no longer available.";
      case 429: return "You are doing that too quickly. Wait a moment and try again.";
      case 0: return res.error;
      default: return res.status >= 500 ? "Something went wrong on our side. Please try again later." : (res.error || "Could not update. Please try again.");
    }
  }

  function likeButton(a) {
    const btn = el("button", "btn btn-ghost fd-like");
    btn.type = "button";
    let liked = !!a.likedByMe, count = a.likeCount || 0, busy = false;
    const paint = () => { btn.textContent = (liked ? "Liked" : "Like") + " · " + count; btn.setAttribute("aria-pressed", String(liked)); btn.setAttribute("aria-label", (liked ? "Unlike" : "Like") + " this activity, " + count + " likes"); };
    paint();
    btn.addEventListener("click", async () => {
      if (busy) return;
      busy = true; btn.disabled = true;
      const res = await MTC.api("/api/feed/likes/" + encodeURIComponent(a.key), { method: liked ? "DELETE" : "POST" });
      busy = false; btn.disabled = false;
      if (!res.ok || !res.data) { MTC.toast(explain(res)); return; }
      liked = !!res.data.liked; count = Number(res.data.likeCount) || 0;   // what the server says, not a guess
      paint();
    });
    return btn;
  }

  function followButton(a) {
    const btn = el("button", "btn btn-primary fd-follow", "Follow " + (a.targetDisplayName || a.targetUserName));
    btn.type = "button";
    let busy = false;
    btn.addEventListener("click", async () => {
      if (busy) return;
      busy = true; btn.disabled = true;
      const res = await MTC.api("/api/follow/" + encodeURIComponent(a.targetUserName), { method: "POST" });
      if (!res.ok || !res.data) { busy = false; btn.disabled = false; MTC.toast(explain(res)); return; }
      btn.textContent = "Following"; btn.setAttribute("aria-pressed", "true"); btn.disabled = true;
      MTC.toast("You are now following " + (a.targetDisplayName || a.targetUserName) + ". Their activity will appear here.");
      signalFollowChange(); reload();                                   // their existing activity joins the feed straight away
    });
    return btn;
  }

  function render(a) {
    const li = el("li", "fd-item");
    li.dataset.key = a.key;
    const line = el("p", "fd-line");
    line.appendChild(link("/u/" + encodeURIComponent(a.actorUserName), a.actorDisplayName)).className = "fd-actor";
    if (a.isSample) { line.appendChild(document.createTextNode(" ")); line.appendChild(el("span", "tag-sample", "Sample")); }
    if (a.type === "follow") {
      line.appendChild(document.createTextNode(" started following "));
      line.appendChild(link("/u/" + encodeURIComponent(a.targetUserName), a.targetDisplayName || a.targetUserName));
    } else {
      line.appendChild(document.createTextNode(a.type === "rating" ? " rated " : " reviewed "));
      line.appendChild(link(a.titleUrl, a.titleName));
      if (a.mediaLabel) line.appendChild(document.createTextNode(" (" + a.mediaLabel + ")"));
      if (a.stars != null) { line.appendChild(document.createTextNode(" ")); const s = el("span", "fd-stars", "★ " + fmtStars(a.stars)); s.setAttribute("aria-label", "Rated " + fmtStars(a.stars) + " out of 5"); line.appendChild(s); }
    }
    li.appendChild(line);
    if (a.excerpt) li.appendChild(el("p", "fd-excerpt", a.excerpt));
    const meta = el("div", "fd-meta");
    const t = el("time", "fd-time", fmtTime(a.whenUtc)); t.dateTime = a.whenUtc; meta.appendChild(t);
    if (a.canLike) meta.appendChild(likeButton(a));
    if (a.canFollowTarget) meta.appendChild(followButton(a));
    li.appendChild(meta);
    return li;
  }

  const ago = (iso) => {
    const mins = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 60000));
    const [n, unit] = mins < 60 ? [Math.max(1, mins), "minute"] : mins < 1440 ? [Math.round(mins / 60), "hour"] : [Math.round(mins / 1440), "day"];
    return n + " " + unit + (n === 1 ? "" : "s") + " ago";
  };

  /* Fictional demonstration activity: no profile link, no like, no follow, and its label travels with every card. */
  function renderShowcase(a) {
    const li = el("li", "fd-item fd-show");
    li.dataset.key = a.key;
    if (a.posterUrl) { const img = el("img", "fd-poster"); img.src = a.posterUrl; img.alt = "Poster of " + a.titleName; img.loading = "lazy"; img.addEventListener("error", () => img.remove()); li.appendChild(img); }
    const body = el("div", "fd-body");
    const line = el("p", "fd-line");
    line.appendChild(el("span", "fd-actor", a.actorName));
    line.appendChild(document.createTextNode(" "));
    line.appendChild(el("span", "tag-sample", a.label));
    line.appendChild(document.createTextNode({ rating: " rated ", review: " reviewed ", discovery: " discovered " }[a.type] || " commented on "));
    line.appendChild(link(a.titleUrl, a.titleName));
    line.appendChild(document.createTextNode(" (" + a.mediaLabel + ")"));
    if (a.stars != null) { line.appendChild(document.createTextNode(" ")); const s = el("span", "fd-stars", "★ " + fmtStars(a.stars)); s.setAttribute("aria-label", "Rated " + fmtStars(a.stars) + " out of 5"); line.appendChild(s); }
    body.appendChild(line);
    if (a.text) body.appendChild(el("p", "fd-excerpt", a.text));
    const meta = el("div", "fd-meta");
    const t = el("time", "fd-time", ago(a.whenUtc)); t.dateTime = a.whenUtc; t.title = fmtTime(a.whenUtc); meta.appendChild(t);
    meta.appendChild(el("span", "small muted", a.disclaimer));
    body.appendChild(meta);
    li.appendChild(body);
    return li;
  }

  function show(id, on) { const e = $(id); if (e) e.hidden = !on; }

  /* Load one page. Page 1 REPLACES what is shown (so a refresh never flickers and never lists anything twice); later pages append. */
  async function load() {
    const mine = epoch, first = nextPage === 1;
    show("fd-error", false); more.disabled = true;
    const res = await MTC.api("/api/feed?page=" + nextPage);
    if (mine !== epoch) return;                                        // a newer refresh has replaced this request
    more.disabled = false;
    list.setAttribute("aria-busy", "false");
    if (!res.ok || !res.data) {
      status.textContent = "";
      $("fd-error-text").textContent = res.status === 401 ? "Please sign in to see your feed." : (res.error || "Please try again in a moment.");
      show("fd-error", true);
      return;
    }
    const d = res.data;
    if (first) { seen.clear(); shown = 0; list.textContent = ""; }
    d.items.forEach((a) => { if (seen.has(a.key)) return; seen.add(a.key); list.appendChild(render(a)); shown++; });
    if (first) {
      const showList = $("fd-showcase-list"), showcase = d.showcase || [];
      showList.textContent = "";
      showcase.forEach((a) => showList.appendChild(renderShowcase(a)));
      show("fd-showcase", showcase.length > 0);
      const characterList = $("fd-characters-list"), characters = d.characters || [];
      characterList.textContent = "";
      characters.forEach((a) => characterList.appendChild(render(a)));
      show("fd-characters", characters.length > 0);
      const sampleList = $("fd-samples-list"), samples = d.samples || [];
      sampleList.textContent = "";
      samples.forEach((a) => sampleList.appendChild(renderShowcase(a)));
      show("fd-samples", samples.length > 0);
      $("fd-empty").classList.toggle("fd-compact", samples.length > 0);   // the sample feed follows straight below
      $("fd-quiet").classList.toggle("fd-compact", samples.length > 0);
      const demoList = $("fd-demo-list");
      demoList.textContent = "";
      d.demo.forEach((a) => demoList.appendChild(render(a)));
      show("fd-demo", d.demo.length > 0);
      show("fd-empty", shown === 0 && d.followingCount === 0);
      show("fd-quiet", shown === 0 && d.followingCount > 0);
    }
    status.textContent = shown === 0 ? "" : "Showing " + shown + " of " + d.total + " activities from the last " + d.windowDays + " days.";
    nextPage = d.page + 1;
    moreWrap.hidden = shown >= d.total || d.items.length === 0;
    lastLoadedAt = Date.now(); dirty = false;
  }

  /* Start again from page 1: used when who I follow has changed. */
  function reload() {
    epoch++; nextPage = 1;
    status.textContent = "Updating your feed…";
    list.setAttribute("aria-busy", "true");
    return load();
  }

  more.addEventListener("click", () => { if (busyMore) return; busyMore = true; load().finally(() => { busyMore = false; }); });
  $("fd-retry").addEventListener("click", reload);

  /* The feed follows my follows: refresh when I follow or unfollow anyone from another page or tab, when the page comes back from the
     back/forward cache, and when the tab becomes visible again after a change or a long time away. */
  function onFollowChanged() { if (document.hidden) dirty = true; else reload(); }
  try { const ch = new BroadcastChannel("mtc-follow"); ch.onmessage = onFollowChanged; } catch (e) { /* the storage signal below covers it */ }
  window.addEventListener("storage", (e) => { if (e.key === "mtc-follow-changed") onFollowChanged(); });
  window.addEventListener("pageshow", (e) => { if (e.persisted) reload(); });
  document.addEventListener("visibilitychange", () => { if (!document.hidden && (dirty || Date.now() - lastLoadedAt > 60000)) reload(); });

  load();
})();
