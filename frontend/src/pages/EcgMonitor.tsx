import { useEffect, useMemo, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { HeartPulse } from 'lucide-react';
import { CartesianGrid, ResponsiveContainer, Scatter, ScatterChart, Tooltip, XAxis, YAxis } from 'recharts';
import { api } from '../lib/api';
import { usePolling } from '../lib/hooks';
import { useRealtime } from '../lib/realtime';
import { usePatients } from '../lib/usePatients';
import { num, scenarioLabel } from '../lib/format';
import type { Scenario } from '../lib/types';
import { EcgCanvas } from '../components/EcgCanvas';
import { Card, EmptyState, Loading, PageHeader, Segmented, cx, useToast } from '../components/ui';

const RHYTHMS: { id: Scenario }[] = [
  { id: 'Normal' },
  { id: 'Tachycardia' },
  { id: 'Bradycardia' },
  { id: 'Arrhythmia' },
];

export default function EcgMonitor() {
  const [params, setParams] = useSearchParams();
  const { data: patients, loading } = usePatients();
  const { vitals, watchPatient } = useRealtime();
  const toast = useToast();
  const withEcg = useMemo(() => (patients ?? []).filter((p) => p.sensors.some((s) => s.type === 'Ecg')), [patients]);
  const id = Number(params.get('patient')) || withEcg[0]?.id || 0;
  const patient = withEcg.find((p) => p.id === id);
  const [gain, setGain] = useState(1);
  const [speed, setSpeed] = useState<25 | 50>(25);
  const [busy, setBusy] = useState(false);

  useEffect(() => (id ? watchPatient(id) : undefined), [id, watchPatient]);
  const rr = usePolling(() => (id ? api.rr(id) : Promise.resolve([])), 1000, [id]);
  const live = vitals[id];

  const rrData = (rr.data ?? []).map((r, i) => ({ beat: i + 1, ms: r.ms }));
  const rrStats = useMemo(() => {
    const ms = rrData.map((d) => d.ms);
    if (ms.length < 3) return null;
    const mean = ms.reduce((a, b) => a + b, 0) / ms.length;
    const sd = Math.sqrt(ms.reduce((a, b) => a + (b - mean) ** 2, 0) / ms.length);
    // RMSSD: ardışık RR farklarının karelerinin ortalamasının karekökü (kısa dönem değişkenlik)
    let s = 0;
    for (let i = 1; i < ms.length; i++) s += (ms[i] - ms[i - 1]) ** 2;
    return { mean, sd, rmssd: Math.sqrt(s / (ms.length - 1)) };
  }, [rrData]);

  const setRhythm = async (s: Scenario) => {
    if (!patient) return;
    setBusy(true);
    try {
      await api.setScenario(patient.id, s);
      toast('ok', `${scenarioLabel[s]} senaryosu uygulandı — ritim birkaç saniye içinde değişecek`);
    } catch (e) {
      toast('error', (e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  if (loading && !patients) return <Loading />;

  return (
    <>
      <PageHeader icon={<HeartPulse size={20} />} title="Canlı EKG Monitörü"
        actions={
          <select className="input w-64" value={id} onChange={(e) => setParams({ patient: e.target.value })} aria-label="Hasta seç">
            {withEcg.map((p) => <option key={p.id} value={p.id}>{p.bed} · {p.name} ({scenarioLabel[p.scenario]})</option>)}
          </select>
        } />

      {!patient ? <Card><EmptyState title="EKG sensörü olan hasta yok" /></Card> : (
        <>
          <div className="panel mb-4 overflow-hidden">
            <div className="flex flex-wrap items-center justify-between gap-3 border-b border-ink-700/70 px-4 py-2.5">
              <div className="flex items-center gap-3">
                <span className="font-mono text-sm text-slate-200">{patient.bed}</span>
                <Link to={`/patients/${patient.id}`} className="text-sm text-slate-400 hover:text-teal-300">{patient.name}</Link>
                <span className="text-xs text-slate-500">II · {speed} mm/sn · ×{gain}</span>
              </div>
              <div className="flex flex-wrap items-center gap-2">
                <Segmented ariaLabel="Süpürme hızı" value={speed} onChange={setSpeed} options={[{ value: 25, label: '25 mm/sn' }, { value: 50, label: '50 mm/sn' }]} />
                <Segmented ariaLabel="Kazanç" value={gain} onChange={setGain} options={[{ value: 0.5, label: '×0.5' }, { value: 1, label: '×1' }, { value: 2, label: '×2' }]} />
              </div>
            </div>
            <div className="grid lg:grid-cols-[1fr_200px]">
              <div className="p-3">
                <EcgCanvas patientId={patient.id} kind="detail" seconds={speed === 25 ? 8 : 4} height={280} gain={gain} showGrid />
                <div className="mt-2 text-[11px] text-slate-500">
                  SİMÜLE EDİLMİŞ VERİ — tanısal değildir. Boşluklar kayıp paketleri, geri sıçramalar oynatıcının artan ağ gecikmesine yeniden senkronize olmasını gösterir.
                </div>
              </div>
              <div className="grid grid-cols-3 gap-px border-t border-ink-700/70 bg-ink-700/50 lg:grid-cols-1 lg:border-l lg:border-t-0">
                <Readout label="EKG nabız" value={num(live?.ecgHr)} unit="bpm" color="var(--vital-ecg)" big />
                <Readout label="Nabız sensörü" value={num(live?.hr)} unit="bpm" color="var(--vital-hr)" />
                <Readout label="Son RR" value={num(rrData[rrData.length - 1]?.ms)} unit="ms" color="var(--vital-spo2)" />
              </div>
            </div>
          </div>

          <div className="grid gap-4 xl:grid-cols-[1fr_1.3fr]">
            <Card title="Eğitim ritim senaryoları">
              <div className="grid gap-2 sm:grid-cols-2">
                {RHYTHMS.map((r) => (
                  <button key={r.id} disabled={busy} onClick={() => setRhythm(r.id)}
                    className={cx('rounded-lg border px-3 py-2.5 text-left transition',
                      patient.scenario === r.id ? 'border-emerald-500/60 bg-emerald-500/10' : 'border-ink-600 bg-ink-900 hover:border-teal-500/40')}>
                    <div className={cx('text-sm font-medium', patient.scenario === r.id ? 'text-emerald-300' : 'text-slate-200')}>{scenarioLabel[r.id]}</div>
                  </button>
                ))}
              </div>
            </Card>

            <Card title="RR taşikogramı"
              actions={rrStats && (
                <div className="flex gap-3 font-mono text-[11px] text-slate-400">
                  <span>ort {num(rrStats.mean)} ms</span><span>SD {num(rrStats.sd)}</span><span>RMSSD {num(rrStats.rmssd)}</span>
                </div>
              )}>
              {rrData.length < 2 ? <EmptyState title="R tepeleri bekleniyor…" /> : (
                <div style={{ height: 220 }}>
                  <ResponsiveContainer width="100%" height="100%">
                    <ScatterChart margin={{ top: 6, right: 12, bottom: 0, left: -8 }}>
                      <CartesianGrid stroke="var(--chart-grid)" vertical={false} />
                      <XAxis dataKey="beat" type="number" name="Atım" stroke="var(--chart-axis)" tick={{ fill: 'var(--chart-axis)', fontSize: 11 }} tickLine={false} domain={['dataMin', 'dataMax']} />
                      <YAxis dataKey="ms" type="number" name="RR" unit=" ms" width={64} stroke="var(--chart-axis)" tick={{ fill: 'var(--chart-axis)', fontSize: 11 }} tickLine={false} domain={['auto', 'auto']} />
                      <Tooltip cursor={{ strokeDasharray: '3 3' }} isAnimationActive={false}
                        content={({ active, payload }) => active && payload?.length ? (
                          <div className="rounded-lg border border-ink-600 bg-ink-900/95 px-3 py-2 text-xs">
                            <div className="text-slate-400">Atım #{(payload[0].payload as { beat: number }).beat}</div>
                            <div className="font-mono text-slate-100">RR {num((payload[0].payload as { ms: number }).ms)} ms · {num(60000 / (payload[0].payload as { ms: number }).ms)} bpm</div>
                          </div>) : null} />
                      <Scatter data={rrData} fill="var(--vital-spo2)" isAnimationActive={false} />
                    </ScatterChart>
                  </ResponsiveContainer>
                </div>
              )}
            </Card>
          </div>
        </>
      )}
    </>
  );
}

function Readout({ label, value, unit, color, big }: { label: string; value: string; unit: string; color: string; big?: boolean }) {
  return (
    <div className="bg-ink-900 px-4 py-3">
      <div className="text-[10px] font-semibold uppercase tracking-wider" style={{ color, opacity: 0.8 }}>{label}</div>
      <div className={cx('font-mono font-semibold tabular-nums', big ? 'text-5xl' : 'text-2xl')} style={{ color }}>
        {value}<span className="ml-1 text-xs font-normal opacity-70">{unit}</span>
      </div>
    </div>
  );
}
