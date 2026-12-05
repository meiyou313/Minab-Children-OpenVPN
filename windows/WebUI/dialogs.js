// Minab WebView2 Bridge + Complete Rounded Card Modal Dialogs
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

  window.MinabToast = function (text) {
    const root = document.getElementById("toast-root");
    if (!root || !text) return;
    const el = document.createElement("div");
    el.className = "toast-pill";
    el.textContent = text;
    root.appendChild(el);
    setTimeout(() => el.remove(), 2600);
  };

  const modalRoot = () => document.getElementById("modal-root");
  const esc = (s) =>
    String(s ?? "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");

  function closeModal() {
    const r = modalRoot();
    r.classList.add("hidden");
    r.innerHTML = "";
  }

  function openModal({ title, bodyHtml, buttonsHtml, onBind }) {
    const r = modalRoot();
    r.innerHTML = `
      <div class="modal-card">
        <div class="modal-head">
          <span>${esc(title)}</span>
          <button class="btn-icon" id="modal-close-x" title="Close">✕</button>
        </div>
        <div class="modal-body">${bodyHtml}</div>
        ${buttonsHtml ? `<div class="modal-foot">${buttonsHtml}</div>` : ""}
      </div>
    `;
    r.classList.remove("hidden");
    document.getElementById("modal-close-x").onclick = closeModal;
    r.onclick = (e) => { if (e.target === r) closeModal(); };
    if (onBind) onBind(r, closeModal);
  }

  const t = (k, f, ...a) => window.MinabI18n.t(k, f, ...a);

  window.MinabDialogs = {
    esc,
    closeModal,
    openModal,

    confirm({ title, message, positiveText, danger = false, checkboxText = "", onConfirm }) {
      const cbHtml = checkboxText
        ? `<label style="display:flex;align-items:center;gap:8px;margin-top:10px;font-size:12px;cursor:pointer;">
             <input type="checkbox" id="dlg-opt-cb" style="accent-color:var(--indigo);width:16px;height:16px;" />
             <span>${esc(checkboxText)}</span>
           </label>`
        : "";
      openModal({
        title,
        bodyHtml: `<div style="line-height:1.5;white-space:pre-line;">${esc(message)}</div>${cbHtml}`,
        buttonsHtml: `
          <button class="btn btn-outline" id="dlg-cancel">${esc(t("cancel", "Cancel"))}</button>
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
        title,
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
            <span class="action-sheet-sub">${esc(o.sub || (o.value === selectedValue ? "✓" : ""))}</span>
          </button>`
        )
        .join("");
      openModal({
        title,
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
        title: title || t("minab_configs_login_btn", "Set username & password"),
        bodyHtml: `
          <div class="scope-box ${isAllWarning ? "scope-amber" : "scope-green"}">${esc(scopeSummary)}</div>
          <label style="font-size:11px;color:var(--text-secondary);">${esc(t("minab_username", "Username"))}</label>
          <input class="input-box" id="cred-user" value="${esc(initialUser)}" style="margin:4px 0 10px;" />
          <label style="font-size:11px;color:var(--text-secondary);">${esc(t("minab_password", "Password"))}</label>
          <div style="position:relative;margin:4px 0 8px;">
            <input class="input-box" id="cred-pass" type="password" />
            <button type="button" id="cred-eye" class="search-clear" title="${esc(t("minab_toggle_password", "Toggle"))}">👁</button>
          </div>
          ${hasSaved ? `<button type="button" class="btn btn-outline btn-sm" id="cred-fill" style="width:100%;margin-bottom:8px;">${esc(t("minab_fill_saved_login", "Use saved: %1$s", savedUser))}</button>` : ""}
          ${showSaveDefault ? `
            <label style="display:flex;align-items:center;gap:8px;font-size:11.5px;cursor:pointer;margin-top:4px;">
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
        title: t("minab_sort_title", "Sort servers"),
        bodyHtml: opts
          .map(
            (o) => `
          <button class="action-sheet-item" data-sort="${o.mode}">
            <span style="font-weight:${o.mode === currentMode ? 700 : 500};color:${o.mode === currentMode ? "var(--indigo)" : "var(--text-primary)"};">
              ${esc(o.label)}
            </span>
            <span>
              ${o.badge ? `<span style="background:var(--connected-bg);color:var(--connected);padding:2px 7px;border-radius:999px;font-size:9.5px;font-weight:700;margin-inline-end:6px;">${esc(o.badge)}</span>` : ""}
              ${o.mode === currentMode ? "✓" : ""}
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
        { id: "redetect", icon: "🌐", title: t("minab_redetect_btn", "Re-detect IP"), sub: t("minab_smart_redetect_sub", "Refresh server countries via IP lookup") },
        { id: "cleanEmpty", icon: "🧹", title: t("minab_clean_empty_title", "Clean empty groups"), sub: t("minab_smart_clean_empty_sub", "Remove empty auto or manual groups"), badge: (m.emptyAutoCount || 0) + (m.emptyManualCount || 0) },
        { id: "dedup", icon: "✨", title: t("minab_remove_duplicates", "Remove duplicates"), sub: t("minab_smart_dedup_sub", "Merge duplicates while keeping all groups & stars"), badge: m.duplicateCount || 0 },
        { id: "dead", icon: "💀", title: t("minab_dead_servers_title", "Never-working servers"), sub: t("minab_smart_dead_sub", "Inspect servers that repeatedly fail tests"), badge: m.deadCount || 0 },
        { id: "failed", icon: "🗑", title: t("minab_remove_inactive", "Delete failed / inactive"), sub: t("minab_smart_failed_sub", "Clean failed servers without touching untested ones"), badge: m.failedCount || 0 },
        { id: "categories", icon: "📁", title: t("minab_manage_categories", "Manage categories"), sub: `${(state.categories || []).length} groups` },
      ];
      openModal({
        title: "✨ " + t("minab_smart_tools_title", "Smart Tools"),
        bodyHtml: items
          .map(
            (it) => `
          <button class="action-sheet-item" data-tool="${it.id}">
            <div>
              <div style="font-weight:600;">${it.icon} ${esc(it.title)}</div>
              <div class="action-sheet-sub">${esc(it.sub)}</div>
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
                <button class="row-icon-btn" data-ren="${esc(c.name)}" title="Rename">✏️</button>
                <button class="row-icon-btn" data-del="${esc(c.name)}" title="Delete" style="color:var(--danger);">🗑</button>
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
        title: t("minab_manage_categories", "Manage categories"),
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
          title: t("minab_dead_servers_title", "Never-working servers"),
          bodyHtml: `
            <div class="scope-box scope-green">${esc(t("minab_dead_servers_safe_hint", "Only servers with 0 passes appear here."))}</div>
            <div style="display:flex;gap:6px;margin-bottom:8px;">
              <button class="chip ${minFails === 2 && minNetworks === 1 ? "selected" : ""}" id="dead-f2">${esc(t("minab_dead_filter_2fails", "2+ fails"))}</button>
              <button class="chip ${minFails === 3 && minNetworks === 1 ? "selected" : ""}" id="dead-f3">${esc(t("minab_dead_filter_3fails", "3+ fails"))}</button>
              <button class="chip ${minNetworks >= 2 ? "selected" : ""}" id="dead-fnet">${esc(t("minab_dead_filter_2nets", "2+ networks"))}</button>
            </div>
            <div style="font-size:11px;color:var(--text-secondary);margin-bottom:6px;">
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

    async showTestHistory(onConnect, onRefresh) {
      let netFilter = "__all__";
      const prefKey = "minab_history_hide_zero";
      let hideZero = localStorage.getItem(prefKey) !== "false";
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
          title: t("minab_history_title", "Test History"),
          bodyHtml: `
            ${nets.length > 1 ? `
              <div class="chips-scroll" style="margin-bottom:8px;">
                <button class="chip ${netFilter === "__all__" ? "selected" : ""}" data-hf="__all__">${esc(t("minab_all_tab", "All"))}</button>
                ${nets.map((n) => `<button class="chip ${netFilter === n ? "selected" : ""}" data-hf="${esc(n)}">${esc(n)}</button>`).join("")}
              </div>` : ""}
            <label style="display:flex;align-items:center;gap:8px;font-size:11.5px;margin-bottom:8px;cursor:pointer;color:var(--text-secondary);">
              <input type="checkbox" id="hist-hide-zero" ${hideZero ? "checked" : ""} style="accent-color:var(--indigo);width:16px;height:16px;" />
              <span>${esc(t("minab_history_hide_empty", "Hide runs with 0 working"))}</span>
            </label>
            ${shown.length === 0 ? `<div style="padding:20px;text-align:center;color:var(--text-secondary);">${esc(emptyText)}</div>` : ""}
            ${shown
              .map(
                (r) => `
              <div class="card" style="padding:8px 10px;">
                <div style="display:flex;justify-content:space-between;align-items:center;gap:6px;">
                  <div>
                    <div style="font-weight:700;font-size:12px;">${r.isRealTest ? "Real Test" : "Ping Test"} · ${esc(r.networkLabel)}</div>
                    <div style="font-size:10.5px;color:var(--text-secondary);">${new Date(r.TimestampMs || r.timestampMs).toLocaleString()} · ${esc(t("minab_history_summary_fmt", "%1$d working of %2$d tested", r.workingCount, r.testedCount))}</div>
                  </div>
                  <button class="row-icon-btn" data-hdel="${esc(r.id)}" title="Delete" style="color:var(--danger);">🗑</button>
                </div>
                <div style="display:flex;gap:6px;margin-top:8px;">
                  <button class="btn btn-outline btn-sm" style="flex:1;" data-hren="${esc(r.networkFingerprint)}" data-hcur="${esc(r.networkLabel)}">✏️ ${esc(t("minab_history_rename_network", "Name network"))}</button>
                  <button class="btn btn-outline btn-sm" style="flex:1;" data-happly="${esc(r.id)}">${esc(t("minab_history_apply", "Apply"))}</button>
                  <button class="btn btn-primary btn-sm" style="flex:1;" data-hconn="${esc(r.id)}">${esc(t("minab_history_connect_best", "Connect best"))}</button>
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

    showManageGroupsForServer(profile, state, onDone) {
      const allCats = (state.categories || []).map((c) => c.name).filter((c) => c !== "Uncategorized");
      const chosen = new Set((profile.groups || []).filter((g) => g !== "Uncategorized"));
      openModal({
        title: t("minab_manage_groups_for_server", "Manage groups"),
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
