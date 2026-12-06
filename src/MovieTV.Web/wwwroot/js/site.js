/* Shared site behaviour: mobile menu, user menu, toast, and the small JSON/fetch helper used by every page. */
(function () {
  "use strict";
  const MTC = (window.MTC = window.MTC || {});

  MTC.esc = (s) => String(s == null ? "" : s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

  MTC.toast = (msg) => {
    let wrap = document.querySelector(".toast-wrap");
    if (!wrap) {
      wrap = document.createElement("div");
      wrap.className = "toast-wrap"; wrap.setAttribute("role", "status"); wrap.setAttribute("aria-live", "polite");
      document.body.appendChild(wrap);
    }
    const t = document.createElement("div"); t.className = "toast"; t.textContent = msg; wrap.appendChild(t);
    setTimeout(() => t.remove(), 3500);
  };

  /* JSON fetch wrapper. Adds the antiforgery token to unsafe requests, parses JSON, and returns
     { ok, status, data, error } so callers never have to deal with thrown network errors. */
  MTC.api = async (url, opts) => {
    opts = opts || {};
    const method = (opts.method || "GET").toUpperCase();
    const headers = Object.assign({}, opts.headers, { Accept: "application/json" });
    if (opts.body !== undefined) headers["Content-Type"] = "application/json";
    if (method !== "GET") {
      const tok = document.querySelector('meta[name="request-verification-token"]');
      if (tok) headers["RequestVerificationToken"] = tok.content;
    }
    const ctl = new AbortController();
    const timer = setTimeout(() => ctl.abort(), opts.timeout || 20000);
    try {
      const res = await fetch(url, { method, headers, credentials: "same-origin", signal: ctl.signal, body: opts.body !== undefined ? JSON.stringify(opts.body) : undefined });
      let data = null;
      const ct = res.headers.get("content-type") || "";
      if (ct.includes("json")) { try { data = await res.json(); } catch (e) { data = null; } }
      if (res.status === 401) return { ok: false, status: 401, data, error: "Please log in to continue." };
      if (!res.ok) return { ok: false, status: res.status, data, error: (data && (data.error || data.title)) || "Something went wrong. Please try again." };
      return { ok: true, status: res.status, data, error: null };
    } catch (e) {
      return { ok: false, status: 0, data: null, error: e.name === "AbortError" ? "The request timed out. Please try again." : "Network error. Check your connection and try again." };
    } finally { clearTimeout(timer); }
  };

  MTC.isAuthenticated = () => document.body.dataset.auth === "1";

  /* Prompt shown when a visitor tries something that needs an account (same wording/behaviour as the original prototype,
     but it links to the real login and register pages and comes back to this page afterwards). */
  MTC.requireLogin = (reason) => {
    if (MTC.isAuthenticated()) return true;
    const back = encodeURIComponent(location.pathname + location.search);
    const old = document.getElementById("login-dialog"); if (old) old.remove();
    const d = document.createElement("dialog"); d.id = "login-dialog"; d.className = "dlg"; d.setAttribute("aria-labelledby", "dlg-title");
    d.innerHTML = `<form method="dialog"><h2 id="dlg-title">Log in to continue</h2>
      <p>You need to be logged in to ${MTC.esc(reason || "do that")}.</p>
      <div class="dlg-actions"><a class="btn btn-primary" href="/Account/Login?returnUrl=${back}">Log in</a>
      <a class="btn" href="/Account/Register?returnUrl=${back}">Register</a><button class="btn btn-ghost" value="cancel">Cancel</button></div></form>`;
    document.body.appendChild(d);
    d.addEventListener("close", () => d.remove());
    typeof d.showModal === "function" ? d.showModal() : d.setAttribute("open", "");
    return false;
  };

  document.addEventListener("DOMContentLoaded", () => {
    const tg = document.querySelector(".nav-toggle"), nav = document.getElementById("main-nav");
    if (tg && nav) {
      tg.addEventListener("click", () => {
        const o = nav.classList.toggle("open");
        tg.setAttribute("aria-expanded", String(o)); tg.setAttribute("aria-label", o ? "Close menu" : "Open menu");
      });
    }
    const btn = document.querySelector(".user-btn"), list = document.querySelector(".user-list");
    if (btn && list) {
      const close = () => { list.hidden = true; btn.setAttribute("aria-expanded", "false"); };
      btn.addEventListener("click", (e) => { e.stopPropagation(); const o = list.hidden; list.hidden = !o; btn.setAttribute("aria-expanded", String(o)); });
      document.addEventListener("click", (e) => { if (!list.contains(e.target) && e.target !== btn) close(); });
      document.addEventListener("keydown", (e) => { if (e.key === "Escape" && !list.hidden) { close(); btn.focus(); } });
    }
  });
})();
