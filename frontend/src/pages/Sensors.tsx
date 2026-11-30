import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { Cpu, Pause, Play } from 'lucide-react';
import { api } from '../lib/api';
import { useAsync, usePolling } from '../lib/hooks';
import { useRealtime } from '../lib/realtime';
import { linkLabel, num, sensorLabel, timeMs } from '../lib/format';
import type { SensorType, SequenceResult } from '../lib/types';
import { PipelineDiagram } from '../components/PipelineDiagram';
import { Badge, Card, ErrorBox, Loading, PageHeader, SensorStateBadge, Segmented, cx } from '../components/ui';

const orderBadge: Record<SequenceResult, JSX.Element> = {
  InOrder: <Badge tone="green">sıralı</Badge>,
  Gap: <Badge tone="amber">boşluk</Badge>,
  Late: <Badge tone="blue">geç/sırasız</Badge>,
  Duplicate: <Badge tone="violet">kopya</Badge>,
  TooOld: <Badge tone="red">çok eski</Badge>,
};

export default function Sensors() {
  const { metrics } = useRealtime();
  const info = useAsync(() => api.systemInfo(), []);
  const sensors = usePolling(() => api.sensors(), 1500);
  const [paused, setPaused] = useState(false);
  const packets = usePolling(() => (paused ? Promise.reject(new Error('paused')) : api.packets(40)), 1000, [paused]);
  const [type, setType] = useState<SensorType | 'all'>('all');
  const [q, setQ] = useState('');

  const rows = useMemo(() => (sensors.data ?? []).filter((s) =>
    (type === 'all' || s.type === type) &&
    (!q || `${s.sensorKey} ${s.patientName} ${s.bed}`.toLowerCase().includes(q.toLowerCase()))), [sensors.data, type, q]);

  return (
    <>
      <PageHeader icon={<Cpu size={20} />} title="Sanal Sensör Motoru" />

      <Card title="Veri akış hattı (üretici → tüketici)" className="mb-4">
        <PipelineDiagram m={metrics} partitionCapacity={info.data?.partitionCapacity} />
      </Card>

      <div className="grid gap-4 2xl:grid-cols-[1.5fr_1fr]">
        <Card title={`Sensörler (${rows.length})`}
          actions={
            <div className="flex flex-wrap items-center gap-2">
              <input className="input w-44 py-1.5 text-xs" placeholder="Ara: anahtar, hasta, yatak" value={q} onChange={(e) => setQ(e.target.value)} />
              <Segmented ariaLabel="Tür" value={type} onChange={setType} options={[
                { value: 'all', label: 'Tümü' }, { value: 'Ecg', label: 'EKG' }, { value: 'HeartRate', label: 'Nabız' },
                { value: 'SpO2', label: 'SpO₂' }, { value: 'Temperature', label: 'Isı' }, { value: 'Respiration', label: 'Solunum' },
              ]} />
            </div>}
          bodyClass="p-0 max-h-[640px] overflow-auto">
          <ErrorBox error={sensors.error} />
          {!sensors.data ? <Loading /> : (
            <table className="w-full min-w-[980px] text-xs">
              <thead className="table-head"><tr>
                <th>Sensör</th><th>Hasta</th><th>Hız</th><th className="text-right">Sıra no</th><th className="text-right">Üretilen</th><th className="text-right">Alınan</th>
                <th className="text-right">Eksik</th><th className="text-right">Sırasız</th><th className="text-right">Gecikme</th><th>Bağlantı</th><th>Durum</th>
              </tr></thead>
              <tbody>
                {rows.map((s) => (
                  <tr key={s.sensorId} className="table-row">
                    <td><div className="font-mono text-slate-200">{s.sensorKey}</div><div className="text-[10px] text-slate-500">{sensorLabel[s.type]}{s.loopRunning ? ' · döngü aktif' : ' · döngü durdu'}</div></td>
                    <td><Link to={`/patients/${s.patientId}`} className="text-slate-300 hover:text-teal-300">{s.bed}</Link></td>
                    <td className="font-mono text-slate-400">{s.type === 'Ecg' ? '250 Hz' : `${num(s.rateHz, 1)} Hz`}</td>
                    <td className="text-right font-mono text-slate-300">{num(s.sequence)}</td>
                    <td className="text-right font-mono text-slate-400">{num(s.produced)}</td>
                    <td className="text-right font-mono text-slate-400">{num(s.received)}</td>
                    <td className={cx('text-right font-mono', s.missing > 0 ? 'text-amber-300' : 'text-slate-600')}>{num(s.missing)}</td>
                    <td className={cx('text-right font-mono', s.outOfOrder > 0 ? 'text-sky-300' : 'text-slate-600')}>{num(s.outOfOrder)}</td>
                    <td className={cx('text-right font-mono', s.ewmaLatencyMs > 1000 ? 'text-amber-300' : 'text-slate-300')}>{num(s.ewmaLatencyMs, 1)} ms</td>
                    <td><Badge tone={s.link === 'Connected' ? 'green' : s.link === 'Outage' ? 'amber' : 'red'}>{linkLabel[s.link] ?? s.link}</Badge></td>
                    <td><SensorStateBadge state={s.state} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </Card>

        <Card title="Canlı paket akışı"
          actions={<button className="btn-ghost btn-sm" onClick={() => setPaused((p) => !p)}>{paused ? <><Play size={12} />Sürdür</> : <><Pause size={12} />Duraklat</>}</button>}
          bodyClass="p-0 max-h-[640px] overflow-auto">
          <table className="w-full min-w-[560px] font-mono text-[11px]">
            <thead className="table-head"><tr><th>Sensör</th><th className="text-right">#</th><th>Üretim</th><th>Alınma</th><th className="text-right">Gecikme</th><th>Sıra</th><th>Bölüm</th></tr></thead>
            <tbody>
              {(packets.data ?? []).map((p, i) => (
                <tr key={`${p.sensorKey}-${p.seq}-${i}`} className="table-row">
                  <td className="text-slate-300">{p.sensorKey}<span className="ml-1 text-slate-600">{p.type === 'Ecg' ? `${p.samples} örnek` : num(p.value, p.type === 'Temperature' ? 1 : 0)}</span></td>
                  <td className="text-right text-slate-400">{p.seq}</td>
                  <td className="text-slate-500">{timeMs(p.producedAtMs)}</td>
                  <td className="text-slate-500">{timeMs(p.receivedAtMs)}</td>
                  <td className={cx('text-right', p.latencyMs > 1000 ? 'text-amber-300' : 'text-slate-300')}>{num(p.latencyMs, 1)}</td>
                  <td>{orderBadge[p.order]}{p.gap > 0 && <span className="ml-1 text-amber-300">−{p.gap}</span>}</td>
                  <td className="text-slate-500">P{p.partition}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>
      </div>
    </>
  );
}
