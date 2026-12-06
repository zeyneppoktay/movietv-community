/* Taste matches page: loads /api/matches and renders it. All user-controlled text is written with textContent (never HTML injection).
   The server decides who is shown and computes every number; this file only displays what the API returns. */
(function () {
  "use strict";
  const root = document.getElementById("matches-page");
  if (!root || root.dataset.eligible !== "1") return;
  const MTC = window.MTC;
  const list = document.getElementById("mt-list"), status = document.getElementById("mt-status");
  const demo = document.getElementById("mt-demo"), demoList = document.getElementById("mt-demo-list");
  const pager = document.getElementById("mt-pager"), prev = document.getElementById("mt-prev"), next = document.getElementById("mt-next"), info = document.getElementById("mt-page-info");
  let page = 1, totalPages = 1;

  function el(tag, cls, text) {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text !== undefined) e.textContent = text;
    return e;
  }

  /* Tell the other open pages (for example the Feed) that who I follow has changed, so they can refresh themselves. */
  function signalFollowChange() {
    try { const c = new BroadcastChannel("mtc-follow"); c.postMessage("changed"); c.close(); } catch (e) { /* not supported: the storage signal below still works */ }
    try { localStorage.setItem("mtc-follow-changed", String(Date.now())); } catch (e) { /* storage blocked: pages refresh when they next open */ }
  }

  function followError(res) {
    switch (res.status) {
      case 401: return "Please sign in to follow members.";
      case 404: return "This member is not available to follow from this account.";
      case 429: return "You are doing that too quickly. Wait a moment and try again.";
      default: return res.error || "Could not update the follow. Please try again.";
    }
  }

  /* The Follow control next to a member's name. The server sends the true starting state; each click updates this button from the
     server's answer, without leaving the Matches list. */
  function followButton(m) {
    const btn = el("button", "mt-follow");
    btn.type = "button";
    let following = !!m.viewerFollows, busy = false;
    const note = document.getElementById("mt-follow-status");
    const paint = () => {
      btn.textContent = following ? "✓ Following" : "+ Follow";
      btn.classList.toggle("is-following", following);
      btn.setAttribute("aria-pressed", String(following));
      btn.setAttribute("aria-label", (following ? "Unfollow " : "Follow ") + m.displayName);
      btn.title = (following ? "Unfollow " : "Follow ") + m.displayName;
    };
    paint();
    btn.addEventListener("click", async function () {
      if (busy) return;
      busy = true; btn.disabled = true;
      const res = await MTC.api("/api/follow/" + encodeURIComponent(m.userName), { method: following ? "DELETE" : "POST" });
      busy = false; btn.disabled = false;
      if (!res.ok || !res.data) { MTC.toast(followError(res)); return; }
      following = !!res.data.isFollowing;
      paint();
      if (note) note.textContent = following ? "You are now following " + m.displayName + "." : "You unfollowed " + m.displayName + ".";
      signalFollowChange();
    });
    return btn;
  }

  function card(m) {
    const li = el("li", "mt-card");
    const head = el("div", "mt-head");
    const a = el("a", "p-title", m.displayName); a.href = "/u/" + encodeURIComponent(m.userName);
    head.appendChild(a);
    if (m.canFollow) head.appendChild(followButton(m));
    head.appendChild(el("span", "small muted", "@" + m.userName));
    if (m.isSample) head.appendChild(el("span", "tag-sample", "Sample / Fictional"));
    li.appendChild(head);
    li.appendChild(el("p", m.percent === null ? "mt-score mt-score-none" : "mt-score", m.percent === null ? m.label : m.label + " match"));
    li.appendChild(el("p", "small", m.explanation));
    if (m.sharedTitles && m.sharedTitles.length) {
      const ul = el("ul", "mt-titles");
      m.sharedTitles.forEach(function (t) {
        const item = el("li");
        const link = el("a", null, t.title); link.href = t.url;
        item.appendChild(link);
        item.appendChild(el("span", "small muted", " (" + (t.mediaType === "tv" ? "TV series" : "film") + ")"));
        ul.appendChild(item);
      });
      li.appendChild(ul);
      if (m.sharedCount > m.sharedTitles.length) li.appendChild(el("p", "small muted", "and " + (m.sharedCount - m.sharedTitles.length) + " more"));
    }
    return li;
  }

  function fill(ul, items) { ul.replaceChildren.apply(ul, items.map(card)); }

  function explain(res) {
    switch (res.status) {
      case 401: return "Please log in to see your matches.";
      case 429: return "You are doing that too quickly. Wait a moment and try again.";
      default: return res.error || "Could not load matches. Please try again.";
    }
  }

  async function load() {
    status.textContent = "Loading…";
    const res = await MTC.api("/api/matches?page=" + page);
    if (!res.ok || !res.data) { status.textContent = explain(res); return; }
    const d = res.data;
    if (!d.viewerEligible) { location.reload(); return; }
    fill(list, d.matches);
    totalPages = Math.max(1, Math.ceil(d.total / d.pageSize));
    status.textContent = d.total === 0
      ? "No matches yet. A match needs at least " + d.minSharedTitles + " titles that you and another opted-in member both rated."
      : d.total + (d.total === 1 ? " member matches" : " members match") + " your taste.";
    pager.hidden = totalPages <= 1;
    info.textContent = "Page " + d.page + " of " + totalPages;
    prev.disabled = d.page <= 1; next.disabled = d.page >= totalPages;
    const demoItems = (d.demo && d.demo.matches) || [];
    demo.hidden = demoItems.length === 0;
    fill(demoList, demoItems);
  }

  prev.addEventListener("click", function () { if (page > 1) { page--; load(); } });
  next.addEventListener("click", function () { if (page < totalPages) { page++; load(); } });
  load();
})();
