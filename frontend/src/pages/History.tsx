import { useEffect, useMemo, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { Download, History as HistoryIcon, RefreshCw } from 'lucide-react';
import { api } from '../lib/api';
import { useAsync } from '../lib/hooks';
import { usePatients } from '../lib/usePatients';
import { dateTime, duration, num, sensorColor } from '../lib/format';
import type { SensorType, Thresholds } from '../lib/types';
import { BandChart } from '../components/charts';
import { Card, EmptyState, ErrorBox, Loading, PageHeader, Segmented, cx } from '../components/ui';

const TYPES: SensorType[] = ['HeartRate', 'SpO2', 'Respiration', 'Temperature'];
const RANGES = [
  { value: 15 * 60_000, label: '15 dk' },
  { value: 3_600_000, label: '1 sa' },
  { value: 6 * 3_600_000, label: '6 sa' },
  { value: 24 * 3_600_000, label: '24 sa' },
];

const toLocalInput = (ms: number) => {
  const d = new Date(ms - new Date().getTimezoneOffset() * 60_000);
  return d.toISOString().slice(0, 16);
};

function refLinesFor(type: SensorType, t: Thresholds | null) {
  if (!t) return [];
  const warn = 'var(--status-warning)';
  const crit = 'var(--status-critical)';
  switch (type) {
    case 'HeartRate': return [{ y: t.heartRateHighWarning, label: `üst ${t.heartRateHighWarning}`, color: warn }, { y: t.heartRateLowWarning, label: `alt ${t.heartRateLowWarning}`, color: warn }];
    case 'SpO2': return [{ y: t.spO2Warning, label: `uyarı ${t.spO2Warning}`, color: warn }, { y: t.spO2Critical, label: `kritik ${t.spO2Critical}`, color: crit }];
    case 'Temperature': return [{ y: t.temperatureHigh, label: `üst ${t.temperatureHigh}`, color: warn }];
    case 'Respiration': return [{ y: t.respirationHigh, label: `üst ${t.respirationHigh}`, color: warn }];
    default: return [];
  }
}

export default function HistoryPage() {
  const [params, setParams] = useSearchParams();
  const { data: patients } = usePatients();
  const thresholds = useAsync(() => api.thresholds(), []);
  const patientId = Number(params.get('patient')) || patients?.[0]?.id || 0;
  const [range, setRange] = useState<number | 'custom'>(3_600_000);
  const [custom, setCustom] = useState(() => ({ from: toLocalInput(Date.now() - 2 * 3_600_000), to: toLocalInput(Date.now()) }));
  const [types, setTypes] = useState<SensorType[]>(TYPES);
  const [anchor, setAnchor] = useState(Date.now());

  useEffect(() => setAnchor(Date.now()), [patientId, range]);

  const [fromMs, toMs] = range === 'custom'
    ? [new Date(custom.from).getTime(), new Date(custom.to).getTime()]
    : [anchor - range, anchor];

  const result = useAsync(
    () => (patientId && types.length && fromMs < toMs ? api.history(patientId, fromMs, toMs, types, 500) : Promise.resolve(null)),
    [patientId, fromMs, toMs, types.join(',')],
  );
  const bounds = useAsync(() => (patientId ? api.historyBounds(patientId) : Promise.resolve(null)), [patientId]);

  const stats = useMemo(() => {
    const m = new Map<SensorType, { min: number; max: number; avg: number; n: number }>();
    for (const s of result.data?.series ?? []) {
      if (!s.points.length) continue;
      const n = s.points.reduce((a, p) => a + p.n, 0);
      m.set(s.type, {
        min: Math.min(...s.points.map((p) => p.min)),
        max: Math.max(...s.points.map((p) => p.max)),
        avg: s.points.reduce((a, p) => a + p.avg * p.n, 0) / n,
        n,
      });
    }
    return m;
  }, [result.data]);

  const patient = patients?.find((p) => p.id === patientId);

  return (
    <>
      <PageHeader icon={<HistoryIcon size={20} />} title="Geçmiş Veri Görüntüleyici"
       
        actions={
          <a className={cx('btn-primary', (!patientId || !types.length) && 'pointer-events-none opacity-50')}
            href={patientId ? api.exportUrl(patientId, fromMs, toMs, types) : undefined} download>
            <Download size={15} />CSV dışa aktar
          </a>
        } />

      <Card className="mb-4" bodyClass="flex flex-wrap items-end gap-4">
        <label className="block">
          <span className="label">Hasta</span>
          <select className="input mt-1 w-64" value={patientId} onChange={(e) => setParams({ patient: e.target.value })}>
            {patients?.map((p) => <option key={p.id} value={p.id}>{p.bed} · {p.name}</option>)}
          </select>
        </label>
        <div>
          <span className="label">Zaman aralığı</span>
          <div className="mt-1 flex items-center gap-2">
            <Segmented ariaLabel="Aralık" value={range} onChange={setRange} options={[...RANGES, { value: 'custom' as const, label: 'Özel' }]} />
            {range !== 'custom' && <button className="btn-ghost btn-sm" onClick={() => setAnchor(Date.now())} title="Şimdiye göre yenile"><RefreshCw size={13} /></button>}
          </div>
        </div>
        {range === 'custom' && (
          <div className="flex items-end gap-2">
            <label className="block"><span className="label">Başlangıç</span>
              <input type="datetime-local" className="input mt-1" value={custom.from} onChange={(e) => setCustom({ ...custom, from: e.target.value })} /></label>
            <label className="block"><span className="label">Bitiş</span>
              <input type="datetime-local" className="input mt-1" value={custom.to} onChange={(e) => setCustom({ ...custom, to: e.target.value })} /></label>
          </div>
        )}
        <div>
          <span className="label">Ölçümler</span>
          <div className="mt-1 flex flex-wrap gap-1.5">
            {TYPES.map((t) => {
              const on = types.includes(t);
              return (
                <button key={t} aria-pressed={on} onClick={() => setTypes(on ? types.filter((x) => x !== t) : [...types, t])}
                  className={cx('flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-xs', on ? 'border-ink-500 bg-ink-800 text-slate-200' : 'border-ink-700 text-slate-600')}>
                  <span className="h-2 w-2 rounded-full" style={{ background: on ? sensorColor[t] : '#334155' }} />
                  {{ HeartRate: 'Nabız', SpO2: 'SpO₂', Respiration: 'Solunum', Temperature: 'Sıcaklık', Ecg: 'EKG' }[t]}
                </button>
              );
            })}
          </div>
        </div>
      </Card>

      <div className="mb-4 flex flex-wrap items-center gap-x-5 gap-y-1 text-xs text-slate-500">
        {patient && <span>{patient.code} · {patient.name}</span>}
        <span>{dateTime(fromMs)} → {dateTime(toMs)} ({duration(toMs - fromMs)})</span>
        {result.data && <span>kova {duration(result.data.bucketMs)} · {num(result.data.rawRows)} ham ölçüm</span>}
        {bounds.data?.firstMs && <span>kayıtlı veri: {dateTime(bounds.data.firstMs)} – {dateTime(bounds.data.lastMs)} ({num(bounds.data.rows)} satır)</span>}
      </div>

      <ErrorBox error={result.error} />
      {result.loading && !result.data ? <Loading /> : !result.data || result.data.rawRows === 0 ? (
        <Card><EmptyState title="Bu aralıkta ölçüm yok" /></Card>
      ) : (
        <div className="grid gap-4 xl:grid-cols-2">
          {result.data.series.map((s) => {
            const st = stats.get(s.type);
            const digits = s.type === 'Temperature' ? 1 : 0;
            return (
              <Card key={s.type}
                title={<span className="flex items-center gap-2"><span className="h-2.5 w-2.5 rounded-full" style={{ background: sensorColor[s.type] }} />{s.label} ({s.unit})</span>}
                actions={st && (
                  <div className="flex gap-3 font-mono text-[11px] text-slate-400">
                    <span>min {num(st.min, digits)}</span><span>ort {num(st.avg, digits === 0 ? 1 : 2)}</span><span>maks {num(st.max, digits)}</span>
                  </div>
                )}>
                {s.points.length ? (
                  <BandChart data={s.points} color={sensorColor[s.type]} unit={s.unit} label={s.label} digits={digits}
                    refLines={refLinesFor(s.type, thresholds.data)} />
                ) : <EmptyState title="Veri yok" />}
              </Card>
            );
          })}
        </div>
      )}
    </>
  );
}
