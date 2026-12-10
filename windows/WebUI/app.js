// Minab OpenVPN Windows Edition — Complete UI Controller (matching Android 1:1)
(function () {
  const B = window.MinabBridge;
  const D = window.MinabDialogs;
  const I = window.MinabIcons;
  const T = (k, f, ...a) => window.MinabI18n.t(k, f, ...a);
  const E = D.esc;

  const PRESET_URLS = [
    ["https://api.telegram.org/", "api.telegram.org (Telegram API)"],
    ["https://web.telegram.org/", "web.telegram.org (Telegram Web)"],
    ["https://www.google.com/generate_204", "google.com (Google 204)"],
    ["https://www.youtube.com/generate_204", "youtube.com (YouTube)"],
    ["https://www.instagram.com/", "instagram.com (Instagram)"],
    ["https://x.com/", "x.com (X / Twitter)"],
    ["https://api.github.com/", "api.github.com (GitHub API)"],
    ["https://www.cloudflare.com/cdn-cgi/trace", "cloudflare.com (Trace)"],
    ["https://cp.cloudflare.com/generate_204", "cp.cloudflare.com (Cloudflare 204)"],
    ["https://1.1.1.1/", "1.1.1.1 (Cloudflare DNS)"],
  ];

  const LANG_OPTIONS = [
    { value: "system", label: "System default", flag: "globe" },
    { value: "fa", label: "فارسی (Persian)", flag: "ir" },
    { value: "en", label: "English", flag: "us" },
    { value: "ar", label: "العربية (Arabic)", flag: "sa" },
    { value: "tr", label: "Türkçe (Turkish)", flag: "tr" },
    { value: "ru", label: "Русский (Russian)", flag: "ru" },
    { value: "de", label: "Deutsch (German)", flag: "de" },
    { value: "fr", label: "Français (French)", flag: "fr" },
    { value: "zh", label: "中文 (Chinese)", flag: "cn" },
  ];

  let appState = null;
  let activeTab = "home";
  let homeCat = "__all__";
  let configsCat = "__all__";
  let homeSearch = "";
  let configsSearch = "";
  let selectedUuids = new Set();
  let homeOrb = null;
  let showHomeTune = false;
  let showConfigsTune = false;
  let advancedOpen = false;
  let testPanel = { mode: "none", running: false, dismissed: false };
  let updateResult = null;
  let updateChecking = false;
  let graphPeriod = "daily";
  let graphLogScale = false;
  let graphSelectedIdx = -1;
  let graphCache = null;
  let redetectProgress = null;
  let durationTimer = null;
  let bootError = null;
  let runtimeErrors = [];
  let activeDiagOverlayTab = null;
  let redetectRenderFn = null;
  let aboutFeaturesOpen = false;
  let loadedLang = null;
  let reloadInFlight = null;
  let reloadQueued = false;
  let reloadTimer = null;
  let lastRenderedTestRunning = false;
  let pendingTestingRaf = false;
  let updateModalRefresh = null;
  const chipsScrollPos = { home: 0, cfg: 0 };

  function syncLogStreamState(nextTab) {
    activeDiagOverlayTab = nextTab;
    try { B.call("setLogStreamActive", { active: nextTab === "ovpnlog" }).catch(() => {}); } catch {}
  }

  function reportClientError(err) {
    const msg = err?.message || String(err || "Unknown error");
    if (!bootError) bootError = msg;
    runtimeErrors.push(msg);
    try {
      B.call("logClientError", { message: msg }).catch(() => {});
    } catch {}
  }

  window.addEventListener("error", (ev) => reportClientError(ev.error || ev.message));
  window.addEventListener("unhandledrejection", (ev) => reportClientError(ev.reason));

  function uint8ToBase64(bytes) {
    let bin = "";
    const chunkSize = 0x4000;
    for (let i = 0; i < bytes.length; i += chunkSize) {
      const slice = bytes.subarray(i, Math.min(i + chunkSize, bytes.length));
      bin += String.fromCharCode.apply(null, slice);
    }
    return btoa(bin);
  }

  function fileToBase64(file) {
    return new Promise((resolve, reject) => {
      const reader = new FileReader();
      reader.onload = () => {
        const str = String(reader.result || "");
        const comma = str.indexOf(",");
        resolve(comma >= 0 ? str.slice(comma + 1) : str);
      };
      reader.onerror = () => reject(reader.error || new Error("Failed to read file"));
      reader.readAsDataURL(file);
    });
  }

  // --- Theme & Locale ---
  function applyTheme(themeMode, animate = false) {
    let dark = false;
    if (themeMode === 2) dark = true;
    else if (themeMode === 0) dark = window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches;
    const next = dark ? "dark" : "light";
    if (document.documentElement.getAttribute("data-theme") === next) return;
    const commit = () => document.documentElement.setAttribute("data-theme", next);
    if (animate && typeof document.startViewTransition === "function") {
      try {
        document.startViewTransition(commit);
        return;
      } catch {}
    }
    if (animate) {
      document.documentElement.classList.add("theme-transitioning");
      commit();
      setTimeout(() => document.documentElement.classList.remove("theme-transitioning"), 230);
    } else {
      commit();
    }
  }
  if (window.matchMedia) {
    window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => {
      if (appState && appState.settings?.themeMode === 0) applyTheme(0, true);
    });
  }

  function formatDuration(sinceMs) {
    if (!sinceMs || sinceMs <= 0) return "00:00:00";
    const s = Math.max(0, Math.floor((Date.now() - sinceMs) / 1000));
    const hh = String(Math.floor(s / 3600)).padStart(2, "0");
    const mm = String(Math.floor((s % 3600) / 60)).padStart(2, "0");
    const ss = String(s % 60).padStart(2, "0");
    return `${hh}:${mm}:${ss}`;
  }

  function shortHost(url) {
    try { return new URL(url).host; } catch { return url; }
  }

  function naturalCompare(a, b) {
    return String(a || "").localeCompare(String(b || ""), undefined, { numeric: true, sensitivity: "base" });
  }

  // --- Shared Filtering & Fresh-First Sorting (100% Parity with ProfileLogicService) ---
  function filterAndSort(catKey, search, isFavoritesFirst) {
    if (!appState) return [];
    const list = appState.profiles || [];
    const q = (search || "").trim().toLowerCase();

    const filtered = list.filter((p) => {
      if (catKey === "__favorites__" && !p.isFavorite) return false;
      else if (catKey === "__active__" && !p.isHealthy) return false;
      else if (catKey === "__inactive__" && !p.isFailed) return false;
      else if (!catKey.startsWith("__") && !(p.groups || []).some((g) => g.toLowerCase() === catKey.toLowerCase())) return false;

      if (q) {
        const hay = `${p.name} ${p.host} ${(p.groups || []).join(" ")}`.toLowerCase();
        if (!hay.includes(q)) return false;
      }
      return true;
    });

    const sortMode = appState.settings?.sortMode ?? 2;
    const realTier = (p) => {
      if (p.lastRealMs > 0 && !p.isStaleReal) return 0;
      if (p.lastRealMs > 0) return 1;
      if (p.lastPingMs > 0 && !p.isStalePing) return 2;
      if (p.lastPingMs > 0) return 3;
      return 4;
    };
    const pingTier = (p) => {
      if (p.lastPingMs > 0 && !p.isStalePing) return 0;
      if (p.lastPingMs > 0) return 1;
      return 2;
    };

    return filtered.slice().sort((a, b) => {
      if (isFavoritesFirst && a.isFavorite !== b.isFavorite) return a.isFavorite ? -1 : 1;
      if (sortMode === 1) {
        const d = pingTier(a) - pingTier(b);
        if (d !== 0) return d;
        const am = a.lastPingMs > 0 ? a.lastPingMs : 1e12;
        const bm = b.lastPingMs > 0 ? b.lastPingMs : 1e12;
        if (am !== bm) return am - bm;
        return naturalCompare(a.name, b.name);
      }
      if (sortMode === 3) {
        if (b.lastUsed !== a.lastUsed) return b.lastUsed - a.lastUsed;
        return naturalCompare(a.name, b.name);
      }
      if (sortMode === 4) {
        const dc = naturalCompare(a.category || "", b.category || "");
        if (dc !== 0) return dc;
      }
      if (sortMode === 0) return naturalCompare(a.name, b.name);

      const rt = realTier(a) - realTier(b);
      if (rt !== 0) return rt;
      const ar = a.lastRealMs > 0 ? a.lastRealMs : 1e12;
      const br = b.lastRealMs > 0 ? b.lastRealMs : 1e12;
      if (ar !== br) return ar - br;
      const ap = a.lastPingMs > 0 ? a.lastPingMs : 1e12;
      const bp = b.lastPingMs > 0 ? b.lastPingMs : 1e12;
      if (ap !== bp) return ap - bp;
      return naturalCompare(a.name, b.name);
    });
  }

  function buildScopeChipsHtml(currentKey, targetPrefix) {
    const list = appState?.profiles || [];
    const cats = appState?.categories || [];
    const favCnt = list.filter((p) => p.isFavorite).length;
    const actCnt = list.filter((p) => p.isHealthy).length;
    const inactCnt = list.filter((p) => p.isFailed).length;

    const chips = [
      { key: "__favorites__", label: `${T("minab_favorites_tab", "Favorites")} (${favCnt})`, icon: I.star(true, 12) },
      { key: "__all__", label: `${T("minab_all_tab", "All")} (${list.length})` },
      { key: "__active__", label: `${T("minab_active_tab", "Active")} (${actCnt})` },
      { key: "__inactive__", label: `${T("minab_inactive_tab", "Inactive")} (${inactCnt})` },
      ...cats.map((c) => ({ key: c.name, label: `${c.name} (${c.count})`, flag: c.flag, isNewGroup: !!c.isNewGroup, hasNewConfigs: !!c.hasNewConfigs })),
    ];

    const wrap = appState?.settings?.wrapGroupChips === true;
    const isRtl = document.documentElement.dir === "rtl";
    const prevIcon = isRtl ? I.chevRight(13) : I.chevLeft(13);
    const nextIcon = isRtl ? I.chevLeft(13) : I.chevRight(13);
    const prevTitle = isRtl
      ? T("win_chips_scroll_right", "Scroll groups right")
      : T("win_chips_scroll_left", "Scroll groups left");
    const nextTitle = isRtl
      ? T("win_chips_scroll_left", "Scroll groups left")
      : T("win_chips_scroll_right", "Scroll groups right");

    return `
      <div class="chips-row-outer">
        <button type="button" class="chips-wrap-btn ${wrap ? "active" : ""}" id="${targetPrefix}-wrap-btn" title="${E(T("minab_wrap_groups_hint", "Show groups in multiple rows"))}">${I.grid(13)}</button>
        ${wrap ? "" : `<button type="button" class="chips-arrow-btn hidden" id="${targetPrefix}-chips-prev" title="${E(prevTitle)}" aria-label="${E(prevTitle)}">${prevIcon}</button>`}
        <div class="chips-scroll-wrap" id="${targetPrefix}-chips-wrap">
          <div class="chips-scroll ${wrap ? "wrapped" : ""}" id="${targetPrefix}-chips-scroll">
            ${chips
              .map(
                (c) => `
              <button class="chip ${currentKey === c.key ? "selected" : ""}" data-${targetPrefix}-cat="${E(c.key)}">
                ${c.hasNewConfigs ? `<span class="new-dot" title="New configs"></span>` : ""}
                ${c.icon ? `<span style="color:#F59E0B;display:inline-flex;">${c.icon}</span>` : ""}
                ${c.flag ? `<img class="chip-flag" src="assets/flags/${E(c.flag)}.svg" onerror="this.src='assets/flags/globe.svg'" />` : ""}
                <span>${E(c.label)}</span>
                ${c.isNewGroup ? `<span class="new-group-badge">NEW</span>` : ""}
              </button>`
              )
              .join("")}
            <button class="chip" id="${targetPrefix}-manage-cats">${E(T("minab_manage_categories", "Manage categories"))}</button>
          </div>
        </div>
        ${wrap ? "" : `<button type="button" class="chips-arrow-btn hidden" id="${targetPrefix}-chips-next" title="${E(nextTitle)}" aria-label="${E(nextTitle)}">${nextIcon}</button>`}
      </div>
    `;
  }

  function bindScopeChipArrows(targetPrefix) {
    const scroller = document.getElementById(`${targetPrefix}-chips-scroll`);
    const wrapEl = document.getElementById(`${targetPrefix}-chips-wrap`);
    const prevBtn = document.getElementById(`${targetPrefix}-chips-prev`);
    const nextBtn = document.getElementById(`${targetPrefix}-chips-next`);
    if (!scroller || !wrapEl || !prevBtn || !nextBtn) return;

    const saved = chipsScrollPos[targetPrefix] || 0;
    if (saved !== 0) scroller.scrollLeft = saved;

    const syncState = () => {
      const maxScroll = Math.max(0, scroller.scrollWidth - scroller.clientWidth);
      const overflow = maxScroll > 2;
      prevBtn.classList.toggle("hidden", !overflow);
      nextBtn.classList.toggle("hidden", !overflow);
      if (!overflow) {
        wrapEl.classList.remove("fade-start", "fade-end");
        return;
      }
      const distStart = Math.abs(scroller.scrollLeft);
      const distEnd = Math.max(0, maxScroll - distStart);
      prevBtn.disabled = distStart <= 2;
      nextBtn.disabled = distEnd <= 2;
      wrapEl.classList.toggle("fade-start", distStart > 4);
      wrapEl.classList.toggle("fade-end", distEnd > 4);
    };

    const scrollByStep = (dir) => {
      const isRtl = document.documentElement.dir === "rtl";
      const step = Math.max(160, Math.min(320, Math.round(scroller.clientWidth * 0.65)));
      const delta = (dir === "prev" ? -1 : 1) * (isRtl ? -step : step);
      scroller.scrollBy({ left: delta, behavior: "smooth" });
    };

    prevBtn.onclick = () => scrollByStep("prev");
    nextBtn.onclick = () => scrollByStep("next");

    scroller.addEventListener("scroll", () => {
      chipsScrollPos[targetPrefix] = scroller.scrollLeft;
      syncState();
    }, { passive: true });

    scroller.addEventListener("wheel", (e) => {
      if (Math.abs(e.deltaY) > Math.abs(e.deltaX) && e.deltaY !== 0) {
        if (scroller.scrollWidth > scroller.clientWidth + 2) {
          e.preventDefault();
          scroller.scrollLeft += e.deltaY;
        }
      }
    }, { passive: false });

    requestAnimationFrame(syncState);
    if (typeof ResizeObserver === "function") {
      const ro = new ResizeObserver(() => syncState());
      ro.observe(scroller);
    }
  }

  function buildTunePanelHtml(prefix) {
    const s = appState?.settings || {};
    const urlHost = shortHost(s.realTestUrl || "https://api.telegram.org/");
    return `
      <div class="card real-settings-panel">
        <div class="panel-head">
          <span class="panel-title">${E(T("minab_real_settings_title", "Real test settings"))}</span>
          <button class="pill-reset" id="${prefix}-tune-reset">${E(T("minab_real_settings_reset", "Reset to recommended"))}</button>
        </div>
        <div class="stepper-row">
          <div class="stepper-info">
            <div class="stepper-title">${E(T("minab_real_settings_wait", "Wait per server"))}</div>
            <div class="stepper-hint">${E(T("minab_real_settings_wait_hint", "Recommended: 20s"))}</div>
          </div>
          <div class="stepper-ctrl">
            <button class="stepper-btn" id="${prefix}-wait-minus">−</button>
            <span class="stepper-val">${s.realTestWaitSeconds ?? 20}s</span>
            <button class="stepper-btn" id="${prefix}-wait-plus">+</button>
          </div>
        </div>
        <div class="stepper-row">
          <div class="stepper-info">
            <div class="stepper-title">${E(T("minab_real_settings_max", "Healthy servers to find"))}</div>
            <div class="stepper-hint">${E(T("minab_real_settings_max_hint", "Recommended: 10"))}</div>
          </div>
          <div class="stepper-ctrl">
            <button class="stepper-btn" id="${prefix}-max-minus">−</button>
            <span class="stepper-val clickable" id="${prefix}-max-val" title="Click to enter number">${Math.min(100, Math.max(1, (s.realTestMaxServers ?? 0) <= 0 ? 10 : s.realTestMaxServers))}</span>
            <button class="stepper-btn" id="${prefix}-max-plus">+</button>
          </div>
        </div>
        <div class="stepper-row">
          <div class="stepper-info">
            <div class="stepper-title">${E(T("minab_real_settings_url", "Target test URL"))}</div>
            <div class="stepper-hint">${E(T("minab_real_settings_url_hint", "Checked over VPN to verify real connectivity"))}</div>
          </div>
          <button class="url-chip-btn" id="${prefix}-url-btn">${E(urlHost)}</button>
        </div>
        <div class="stepper-row" id="${prefix}-unpinged-row" style="cursor:pointer;">
          <div class="stepper-info">
            <div class="stepper-title">${E(T("minab_real_settings_unpinged", "Also test unpinged servers"))}</div>
            <div class="stepper-hint">${E(T("minab_real_settings_unpinged_hint", "Recommended: off"))}</div>
          </div>
          <span class="switch ${s.realTestUnpinged ? "on" : ""}"></span>
        </div>
      </div>
    `;
  }

  function buildTestPanelHtml() {
    const tp = testPanel;
    if (!tp || tp.mode === "none" || tp.dismissed) return "";
    const isReal = tp.mode === "real" || tp.mode === "real_ping" || (tp.mode === "done" && (tp.detail || "").includes("Real"));
    if (!tp.running) {
      return `
        <div class="test-panel ${isReal ? "mode-real" : ""}">
          <div class="test-compact-bar">
            <span style="color:${isReal ? "var(--connected)" : "var(--indigo)"};">✓</span>
            <span style="flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${E(tp.detail || "Done")}</span>
            <button class="row-icon-btn" id="tp-dismiss">✕</button>
          </div>
        </div>`;
    }
    const pct = tp.total > 0 ? Math.min(100, Math.round((tp.done / tp.total) * 100)) : 0;
    const rem = Math.max(0, (tp.total || 0) - (tp.done || 0));
    const title = tp.mode === "ping"
      ? T("minab_test_panel_ping_title", "Ping test in progress")
      : tp.mode === "real_ping"
      ? T("minab_test_panel_real_ping_title", "Real test · Ping phase")
      : T("minab_test_panel_real_title", "Real test in progress");
    const foundVal = tp.mode === "real" ? (tp.targetWorking > 0 ? `${tp.working}/${tp.targetWorking}` : String(tp.working || 0)) : String(tp.working || 0);
    const foundLbl = tp.mode === "real" ? T("minab_test_stat_working", "Working") : T("minab_test_stat_responded", "Responded");
    const detailHtml = tp.waitingForNetwork
      ? `${I.wifi(14)} <span>${E(T("minab_real_waiting_network", "Waiting for Wi-Fi / Internet…"))}</span>`
      : tp.mode === "real" && tp.stage === "checking" && tp.currentName
      ? `${I.globe(13)} <span>${E(T("minab_real_checking_url", "Connected · Checking %1$s…", tp.detail || shortHost(appState?.settings?.realTestUrl || "https://api.telegram.org/")))}</span>`
      : tp.mode === "real" && tp.currentName
      ? (tp.etaSeconds > 0
          ? E(T("minab_test_real_detail_eta", "Testing: %1$s · ~%2$ds left", tp.currentName, tp.etaSeconds))
          : E(T("minab_test_real_detail_current", "Testing: %1$s", tp.currentName)))
      : tp.currentName
      ? E(T("minab_test_ping_detail_latest", "Latest: %1$s (%2$d of %3$d)", tp.currentName, tp.done, tp.total))
      : E(tp.detail || "");

    const detailStyle = tp.waitingForNetwork
      ? "color:var(--busy);font-weight:700;"
      : (tp.mode === "real" && tp.stage === "checking" ? "color:var(--connected);font-weight:600;" : "");

    return `
      <div class="test-panel ${isReal ? "mode-real" : ""}">
        <div class="test-panel-head">
          <div class="test-spinner-title">
            <span class="spinner ${isReal ? "" : "indigo"}"></span>
            <span>${E(title)}</span>
          </div>
          <span class="pct-pill">${pct}%</span>
        </div>
        <div class="progress-track"><div class="progress-fill" style="width:${pct}%"></div></div>
        <div class="test-stats-grid">
          <div class="test-stat-box"><div class="test-stat-num">${tp.done || 0}</div><div class="test-stat-lbl">${E(T("minab_test_stat_tested", "Tested"))}</div></div>
          <div class="test-stat-box"><div class="test-stat-num">${rem}</div><div class="test-stat-lbl">${E(T("minab_test_stat_remaining", "Remaining"))}</div></div>
          <div class="test-stat-box"><div class="test-stat-num" style="color:var(--connected);">${foundVal}</div><div class="test-stat-lbl">${E(foundLbl)}</div></div>
        </div>
        <div class="test-foot">
          <span class="test-detail" style="${detailStyle}">${detailHtml}</span>
          <button class="btn-cancel-test" id="tp-cancel">${E(T("minab_test_cancel_btn", "Cancel test"))}</button>
        </div>
      </div>`;
  }

  function buildServerRowsHtml(rows, isConfigsTab) {
    if (rows.length === 0) {
      const hasAny = (appState?.profiles || []).length > 0;
      return `
        <div class="card empty-card">
          <div style="font-size:15px;font-weight:700;margin-bottom:4px;">${E(hasAny ? T("minab_empty_filter_title", "No matching servers") : T("minab_empty_title", "No configs yet"))}</div>
          <div style="font-size:11.5px;color:var(--text-secondary);margin-bottom:12px;">${E(hasAny ? T("minab_empty_filter_subtitle", "Try another group or clear filter") : T("minab_empty_subtitle", "Import .ovpn or .zip configs to begin"))}</div>
          ${!hasAny ? `<button class="btn btn-primary" id="empty-add-btn">${E(T("minab_empty_add_btn", "Add configs"))}</button>` : ""}
        </div>`;
    }

    const conn = appState.connection || {};
    const testingSet = new Set(appState.testingUuids || []);

    return `<div class="server-list">` + rows.map((p, idx) => {
      const isTesting = testingSet.has(p.uuid);
      const isActive = conn.activeUuid && conn.activeUuid.toLowerCase() === p.uuid.toLowerCase();
      let haloClass = "";
      let showSpinner = false;
      if (isTesting) {
        haloClass = "halo-testing";
        showSpinner = true;
      } else if (!appState.testRunning && isActive) {
        if (conn.state === "connected") haloClass = "halo-connected";
        else if (conn.state === "connecting") { haloClass = "halo-connecting"; showSpinner = true; }
        else if (conn.state === "disconnecting") { haloClass = "halo-disconnecting"; showSpinner = true; }
      }

      const posClass = `${idx === 0 ? "first" : ""} ${idx === rows.length - 1 ? "last" : ""}`;
      const hasPing = !!p.lastPingResult;
      const hasReal = !!p.lastRealResult;
      const showBadges = hasPing || hasReal;

      const pingClass = p.isStalePing ? "stale" : p.lastPingMs > 0 ? (p.lastPingMs <= 400 ? "fast" : "slow") : "fail";
      const realClass = p.isStaleReal
        ? "stale"
        : p.lastRealMs > 0
        ? p.lastRealMs < 2000 ? "fast" : p.lastRealMs < 4500 ? "slow" : "indigo"
        : "fail";

      const pingText = p.lastPingResult || "";
      const realText = p.lastRealResult === "Blocked" ? T("minab_real_blocked", "Blocked") : (p.lastRealResult || "");

      return `
        <div class="server-row ${posClass} ${haloClass}" data-row-uuid="${E(p.uuid)}">
          ${isConfigsTab ? `<input type="checkbox" class="row-cb" data-sel-uuid="${E(p.uuid)}" ${selectedUuids.has(p.uuid) ? "checked" : ""} />` : ""}
          <span class="row-idx">${idx + 1}</span>
          <img class="row-flag" src="assets/flags/${E(p.flag || "globe")}.svg" onerror="this.src='assets/flags/globe.svg'" />
          ${showSpinner ? `<span class="spinner"></span>` : ""}
          <div class="row-main">
            <div class="row-name" style="display:flex;align-items:center;gap:6px;">
              ${p.isNew ? `<span class="new-dot" title="New"></span>` : ""}
              <span style="min-width:0;overflow:hidden;text-overflow:ellipsis;">${E(p.name)}</span>
            </div>
            <div class="row-sub-line">
              <span class="row-groups">[${E((p.groups || []).join(" · "))}]</span>
              ${showBadges ? `
                <span class="row-badges">
                  <span class="badge ${pingClass} ${hasPing ? "" : "invisible"}">${hasPing ? `${I.signal(11)} <span>${E(pingText)}</span>` : "—"}</span>
                  <span class="badge ${realClass} ${hasReal ? "" : "invisible"}">${hasReal ? `${p.lastRealMs > 0 ? I.check(11) : I.close(10)} <span>${E(realText)}</span>` : "—"}</span>
                </span>` : ""}
            </div>
          </div>
          <div class="row-actions">
            <button class="row-icon-btn ${p.isFavorite ? "star-active" : ""}" data-star-uuid="${E(p.uuid)}" title="Favorite">${I.star(!!p.isFavorite, 15)}</button>
            <button class="row-icon-btn" data-edit-uuid="${E(p.uuid)}" title="${E(T("configure_the_vpn", "Edit"))}">${I.edit(14)}</button>
          </div>
        </div>`;
    }).join("") + `</div>`;
  }

  async function saveSettingsPatch(patch) {
    const res = await B.call("updateSettings", patch);
    appState.settings = res.settings || res;
    if (res.splitTunnel && appState.connection) {
      appState.connection.splitTunnel = res.splitTunnel;
    }
    if (res.reconnectRequired) {
      MinabToast(T("win_perapp_reconnect_hint", "Reconnect VPN for the route mode change to take effect"));
    }
    return res;
  }

  function bindTuneHandlers(prefix) {
    if (!document.getElementById(`${prefix}-tune-reset`)) return;
    const s = appState.settings;
    const savePatch = async (patch) => {
      await saveSettingsPatch(patch);
      renderActiveTab();
    };
    document.getElementById(`${prefix}-tune-reset`).onclick = () =>
      savePatch({ realTestWaitSeconds: 20, realTestMaxServers: 10, realTestUnpinged: false, realTestUrl: "https://api.telegram.org/" });
    document.getElementById(`${prefix}-wait-minus`).onclick = () => savePatch({ realTestWaitSeconds: Math.max(5, s.realTestWaitSeconds - 1) });
    document.getElementById(`${prefix}-wait-plus`).onclick = () => savePatch({ realTestWaitSeconds: Math.min(45, s.realTestWaitSeconds + 1) });
    document.getElementById(`${prefix}-max-minus`).onclick = () => {
      const cur = (s.realTestMaxServers ?? 0) <= 0 ? 10 : s.realTestMaxServers;
      const next = cur > 30 ? Math.max(30, cur - 5) : Math.max(1, cur - 1);
      savePatch({ realTestMaxServers: next });
    };
    document.getElementById(`${prefix}-max-plus`).onclick = () => {
      const cur = (s.realTestMaxServers ?? 0) <= 0 ? 10 : s.realTestMaxServers;
      const next = cur >= 100 ? 100 : cur >= 30 ? Math.min(100, cur + 5) : cur + 1;
      savePatch({ realTestMaxServers: next });
    };
    document.getElementById(`${prefix}-max-val`).onclick = () => {
      const cur = (s.realTestMaxServers ?? 0) <= 0 ? 10 : s.realTestMaxServers;
      D.prompt({
        title: T("minab_real_settings_max", "Healthy servers to find"),
        subtitle: "1–100",
        initialValue: String(cur),
        onSubmit: (raw) => {
          const parsed = Number.parseInt(raw, 10);
          if (Number.isNaN(parsed)) return;
          savePatch({ realTestMaxServers: Math.min(100, Math.max(1, parsed)) });
        },
      });
    };
    document.getElementById(`${prefix}-unpinged-row`).onclick = () => savePatch({ realTestUnpinged: !s.realTestUnpinged });
    document.getElementById(`${prefix}-url-btn`).onclick = () => {
      const opts = [
        ...PRESET_URLS.map(([u, l]) => ({ value: u, label: l })),
        { value: "__custom__", label: T("minab_real_url_custom", "Custom URL…") },
      ];
      D.picker({
        title: T("minab_real_settings_url_dialog_title", "Choose Real Test target"),
        options: opts,
        selectedValue: s.realTestUrl,
        onSelect: (opt) => {
          if (opt.value === "__custom__") {
            D.prompt({
              title: T("minab_real_url_custom", "Custom URL…"),
              initialValue: s.realTestUrl,
              onSubmit: (v) => v && savePatch({ realTestUrl: v.includes("://") ? v : "https://" + v }),
            });
          } else {
            savePatch({ realTestUrl: opt.value });
          }
        },
      });
    };
  }

  function bindTestPanelHandlers() {
    const dismiss = document.getElementById("tp-dismiss");
    if (dismiss) dismiss.onclick = () => { testPanel.dismissed = true; renderActiveTab(); };
    const cancel = document.getElementById("tp-cancel");
    if (cancel) {
      cancel.onclick = () => {
        if (testPanel && (testPanel.mode === "real" || testPanel.mode === "real_ping")) {
          D.confirm({
            title: T("minab_real_cancel_confirm_title", "Cancel Real Test?"),
            message: T("minab_real_cancel_confirm_msg", "Stop the running Real Test? Results already tested will be kept."),
            positiveText: T("minab_real_stop_test", "Stop test"),
            negativeText: T("minab_real_keep_running", "Keep running"),
            danger: true,
            onConfirm: () => B.call("cancelTest"),
          });
        } else {
          B.call("cancelTest");
        }
      };
    }
  }

  function sortLabelShort(mode) {
    if (mode === 1) return T("minab_sort_short_ping", "Ping");
    if (mode === 4) return T("minab_sort_short_country", "Group");
    if (mode === 0) return T("minab_sort_short_name", "A–Z");
    if (mode === 3) return T("minab_sort_short_lru", "Recent");
    return T("minab_sort_short_real", "Best");
  }

  // --- HOME TAB ---
  function renderHome() {
    const el = document.getElementById("tab-home");
    if (!appState) return;
    const conn = appState.connection || {};
    const rows = filterAndSort(homeCat, homeSearch, true);
    const activeName = conn.activeName || (appState.profiles.find((p) => p.uuid === appState.settings.defaultVpnUuid)?.name) || "—";
    const statusText = appState.testRunning
      ? T("minab_status_testing", "Testing servers…")
      : conn.state === "connected"
      ? T("minab_status_connected", "Connected")
      : conn.state === "connecting"
      ? T("minab_status_connecting", "Connecting…")
      : conn.state === "disconnecting"
      ? T("minab_status_disconnecting", "Disconnecting…")
      : T("minab_status_disconnected", "Disconnected");
    const ipStr = conn.ipInfo?.ip ? `${conn.ipInfo.ip}${conn.ipInfo.countryName ? ` (${conn.ipInfo.countryName})` : ""}` : "—";
    const ipFlag = conn.ipInfo?.countryCode || "";
    const pingText = conn.state === "connected" && conn.livePingMs ? `${conn.livePingMs} ms` : (conn.state === "connected" ? "Tap to ping" : "—");

    el.innerHTML = `
      ${!appState.isAdmin ? `<div class="banner banner-admin" id="home-admin-banner">${I.shield(15)} <span>${E(T("win_admin_banner", "Admin permission required for OpenVPN tunnel"))}</span></div>` : ""}
      ${updateResult?.updateAvailable ? `<div class="banner banner-update" id="home-update-banner">${I.sparkles(15)} <span>${E(T("minab_update_available", "New update %1$s available", updateResult.latestTag))}</span></div>` : ""}
      <div class="memorial-line">${E(T("minab_memorial", "In memory of the 168 innocent children of Minab school"))}</div>

      <div class="home-layout">
        <div class="home-col-left">
          <div class="connect-wrapper">
            <div class="card connect-card ${appState.testRunning ? "testing-active" : ""}">
              ${appState.testRunning ? `<div class="connect-testing-banner"><span class="spinner indigo"></span><span>${E(T("minab_connect_locked_testing", "Test in progress…"))}</span></div>` : ""}
              <div class="connect-top">
                <canvas id="home-orb-canvas" class="${appState.testRunning ? "orb-dimmed" : ""}" width="82" height="82"></canvas>
                <div class="conn-meta">
                  <div class="conn-kv">
                    <span class="conn-k">${E(T("minab_conn_status", "Status"))}</span>
                    <span class="conn-status-dot ${E(appState.testRunning ? "connecting" : (conn.state || ""))}"></span>
                    <span class="conn-v" style="font-weight:700;color:${appState.testRunning ? "var(--indigo)" : conn.state === "connected" ? "var(--connected)" : conn.state === "connecting" ? "var(--busy)" : conn.state === "disconnecting" ? "var(--disconnecting)" : "var(--text-secondary)"};">${E(statusText)}</span>
                    ${conn.state === "connected" && conn.splitTunnel?.active ? `<span class="perapp-split-pill">${E(conn.splitTunnel.mode === "include" ? `Only ${conn.splitTunnel.appCount} app(s)` : `Bypass ${conn.splitTunnel.appCount} app(s)`)}</span>` : ""}
                  </div>
                  <div class="conn-kv"><span class="conn-k">${E(T("minab_conn_name", "Server"))}</span><span class="conn-v">${E(activeName)}</span></div>
                  <div class="conn-kv">
                    <span class="conn-k">${E(T("minab_conn_ip", "IP"))}</span>
                    ${ipFlag ? `<img class="chip-flag" src="assets/flags/${E(ipFlag)}.svg" onerror="this.style.display='none'" />` : ""}
                    <span class="conn-v">${E(ipStr)}</span>
                  </div>
                  <div class="conn-kv">
                    <span class="conn-k">${E(T("minab_conn_ping", "Ping"))}</span>
                    <button class="conn-ping-btn" id="home-ping-live">${E(pingText)}</button>
                  </div>
                </div>
              </div>
              ${conn.state === "connected" && !appState.testRunning ? `
                <div class="live-stats-bar">
                  <div><div class="live-stat-label">${E(T("minab_session_down", "Down"))}</div><div class="live-stat-val" id="hl-down" style="color:var(--connected);">↓ ${MinabCharts.formatSpeedBps(conn.downBps)}</div></div>
                  <div><div class="live-stat-label">${E(T("minab_session_up", "Up"))}</div><div class="live-stat-val" id="hl-up" style="color:var(--indigo);">↑ ${MinabCharts.formatSpeedBps(conn.upBps)}</div></div>
                  <div><div class="live-stat-label">${E(T("minab_session_duration", "Duration"))}</div><div class="live-stat-val" id="hl-dur">${formatDuration(conn.connectedSinceMs)}</div></div>
                  <div><div class="live-stat-label">${E(T("minab_session_total", "Used"))}</div><div class="live-stat-val" id="hl-tot">${MinabCharts.formatBytes((conn.downBytes || 0) + (conn.upBytes || 0))}</div></div>
                </div>` : ""}
            </div>
          </div>

          <div class="action-row">
            <button class="btn btn-primary" id="home-import-btn">+ ${E(T("minab_import_short", "Import"))}</button>
            <button class="btn btn-outline" id="home-ping-btn" ${appState.testRunning ? "disabled" : ""}>${E(T("minab_test_ping", "Ping test"))}</button>
            <button class="btn btn-outline" id="home-real-btn" ${appState.testRunning ? "disabled" : ""}>${E(T("minab_real_test", "Real test"))}</button>
            <button class="btn-icon btn-icon-box" id="home-tune-btn" title="Real test settings">${I.tune(16)}</button>
            <button class="btn-icon btn-icon-box" id="home-history-btn" title="${E(T("minab_history_title", "Test History"))}">${I.history(16)}</button>
          </div>

          ${showHomeTune ? buildTunePanelHtml("home") : ""}
          <div id="home-test-slot">${buildTestPanelHtml()}</div>

          <button class="btn btn-outline" id="home-best-btn" style="width:100%;margin-bottom:10px;">${I.bolt(15)} <span>${E(T("minab_best_server", "Connect to best server"))}</span></button>
        </div>

        <div class="home-col-right">
          ${buildScopeChipsHtml(homeCat, "home")}

          <div class="search-row">
            <div class="search-wrap">
              <input class="input-box" id="home-search" value="${E(homeSearch)}" placeholder="${E(T("minab_search_hint", "Search servers…"))}" />
              ${homeSearch ? `<button class="search-clear" id="home-search-clear">${I.close(13)}</button>` : ""}
            </div>
            <button class="btn btn-outline" id="home-sort-btn">${I.sort(14)} <span>${E(sortLabelShort(appState.settings.sortMode))}</span></button>
            <button class="btn-icon btn-icon-box" id="home-tools-btn" title="${E(T("minab_tools_menu_title", "Server tools"))}">${I.wrench(15)}</button>
          </div>

          ${buildServerRowsHtml(rows, false)}
        </div>
      </div>
    `;

    if (homeOrb) {
      homeOrb.destroy();
      homeOrb = null;
    }
    lastRenderedTestRunning = !!appState.testRunning;
    const canvas = document.getElementById("home-orb-canvas");
    homeOrb = new window.MinabOrb(canvas);
    homeOrb.setState(appState.testRunning ? "disabled" : conn.state || "disconnected");
    canvas.onclick = () => {
      if (appState.testRunning) { MinabToast(T("minab_connect_locked_toast", "Test is running")); return; }
      B.call("connect", { uuid: conn.activeUuid || "" });
    };

    const adm = document.getElementById("home-admin-banner");
    if (adm) adm.onclick = () => B.call("restartAsAdmin", {});
    const upd = document.getElementById("home-update-banner");
    if (upd) upd.onclick = () => switchTab("about");
    document.getElementById("home-ping-live").onclick = () => B.call("pingLive");
    document.getElementById("home-import-btn").onclick = openBulkImportOverlay;
    document.getElementById("home-ping-btn").onclick = () => startTest("ping", rows);
    document.getElementById("home-real-btn").onclick = () => startTest("real", rows);
    document.getElementById("home-tune-btn").onclick = () => { showHomeTune = !showHomeTune; renderHome(); };
    document.getElementById("home-history-btn").onclick = () => D.showTestHistory((u) => B.call("connect", { uuid: u }), reloadState, () => appState?.categories || []);
    document.getElementById("home-best-btn").onclick = () => B.call("connectBest", { uuids: rows.map((r) => r.uuid) });
    document.getElementById("home-sort-btn").onclick = () => D.showSort(appState.settings.sortMode, (m) => B.call("updateSettings", { sortMode: m }).then(reloadState));
    document.getElementById("home-tools-btn").onclick = () => openSmartToolsFor(rows, homeCat);
    const homeWrapBtn = document.getElementById("home-wrap-btn");
    if (homeWrapBtn) {
      homeWrapBtn.onclick = async () => {
        const next = !(appState?.settings?.wrapGroupChips === true);
        await saveSettingsPatch({ wrapGroupChips: next });
        renderActiveTab();
      };
    }
    bindScopeChipArrows("home");

    const sInp = document.getElementById("home-search");
    sInp.oninput = (e) => { homeSearch = e.target.value; renderHomePreserveSearchFocus("home-search", sInp.selectionStart); };
    const sClr = document.getElementById("home-search-clear");
    if (sClr) sClr.onclick = () => { homeSearch = ""; renderHome(); };

    el.querySelectorAll("[data-home-cat]").forEach((b) => {
      b.onclick = () => {
        const name = b.getAttribute("data-home-cat");
        homeCat = name;
        const catObj = (appState?.categories || []).find((c) => c.name === name);
        if (catObj && (catObj.isNewGroup || catObj.hasNewConfigs)) {
          catObj.isNewGroup = false;
          catObj.hasNewConfigs = false;
          B.call("markGroupSeen", { name }).catch(() => {});
        }
        renderHome();
      };
    });
    document.getElementById("home-manage-cats").onclick = () => D.showManageCategories(appState, () => reloadState().then(() => D.showManageCategories(appState, reloadState)));
    const empBtn = document.getElementById("empty-add-btn");
    if (empBtn) empBtn.onclick = openBulkImportOverlay;

    bindTuneHandlers("home");
    bindTestPanelHandlers();
    bindServerRowHandlers(el, false, rows, homeCat);
  }

  function renderHomePreserveSearchFocus(id, caret) {
    renderActiveTab();
    const inp = document.getElementById(id);
    if (inp) { inp.focus(); try { inp.setSelectionRange(caret, caret); } catch {} }
  }

  // --- CONFIGS TAB ---
  function renderConfigs() {
    const el = document.getElementById("tab-configs");
    if (!appState) return;
    lastRenderedTestRunning = !!appState.testRunning;
    const rows = filterAndSort(configsCat, configsSearch, true);
    const selCount = selectedUuids.size;
    const allDisplayedSelected = rows.length > 0 && rows.every((r) => selectedUuids.has(r.uuid));
    const loginText = selCount > 0 ? T("minab_credentials_for_selected", "Set for (%1$d)", selCount) : T("minab_configs_login_short", "Set User/Pass");
    const backupText = selCount > 0 ? `${T("minab_configs_backup_short", "Back up")} (${selCount})` : T("minab_configs_backup_short", "Back up");
    const shareText = selCount > 0 ? `${T("minab_configs_share_short", "Share")} (${selCount})` : T("minab_configs_share_short", "Share");

    el.innerHTML = `
      <div class="card">
        <div class="action-row" style="margin-bottom:6px;">
          <button class="btn btn-outline btn-sm" id="cfg-ping-btn" ${appState.testRunning ? "disabled" : ""}>${E(T("minab_test_ping", "Ping test"))}</button>
          <button class="btn btn-primary btn-sm" id="cfg-real-btn" ${appState.testRunning ? "disabled" : ""}>${E(T("minab_real_test", "Real test"))}</button>
          <button class="btn-icon btn-icon-box" id="cfg-tune-btn">${I.tune(15)}</button>
          <button class="btn-icon btn-icon-box" id="cfg-history-btn">${I.history(15)}</button>
        </div>
        <div class="action-row" style="margin-bottom:0;">
          <button class="btn btn-outline btn-sm" id="cfg-login-btn">${I.key(13)} <span>${E(loginText)}</span></button>
          <button class="btn btn-outline btn-sm" id="cfg-backup-btn">${I.save(13)} <span>${E(backupText)}</span></button>
          <button class="btn btn-outline btn-sm" id="cfg-share-btn">${I.share(13)} <span>${E(shareText)}</span></button>
        </div>
      </div>

      ${showConfigsTune ? buildTunePanelHtml("cfg") : ""}
      <div id="cfg-test-slot">${buildTestPanelHtml()}</div>

      ${selCount > 0 ? `
        <div class="selection-bar">
          <div class="selection-top">
            <span>${E(T("minab_configs_selected_count", "%1$d selected", selCount))}</span>
            <button class="row-icon-btn" id="cfg-clear-sel">${I.close(13)}</button>
          </div>
          <div class="selection-btns">
            <button class="btn btn-danger-outline btn-sm" id="cfg-del-sel">${E(T("minab_delete_short", "Delete"))}</button>
            <button class="btn btn-outline btn-sm" id="cfg-add-grp">${E(T("minab_add_to_group_short", "Add to group"))}</button>
            <button class="btn btn-outline btn-sm" id="cfg-move-grp">${E(T("minab_move_selected", "Move"))}</button>
          </div>
        </div>` : ""}

      <div class="configs-sticky-bar">
        ${buildScopeChipsHtml(configsCat, "cfg")}

        <div class="search-row" style="margin-bottom:4px;">
          <div class="search-wrap">
            <input class="input-box" id="cfg-search" value="${E(configsSearch)}" placeholder="${E(T("minab_search_hint", "Search servers…"))}" />
            ${configsSearch ? `<button class="search-clear" id="cfg-search-clear">${I.close(13)}</button>` : ""}
          </div>
          <button class="btn btn-outline" id="cfg-select-all">${E(allDisplayedSelected ? T("minab_deselect_all", "Deselect") : T("minab_select_all", "Select all"))}</button>
          <button class="btn btn-outline" id="cfg-sort-btn">${I.sort(14)} <span>${E(sortLabelShort(appState.settings.sortMode))}</span></button>
          <button class="btn-icon btn-icon-box" id="cfg-tools-btn" title="${E(T("minab_tools_menu_title", "Smart Tools"))}">${I.sparkles(15)}</button>
        </div>
      </div>

      ${buildServerRowsHtml(rows, true)}
    `;

    document.getElementById("cfg-ping-btn").onclick = () => startTest("ping", targetProfilesForConfigs(rows));
    document.getElementById("cfg-real-btn").onclick = () => startTest("real", targetProfilesForConfigs(rows));
    document.getElementById("cfg-tune-btn").onclick = () => { showConfigsTune = !showConfigsTune; renderConfigs(); };
    document.getElementById("cfg-history-btn").onclick = () => D.showTestHistory((u) => B.call("connect", { uuid: u }), reloadState, () => appState?.categories || []);
    document.getElementById("cfg-tools-btn").onclick = () => openSmartToolsFor(rows, configsCat);
    const cfgWrapBtn = document.getElementById("cfg-wrap-btn");
    if (cfgWrapBtn) {
      cfgWrapBtn.onclick = async () => {
        const next = !(appState?.settings?.wrapGroupChips === true);
        await saveSettingsPatch({ wrapGroupChips: next });
        renderActiveTab();
      };
    }
    bindScopeChipArrows("cfg");
    document.getElementById("cfg-login-btn").onclick = () => {
      const targets = targetProfilesForConfigs(rows);
      if (targets.length === 0) return MinabToast(T("minab_no_profiles_in_category", "No configs in this scope"));
      const isAll = selCount === 0 && configsCat === "__all__";
      const scopeMsg = selCount > 0
        ? T("minab_credentials_scope_selected", "Applies only to %1$d selected config(s)", selCount)
        : configsCat !== "__all__"
        ? T("minab_credentials_scope_group", "Applies to group: %1$s (%2$d)", scopeLabel(configsCat), targets.length)
        : T("minab_credentials_scope_all_warn", "Warning: Applies to ALL %1$d configs across every group", targets.length);
      D.showCredentials({
        title: T("minab_configs_login_short", "Set User/Pass"),
        scopeSummary: scopeMsg,
        isAllWarning: isAll,
        targetUuids: targets.map((t) => t.uuid),
        state: appState,
        onDone: reloadState,
      });
    };
    document.getElementById("cfg-backup-btn").onclick = () => openBackupOrSharePicker(false, rows);
    document.getElementById("cfg-share-btn").onclick = () => openBackupOrSharePicker(true, rows);

    if (selCount > 0) {
      document.getElementById("cfg-clear-sel").onclick = () => { selectedUuids.clear(); renderConfigs(); };
      document.getElementById("cfg-del-sel").onclick = () => confirmDeleteProfiles(Array.from(selectedUuids), configsCat);
      document.getElementById("cfg-add-grp").onclick = () => pickGroupForSelected(false);
      document.getElementById("cfg-move-grp").onclick = () => pickGroupForSelected(true);
    }

    document.getElementById("cfg-select-all").onclick = () => {
      if (allDisplayedSelected) rows.forEach((r) => selectedUuids.delete(r.uuid));
      else rows.forEach((r) => selectedUuids.add(r.uuid));
      renderConfigs();
    };
    document.getElementById("cfg-sort-btn").onclick = () => D.showSort(appState.settings.sortMode, (m) => B.call("updateSettings", { sortMode: m }).then(reloadState));

    const cInp = document.getElementById("cfg-search");
    cInp.oninput = (e) => { configsSearch = e.target.value; renderHomePreserveSearchFocus("cfg-search", cInp.selectionStart); };
    const cClr = document.getElementById("cfg-search-clear");
    if (cClr) cClr.onclick = () => { configsSearch = ""; renderConfigs(); };

    el.querySelectorAll("[data-cfg-cat]").forEach((b) => {
      b.onclick = () => {
        const name = b.getAttribute("data-cfg-cat");
        configsCat = name;
        selectedUuids.clear();
        const catObj = (appState?.categories || []).find((c) => c.name === name);
        if (catObj && (catObj.isNewGroup || catObj.hasNewConfigs)) {
          catObj.isNewGroup = false;
          catObj.hasNewConfigs = false;
          B.call("markGroupSeen", { name }).catch(() => {});
        }
        renderConfigs();
      };
    });
    document.getElementById("cfg-manage-cats").onclick = () => D.showManageCategories(appState, () => reloadState().then(() => D.showManageCategories(appState, reloadState)));
    const empBtn = document.getElementById("empty-add-btn");
    if (empBtn) empBtn.onclick = openBulkImportOverlay;

    bindTuneHandlers("cfg");
    bindTestPanelHandlers();
    bindServerRowHandlers(el, true, rows, configsCat);
  }

  function targetProfilesForConfigs(rows) {
    if (selectedUuids.size > 0) return appState.profiles.filter((p) => selectedUuids.has(p.uuid));
    return rows;
  }

  function scopeLabel(cat) {
    if (cat === "__favorites__") return T("minab_favorites_tab", "Favorites");
    if (cat === "__active__") return T("minab_active_tab", "Active");
    if (cat === "__inactive__") return T("minab_inactive_tab", "Inactive");
    if (cat === "__all__") return T("minab_all_tab", "All");
    return cat;
  }

  function bindServerRowHandlers(container, isConfigs, rows, currentCat) {
    container.querySelectorAll("[data-sel-uuid]").forEach((cb) => {
      cb.onclick = (e) => {
        e.stopPropagation();
        const u = cb.getAttribute("data-sel-uuid");
        if (cb.checked) selectedUuids.add(u); else selectedUuids.delete(u);
        renderConfigs();
      };
    });
    container.querySelectorAll("[data-star-uuid]").forEach((btn) => {
      btn.onclick = async (e) => {
        e.stopPropagation();
        await B.call("toggleFavorite", { uuid: btn.getAttribute("data-star-uuid") });
        await reloadState();
      };
    });
    container.querySelectorAll("[data-edit-uuid]").forEach((btn) => {
      btn.onclick = (e) => {
        e.stopPropagation();
        const uuid = btn.getAttribute("data-edit-uuid");
        const prof = appState.profiles.find((p) => p.uuid === uuid);
        if (prof?.isNew) { prof.isNew = false; B.call("markProfileSeen", { uuid }).catch(() => {}); }
        openEditConfigOverlay(uuid);
      };
    });
    container.querySelectorAll("[data-row-uuid]").forEach((row) => {
      row.onclick = () => {
        const uuid = row.getAttribute("data-row-uuid");
        const prof = appState.profiles.find((p) => p.uuid === uuid);
        if (!prof) return;
        if (prof.isNew) {
          prof.isNew = false;
          B.call("markProfileSeen", { uuid }).catch(() => {});
          row.querySelector(".new-dot")?.remove();
        }
        if (isConfigs) openSingleActionMenu(prof, currentCat);
        else {
          if (appState.testRunning) return MinabToast(T("minab_connect_locked_toast", "Test in progress"));
          B.call("connect", { uuid });
        }
      };
      row.oncontextmenu = (e) => {
        e.preventDefault();
        const uuid = row.getAttribute("data-row-uuid");
        const prof = appState.profiles.find((p) => p.uuid === uuid);
        if (prof) openSingleActionMenu(prof, currentCat);
      };
    });
  }

  function openSingleActionMenu(prof, currentCat) {
    const conn = appState.connection || {};
    const isActive = conn.activeUuid === prof.uuid && conn.state !== "disconnected";
    const items = [
      { id: "connect", icon: isActive ? I.stop(14) : I.play(14), label: isActive ? T("disconnect", "Disconnect") : T("minab_connect_server", "Connect") },
      { id: "rename", icon: I.edit(14), label: T("win_rename_config", "Rename config") },
      { id: "edit", icon: I.tune(14), label: T("win_edit_ovpn", "Edit config") },
      { id: "creds", icon: I.key(14), label: T("minab_configs_login_btn", "Set User/Pass") },
      { id: "groups", icon: I.folder(14), label: T("minab_manage_groups_for_server", "Manage groups") },
      { id: "ping", icon: I.signal(14), label: T("minab_test_ping", "Ping test") },
      { id: "real", icon: I.flask(14), label: T("minab_real_test_one", "Real test this server") },
      { id: "redetect", icon: I.globe(14), label: T("minab_redetect_btn", "Re-detect IP") },
      { id: "share", icon: I.share(14), label: T("win_export_ovpn", "Share / Export .ovpn") },
      { id: "delete", icon: I.trash(14), label: T("delete", "Delete"), danger: true },
    ];
    D.openModal({
      title: E(prof.name),
      bodyHtml: items
        .map(
          (it) => `<button class="action-sheet-item" data-act="${it.id}" style="${it.danger ? "color:var(--danger);" : ""}"><span style="display:inline-flex;align-items:center;gap:10px;"><span>${it.icon}</span><span>${E(it.label)}</span></span></button>`
        )
        .join(""),
      buttonsHtml: `<button class="btn btn-outline" id="dlg-cancel">${E(T("cancel", "Cancel"))}</button>`,
      onBind: (r) => {
        document.getElementById("dlg-cancel").onclick = D.closeModal;
        r.querySelectorAll("[data-act]").forEach((b) => {
          b.onclick = async () => {
            const act = b.getAttribute("data-act");
            D.closeModal();
            if (act === "connect") B.call("connect", { uuid: prof.uuid });
            else if (act === "rename") {
              D.prompt({
                title: T("win_rename_config", "Rename config"),
                initialValue: prof.name,
                onSubmit: async (name) => {
                  if (name) { await B.call("renameProfile", { uuid: prof.uuid, name }); reloadState(); }
                },
              });
            } else if (act === "edit") openEditConfigOverlay(prof.uuid);
            else if (act === "creds") {
              D.showCredentials({
                title: T("minab_configs_login_short", "Set User/Pass"),
                scopeSummary: T("minab_credentials_scope_single", "Config: %1$s", prof.name),
                isAllWarning: false,
                targetUuids: [prof.uuid],
                initialUser: prof.username || "",
                state: appState,
                onDone: reloadState,
              });
            } else if (act === "groups") D.showManageGroupsForServer(prof, appState, reloadState);
            else if (act === "ping") B.call("pingSingle", { uuid: prof.uuid }).then((r2) => { MinabToast(r2.result || "Done"); reloadState(); });
            else if (act === "real") startTest("real", [prof]);
            else if (act === "redetect") B.call("redetectIp", { uuids: [prof.uuid] });
            else if (act === "share") B.call("exportSingleOvpn", { uuid: prof.uuid });
            else if (act === "delete") confirmDeleteProfiles([prof.uuid], currentCat);
          };
        });
      },
    });
  }

  function confirmDeleteProfiles(uuids, currentCat) {
    const inCustomGroup = currentCat && !currentCat.startsWith("__") && currentCat !== "Uncategorized";
    if (inCustomGroup) {
      D.openModal({
        title: T("minab_delete_confirm_title", "Confirm deletion"),
        bodyHtml: `<div style="line-height:1.5;margin-bottom:8px;">${E(T("minab_delete_selected_group_confirm", "Remove %1$d server(s) from \"%2$s\" only, or delete permanently from all groups?", uuids.length, currentCat))}</div>`,
        buttonsHtml: `
          <button class="btn btn-outline" id="del-cancel">${E(T("cancel", "Cancel"))}</button>
          <button class="btn btn-outline" id="del-grp">${E(T("minab_remove_from_group_short", "Remove from %1$s", currentCat))}</button>
          <button class="btn btn-danger-outline" id="del-perm">${E(T("minab_delete_permanently", "Delete permanently"))}</button>
        `,
        onBind: () => {
          document.getElementById("del-cancel").onclick = D.closeModal;
          document.getElementById("del-grp").onclick = async () => {
            D.closeModal();
            await B.call("deleteProfiles", { uuids, fromGroup: currentCat });
            selectedUuids.clear();
            reloadState();
          };
          document.getElementById("del-perm").onclick = async () => {
            D.closeModal();
            await B.call("deleteProfiles", { uuids });
            selectedUuids.clear();
            reloadState();
          };
        },
      });
    } else {
      D.confirm({
        title: T("minab_delete_confirm_title", "Confirm deletion"),
        message: `${T("minab_delete_permanently", "Delete permanently")}: ${uuids.length}?`,
        danger: true,
        positiveText: T("delete", "Delete"),
        onConfirm: async () => {
          await B.call("deleteProfiles", { uuids });
          selectedUuids.clear();
          reloadState();
        },
      });
    }
  }

  function pickGroupForSelected(isMove) {
    const cats = (appState.categories || []).map((c) => c.name).filter((c) => c !== "Uncategorized");
    const opts = [
      { value: "__new__", label: `+ ${T("minab_import_create_group", "Create new group…")}` },
      ...cats.map((c) => ({ value: c, label: c })),
    ];
    D.picker({
      title: isMove ? T("minab_move_to_group_title", "Move selected servers") : T("minab_add_to_group_title", "Add selected servers to group"),
      options: opts,
      onSelect: async (opt) => {
        if (opt.value === "__new__") {
          D.prompt({
            title: T("minab_new_group", "New group"),
            onSubmit: async (g) => {
              if (!g) return;
              await B.call(isMove ? "moveToGroup" : "addToGroup", { uuids: Array.from(selectedUuids), group: g });
              selectedUuids.clear();
              reloadState();
            },
          });
        } else {
          await B.call(isMove ? "moveToGroup" : "addToGroup", { uuids: Array.from(selectedUuids), group: opt.value });
          selectedUuids.clear();
          reloadState();
        }
      },
    });
  }

  function openBackupOrSharePicker(isShare, rows) {
    const opts = [];
    if (selectedUuids.size > 0)
      opts.push({ value: "selected", label: T("minab_configs_backup_scope_selected", "Selected configs (%1$d)", selectedUuids.size), uuids: Array.from(selectedUuids), labelText: "Selected" });
    if (configsCat !== "__all__")
      opts.push({ value: "group", label: T("minab_configs_backup_scope_group", "Current group: %1$s (%2$d)", scopeLabel(configsCat), rows.length), uuids: rows.map((r) => r.uuid), labelText: scopeLabel(configsCat) });
    opts.push({ value: "all", label: T("minab_configs_backup_scope_all", "All configs (%1$d)", appState.profiles.length), uuids: appState.profiles.map((p) => p.uuid), labelText: "All" });

    D.picker({
      title: isShare ? T("minab_configs_share_short", "Share") : T("minab_configs_backup_scope_title", "Back up configs"),
      options: opts,
      onSelect: async (o) => {
        try {
          const res = await B.call("saveBackup", { scopeType: o.value, scopeLabel: o.labelText, uuids: o.uuids, isShare });
          if (res.saved) MinabToast(`Saved ${res.count} configs`);
          else if (res.error) MinabToast(res.error);
        } catch (err) {
          MinabToast(err?.message || String(err));
        }
      },
    });
  }

  async function startTest(type, targets) {
    if (!targets || targets.length === 0) return MinabToast(T("minab_no_profiles_in_category", "No servers to test"));
    showHomeTune = false;
    showConfigsTune = false;
    testPanel.dismissed = false;
    if (type === "ping") {
      await B.call("startPingTest", { uuids: targets.map((x) => x.uuid) });
    } else {
      const res = await B.call("startRealTest", { uuids: targets.map((x) => x.uuid) });
      if (res.adminRequired) {
        D.confirm({
          title: T("win_relaunch_admin", "Run as Admin"),
          message: T("win_admin_banner", "Administrator access is required to create the Wintun VPN adapter."),
          positiveText: T("win_relaunch_admin", "Run as Admin"),
          onConfirm: () => B.call("restartAsAdmin", { pendingArg: "--realtest" }),
        });
      }
    }
    renderActiveTab();
  }

  function openSmartToolsFor(rows, curCat) {
    D.showSmartTools(appState, {
      redetect: () => {
        const uncat = appState.profiles.filter((p) => (p.groups || []).length === 1 && p.groups[0] === "Uncategorized");
        const opts = [];
        if (selectedUuids.size > 0) opts.push({ value: "sel", label: T("minab_redetect_scope_selected", "Selected (%1$d)", selectedUuids.size), uuids: Array.from(selectedUuids) });
        if (curCat !== "__all__") opts.push({ value: "grp", label: T("minab_redetect_scope_group", "Group: %1$s (%2$d)", scopeLabel(curCat), rows.length), uuids: rows.map((r) => r.uuid) });
        if (uncat.length > 0) opts.push({ value: "uncat", label: T("minab_redetect_scope_uncat", "Uncategorized (%1$d)", uncat.length), uuids: uncat.map((r) => r.uuid) });
        opts.push({ value: "all", label: T("minab_redetect_scope_all", "All configs (%1$d)", appState.profiles.length), uuids: appState.profiles.map((p) => p.uuid) });
        D.picker({
          title: T("minab_redetect_title", "Re-detect IP countries"),
          options: opts,
          onSelect: (o) => B.call("redetectIp", { uuids: o.uuids }),
        });
      },
      cleanEmpty: () => D.showCleanEmptyDialog(appState, reloadState),
      dedup: () => {
        const d = appState.maintenance?.duplicateCount || 0;
        if (d === 0) return MinabToast(T("minab_no_duplicates", "No duplicate servers found."));
        D.confirm({
          title: T("minab_remove_duplicates", "Remove duplicates"),
          message: T("minab_smart_dedup_confirm", "Merge %1$d duplicate config(s)? Their group memberships and stars will be preserved.", d),
          positiveText: T("minab_remove_duplicates", "Remove duplicates"),
          onConfirm: async () => {
            const res = await B.call("smartDeduplicate");
            MinabToast(T("minab_duplicates_removed", "Removed %1$d duplicates.", res.removed || 0));
            reloadState();
          },
        });
      },
      dead: () => D.showDeadServersDialog(reloadState),
      failed: () => D.showDeleteFailedDialog(appState, reloadState),
      categories: () => D.showManageCategories(appState, reloadState),
    });
  }

  // --- GRAPH TAB ---
  async function renderGraph() {
    const el = document.getElementById("tab-graph");
    if (!appState) return;
    graphCache = await B.call("getGraphData", { period: graphPeriod });
    const conn = appState.connection || {};
    const buckets = graphCache.buckets || [];
    const curIdx = buckets.findIndex((b) => b.current);
    const selBucket = graphSelectedIdx >= 0 && buckets[graphSelectedIdx] ? buckets[graphSelectedIdx] : null;

    el.innerHTML = `
      <div class="card">
        <div class="settings-card-title">${E(T("minab_graph_live_card_title", "Live connection speed"))}</div>
        <div class="graph-speed-grid">
          <div class="graph-speed-box">
            <div style="font-size:10.5px;color:var(--text-secondary);">${E(T("minab_graph_download", "Download"))}</div>
            <div style="font-size:15px;font-weight:700;color:var(--connected);" id="gr-down">↓ ${MinabCharts.formatSpeedBps(conn.downBps)}</div>
            <div style="font-size:10.5px;color:var(--text-secondary);" id="gr-down-tot">${MinabCharts.formatBytes(conn.downBytes)}</div>
          </div>
          <div class="graph-speed-box">
            <div style="font-size:10.5px;color:var(--text-secondary);">${E(T("minab_graph_upload", "Upload"))}</div>
            <div style="font-size:15px;font-weight:700;color:var(--indigo);" id="gr-up">↑ ${MinabCharts.formatSpeedBps(conn.upBps)}</div>
            <div style="font-size:10.5px;color:var(--text-secondary);" id="gr-up-tot">${MinabCharts.formatBytes(conn.upBytes)}</div>
          </div>
        </div>
      </div>

      <div class="card">
        <div class="settings-card-title">${E(T("minab_data_used", "Data used"))}</div>
        <div class="theme-segment" style="margin-top:4px;">
          <button class="theme-opt ${graphPeriod === "daily" ? "active" : ""}" data-gp="daily">${E(T("minab_data_daily", "Daily"))}</button>
          <button class="theme-opt ${graphPeriod === "weekly" ? "active" : ""}" data-gp="weekly">${E(T("minab_data_weekly", "Weekly"))}</button>
          <button class="theme-opt ${graphPeriod === "monthly" ? "active" : ""}" data-gp="monthly">${E(T("minab_data_monthly", "Monthly"))}</button>
        </div>
        <div class="graph-bars-wrap" id="graph-bars-scroll"><div id="graph-bars"></div></div>
        <div class="graph-footer">
          <span style="color:var(--text-secondary);font-weight:700;">${E(T("minab_data_total", "Total: %1$s", MinabCharts.formatBytes(graphCache.totalBytes)))}</span>
          <span style="flex:1;text-align:center;" id="gr-sel-detail">${selBucket ? `${E(selBucket.detail)} (${MinabCharts.formatBytes(selBucket.bytes)})` : ""}</span>
          <button class="btn btn-outline btn-sm" id="gr-jump-now" title="${E(T("minab_jump_today", "Jump to current period"))}">${I.fastForward(13)} <span>${E(T("minab_today_btn", "Today"))}</span></button>
        </div>
      </div>

      <div style="display:flex;align-items:center;justify-content:space-between;margin:8px 2px 10px;">
        <span style="font-weight:700;font-size:13.5px;">${E(T("minab_live_speed", "Live speed"))}</span>
        <div style="display:flex;align-items:center;gap:14px;">
          <span style="font-size:11.5px;color:var(--text-secondary);font-weight:600;">↓ ${E(T("minab_graph_download", "Download"))} · ↑ ${E(T("minab_graph_upload", "Upload"))}</span>
          <label style="display:flex;align-items:center;gap:6px;font-size:12px;color:var(--text-secondary);cursor:pointer;">
            <input type="checkbox" id="gr-log-cb" ${graphLogScale ? "checked" : ""} style="accent-color:var(--indigo);" />
            <span>${E(T("use_logarithmic_scale", "Logarithmic scale"))}</span>
          </label>
        </div>
      </div>

      <div class="speed-grid">
        <div class="card speed-chart-card"><div class="speed-chart-title"><span>${E(T("last5minutes", "Last 5 minutes"))}</span></div><canvas class="speed-canvas" id="sc-min5"></canvas></div>
        <div class="card speed-chart-card"><div class="speed-chart-title"><span>${E(T("avgmin", "Minute average"))}</span></div><canvas class="speed-canvas" id="sc-min1"></canvas></div>
        <div class="card speed-chart-card"><div class="speed-chart-title"><span>${E(T("avghour", "Hourly average"))}</span></div><canvas class="speed-canvas" id="sc-hour"></canvas></div>
      </div>
    `;

    el.querySelectorAll("[data-gp]").forEach((b) => {
      b.onclick = () => { graphPeriod = b.getAttribute("data-gp"); graphSelectedIdx = -1; renderGraph(); };
    });
    const scrollBox = document.getElementById("graph-bars-scroll");
    MinabCharts.renderUsageBars(document.getElementById("graph-bars"), buckets, graphSelectedIdx >= 0 ? graphSelectedIdx : curIdx, (idx, b) => {
      graphSelectedIdx = idx;
      renderGraph();
    });
    document.getElementById("gr-jump-now").onclick = () => {
      graphSelectedIdx = curIdx;
      renderGraph().then(() => {
        const box = document.getElementById("graph-bars-scroll");
        if (box) box.scrollLeft = box.scrollWidth;
      });
    };
    if (scrollBox && graphSelectedIdx === -1) scrollBox.scrollLeft = scrollBox.scrollWidth;
    document.getElementById("gr-log-cb").onchange = (e) => { graphLogScale = e.target.checked; renderGraphCanvases(); };
    renderGraphCanvases();
  }

  function renderGraphCanvases() {
    if (!graphCache) return;
    MinabCharts.renderSpeedLine(document.getElementById("sc-min1"), graphCache.min1, graphLogScale);
    MinabCharts.renderSpeedLine(document.getElementById("sc-min5"), graphCache.min5, graphLogScale);
    MinabCharts.renderSpeedLine(document.getElementById("sc-hour"), graphCache.hour, graphLogScale);
  }

  // --- SETTINGS TAB ---
  function renderSettings() {
    const el = document.getElementById("tab-settings");
    if (!appState) return;
    const s = appState.settings;
    const langObj = LANG_OPTIONS.find((x) => x.value === s.language) || LANG_OPTIONS[0];
    const defProf = appState.profiles.find((p) => p.uuid === s.defaultVpnUuid);
    const sw = (on) => `<span class="switch ${on ? "on" : ""}"></span>`;

    el.innerHTML = `
      <div class="settings-grid">
        <div class="card">
          <div class="settings-card-title">${E(T("minab_appearance_category", "Appearance"))}</div>
          <div style="font-size:12px;font-weight:600;color:var(--text-secondary);">${E(T("minab_theme_title", "Theme"))}</div>
          <div class="theme-segment">
            <button class="theme-opt ${s.themeMode === 0 ? "active" : ""}" data-th="0">${E(T("minab_theme_auto_short", "Auto"))}</button>
            <button class="theme-opt ${s.themeMode === 1 ? "active" : ""}" data-th="1">${E(T("minab_theme_light_short", "Light"))}</button>
            <button class="theme-opt ${s.themeMode === 2 ? "active" : ""}" data-th="2">${E(T("minab_theme_dark_short", "Dark"))}</button>
          </div>
          <div class="setting-row" id="set-lang-row">
            <div class="setting-info">
              <div class="setting-title">${E(T("minab_language_title", "Language"))}</div>
              <div class="setting-sub">${E(langObj.label)}</div>
            </div>
            <img class="chip-flag" src="assets/flags/${E(langObj.flag)}.svg" onerror="this.src='assets/flags/globe.svg'" />
          </div>
          <div class="setting-row" data-bool="wrapGroupChips">
            <div class="setting-info">
              <div class="setting-title">${E(T("minab_wrap_groups_title", "Multi-row group chips"))}</div>
              <div class="setting-sub">${E(T("minab_wrap_groups_hint", "Wrap server groups across multiple rows instead of scrolling"))}</div>
            </div>
            ${sw(s.wrapGroupChips === true)}
          </div>
        </div>

        <div class="card">
          <div class="settings-card-title">${E(T("minab_settings_cat_privacy", "Network & Privacy"))}</div>
          <div class="setting-row" data-bool="encryptProfiles"><div class="setting-info"><div class="setting-title">${E(T("encrypt_profiles", "Encrypt saved credentials (DPAPI)"))}</div><div class="setting-sub">${E(T("win_encrypt_profiles_summary", "Protects saved usernames and passwords using Windows user DPAPI"))}</div></div>${sw(s.encryptProfiles)}</div>
          <div class="setting-row" data-bool="useSystemProxy"><div class="setting-info"><div class="setting-title">${E(T("use_system_proxy", "Use system proxy"))}</div><div class="setting-sub">${E(T("win_use_system_proxy_summary", "Use Windows system HTTP/HTTPS proxy settings during checks"))}</div></div>${sw(s.useSystemProxy)}</div>
          <div class="setting-row" data-bool="screenOffPause"><div class="setting-info"><div class="setting-title">${E(T("win_sleep_pause_title", "Pause VPN on system sleep"))}</div><div class="setting-sub">${E(T("win_sleep_pause_summary", "Disconnect cleanly before Windows sleeps and reconnect after wake"))}</div></div>${sw(s.screenOffPause)}</div>
        </div>

        <div class="card">
          <div class="settings-card-title">${E(T("minab_settings_cat_connection", "Connection & Smart VPN"))}</div>
          ${(() => {
            const mode = s.perAppMode || "off";
            const paths = s.perAppPaths || [];
            const st = appState.connection?.splitTunnel || {};
            const isConn = appState.connection?.state === "connected";
            let statusCls = "";
            let statusLabel = T("win_perapp_status_all", "All traffic");
            if (mode !== "off") {
              if (st.active && isConn) {
                statusCls = "live";
                const pkts = (st.tcpCount || 0) + (st.udpCount || 0);
                statusLabel = pkts > 0
                  ? `Active · ${paths.length} app(s) · ${pkts} flows`
                  : `Active · ${paths.length} app(s)`;
              } else {
                statusCls = "ready";
                statusLabel = paths.length > 0
                  ? (isConn ? "Reconnect to apply" : `Ready · ${paths.length} app(s)`)
                  : "Pick .exe apps";
              }
            }
            const explainer = mode === "include"
              ? (paths.length > 0
                ? T("win_perapp_explain_include_on", `Only the ${paths.length} app(s) listed below use VPN. All other Windows apps connect directly.`)
                : T("win_perapp_explain_include_empty", "Add at least one .exe below — ONLY those apps will use VPN."))
              : mode === "exclude"
              ? (paths.length > 0
                ? T("win_perapp_explain_exclude_on", `All Windows apps use VPN EXCEPT the ${paths.length} app(s) listed below (they connect directly).`)
                : T("win_perapp_explain_exclude_empty", "Add .exe apps below that should skip VPN and connect directly."))
              : T("win_perapp_explain_off", "Normal VPN mode: every app on Windows routes through the VPN tunnel when connected.");
            return `
              <div class="perapp-card">
                <div class="perapp-head">
                  <div class="perapp-title-wrap">
                    <span class="setting-title" style="margin:0;">${E(T("win_perapp_title", "Per-App VPN (.exe split tunnel)"))}</span>
                    <button type="button" class="perapp-help-btn" id="perapp-help-btn" title="${E(T("win_perapp_help_title", "How Per-App VPN works"))}">${I.info(13)}</button>
                  </div>
                  <span class="perapp-status-pill ${statusCls}">${E(statusLabel)}</span>
                </div>
                <div class="perapp-mode-grid" id="perapp-mode-seg">
                  ${[
                    ["off", T("win_perapp_mode_off", "All apps"), T("win_perapp_mode_off_sub", "Entire PC uses VPN")],
                    ["include", T("win_perapp_include", "Only selected"), T("win_perapp_include_sub", "VPN for listed .exe only")],
                    ["exclude", T("win_perapp_exclude", "Bypass selected"), T("win_perapp_exclude_sub", "Skip VPN for listed .exe")],
                  ].map(([m, lbl, sub]) => `
                    <button type="button" class="perapp-mode-btn ${mode === m ? "active" : ""}" data-perapp-mode="${m}">
                      <div class="perapp-mode-top">
                        <span class="perapp-mode-name">${E(lbl)}</span>
                        ${mode === m ? `<span class="perapp-mode-check">✓</span>` : ""}
                      </div>
                      <span class="perapp-mode-desc">${E(sub)}</span>
                    </button>`).join("")}
                </div>
                <div class="perapp-explainer">${E(explainer)}</div>
                ${mode !== "off" ? `
                  <div class="perapp-actions">
                    <button type="button" class="btn btn-primary btn-sm" id="perapp-add-exe" style="flex:1;min-width:118px;">+ ${E(T("win_perapp_browse", "Browse .exe"))}</button>
                    <button type="button" class="btn btn-outline btn-sm" id="perapp-pick-running" style="flex:1;min-width:125px;">${E(T("win_perapp_running", "Running apps"))}</button>
                    ${paths.length > 0 ? `<button type="button" class="btn btn-danger-outline btn-sm" id="perapp-clear-all" title="Clear list">${I.trash(13)}</button>` : ""}
                  </div>
                  <div class="perapp-app-list">
                    ${paths.length === 0
                      ? `<div class="setting-sub" style="padding:8px 4px;text-align:center;">${E(T("win_perapp_empty", "No .exe apps added yet. Browse or pick from running apps."))}</div>`
                      : paths.map((p, i) => {
                          const base = p.split(/[\\/]/).pop() || p;
                          return `
                            <div class="perapp-app-row">
                              <span class="perapp-app-badge">${E((base[0] || "A").toUpperCase())}</span>
                              <div class="perapp-app-meta">
                                <div class="perapp-app-name">${E(base)}</div>
                                <div class="perapp-app-path">${E(p)}</div>
                              </div>
                              <button type="button" class="chip-btn" data-perapp-rm="${i}" title="Remove">×</button>
                            </div>`;
                        }).join("")}
                  </div>
                  ${mode === "include" ? `
                    <div class="setting-row" data-bool="perAppRouteDns" style="border-bottom:none;padding:9px 0 2px;margin-top:6px;">
                      <div class="setting-info">
                        <div class="setting-title" style="font-size:12px;">${E(T("win_perapp_route_dns", "Route app DNS through VPN"))}</div>
                        <div class="setting-sub">${E(T("win_perapp_route_dns_sub", "Prevents ISP DNS blocking for selected apps"))}</div>
                      </div>
                      ${sw(s.perAppRouteDns !== false)}
                    </div>` : ""}
                  ${st.error ? `<div class="banner banner-admin" style="margin-top:8px;margin-bottom:0;font-size:11.5px;">${E(st.error)}</div>` : ""}
                ` : ""}
              </div>`;
          })()}
          <div class="setting-row" id="set-bypass-row">
            <div class="setting-info"><div class="setting-title">${E(T("win_route_bypass_title", "Route Bypass (Split Tunneling)"))}</div><div class="setting-sub">${(s.bypassRoutes || []).length} rule(s)</div></div>
            <span>›</span>
          </div>
          <div class="setting-row" data-bool="autoFailover"><div class="setting-info"><div class="setting-title">${E(T("minab_settings_failover_short", "Auto-failover"))}</div><div class="setting-sub">${E(T("minab_failover_summary", "Switch up to 3 healthy backups on drop while Minab is open"))}</div></div>${sw(s.autoFailover)}</div>
          <div class="setting-row" data-bool="netChangeReconnect"><div class="setting-info"><div class="setting-title">${E(T("netchange", "Reconnect on network change"))}</div><div class="setting-sub">${E(T("win_netchange_summary", "Automatically reconnect when switching between Wi-Fi and Ethernet networks"))}</div></div>${sw(s.netChangeReconnect)}</div>
          <div class="setting-row" data-bool="showSpeedNotification"><div class="setting-info"><div class="setting-title">${E(T("minab_show_speed_notification", "Show speed in System Tray tooltip"))}</div><div class="setting-sub">${E(T("win_speed_tray_summary", "Display live download and upload speed when hovering the tray icon"))}</div></div>${sw(s.showSpeedNotification)}</div>
          <div class="setting-row" data-bool="showConnectionPopup"><div class="setting-info"><div class="setting-title">${E(T("minab_conn_popup_title", "Connection pop-up alert"))}</div><div class="setting-sub">${E(T("win_conn_popup_summary", "Show a brief pop-up near the taskbar clock when VPN connects or disconnects"))}</div></div>${sw(s.showConnectionPopup !== false)}</div>
          <div class="setting-row" data-bool="playConnectionSound"><div class="setting-info"><div class="setting-title">${E(T("minab_conn_sound_title", "Connection sound chime"))}</div><div class="setting-sub">${E(T("minab_conn_sound_summary", "Play a short gentle chime when VPN connects or disconnects"))}</div></div>${sw(s.playConnectionSound === true)}</div>
          <div class="setting-row" id="set-defvpn-row"><div class="setting-info"><div class="setting-title">${E(T("defaultvpn", "Default VPN"))}</div><div class="setting-sub">${E(defProf ? defProf.name : T("win_settings_default_vpn_none", "Not set (click to choose)"))}</div></div><span>›</span></div>
          <div class="setting-row" data-bool="keepVpnConnected"><div class="setting-info"><div class="setting-title">${E(T("keep_vpn_connected", "Connect on startup"))}</div><div class="setting-sub">${E(T("keep_vpn_connected_summary", ""))}</div></div>${sw(s.keepVpnConnected)}</div>
          <div class="setting-row" data-bool="startWithWindows"><div class="setting-info"><div class="setting-title">${E(T("win_start_with_windows", "Start with Windows"))}</div><div class="setting-sub">${E(T("win_start_with_windows_summary", "Launch Minab OpenVPN automatically at sign-in"))}</div></div>${sw(s.startWithWindows)}</div>
          <div class="setting-row" data-bool="minimizeToTray"><div class="setting-info"><div class="setting-title">${E(T("win_minimize_to_tray", "Minimize to System Tray"))}</div><div class="setting-sub">${E(T("win_minimize_to_tray_summary", "Keep VPN running quietly in the taskbar tray when closed"))}</div></div>${sw(s.minimizeToTray)}</div>
          <div class="setting-row" data-bool="floatingWidgetEnabled"><div class="setting-info"><div class="setting-title">${E(T("win_floating_widget", "Floating Desktop Widget"))}</div><div class="setting-sub">${E(T("win_floating_widget_summary", "Show compact always-on-top mini orb & live speed card"))}</div></div>${sw(s.floatingWidgetEnabled)}</div>
          <div class="setting-row" id="set-shortcut-row"><div class="setting-info"><div class="setting-title">${E(T("win_create_shortcut", "Create Desktop Shortcut"))}</div><div class="setting-sub">${E(T("win_create_shortcut_summary", "Pin Minab OpenVPN launcher icon on your Desktop"))}</div></div><span style="color:var(--indigo);">${I.pin(15)}</span></div>
          <div class="setting-row" id="set-assoc-row"><div class="setting-info"><div class="setting-title">${E(T("win_assoc_ovpn", "Open .ovpn files with Minab OpenVPN"))}</div><div class="setting-sub">${E(T("win_assoc_ovpn_summary", "Double-click .ovpn configs in Explorer to import directly"))}</div></div><span style="color:var(--indigo);">${I.file(15)}</span></div>
        </div>

        <div style="display:flex;flex-direction:column;gap:12px;">
          <div class="card" style="margin-bottom:0;">
            <div class="setting-row" id="set-adv-toggle" style="border:none;padding:2px 0;">
              <div class="setting-info"><div class="settings-card-title" style="margin:0;">${E(T("minab_settings_cat_advanced", "Advanced"))}</div><div class="setting-sub">${E(T("minab_settings_cat_advanced_hint", "OpenVPN engine, tools & folders"))}</div></div>
              <span>${advancedOpen ? "▲" : "▼"}</span>
            </div>
            ${advancedOpen ? `
              <div class="setting-row" data-bool="showLogWindow"><div class="setting-info"><div class="setting-title">${E(T("show_log_window", "Show log window on connect"))}</div></div>${sw(s.showLogWindow)}</div>
              <div class="setting-row" id="set-ovpn-exe"><div class="setting-info"><div class="setting-title">${E(T("win_openvpn_path_title", "OpenVPN Engine Path"))}</div><div class="setting-sub">${E(s.customOpenVpnPath || T("win_openvpn_path_bundled", "Bundled OpenVPN 2.6.23 + Wintun"))}</div></div><span style="color:var(--indigo);">${I.folder(15)}</span></div>
              <div class="setting-row" id="set-ossl-row"><div class="setting-info"><div class="setting-title">${E(T("osslspeedtest", "OpenSSL Speed Test"))}</div></div><span style="color:var(--indigo);">${I.bolt(15)}</span></div>
              <div class="setting-row" id="set-data-dir"><div class="setting-info"><div class="setting-title">${E(T("win_open_data_folder", "Open Data Folder"))}</div><div class="setting-sub">${E(T("win_open_data_folder_summary", "Inspect stored configs, test history & diagnostics"))}</div></div><span style="color:var(--indigo);">${I.folder(15)}</span></div>
            ` : ""}
          </div>

          <div class="card" style="margin-bottom:0;">
            <div class="settings-card-title">${E(T("minab_settings_cat_help", "Help & Diagnostics"))}</div>
            <div class="setting-row" id="set-upd-row"><div class="setting-info"><div class="setting-title">${E(T("minab_check_update", "Check for updates"))}</div><div class="setting-sub">${E(updateResult?.updateAvailable ? T("minab_update_available_short", "Update available: %1$s", updateResult.latestTag) : T("minab_check_update_summary", "Check GitHub for newer Minab releases & changelog"))}</div></div><span style="color:var(--indigo);">${I.refresh(15)}</span></div>
            <div class="setting-row" id="set-faq-row"><div class="setting-info"><div class="setting-title">${E(T("faq", "FAQ"))}</div><div class="setting-sub">${E(T("minab_faq_settings_summary", "Guides on import, groups, Real Test & troubleshooting"))}</div></div><span style="color:var(--indigo);">${I.help(15)}</span></div>
            <div class="setting-row" id="set-ovpnlog-row"><div class="setting-info"><div class="setting-title">${E(T("openvpn_log", "OpenVPN Log"))}</div><div class="setting-sub">${E(T("minab_openvpn_log_summary", "Live OpenVPN engine connection events"))}</div></div><span style="color:var(--indigo);">${I.terminal(15)}</span></div>
            <div class="setting-row" id="set-diag-row"><div class="setting-info"><div class="setting-title">${E(T("minab_diag_title", "Diagnostics & Debug Logs"))}</div><div class="setting-sub">${E(appState.hasSavedCrash ? T("minab_crash_report_summary_pending", "Crash available · click to inspect") : T("win_crash_report_summary_clean", "No crashes recorded · click to view recent activity log"))}</div></div><span style="color:var(--indigo);">${I.bug(15)}</span></div>
          </div>
        </div>
      </div>
    `;

    el.querySelectorAll("[data-th]").forEach((b) => {
      b.onclick = async () => {
        const m = Number(b.getAttribute("data-th"));
        await saveSettingsPatch({ themeMode: m });
        applyTheme(m, true);
        renderSettings();
      };
    });
    document.getElementById("perapp-help-btn")?.addEventListener("click", () => {
      D.openModal({
        title: T("win_perapp_help_title", "How Per-App VPN works"),
        bodyHtml: `
          <div style="display:flex;flex-direction:column;gap:9px;font-size:12.5px;line-height:1.55;">
            <div class="perapp-app-row" style="align-items:flex-start;flex-direction:column;gap:3px;">
              <strong>${E(T("win_perapp_mode_off", "All apps"))}</strong>
              <span style="color:var(--text-secondary);">${E(T("win_perapp_help_off", "Every program on Windows uses the VPN connection normally."))}</span>
            </div>
            <div class="perapp-app-row" style="align-items:flex-start;flex-direction:column;gap:3px;">
              <strong style="color:var(--indigo);">${E(T("win_perapp_include", "Only selected"))}</strong>
              <span style="color:var(--text-secondary);">${E(T("win_perapp_help_include", "Only the .exe programs in your list go through the VPN tunnel. Everything else uses your direct internet. Note: Reconnect VPN if switching into/out of this mode."))}</span>
            </div>
            <div class="perapp-app-row" style="align-items:flex-start;flex-direction:column;gap:3px;">
              <strong style="color:var(--busy);">${E(T("win_perapp_exclude", "Bypass selected"))}</strong>
              <span style="color:var(--text-secondary);">${E(T("win_perapp_help_exclude", "Every program uses VPN EXCEPT the .exe programs in your list, which connect directly without VPN."))}</span>
            </div>
          </div>
        `,
        buttonsHtml: `<button class="btn btn-primary" id="dlg-c">${E(T("close", "Got it"))}</button>`,
        onBind: () => { document.getElementById("dlg-c").onclick = D.closeModal; },
      });
    });
    el.querySelectorAll("[data-perapp-mode]").forEach((b) => {
      b.onclick = async () => {
        const nextMode = b.getAttribute("data-perapp-mode") || "off";
        await saveSettingsPatch({ perAppMode: nextMode });
        renderSettings();
      };
    });
    const addExeBtn = document.getElementById("perapp-add-exe");
    if (addExeBtn) {
      addExeBtn.onclick = async () => {
        const picked = await B.call("pickExeFile");
        if (picked?.cancelled || !Array.isArray(picked?.paths) || picked.paths.length === 0) return;
        const merged = Array.from(new Set([...(appState.settings.perAppPaths || []), ...picked.paths]));
        await saveSettingsPatch({ perAppPaths: merged });
        renderSettings();
      };
    }
    const clearAllBtn = document.getElementById("perapp-clear-all");
    if (clearAllBtn) {
      clearAllBtn.onclick = async () => {
        await saveSettingsPatch({ perAppPaths: [] });
        renderSettings();
      };
    }
    const pickRunBtn = document.getElementById("perapp-pick-running");
    if (pickRunBtn) {
      pickRunBtn.onclick = async () => {
        const data = await B.call("listRunningApps");
        const apps = data?.apps || [];
        let q = "";
        const pendingAdd = new Set();
        const existingSet = new Set((appState.settings.perAppPaths || []).map((x) => x.toLowerCase()));
        D.openModal({
          title: T("win_perapp_running", "Running apps"),
          bodyHtml: `
            <input class="input" id="runapp-search" placeholder="${E(T("minab_search_hint", "Search…"))}" style="margin-bottom:8px;" />
            <div class="perapp-app-list" id="runapp-list" style="max-height:300px;"></div>
          `,
          buttonsHtml: `
            <button class="btn btn-outline" id="dlg-c">${E(T("cancel", "Cancel"))}</button>
            <button class="btn btn-primary" id="dlg-add-run">${E(T("minab_add_selected", "Add selected"))} (0)</button>
          `,
          onBind: () => {
            document.getElementById("dlg-c").onclick = D.closeModal;
            const addBtn = document.getElementById("dlg-add-run");
            const updateBtnLabel = () => {
              if (addBtn) {
                addBtn.textContent = `${T("minab_add_selected", "Add selected")} (${pendingAdd.size})`;
                addBtn.disabled = pendingAdd.size === 0;
              }
            };
            updateBtnLabel();
            const renderList = () => {
              const box = document.getElementById("runapp-list");
              const ql = q.toLowerCase();
              const filtered = apps.filter((a) => !ql || a.name.toLowerCase().includes(ql) || (a.title || "").toLowerCase().includes(ql) || a.path.toLowerCase().includes(ql));
              box.innerHTML = filtered.length === 0
                ? `<div class="setting-sub">${E(T("minab_no_matches_in_category", "No matching apps"))}</div>`
                : filtered.map((a, idx) => {
                  const lp = a.path.toLowerCase();
                  const already = existingSet.has(lp);
                  const checked = already || pendingAdd.has(a.path);
                  return `
                    <label class="perapp-app-row" style="cursor:${already ? "default" : "pointer"};opacity:${already ? "0.68" : "1"};">
                      <input type="checkbox" data-runapp-cb="${idx}" ${checked ? "checked" : ""} ${already ? "disabled" : ""} style="accent-color:var(--indigo);width:16px;height:16px;" />
                      <div class="perapp-app-meta">
                        <div class="perapp-app-name">${E(a.title ? `${a.name} — ${a.title}` : a.name)}</div>
                        <div class="perapp-app-path">${E(a.path)}</div>
                      </div>
                      ${already ? `<span class="chip-btn" style="color:var(--connected);font-size:11px;">Added</span>` : ""}
                    </label>`;
                }).join("");
              box.querySelectorAll("[data-runapp-cb]").forEach((cb) => {
                cb.onchange = () => {
                  const chosen = filtered[parseInt(cb.getAttribute("data-runapp-cb"), 10)];
                  if (!chosen) return;
                  if (cb.checked) pendingAdd.add(chosen.path);
                  else pendingAdd.delete(chosen.path);
                  updateBtnLabel();
                };
              });
            };
            renderList();
            document.getElementById("runapp-search").oninput = (ev) => { q = ev.target.value; renderList(); };
            if (addBtn) {
              addBtn.onclick = async () => {
                if (pendingAdd.size === 0) return;
                const merged = Array.from(new Set([...(appState.settings.perAppPaths || []), ...pendingAdd]));
                await saveSettingsPatch({ perAppPaths: merged });
                D.closeModal();
                renderSettings();
              };
            }
          },
        });
      };
    }
    el.querySelectorAll("[data-perapp-rm]").forEach((rmBtn) => {
      rmBtn.onclick = async () => {
        const idx = parseInt(rmBtn.getAttribute("data-perapp-rm"), 10);
        const next = (appState.settings.perAppPaths || []).filter((_, i) => i !== idx);
        await saveSettingsPatch({ perAppPaths: next });
        renderSettings();
      };
    });
    el.querySelectorAll("[data-bool]").forEach((row) => {
      row.onclick = async () => {
        const k = row.getAttribute("data-bool");
        await saveSettingsPatch({ [k]: !s[k] });
        renderSettings();
      };
    });
    document.getElementById("set-lang-row").onclick = () => {
      D.picker({
        title: T("minab_language_title", "Language"),
        options: LANG_OPTIONS,
        selectedValue: s.language,
        onSelect: async (o) => {
          await saveSettingsPatch({ language: o.value });
          await window.MinabI18n.setLanguage(o.value);
          renderActiveTab();
        },
      });
    };
    document.getElementById("set-bypass-row").onclick = () => {
      D.openModal({
        title: T("win_route_bypass_title", "Route Bypass"),
        bodyHtml: `
          <div style="color:var(--text-secondary);margin-bottom:8px;">${E(T("win_route_bypass_hint", "Enter one IP or CIDR per line:"))}</div>
          <textarea class="log-pre" id="bypass-ta" style="min-height:130px;width:100%;">${E((s.bypassRoutes || []).join("\n"))}</textarea>
        `,
        buttonsHtml: `<button class="btn btn-outline" id="dlg-c">${E(T("cancel", "Cancel"))}</button><button class="btn btn-primary" id="dlg-s">${E(T("save", "Save"))}</button>`,
        onBind: () => {
          document.getElementById("dlg-c").onclick = D.closeModal;
          document.getElementById("dlg-s").onclick = async () => {
            const lines = document.getElementById("bypass-ta").value.split(/\r?\n/).map((x) => x.trim()).filter(Boolean);
            await saveSettingsPatch({ bypassRoutes: lines });
            D.closeModal();
            renderSettings();
          };
        },
      });
    };
    document.getElementById("set-defvpn-row").onclick = () => {
      const opts = [
        { value: "", label: T("minab_settings_none_option", "None") },
        ...appState.profiles.map((p) => ({ value: p.uuid, label: p.name, flag: p.flag })),
      ];
      D.picker({
        title: T("defaultvpn", "Default VPN"),
        options: opts,
        selectedValue: s.defaultVpnUuid,
        onSelect: async (o) => { await saveSettingsPatch({ defaultVpnUuid: o.value }); renderSettings(); },
      });
    };
    document.getElementById("set-shortcut-row").onclick = async () => {
      const res = await B.call("createDesktopShortcut");
      MinabToast(res.created ? T("win_shortcut_created", "Desktop shortcut created.") : "Could not create shortcut");
    };
    document.getElementById("set-assoc-row").onclick = async () => {
      const res = await B.call("registerOvpnAssociation");
      MinabToast(res?.ok ? T("win_assoc_ovpn_done", ".ovpn files associated with Minab OpenVPN.") : "Could not update file association");
    };
    document.getElementById("set-adv-toggle").onclick = () => { advancedOpen = !advancedOpen; renderSettings(); };
    if (advancedOpen) {
      document.getElementById("set-ovpn-exe").onclick = async () => {
        try {
          await B.call("browseOpenVpnExe");
          await reloadState();
        } catch (err) {
          MinabToast(err?.message || String(err));
        }
      };
      document.getElementById("set-data-dir").onclick = () => B.call("openDataFolder");
      document.getElementById("set-ossl-row").onclick = async () => {
        MinabToast("Running OpenSSL benchmark (~2s)...");
        const res = await B.call("runOpenSslSpeed");
        D.openModal({
          title: T("osslspeedtest", "OpenSSL Speed Test"),
          bodyHtml: `<pre class="log-pre">${E(res.output || "")}</pre>`,
          buttonsHtml: `<button class="btn btn-primary" id="dlg-c">${E(T("close", "Close"))}</button>`,
          onBind: () => { document.getElementById("dlg-c").onclick = D.closeModal; },
        });
      };
    }
    document.getElementById("set-upd-row").onclick = () => {
      updateModalRefresh = D.showUpdateModal({
        getState: () => ({ checking: updateChecking, result: updateResult, currentVersion: appState?.appVersion }),
        onRecheck: () => triggerUpdateCheck(true),
        onCancelCheck: () => cancelUpdateCheck(),
        onOpenUrl: (url) => B.call("openExternalUrl", { url }),
      });
      triggerUpdateCheck(true);
    };
    document.getElementById("set-faq-row").onclick = openFaqOverlay;
    document.getElementById("set-ovpnlog-row").onclick = () => openDiagnosticsOverlay("ovpnlog");
    document.getElementById("set-diag-row").onclick = () => openDiagnosticsOverlay("overview");
  }

  // --- ABOUT TAB ---
  function renderAbout() {
    const el = document.getElementById("tab-about");
    if (!appState) return;
    const winFeatures = [
      T("win_feat_1", "Batch .ovpn & .zip import with automatic GeoIP country detection"),
      T("win_feat_2", "Unique multi-group server management with Smart Tools deduplication"),
      T("win_feat_3", "Parallel Ping & end-to-end Real Test with network-aware test history"),
      T("win_feat_4", "Smart failover across healthy backup servers & clean disconnect guard"),
      T("win_feat_5", "Live speed analytics & daily / weekly / monthly traffic usage charts"),
      T("win_feat_6", "Windows route bypass (split tunneling) & DPAPI credential encryption"),
      T("win_feat_7", "Zero-credential cross-platform backups compatible with Android"),
      T("win_feat_8", "System Tray integration, Floating Desktop Widget & Local Diagnostics Center"),
    ];
    const relNotes = (updateResult?.releaseNotes || "").trim();
    const isUpdAvail = !!updateResult?.updateAvailable;
    const isUpToDate = !!(updateResult && !updateResult.updateAvailable && !updateResult.failed && !updateResult.cancelled);
    const updCardCls = isUpdAvail ? "update-card-available" : isUpToDate ? "update-card-uptodate" : "";

    el.innerHTML = `
      <div class="card">
        <div style="display:flex;align-items:center;gap:14px;">
          <img src="assets/logo.png" class="about-logo" />
          <div style="flex:1;">
            <div style="font-size:17px;font-weight:700;">${E(T("app", "Minab OpenVPN"))}</div>
            <div style="font-size:12.5px;color:var(--text-secondary);">${E(T("minab_about_subtitle", "Fast, clean OpenVPN client"))}</div>
          </div>
          <span class="pct-pill">v${E(appState.appVersion)}</span>
        </div>
        <div style="height:1px;background:var(--divider);margin:10px 0;"></div>
        <div class="memorial-line">${E(T("minab_memorial", "In memory of 168 children of Minab"))}</div>
      </div>

      <div class="card ${updCardCls}">
        <div style="display:flex;align-items:center;justify-content:space-between;">
          <span class="settings-card-title" style="margin:0;">${E(T("minab_about_update_card_title", "App updates"))}</span>
          ${updateResult?.latestTag ? `<span class="pct-pill">${isUpToDate ? "✓ " : ""}${E(updateResult.latestTag)}</span>` : ""}
        </div>
        ${updateChecking
          ? `<div style="margin-top:8px;display:flex;align-items:center;gap:8px;font-size:12px;color:var(--text-secondary);"><span class="spinner indigo"></span><span>${E(T("minab_update_checking", "Checking GitHub for updates…"))}</span></div>`
          : updateResult
          ? `
            <div style="margin-top:8px;" class="${isUpdAvail ? "update-status-available" : isUpToDate ? "update-status-uptodate" : ""}" ${!isUpdAvail && !isUpToDate ? `style="background:var(--stat-bg);padding:9px 11px;border-radius:9px;font-size:12px;font-weight:600;color:${updateResult.cancelled ? "var(--busy)" : "var(--danger)"};"` : ""}>
              ${updateResult.cancelled ? E(T("minab_update_cancelled", "Update check cancelled.")) : updateResult.failed ? E(T("minab_update_failed", "Could not connect to GitHub.")) : isUpdAvail ? E(T("minab_about_update_ready", "New version %1$s available.", updateResult.latestTag)) : `✓ ${E(T("minab_about_up_to_date", "You are up to date (%1$s).", appState.appVersion))}`}
            </div>
            ${relNotes ? `
              <div style="font-size:11.5px;font-weight:700;color:${isUpdAvail ? "#B45309" : isUpToDate ? "var(--connected)" : "var(--text-secondary)"};margin-top:8px;">${E(isUpdAvail ? T("minab_whats_new", "What's new") : T("minab_whats_new_installed", "What's new in your version"))} (${E(updateResult.latestTag || appState.appVersion)})</div>
              <div class="release-notes-box ${isUpdAvail ? "notes-available" : isUpToDate ? "notes-uptodate" : ""}">${E(relNotes)}</div>` : ""}`
          : ""}
        ${!updateChecking && isUpdAvail && updateResult.downloadUrl ? `<button class="btn btn-primary" id="ab-dl-btn" style="width:100%;margin-top:8px;">${I.download(14)} <span>${E(T("minab_about_download_latest", "Download %1$s", updateResult.latestTag))}</span></button>` : ""}
        ${updateChecking
          ? `<button class="btn btn-danger-outline" id="ab-chk-btn" style="width:100%;margin-top:8px;">${I.close(13)} <span>${E(T("cancel", "Cancel"))}</span></button>`
          : `<button class="btn btn-outline" id="ab-chk-btn" style="width:100%;margin-top:8px;">${E(T("minab_check_update", "Check for updates"))}</button>`}
      </div>

      <div class="card">
        <div class="feat-toggle-head" id="ab-feat-toggle">
          <span class="settings-card-title" style="margin:0;">${E(T("minab_about_highlights_title", "Features"))}</span>
          <span style="color:var(--text-secondary);display:inline-flex;transition:transform 0.15s;transform:rotate(${aboutFeaturesOpen ? "180deg" : "0deg"});">${I.chevronDown(16)}</span>
        </div>
        ${aboutFeaturesOpen ? `
          <ul class="feat-list">
            ${winFeatures.map((f) => `<li class="feat-item"><span style="color:var(--indigo);">${I.check(13)}</span><span>${E(f)}</span></li>`).join("")}
          </ul>` : ""}
      </div>

      <div class="card">
        <div class="settings-card-title">${E(T("minab_about_links_title", "Project & Source"))}</div>
        <div class="action-row" style="margin-top:6px;">
          <button class="btn btn-outline btn-sm" id="ab-gh-btn">${E(T("minab_about_open_github", "GitHub Repository"))}</button>
          <button class="btn btn-outline btn-sm" id="ab-rel-btn">${E(T("minab_about_open_releases", "Releases & Downloads"))}</button>
        </div>
        <div style="font-size:11px;color:var(--text-secondary);">${E(T("minab_about_credits", "Built on OpenVPN 2.6 (GPLv2). Free, open-source."))}</div>
      </div>
    `;
    document.getElementById("ab-chk-btn").onclick = () => updateChecking ? cancelUpdateCheck() : triggerUpdateCheck(true);
    document.getElementById("ab-feat-toggle").onclick = () => { aboutFeaturesOpen = !aboutFeaturesOpen; renderAbout(); };
    const dl = document.getElementById("ab-dl-btn");
    if (dl) dl.onclick = () => B.call("openExternalUrl", { url: updateResult.downloadUrl });
    document.getElementById("ab-gh-btn").onclick = () => B.call("openExternalUrl", { url: "https://github.com/meiyou313/Minab-Children-OpenVPN" });
    document.getElementById("ab-rel-btn").onclick = () => B.call("openExternalUrl", { url: "https://github.com/meiyou313/Minab-Children-OpenVPN/releases" });
  }

  async function triggerUpdateCheck(force) {
    updateChecking = true;
    if (activeTab === "about") renderAbout();
    if (typeof updateModalRefresh === "function" && (document.getElementById("upd-close") || document.getElementById("upd-cancel"))) updateModalRefresh();
    const res = await B.call("checkUpdates", { force });
    updateChecking = false;
    updateResult = res;
    if (typeof updateModalRefresh === "function" && (document.getElementById("upd-close") || document.getElementById("upd-cancel"))) updateModalRefresh();
    renderActiveTab();
  }

  async function cancelUpdateCheck() {
    updateChecking = false;
    updateResult = { checked: true, cancelled: true, updateAvailable: false, currentVersion: appState?.appVersion || "" };
    try { await B.call("cancelUpdateCheck"); } catch {}
    if (typeof updateModalRefresh === "function" && (document.getElementById("upd-close") || document.getElementById("upd-cancel"))) updateModalRefresh();
    if (activeTab === "about") renderAbout();
  }

  // --- OVERLAYS: BULK IMPORT, FAQ, DIAGNOSTICS, EDIT CONFIG ---
  function openBulkImportOverlay(arg) {
    const opts = arg && (arg.initialDroppedFiles || arg.initialExternalPaths) ? arg : {};
    const host = document.getElementById("overlay-host");
    let targetGroup = "__auto__";
    let skipIp = false;
    let lastSummary = null;
    let urlInput = "";
    let sharedUser = "";
    let sharedPass = "";
    let stagedItems = [];
    let onDocClick = null;
    let onDocKey = null;
    const cats = (appState?.categories || []).filter((c) => c.name !== "Uncategorized");

    const pathBaseName = (p) => {
      const s = String(p || "");
      const parts = s.split(/[\\/]/);
      return parts[parts.length - 1] || s;
    };

    const stageDroppedFiles = (dropped) => {
      if (!dropped || dropped.length === 0) {
        MinabToast("No files detected in drop — use Select buttons below");
        return false;
      }
      let added = 0;
      for (const f of dropped) {
        if (!f || !f.name) continue;
        const dup = stagedItems.some((it) => it.kind === "file" && it.name === f.name && it.file?.size === f.size);
        if (!dup) {
          stagedItems.push({ kind: "file", file: f, name: f.name });
          added++;
        }
      }
      if (added > 0) lastSummary = null;
      return added > 0;
    };

    const stageExternalPaths = (paths) => {
      if (!paths || paths.length === 0) return false;
      let added = 0;
      for (const p of paths) {
        if (!p) continue;
        const dup = stagedItems.some((it) => it.kind === "path" && it.path === p);
        if (!dup) {
          stagedItems.push({ kind: "path", path: p, name: pathBaseName(p) });
          added++;
        }
      }
      if (added > 0) lastSummary = null;
      return added > 0;
    };

    const cleanupDropdownListeners = () => {
      if (onDocClick) { document.removeEventListener("click", onDocClick); onDocClick = null; }
      if (onDocKey) { document.removeEventListener("keydown", onDocKey); onDocKey = null; }
    };

    const renderRedetectSlot = () => {
      const slot = document.getElementById("bi-redetect-slot");
      if (!slot) return;
      if (!redetectProgress?.running) {
        slot.innerHTML = "";
        return;
      }
      slot.innerHTML = `
        <div class="card">
          <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;">
            <span id="bi-redetect-label" style="display:inline-flex;align-items:center;gap:6px;">${I.globe(14)} <span>${E(T("minab_import_categorising", "Detecting countries… %1$d / %2$d", redetectProgress.done, redetectProgress.total))}</span></span>
            <button class="btn-cancel-test" id="bi-skip-ip">${E(T("minab_bulk_skip_geoip", "Skip IP detection"))}</button>
          </div>
        </div>`;
      const skipBtn = document.getElementById("bi-skip-ip");
      if (skipBtn) skipBtn.onclick = () => B.call("cancelRedetectIp").catch(() => {});
    };

    const closeBulkOverlay = (goHome = false) => {
      cleanupDropdownListeners();
      window.__minabProcessDropped = null;
      window.__minabStageExternalPaths = null;
      activeDiagOverlayTab = null;
      redetectRenderFn = null;
      host.classList.add("hidden");
      if (goHome) switchTab("home");
    };

    const draw = () => {
      cleanupDropdownListeners();
      syncLogStreamState(null);
      redetectRenderFn = renderRedetectSlot;
      host.classList.remove("hidden");
      const adminHint = appState?.isAdmin
        ? `<div style="font-size:10px;color:var(--busy);margin-top:4px;">${E(T("win_drop_admin_hint", "Running as Admin: Explorer drag-drop may be blocked by Windows — click here or pick files below."))}</div>`
        : "";
      const groupOptions = [
        { value: "__auto__", label: T("minab_import_category_all", "Auto-detect country by IP"), flag: "globe" },
        { value: "__new__", label: `+ ${T("minab_import_create_group", "Create new group…")}`, iconHtml: I.sparkles(13) },
        ...cats.map((c) => ({ value: c.name, label: c.name, flag: c.flag })),
      ];
      const activeOpt = groupOptions.find((o) => o.value === targetGroup) || groupOptions[0];

      host.innerHTML = `
        <div class="overlay-head">
          <div class="overlay-head-inner">
            <span style="font-weight:700;font-size:15.5px;">${E(T("minab_bulk_import_title", "Bulk import"))}</span>
            <button class="btn-icon" id="ov-close">${I.close(14)}</button>
          </div>
        </div>
        <div class="overlay-body with-fab">
          ${stagedItems.length > 0 ? `
            <div class="card staged-import-card" id="bi-staged-card">
              <div style="display:flex;align-items:center;justify-content:space-between;gap:8px;">
                <span style="font-weight:700;font-size:13px;color:var(--indigo-dark);">${E(T("minab_staged_import_title", "Ready to import (%1$d)", stagedItems.length))}</span>
              </div>
              <div class="staged-file-chips">
                ${stagedItems.slice(0, 6).map((it) => `<span class="staged-file-chip">${E(it.name)}</span>`).join("")}
                ${stagedItems.length > 6 ? `<span class="staged-file-chip">+${stagedItems.length - 6}</span>` : ""}
              </div>
              <div style="font-size:11.5px;color:var(--text-secondary);margin-bottom:8px;">${E(T("minab_staged_import_hint", "Choose a group or enter username & password below, then click Import."))}</div>
              <div class="action-row" style="margin-bottom:0;">
                <button class="btn btn-primary" id="bi-staged-import">${I.download(14)} <span>${E(T("minab_staged_import_btn", "Import (%1$d)", stagedItems.length))}</span></button>
                <button class="btn btn-outline" id="bi-staged-clear">${E(T("minab_staged_clear_btn", "Clear"))}</button>
              </div>
            </div>` : ""}

          ${lastSummary ? `
            <div class="card" style="border-color:var(--connected);background:var(--connected-bg);">
              <div style="font-weight:700;color:var(--connected);">${I.check(14)} <span>${E(T("minab_bulk_done_title", "Configs added successfully"))}</span></div>
              <div style="font-size:12px;margin:4px 0 8px;">${E(T("minab_bulk_done_detail", "%1$d imported · %2$d skipped · %3$d failed", lastSummary.imported, lastSummary.skipped, lastSummary.failed))}</div>
              <button class="btn btn-primary btn-sm" id="bi-done-home" style="width:100%;">${E(T("minab_bulk_back_home", "Done · Back to menu"))}</button>
            </div>` : ""}

          <div id="bi-redetect-slot"></div>

          <div class="card">
            <div class="drop-zone" id="bi-drop">
              <div>${E(T("win_drop_hint", "Drag & drop .ovpn / .zip files here, or click to select"))}</div>
              ${adminHint}
            </div>
            <div class="action-row" style="margin-bottom:0;">
              <button class="btn btn-primary" id="bi-pick-ovpn">${E(T("minab_pick_files", "Select .ovpn files"))}</button>
              <button class="btn btn-outline" id="bi-pick-zip">${E(T("minab_pick_zip", "Select .zip"))}</button>
            </div>
          </div>

          <div class="card group-highlight-card">
            <div class="group-highlight-head">
              ${I.folder(15)}
              <span>${E(T("minab_import_category", "Group for imported profiles"))}</span>
            </div>
            <div class="minab-select-wrap" id="bi-group-wrap">
              <button type="button" class="minab-select-trigger" id="bi-group-trigger">
                <span class="minab-select-label">
                  ${activeOpt.flag ? `<img class="chip-flag" src="assets/flags/${E(activeOpt.flag)}.svg" onerror="this.src='assets/flags/globe.svg'" />` : ""}
                  ${activeOpt.iconHtml ? activeOpt.iconHtml : ""}
                  <span>${E(activeOpt.label)}</span>
                </span>
                <span class="minab-select-chevron">▾</span>
              </button>
              <div class="minab-select-menu hidden" id="bi-group-menu">
                ${groupOptions.map((o) => `
                  <button type="button" class="minab-select-item ${o.value === targetGroup ? "selected" : ""}" data-gval="${E(o.value)}">
                    <span class="minab-select-label">
                      ${o.flag ? `<img class="chip-flag" src="assets/flags/${E(o.flag)}.svg" onerror="this.src='assets/flags/globe.svg'" />` : ""}
                      ${o.iconHtml ? o.iconHtml : ""}
                      <span>${E(o.label)}</span>
                    </span>
                    <span>${o.value === targetGroup ? I.check(13) : ""}</span>
                  </button>`).join("")}
              </div>
            </div>
            <label style="display:flex;align-items:center;gap:8px;font-size:12px;cursor:pointer;">
              <input type="checkbox" id="bi-skip-cb" ${skipIp ? "checked" : ""} style="accent-color:var(--indigo);width:16px;height:16px;" />
              <span>${E(T("minab_bulk_skip_geoip", "Skip IP detection"))}</span>
            </label>
          </div>

          <div class="card">
            <div class="settings-card-title">${E(T("minab_bulk_step_more", "Link import & backup"))}</div>
            <input class="input-box" id="bi-url-inp" value="${E(urlInput)}" placeholder="${E(T("minab_import_url_hint", "Direct URL to .ovpn or .zip"))}" style="margin-bottom:8px;" />
            <div class="action-row" style="margin-bottom:0;">
              <button class="btn btn-outline btn-sm" id="bi-fetch-url">${I.globe(14)} <span>${E(T("minab_fetch_url", "Fetch"))}</span></button>
              <button class="btn btn-outline btn-sm" id="bi-restore-btn">${I.pkg(14)} <span>${E(T("minab_restore_backup", "Restore backup"))}</span></button>
            </div>
          </div>

          <div class="card">
            <div class="settings-card-title">${E(T("minab_bulk_step_login", "Shared login (optional)"))}</div>
            <div class="scope-box scope-green">${E(T("minab_bulk_credentials_scope_new", "Applies only to configs imported right now"))}</div>
            ${appState?.hasSavedSharedCreds && appState?.savedSharedUsername ? `<button type="button" class="fill-saved-pill" id="bi-fill-saved">${I.key(12)} <span>${E(T("minab_fill_saved_login", "Use saved: %1$s", appState.savedSharedUsername))}</span></button>` : ""}
            <input class="input-box" id="bi-user" value="${E(sharedUser)}" placeholder="${E(T("minab_username", "Username"))}" style="margin-bottom:6px;" />
            <input class="input-box" id="bi-pass" value="${E(sharedPass)}" type="password" placeholder="${E(T("minab_password", "Password"))}" />
          </div>
        </div>
        <button type="button" class="floating-home-fab" id="bi-home-fab" title="${E(T("minab_bulk_home_fab_desc", "Back to Home"))}">
          <svg viewBox="0 0 24 24" width="24" height="24" fill="currentColor">
            <path d="M12 3.2L3.5 10.4c-.5.4-.2 1.2.5 1.2h1.5v7.9c0 .8.7 1.5 1.5 1.5h3.2v-5.5c0-.6.5-1 1-1h1.6c.5 0 1 .4 1 1V21H17c.8 0 1.5-.7 1.5-1.5v-7.9H20c.7 0 1-.8.5-1.2L12 3.2z"></path>
          </svg>
        </button>
      `;

      renderRedetectSlot();
      document.getElementById("ov-close").onclick = () => closeBulkOverlay(false);
      document.getElementById("bi-home-fab").onclick = () => closeBulkOverlay(true);
      const doneBtn = document.getElementById("bi-done-home");
      if (doneBtn) doneBtn.onclick = () => closeBulkOverlay(true);

      document.getElementById("bi-url-inp").oninput = (e) => { urlInput = e.target.value; };
      document.getElementById("bi-user").oninput = (e) => { sharedUser = e.target.value; };
      document.getElementById("bi-pass").oninput = (e) => { sharedPass = e.target.value; };
      const fillSavedBtn = document.getElementById("bi-fill-saved");
      if (fillSavedBtn) {
        fillSavedBtn.onclick = async () => {
          try {
            const creds = await B.call("getSavedSharedCreds");
            sharedUser = creds?.username || "";
            sharedPass = creds?.password || "";
            const uInp = document.getElementById("bi-user");
            const pInp = document.getElementById("bi-pass");
            if (uInp) uInp.value = sharedUser;
            if (pInp) pInp.value = sharedPass;
          } catch {}
        };
      }

      const wrap = document.getElementById("bi-group-wrap");
      const trig = document.getElementById("bi-group-trigger");
      const menu = document.getElementById("bi-group-menu");
      const closeMenu = () => {
        menu?.classList.add("hidden");
        trig?.classList.remove("open");
      };
      trig.onclick = (e) => {
        e.stopPropagation();
        const isOpen = menu.classList.contains("hidden");
        menu.classList.toggle("hidden", !isOpen);
        trig.classList.toggle("open", isOpen);
      };
      menu.querySelectorAll("[data-gval]").forEach((btn) => {
        btn.onclick = (e) => {
          e.stopPropagation();
          const val = btn.getAttribute("data-gval");
          closeMenu();
          if (val === "__new__") {
            D.prompt({
              title: T("minab_new_group", "New group"),
              onSubmit: (g) => {
                if (g) {
                  if (!cats.some((c) => c.name.toLowerCase() === g.toLowerCase()))
                    cats.unshift({ name: g, flag: "globe" });
                  targetGroup = g;
                } else {
                  targetGroup = "__auto__";
                }
                draw();
              },
            });
          } else {
            targetGroup = val;
            draw();
          }
        };
      });
      onDocClick = (e) => {
        if (wrap && !wrap.contains(e.target)) closeMenu();
      };
      onDocKey = (e) => {
        if (e.key === "Escape") closeMenu();
      };
      document.addEventListener("click", onDocClick);
      document.addEventListener("keydown", onDocKey);

      document.getElementById("bi-skip-cb").onchange = (e) => { skipIp = e.target.checked; };

      const handleImportRes = async (res) => {
        if (!res || res.cancelled) return;
        lastSummary = res;
        const uVal = sharedUser.trim();
        const pVal = sharedPass;
        await reloadState();
        draw();
        const showDonePopup = () => {
          D.showImportSuccessPopup(res, {
            onGoHome: () => closeBulkOverlay(true),
            onImportMore: () => {},
          });
        };
        if (res.imported > 0 && !uVal && !pVal && res.importedUuids?.length) {
          D.showCredentials({
            title: T("minab_configs_login_btn", "Set username & password"),
            scopeSummary: T("minab_bulk_credentials_scope_new", "Applies only to imported configs"),
            isAllWarning: false,
            targetUuids: res.importedUuids,
            state: appState,
            onDone: async () => { await reloadState(); showDonePopup(); },
          });
        } else if (res.imported > 0) {
          showDonePopup();
        } else if (res.imported === 0 && (res.failed > 0 || res.skipped > 0)) {
          MinabToast(T("minab_bulk_done_detail", "%1$d imported · %2$d skipped · %3$d failed", res.imported, res.skipped, res.failed));
        }
      };

      const buildImportPayload = () => ({
        group: targetGroup,
        autoDetect: targetGroup === "__auto__",
        username: sharedUser.trim(),
        password: sharedPass,
        skipIp,
      });

      document.getElementById("bi-pick-ovpn").onclick = async () => {
        try {
          const res = await B.call("pickAndImportFiles", { isZip: false, ...buildImportPayload() });
          await handleImportRes(res);
        } catch (err) {
          MinabToast(err?.message || String(err));
        }
      };
      document.getElementById("bi-pick-zip").onclick = async () => {
        try {
          const res = await B.call("pickAndImportFiles", { isZip: true, ...buildImportPayload() });
          await handleImportRes(res);
        } catch (err) {
          MinabToast(err?.message || String(err));
        }
      };
      document.getElementById("bi-fetch-url").onclick = async () => {
        const url = urlInput.trim();
        if (!url) return;
        try {
          const res = await B.call("importFromUrl", { url, ...buildImportPayload() });
          await handleImportRes(res);
        } catch (err) {
          MinabToast(err?.message || String(err));
        }
      };
      document.getElementById("bi-restore-btn").onclick = async () => {
        try {
          const insp = await B.call("pickBackupInspect");
          if (insp.cancelled) return;
          if (!insp.preview?.wasBackup) return MinabToast("Selected ZIP does not contain minab-backup.json");
          D.confirm({
            title: T("minab_restore_preview_title", "Backup details"),
            message: T("minab_restore_preview_msg", "Scope: %1$s\nServers: %2$d\nExported: %3$s\n\nCredentials are never stored in backup files.", insp.preview.scopeLabel, insp.preview.profileCount, insp.preview.exportedAtFormatted),
            positiveText: T("minab_restore_backup", "Restore backup"),
            onConfirm: async () => {
              try {
                const rr = await B.call("restoreBackup", { path: insp.path });
                if (rr.ok) {
                  lastSummary = { imported: rr.result.imported, skipped: rr.result.skippedDuplicates, failed: rr.result.failed };
                  await reloadState();
                  draw();
                } else MinabToast(rr.result?.error || rr.error || "Restore failed");
              } catch (err) {
                MinabToast(err?.message || String(err));
              }
            },
          });
        } catch (err) {
          MinabToast(err?.message || String(err));
        }
      };

      const drop = document.getElementById("bi-drop");
      const processDroppedFiles = async (dropped) => {
        if (!dropped || dropped.length === 0) {
          MinabToast("No files detected in drop — use Select buttons below");
          return;
        }
        try {
          const payload = buildImportPayload();
          let res = await B.callWithFiles("importDroppedPaths", payload, dropped);
          if (res?.needFallback) {
            const files = [];
            for (const f of dropped) {
              const b64 = await fileToBase64(f);
              if (b64) files.push({ name: f.name, base64: b64 });
            }
            res = await B.call("importDroppedFiles", { ...payload, files });
          }
          await handleImportRes(res);
        } catch (err) {
          MinabToast(err?.message || String(err));
        }
      };
      const processExternalPaths = async (paths) => {
        if (!paths || paths.length === 0) return;
        try {
          const res = await B.call("importFilePaths", { paths, ...buildImportPayload() });
          await handleImportRes(res);
        } catch (err) {
          MinabToast(err?.message || String(err));
        }
      };
      window.__minabProcessDropped = (dropped) => {
        if (stageDroppedFiles(dropped)) {
          draw();
          const body = host.querySelector(".overlay-body");
          if (body) body.scrollTop = 0;
        }
      };
      window.__minabStageExternalPaths = (paths) => {
        if (stageExternalPaths(paths)) {
          draw();
          const body = host.querySelector(".overlay-body");
          if (body) body.scrollTop = 0;
        }
      };
      const stagedClrBtn = document.getElementById("bi-staged-clear");
      if (stagedClrBtn) {
        stagedClrBtn.onclick = () => {
          stagedItems = [];
          draw();
        };
      }
      const stagedImpBtn = document.getElementById("bi-staged-import");
      if (stagedImpBtn) {
        stagedImpBtn.onclick = async () => {
          if (stagedItems.length === 0) return;
          const batch = stagedItems.slice();
          stagedItems = [];
          const droppedFiles = batch.filter((it) => it.kind === "file" && it.file).map((it) => it.file);
          const extPaths = batch.filter((it) => it.kind === "path" && it.path).map((it) => it.path);
          const combined = { imported: 0, skipped: 0, failed: 0, importedUuids: [] };
          const mergeRes = (r) => {
            if (!r || r.cancelled) return;
            combined.imported += r.imported || 0;
            combined.skipped += r.skipped || 0;
            combined.failed += r.failed || 0;
            if (Array.isArray(r.importedUuids)) combined.importedUuids.push(...r.importedUuids);
          };
          try {
            const payload = buildImportPayload();
            if (droppedFiles.length > 0) {
              let r1 = await B.callWithFiles("importDroppedPaths", payload, droppedFiles);
              if (r1?.needFallback) {
                const files = [];
                for (const f of droppedFiles) {
                  const b64 = await fileToBase64(f);
                  if (b64) files.push({ name: f.name, base64: b64 });
                }
                r1 = await B.call("importDroppedFiles", { ...payload, files });
              }
              mergeRes(r1);
            }
            if (extPaths.length > 0) {
              const r2 = await B.call("importFilePaths", { paths: extPaths, ...payload });
              mergeRes(r2);
            }
            await handleImportRes(combined);
          } catch (err) {
            MinabToast(err?.message || String(err));
            draw();
          }
        };
      }
      drop.onclick = () => document.getElementById("bi-pick-ovpn")?.click();
      drop.ondragover = (e) => { e.preventDefault(); e.stopPropagation(); drop.classList.add("dragover"); };
      drop.ondragleave = () => drop.classList.remove("dragover");
      drop.ondrop = (e) => {
        e.preventDefault();
        e.stopPropagation();
        drop.classList.remove("dragover");
        document.getElementById("global-drop-overlay")?.classList.add("hidden");
        const dropped = Array.from(e.dataTransfer?.files || []);
        if (stageDroppedFiles(dropped)) {
          draw();
          const body = host.querySelector(".overlay-body");
          if (body) body.scrollTop = 0;
        }
      };
      draw._processDropped = processDroppedFiles;
      draw._processExternal = processExternalPaths;
    };
    if (opts.initialDroppedFiles?.length) {
      stageDroppedFiles(opts.initialDroppedFiles);
    }
    if (opts.initialExternalPaths?.length) {
      stageExternalPaths(opts.initialExternalPaths);
    }
    draw();
  }

  function openFaqOverlay() {
    const host = document.getElementById("overlay-host");
    const items = [
      ["start", "minab_faq_v98_import_title", "minab_faq_v98_import_body", ["#import", "#zip", "#geoip"]],
      ["start", "minab_faq_v98_creds_title", "minab_faq_v98_creds_body", ["#credentials", "#userpass", "#security"]],
      ["groups", "minab_faq_v98_multigroup_title", "minab_faq_v98_multigroup_body", ["#groups", "#favorites", "#unique"]],
      ["groups", "minab_faq_v98_dedup_empty_title", "minab_faq_v98_dedup_empty_body", ["#duplicates", "#cleanup", "#groups"]],
      ["testing", "minab_faq_v98_tests_title", "minab_faq_v98_tests_body", ["#ping", "#realtest", "#test"]],
      ["testing", "minab_faq_v98_dead_servers_title", "minab_faq_v98_dead_servers_body", ["#deadservers", "#cleanup"]],
      ["testing", "minab_faq_v98_history_title", "minab_faq_v98_history_body", ["#history", "#network"]],
      ["start", "minab_faq_v98_smarttools_title", "minab_faq_v98_smarttools_body", ["#smarttools", "#cleanup"]],
      ["groups", "minab_faq_v98_backup_share_title", "minab_faq_v98_backup_share_body", ["#backup", "#share", "#windows"]],
      ["testing", "minab_faq_v98_best_failover_title", "minab_faq_v98_best_failover_body", ["#best", "#failover"]],
      ["start", "minab_faq_v98_ip_widget_perapp_title", "minab_faq_v98_ip_widget_perapp_body", ["#ipcheck", "#widget"]],
      ["trouble", "minab_faq_v98_disconnect_notif_title", "minab_faq_v98_disconnect_notif_body", ["#disconnect"]],
      ["trouble", "minab_faq_v98_diagnostics_title", "minab_faq_v98_diagnostics_body", ["#logs", "#diagnostics", "#privacy"]],
    ];
    let cat = "all", q = "", tag = "", expanded = new Set([0]);

    const draw = () => {
      host.classList.remove("hidden");
      const cleanFaqStr = (s) => String(s || "").replace(/\s*\(\s*✨\s*\)/g, "").replace(/✨/g, "");
      const filtered = items
        .map((it, idx) => ({ cat: it[0], title: cleanFaqStr(T(it[1], it[1])), body: cleanFaqStr(T(it[2], it[2])), tags: it[3], idx }))
        .filter((x) => {
          if (cat !== "all" && x.cat !== cat) return false;
          if (tag && !x.tags.includes(tag)) return false;
          if (q && !(x.title + " " + x.body + " " + x.tags.join(" ")).toLowerCase().includes(q.toLowerCase())) return false;
          return true;
        });
      host.innerHTML = `
        <div class="overlay-head">
          <div class="overlay-head-inner">
            <span style="font-weight:700;font-size:15.5px;">${E(T("faq", "FAQ"))}</span>
            <button class="btn-icon" id="ov-close">${I.close(14)}</button>
          </div>
        </div>
        <div class="overlay-body">
          <input class="input-box" id="faq-q" value="${E(q)}" placeholder="${E(T("minab_faq_search_hint", "Search questions or #tags…"))}" style="margin-bottom:8px;" />
          <div class="chips-scroll" style="margin-bottom:8px;">
            ${[
              ["all", T("minab_all_tab", "All")],
              ["start", T("minab_faq_cat_start", "Getting Started")],
              ["testing", T("minab_faq_cat_testing", "Testing & Speed")],
              ["groups", T("minab_faq_cat_groups", "Groups & Backups")],
              ["trouble", T("minab_faq_cat_troubleshoot", "VPN & Privacy")],
            ].map(([k, l]) => `<button class="chip ${cat === k ? "selected" : ""}" data-fcat="${k}">${E(l)}</button>`).join("")}
          </div>
          ${tag ? `<div style="margin-bottom:8px;"><button class="chip selected" id="faq-clr-tag">${E(tag)} ×</button></div>` : ""}
          ${filtered.map((x) => `
            <div class="faq-card">
              <div class="faq-q" data-fq="${x.idx}"><span>${E(x.title)}</span><span>${expanded.has(x.idx) ? "▲" : "▼"}</span></div>
              ${expanded.has(x.idx) ? `<div class="faq-a">${x.body}<div class="faq-tags">${x.tags.map((tg) => `<span class="faq-tag" data-ftag="${tg}">${tg}</span>`).join("")}</div></div>` : ""}
            </div>`).join("")}
        </div>`;
      document.getElementById("ov-close").onclick = () => { syncLogStreamState(null); host.classList.add("hidden"); };
      syncLogStreamState(null);
      const qi = document.getElementById("faq-q");
      qi.oninput = (e) => { q = e.target.value; draw(); const ni = document.getElementById("faq-q"); ni?.focus(); };
      host.querySelectorAll("[data-fcat]").forEach((c) => { c.onclick = () => { cat = c.getAttribute("data-fcat"); draw(); }; });
      if (document.getElementById("faq-clr-tag")) document.getElementById("faq-clr-tag").onclick = () => { tag = ""; draw(); };
      host.querySelectorAll("[data-fq]").forEach((h) => { h.onclick = () => { const i = Number(h.getAttribute("data-fq")); if (expanded.has(i)) expanded.delete(i); else expanded.add(i); draw(); }; });
      host.querySelectorAll("[data-ftag]").forEach((tg) => { tg.onclick = () => { tag = tg.getAttribute("data-ftag"); draw(); }; });
    };
    draw();
  }

  async function openDiagnosticsOverlay(initialTab) {
    const host = document.getElementById("overlay-host");
    let tab = initialTab || "overview";
    const data = await B.call("getDiagnostics");
    const draw = () => {
      host.classList.remove("hidden");
      const winHowto = T("win_diag_github_howto", "How to report an issue:\n1. Click Download .txt or Copy below.\n2. Open the GitHub Issues link above and describe what happened.\n3. Attach the saved Minab-DebugLog .txt file.");
      const text = tab === "crashes" ? (data.crashes || T("minab_crash_report_empty", "None"))
        : tab === "applog" ? (data.appLog || T("minab_diag_empty_applog", "No events yet"))
        : tab === "ovpnlog" ? (data.ovpnLog || T("minab_diag_empty_ovpnlog", "No OpenVPN logs yet"))
        : `${data.overview}\n${winHowto}`;
      host.innerHTML = `
        <div class="overlay-head">
          <div class="overlay-head-inner">
            <span style="font-weight:700;font-size:15.5px;">${E(T("minab_diag_title", "Diagnostics & Debug Logs"))}</span>
            <button class="btn-icon" id="ov-close">${I.close(14)}</button>
          </div>
        </div>
        <div class="overlay-body">
          <div class="scope-box scope-green">${E(T("minab_diag_local_only_banner", "100% local & private"))}</div>
          <div class="card" id="diag-gh" style="cursor:pointer;display:flex;justify-content:space-between;align-items:center;">
            <span style="font-weight:600;color:var(--indigo);">${E(T("minab_diag_github_title", "Report issue on GitHub"))}</span><span>↗</span>
          </div>
          <div class="chips-scroll" style="margin-bottom:8px;">
            <button class="chip ${tab === "overview" ? "selected" : ""}" data-dt="overview">${E(T("minab_diag_tab_overview", "Overview"))}</button>
            <button class="chip ${tab === "crashes" ? "selected" : ""}" data-dt="crashes">${E(T("minab_diag_tab_crashes", "Crashes"))}</button>
            <button class="chip ${tab === "applog" ? "selected" : ""}" data-dt="applog">${E(T("minab_diag_tab_applog", "App Log"))}</button>
            <button class="chip ${tab === "ovpnlog" ? "selected" : ""}" data-dt="ovpnlog">${E(T("minab_diag_tab_ovpnlog", "OpenVPN Log"))}</button>
          </div>
          <pre class="log-pre" id="diag-log-pre">${E(text)}</pre>
          <div class="action-row" style="margin-top:10px;">
            <button class="btn btn-primary btn-sm" id="dg-save">${I.save(14)} <span>${E(T("minab_diag_download_txt", "Download .txt"))}</span></button>
            <button class="btn btn-outline btn-sm" id="dg-copy">${I.copy(14)} <span>${E(T("minab_diag_copy", "Copy"))}</span></button>
            <button class="btn btn-danger-outline btn-sm" id="dg-clr">${I.trash(14)} <span>${E(T("minab_crash_clear", "Clear"))}</span></button>
          </div>
        </div>`;
      document.getElementById("ov-close").onclick = () => { syncLogStreamState(null); host.classList.add("hidden"); };
      syncLogStreamState(tab);
      document.getElementById("diag-gh").onclick = () => B.call("openExternalUrl", { url: "https://github.com/meiyou313/Minab-Children-OpenVPN/issues" });
      host.querySelectorAll("[data-dt]").forEach((b) => { b.onclick = () => { tab = b.getAttribute("data-dt"); draw(); }; });
      document.getElementById("dg-save").onclick = async () => {
        try {
          const r = await B.call("saveDiagnosticsTxt");
          if (r.saved) MinabToast(T("minab_diag_saved_toast", "Saved .txt"));
        } catch (err) {
          MinabToast(err?.message || String(err));
        }
      };
      document.getElementById("dg-copy").onclick = () => B.call("copyText", { text }).then(() => MinabToast(T("minab_diag_copied", "Copied")));
      document.getElementById("dg-clr").onclick = () => D.confirm({
        title: T("minab_crash_clear", "Clear log"),
        message: T("minab_diag_clear_confirm", "Clear crash, activity, and OpenVPN logs?"),
        danger: true,
        onConfirm: async () => {
          await B.call("clearDiagnostics");
          MinabToast(T("minab_crash_cleared", "Logs cleared"));
          await openDiagnosticsOverlay(tab);
        },
      });
    };
    draw();
  }

  async function openEditConfigOverlay(uuid) {
    const host = document.getElementById("overlay-host");
    syncLogStreamState(null);
    const d = await B.call("getProfileDetail", { uuid });
    host.classList.remove("hidden");
    host.innerHTML = `
      <div class="overlay-head">
        <div class="overlay-head-inner">
          <span style="font-weight:700;font-size:15.5px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;flex:1;">${E(d.name)}</span>
          <div style="display:flex;align-items:center;gap:6px;">
            <button class="btn btn-primary btn-sm" id="ed-save-top">${I.save(14)} <span>${E(T("save", "Save"))}</span></button>
            <button class="btn-icon" id="ov-close">${I.close(14)}</button>
          </div>
        </div>
      </div>
      <div class="overlay-body">
        <div class="card">
          <div class="settings-card-title">${E(T("basic_settings", "Basic Settings"))}</div>
          <label style="font-size:11.5px;color:var(--text-secondary);">${E(T("profilename", "Profile Name"))}</label>
          <input class="input-box" id="ed-name" value="${E(d.name)}" style="margin:4px 0 8px;" />
          <label style="font-size:11.5px;color:var(--text-secondary);">${E(T("minab_username", "Username"))}</label>
          <input class="input-box" id="ed-user" value="${E(d.username || "")}" style="margin:4px 0 8px;" />
          <label style="font-size:11.5px;color:var(--text-secondary);">${E(T("minab_password", "Password"))}</label>
          <input class="input-box" id="ed-pass" type="password" value="${E(d.password || "")}" style="margin:4px 0 4px;" />
        </div>
        <div class="card">
          <div class="settings-card-title">${E(T("win_raw_ovpn", "Generated / Raw .ovpn"))}</div>
          <textarea class="log-pre" id="ed-raw" style="width:100%;min-height:240px;">${E(d.rawOvpn || "")}</textarea>
        </div>
        <div class="action-row">
          <button class="btn btn-danger-outline" id="ed-del">${I.trash(14)} <span>${E(T("delete", "Delete"))}</span></button>
          <button class="btn btn-outline" id="ed-exp">${I.share(14)} <span>${E(T("win_export_ovpn", "Export clean .ovpn"))}</span></button>
          <button class="btn btn-primary" id="ed-save">${I.save(14)} <span>${E(T("save", "Save"))}</span></button>
        </div>
      </div>`;
    document.getElementById("ov-close").onclick = () => { activeDiagOverlayTab = null; host.classList.add("hidden"); };
    document.getElementById("ed-del").onclick = () => {
      D.confirm({
        title: T("minab_delete_confirm_title", "Confirm deletion"),
        message: T("minab_delete_config_confirm", "Delete \"%1$s\"?", d.name),
        danger: true,
        positiveText: T("delete", "Delete"),
        onConfirm: async () => {
          await B.call("deleteProfiles", { uuids: [uuid] });
          selectedUuids.delete(uuid);
          activeDiagOverlayTab = null;
          host.classList.add("hidden");
          MinabToast(T("minab_configs_deleted", "%1$d config(s) deleted.", 1));
          await reloadState();
        },
      });
    };
    document.getElementById("ed-exp").onclick = async () => {
      try {
        const r = await B.call("exportSingleOvpn", { uuid });
        if (r.saved) MinabToast("Exported .ovpn");
      } catch (err) {
        MinabToast(err?.message || String(err));
      }
    };
    const saveProfileEdit = async () => {
      await B.call("updateProfileDetails", {
        uuid,
        name: document.getElementById("ed-name").value.trim(),
        username: document.getElementById("ed-user").value.trim(),
        password: document.getElementById("ed-pass").value,
        rawOvpn: document.getElementById("ed-raw").value,
      });
      host.classList.add("hidden");
      MinabToast(T("minab_saved_toast", "Saved"));
      reloadState();
    };
    document.getElementById("ed-save").onclick = saveProfileEdit;
    document.getElementById("ed-save-top").onclick = saveProfileEdit;
  }

  // --- NAVIGATION & BOOT ---
  function switchTab(tab) {
    if (tab !== "home" && homeOrb) {
      homeOrb.destroy();
      homeOrb = null;
    }
    activeTab = tab;
    document.querySelectorAll(".nav-tab").forEach((b) => b.classList.toggle("active", b.getAttribute("data-tab") === tab));
    document.querySelectorAll(".tab-page").forEach((p) => p.classList.toggle("active", p.id === `tab-${tab}`));
    document.getElementById("btn-top-smart").classList.toggle("hidden", tab !== "configs");
    renderActiveTab();
  }

  function renderActiveTab() {
    document.getElementById("smart-tools-dot")?.classList.toggle("hidden", !appState?.smartDot);
    if (activeTab === "home") renderHome();
    else if (activeTab === "configs") renderConfigs();
    else if (activeTab === "graph") renderGraph();
    else if (activeTab === "settings") renderSettings();
    else if (activeTab === "about") renderAbout();
  }

  async function reloadState() {
    if (reloadInFlight) {
      reloadQueued = true;
      return reloadInFlight;
    }
    reloadInFlight = (async () => {
      try {
        appState = await B.call("getState");
        applyTheme(appState.settings?.themeMode ?? 0, false);
        const targetLang = appState.settings?.language ?? "system";
        if (targetLang !== loadedLang) {
          loadedLang = targetLang;
          await window.MinabI18n.setLanguage(targetLang);
        }
        renderActiveTab();
      } finally {
        reloadInFlight = null;
        if (reloadQueued) {
          reloadQueued = false;
          scheduleReloadState();
        }
      }
    })();
    return reloadInFlight;
  }

  function scheduleReloadState() {
    if (reloadTimer) return;
    reloadTimer = setTimeout(() => {
      reloadTimer = null;
      reloadState();
    }, 220);
  }

  function buildStoredZipBytes(entryName, contentBytes) {
    const crcTable = new Uint32Array(256);
    for (let i = 0; i < 256; i++) {
      let c = i;
      for (let k = 0; k < 8; k++) c = (c & 1) ? (0xedb88320 ^ (c >>> 1)) : (c >>> 1);
      crcTable[i] = c >>> 0;
    }
    let crc = 0xffffffff;
    for (let i = 0; i < contentBytes.length; i++) {
      crc = crcTable[(crc ^ contentBytes[i]) & 0xff] ^ (crc >>> 8);
    }
    crc = (crc ^ 0xffffffff) >>> 0;

    const nameBytes = new TextEncoder().encode(entryName);
    const localLen = 30 + nameBytes.length + contentBytes.length;
    const cdLen = 46 + nameBytes.length;
    const out = new Uint8Array(localLen + cdLen + 22);
    const dv = new DataView(out.buffer);

    // Local file header
    dv.setUint32(0, 0x04034b50, true);
    dv.setUint16(4, 20, true);
    dv.setUint16(6, 0, true);
    dv.setUint16(8, 0, true);
    dv.setUint16(10, 0, true);
    dv.setUint16(12, 0x5421, true);
    dv.setUint32(14, crc, true);
    dv.setUint32(18, contentBytes.length, true);
    dv.setUint32(22, contentBytes.length, true);
    dv.setUint16(26, nameBytes.length, true);
    dv.setUint16(28, 0, true);
    out.set(nameBytes, 30);
    out.set(contentBytes, 30 + nameBytes.length);

    // Central directory header
    const cd = localLen;
    dv.setUint32(cd, 0x02014b50, true);
    dv.setUint16(cd + 4, 20, true);
    dv.setUint16(cd + 6, 20, true);
    dv.setUint16(cd + 8, 0, true);
    dv.setUint16(cd + 10, 0, true);
    dv.setUint16(cd + 12, 0, true);
    dv.setUint16(cd + 14, 0x5421, true);
    dv.setUint32(cd + 16, crc, true);
    dv.setUint32(cd + 20, contentBytes.length, true);
    dv.setUint32(cd + 24, contentBytes.length, true);
    dv.setUint16(cd + 28, nameBytes.length, true);
    dv.setUint16(cd + 30, 0, true);
    dv.setUint16(cd + 32, 0, true);
    dv.setUint16(cd + 34, 0, true);
    dv.setUint16(cd + 36, 0, true);
    dv.setUint32(cd + 38, 0, true);
    dv.setUint32(cd + 42, 0, true);
    out.set(nameBytes, cd + 46);

    // End of central directory
    const eocd = localLen + cdLen;
    dv.setUint32(eocd, 0x06054b50, true);
    dv.setUint16(eocd + 4, 0, true);
    dv.setUint16(eocd + 6, 0, true);
    dv.setUint16(eocd + 8, 1, true);
    dv.setUint16(eocd + 10, 1, true);
    dv.setUint32(eocd + 12, cdLen, true);
    dv.setUint32(eocd + 16, localLen, true);
    dv.setUint16(eocd + 20, 0, true);
    return out;
  }

  async function runExpandedSmokeTest() {
    for (const tab of ["home", "configs", "graph", "settings", "about"]) {
      switchTab(tab);
    }
    switchTab("home");
    const sortBtnTxt = document.getElementById("home-sort-btn")?.textContent || "";
    const expectedSort = T("minab_sort_short_real", "Best");
    if (!sortBtnTxt.includes(expectedSort)) return { ok: false, detail: `sort_label_mismatch_${sortBtnTxt}` };
    if (document.querySelector(".connect-blocker")) return { ok: false, detail: "connect_blocker_still_present" };

    document.getElementById("home-tune-btn")?.click();
    if (document.getElementById("home-max-all")) return { ok: false, detail: "max_all_still_present" };
    document.getElementById("home-tune-btn")?.click();

    // Stress-test orb lifecycle: 50 Home re-renders must leave exactly 1 active MinabOrb
    for (let k = 0; k < 50; k++) renderHome();
    if (window.__minabActiveOrbs !== 1) {
      return { ok: false, detail: `orb_leak_count_${window.__minabActiveOrbs}` };
    }

    // Verify Features accordion in About
    switchTab("about");
    document.getElementById("ab-feat-toggle")?.click();
    if (document.querySelectorAll(".feat-item").length === 0) {
      return { ok: false, detail: "about_features_failed_expand" };
    }
    switchTab("home");

    openBulkImportOverlay();
    const biHost = document.getElementById("overlay-host");
    if (biHost.querySelector("select")) return { ok: false, detail: "native_select_still_present" };
    const fetchBtn = document.getElementById("bi-fetch-url");
    const grpTrig = document.getElementById("bi-group-trigger");
    const grpMenu = document.getElementById("bi-group-menu");
    const homeFab = document.getElementById("bi-home-fab");
    if (!fetchBtn || !grpTrig || !grpMenu || !homeFab || typeof homeFab.onclick !== "function") {
      return { ok: false, detail: "bulk_ui_elements_missing" };
    }
    if (fetchBtn.scrollWidth > fetchBtn.clientWidth + 2) {
      return { ok: false, detail: `fetch_btn_clipped_${fetchBtn.scrollWidth}_${fetchBtn.clientWidth}` };
    }
    grpTrig.click();
    if (grpMenu.classList.contains("hidden")) return { ok: false, detail: "custom_dropdown_failed_open" };
    document.body.click();
    if (!grpMenu.classList.contains("hidden")) return { ok: false, detail: "custom_dropdown_failed_close" };

    const handlersOk =
      typeof document.getElementById("bi-pick-ovpn")?.onclick === "function" &&
      typeof document.getElementById("bi-pick-zip")?.onclick === "function" &&
      typeof document.getElementById("bi-restore-btn")?.onclick === "function" &&
      typeof document.getElementById("bi-fetch-url")?.onclick === "function" &&
      typeof document.getElementById("bi-drop")?.ondrop === "function" &&
      typeof document.getElementById("bi-drop")?.onclick === "function";
    if (!handlersOk) return { ok: false, detail: "bulk_import_handlers_missing" };

    const sampleOvpn =
      "client\ndev tun\nproto udp\nremote 198.51.100.42 1194\n<ca>\n-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----\n</ca>\n" +
      "# smoke padding\n".repeat(7000);
    const zipBytes = buildStoredZipBytes("smoke-de-01.ovpn", new TextEncoder().encode(sampleOvpn));
    if (zipBytes.length < 100000) return { ok: false, detail: `zip_too_small_${zipBytes.length}` };

    const base64 = uint8ToBase64(zipBytes);
    const dropRes = await B.call("importDroppedFiles", {
      files: [{ name: "smoke-large.zip", base64 }],
      group: "__auto__",
      autoDetect: false,
      skipIp: true,
    });
    if (dropRes?.imported !== 1) return { ok: false, detail: `drop_import_${dropRes?.imported}` };

    const pickRes = await B.call("pickAndImportFiles", { isZip: false });
    if (pickRes?.cancelled !== true) return { ok: false, detail: `pick_dialog_unexpected_${JSON.stringify(pickRes)}` };

    await D.showTestHistory(() => {}, () => {});
    const histHide = document.getElementById("hist-hide-zero");
    if (!histHide || !histHide.checked) return { ok: false, detail: "history_hide_zero_default_off" };
    D.closeModal();

    openFaqOverlay();
    const faqOk =
      typeof document.getElementById("faq-q")?.oninput === "function" &&
      document.querySelectorAll("[data-fq]").length > 0;
    if (!faqOk) return { ok: false, detail: "faq_handlers_missing" };

    await openDiagnosticsOverlay("overview");
    const diagOk = typeof document.getElementById("dg-save")?.onclick === "function";
    if (!diagOk) return { ok: false, detail: "diag_handlers_missing" };

    document.getElementById("ov-close")?.click();
    switchTab("home");
    if (window.__minabActiveOrbs !== 1) {
      return { ok: false, detail: `final_orb_count_${window.__minabActiveOrbs}` };
    }

    if (runtimeErrors.length > 0) {
      return { ok: false, detail: `runtime_errors=${runtimeErrors.join("; ")}` };
    }
    return { ok: true, detail: `zipBytes=${zipBytes.length},imported=${dropRes.imported},orbs=${window.__minabActiveOrbs}` };
  }

  async function init() {
    let globalDragDepth = 0;
    const dropOverlay = document.getElementById("global-drop-overlay");
    const hideGlobalDrop = () => {
      globalDragDepth = 0;
      dropOverlay?.classList.add("hidden");
    };
    window.addEventListener("dragenter", (e) => {
      if (!Array.from(e.dataTransfer?.types || []).includes("Files")) return;
      e.preventDefault();
      globalDragDepth++;
      const bulkOpen = !!document.getElementById("bi-drop") && !document.getElementById("overlay-host")?.classList.contains("hidden");
      if (!bulkOpen) {
        const dt = document.getElementById("global-drop-title");
        const ds = document.getElementById("global-drop-sub");
        if (dt) dt.textContent = T("win_drop_global_title", "Drop .ovpn / .zip files to import");
        if (ds) ds.textContent = T("win_drop_global_sub", "Opens Bulk Import and detects server groups automatically");
        dropOverlay?.classList.remove("hidden");
      }
    });
    window.addEventListener("dragover", (e) => { e.preventDefault(); });
    window.addEventListener("dragleave", () => {
      globalDragDepth = Math.max(0, globalDragDepth - 1);
      if (globalDragDepth === 0) dropOverlay?.classList.add("hidden");
    });
    window.addEventListener("drop", (e) => {
      e.preventDefault();
      hideGlobalDrop();
      const dropped = Array.from(e.dataTransfer?.files || []);
      if (dropped.length === 0) return;
      const bulkOpen = !!document.getElementById("bi-drop") && !document.getElementById("overlay-host")?.classList.contains("hidden");
      if (bulkOpen && typeof window.__minabProcessDropped === "function") {
        window.__minabProcessDropped(dropped);
      } else {
        openBulkImportOverlay({ initialDroppedFiles: dropped });
      }
    });

    B.on("externalFilesOpened", (p) => {
      if (Array.isArray(p?.paths) && p.paths.length > 0) {
        const bulkOpen = !!document.getElementById("bi-drop") && !document.getElementById("overlay-host")?.classList.contains("hidden");
        if (bulkOpen && typeof window.__minabStageExternalPaths === "function") {
          window.__minabStageExternalPaths(p.paths);
        } else {
          openBulkImportOverlay({ initialExternalPaths: p.paths });
        }
      }
    });

    document.querySelectorAll(".nav-tab").forEach((b) => {
      b.onclick = () => switchTab(b.getAttribute("data-tab"));
    });
    document.getElementById("btn-top-import").onclick = openBulkImportOverlay;
    document.getElementById("btn-top-smart").onclick = () => {
      const rows = filterAndSort(configsCat, configsSearch, true);
      openSmartToolsFor(rows, configsCat);
    };

    B.on("profilesChanged", scheduleReloadState);
    B.on("ipUpdated", (ipInfo) => {
      if (appState?.connection) appState.connection.ipInfo = ipInfo;
      if (activeTab === "home") renderHome();
    });
    B.on("connectionChanged", (conn) => {
      if (appState) appState.connection = conn;
      if (homeOrb) homeOrb.setState(appState?.testRunning ? "disabled" : conn.state || "disconnected");
      if (activeTab === "home") renderHome();
      else if (activeTab === "configs") renderConfigs();
    });
    B.on("testingUuids", (p) => {
      if (appState) appState.testingUuids = p?.uuids || [];
      if (pendingTestingRaf) return;
      pendingTestingRaf = true;
      requestAnimationFrame(() => {
        pendingTestingRaf = false;
        if (activeTab === "home") renderHome();
        else if (activeTab === "configs") renderConfigs();
      });
    });
    B.on("testProgress", (p) => {
      testPanel = { ...p, dismissed: false };
      const nowRunning = !!p.running;
      if (appState) appState.testRunning = nowRunning;
      const slotId = activeTab === "home" ? "home-test-slot" : activeTab === "configs" ? "cfg-test-slot" : null;
      const slotEl = slotId ? document.getElementById(slotId) : null;
      if (slotEl && nowRunning === lastRenderedTestRunning) {
        slotEl.innerHTML = buildTestPanelHtml();
        bindTestPanelHandlers();
        if (homeOrb && activeTab === "home") homeOrb.setState(nowRunning ? "disabled" : (appState?.connection?.state || "disconnected"));
        return;
      }
      lastRenderedTestRunning = nowRunning;
      if (activeTab === "home") renderHome();
      else if (activeTab === "configs") renderConfigs();
    });
    B.on("trafficTick", (tick) => {
      if (appState?.connection) {
        Object.assign(appState.connection, tick);
        const dl = document.getElementById("hl-down");
        const up = document.getElementById("hl-up");
        const dur = document.getElementById("hl-dur");
        const tot = document.getElementById("hl-tot");
        if (dl) dl.textContent = `↓ ${MinabCharts.formatSpeedBps(tick.downBps)}`;
        if (up) up.textContent = `↑ ${MinabCharts.formatSpeedBps(tick.upBps)}`;
        if (dur) dur.textContent = formatDuration(tick.connectedSinceMs);
        if (tot) tot.textContent = MinabCharts.formatBytes((tick.downBytes || 0) + (tick.upBytes || 0));
        if (activeTab === "graph") {
          const gd = document.getElementById("gr-down");
          const gu = document.getElementById("gr-up");
          const gdt = document.getElementById("gr-down-tot");
          const gut = document.getElementById("gr-up-tot");
          if (gd) gd.textContent = `↓ ${MinabCharts.formatSpeedBps(tick.downBps)}`;
          if (gu) gu.textContent = `↑ ${MinabCharts.formatSpeedBps(tick.upBps)}`;
          if (gdt) gdt.textContent = MinabCharts.formatBytes(tick.downBytes);
          if (gut) gut.textContent = MinabCharts.formatBytes(tick.upBytes);
          B.call("getGraphData", { period: graphPeriod }).then((d) => {
            graphCache = d;
            renderGraphCanvases();
          }).catch(() => {});
        }
      }
    });
    B.on("openVpnLogLine", (p) => {
      if (activeDiagOverlayTab === "ovpnlog" && p?.line) {
        const pre = document.getElementById("diag-log-pre");
        if (pre) {
          pre.textContent = (pre.textContent ? pre.textContent + "\n" : "") + p.line;
          pre.scrollTop = pre.scrollHeight;
        }
      }
    });
    B.on("redetectProgress", (p) => {
      redetectProgress = p;
      if (redetectRenderFn) redetectRenderFn();
      const lbl = document.getElementById("bi-redetect-label");
      if (lbl && p) {
        lbl.textContent = p.running
          ? T("minab_import_categorising", "Detecting countries… %1$d / %2$d", p.done, p.total)
          : T("minab_redetect_done", "Updated %1$d / %2$d", p.updated || 0, p.total || 0);
      } else if (!p?.running && p?.updated !== undefined) {
        MinabToast(T("minab_redetect_done", "Updated %1$d of %2$d servers", p.updated, p.total));
      }
    });
    B.on("toastKey", (p) => MinabToast(T(p?.key, p?.key)));
    B.on("adminRequired", (p) => {
      D.confirm({
        title: T("win_relaunch_admin", "Run as Admin"),
        message: T("win_admin_banner", "Administrator access is required to create the Wintun VPN adapter."),
        positiveText: T("win_relaunch_admin", "Run as Admin"),
        onConfirm: () => B.call("restartAsAdmin", { pendingArg: p?.uuid ? `--connect ${p.uuid}` : "" }),
      });
    });

    await reloadState();
    const isSmoke = new URLSearchParams(location.search).get("smoke") === "1";
    if (!isSmoke) {
      triggerUpdateCheck(false);
      B.call("takePendingExternalFiles").then((p) => {
        if (Array.isArray(p?.paths) && p.paths.length > 0) {
          openBulkImportOverlay({ initialExternalPaths: p.paths });
        }
      }).catch(() => {});
    }

    if (durationTimer) clearInterval(durationTimer);
    durationTimer = setInterval(() => {
      if (appState?.connection?.state === "connected") {
        const dur = document.getElementById("hl-dur");
        if (dur) dur.textContent = formatDuration(appState.connection.connectedSinceMs);
      }
    }, 1000);

    let ok = !bootError && runtimeErrors.length === 0 && !!appState && !!document.getElementById("tab-home")?.innerHTML;
    let detail = ok ? "ui_loaded" : (bootError || runtimeErrors.join("; "));
    if (ok && isSmoke) {
      try {
        const smokeRes = await runExpandedSmokeTest();
        ok = smokeRes.ok;
        detail = smokeRes.detail;
      } catch (err) {
        reportClientError(err);
        ok = false;
        detail = err?.stack || err?.message || String(err);
      }
    }
    try { await B.call("smokeReady", { ok, detail }); } catch {}
  }

  document.addEventListener("DOMContentLoaded", init);
})();
