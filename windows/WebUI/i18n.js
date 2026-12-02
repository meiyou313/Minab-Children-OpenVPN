// Loads locale dictionaries generated from Android strings.xml + RTL/LTR handling
(function () {
  const dictCache = {};
  let currentLang = "en";
  let currentDict = {};

  function resolveLangCode(settingLang) {
    if (!settingLang || settingLang === "system") {
      const nav = (navigator.language || "en").toLowerCase();
      if (nav.startsWith("fa")) return "fa";
      if (nav.startsWith("ar")) return "ar";
      if (nav.startsWith("tr")) return "tr";
      if (nav.startsWith("ru")) return "ru";
      if (nav.startsWith("de")) return "de";
      if (nav.startsWith("fr")) return "fr";
      if (nav.startsWith("zh")) return "zh";
      return "en";
    }
    return settingLang;
  }

  window.MinabI18n = {
    async setLanguage(settingLang) {
      const code = resolveLangCode(settingLang);
      currentLang = code;
      if (!dictCache[code]) {
        try {
          const resp = await fetch(`assets/i18n/${code}.json`);
          dictCache[code] = resp.ok ? await resp.json() : {};
        } catch {
          dictCache[code] = {};
        }
      }
      currentDict = dictCache[code];
      const rtl = code === "fa" || code === "ar";
      document.documentElement.lang = code;
      document.documentElement.dir = rtl ? "rtl" : "ltr";

      document.querySelectorAll("[data-i18n]").forEach((el) => {
        const k = el.getAttribute("data-i18n");
        if (k && currentDict[k]) el.textContent = currentDict[k];
      });
    },

    getLang() {
      return currentLang;
    },

    t(key, fallback, ...args) {
      let val = currentDict[key] || fallback || key;
      args.forEach((a, idx) => {
        const n = idx + 1;
        val = val
          .replace(new RegExp(`%${n}\\$[sd]`, "g"), String(a))
          .replace(/%[sd]/, String(a));
      });
      return val;
    },
  };
})();
