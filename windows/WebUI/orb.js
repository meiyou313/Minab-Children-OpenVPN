// Exact Canvas port of Android MinabConnectOrbView.kt
(function () {
  const PALETTES = {
    disconnected: {
      start: [124, 127, 242],
      end: [75, 75, 200],
      glow: [91, 91, 214, 0.32],
      ring: [123, 126, 244],
    },
    connecting: {
      start: [251, 191, 36],
      end: [234, 88, 12],
      glow: [245, 158, 11, 0.42],
      ring: [245, 158, 11],
    },
    connected: {
      start: [52, 211, 153],
      end: [5, 150, 105],
      glow: [16, 185, 129, 0.42],
      ring: [16, 185, 129],
    },
    disconnecting: {
      start: [251, 113, 133],
      end: [225, 29, 72],
      glow: [244, 63, 94, 0.36],
      ring: [244, 63, 94],
    },
    disabled: {
      start: [148, 163, 184],
      end: [100, 116, 139],
      glow: [100, 116, 139, 0.16],
      ring: [100, 116, 139],
    },
  };

  function lerp(a, b, t) {
    return a + (b - a) * t;
  }
  function rgba(arr, alphaOverride) {
    const a = alphaOverride !== undefined ? alphaOverride : (arr[3] ?? 1);
    return `rgba(${Math.round(arr[0])},${Math.round(arr[1])},${Math.round(arr[2])},${a.toFixed(3)})`;
  }

  window.MinabOrb = class {
    constructor(canvas) {
      this.canvas = canvas;
      this.ctx = canvas.getContext("2d");
      this.state = "disconnected";
      this.cur = JSON.parse(JSON.stringify(PALETTES.disconnected));
      this.from = JSON.parse(JSON.stringify(PALETTES.disconnected));
      this.colorT = 1;
      this.burstT = 1;
      this.startTime = performance.now();
      this.colorStart = this.startTime;
      this.burstStart = this.startTime;
      this.raf = null;
      this._destroyed = false;
      this._lastDrawTime = 0;
      this._drawnDisabledStatic = false;
      window.__minabActiveOrbs = (window.__minabActiveOrbs || 0) + 1;
      this.loop = this.loop.bind(this);
      this._onVisChange = () => {
        if (!this._destroyed && !document.hidden && this.raf == null) {
          this.raf = requestAnimationFrame(this.loop);
        }
      };
      document.addEventListener("visibilitychange", this._onVisChange);
      this.raf = requestAnimationFrame(this.loop);
    }

    destroy() {
      if (this._destroyed) return;
      this._destroyed = true;
      if (this.raf != null) {
        cancelAnimationFrame(this.raf);
        this.raf = null;
      }
      if (this._onVisChange) {
        document.removeEventListener("visibilitychange", this._onVisChange);
        this._onVisChange = null;
      }
      this.canvas = null;
      this.ctx = null;
      window.__minabActiveOrbs = Math.max(0, (window.__minabActiveOrbs || 1) - 1);
    }

    setState(next) {
      if (this._destroyed) return;
      const targetKey = PALETTES[next] ? next : "disconnected";
      if (targetKey === this.state) return;
      const old = this.state;
      this.state = targetKey;
      this.from = JSON.parse(JSON.stringify(this.cur));
      this.colorT = 0;
      this.colorStart = performance.now();
      this._drawnDisabledStatic = false;
      if (
        (targetKey === "connected" && old !== "connected") ||
        targetKey === "disconnecting"
      ) {
        this.burstT = 0;
        this.burstStart = this.colorStart;
      }
      if (!document.hidden && this.raf == null) {
        this.raf = requestAnimationFrame(this.loop);
      }
    }

    loop(now) {
      if (this._destroyed || !this.canvas || !this.canvas.isConnected) {
        this.destroy();
        return;
      }
      if (document.hidden) {
        this.raf = null;
        return;
      }
      if (this.state === "disabled" && this.colorT >= 1 && this.burstT >= 1 && this._drawnDisabledStatic) {
        this.raf = null;
        return;
      }
      const activeAnim =
        this.state === "connecting" ||
        this.state === "disconnecting" ||
        this.colorT < 1 ||
        this.burstT < 1;
      const minDt = activeAnim ? 33 : 66;
      if (this._lastDrawTime && now - this._lastDrawTime < minDt) {
        this.raf = requestAnimationFrame(this.loop);
        return;
      }
      this._lastDrawTime = now;

      const dpr = window.devicePixelRatio || 1;
      const rect = this.canvas.getBoundingClientRect();
      const size = Math.round((rect.width || 82) * dpr);
      if (this.canvas.width !== size || this.canvas.height !== size) {
        this.canvas.width = size;
        this.canvas.height = size;
      }

      const target = PALETTES[this.state];
      const dur = this.state === "disconnecting" ? 260 : 420;
      if (this.colorT < 1) {
        this.colorT = Math.min(1, (now - this.colorStart) / dur);
        for (let i = 0; i < 3; i++) {
          this.cur.start[i] = lerp(this.from.start[i], target.start[i], this.colorT);
          this.cur.end[i] = lerp(this.from.end[i], target.end[i], this.colorT);
          this.cur.glow[i] = lerp(this.from.glow[i], target.glow[i], this.colorT);
          this.cur.ring[i] = lerp(this.from.ring[i], target.ring[i], this.colorT);
        }
        this.cur.glow[3] = lerp(this.from.glow[3], target.glow[3], this.colorT);
      }
      if (this.burstT < 1) {
        this.burstT = Math.min(1, (now - this.burstStart) / 680);
      }

      const phase = ((now - this.startTime) % 3200) / 3200;
      this.draw(size / dpr, dpr, phase);
      if (this.state === "disabled" && this.colorT >= 1 && this.burstT >= 1) {
        this._drawnDisabledStatic = true;
        this.raf = null;
        return;
      }
      this.raf = requestAnimationFrame(this.loop);
    }

    draw(size, dpr, phase) {
      const ctx = this.ctx;
      ctx.save();
      ctx.scale(dpr, dpr);
      ctx.clearRect(0, 0, size, size);

      const cx = size / 2;
      const cy = size / 2;
      const maxR = size * 0.46;
      const coreR = maxR * 0.72;
      const breath = Math.sin(phase * Math.PI * 2);

      // Ambient Glow
      const glowMult = this.state === "disabled" ? 0.55 : (1 + 0.08 * breath);
      const glowR = maxR * glowMult;
      const gg = ctx.createRadialGradient(cx, cy, coreR * 0.4, cx, cy, glowR);
      gg.addColorStop(0, rgba(this.cur.glow));
      gg.addColorStop(1, "rgba(0,0,0,0)");
      ctx.fillStyle = gg;
      ctx.beginPath();
      ctx.arc(cx, cy, glowR, 0, Math.PI * 2);
      ctx.fill();

      // State-specific orbital rings
      if (this.state === "connecting") {
        // Dual expanding radar ripples
        for (let k = 0; k < 2; k++) {
          const p = (phase + k * 0.5) % 1;
          const r = coreR + (maxR - coreR) * p;
          ctx.strokeStyle = rgba(this.cur.ring, (1 - p) * 0.6);
          ctx.lineWidth = 2;
          ctx.beginPath();
          ctx.arc(cx, cy, r, 0, Math.PI * 2);
          ctx.stroke();
        }
        // Rotating orbital arc
        const rot = phase * Math.PI * 4;
        ctx.strokeStyle = rgba(this.cur.ring, 0.9);
        ctx.lineWidth = 2.6;
        ctx.lineCap = "round";
        ctx.beginPath();
        ctx.arc(cx, cy, coreR + 5, rot, rot + Math.PI * 0.72);
        ctx.stroke();
      } else if (this.state === "connected") {
        ctx.strokeStyle = rgba(this.cur.ring, 0.55 + 0.2 * breath);
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.arc(cx, cy, coreR + 4.5, 0, Math.PI * 2);
        ctx.stroke();
      } else if (this.state === "disconnecting") {
        const inwardR = maxR - (maxR - coreR) * ((phase * 2) % 1);
        ctx.strokeStyle = rgba(this.cur.ring, 0.6);
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.arc(cx, cy, inwardR, 0, Math.PI * 2);
        ctx.stroke();
      } else if (this.state === "disconnected") {
        ctx.strokeStyle = rgba(this.cur.ring, 0.32 + 0.14 * breath);
        ctx.lineWidth = 1.6;
        ctx.beginPath();
        ctx.arc(cx, cy, coreR + 4, 0, Math.PI * 2);
        ctx.stroke();
      }

      // Entry Shockwave Burst
      if (this.burstT < 1) {
        const br = coreR + (maxR * 1.08 - coreR) * this.burstT;
        ctx.strokeStyle = rgba(this.cur.ring, (1 - this.burstT) * 0.75);
        ctx.lineWidth = 2.5 * (1 - this.burstT);
        ctx.beginPath();
        ctx.arc(cx, cy, br, 0, Math.PI * 2);
        ctx.stroke();
      }

      // Core Orb Gradient + Spring scale
      let popScale = 1;
      if (this.burstT < 0.45 && this.state === "connected") {
        popScale = 1 + Math.sin((this.burstT / 0.45) * Math.PI) * 0.08;
      }
      const rCore = coreR * popScale;
      const cg = ctx.createLinearGradient(cx - rCore, cy - rCore, cx + rCore, cy + rCore);
      cg.addColorStop(0, rgba(this.cur.start, 1));
      cg.addColorStop(1, rgba(this.cur.end, 1));
      ctx.fillStyle = cg;
      ctx.beginPath();
      ctx.arc(cx, cy, rCore, 0, Math.PI * 2);
      ctx.fill();

      // Top Sheen Highlight
      const sg = ctx.createRadialGradient(
        cx - rCore * 0.28,
        cy - rCore * 0.34,
        1,
        cx,
        cy,
        rCore
      );
      sg.addColorStop(0, "rgba(255,255,255,0.34)");
      sg.addColorStop(0.55, "rgba(255,255,255,0.04)");
      sg.addColorStop(1, "rgba(255,255,255,0)");
      ctx.fillStyle = sg;
      ctx.beginPath();
      ctx.arc(cx, cy, rCore, 0, Math.PI * 2);
      ctx.fill();

      // Crisp Core Rim
      ctx.strokeStyle = "rgba(255,255,255,0.44)";
      ctx.lineWidth = 1.4;
      ctx.beginPath();
      ctx.arc(cx, cy, rCore - 0.7, 0, Math.PI * 2);
      ctx.stroke();

      // Power Symbol
      const ir = rCore * 0.39;
      ctx.strokeStyle = this.state === "disabled" ? "rgba(255,255,255,0.75)" : "#FFFFFF";
      ctx.lineWidth = 2.7;
      ctx.lineCap = "round";
      ctx.beginPath();
      ctx.arc(cx, cy + 1, ir, -0.35 * Math.PI, 1.35 * Math.PI);
      ctx.stroke();
      ctx.beginPath();
      ctx.moveTo(cx, cy - ir - 1.5);
      ctx.lineTo(cx, cy + 0.5);
      ctx.stroke();

      ctx.restore();
    }
  };
})();
