/* Member directory: Follow / Unfollow buttons as progressive enhancement.
   The page is fully server-rendered; this only wires each button to POST/DELETE /api/follow/{userName} (same API as the profile page)
   and updates the button, aria-pressed and the follower count from the response. Text is written with textContent only.
   The server enforces login, privacy, validation and rate limits. */
(function () {
  "use strict";
  // The real members, and the demo list for the fictional characters that can be followed. Either may be missing.
  const lists = ["mem-list", "mem-demo-list"].map((id) => document.getElementById(id)).filter(Boolean);
  if (!lists.length) return;
  const MTC = window.MTC;
  const msg = document.getElementById("mem-msg");
  const say = (text) => { msg.textContent = text || ""; msg.hidden = !text; };

  function explain(res) {
    switch (res.status) {
      case 401: return "Please sign in to follow members.";
      case 404: return "This member is not available to follow.";
      case 429: return "You are doing that too quickly. Wait a moment and try again.";
      case 0: return res.error;
      default: return res.status >= 500 ? "Something went wrong on our side. Please try again later." : (res.error || "Could not update. Please try again.");
    }
  }

  const onClick = async (ev) => {
    const btn = ev.target.closest(".mem-follow");
    if (!btn || btn.disabled) return;
    const card = btn.closest(".mem-card");
    const userName = card.dataset.username;
    const following = card.dataset.following === "1";
    btn.disabled = true; say("");
    const res = await MTC.api("/api/follow/" + encodeURIComponent(userName), { method: following ? "DELETE" : "POST" });
    btn.disabled = false;
    if (!res.ok || !res.data) { say(explain(res)); return; }
    const now = !!res.data.isFollowing;
    card.dataset.following = now ? "1" : "0";
    btn.textContent = now ? "Unfollow" : "Follow";
    btn.setAttribute("aria-pressed", String(now));
    if (typeof res.data.followerCount === "number" && card.querySelector(".mem-count")) {
      card.querySelector(".mem-count").textContent = String(res.data.followerCount);
      card.querySelector(".mem-count-label").textContent = res.data.followerCount === 1 ? "follower" : "followers";
    }
    say(now ? "You are now following " + userName + "." : "You unfollowed " + userName + ".");
  };
  lists.forEach((l) => l.addEventListener("click", onClick));
})();
