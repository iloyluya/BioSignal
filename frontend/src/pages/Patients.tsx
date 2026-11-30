import { useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { LogOut, Plus, Users } from 'lucide-react';
import { api } from '../lib/api';
import { useRealtime } from '../lib/realtime';
import { usePatients } from '../lib/usePatients';
import { num, scenarioLabel, sensorLabel } from '../lib/format';
import type { Scenario, SensorType } from '../lib/types';
import { Badge, Card, ErrorBox, Loading, PageHeader, cx, useToast } from '../components/ui';

const SCENARIOS: Scenario[] = ['Normal', 'Tachycardia', 'Bradycardia', 'Hypoxemia', 'Fever', 'Arrhythmia'];
const SENSORS: SensorType[] = ['Ecg', 'HeartRate', 'SpO2', 'Temperature', 'Respiration'];

const statusBadge = (s?: string) =>
  s === 'critical' ? <Badge tone="red">Kritik</Badge> : s === 'warning' ? <Badge tone="amber">Uyarı</Badge>
    : s === 'offline' ? <Badge tone="slate">Kopuk</Badge> : <Badge tone="green">Stabil</Badge>;

export default function Patients() {
  const { data: patients, error, loading, reload } = usePatients();
  const { vitals, metrics } = useRealtime();
  const toast = useToast();
  const [fleetBusy, setFleetBusy] = useState<number | null>(null);
  const [form, setForm] = useState({ name: '', bed: '', ward: '', age: '', scenario: 'Normal' as Scenario, sensors: [...SENSORS] });
  const [saving, setSaving] = useState(false);
  const [formError, setFormError] = useState<Error | null>(null);

  const setFleet = async (size: number) => {
    setFleetBusy(size);
    try {
      const r = await api.fleet(size);
      toast('ok', `Filo boyutu ${r.after}: ${r.added} hasta eklendi, ${r.removed} hasta taburcu edildi`);
      reload(true);
    } catch (e) {
      toast('error', (e as Error).message);
    } finally {
      setFleetBusy(null);
    }
  };

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setSaving(true);
    setFormError(null);
    try {
      const p = await api.createPatient({
        name: form.name || undefined, bed: form.bed || undefined, ward: form.ward || undefined,
        age: form.age ? Number(form.age) : undefined, scenario: form.scenario, sensors: form.sensors,
      });
      toast('ok', `${p.name} (${p.bed}) eklendi — ${p.sensors.length} sensör döngüsü başlatıldı`);
      setForm({ ...form, name: '', bed: '', age: '' });
      reload(true);
    } catch (err) {
      setFormError(err as Error);
    } finally {
      setSaving(false);
    }
  };

  const discharge = async (id: number, name: string) => {
    if (!confirm(`${name} taburcu edilsin mi?`)) return;
    try {
      await api.dischargePatient(id);
      toast('ok', `${name} taburcu edildi`);
      reload(true);
    } catch (e) {
      toast('error', (e as Error).message);
    }
  };

  const count = patients?.length ?? 0;

  return (
    <>
      <PageHeader icon={<Users size={20} />} title="Çoklu Hasta İzleme"
        />

      <div className="mb-4 grid gap-4 lg:grid-cols-[1fr_1fr]">
        <Card title="Filo modu — eşzamanlı izleme">
          <div className="grid grid-cols-3 gap-3">
            {[10, 25, 50].map((n) => (
              <button key={n} disabled={fleetBusy !== null} onClick={() => setFleet(n)}
                className={cx('rounded-xl border px-4 py-4 text-left transition',
                  count === n ? 'border-emerald-500/60 bg-emerald-500/10' : 'border-ink-600 bg-ink-900 hover:border-teal-500/40')}>
                <div className="font-mono text-3xl font-semibold text-slate-100">{fleetBusy === n ? '…' : n}</div>
                <div className="text-xs text-slate-400">hasta · {n * 5} sensör</div>
                <div className="mt-1 text-[11px] text-slate-500">≈ {num(n * 27.7)} paket/sn</div>
              </button>
            ))}
          </div>
          <div className="mt-3 flex flex-wrap items-center gap-x-4 gap-y-1 text-xs text-slate-400">
            <span>Şu an: <b className="text-slate-200">{count}</b> hasta</span>
            <span>Çevrimiçi sensör: <b className="text-slate-200">{num(metrics?.onlineSensors)}/{num(metrics?.activeSensors)}</b></span>
            <span>İşlenen: <b className="text-slate-200">{num(metrics?.processedPerSec)}</b> paket/sn</span>
            <button className="text-teal-300 hover:underline" disabled={fleetBusy !== null} onClick={() => setFleet(8)}>Başlangıca dön (8)</button>
          </div>
        </Card>

        <Card title="Yeni sanal hasta">
          <form onSubmit={submit} className="grid gap-3 sm:grid-cols-2">
            <input className="input" placeholder="Ad (örn. Sanal Hasta 61)" maxLength={60} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} />
            <div className="grid grid-cols-2 gap-2">
              <input className="input" placeholder="Yatak" maxLength={12} value={form.bed} onChange={(e) => setForm({ ...form, bed: e.target.value })} />
              <input className="input" placeholder="Yaş" type="number" min={0} max={120} value={form.age} onChange={(e) => setForm({ ...form, age: e.target.value })} />
            </div>
            <select className="input" value={form.scenario} onChange={(e) => setForm({ ...form, scenario: e.target.value as Scenario })} aria-label="Senaryo">
              {SCENARIOS.map((s) => <option key={s} value={s}>{scenarioLabel[s]}</option>)}
            </select>
            <input className="input" placeholder="Servis (örn. Yoğun Bakım A)" maxLength={40} value={form.ward} onChange={(e) => setForm({ ...form, ward: e.target.value })} />
            <div className="sm:col-span-2">
              <div className="label mb-1.5">Atanacak sensörler</div>
              <div className="flex flex-wrap gap-2">
                {SENSORS.map((s) => {
                  const on = form.sensors.includes(s);
                  return (
                    <button type="button" key={s} aria-pressed={on}
                      onClick={() => setForm({ ...form, sensors: on ? form.sensors.filter((x) => x !== s) : [...form.sensors, s] })}
                      className={cx('rounded-lg border px-3 py-1.5 text-xs font-medium transition', on ? 'border-teal-400/60 bg-teal-400/10 text-teal-200' : 'border-ink-600 text-slate-500')}>
                      {on ? '✓ ' : ''}{sensorLabel[s]}
                    </button>
                  );
                })}
              </div>
            </div>
            <div className="sm:col-span-2"><ErrorBox error={formError} /></div>
            <div className="flex items-center justify-between sm:col-span-2">
              <button className="btn-primary" disabled={saving || form.sensors.length === 0}><Plus size={15} />Hasta ekle</button>
            </div>
          </form>
        </Card>
      </div>

      <ErrorBox error={error} />
      <Card title={`Aktif hastalar (${count})`} bodyClass="p-0 overflow-x-auto">
        {loading && !patients ? <Loading /> : (
          <table className="w-full min-w-[860px] text-sm">
            <thead className="table-head"><tr><th>Yatak</th><th>Hasta</th><th>Servis</th><th>Senaryo</th><th>Sensörler</th><th>Nabız</th><th>SpO₂</th><th>Durum</th><th /></tr></thead>
            <tbody>
              {patients?.map((p) => {
                const v = vitals[p.id];
                return (
                  <tr key={p.id} className="table-row">
                    <td className="font-mono text-slate-200">{p.bed}</td>
                    <td><Link to={`/patients/${p.id}`} className="text-slate-200 hover:text-teal-300">{p.name}</Link><div className="text-[11px] text-slate-500">{p.code} · {p.age} yaş</div></td>
                    <td className="text-slate-400">{p.ward}</td>
                    <td className="text-slate-300">{scenarioLabel[p.scenario]}</td>
                    <td><div className="flex flex-wrap gap-1">{p.sensors.map((s) => <Badge key={s.id} tone={s.enabled ? 'teal' : 'slate'}>{sensorLabel[s.type]}</Badge>)}</div></td>
                    <td className="font-mono" style={{ color: 'var(--vital-hr)' }}>{num(v?.hr)}</td>
                    <td className="font-mono" style={{ color: 'var(--vital-spo2)' }}>{num(v?.spO2)}</td>
                    <td>{statusBadge(v?.status)}</td>
                    <td className="text-right"><button className="btn-ghost btn-sm" onClick={() => discharge(p.id, p.name)}><LogOut size={13} />Taburcu</button></td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        )}
      </Card>
    </>
  );
}
