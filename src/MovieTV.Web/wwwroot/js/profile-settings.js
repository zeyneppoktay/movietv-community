/* Profile settings: loads nothing extra (values are server-rendered), validates lightly and saves through PUT /api/profile/settings.
   The server validates everything again and returns field-level errors. Text is set with textContent only. */
(function () {
  "use strict";
  const form = document.getElementById("settings-form");
  if (!form) return;
  const MTC = window.MTC;
  const $ = (id) => document.getElementById(id);
  const name = $("s-name"), bio = $("s-bio"), pub = $("s-public"), sim = $("s-similar");
  const status = $("settings-status"), formErr = $("settings-error"), save = $("settings-save"), count = $("s-bio-count");
  const maxGenres = parseInt(form.dataset.maxGenres, 10) || 8;
  const genreBoxes = () => Array.from(form.querySelectorAll('input[name="favoriteGenres"]'));
  const errEl = { displayName: $("s-name-err"), bio: $("s-bio-err"), favoriteGenres: $("s-genres-err"), showInSimilarity: $("s-similar-err") };
  const inputOf = { displayName: name, bio: bio, showInSimilarity: sim };
  let busy = false;

  const clearErrors = () => {
    Object.values(errEl).forEach((e) => { e.textContent = ""; });
    Object.values(inputOf).forEach((i) => i.setAttribute("aria-invalid", "false"));
    formErr.hidden = true; formErr.textContent = "";
  };
  const showErrors = (errors) => {
    Object.keys(errors || {}).forEach((k) => {
      if (errEl[k]) { errEl[k].textContent = errors[k]; if (inputOf[k]) inputOf[k].setAttribute("aria-invalid", "true"); }
    });
    const first = Object.keys(errors || {}).map((k) => inputOf[k]).find(Boolean);
    if (first) first.focus();
  };

  const updateCount = () => { count.textContent = String(bio.value.length); };
  bio.addEventListener("input", updateCount); updateCount();

  // A profile that is not public cannot opt in to similarity matches: keep the two toggles consistent in the UI.
  const syncSim = () => { if (!pub.checked) sim.checked = false; sim.disabled = !pub.checked; };
  pub.addEventListener("change", syncSim); syncSim();

  form.addEventListener("change", (e) => {
    if (e.target.name !== "favoriteGenres") return;
    const picked = genreBoxes().filter((b) => b.checked).length;
    if (picked > maxGenres) { e.target.checked = false; errEl.favoriteGenres.textContent = "Choose at most " + maxGenres + " genres."; }
    else errEl.favoriteGenres.textContent = "";
  });

  form.addEventListener("submit", async (e) => {
    e.preventDefault();
    if (busy) return;
    clearErrors(); status.textContent = "";
    const trimmed = name.value.trim();
    if (!trimmed) { showErrors({ displayName: "Enter a display name." }); return; }
    const body = {
      displayName: trimmed,
      bio: bio.value.trim(),
      favoriteGenres: genreBoxes().filter((b) => b.checked).map((b) => b.value),
      isProfilePublic: pub.checked,
      showInSimilarity: pub.checked && sim.checked,
    };
    busy = true; save.disabled = true; status.textContent = "Saving...";
    const res = await MTC.api("/api/profile/settings", { method: "PUT", body });
    busy = false; save.disabled = false;
    if (res.ok) { status.textContent = "Settings saved."; MTC.toast("Profile settings saved."); return; }
    status.textContent = "";
    if (res.status === 400 && res.data && res.data.errors) { showErrors(res.data.errors); formErr.textContent = res.data.error || "Please fix the highlighted fields."; formErr.hidden = false; return; }
    const text = res.status === 401 ? "Your session has ended. Please log in again."
      : res.status === 429 ? "You are doing that too quickly. Wait a moment and try again."
      : res.status >= 500 ? "Something went wrong on our side. Please try again later." : res.error;
    formErr.textContent = text; formErr.hidden = false;
  });
})();
