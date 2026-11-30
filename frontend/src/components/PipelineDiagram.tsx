import { ArrowRight } from 'lucide-react';
import type { Metrics } from '../lib/types';
import { num } from '../lib/format';
import { cx } from './ui';

function Stage({ title, sub, value, unit, fill, tone = 'teal' }: {
  title: string; sub: string; value: string; unit?: string; fill?: number; tone?: 'teal' | 'amber' | 'red';
}) {
  const bar = tone === 'red' ? 'bg-alert-500' : tone === 'amber' ? 'bg-amber-400' : 'bg-teal-400';
  return (
    <div className="min-w-[132px] flex-1 rounded-lg border border-ink-600 bg-ink-900/80 px-3 py-2.5">
      <div className="text-[11px] font-semibold text-slate-200">{title}</div>
      <div className="text-[10px] text-slate-500">{sub}</div>
      <div className="mt-1.5 font-mono text-lg font-semibold tabular-nums text-slate-100">{value}<span className="ml-1 text-[10px] font-normal text-slate-500">{unit}</span></div>
      {fill !== undefined && (
        <div className="mt-1.5 h-1 overflow-hidden rounded-full bg-ink-700">
          <div className={cx('h-full rounded-full transition-[width] duration-500', bar)} style={{ width: `${Math.min(100, Math.max(fill > 0 ? 2 : 0, fill))}%` }} />
        </div>
      )}
    </div>
  );
}

const Arrow = () => <ArrowRight size={16} className="hidden shrink-0 self-center text-slate-600 md:block" />;

/** Üretici → ağ → sınırlı kanal → dağıtıcı → bölümler → tüketiciler akışının canlı görünümü. */
export function PipelineDiagram({ m, partitionCapacity }: { m: Metrics | null; partitionCapacity?: number }) {
  if (!m) return <div className="h-28 animate-pulse rounded-lg bg-ink-800/60" />;
  const ingestFill = (m.ingestQueue / Math.max(1, m.ingestCapacity)) * 100;
  const cap = partitionCapacity ?? 512;
  return (
    <div>
      <div className="flex flex-col gap-2 md:flex-row md:items-stretch">
        <Stage title="Sanal sensörler" sub={`${m.activeSensors} async döngü (PeriodicTimer)`} value={num(m.producedPerSec)} unit="pkt/sn" />
        <Arrow />
        <Stage title="Ağ simülatörü" sub="gecikme · kayıp · sırasızlık" value={num(m.networkInFlight)} unit="uçuşta"
          tone={m.networkLostPerSec > 0 ? 'amber' : 'teal'} fill={Math.min(100, m.networkInFlight / 20)} />
        <Arrow />
        <Stage title="Alım kanalı" sub={`Bounded ${num(m.ingestCapacity)} · DropOldest`} value={num(m.ingestQueue)} unit={`/ ${num(m.ingestCapacity)}`}
          fill={ingestFill} tone={ingestFill > 80 ? 'red' : ingestFill > 40 ? 'amber' : 'teal'} />
        <Arrow />
        <div className="min-w-[180px] flex-[1.4] rounded-lg border border-ink-600 bg-ink-900/80 px-3 py-2.5">
          <div className="text-[11px] font-semibold text-slate-200">Bölümlenmiş tüketiciler</div>
          <div className="text-[10px] text-slate-500">hastaId mod {m.partitionDepths.length} · Bounded {cap} · Wait</div>
          <div className="mt-2 space-y-1">
            {m.partitionDepths.map((d, i) => (
              <div key={i} className="flex items-center gap-2">
                <span className="w-6 font-mono text-[10px] text-slate-500">P{i}</span>
                <div className="h-2 flex-1 overflow-hidden rounded-full bg-ink-700">
                  <div className={cx('h-full rounded-full transition-[width] duration-500', d / cap > 0.8 ? 'bg-alert-500' : d / cap > 0.3 ? 'bg-amber-400' : 'bg-teal-400')}
                    style={{ width: `${Math.max(d > 0 ? 2 : 0, (d / cap) * 100)}%` }} />
                </div>
                <span className="w-10 text-right font-mono text-[10px] text-slate-400">{d}</span>
              </div>
            ))}
          </div>
        </div>
        <Arrow />
        <div className="flex min-w-[150px] flex-1 flex-col gap-2">
          <Stage title="Canlı durum + uyarılar" sub="SignalR yayını" value={num(m.processedPerSec)} unit="pkt/sn" />
          <Stage title="SQLite toplu yazma" sub="Bounded kanal → batch" value={num(m.persistQueue)} unit="kuyrukta"
            fill={(m.persistQueue / 50000) * 100} tone={m.totalPersistDropped > 0 ? 'amber' : 'teal'} />
        </div>
      </div>
      <div className="mt-3 flex flex-wrap gap-x-5 gap-y-1 text-[11px] text-slate-500">
        <span>Kanal taşması: <b className={m.totalDropped ? 'text-alert-400' : 'text-slate-300'}>{num(m.totalDropped)}</b></span>
        <span>Geri basınç beklemesi: <b className="text-slate-300">{num(m.totalBackPressureWaits)}</b></span>
        <span>Ağ kaybı: <b className="text-slate-300">{num(m.totalNetworkLost)}</b></span>
        <span>Kopuk bağlantıda düşen: <b className="text-slate-300">{num(m.totalDisconnected)}</b></span>
        <span>Sırasız: <b className="text-slate-300">{num(m.totalOutOfOrder)}</b></span>
        <span>İşleme hatası: <b className="text-slate-300">{num(m.totalProcessingErrors)}</b></span>
      </div>
    </div>
  );
}
