import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { BellRing, Check, RotateCcw, Save } from 'lucide-react';
import { api } from '../lib/api';
import { useAsync, useNow } from '../lib/hooks';
import { useRealtime } from '../lib/realtime';
import { alertLabel, dateTime, duration, num, time } from '../lib/format';
import type { AlertType, Thresholds } from '../lib/types';
import { HBarChart } from '../components/charts';
import { Badge, Card, EmptyState, ErrorBox, Loading, PageHeader, Segmented, SeverityBadge, cx, useToast } from '../components/ui';

const TYPES = Object.keys(alertLabel) as AlertType[];

const FIELDS: { key: keyof Thresholds; label: string; unit: string; step?: number; group: string }[] = [
  { key: 'spO2Warning', label: 'SpO₂ uyarı', unit: '%', group: 'Oksijen' },
  { key: 'spO2Critical', label: 'SpO₂ kritik', unit: '%', group: 'Oksijen' },
  { key: 'heartRateHighWarning', label: 'Nabız üst uyarı', unit: 'bpm', group: 'Nabız' },
  { key: 'heartRateHighCritical', label: 'Nabız üst kritik', unit: 'bpm', group: 'Nabız' },
  { key: 'heartRateLowWarning', label: 'Nabız alt uyarı', unit: 'bpm', group: 'Nabız' },
  { key: 'heartRateLowCritical', label: 'Nabız alt kritik', unit: 'bpm', group: 'Nabız' },
  { key: 'temperatureHigh', label: 'Sıcaklık üst', unit: '°C', step: 0.1, group: 'Sıcaklık / solunum' },
  { key: 'temperatureLow', label: 'Sıcaklık alt', unit: '°C', step: 0.1, group: 'Sıcaklık / solunum' },
  { key: 'respirationHigh', label: 'Solunum üst', unit: '/dk', group: 'Sıcaklık / solunum' },
  { key: 'respirationLow', label: 'Solunum alt', unit: '/dk', group: 'Sıcaklık / solunum' },
  { key: 'sensorTimeoutMs', label: 'Sensör zaman aşımı', unit: 'ms', step: 100, group: 'Teknik' },
  { key: 'latencyWarningMs', label: 'Gecikme eşiği', unit: 'ms', step: 50, group: 'Teknik' },
  { key: 'packetLossWarningPercent', label: 'Paket kaybı eşiği', unit: '%', group: 'Teknik' },
  { key: 'confirmSeconds', label: 'Onay süresi', unit: 'sn', step: 0.5, group: 'Gürültü filtresi' },
  { key: 'resolveSeconds', label: 'Kapanma süresi', unit: 'sn', step: 0.5, group: 'Gürültü filtresi' },
];

export default function Alerts() {
  const { activeAlerts } = useRealtime();
  const toast = useToast();
  const now = useNow(1000);
  const [category, setCategory] = useState<'all' | 'vital' | 'technical'>('all');
  const [type, setType] = useState('');
  const [severity, setSeverity] = useState('');
  const [page, setPage] = useState(1);
  const history = useAsync(() => api.alertHistory({ type, severity, category: category === 'all' ? undefined : category, page, pageSize: 25 }),
    [type, severity, category, page]);
  const stats = useAsync(() => api.alertStats(), []);
  const thr = useAsync(() => api.thresholds(), []);
  const [draft, setDraft] = useState<Thresholds | null>(null);
  const [thrError, setThrError] = useState<Error | null>(null);

  useEffect(() => { if (thr.data) setDraft(thr.data); }, [thr.data]);
  useEffect(() => setPage(1), [type, severity, category]);
  // Yeni uyarı açıldığında/kapandığında geçmiş listesini sessizce yenile
  const reloadHistory = history.reload;
  const reloadStats = stats.reload;
  useEffect(() => {
    const t = window.setTimeout(() => { reloadHistory(true); reloadStats(true); }, 1200);
    return () => window.clearTimeout(t);
  }, [activeAlerts.length, reloadHistory, reloadStats]);

  const active = useMemo(() => activeAlerts.filter((a) => category === 'all' || a.category === category), [activeAlerts, category]);
  const statData = useMemo(() => {
    const m = new Map<string, number>();
    (stats.data ?? []).forEach((s) => m.set(s.type, (m.get(s.type) ?? 0) + s.count));
    return [...m.entries()].map(([t, c]) => ({ label: alertLabel[t as AlertType] ?? t, value: c })).sort((a, b) => b.value - a.value);
  }, [stats.data]);

  const ack = async (id: string) => {
    try {
      await api.ackAlert(id);
      toast('ok', 'Uyarı onaylandı');
    } catch (e) {
      toast('error', (e as Error).message);
    }
  };

  const save = async () => {
    if (!draft) return;
    setThrError(null);
    try {
      const t = await api.saveThresholds(draft);
      thr.setData(t);
      toast('ok', 'Eşikler güncellendi — yeni değerler anında uygulanıyor');
    } catch (e) {
      setThrError(e as Error);
    }
  };

  const reset = async () => {
    const t = await api.resetThresholds();
    thr.setData(t);
    toast('info', 'Eşikler varsayılana döndü');
  };

  const pages = history.data ? Math.max(1, Math.ceil(history.data.total / history.data.pageSize)) : 1;

  return (
    <>
      <PageHeader icon={<BellRing size={20} />} title="Uyarı Motoru"
        />

      <div className="mb-4 grid gap-4 xl:grid-cols-[1.6fr_1fr]">
        <Card title={`Aktif uyarılar (${active.length})`}
          actions={<Segmented ariaLabel="Kategori" value={category} onChange={setCategory} options={[
            { value: 'all', label: 'Tümü' }, { value: 'vital', label: 'Yaşamsal' }, { value: 'technical', label: 'Teknik' },
          ]} />}
          bodyClass="p-0 max-h-[460px] overflow-auto">
          {active.length === 0 ? <EmptyState title="Aktif uyarı yok" icon={<Check size={28} />} /> : (
            <table className="w-full min-w-[720px] text-sm">
              <thead className="table-head"><tr><th>Önem</th><th>Tür</th><th>Hasta</th><th>Mesaj</th><th>Süre</th><th /></tr></thead>
              <tbody>
                {active.map((a) => (
                  <tr key={a.id} className={cx('table-row', a.severity === 'Critical' && !a.acknowledgedAtMs && 'bg-alert-500/[0.05]')}>
                    <td><SeverityBadge severity={a.severity} /></td>
                    <td className="whitespace-nowrap text-slate-200">{alertLabel[a.type]}<div className="text-[10px] text-slate-500">{a.category === 'technical' ? 'teknik' : 'yaşamsal'}</div></td>
                    <td className="whitespace-nowrap"><Link to={`/patients/${a.patientId}`} className="font-mono text-slate-300 hover:text-teal-300">{a.bed}</Link></td>
                    <td className="text-xs text-slate-400">{a.message}</td>
                    <td className="font-mono text-xs text-slate-400">{duration(now - a.raisedAtMs)}</td>
                    <td className="text-right">
                      {a.acknowledgedAtMs ? <Badge tone="green">onaylandı</Badge> : <button className="btn-ghost btn-sm" onClick={() => ack(a.id)}><Check size={12} />Onayla</button>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>

        <Card title="Son 24 saatte uyarı türleri">
          {stats.loading && !stats.data ? <Loading /> : statData.length ? <HBarChart data={statData} height={Math.max(160, statData.length * 30)} /> : <EmptyState title="Kayıt yok" />}
        </Card>
      </div>

      <div className="grid gap-4 xl:grid-cols-[1.6fr_1fr]">
        <Card title="Uyarı geçmişi" subtitle={`${num(history.data?.total)} kayıt ·`}
          actions={
            <div className="flex flex-wrap gap-2">
              <select className="input w-auto py-1.5 text-xs" value={type} onChange={(e) => setType(e.target.value)} aria-label="Tür filtresi">
                <option value="">Tüm türler</option>
                {TYPES.map((t) => <option key={t} value={t}>{alertLabel[t]}</option>)}
              </select>
              <select className="input w-auto py-1.5 text-xs" value={severity} onChange={(e) => setSeverity(e.target.value)} aria-label="Önem filtresi">
                <option value="">Tüm önemler</option><option value="Critical">Kritik</option><option value="Warning">Uyarı</option>
              </select>
            </div>}
          bodyClass="p-0 overflow-x-auto">
          <ErrorBox error={history.error} />
          {history.loading && !history.data ? <Loading /> : (
            <>
              <table className="w-full min-w-[760px] text-sm">
                <thead className="table-head"><tr><th>Açılış</th><th>Önem</th><th>Tür</th><th>Hasta</th><th>Mesaj</th><th>Kapanış</th></tr></thead>
                <tbody>
                  {history.data?.items.map((a) => (
                    <tr key={a.id} className="table-row">
                      <td className="font-mono text-xs text-slate-400">{dateTime(a.raisedAtMs)}</td>
                      <td><SeverityBadge severity={a.severity} /></td>
                      <td className="text-slate-300">{alertLabel[a.type]} {a.isSeed && <Badge tone="violet">örnek</Badge>}</td>
                      <td className="whitespace-nowrap font-mono text-xs text-slate-300">{a.bed}</td>
                      <td className="text-xs text-slate-400">{a.message}</td>
                      <td className="font-mono text-xs text-slate-500">{a.resolvedAtMs ? `${time(a.resolvedAtMs)} (${duration(a.resolvedAtMs - a.raisedAtMs)})` : <span className="text-amber-300">açık</span>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
              <div className="flex items-center justify-between border-t border-ink-700/70 px-4 py-2 text-xs text-slate-400">
                <span>Sayfa {page} / {pages}</span>
                <div className="flex gap-2">
                  <button className="btn-ghost btn-sm" disabled={page <= 1} onClick={() => setPage(page - 1)}>Önceki</button>
                  <button className="btn-ghost btn-sm" disabled={page >= pages} onClick={() => setPage(page + 1)}>Sonraki</button>
                </div>
              </div>
            </>
          )}
        </Card>

        <Card title="Eğitim eşikleri"
          actions={<div className="flex gap-2">
            <button className="btn-ghost btn-sm" onClick={reset}><RotateCcw size={12} />Varsayılan</button>
            <button className="btn-primary btn-sm" onClick={save} disabled={!draft}><Save size={12} />Kaydet</button>
          </div>}>
          {!draft ? <Loading /> : (
            <div className="space-y-4">
              {[...new Set(FIELDS.map((f) => f.group))].map((g) => (
                <div key={g}>
                  <div className="label mb-2">{g}</div>
                  <div className="grid grid-cols-2 gap-2">
                    {FIELDS.filter((f) => f.group === g).map((f) => (
                      <label key={f.key} className="block">
                        <span className="text-[11px] text-slate-400">{f.label} ({f.unit})</span>
                        <input type="number" step={f.step ?? 1} className="input mt-0.5 py-1.5 font-mono" value={draft[f.key]}
                          onChange={(e) => setDraft({ ...draft, [f.key]: Number(e.target.value) })} />
                      </label>
                    ))}
                  </div>
                </div>
              ))}
              <ErrorBox error={thrError} />
            </div>
          )}
        </Card>
      </div>
    </>
  );
}
