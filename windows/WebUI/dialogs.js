// Shared Minab WebView2 Bridge, Modal Dialogs & Clean Vector Icons
(function () {
  let reqSeq = 1;
  const pending = new Map();
  const eventListeners = new Map();

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", (ev) => {
      const msg = typeof ev.data === "string" ? JSON.parse(ev.data) : ev.data;
      if (!msg) return;
      if (msg.id && pending.has(msg.id)) {
        const { resolve, reject } = pending.get(msg.id);
        pending.delete(msg.id);
        if (msg.ok) resolve(msg.result);
        else reject(new Error(msg.error || "Unknown error"));
        return;
      }
      if (msg.eventName) {
        const list = eventListeners.get(msg.eventName) || [];
        list.forEach((cb) => {
          try { cb(msg.payload); } catch (e) { console.error(e); }
        });
      }
    });
  }

  window.MinabBridge = {
    call(action, params = {}) {
      if (!window.chrome || !window.chrome.webview) {
        return Promise.resolve({});
      }
      const id = String(reqSeq++);
      return new Promise((resolve, reject) => {
        pending.set(id, { resolve, reject });
        window.chrome.webview.postMessage({ id, action, params });
      });
    },
    callWithFiles(action, params = {}, files = []) {
      if (!window.chrome || !window.chrome.webview) {
        return Promise.resolve({ needFallback: true });
      }
      const wv = window.chrome.webview;
      if (!files || files.length === 0 || typeof wv.postMessageWithAdditionalObjects !== "function") {
        return Promise.resolve({ needFallback: true });
      }
      const id = String(reqSeq++);
      return new Promise((resolve, reject) => {
        pending.set(id, { resolve, reject });
        try {
          wv.postMessageWithAdditionalObjects({ id, action, params }, files);
        } catch (err) {
          pending.delete(id);
          reject(err);
        }
      });
    },
    on(eventName, cb) {
      if (!eventListeners.has(eventName)) eventListeners.set(eventName, []);
      eventListeners.get(eventName).push(cb);
    },
  };

  const esc = (s) =>
    String(s ?? "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");

  const svg = (inner, size = 15, fill = "none", extra = "") =>
    `<span class="ico-inline" ${extra}><svg viewBox="0 0 24 24" width="${size}" height="${size}" fill="${fill}" stroke="currentColor" stroke-width="1.85" stroke-linecap="round" stroke-linejoin="round">${inner}</svg></span>`;

  window.MinabIcons = {
    tune: (s = 16) => svg('<line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="1" y1="14" x2="7" y2="14"/><line x1="9" y1="8" x2="15" y2="8"/><line x1="17" y1="16" x2="23" y2="16"/>', s),
    history: (s = 16) => svg('<circle cx="12" cy="12" r="9"/><polyline points="12 7 12 12 15.5 14"/>', s),
    bolt: (s = 15) => svg('<polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/>', s),
    star: (filled, s = 15) => svg('<polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2"/>', s, filled ? "currentColor" : "none"),
    edit: (s = 14) => svg('<path d="M12 20h9"/><path d="M16.5 3.5a2.121 2.121 0 0 1 3 3L7 19l-4 1 1-4L16.5 3.5z"/>', s),
    wrench: (s = 16) => svg('<path d="M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z"/>', s),
    sparkles: (s = 15) => svg('<path d="M12 3l1.7 4.3L18 9l-4.3 1.7L12 15l-1.7-4.3L6 9l4.3-1.7z"/><path d="M19 15l.9 2.1L22 18l-2.1.9L19 21l-.9-2.1L16 18l2.1-.9z"/>', s),
    key: (s = 14) => svg('<circle cx="7.5" cy="15.5" r="4.5"/><path d="m21 2-9.6 9.6"/><path d="m15.5 7.5 3 3L22 7l-3-3"/>', s),
    save: (s = 14) => svg('<path d="M19 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11l5 5v11a2 2 0 0 1-2 2z"/><polyline points="17 21 17 13 7 13 7 21"/><polyline points="7 3 7 8 15 8"/>', s),
    share: (s = 14) => svg('<path d="M4 12v8a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-8"/><polyline points="16 6 12 2 8 6"/><line x1="12" y1="2" x2="12" y2="15"/>', s),
    shield: (s = 15) => svg('<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/>', s),
    signal: (s = 11) => svg('<path d="M2 20h.01"/><path d="M7 20v-4"/><path d="M12 20v-8"/><path d="M17 20v-12"/>', s),
    wifi: (s = 14) => svg('<path d="M5 12.55a11 11 0 0 1 14.08 0"/><path d="M8.53 16.11a6 6 0 0 1 6.95 0"/><line x1="12" y1="20" x2="12.01" y2="20"/>', s),
    globe: (s = 15) => svg('<circle cx="12" cy="12" r="10"/><line x1="2" y1="12" x2="22" y2="12"/><path d="M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z"/>', s),
    folder: (s = 15) => svg('<path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"/>', s),
    pkg: (s = 14) => svg('<path d="M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16z"/><polyline points="3.27 6.96 12 12.01 20.73 6.96"/><line x1="12" y1="22.08" x2="12" y2="12"/>', s),
    sort: (s = 14) => svg('<path d="m7 15 5 5 5-5"/><path d="m7 9 5-5 5 5"/>', s),
    trash: (s = 14) => svg('<polyline points="3 6 5 6 21 6"/><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"/>', s),
    copy: (s = 14) => svg('<rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/>', s),
    broom: (s = 15) => svg('<path d="M21 4H8l-7 8 7 8h13a2 2 0 0 0 2-2V6a2 2 0 0 0-2-2z"/><line x1="18" y1="9" x2="12" y2="15"/><line x1="12" y1="9" x2="18" y2="15"/>', s),
    alert: (s = 15) => svg('<circle cx="12" cy="12" r="10"/><line x1="12" y1="8" x2="12" y2="12"/><line x1="12" y1="16" x2="12.01" y2="16"/>', s),
    play: (s = 14) => svg('<polygon points="5 3 19 12 5 21 5 3"/>', s),
    stop: (s = 14) => svg('<rect x="5" y="5" width="14" height="14" rx="2"/>', s),
    flask: (s = 14) => svg('<path d="M9 3h6"/><path d="M10 3v6l-4.5 7.5A2 2 0 0 0 7.2 19h9.6a2 2 0 0 0 1.7-2.5L14 9V3"/>', s),
    eye: (s = 15) => svg('<path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z"/><circle cx="12" cy="12" r="3"/>', s),
    pin: (s = 15) => svg('<path d="M12 17v5"/><path d="M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z"/>', s),
    refresh: (s = 15) => svg('<polyline points="23 4 23 10 17 10"/><path d="M20.49 15a9 9 0 1 1-2.12-9.36L23 10"/>', s),
    help: (s = 15) => svg('<circle cx="12" cy="12" r="10"/><path d="M9.09 9a3 3 0 0 1 5.83 1c0 2-3 3-3 3"/><line x1="12" y1="17" x2="12.01" y2="17"/>', s),
    terminal: (s = 15) => svg('<polyline points="4 17 10 11 4 5"/><line x1="12" y1="19" x2="20" y2="19"/>', s),
    bug: (s = 15) => svg('<rect x="8" y="6" width="8" height="14" rx="4"/><path d="m19 7-3 2"/><path d="m5 7 3 2"/><path d="m19 19-3-2"/><path d="m5 19 3-2"/><path d="M20 13h-4"/><path d="M4 13h4"/><path d="m10 4 1 2"/><path d="m14 4-1 2"/>', s),
    fastForward: (s = 15) => svg('<polygon points="13 19 22 12 13 5 13 19"/><polygon points="2 19 11 12 2 5 2 19"/>', s),
    grid: (s = 14) => svg('<rect x="3" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="3" width="7" height="7" rx="1.5"/><rect x="3" y="14" width="7" height="7" rx="1.5"/><rect x="14" y="14" width="7" height="7" rx="1.5"/>', s),
    file: (s = 15) => svg('<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/><line x1="16" y1="13" x2="8" y2="13"/><line x1="16" y1="17" x2="8" y2="17"/>', s),
    info: (s = 15) => svg('<circle cx="12" cy="12" r="10"/><line x1="12" y1="16" x2="12" y2="12"/><line x1="12" y1="8" x2="12.01" y2="8"/>', s),
    chevronDown: (s = 14) => svg('<polyline points="6 9 12 15 18 9"/>', s),
    chevLeft: (s = 13) => svg('<polyline points="15 18 9 12 15 6"/>', s),
    chevRight: (s = 13) => svg('<polyline points="9 18 15 12 9 6"/>', s),
    download: (s = 15) => svg('<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" y1="15" x2="12" y2="3"/>', s),
    check: (s = 13) => svg('<polyline points="20 6 9 17 4 12"/>', s),
    close: (s = 12) => svg('<line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/>', s),
  };

  window.MinabToast = function (text, ms = 2400) {
    const host = document.getElementById("toast-root");
    if (!host) return;
    const pill = document.createElement("div");
    pill.className = "toast-pill";
    pill.textContent = text;
    host.appendChild(pill);
    setTimeout(() => {
      pill.style.opacity = "0";
      pill.style.transition = "opacity 0.25s";
      setTimeout(() => pill.remove(), 260);
    }, ms);
  };

  const modalRoot = () => document.getElementById("modal-root");
  const I = window.MinabIcons;

  function closeModal() {
    const r = modalRoot();
    r.classList.add("hidden");
    r.innerHTML = "";
  }

  function openModal({ title, bodyHtml, buttonsHtml = "", onBind }) {
    const r = modalRoot();
    r.classList.remove("hidden");
    r.innerHTML = `
      <div class="modal-card" role="dialog">
        <div class="modal-head">
          <span>${title}</span>
          <button class="row-icon-btn" id="dlg-x" aria-label="Close">${I.close(14)}</button>
        </div>
        <div class="modal-body">${bodyHtml}</div>
        ${buttonsHtml ? `<div class="modal-foot">${buttonsHtml}</div>` : ""}
      </div>
    `;
    r.onclick = (e) => {
      if (e.target === r) closeModal();
    };
    const xBtn = document.getElementById("dlg-x");
    if (xBtn) xBtn.onclick = closeModal;
    if (onBind) onBind(r);
  }

  const t = (k, f, ...a) => window.MinabI18n.t(k, f, ...a);

  window.MinabDialogs = {
    esc,
    closeModal,
    openModal,

    confirm({ title, message, positiveText, negativeText = "", danger = false, checkboxText = "", onConfirm }) {
      const cbHtml = checkboxText
        ? `<label style="display:flex;align-items:center;gap:8px;margin-top:10px;font-size:12px;cursor:pointer;">
             <input type="checkbox" id="dlg-opt-cb" style="accent-color:var(--indigo);width:16px;height:16px;" />
             <span>${esc(checkboxText)}</span>
           </label>`
        : "";
      openModal({
        title: esc(title),
        bodyHtml: `<div style="line-height:1.55;white-space:pre-line;">${esc(message)}</div>${cbHtml}`,
        buttonsHtml: `
          <button class="btn btn-outline" id="dlg-cancel">${esc(negativeText || t("cancel", "Cancel"))}</button>
          <button class="btn ${danger ? "btn-danger-outline" : "btn-primary"}" id="dlg-ok">${esc(positiveText || t("ok", "OK"))}</button>
        `,
        onBind: () => {
          document.getElementById("dlg-cancel").onclick = closeModal;
          document.getElementById("dlg-ok").onclick = async () => {
            const checked = !!document.getElementById("dlg-opt-cb")?.checked;
            closeModal();
            await onConfirm(checked);
          };
        },
      });
    },

    prompt({ title, subtitle = "", initialValue = "", placeholder = "", positiveText = "", onSubmit }) {
      openModal({
        title: esc(title),
        bodyHtml: `
          ${subtitle ? `<div style="color:var(--text-secondary);margin-bottom:8px;">${esc(subtitle)}</div>` : ""}
          <input class="input-box" id="dlg-prompt-input" value="${esc(initialValue)}" placeholder="${esc(placeholder)}" />
        `,
        buttonsHtml: `
          <button class="btn btn-outline" id="dlg-cancel">${esc(t("cancel", "Cancel"))}</button>
          <button class="btn btn-primary" id="dlg-ok">${esc(positiveText || t("save", "Save"))}</button>
        `,
        onBind: () => {
          const inp = document.getElementById("dlg-prompt-input");
          inp.focus();
          inp.select();
          document.getElementById("dlg-cancel").onclick = closeModal;
          const submit = async () => {
            const v = inp.value.trim();
            closeModal();
            await onSubmit(v);
          };
          document.getElementById("dlg-ok").onclick = submit;
          inp.onkeydown = (e) => { if (e.key === "Enter") submit(); };
        },
      });
    },

    picker({ title, subtitle = "", options, selectedValue = null, onSelect }) {
      const listHtml = options
        .map(
          (o, i) => `
          <button class="action-sheet-item" data-idx="${i}">
            <span style="display:flex;align-items:center;gap:8px;">
              ${o.flag ? `<img class="chip-flag" src="assets/flags/${esc(o.flag)}.svg" onerror="this.style.display='none'" />` : ""}
              <span style="font-weight:${o.value === selectedValue ? 700 : 500};color:${o.value === selectedValue ? "var(--indigo)" : "var(--text-primary)"};">
                ${esc(o.label)}
              </span>
            </span>
            <span class="action-sheet-sub">${o.sub ? esc(o.sub) : (o.value === selectedValue ? I.check(14) : "")}</span>
          </button>`
        )
        .join("");
      openModal({
        title: esc(title),
        bodyHtml: `${subtitle ? `<div style="color:var(--text-secondary);margin-bottom:6px;">${esc(subtitle)}</div>` : ""}${listHtml}`,
        buttonsHtml: `<button class="btn btn-outline" id="dlg-cancel">${esc(t("cancel", "Cancel"))}</button>`,
        onBind: (r) => {
          document.getElementById("dlg-cancel").onclick = closeModal;
          r.querySelectorAll("[data-idx]").forEach((btn) => {
            btn.onclick = () => {
              const opt = options[Number(btn.getAttribute("data-idx"))];
              closeModal();
              onSelect(opt);
            };
          });
        },
      });
    },

    showCredentials({ title, scopeSummary, isAllWarning, targetUuids, initialUser = "", state, showSaveDefault = true, onDone }) {
      const hasSaved = !!state?.hasSavedSharedCreds;
      const savedUser = state?.savedSharedUsername || "";
      openModal({
        title: esc(title || t("minab_configs_login_btn", "Set username & password")),
        bodyHtml: `
          <div class="scope-box ${isAllWarning ? "scope-amber" : "scope-green"}">${esc(scopeSummary)}</div>
          <label style="font-size:11.5px;color:var(--text-secondary);">${esc(t("minab_username", "Username"))}</label>
          <input class="input-box" id="cred-user" value="${esc(initialUser)}" style="margin:4px 0 10px;" />
          <label style="font-size:11.5px;color:var(--text-secondary);">${esc(t("minab_password", "Password"))}</label>
          <div style="position:relative;margin:4px 0 10px;">
            <input class="input-box" id="cred-pass" type="password" />
            <button type="button" id="cred-eye" class="search-clear" title="${esc(t("minab_toggle_password", "Toggle"))}">${I.eye(15)}</button>
          </div>
          ${hasSaved ? `<button type="button" class="btn btn-outline btn-sm" id="cred-fill" style="width:100%;margin-bottom:8px;">${esc(t("minab_fill_saved_login", "Use saved: %1$s", savedUser))}</button>` : ""}
          ${showSaveDefault ? `
            <label style="display:flex;align-items:center;gap:8px;font-size:12px;cursor:pointer;margin-top:4px;">
              <input type="checkbox" id="cred-save-def" style="accent-color:var(--indigo);width:16px;height:16px;" />
              <span>${esc(t("minab_creds_save_default", "Save as default for future imports"))}</span>
            </label>` : ""}
        `,
        buttonsHtml: `
          <button class="btn btn-outline" id="dlg-cancel">${esc(t("cancel", "Cancel"))}</button>
          <button class="btn btn-primary" id="dlg-save">${esc(t("minab_apply_credentials", "Apply to configs"))}</button>
        `,
        onBind: () => {
          const uInp = document.getElementById("cred-user");
          const pInp = document.getElementById("cred-pass");
          document.getElementById("cred-eye").onclick = () => {
            pInp.type = pInp.type === "password" ? "text" : "password";
          };
          const fillBtn = document.getElementById("cred-fill");
          if (fillBtn) {
            fillBtn.onclick = async () => {
              try {
                const c = await window.MinabBridge.call("getSavedSharedCreds");
                uInp.value = c.username || savedUser;
                pInp.value = c.password || "";
                MinabToast(t("minab_fill_saved_creds", "Filled saved credentials"));
              } catch (err) {
                MinabToast(err?.message || String(err));
              }
            };
          }
          document.getElementById("dlg-cancel").onclick = closeModal;
          document.getElementById("dlg-save").onclick = async () => {
            const username = uInp.value.trim();
            const password = pInp.value;
            const saveDefault = !!document.getElementById("cred-save-def")?.checked;
            const res = await window.MinabBridge.call("setCredentials", {
              uuids: targetUuids,
              username,
              password,
              saveDefault,
            });
            closeModal();
            MinabToast(t("minab_credentials_applied", "Applied to %1$d profiles", res.updated || 0));
            onDone && onDone();
          };
        },
      });
    },

    showSort(currentMode, onPick) {
      const opts = [
        { mode: 2, label: t("minab_sort_opt_real", "Best (Real Test)"), badge: t("minab_sort_best_badge", "BEST · RECOMMENDED") },
        { mode: 1, label: t("minab_sort_opt_ping", "Ping Speed") },
        { mode: 4, label: t("minab_sort_opt_country", "Country / Group") },
        { mode: 0, label: t("minab_sort_opt_name", "Name (A–Z)") },
        { mode: 3, label: t("minab_sort_opt_lru", "Recently Used") },
      ];
      openModal({
        title: esc(t("minab_sort_title", "Sort servers")),
        bodyHtml: opts
          .map(
            (o) => `
          <button class="action-sheet-item" data-sort="${o.mode}">
            <span style="font-weight:${o.mode === currentMode ? 700 : 500};color:${o.mode === currentMode ? "var(--indigo)" : "var(--text-primary)"};">
              ${esc(o.label)}
            </span>
            <span style="display:inline-flex;align-items:center;gap:6px;">
              ${o.badge ? `<span style="background:var(--connected-bg);color:var(--connected);padding:2px 8px;border-radius:999px;font-size:10px;font-weight:700;">${esc(o.badge)}</span>` : ""}
              ${o.mode === currentMode ? I.check(14) : ""}
            </span>
          </button>`
          )
          .join(""),
        buttonsHtml: `<button class="btn btn-outline" id="dlg-close">${esc(t("close", "Close"))}</button>`,
        onBind: (r) => {
          document.getElementById("dlg-close").onclick = closeModal;
          r.querySelectorAll("[data-sort]").forEach((btn) => {
            btn.onclick = () => {
              const mode = Number(btn.getAttribute("data-sort"));
              closeModal();
              onPick(mode);
            };
          });
        },
      });
    },

    showSmartTools(state, handlers) {
      const m = state.maintenance || {};
      const items = [
        { id: "redetect", icon: I.globe(16), title: t("minab_redetect_btn", "Re-detect IP"), sub: t("minab_smart_redetect_sub", "Refresh server countries via IP lookup") },
        { id: "cleanEmpty", icon: I.broom(16), title: t("minab_clean_empty_title", "Clean empty groups"), sub: t("minab_smart_clean_empty_sub", "Remove empty auto or manual groups"), badge: (m.emptyAutoCount || 0) + (m.emptyManualCount || 0) },
        { id: "dedup", icon: I.sparkles(16), title: t("minab_remove_duplicates", "Remove duplicates"), sub: t("minab_smart_dedup_sub", "Merge duplicates while keeping all groups & stars"), badge: m.duplicateCount || 0 },
        { id: "dead", icon: I.alert(16), title: t("minab_dead_servers_title", "Never-working servers"), sub: t("minab_smart_dead_sub", "Inspect servers that repeatedly fail tests"), badge: m.deadCount || 0 },
        { id: "failed", icon: I.trash(16), title: t("minab_remove_inactive", "Delete failed / inactive"), sub: t("minab_smart_failed_sub", "Clean failed servers without touching untested ones"), badge: m.failedCount || 0 },
        { id: "categories", icon: I.folder(16), title: t("minab_manage_categories", "Manage categories"), sub: `${(state.categories || []).length} groups` },
      ];
      openModal({
        title: `${I.sparkles(16)} <span>${esc(t("minab_smart_tools_title", "Smart Tools"))}</span>`,
        bodyHtml: items
          .map(
            (it) => `
          <button class="action-sheet-item" data-tool="${it.id}">
            <div style="display:flex;align-items:center;gap:10px;min-width:0;">
              <span style="color:var(--indigo);display:inline-flex;">${it.icon}</span>
              <div style="min-width:0;">
                <div style="font-weight:600;">${esc(it.title)}</div>
                <div class="action-sheet-sub">${esc(it.sub)}</div>
              </div>
            </div>
            ${it.badge > 0 ? `<span class="pct-pill">${it.badge}</span>` : ""}
          </button>`
          )
          .join(""),
        buttonsHtml: `<button class="btn btn-outline" id="dlg-close">${esc(t("close", "Close"))}</button>`,
        onBind: (r) => {
          document.getElementById("dlg-close").onclick = closeModal;
          r.querySelectorAll("[data-tool]").forEach((b) => {
            b.onclick = () => {
              const id = b.getAttribute("data-tool");
              closeModal();
              handlers[id] && handlers[id]();
            };
          });
        },
      });
    },

    showManageCategories(state, onRefresh) {
      const renderBody = () => {
        const cats = (state.categories || []).filter((c) => c.name !== "Uncategorized");
        const m = state.maintenance || {};
        const emptyTotal = (m.emptyAutoCount || 0) + (m.emptyManualCount || 0);
        return `
          <div style="display:flex;gap:6px;margin-bottom:10px;">
            <button class="btn btn-primary btn-sm" id="cat-add-btn" style="flex:1;">+ ${esc(t("minab_new_group", "New group"))}</button>
            ${emptyTotal > 0 ? `<button class="btn btn-outline btn-sm" id="cat-clean-empty">${esc(t("minab_clean_empty_pill_fmt", "Clean empty (%1$d)", emptyTotal))}</button>` : ""}
          </div>
          ${cats.length === 0 ? `<div style="color:var(--text-secondary);text-align:center;padding:12px;">No groups yet</div>` : ""}
          ${cats
            .map(
              (c, idx) => `
            <div class="setting-row" style="cursor:default;">
              <div style="display:flex;align-items:center;gap:8px;min-width:0;flex:1;">
                ${c.flag ? `<img class="chip-flag" src="assets/flags/${esc(c.flag)}.svg" onerror="this.src='assets/flags/globe.svg'" />` : ""}
                <div style="min-width:0;">
                  <div class="setting-title" style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(c.name)}</div>
                  <div class="setting-sub">${c.count} servers · ${c.isManual ? esc(t("minab_group_manual_tag", "Manual")) : "Auto"}</div>
                </div>
              </div>
              <div style="display:flex;gap:3px;">
                <button class="row-icon-btn" data-up="${idx}" title="Up" ${idx === 0 ? "disabled" : ""}>▲</button>
                <button class="row-icon-btn" data-dn="${idx}" title="Down" ${idx === cats.length - 1 ? "disabled" : ""}>▼</button>
                <button class="row-icon-btn" data-ren="${esc(c.name)}" title="Rename">${I.edit(14)}</button>
                <button class="row-icon-btn" data-del="${esc(c.name)}" title="Delete" style="color:var(--danger);">${I.trash(14)}</button>
              </div>
            </div>`
            )
            .join("")}
        `;
      };

      const bind = () => {
        const cats = (state.categories || []).filter((c) => c.name !== "Uncategorized");
        document.getElementById("cat-add-btn").onclick = () => {
          this.prompt({
            title: t("minab_new_group", "New group"),
            placeholder: "e.g. Streaming, VIP",
            onSubmit: async (name) => {
              if (!name) return;
              await window.MinabBridge.call("createCategory", { name });
              await onRefresh();
            },
          });
        };
        const cleanBtn = document.getElementById("cat-clean-empty");
        if (cleanBtn) {
          cleanBtn.onclick = () => this.showCleanEmptyDialog(state, onRefresh);
        }
        modalRoot().querySelectorAll("[data-up]").forEach((b) => {
          b.onclick = async () => {
            const idx = Number(b.getAttribute("data-up"));
            if (idx <= 0) return;
            const order = cats.map((x) => x.name);
            [order[idx - 1], order[idx]] = [order[idx], order[idx - 1]];
            await window.MinabBridge.call("reorderCategories", { order });
            await onRefresh(true);
          };
        });
        modalRoot().querySelectorAll("[data-dn]").forEach((b) => {
          b.onclick = async () => {
            const idx = Number(b.getAttribute("data-dn"));
            if (idx >= cats.length - 1) return;
            const order = cats.map((x) => x.name);
            [order[idx + 1], order[idx]] = [order[idx], order[idx + 1]];
            await window.MinabBridge.call("reorderCategories", { order });
            await onRefresh(true);
          };
        });
        modalRoot().querySelectorAll("[data-ren]").forEach((b) => {
          b.onclick = () => {
            const oldName = b.getAttribute("data-ren");
            this.prompt({
              title: t("minab_rename_category", "Rename group"),
              initialValue: oldName,
              onSubmit: async (newName) => {
                if (!newName || newName === oldName) return;
                await window.MinabBridge.call("renameCategory", { oldName, newName });
                await onRefresh();
              },
            });
          };
        });
        modalRoot().querySelectorAll("[data-del]").forEach((b) => {
          b.onclick = () => {
            const name = b.getAttribute("data-del");
            this.confirm({
              title: t("minab_delete_category", "Delete group"),
              message: `Delete group "${name}"? Servers inside will stay available in other groups or Uncategorized.`,
              danger: true,
              positiveText: t("delete", "Delete"),
              onConfirm: async () => {
                await window.MinabBridge.call("deleteCategory", { name });
                await onRefresh();
              },
            });
          };
        });
      };

      openModal({
        title: esc(t("minab_manage_categories", "Manage categories")),
        bodyHtml: renderBody(),
        buttonsHtml: `<button class="btn btn-outline" id="dlg-close">${esc(t("close", "Close"))}</button>`,
        onBind: () => {
          document.getElementById("dlg-close").onclick = closeModal;
          bind();
        },
      });
    },

    showCleanEmptyDialog(state, onDone) {
      const m = state.maintenance || {};
      const autoCnt = m.emptyAutoCount || 0;
      const manCnt = m.emptyManualCount || 0;
      if (autoCnt === 0 && manCnt === 0) {
        MinabToast(t("minab_no_empty_groups", "No empty groups to clean."));
        return;
      }
      let msg = "";
      if (autoCnt > 0 && manCnt > 0) msg = t("minab_clean_empty_msg_both", "Remove %1$d empty auto group(s). You also have %2$d empty manual group(s).", autoCnt, manCnt);
      else if (autoCnt > 0) msg = t("minab_clean_empty_msg_auto", "Remove %1$d empty automatic country group(s)?", autoCnt);
      else msg = t("minab_clean_empty_msg_manual", "Only %1$d empty manual group(s) remain.", manCnt);

      this.confirm({
        title: t("minab_clean_empty_title", "Clean empty groups"),
        message: msg,
        positiveText: t("minab_clean_empty_action", "Clean"),
        checkboxText: manCnt > 0 ? t("minab_clean_empty_include_manual", "Also delete %1$d empty manual group(s)", manCnt) : "",
        onConfirm: async (includeManual) => {
          const res = await window.MinabBridge.call("cleanEmptyGroups", { includeManual: includeManual || autoCnt === 0 });
          MinabToast(t("minab_empty_groups_cleaned", "Removed %1$d empty group(s).", res.removed || 0));
          await onDone();
        },
      });
    },

    showDeleteFailedDialog(state, onDone) {
      const m = state.maintenance || {};
      const fCnt = m.failedCount || 0;
      const uCnt = m.untestedCount || 0;
      if (fCnt === 0 && uCnt === 0) {
        MinabToast(t("minab_no_inactive", "No failed servers found."));
        return;
      }
      let msg = "";
      if (fCnt > 0 && uCnt > 0) msg = t("minab_delete_failed_msg_with_untested", "Delete %1$d failed server(s)? %2$d untested server(s) are protected by default.", fCnt, uCnt);
      else if (fCnt > 0) msg = t("minab_delete_failed_msg_only", "Delete %1$d failed server(s)? Working and untested servers are safe.", fCnt);
      else msg = t("minab_delete_failed_msg_none_tested", "No failed servers found. %1$d server(s) are untested.", uCnt);

      this.confirm({
        title: t("minab_remove_inactive", "Delete failed / inactive"),
        message: msg,
        danger: true,
        positiveText: t("delete", "Delete"),
        checkboxText: uCnt > 0 ? t("minab_delete_failed_include_untested", "Also delete %1$d untested server(s)", uCnt) : "",
        onConfirm: async (includeUntested) => {
          const res = await window.MinabBridge.call("deleteFailedServers", { includeUntested });
          MinabToast(t("minab_inactive_removed", "Deleted %1$d failed server(s).", res.deleted || 0));
          await onDone();
        },
      });
    },

    async showDeadServersDialog(onDone) {
      let minFails = 2;
      let minNetworks = 1;
      const checked = new Set();

      const loadAndRender = async () => {
        const list = await window.MinabBridge.call("getDeadServers", { minFails, minNetworks });
        checked.clear();
        list.forEach((x) => checked.add(x.uuid));
        openModal({
          title: esc(t("minab_dead_servers_title", "Never-working servers")),
          bodyHtml: `
            <div class="scope-box scope-green">${esc(t("minab_dead_servers_safe_hint", "Only servers with 0 passes appear here."))}</div>
            <div style="display:flex;gap:6px;margin-bottom:8px;">
              <button class="chip ${minFails === 2 && minNetworks === 1 ? "selected" : ""}" id="dead-f2">${esc(t("minab_dead_filter_2fails", "2+ fails"))}</button>
              <button class="chip ${minFails === 3 && minNetworks === 1 ? "selected" : ""}" id="dead-f3">${esc(t("minab_dead_filter_3fails", "3+ fails"))}</button>
              <button class="chip ${minNetworks >= 2 ? "selected" : ""}" id="dead-fnet">${esc(t("minab_dead_filter_2nets", "2+ networks"))}</button>
            </div>
            <div style="font-size:11.5px;color:var(--text-secondary);margin-bottom:6px;">
              ${esc(t("minab_dead_found_count", "%1$d persistently failing server(s)", list.length))}
            </div>
            ${
              list.length === 0
                ? `<div style="padding:18px;text-align:center;color:var(--text-secondary);">${esc(t("minab_dead_servers_empty", "None matching this filter."))}</div>`
                : list
                    .map(
                      (item) => `
                  <label class="setting-row">
                    <input type="checkbox" class="dead-cb row-cb" data-uuid="${esc(item.uuid)}" checked />
                    <img class="row-flag" src="assets/flags/${esc(item.flag || "globe")}.svg" onerror="this.src='assets/flags/globe.svg'" />
                    <div class="setting-info">
                      <div class="setting-title">${esc(item.name)}</div>
                      <div class="setting-sub">[${esc(item.groups)}] · ${esc(t("minab_dead_badge_fmt", "%1$d fails · %2$d net(s)", item.totalTests, item.networkCount))}</div>
                    </div>
                  </label>`
                    )
                    .join("")
            }
          `,
          buttonsHtml: `
            <button class="btn btn-outline" id="dlg-close">${esc(t("close", "Close"))}</button>
            ${list.length > 0 ? `<button class="btn btn-danger-outline" id="dead-del">${esc(t("delete", "Delete"))} (${list.length})</button>` : ""}
          `,
          onBind: () => {
            document.getElementById("dlg-close").onclick = closeModal;
            document.getElementById("dead-f2").onclick = () => { minFails = 2; minNetworks = 1; loadAndRender(); };
            document.getElementById("dead-f3").onclick = () => { minFails = 3; minNetworks = 1; loadAndRender(); };
            document.getElementById("dead-fnet").onclick = () => { minFails = 2; minNetworks = 2; loadAndRender(); };
            const delBtn = document.getElementById("dead-del");
            modalRoot().querySelectorAll(".dead-cb").forEach((cb) => {
              cb.onchange = () => {
                const u = cb.getAttribute("data-uuid");
                if (cb.checked) checked.add(u); else checked.delete(u);
                if (delBtn) delBtn.textContent = `${t("delete", "Delete")} (${checked.size})`;
              };
            });
            if (delBtn) {
              delBtn.onclick = async () => {
                if (checked.size === 0) return;
                await window.MinabBridge.call("deleteProfiles", { uuids: Array.from(checked) });
                MinabToast(t("minab_dead_deleted_toast", "Deleted %1$d servers", checked.size));
                closeModal();
                await onDone();
              };
            }
          },
        });
      };
      await loadAndRender();
    },

    async showTestHistory(onConnect, onRefresh, stateCategories) {
      let netFilter = "__all__";
      const prefKey = "minab_history_hide_zero";
      let hideZero = localStorage.getItem(prefKey) !== "false";

      const showRunServers = (run) => {
        const results = run?.results || [];
        const working = results.filter((x) => x.passed);
        const workingUuids = working.map((x) => x.uuid).filter(Boolean);
        openModal({
          title: esc(`${run.isRealTest ? "Real Test" : "Ping Test"} · ${run.networkLabel || "Network"}`),
          bodyHtml: `
            <div style="font-size:12px;color:var(--text-secondary);margin-bottom:8px;">
              ${esc(new Date(run.TimestampMs || run.timestampMs).toLocaleString())} · ${esc(t("minab_history_summary_fmt", "%1$d working of %2$d tested", run.workingCount, run.testedCount))}
            </div>
            ${working.length > 0 ? `
              <div style="display:flex;flex-wrap:wrap;gap:6px;margin-bottom:10px;">
                <button class="btn btn-outline btn-sm" id="hs-addgrp">${I.folder(13)} <span>${esc(t("minab_add_to_group_short", "Add to group"))}</span></button>
                <button class="btn btn-outline btn-sm" id="hs-star">${I.star(true, 13)} <span>${esc(t("minab_history_star_working", "Star working"))}</span></button>
                <button class="btn btn-outline btn-sm" id="hs-share">${I.share(13)} <span>${esc(t("minab_configs_share_short", "Export"))}</span></button>
                <button class="btn btn-outline btn-sm" id="hs-copy">${I.copy(13)} <span>${esc(t("minab_diag_copy", "Copy"))}</span></button>
              </div>` : ""}
            <div style="max-height:310px;overflow-y:auto;">
              ${results.length === 0
                ? `<div style="padding:16px;text-align:center;color:var(--text-secondary);">${esc(t("minab_history_none_working", "No servers recorded."))}</div>`
                : results.map((item) => `
                  <div class="setting-row" style="cursor:${item.passed ? "pointer" : "default"};" ${item.passed ? `data-hs-conn="${esc(item.uuid)}"` : ""}>
                    <div class="setting-info">
                      <div class="setting-title" style="color:${item.passed ? "var(--text-primary)" : "var(--text-secondary)"};">${esc(item.name || item.uuid)}</div>
                      <div class="setting-sub">${esc(item.category || "")}</div>
                    </div>
                    <span class="badge ${item.passed ? "fast" : "fail"}">${item.passed ? `${item.ms} ms` : esc(t("minab_real_blocked", "Failed"))}</span>
                  </div>`).join("")}
            </div>
          `,
          buttonsHtml: `
            <button class="btn btn-outline" id="hs-back">${esc(t("back", "Back"))}</button>
            <button class="btn btn-primary" id="dlg-close">${esc(t("close", "Close"))}</button>
          `,
          onBind: () => {
            document.getElementById("hs-back").onclick = () => renderHistory();
            document.getElementById("dlg-close").onclick = closeModal;
            modalRoot().querySelectorAll("[data-hs-conn]").forEach((row) => {
              row.onclick = async () => {
                const u = row.getAttribute("data-hs-conn");
                closeModal();
                await onConnect(u);
              };
            });
            const addGrpBtn = document.getElementById("hs-addgrp");
            if (addGrpBtn) {
              addGrpBtn.onclick = () => {
                const cats = (typeof stateCategories === "function" ? stateCategories() : [])
                  .map((c) => c.name)
                  .filter((c) => c && c !== "Uncategorized");
                const opts = [
                  { value: "__new__", label: `+ ${t("minab_new_group", "New group…")}` },
                  ...cats.map((c) => ({ value: c, label: c })),
                ];
                this.picker({
                  title: t("minab_add_to_group_short", "Add to group"),
                  options: opts,
                  onSelect: (o) => {
                    const applyGroup = async (grp) => {
                      if (!grp) return;
                      await window.MinabBridge.call("addToGroup", { uuids: workingUuids, group: grp });
                      MinabToast(t("minab_added_to_group", "Added %1$d servers to %2$s", workingUuids.length, grp));
                      await onRefresh();
                      showRunServers(run);
                    };
                    if (o.value === "__new__") {
                      this.prompt({
                        title: t("minab_new_group", "New group"),
                        onSubmit: (v) => applyGroup(v),
                      });
                    } else {
                      applyGroup(o.value);
                    }
                  },
                });
              };
            }
            const starBtn = document.getElementById("hs-star");
            if (starBtn) {
              starBtn.onclick = async () => {
                await window.MinabBridge.call("setFavoritesBulk", { uuids: workingUuids, favorite: true });
                MinabToast(t("minab_history_starred_toast", "Starred %1$d working servers", workingUuids.length));
                await onRefresh();
              };
            }
            const shareBtn = document.getElementById("hs-share");
            if (shareBtn) {
              shareBtn.onclick = async () => {
                const res = await window.MinabBridge.call("saveBackup", {
                  scopeType: "custom",
                  scopeLabel: "Working",
                  uuids: workingUuids,
                  isShare: true,
                });
                if (res?.saved) MinabToast(t("minab_backup_saved", "Saved %1$d servers", res.count || workingUuids.length));
              };
            }
            const copyBtn = document.getElementById("hs-copy");
            if (copyBtn) {
              copyBtn.onclick = async () => {
                const txt = working.map((w) => `${w.name} (${w.ms} ms)`).join("\n");
                await window.MinabBridge.call("copyText", { text: txt });
                MinabToast(t("minab_diag_copied", "Copied"));
              };
            }
          },
        });
      };

      const renderHistory = async () => {
        const runs = await window.MinabBridge.call("getTestHistory");
        const nets = Array.from(new Set(runs.map((r) => r.networkLabel || "Other")));
        const netFiltered = netFilter === "__all__" ? runs : runs.filter((r) => (r.networkLabel || "Other") === netFilter);
        const shown = hideZero ? netFiltered.filter((r) => (r.workingCount || 0) > 0) : netFiltered;
        const emptyText = runs.length === 0
          ? t("minab_history_empty", "No test history yet")
          : (hideZero && netFiltered.length > 0
              ? t("minab_history_all_hidden", "All %1$d saved run(s) had 0 working servers. Turn off the filter above to view them.", netFiltered.length)
              : t("minab_history_empty", "No test history yet"));
        openModal({
          title: esc(t("minab_history_title", "Test History")),
          bodyHtml: `
            ${nets.length > 1 ? `
              <div class="chips-scroll" style="margin-bottom:8px;">
                <button class="chip ${netFilter === "__all__" ? "selected" : ""}" data-hf="__all__">${esc(t("minab_all_tab", "All"))}</button>
                ${nets.map((n) => `<button class="chip ${netFilter === n ? "selected" : ""}" data-hf="${esc(n)}">${esc(n)}</button>`).join("")}
              </div>` : ""}
            <label style="display:flex;align-items:center;gap:8px;font-size:12px;margin-bottom:8px;cursor:pointer;color:var(--text-secondary);">
              <input type="checkbox" id="hist-hide-zero" ${hideZero ? "checked" : ""} style="accent-color:var(--indigo);width:16px;height:16px;" />
              <span>${esc(t("minab_history_hide_empty", "Hide runs with 0 working"))}</span>
            </label>
            ${shown.length === 0 ? `<div style="padding:20px;text-align:center;color:var(--text-secondary);">${esc(emptyText)}</div>` : ""}
            ${shown
              .map(
                (r) => `
              <div class="card" style="padding:10px 12px;">
                <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
                  <div>
                    <div style="font-weight:700;font-size:12.5px;">${r.isRealTest ? "Real Test" : "Ping Test"} · ${esc(r.networkLabel)}</div>
                    <div style="font-size:11.5px;color:var(--text-secondary);">${new Date(r.TimestampMs || r.timestampMs).toLocaleString()} · ${esc(t("minab_history_summary_fmt", "%1$d working of %2$d tested", r.workingCount, r.testedCount))}</div>
                  </div>
                  <button class="row-icon-btn" data-hdel="${esc(r.id)}" title="Delete" style="color:var(--danger);">${I.trash(14)}</button>
                </div>
                <div style="display:flex;flex-wrap:wrap;gap:6px;margin-top:8px;">
                  <button class="btn btn-outline btn-sm" style="flex:1;" data-hren="${esc(r.networkFingerprint)}" data-hcur="${esc(r.networkLabel)}">${I.edit(13)} <span>${esc(t("minab_history_rename_network", "Network"))}</span></button>
                  <button class="btn btn-outline btn-sm" style="flex:1;" data-hview="${esc(r.id)}">${esc(t("minab_history_servers_btn", "Servers"))}</button>
                  <button class="btn btn-outline btn-sm" style="flex:1;" data-happly="${esc(r.id)}">${esc(t("minab_history_apply", "Apply"))}</button>
                  <button class="btn btn-primary btn-sm" style="flex:1;" data-hconn="${esc(r.id)}">${esc(t("minab_history_connect_best", "Connect"))}</button>
                </div>
              </div>`
              )
              .join("")}
          `,
          buttonsHtml: `<button class="btn btn-outline" id="dlg-close">${esc(t("close", "Close"))}</button>`,
          onBind: () => {
            document.getElementById("dlg-close").onclick = closeModal;
            const hzCb = document.getElementById("hist-hide-zero");
            if (hzCb) {
              hzCb.onchange = () => {
                hideZero = hzCb.checked;
                localStorage.setItem(prefKey, hideZero ? "true" : "false");
                renderHistory();
              };
            }
            modalRoot().querySelectorAll("[data-hf]").forEach((c) => {
              c.onclick = () => { netFilter = c.getAttribute("data-hf"); renderHistory(); };
            });
            modalRoot().querySelectorAll("[data-hdel]").forEach((b) => {
              b.onclick = async () => {
                await window.MinabBridge.call("deleteHistoryRun", { runId: b.getAttribute("data-hdel") });
                await renderHistory();
              };
            });
            modalRoot().querySelectorAll("[data-hren]").forEach((b) => {
              b.onclick = () => {
                const fp = b.getAttribute("data-hren");
                const cur = b.getAttribute("data-hcur");
                this.prompt({
                  title: t("minab_history_rename_network", "Name this network"),
                  placeholder: t("minab_history_label_hint", "e.g. Home Wi-Fi"),
                  initialValue: cur,
                  onSubmit: async (label) => {
                    await window.MinabBridge.call("renameHistoryNetwork", { fingerprint: fp, label });
                    await renderHistory();
                  },
                });
              };
            });
            modalRoot().querySelectorAll("[data-hview]").forEach((b) => {
              b.onclick = () => {
                const run = runs.find((x) => x.id === b.getAttribute("data-hview"));
                if (run) showRunServers(run);
              };
            });
            modalRoot().querySelectorAll("[data-happly]").forEach((b) => {
              b.onclick = async () => {
                const res = await window.MinabBridge.call("applyHistoryRun", { runId: b.getAttribute("data-happly") });
                MinabToast(t("minab_history_applied", "Applied %1$d results", res.applied || 0));
                closeModal();
                await onRefresh();
              };
            });
            modalRoot().querySelectorAll("[data-hconn]").forEach((b) => {
              b.onclick = async () => {
                const run = runs.find((x) => x.id === b.getAttribute("data-hconn"));
                const bestItem = (run?.results || []).find((x) => x.passed);
                if (!bestItem) {
                  MinabToast(t("minab_history_none_working", "No working servers in this run."));
                  return;
                }
                closeModal();
                await onConnect(bestItem.uuid);
              };
            });
          },
        });
      };
      await renderHistory();
    },

    showUpdateModal({ getState, onRecheck, onCancelCheck, onOpenUrl }) {
      const render = () => {
        const { checking, result, currentVersion } = getState();
        const notes = (result?.releaseNotes || "").trim();
        let statusHtml = "";
        if (checking) {
          statusHtml = `<div style="display:flex;align-items:center;gap:10px;padding:12px 0;"><span class="spinner indigo"></span><span style="font-weight:600;">${esc(t("minab_update_checking", "Checking GitHub for updates…"))}</span></div>`;
        } else if (result?.cancelled) {
          statusHtml = `<div class="scope-box scope-amber">${esc(t("minab_update_cancelled", "Update check cancelled."))}</div>`;
        } else if (result?.failed) {
          statusHtml = `<div class="scope-box scope-amber">${esc(t("minab_update_failed", "Could not connect to GitHub."))}</div>`;
        } else if (result?.updateAvailable) {
          statusHtml = `
            <div class="update-status-available">${esc(t("minab_about_update_ready", "New version %1$s is available!", result.latestTag))}</div>
            ${notes ? `
              <div style="font-size:12px;font-weight:700;margin-top:8px;color:#B45309;">${esc(t("minab_whats_new", "What's new"))} (${esc(result.latestTag)})</div>
              <div class="release-notes-box notes-available">${esc(notes)}</div>` : ""}`;
        } else {
          statusHtml = `
            <div class="update-status-uptodate">✓ ${esc(t("minab_about_up_to_date", "You are up to date (%1$s).", currentVersion || ""))}</div>
            ${notes && result?.latestTag ? `
              <div style="font-size:12px;font-weight:700;margin-top:8px;color:var(--connected);">${esc(t("minab_whats_new_installed", "What's new in your version"))} (${esc(result.latestTag)})</div>
              <div class="release-notes-box notes-uptodate">${esc(notes)}</div>` : ""}`;
        }

        const btns = [
          checking && onCancelCheck
            ? `<button class="btn btn-danger-outline" id="upd-cancel">${I.close(13)} <span>${esc(t("cancel", "Cancel"))}</span></button>`
            : `<button class="btn btn-outline" id="upd-close">${esc(t("close", "Close"))}</button>`,
          !checking ? `<button class="btn btn-outline" id="upd-recheck">${I.refresh(13)} <span>${esc(t("minab_check_update", "Check again"))}</span></button>` : "",
          !checking && result?.updateAvailable && result?.downloadUrl
            ? `<button class="btn btn-primary" id="upd-dl">${I.download(14)} <span>${esc(t("minab_about_download_latest", "Download %1$s", result.latestTag))}</span></button>`
            : "",
        ].filter(Boolean).join("");

        openModal({
          title: esc(t("minab_about_update_card_title", "App updates")),
          bodyHtml: statusHtml,
          buttonsHtml: btns,
          onBind: () => {
            const cls = document.getElementById("upd-close");
            if (cls) cls.onclick = closeModal;
            const cnl = document.getElementById("upd-cancel");
            if (cnl && onCancelCheck) cnl.onclick = async () => { await onCancelCheck(); render(); };
            const rc = document.getElementById("upd-recheck");
            if (rc) rc.onclick = async () => { await onRecheck(); if (document.getElementById("upd-close") || document.getElementById("upd-cancel")) render(); };
            const dl = document.getElementById("upd-dl");
            if (dl) dl.onclick = () => onOpenUrl(result.downloadUrl || result.releaseUrl);
          },
        });
      };
      render();
      return render;
    },

    showImportSuccessPopup(summary, { onGoHome, onImportMore }) {
      openModal({
        title: esc(t("minab_bulk_done_title", "Configs added successfully")),
        bodyHtml: `
          <div style="text-align:center;">
            <div class="import-hero-badge">${I.check(26)}</div>
            <div style="font-size:15px;font-weight:700;color:var(--text-primary);">${esc(t("minab_bulk_done_title", "Configs added successfully"))}</div>
            <div class="import-stat-grid">
              <div class="import-stat-pill">
                <div style="font-size:16px;font-weight:700;color:var(--connected);">${summary.imported || 0}</div>
                <div style="font-size:11px;color:var(--text-secondary);">${esc(t("minab_import_stat_added", "Added"))}</div>
              </div>
              <div class="import-stat-pill">
                <div style="font-size:16px;font-weight:700;color:var(--busy);">${summary.skipped || 0}</div>
                <div style="font-size:11px;color:var(--text-secondary);">${esc(t("minab_import_stat_skipped", "Skipped"))}</div>
              </div>
              <div class="import-stat-pill">
                <div style="font-size:16px;font-weight:700;color:var(--danger);">${summary.failed || 0}</div>
                <div style="font-size:11px;color:var(--text-secondary);">${esc(t("minab_import_stat_failed", "Failed"))}</div>
              </div>
            </div>
          </div>
        `,
        buttonsHtml: `
          <button class="btn btn-outline" id="imp-more">${esc(t("minab_import_more", "Import more"))}</button>
          <button class="btn btn-primary" id="imp-home">${esc(t("minab_bulk_back_home", "Go to Home"))}</button>
        `,
        onBind: () => {
          document.getElementById("imp-more").onclick = () => { closeModal(); if (onImportMore) onImportMore(); };
          document.getElementById("imp-home").onclick = () => { closeModal(); if (onGoHome) onGoHome(); };
        },
      });
    },

    showManageGroupsForServer(profile, state, onDone) {
      const allCats = (state.categories || []).map((c) => c.name).filter((c) => c !== "Uncategorized");
      const chosen = new Set((profile.groups || []).filter((g) => g !== "Uncategorized"));
      openModal({
        title: esc(t("minab_manage_groups_for_server", "Manage groups")),
        bodyHtml: `
          <div style="font-weight:600;margin-bottom:8px;">${esc(profile.name)}</div>
          <div style="display:flex;gap:6px;margin-bottom:8px;">
            <input class="input-box" id="mg-new-name" placeholder="${esc(t("minab_new_group_assign_hint", "New group name..."))}" />
            <button class="btn btn-outline btn-sm" id="mg-add-new">+</button>
          </div>
          <div id="mg-list">
            ${allCats
              .map(
                (c) => `
              <label class="setting-row">
                <input type="checkbox" class="mg-cb row-cb" value="${esc(c)}" ${chosen.has(c) ? "checked" : ""} />
                <span style="flex:1;">${esc(c)}</span>
              </label>`
              )
              .join("")}
          </div>
        `,
        buttonsHtml: `
          <button class="btn btn-outline" id="dlg-cancel">${esc(t("cancel", "Cancel"))}</button>
          <button class="btn btn-primary" id="dlg-save">${esc(t("save", "Save"))}</button>
        `,
        onBind: () => {
          document.getElementById("dlg-cancel").onclick = closeModal;
          document.getElementById("mg-add-new").onclick = () => {
            const v = document.getElementById("mg-new-name").value.trim();
            if (!v) return;
            chosen.add(v);
            const row = document.createElement("label");
            row.className = "setting-row";
            row.innerHTML = `<input type="checkbox" class="mg-cb row-cb" value="${esc(v)}" checked /><span style="flex:1;">${esc(v)}</span>`;
            document.getElementById("mg-list").prepend(row);
            document.getElementById("mg-new-name").value = "";
          };
          document.getElementById("dlg-save").onclick = async () => {
            const groups = [];
            modalRoot().querySelectorAll(".mg-cb").forEach((cb) => { if (cb.checked) groups.push(cb.value); });
            await window.MinabBridge.call("setProfileGroups", { uuid: profile.uuid, groups });
            closeModal();
            await onDone();
          };
        },
      });
    },
  };
})();
