(() => {
  const status = document.getElementById("status");
  const label = status.querySelector(".text");
  fetch("/legions/status", { cache: "no-store" })
    .then(response => {
      if (!response.ok) throw new Error("Legions status unavailable");
      return response.json();
    })
    .then(world => {
      const online = world.online === true;
      status.dataset.state = online ? "online" : "offline";
      label.textContent = online
        ? (Number.isInteger(world.players) ? "Legions world online · " + world.players + " in the world" : "Legions world online")
        : "Legions world offline";
    })
    .catch(() => {
      status.dataset.state = "offline";
      label.textContent = "Legions world status unavailable";
    });
})();
// The Legions page's own counts, like the AC1 page's: a visit counts this browser once; reading the downloads never counts anything.
(() => {
  const show = (id, value) => {
    const element = document.getElementById(id);
    if (element) element.textContent = Number.isSafeInteger(value) && value >= 0 ? value.toLocaleString() : "Unavailable";
  };
  fetch("/visitors?page=legions", { method: "POST", credentials: "same-origin", cache: "no-store" })
    .then(answer => answer.ok ? answer.json() : Promise.reject(new Error("unavailable")))
    .then(data => show("legions-visitors", data.uniqueVisitors))
    .catch(() => show("legions-visitors", -1));
  fetch("/downloads?page=legions", { credentials: "omit", cache: "no-store" })
    .then(answer => answer.ok ? answer.json() : Promise.reject(new Error("unavailable")))
    .then(data => show("legions-downloads", data.uniqueDownloads))
    .catch(() => show("legions-downloads", -1));
})();
