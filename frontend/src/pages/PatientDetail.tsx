import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { ArrowLeft, HeartPulse, History, LogOut, Plus, Trash2, Unplug, Wifi } from 'lucide-react';
import { api } from '../lib/api';
import { useAsync } from '../lib/hooks';
import { useRealtime } from '../lib/realtime';
import { alertLabel, num, sensorLabel, ago, time, scenarioLabel, sensorUnit } from '../lib/format';
import type { AlertType, Scenario, SensorType, Severity } from '../lib/types';
import { EcgCanvas } from '../components/EcgCanvas';
import { VitalTile } from '../components/VitalTile';
import { Badge, Card, EmptyState, ErrorBox, Loading, SensorStateBadge, SeverityBadge, Toggle, cx, useToast } from '../components/ui';

const SCENARIOS: Scenario[] = ['Normal', 'Tachycardia', 'Bradycardia', 'Hypoxemia', 'Fever', 'Arrhythmia'];
const ALL_SENSORS: SensorType[] = ['Ecg', 'HeartRate', 'SpO2', 'Temperature', 'Respiration'];

const alarmFor = (alerts: { type: AlertType; severity: Severity }[], types: AlertType[]) => {
  const hit = alerts.filter((a) => types.includes(a.type));
  if (!hit.length) return null;
  return hit.some((a) => a.severity === 'Critical') ? 'Critical' as const : 'Warning' as const;
};

export default function PatientDetail() {
  const id = Number(useParams().id);
  const navigate = useNavigate();
  const toast = useToast();
  const { vitals, activeAlerts, trend, watchPatient, rosterRevision } = useRealtime();
  const { data: patient, error, loading, reload } = useAsync(() => api.patient(id), [id]);
  const history = useAsync(() => api.alertHistory({ patientId: id, pageSize: 12 }), [id]);
  const [busy, setBusy] = useState(false);
  const [gain, setGain] = useState(1);

  useEffect(() => watchPatient(id), [id, watchPatient]);
  useEffect(() => {
    if (rosterRevision) reload(true);
  }, [rosterRevision, reload]);

  const live = vitals[id];
  const alerts = useMemo(() => activeAlerts.filter((a) => a.patientId === id), [activeAlerts, id]);
  const points = trend(id).slice(-240);

  const run = async (fn: () => Promise<unknown>, ok: string) => {
    setBusy(true);
    try {
      await fn();
      toast('ok', ok);
      await reload(true);
    } catch (e) {
      toast('error', (e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  if (loading && !patient) return <Loading />;
  if (error || !patient) return <ErrorBox error={error ?? new Error('Hasta bulunamadı')} />;

  const missing = ALL_SENSORS.filter((t) => !patient.sensors.some((s) => s.type === t));
  const sensorLive = new Map(live?.sensors.map((s) => [s.id, s]) ?? []);
  const allDisconnected = live?.sensors.length ? live.sensors.every((s) => s.state === 'offline' || s.state === 'disabled') : false;
  const discharged = !patient.live && !live;

  return (
    <>
      <div className="mb-5 flex flex-wrap items-start justify-between gap-4">
        <div>
          <Link to="/" className="mb-2 inline-flex items-center gap-1 text-xs text-slate-500 hover:text-teal-300"><ArrowLeft size={13} />Komuta merkezi</Link>
          <div className="flex flex-wrap items-center gap-3">
            <h1 className="text-xl font-semibold text-slate-100">{patient.name}</h1>
            <span className="rounded-md border border-ink-500 bg-ink-800 px-2 py-0.5 font-mono text-sm text-slate-200">{patient.bed}</span>
            {discharged && <Badge tone="slate">Taburcu</Badge>}
          </div>
          <div className="mt-1 text-sm text-slate-400">{patient.code} · {patient.ward} · {patient.age} yaş · {patient.scenarioLabel}</div>
        </div>
        {!discharged && (
          <div className="flex flex-wrap items-center gap-2">
            <label className="flex items-center gap-2 text-xs text-slate-400">
              Senaryo
              <select className="input w-auto py-1.5" value={patient.scenario} disabled={busy}
                onChange={(e) => run(() => api.setScenario(id, e.target.value as Scenario), 'Senaryo güncellendi — değerler kademeli olarak yeni hedefe yönelecek')}>
                {SCENARIOS.map((s) => <option key={s} value={s}>{scenarioLabel[s]}</option>)}
              </select>
            </label>
            <button className="btn-ghost btn-sm" disabled={busy} onClick={() => run(() => api.setPatientLinks(id, !allDisconnected),
              allDisconnected ? 'Bağlantılar geri getirildi' : 'Hastanın tüm sensör bağlantıları koparıldı')}>
              {allDisconnected ? <><Wifi size={14} />Bağlantıyı geri getir</> : <><Unplug size={14} />Bağlantıyı kopar</>}
            </button>
            <Link to={`/history?patient=${id}`} className="btn-ghost btn-sm"><History size={14} />Geçmiş</Link>
            <button className="btn-danger btn-sm" disabled={busy} onClick={() => {
              if (confirm(`${patient.name} taburcu edilsin mi? Sensör döngüleri durdurulur, geçmiş veri korunur.`))
                run(() => api.dischargePatient(id), 'Hasta taburcu edildi').then(() => navigate('/patients'));
            }}><LogOut size={14} />Taburcu</button>
          </div>
        )}
      </div>

      {!discharged && (
        <>
          <Card className="mb-4" bodyClass="p-3"
            title={<span className="flex items-center gap-2"><HeartPulse size={15} className="text-emerald-400" />EKG — Derivasyon II (simüle, 250 Hz)</span>}
           
            actions={
              <div className="flex items-center gap-3 text-xs text-slate-400">
                <span>EKG nabız: <span className="font-mono text-emerald-300">{num(live?.ecgHr)}</span> bpm</span>
                <select className="input w-auto py-1 text-xs" value={gain} onChange={(e) => setGain(Number(e.target.value))} aria-label="Kazanç">
                  <option value={0.5}>×0.5</option><option value={1}>×1</option><option value={1.5}>×1.5</option><option value={2}>×2</option>
                </select>
              </div>}>
            {patient.sensors.some((s) => s.type === 'Ecg') ? (
              <EcgCanvas patientId={id} kind="detail" seconds={6} height={200} gain={gain} showGrid />
            ) : <EmptyState title="Bu hastada EKG sensörü yok" />}
          </Card>

          <div className="mb-4 grid grid-cols-2 gap-3 xl:grid-cols-4">
            <VitalTile label="Nabız" value={num(live?.hr)} unit="bpm" color="var(--vital-hr)" trend={points as never} trendKey="hr"
              alarm={alarmFor(alerts, ['Tachycardia', 'Bradycardia'])} sub={`EKG'den hesaplanan: ${num(live?.ecgHr)} bpm`} />
            <VitalTile label="SpO₂" value={num(live?.spO2)} unit="%" color="var(--vital-spo2)" trend={points as never} trendKey="spO2"
              alarm={alarmFor(alerts, ['LowSpO2'])} sub="pulse oksimetre (sanal)" />
            <VitalTile label="Solunum" value={num(live?.rr)} unit="/dk" color="var(--vital-rr)" trend={points as never} trendKey="rr"
              alarm={alarmFor(alerts, ['Tachypnea', 'Bradypnea'])} sub="empedans pnömografi (sanal)" />
            <VitalTile label="Sıcaklık" value={num(live?.temp, 1)} unit="°C" color="var(--vital-temp)" trend={points as never} trendKey="temp"
              alarm={alarmFor(alerts, ['Fever', 'Hypothermia'])} sub="5 sn'de bir ölçüm" />
          </div>
        </>
      )}

      <div className="grid gap-4 xl:grid-cols-[1.4fr_1fr]">
        <Card title="Sensörler"
          actions={!discharged && missing.length > 0 && (
            <div className="flex flex-wrap gap-1">
              {missing.map((t) => (
                <button key={t} className="btn-ghost btn-sm" disabled={busy} onClick={() => run(() => api.addSensor(id, t), `${sensorLabel[t]} sensörü eklendi`)}>
                  <Plus size={12} />{sensorLabel[t]}
                </button>
              ))}
            </div>
          )} bodyClass="p-0 overflow-x-auto">
          <table className="w-full text-sm">
            <thead className="table-head"><tr><th>Sensör</th><th>Tür</th><th>Periyot</th><th>Durum</th><th>Gecikme</th><th>Son veri</th><th className="text-right">Açık</th><th /></tr></thead>
            <tbody>
              {patient.sensors.map((s) => {
                const l = sensorLive.get(s.id);
                return (
                  <tr key={s.id} className="table-row">
                    <td className="font-mono text-xs text-slate-300">{s.key}</td>
                    <td>{sensorLabel[s.type]} <span className="text-xs text-slate-500">({sensorUnit[s.type]})</span></td>
                    <td className="font-mono text-xs text-slate-400">{s.type === 'Ecg' ? '250 Hz / 40 ms' : `${s.intervalMs} ms`}</td>
                    <td>{l ? <SensorStateBadge state={l.state} /> : <Badge>—</Badge>}</td>
                    <td className={cx('font-mono text-xs', (l?.latencyMs ?? 0) > 1000 ? 'text-amber-300' : 'text-slate-400')}>{l ? `${num(l.latencyMs, 1)} ms` : '—'}</td>
                    <td className="text-xs text-slate-500">{ago(l?.lastSeenMs)}</td>
                    <td className="text-right">
                      <Toggle checked={s.enabled} disabled={busy || discharged} label={`${s.key} aç/kapat`}
                        onChange={(v) => run(() => api.setSensorEnabled(id, s.id, v), v ? 'Sensör açıldı' : 'Sensör kapatıldı (izleme dışı, uyarı üretmez)')} />
                    </td>
                    <td className="text-right">
                      {!discharged && (
                        <button className="text-slate-500 hover:text-alert-400" title="Sensörü kaldır" disabled={busy}
                          onClick={() => confirm(`${s.key} kaldırılsın mı?`) && run(() => api.removeSensor(id, s.id), 'Sensör kaldırıldı')}>
                          <Trash2 size={14} />
                        </button>
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </Card>

        <Card title="Uyarılar" bodyClass="p-0">
          {alerts.length > 0 && (
            <ul className="divide-y divide-ink-700/60 border-b border-ink-700/60">
              {alerts.map((a) => (
                <li key={a.id} className="flex items-start justify-between gap-2 px-4 py-2.5">
                  <div>
                    <div className="flex items-center gap-2"><SeverityBadge severity={a.severity} /><span className="text-sm text-slate-200">{alertLabel[a.type]}</span></div>
                    <div className="mt-0.5 text-xs text-slate-400">{a.message}</div>
                  </div>
                  <div className="text-right text-[11px] text-slate-500">
                    <div>{time(a.raisedAtMs)}</div>
                    {a.acknowledgedAtMs ? <div className="text-emerald-400">onaylandı</div> : (
                      <button className="text-teal-300 hover:underline" onClick={() => run(() => api.ackAlert(a.id), 'Uyarı onaylandı')}>Onayla</button>
                    )}
                  </div>
                </li>
              ))}
            </ul>
          )}
          <div className="px-4 pb-1 pt-3 label">Geçmiş</div>
          {history.data?.items.length ? (
            <ul className="divide-y divide-ink-700/40">
              {history.data.items.map((a) => (
                <li key={a.id} className="flex items-center justify-between gap-2 px-4 py-2 text-xs">
                  <span className="flex items-center gap-2"><SeverityBadge severity={a.severity} /><span className="text-slate-300">{alertLabel[a.type]}</span>{a.isSeed && <Badge tone="violet">örnek</Badge>}</span>
                  <span className="font-mono text-slate-500">{time(a.raisedAtMs)}{a.resolvedAtMs ? ` → ${time(a.resolvedAtMs)}` : ' (açık)'}</span>
                </li>
              ))}
            </ul>
          ) : <EmptyState title="Geçmiş uyarı yok" />}
        </Card>
      </div>
    </>
  );
}
