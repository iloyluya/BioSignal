import { useEffect, useRef } from 'react';
import { EcgPlayer, getStream, registerDrawer } from '../lib/ecg';

/**
 * Hastane monitörü tarzı "süpürme" EKG çizimi.
 * Dalga soldan sağa yazılır, baş noktasının önünde küçük bir silme boşluğu bulunur. Kayıp örnekler
 * (NaN) çizgide gerçek boşluk olarak görünür: ağ arızalarının etkisi doğrudan gözlenir.
 */
export function EcgCanvas({
  patientId, kind = 'overview', seconds = 4, height = 64, gain = 1, color = '#a54374', delayMs = 350, className, showGrid = false,
}: {
  patientId: number;
  kind?: 'overview' | 'detail';
  seconds?: number;
  height?: number;
  gain?: number;
  color?: string;
  delayMs?: number;
  className?: string;
  showGrid?: boolean;
}) {
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const gainRef = useRef(gain);
  gainRef.current = gain;

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;
    const stream = getStream(kind, patientId);
    const window = Math.round(stream.fs * seconds);
    const player = new EcgPlayer(stream, window, Math.round((delayMs / 1000) * stream.fs));

    let w = 0;
    let h = 0;
    const resize = () => {
      const dpr = globalThis.devicePixelRatio || 1;
      const rect = canvas.getBoundingClientRect();
      w = rect.width;
      h = rect.height;
      canvas.width = Math.max(1, Math.round(w * dpr));
      canvas.height = Math.max(1, Math.round(h * dpr));
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    };
    resize();
    const ro = new ResizeObserver(resize);
    ro.observe(canvas);

    const gapSamples = Math.max(4, Math.round(window * 0.035));
    const draw = (dt: number) => {
      player.advance(dt);
      ctx.clearRect(0, 0, w, h);
      if (player.lastDrawn < 0) return;

      const mid = h * 0.58;
      const scale = h * 0.42 * gainRef.current;
      const head = player.head;
      const d = player.display;
      const dx = w / window;

      ctx.lineWidth = kind === 'detail' ? 2 : 1.6;
      ctx.lineJoin = 'round';
      ctx.lineCap = 'round';
      ctx.strokeStyle = color;
      ctx.shadowColor = color;
      ctx.shadowBlur = kind === 'detail' ? 6 : 3;
      ctx.beginPath();
      let pen = false;
      for (let i = 0; i < window; i++) {
        // Baş noktasının hemen önündeki silme boşluğu (eski süpürme ile yeni arasındaki ayrım)
        const ahead = (i - head + window) % window;
        if (ahead > 0 && ahead <= gapSamples) {
          pen = false;
          continue;
        }
        const v = d[i];
        if (Number.isNaN(v)) {
          pen = false;
          continue;
        }
        const x = i * dx;
        const y = mid - v * scale;
        if (pen) ctx.lineTo(x, y);
        else ctx.moveTo(x, y);
        pen = true;
      }
      ctx.stroke();
      ctx.shadowBlur = 0;

      // Baş noktası
      const hv = d[head];
      if (!Number.isNaN(hv)) {
        ctx.fillStyle = '#713451';
        ctx.beginPath();
        ctx.arc(head * dx, mid - hv * scale, kind === 'detail' ? 2.6 : 1.8, 0, Math.PI * 2);
        ctx.fill();
      }
    };

    const unregister = registerDrawer(draw);
    return () => {
      unregister();
      ro.disconnect();
    };
  }, [patientId, kind, seconds, color, delayMs]);

  return (
    <div className={showGrid ? 'ecg-grid rounded-lg' : undefined}>
      <canvas
        ref={canvasRef}
        className={className}
        style={{ width: '100%', height, display: 'block' }}
        role="img"
        aria-label="Simüle EKG dalga formu"
      />
    </div>
  );
}
