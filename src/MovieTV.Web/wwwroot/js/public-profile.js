/* Public profile: Follow / Following as progressive enhancement.
   The page is fully server-rendered; this wires the button to POST/DELETE /api/follow/{userName} and shows the result at once.
   All text is written with textContent (never as markup). The server enforces login, privacy and rate limits. */
(function () {
  "use strict";
  const root = document.getElementById("public-profile");
  const btn = document.getElementById("follow-btn");
  if (!root || !btn) return;
  const MTC = window.MTC;
  const msg = document.getElementById("follow-msg");
  const countEl = document.getElementById("pp-followers-count");
  const userName = root.dataset.username;
  const shownName = (document.getElementById("pp-name") || {}).textContent || userName;
  let following = root.dataset.following === "1", busy = false;

  const say = (text) => { msg.textContent = text || ""; msg.hidden = !text; };

  /* "Follow" when not following; "Following" (a tick) when following. The same control unfollows. */
  const paint = () => {
    btn.textContent = following ? "✓ Following" : "+ Follow";
    btn.classList.toggle("is-following", following);
    btn.setAttribute("aria-pressed", String(following));
    btn.setAttribute("aria-label", (following ? "Unfollow " : "Follow ") + shownName);
    btn.title = (following ? "Unfollow " : "Follow ") + shownName;
  };

  /* Tell the other open pages (for example the Feed) that who I follow has changed, so they can refresh themselves. */
  function signalFollowChange() {
    try { const c = new BroadcastChannel("mtc-follow"); c.postMessage("changed"); c.close(); } catch (e) { /* not supported: the storage signal below still works */ }
    try { localStorage.setItem("mtc-follow-changed", String(Date.now())); } catch (e) { /* storage blocked: pages refresh when they next open */ }
  }

  function explain(res) {
    switch (res.status) {
      case 401: return "Please sign in to follow members.";
      case 403: return res.error || "Demo accounts can't follow members.";
      case 404: return "This member is not available to follow.";
      case 429: return "You are doing that too quickly. Wait a moment and try again.";
      case 0: return res.error;
      default: return res.status >= 500 ? "Something went wrong on our side. Please try again later." : (res.error || "Could not update. Please try again.");
    }
  }

  paint();

  /* A demo account never follows anyone: ask the server (the single source of truth) and show no Follow control at all. */
  MTC.api("/api/follow/eligibility").then((r) => {
    if (r.ok && r.data && r.data.canFollow === false) {
      busy = true; btn.remove();
      say("Demo accounts can't follow members.");
    }
  });

  btn.addEventListener("click", async () => {
    if (busy) return;
    busy = true; btn.disabled = true; say("");
    const res = await MTC.api("/api/follow/" + encodeURIComponent(userName), { method: following ? "DELETE" : "POST" });
    busy = false; btn.disabled = false;
    if (!res.ok || !res.data) { say(explain(res)); return; }
    following = !!res.data.isFollowing;
    paint();
    if (countEl && typeof res.data.followerCount === "number") countEl.textContent = String(res.data.followerCount);
    say(following ? "You are now following this member." : "You unfollowed this member.");
    signalFollowChange();
  });
})();
