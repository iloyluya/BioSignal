/**
 * EKG akış tamponu ve oynatma (jitter buffer) mantığı.
 *
 * Sunucu her örneği MUTLAK indeksiyle gönderir. İstemci örnekleri indeksine göre bir halka tampona
 * yerleştirir: paketler sırasız gelse bile doğru yuvaya düşer; hiç gelmeyenler boşluk (NaN) kalır.
 *
 * Görüntüleyici, en son alınan örneğin biraz gerisinden (oynatma gecikmesi) sabit hızda "oynatır".
 * Böylece ağ gecikmesindeki dalgalanma (jitter) emilir. Veri akışı gecikirse oynatıcı uyarlanır:
 *   - çok geride kalırsa ileri atlar,
 *   - verinin önüne geçerse (gecikme arttıysa) geri senkronize olur,
 *   - küçük farkları oynatma hızını ±%10 ayarlayarak kapatır.
 *
 * Bu dosya React dışında yaşar: 125–250 Hz veriyi React state'ine koymak gereksiz yeniden çizime yol açardı.
 */
export class EcgStream {
  readonly fs: number;
  readonly size: number;
  readonly values: Float32Array;
  readonly stamps: Float64Array;
  maxIndex = -1;
  lastArrival = 0;
  received = 0;

  constructor(fs: number, seconds = 10) {
    this.fs = fs;
    this.size = Math.round(fs * seconds);
    this.values = new Float32Array(this.size);
    this.stamps = new Float64Array(this.size).fill(-1);
  }

  push(first: number, v: number[]) {
    for (let k = 0; k < v.length; k++) {
      const idx = first + k;
      if (this.maxIndex >= 0 && idx < this.maxIndex - this.size) continue; // tamponun gerisinde
      const slot = idx % this.size;
      this.values[slot] = v[k];
      this.stamps[slot] = idx;
      if (idx > this.maxIndex) this.maxIndex = idx;
    }
    this.received += v.length;
    this.lastArrival = performance.now();
  }

  sample(idx: number): number {
    if (idx < 0) return NaN;
    const slot = idx % this.size;
    return this.stamps[slot] === idx ? this.values[slot] : NaN;
  }
}

const streams = { overview: new Map<number, EcgStream>(), detail: new Map<number, EcgStream>() };

export function getStream(kind: 'overview' | 'detail', patientId: number): EcgStream {
  const map = streams[kind];
  let s = map.get(patientId);
  if (!s) {
    s = new EcgStream(kind === 'overview' ? 125 : 250);
    map.set(patientId, s);
  }
  return s;
}

export function ingestFrame(kind: 'overview' | 'detail', frame: { s: { p: number; c: { i: number; v: number[] }[] }[] }) {
  for (const st of frame.s) {
    const stream = getStream(kind, st.p);
    for (const c of st.c) stream.push(c.i, c.v);
  }
}

/** Bir görüntüleyicinin (kanvas) kendi oynatma durumu — aynı akışı birden çok görünüm farklı hızda çizebilir. */
export class EcgPlayer {
  play = NaN;
  lastDrawn = -1;
  underruns = 0;
  readonly display: Float32Array;

  constructor(public stream: EcgStream, public windowSamples: number, public delaySamples: number) {
    this.display = new Float32Array(windowSamples).fill(NaN);
  }

  /** Ekran pozisyonu (0..W-1) için çizim baş noktası. */
  get head() {
    return this.lastDrawn < 0 ? 0 : this.lastDrawn % this.windowSamples;
  }

  advance(dtMs: number) {
    const s = this.stream;
    if (s.maxIndex < 0) return;
    const fs = s.fs;
    if (Number.isNaN(this.play)) {
      this.play = s.maxIndex - this.delaySamples;
      this.lastDrawn = Math.floor(this.play);
      return;
    }

    const lead = s.maxIndex - this.play;
    const flowing = performance.now() - s.lastArrival < 500;
    if (lead > this.delaySamples + fs * 1.5) {
      // Çok gerideyiz (ör. gecikme azaldı ve birikmiş veri geldi) → ileri atla.
      this.play = s.maxIndex - this.delaySamples;
      this.lastDrawn = Math.floor(this.play) - 1;
    } else if (lead < -fs * 0.25 && flowing) {
      // Veri akıyor ama oynatıcı önde (gecikme arttı) → geri senkronize ol; boşluk gerçek veriyle dolar.
      this.play = s.maxIndex - this.delaySamples;
      this.lastDrawn = Math.floor(this.play) - 1;
    } else {
      const rate = 1 + Math.max(-0.1, Math.min(0.1, ((lead - this.delaySamples) / fs) * 0.5));
      this.play += (dtMs / 1000) * fs * rate;
    }

    const to = Math.floor(this.play);
    const from = Math.max(this.lastDrawn + 1, to - this.windowSamples + 1);
    for (let i = from; i <= to; i++) {
      const v = s.sample(i);
      if (Number.isNaN(v)) this.underruns++;
      this.display[((i % this.windowSamples) + this.windowSamples) % this.windowSamples] = v;
    }
    if (to > this.lastDrawn) this.lastDrawn = to;
  }
}

/** Tek requestAnimationFrame döngüsü — tüm EKG kanvasları aynı karede çizilir (50 kanvas için 50 döngü yerine 1). */
type DrawFn = (dtMs: number) => void;
const drawers = new Set<DrawFn>();
let rafId: number | null = null;
let lastTs = 0;

function loop(ts: number) {
  const dt = lastTs ? Math.min(100, ts - lastTs) : 16;
  lastTs = ts;
  drawers.forEach((d) => d(dt));
  rafId = drawers.size ? requestAnimationFrame(loop) : null;
  if (!rafId) lastTs = 0;
}

export function registerDrawer(fn: DrawFn) {
  drawers.add(fn);
  if (rafId === null) rafId = requestAnimationFrame(loop);
  return () => {
    drawers.delete(fn);
  };
}
