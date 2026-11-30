import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { Activity, BellRing, Cpu, LayoutGrid, OctagonAlert, Timer, Users } from 'lucide-react';
import { useRealtime } from '../lib/realtime';
import { usePatients } from '../lib/usePatients';
import { api } from '../lib/api';
import { alertLabel, num, time } from '../lib/format';
import type { AlertEvent, Patient, PatientStatus } from '../lib/types';
import { MonitorCard } from '../components/MonitorCard';
import { Card, EmptyState, ErrorBox, Loading, PageHeader, Segmented, SeverityBadge, StatCard, cx, useToast } from '../components/ui';

type Filter = 'all' | 'alerting' | 'critical' | 'offline';
const statusRank: Record<PatientStatus, number> = { critical: 0, warning: 1, offline: 2, ok: 3 };

export default function CommandCenter() {
  const { vitals, metrics, activeAlerts, alertFeed } = useRealtime();
  const { data: patients, error, loading, reload } = usePatients();
  const [filter, setFilter] = useState<Filter>('all');
  const [sort, setSort] = useState<'bed' | 'severity'>('bed');
  const [busy, setBusy] = useState<number | null>(null);
  const toast = useToast();

  const list = useMemo(() => {
    let l: Patient[] = patients ?? [];
    l = l.filter((p) => {
      const s = vitals[p.id]?.status ?? 'ok';
      if (filter === 'alerting') return s === 'warning' || s === 'critical';
      if (filter === 'critical') return s === 'critical';
      if (filter === 'offline') return s === 'offline';
      return true;
    });
    if (sort === 'severity') l = [...l].sort((a, b) => statusRank[vitals[a.id]?.status ?? 'ok'] - statusRank[vitals[b.id]?.status ?? 'ok'] || a.id - b.id);
    return l;
  }, [patients, vitals, filter, sort]);

  const count = patients?.length ?? 0;
  const compact = count > 16;
  const critical = activeAlerts.filter((a) => a.severity === 'Critical').length;

  const setFleet = async (size: number) => {
    setBusy(size);
    try {
      const r = await api.fleet(size);
      toast('ok', `Filo ${r.before} → ${r.after} hasta (${r.added} eklendi, ${r.removed} taburcu)`);
      await reload(true);
    } catch (e) {
      toast('error', (e as Error).message);
    } finally {
      setBusy(null);
    }
  };

  return (
    <>
      <PageHeader
        icon={<LayoutGrid size={20} />}
        title="Hastane Komuta Merkezi"
       
        actions={
          <div className="flex items-center gap-2">
            <span className="text-xs text-slate-500">Eşzamanlı izleme:</span>
            {[8, 10, 25, 50].map((n) => (
              <button key={n} disabled={busy !== null} onClick={() => setFleet(n)}
                className={cx('btn-ghost btn-sm', count === n && 'border-emerald-500/50 text-emerald-300')}>
                {busy === n ? '…' : n} hasta
              </button>
            ))}
          </div>
        }
      />

      <div className="mb-5 grid grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-6">
        <StatCard label="Aktif hasta" value={num(metrics?.activePatients ?? count)} icon={<Users size={17} />} accent="green" />
        <StatCard label="Sensör" value={<>{num(metrics?.onlineSensors)}<span className="text-base text-slate-500">/{num(metrics?.activeSensors)}</span></>}
          icon={<Cpu size={17} />} accent="teal" hint="çevrimiçi / toplam" />
        <StatCard label="Kritik uyarı" value={critical} icon={<OctagonAlert size={17} />} accent={critical ? 'red' : 'teal'} hint={`${activeAlerts.length - critical} uyarı seviyesinde`} />
        <StatCard label="Mesaj / sn" value={num(metrics?.processedPerSec)} icon={<Activity size={17} />} accent="blue" hint={`üretilen ${num(metrics?.producedPerSec)}`} />
        <StatCard label="Ort. gecikme" value={<>{num(metrics?.avgLatencyMs, (metrics?.avgLatencyMs ?? 0) >= 100 ? 0 : 1)}<span className="text-base text-slate-500"> ms</span></>}
          icon={<Timer size={17} />} accent={(metrics?.avgLatencyMs ?? 0) > 1000 ? 'amber' : 'violet'} hint={`p95 ${num(metrics?.p95LatencyMs, 1)} ms`} />
        <StatCard label="Kuyruk" value={num(metrics?.queueLength)} icon={<BellRing size={17} />} accent={(metrics?.droppedPerSec ?? 0) > 0 ? 'red' : 'teal'}
          hint={`düşen ${num(metrics?.totalDropped)} paket`} />
      </div>

      <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
        <div className="flex flex-wrap items-center gap-2">
          <Segmented ariaLabel="Filtre" value={filter} onChange={setFilter} options={[
            { value: 'all', label: `Tümü (${count})` },
            { value: 'alerting', label: 'Uyarıda' },
            { value: 'critical', label: 'Kritik' },
            { value: 'offline', label: 'Kopuk' },
          ]} />
          <Segmented ariaLabel="Sıralama" value={sort} onChange={setSort} options={[
            { value: 'bed', label: 'Yatak' },
            { value: 'severity', label: 'Önem' },
          ]} />
        </div>
      </div>

      <ErrorBox error={error} />
      <div className="grid gap-5 2xl:grid-cols-[1fr_340px]">
        <div>
          {loading && !patients ? <Loading /> : list.length === 0 ? (
            <Card><EmptyState title="Bu filtreye uyan hasta yok" /></Card>
          ) : (
            <div className={cx('grid gap-3', compact
              ? 'grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 2xl:grid-cols-4 min-[1900px]:grid-cols-5'
              : 'grid-cols-1 md:grid-cols-2 xl:grid-cols-3 min-[1900px]:grid-cols-4')}>
              {list.map((p) => <MonitorCard key={p.id} patient={p} live={vitals[p.id]} compact={compact} />)}
            </div>
          )}
        </div>
        <AlertFeed events={alertFeed} />
      </div>
    </>
  );
}

function AlertFeed({ events }: { events: AlertEvent[] }) {
  return (
    <Card title="Canlı uyarı akışı" className="h-fit 2xl:sticky 2xl:top-20"
      actions={<Link to="/alerts" className="text-xs text-teal-300 hover:underline">Tümü</Link>} bodyClass="p-0">
      {events.length === 0 ? (
        <EmptyState title="Henüz olay yok" />
      ) : (
        <ul className="max-h-[70vh] divide-y divide-ink-700/60 overflow-y-auto">
          {events.map((e, i) => (
            <li key={`${e.alert.id}-${e.kind}-${i}`} className={cx('px-4 py-2.5 animate-fade-in', e.kind === 'Resolved' && 'opacity-60')}>
              <div className="flex items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  {e.kind === 'Resolved' ? <span className="text-[11px] font-medium text-emerald-300">✓ Kapandı</span> : <SeverityBadge severity={e.alert.severity} />}
                  <span className="text-xs font-medium text-slate-200">{alertLabel[e.alert.type]}</span>
                </div>
                <span className="font-mono text-[10px] text-slate-500">{time(e.kind === 'Resolved' ? e.alert.resolvedAtMs : e.alert.raisedAtMs)}</span>
              </div>
              <div className="mt-1 text-xs text-slate-400">
                <Link to={`/patients/${e.alert.patientId}`} className="font-mono text-slate-300 hover:text-teal-300">{e.alert.bed}</Link> · {e.alert.message}
              </div>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
