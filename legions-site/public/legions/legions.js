// The Legions page: the download details and release notes from update.json (the file the AC2ModL launcher reads for its DOWNLOAD UPDATE
// button), the restoration list from restoration.json (the launcher shows it too), and how many people are in the lobby.
// Everything has a plain-HTML fallback, so the page works with this script off.
(() => {
  const byId = (id) => document.getElementById(id);
  const size = (bytes) => bytes >= 1048576 ? (bytes / 1048576).toFixed(1) + " MB" : Math.max(1, Math.round(bytes / 1024)) + " KB";
  const element = (tag, text, className) => {
    const e = document.createElement(tag);
    if (text !== undefined) e.textContent = text;
    if (className) e.className = className;
    return e;
  };

  // ---- the release
  fetch("/legions/update.json", { cache: "no-store" })
    .then((response) => { if (!response.ok) throw new Error("no release list"); return response.json(); })
    .then((release) => {
      const parts = ["Version " + release.version];
      if (release.url && release.size) parts.push(size(release.size));
      if (release.released) parts.push(release.released);
      byId("get-meta").textContent = parts.join(" · ");
      byId("release-line").textContent = "Newest release: AC2ModL " + release.version + ", build " + release.build +
        (release.released ? ", published " + release.released : "") + ".";
      if (release.sha256) byId("app-sha").textContent = release.sha256;
      const notes = byId("notes");
      notes.replaceChildren();
      for (const note of release.notes || []) notes.appendChild(element("li", note));
      if (!notes.children.length) notes.appendChild(element("li", "No notes for this release."));
    })
    .catch(() => {
      byId("notes").replaceChildren(element("li", "The release list could not be loaded."));
    });

  // ---- the restoration list: each item is 0, 50 or 100; a subject is the average of its items and the Legions total is the average of the
  // subjects, so the numbers can never disagree with the list.
  const average = (numbers) => numbers.length ? numbers.reduce((a, b) => a + b, 0) / numbers.length : 0;
  const bar = (percent) => {
    const track = element("div", undefined, "bar");
    track.setAttribute("role", "progressbar");
    track.setAttribute("aria-valuemin", "0");
    track.setAttribute("aria-valuemax", "100");
    track.setAttribute("aria-valuenow", String(percent));
    const fill = element("span");
    fill.style.width = percent + "%";
    track.appendChild(fill);
    return track;
  };
  fetch("/legions/restoration.json", { cache: "no-store" })
    .then((response) => { if (!response.ok) throw new Error("no restoration list"); return response.json(); })
    .then((data) => {
      const subjects = (data.expectations || []).map((s) => ({ ...s, percent: Math.round(average((s.items || []).map((i) => i.score))) }));
      const total = Math.round(average(subjects.map((s) => s.percent)));
      if (data.comment) byId("restore-comment").textContent = data.comment;
      byId("restore-percent").textContent = total + "%";
      byId("restore-fill").setAttribute("width", String(total));
      byId("restore-svg").setAttribute("aria-label", total + " percent of Legions is restored");
      if (data.scale) byId("restore-scale").textContent = data.scale;
      if (data.updated) byId("restore-updated").textContent = "Last updated " + data.updated + ".";

      const tiles = byId("restore-tiles");
      tiles.replaceChildren();
      for (const s of subjects) {
        const tile = element("div");
        const number = element("span", String(s.percent), "tile-number");
        number.appendChild(element("small", "%"));
        tile.append(number, element("span", s.id + ". " + s.title, "tile-label"));
        tiles.appendChild(tile);
      }

      const list = byId("restore-list");
      list.replaceChildren();
      for (const s of subjects) {
        const card = element("article", undefined, "restore-card");
        const heading = element("h3");
        heading.append(element("span", s.id + ". " + s.title), element("b", s.percent + "%"));
        card.append(heading, bar(s.percent));
        if (s.needs) card.appendChild(element("p", s.needs, "needs"));
        const items = element("ul");
        for (const i of s.items || []) {
          const row = element("li");
          row.append(element("span", i.score >= 100 ? "✔" : i.score > 0 ? "◐" : "○", "mark"), element("span", i.name), element("span", i.score + "%", "pct"));
          if (i.note) row.appendChild(element("span", i.note, "why"));
          items.appendChild(row);
        }
        card.appendChild(items);
        list.appendChild(card);
      }
    })
    .catch(() => { byId("restore-percent").textContent = "–"; });

  // ---- the lobby
  fetch("/legions/lobby/status", { cache: "no-store" })
    .then((response) => { if (!response.ok) throw new Error("no lobby"); return response.json(); })
    .then((lobby) => {
      const n = Number.isInteger(lobby.online) ? lobby.online : 0;
      byId("lobby-count").textContent = n === 0 ? "Lobby: nobody is in it right now." : "Lobby: " + n + (n === 1 ? " person is" : " people are") + " in it right now.";
    })
    .catch(() => { byId("lobby-count").textContent = "Lobby: not available right now."; });
})();
