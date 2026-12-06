/* Client-side validation for the login and register forms (adapted from the original prototype).
   The server validates everything again; this only gives instant feedback.
   The register messages come from the server (window.MTC_AUTH_MESSAGES, served at /js/auth-messages.js), so the page and the server always say the same thing.
   Focus is moved only when the form is submitted with a problem, never while someone types or tabs. */
(function () {
  "use strict";
  const $ = (s) => document.querySelector(s);

  // Show or clear one field's message. A hint (id + "-hint") is visible only while there is no error, and aria-describedby
  // always points at the one visible line.
  const setErr = (input, msg) => {
    const err = document.getElementById(input.id + "-err");
    const hint = document.getElementById(input.id + "-hint");
    if (err) err.textContent = msg || "";
    if (hint) hint.hidden = !!msg;
    input.setAttribute("aria-invalid", String(!!msg));
    input.setAttribute("aria-describedby", (msg || !hint ? err : hint).id);
    return !msg;
  };

  const login = $("#login-form");
  if (login) {
    const u = $("#l-user"), pw = $("#l-pass");
    login.addEventListener("submit", (e) => {
      const okU = setErr(u, u.value.trim() ? "" : "Enter your username."), okP = setErr(pw, pw.value ? "" : "Enter your password.");
      if (!okU || !okP) { e.preventDefault(); (okU ? pw : u).focus(); }
    });
    [u, pw].forEach((i) => i.addEventListener("input", () => setErr(i, "")));
  }

  const reg = $("#register-form");
  if (reg) {
    // The server's message set. If that script did not load, each field still gets a generic message, so a missing
    // catalogue can never switch the client-side checks off (the server validates everything again regardless).
    const KEYS = ["nameRequired", "nameLength", "userRequired", "userFormat", "userTaken", "emailRequired", "emailInvalid",
      "passwordRequired", "passwordShort", "passwordMix", "confirmRequired", "confirmMismatch", "termsRequired"];
    const SERVED = window.MTC_AUTH_MESSAGES || {};
    const M = {};
    KEYS.forEach((k) => { M[k] = SERVED[k] || "Please check this field."; });
    const F = { name: $("#r-name"), user: $("#r-user"), email: $("#r-email"), pass: $("#r-pass"), conf: $("#r-conf"), terms: $("#r-terms") };
    const USER_RE = /^[A-Za-z0-9_]{3,20}$/;            // same pattern as the server (RegisterViewModel.Username)
    let taken = false, timer = null;

    const checks = {
      name() { const v = F.name.value.trim(); return setErr(F.name, !v ? M.nameRequired : (v.length < 2 || v.length > 40) ? M.nameLength : ""); },
      user() {
        const v = F.user.value;
        return setErr(F.user, !v ? M.userRequired : !USER_RE.test(v) ? M.userFormat : taken ? M.userTaken : "");
      },
      email() { const v = F.email.value.trim(); return setErr(F.email, !v ? M.emailRequired : !/^[^\s@]+@[^\s@]+\.[^\s@]{2,}$/.test(v) ? M.emailInvalid : ""); },
      pass() { const v = F.pass.value; return setErr(F.pass, !v ? M.passwordRequired : v.length < 8 ? M.passwordShort : !/[A-Za-z]/.test(v) || !/\d/.test(v) ? M.passwordMix : ""); },
      conf() { return setErr(F.conf, !F.conf.value ? M.confirmRequired : F.conf.value !== F.pass.value ? M.confirmMismatch : ""); },
      terms() { return setErr(F.terms, F.terms.checked ? "" : M.termsRequired); },
    };
    // Validate when leaving a field (never while typing in it). Editing a field with a message clears that message.
    Object.keys(checks).forEach((k) => F[k].addEventListener(k === "terms" ? "change" : "blur", checks[k]));
    ["name", "email", "pass", "conf"].forEach((k) => F[k].addEventListener("input", () => { if (F[k].getAttribute("aria-invalid") === "true") setErr(F[k], ""); }));
    F.pass.addEventListener("input", () => { if (F.conf.value) checks.conf(); });

    // AJAX (fetch + JSON) username availability check
    F.user.addEventListener("input", () => {
      taken = false; clearTimeout(timer);
      if (F.user.getAttribute("aria-invalid") === "true") setErr(F.user, "");   // a stale "taken"/format message must not outlive the edit
      const v = F.user.value;
      if (!USER_RE.test(v)) return;
      timer = setTimeout(async () => {
        const r = await window.MTC.api("/Account/UsernameAvailable?u=" + encodeURIComponent(v.toLowerCase()));
        if (r.ok && r.data && r.data.available === false && F.user.value === v) { taken = true; checks.user(); }
      }, 350);
    });

    reg.addEventListener("submit", (e) => {
      const bad = ["name", "user", "email", "pass", "conf", "terms"].filter((k) => !checks[k]());
      if (bad.length) { e.preventDefault(); F[bad[0]].focus(); }
    });
  }
})();
