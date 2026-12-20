(() => {
  const nav = document.querySelector("[data-nav]");
  const toggle = document.querySelector("[data-nav-toggle]");

  const setNavOpen = (open) => {
    if (!nav || !toggle) return;
    nav.classList.toggle("open", open);
    toggle.setAttribute("aria-expanded", String(open));
    toggle.setAttribute("aria-label", open ? "Close menu" : "Open menu");
  };

  if (toggle && nav) {
    toggle.addEventListener("click", () => setNavOpen(!nav.classList.contains("open")));
    nav.addEventListener("click", (event) => {
      if (event.target.closest("a")) setNavOpen(false);
    });
    document.addEventListener("keydown", (event) => {
      if (event.key === "Escape" && nav.classList.contains("open")) {
        setNavOpen(false);
        toggle.focus();
      }
    });
    document.addEventListener("click", (event) => {
      if (nav.classList.contains("open") && !nav.contains(event.target) && !toggle.contains(event.target)) {
        setNavOpen(false);
      }
    });
  }

  document.querySelectorAll("[data-copy]").forEach((btn) => {
    btn.addEventListener("click", async () => {
      const sel = btn.getAttribute("data-copy");
      const el = sel ? document.querySelector(sel) : btn.previousElementSibling;
      const text = el ? el.textContent.trim() : "";
      try {
        await navigator.clipboard.writeText(text);
        const prev = btn.textContent;
        btn.textContent = "Copied";
        setTimeout(() => { btn.textContent = prev; }, 1400);
      } catch {
        btn.textContent = "Copy failed";
      }
    });
  });

  const tabs = document.querySelectorAll("[data-install-tab]");
  const panes = document.querySelectorAll("[data-install-pane]");
  tabs.forEach((tab) => {
    tab.addEventListener("click", () => {
      const id = tab.getAttribute("data-install-tab");
      tabs.forEach((t) => t.setAttribute("aria-selected", String(t === tab)));
      panes.forEach((p) => p.classList.toggle("active", p.getAttribute("data-install-pane") === id));
    });
  });

  document.querySelectorAll("[data-receipt]").forEach((receipt) => {
    const toggleButton = receipt.querySelector("[data-receipt-toggle]");
    if (!toggleButton) return;
    toggleButton.addEventListener("click", () => {
      const stale = receipt.getAttribute("data-stale") === "true";
      receipt.setAttribute("data-stale", String(!stale));
      toggleButton.setAttribute("aria-pressed", String(!stale));
    });
  });

  // The static links fall back to the current published build; when the page
  // has network access, point every download action at the actual latest DMG.
  const releaseApi = "https://api.github.com/repos/deepakkumar1984/blazorly-harness/releases/latest";
  const downloadLinks = document.querySelectorAll("[data-desktop-download]");
  if (downloadLinks.length > 0) {
    fetch(releaseApi, { headers: { Accept: "application/vnd.github+json" } })
      .then((response) => response.ok ? response.json() : null)
      .then((release) => {
        if (!release || !Array.isArray(release.assets)) return;
        const dmg = release.assets.find((asset) => /Harness-.*-arm64\.dmg$/i.test(asset.name));
        if (!dmg) return;
        downloadLinks.forEach((link) => { link.href = dmg.browser_download_url; });
        document.querySelectorAll("[data-desktop-version]").forEach((el) => {
          el.textContent = release.tag_name || el.textContent;
        });
        document.querySelectorAll("[data-desktop-size]").forEach((el) => {
          el.textContent = dmg.size ? `${Math.round(dmg.size / 1048576)} MB` : el.textContent;
        });
        const checksums = release.assets.find((asset) => /SHA256SUMS-desktop$/i.test(asset.name));
        if (checksums) {
          document.querySelectorAll("[data-desktop-checksum]").forEach((link) => {
            link.href = checksums.browser_download_url;
          });
        }
      })
      .catch(() => { /* the static release link remains the fallback */ });
  }
})();
