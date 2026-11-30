import { useEffect, useMemo, useState } from 'react';
import { Network as NetworkIcon, PlugZap, RotateCcw, Send, Unplug } from 'lucide-react';
import { api } from '../lib/api';
import { useAsync, usePolling } from '../lib/hooks';
import { useRealtime } from '../lib/realtime';
import { linkLabel, num } from '../lib/format';
import type { NetworkConditions } from '../lib/types';
import { LiveChart, SERIES } from '../components/charts';
import { Badge, Card, ErrorBox, Loading, PageHeader, Slider, StatCard, cx, useToast } from '../components/ui';
import { PackageX, Shuffle, Timer } from 'lucide-react';

const PRESET_LABEL: Record<string, { title: string; desc: string }> = {
  ideal: { title: 'İdeal', desc: 'Gecikme ve kayıp yok' },
  'hospital-wifi': { title: 'Hastane Wi-Fi', desc: '40±60 ms, %1 kayıp' },
  congested: { title: 'Yoğun ağ', desc: '250±400 ms, %6 kayıp, kopmalar' },
  unstable: { title: 'Kararsız', desc: '700±900 ms, %18 kayıp, sık kopma' },
  satellite: { title: 'Uydu bağlantısı', desc: '1400 ms sabit gecikme' },
};

export default function NetworkPage() {
  const toast = useToast();
  const { metrics, metricsHistory } = useRealtime();
  const view = useAsync(() => api.network(), []);
  const links = usePolling(() => api.links(), 2000);
  const [draft, setDraft] = useState<NetworkConditions | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => { if (view.data) setDraft(view.data.conditions); }, [view.data]);

  const apply = async (fn: () => Promise<unknown>, msg: string) => {
    setBusy(true);
    try {
      const r = await fn();
      if (r && typeof r === 'object' && 'conditions' in r) view.setData(r as never);
      toast('ok', msg);
      links.reload(true);
    } catch (e) {
      toast('error', (e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  const byPatient = useMemo(() => {
    const m = new Map<number, { name: string; rows: NonNullable<typeof links.data> }>();
    for (const l of links.data ?? []) {
      const e = m.get(l.patientId) ?? { name: l.patientName ?? `Hasta ${l.patientId}`, rows: [] };
      e.rows.push(l);
      m.set(l.patientId, e);
    }
    return [...m.entries()];
  }, [links.data]);

  const data = metricsHistory.slice(-180);
  const down = (links.data ?? []).filter((l) => l.status !== 'Connected').length;

  return (
    <>
      <PageHeader icon={<NetworkIcon size={20} />} title="Ağ Arıza Simülatörü"
       
        actions={<button className="btn-ghost" disabled={busy} onClick={() => apply(() => api.reconnectAll(), 'Tüm bağlantılar yeniden kuruldu')}><PlugZap size={15} />Tümünü bağla</button>} />

      <div className="mb-4 grid grid-cols-2 gap-3 lg:grid-cols-4">
        <StatCard label="Uçtan uca gecikme" value={<>{num(metrics?.avgLatencyMs, 0)}<span className="text-base text-slate-500"> ms</span></>}
          hint={`p95 ${num(metrics?.p95LatencyMs, 0)} · p99 ${num(metrics?.p99LatencyMs, 0)} ms`} icon={<Timer size={17} />} accent={(metrics?.avgLatencyMs ?? 0) > 1000 ? 'amber' : 'blue'} />
        <StatCard label="Ağ kaybı / sn" value={num(metrics?.networkLostPerSec)} hint={`toplam ${num(metrics?.totalNetworkLost)}`} icon={<PackageX size={17} />} accent={(metrics?.networkLostPerSec ?? 0) > 0 ? 'amber' : 'teal'} />
        <StatCard label="Sırasız / sn" value={num(metrics?.outOfOrderPerSec)} hint={`toplam ${num(metrics?.totalOutOfOrder)}`} icon={<Shuffle size={17} />} accent="violet" />
        <StatCard label="Kopuk bağlantı" value={down} hint={`uçuşta ${num(metrics?.networkInFlight)} paket`} icon={<Unplug size={17} />} accent={down ? 'red' : 'green'} />
      </div>

      <div className="mb-4 grid gap-4 xl:grid-cols-[420px_1fr]">
        <Card title="Ağ koşulları" subtitle={`Etkin: ${PRESET_LABEL[view.data?.preset ?? '']?.title ?? 'Özel ayar'}`}>
          <div className="mb-4 grid grid-cols-2 gap-2">
            {Object.entries(PRESET_LABEL).map(([k, v]) => (
              <button key={k} disabled={busy} onClick={() => apply(() => api.applyPreset(k), `${v.title} ön ayarı uygulandı`)}
                className={cx('rounded-lg border px-3 py-2 text-left transition', view.data?.preset === k ? 'border-teal-400/60 bg-teal-400/10' : 'border-ink-600 bg-ink-900 hover:border-teal-500/40')}>
                <div className={cx('text-sm font-medium', view.data?.preset === k ? 'text-teal-200' : 'text-slate-200')}>{v.title}</div>
                <div className="text-[11px] text-slate-500">{v.desc}</div>
              </button>
            ))}
          </div>
          <ErrorBox error={view.error} />
          {!draft ? <Loading /> : (
            <div className="space-y-4">
              <Slider label="Temel gecikme" value={draft.baseLatencyMs} min={0} max={3000} step={10} unit="ms" onChange={(v) => setDraft({ ...draft, baseLatencyMs: v })} />
              <Slider label="Jitter (rastgele ek gecikme)" value={draft.jitterMs} min={0} max={1500} step={10} unit="ms" onChange={(v) => setDraft({ ...draft, jitterMs: v })} />
              <Slider label="Paket kaybı" value={draft.packetLossPercent} min={0} max={50} step={0.5} unit="%" onChange={(v) => setDraft({ ...draft, packetLossPercent: v })} />
              <Slider label="Zorla sırasız teslim" value={draft.reorderPercent} min={0} max={40} step={1} unit="%" onChange={(v) => setDraft({ ...draft, reorderPercent: v })} />
              <Slider label="Kendiliğinden kopma (koğuş geneli)" value={draft.outagesPerMinute} min={0} max={30} step={0.5} unit="/dk" onChange={(v) => setDraft({ ...draft, outagesPerMinute: v })} />
              <Slider label="Kopma süresi" value={draft.outageDurationMs} min={1000} max={20000} step={500} unit="ms" onChange={(v) => setDraft({ ...draft, outageDurationMs: v })} />
              <div className="flex gap-2">
                <button className="btn-primary flex-1" disabled={busy} onClick={() => apply(() => api.setNetwork(draft), 'Ağ koşulları uygulandı')}><Send size={14} />Uygula</button>
                <button className="btn-ghost" disabled={busy} onClick={() => view.data && setDraft(view.data.conditions)}><RotateCcw size={14} /></button>
              </div>
            </div>
          )}
        </Card>

        <div className="grid gap-4">
          <Card title="Uçtan uca gecikme">
            <LiveChart data={data} unit="ms" height={170} series={[
              { key: 'avgLatencyMs', label: 'Ortalama', color: SERIES[0] },
              { key: 'p95LatencyMs', label: 'p95', color: SERIES[1] },
            ]} />
          </Card>
          <div className="grid gap-4 lg:grid-cols-2">
            <Card title="Akış hızı" subtitle="Paket / sn">
              <LiveChart data={data} unit="pkt/sn" height={160} series={[
                { key: 'producedPerSec', label: 'Üretilen', color: SERIES[0] },
                { key: 'processedPerSec', label: 'İşlenen', color: SERIES[2] },
              ]} />
            </Card>
            <Card title="Bozulmalar" subtitle="Paket / sn">
              <LiveChart data={data} unit="pkt/sn" height={160} series={[
                { key: 'networkLostPerSec', label: 'Ağ kaybı', color: SERIES[1] },
                { key: 'outOfOrderPerSec', label: 'Sırasız', color: SERIES[6] },
                { key: 'disconnectedPerSec', label: 'Kopuk', color: SERIES[4] },
              ]} />
            </Card>
          </div>
        </div>
      </div>

      <Card title="Sensör bağlantıları"
        bodyClass="p-0 max-h-[520px] overflow-auto">
        {!links.data ? <Loading /> : (
          <div className="divide-y divide-ink-700/60">
            {byPatient.map(([pid, e]) => {
              const allDown = e.rows.every((r) => r.status === 'ManualDisconnect');
              return (
                <div key={pid} className="flex flex-wrap items-center gap-3 px-4 py-2.5">
                  <div className="w-40 shrink-0 text-sm text-slate-200">{e.name}</div>
                  <div className="flex flex-1 flex-wrap gap-1.5">
                    {e.rows.map((l) => (
                      <button key={l.sensorId} disabled={busy}
                        title={`${l.sensorKey} · gönderilen ${l.sent}, düşen ${l.dropped}`}
                        onClick={() => apply(() => api.setLink(l.sensorId, l.status !== 'ManualDisconnect'), l.status === 'ManualDisconnect' ? `${l.sensorKey} bağlandı` : `${l.sensorKey} koparıldı`)}
                        className={cx('rounded-md border px-2 py-1 font-mono text-[11px] transition',
                          l.status === 'Connected' ? 'border-emerald-500/30 bg-emerald-500/5 text-emerald-300 hover:border-alert-500/50'
                            : l.status === 'Outage' ? 'border-amber-500/50 bg-amber-500/10 text-amber-300'
                              : 'border-alert-500/50 bg-alert-500/10 text-alert-400')}>
                        {l.sensorKey.split('-')[0]} {l.status !== 'Connected' && `· ${linkLabel[l.status]}`}
                      </button>
                    ))}
                  </div>
                  <button className={allDown ? 'btn-ghost btn-sm' : 'btn-danger btn-sm'} disabled={busy}
                    onClick={() => apply(() => api.setPatientLinks(pid, !allDown), allDown ? 'Hasta bağlantıları geri geldi' : 'Hastanın tüm sensörleri koparıldı')}>
                    {allDown ? <><PlugZap size={12} />Bağla</> : <><Unplug size={12} />Hepsini kopar</>}
                  </button>
                </div>
              );
            })}
          </div>
        )}
      </Card>
      <div className="mt-3 flex items-center gap-2 text-xs text-slate-500">
        <Badge tone="slate">uçuşta {num(view.data?.inFlight ?? metrics?.networkInFlight)}</Badge>
      </div>
    </>
  );
}
