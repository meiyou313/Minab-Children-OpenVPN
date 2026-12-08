// Graph tab Data Used Bar Chart + Live Speed Bezier Line Charts
(function () {
  window.MinabCharts = {
    formatBytes(bytes) {
      const b = Math.max(0, Number(bytes) || 0);
      if (b < 1024) return `${Math.round(b)} B`;
      if (b < 1024 * 1024) return `${(b / 1024).toFixed(1)} KB`;
      if (b < 1024 * 1024 * 1024) return `${(b / (1024 * 1024)).toFixed(2)} MB`;
      return `${(b / (1024 * 1024 * 1024)).toFixed(2)} GB`;
    },

    formatSpeedBps(bps) {
      const val = Math.max(0, Number(bps) || 0);
      const bytesPerSec = val / 8;
      if (bytesPerSec < 1024) return `${Math.round(bytesPerSec)} B/s`;
      if (bytesPerSec < 1024 * 1024) return `${(bytesPerSec / 1024).toFixed(1)} KB/s`;
      return `${(bytesPerSec / (1024 * 1024)).toFixed(2)} MB/s`;
    },

    renderUsageBars(container, buckets, selectedIdx, onSelect) {
      if (!container) return;
      const maxVal = Math.max(1, ...buckets.map((b) => b.bytes || 0));
      const barWidth = buckets.length <= 14 ? 48 : 36;
      const row = document.createElement("div");
      row.style.cssText = `display:flex;align-items:flex-end;gap:8px;height:136px;padding:4px 10px;min-width:${buckets.length * (barWidth + 8) + 20}px;`;

      buckets.forEach((b, idx) => {
        const ratio = b.bytes > 0 ? Math.max(0.06, b.bytes / maxVal) : 0.03;
        const barH = Math.round(ratio * 92);
        const col = document.createElement("div");
        col.style.cssText = `width:${barWidth}px;display:flex;flex-direction:column;align-items:center;gap:4px;cursor:pointer;flex-shrink:0;`;
        const isSel = selectedIdx === idx;
        const bg = b.current
          ? "var(--indigo)"
          : isSel
          ? "var(--connected)"
          : b.bytes > 0
          ? "rgba(91,91,214,0.42)"
          : "var(--divider)";

        col.innerHTML = `
          <div style="font-size:10px;color:var(--text-secondary);white-space:nowrap;">${b.bytes > 0 ? this.formatBytes(b.bytes) : ""}</div>
          <div style="width:100%;height:${barH}px;background:${bg};border-radius:6px 6px 2px 2px;outline:${isSel ? "2px solid var(--text-primary)" : "none"};"></div>
          <div style="font-size:10px;font-weight:${b.current ? 700 : 500};color:${b.current ? "var(--indigo)" : "var(--text-secondary)"};white-space:nowrap;">${b.label}</div>
        `;
        col.onclick = () => onSelect(idx, b);
        row.appendChild(col);
      });
      container.innerHTML = "";
      container.appendChild(row);
    },

    renderSpeedLine(canvas, points, logScale) {
      if (!canvas) return;
      const ctx = canvas.getContext("2d");
      const dpr = window.devicePixelRatio || 1;
      const rect = canvas.getBoundingClientRect();
      const w = Math.max(240, rect.width || 360);
      const h = rect.height || 112;
      canvas.width = Math.round(w * dpr);
      canvas.height = Math.round(h * dpr);

      ctx.save();
      ctx.scale(dpr, dpr);
      ctx.clearRect(0, 0, w, h);

      const padL = 6, padR = 6, padT = 10, padB = 14;
      const pw = w - padL - padR;
      const ph = h - padT - padB;

      // Grid lines
      ctx.strokeStyle = "rgba(128,136,168,0.16)";
      ctx.lineWidth = 1;
      for (let i = 0; i <= 3; i++) {
        const y = padT + (ph * i) / 3;
        ctx.beginPath();
        ctx.moveTo(padL, y);
        ctx.lineTo(w - padR, y);
        ctx.stroke();
      }

      if (!points || points.length < 2) {
        ctx.fillStyle = getComputedStyle(document.documentElement).getPropertyValue("--text-secondary") || "#4A546E";
        ctx.font = '12px "Segoe UI Variable Text", "Segoe UI", Vazirmatn, sans-serif';
        ctx.textAlign = "center";
        ctx.fillText(window.MinabI18n.t("notenoughdata", "No traffic samples yet"), w / 2, h / 2 + 4);
        ctx.restore();
        return;
      }

      const transform = (v) => (logScale ? Math.log10(Math.max(1, v / 8)) : v / 8);
      const maxVal = Math.max(
        1,
        ...points.map((pt) => Math.max(transform(pt.downBps), transform(pt.upBps)))
      );

      const drawSeries = (getter, strokeColor, fillTop, fillBottom) => {
        const coords = points.map((pt, idx) => {
          const x = padL + (idx / (points.length - 1)) * pw;
          const v = transform(getter(pt));
          const y = padT + ph - (v / maxVal) * ph;
          return { x, y };
        });

        ctx.beginPath();
        ctx.moveTo(coords[0].x, coords[0].y);
        for (let i = 1; i < coords.length; i++) {
          const xc = (coords[i - 1].x + coords[i].x) / 2;
          const yc = (coords[i - 1].y + coords[i].y) / 2;
          ctx.quadraticCurveTo(coords[i - 1].x, coords[i - 1].y, xc, yc);
        }
        ctx.lineTo(coords[coords.length - 1].x, coords[coords.length - 1].y);
        ctx.strokeStyle = strokeColor;
        ctx.lineWidth = 2;
        ctx.stroke();

        ctx.lineTo(coords[coords.length - 1].x, padT + ph);
        ctx.lineTo(coords[0].x, padT + ph);
        ctx.closePath();
        const grad = ctx.createLinearGradient(0, padT, 0, padT + ph);
        grad.addColorStop(0, fillTop);
        grad.addColorStop(1, fillBottom);
        ctx.fillStyle = grad;
        ctx.fill();
      };

      drawSeries((p) => p.downBps, "#0DB37C", "rgba(13,179,124,0.28)", "rgba(13,179,124,0.01)");
      drawSeries((p) => p.upBps, "#5B5BD6", "rgba(91,91,214,0.22)", "rgba(91,91,214,0.01)");
      ctx.restore();
    },
  };
})();
