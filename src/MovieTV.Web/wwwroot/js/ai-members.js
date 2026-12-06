/* AI Member Recommendations under Mood Discovery. ai-mood.js announces each answer with "mtc:mood" (the interpreted genres, or null to
   clear). The server decides who may appear and the percentage; this file only renders, with textContent. */
(function () {
  "use strict";
  const section = document.getElementById("mood-members");
  if (!section) return;
  const MTC = window.MTC;
  const status = document.getElementById("mm-status"), list = document.getElementById("mm-list");
  let epoch = 0;

  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const initials = (n) => String(n || "?").trim().split(/\s+/).slice(0, 2).map((w) => w[0]).join("").toUpperCase();

  function followButton(m) {
    const b = el("button", "btn btn-primary", m.viewerFollows ? "Following" : "Follow");
    b.type = "button"; b.disabled = !m.canFollow;
    b.setAttribute("aria-label", (m.viewerFollows ? "Following " : "Follow ") + m.displayName);
    b.addEventListener("click", async () => {
      b.disabled = true;
      const r = await MTC.api("/api/follow/" + encodeURIComponent(m.userName), { method: "POST" });
      if (!r.ok) { b.disabled = false; MTC.toast(r.error || "Could not follow. Please try again."); return; }
      b.textContent = "Following"; b.setAttribute("aria-label", "Following " + m.displayName);
      try { localStorage.setItem("mtc-follow-changed", String(Date.now())); } catch (e) { /* storage blocked */ }
    });
    return b;
  }

  function card(m) {
    const li = el("li", "mm-card");
    const names = el("div", "mm-names");
    names.append(el("b", null, m.displayName), el("span", "small muted", "@" + m.userName));
    const avatar = el("span", "avatar", initials(m.displayName)); avatar.setAttribute("aria-hidden", "true");
    const head = el("div", "mm-head");
    head.append(avatar, names, el("span", "mm-score", m.percent + "% AI fit"));
    const profile = el("a", "btn btn-ghost", "View profile"); profile.href = m.profileUrl;
    const actions = el("div", "mm-actions");
    actions.append(profile, followButton(m));
    li.append(head, el("p", "small", m.explanation), actions);
    return li;
  }

  document.addEventListener("mtc:mood", async (e) => {
    const mine = ++epoch, mood = e.detail;
    list.textContent = ""; status.textContent = "";
    if (!mood) { section.hidden = true; return; }
    section.hidden = false; status.textContent = "Looking for members who fit this mood…";
    const r = await MTC.api("/api/ai/mood/members", { method: "POST", body: { genres: mood.genres || [], avoidGenres: mood.avoidGenres || [] } });
    if (mine !== epoch) return;                                   // a newer search has replaced this one
    if (!r.ok || !r.data) { status.textContent = r.error || "Member recommendations are not available right now."; return; }
    const items = (r.data.items || []).filter((m) => m.percent >= r.data.minimumPercent);
    items.forEach((m) => list.appendChild(card(m)));
    status.textContent = items.length ? "" : (r.data.note || "No member reaches the minimum for this mood.");
  });
})();
