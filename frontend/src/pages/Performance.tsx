import { useEffect, useState } from 'react';
import { Activity, Cpu, Gauge, Layers, MemoryStick, PackageX, Timer } from 'lucide-react';
import { api } from '../lib/api';
import { useAsync } from '../lib/hooks';
import { useRealtime } from '../lib/realtime';
import { num } from '../lib/format';
import { LiveChart, SERIES } from '../components/charts';
import { PipelineDiagram } from '../components/PipelineDiagram';
import { Card, PageHeader, Segmented, StatCard, cx, useToast } from '../components/ui';

const LOADS = [0, 500, 1500, 3000, 5000];

export default function Performance() {
  const { metrics: m, metricsHistory } = useRealtime();
  const info = useAsync(() => api.systemInfo(), []);
  const toast = useToast();
  const [load, setLoad] = useState(0);
  const [windowSec, setWindowSec] = useState(120);

  useEffect(() => { if (m) setLoad(m.processingLoadUs); }, [m?.processingLoadUs]); // eslint-disable-line react-hooks/exhaustive-deps

  const applyLoad = async (us: number) => {
    try {
      await api.setProcessingLoad(us);
      setLoad(us);
      toast(us ? 'info' : 'ok', us ? `Paket başına ${us} µs yapay CPU işi — kuyrukları izle` : 'Yapay yük kaldırıldı');
    } catch (e) {
      toast('error', (e as Error).message);
    }
  };

  const data = metricsHistory.slice(-windowSec);
  const capacityPerSec = load > 0 && info.data ? (info.data.partitions * 1_000_000) / load : null;

  return (
    <>
      <PageHeader icon={<Gauge size={20} />} title="Performans Monitörü"
       
        actions={<Segmented ariaLabel="Pencere" value={windowSec} onChange={setWindowSec} options={[{ value: 60, label: '1 dk' }, { value: 120, label: '2 dk' }, { value: 300, label: '5 dk' }]} />} />

      <div className="mb-4 grid grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-6">
        <StatCard label="Sensör" value={<>{num(m?.onlineSensors)}<span className="text-base text-slate-500">/{num(m?.activeSensors)}</span></>} hint={`${num(m?.activePatients)} hasta`} icon={<Cpu size={17} />} accent="green" />
        <StatCard label="Mesaj / sn" value={num(m?.processedPerSec)} hint={`üretilen ${num(m?.producedPerSec)} · yayın ${num(m?.broadcastPerSec)}`} icon={<Activity size={17} />} accent="blue" />
        <StatCard label="Kuyruk" value={num(m?.queueLength)} hint={`alım ${num(m?.ingestQueue)} · bölüm ${num(m?.partitionQueue)}`} icon={<Layers size={17} />}
          accent={(m?.queueLength ?? 0) > 1000 ? 'red' : (m?.queueLength ?? 0) > 100 ? 'amber' : 'teal'} />
        <StatCard label="İşleme gecikmesi" value={<>{num(m?.avgPipelineMs, (m?.avgPipelineMs ?? 0) >= 100 ? 0 : 2)}<span className="text-base text-slate-500"> ms</span></>}
          hint={`ort. · p95 ${num(m?.p95PipelineMs, 2)} ms`} icon={<Timer size={17} />} accent="violet" />
        <StatCard label="Düşen paket" value={num(m?.totalDropped)} hint={`${num(m?.droppedPerSec)}/sn · kalıcı kuyruk ${num(m?.totalPersistDropped)}`} icon={<PackageX size={17} />}
          accent={(m?.totalDropped ?? 0) > 0 ? 'red' : 'teal'} />
        <StatCard label="GC yığını" value={<>{num(m?.heapMb, 0)}<span className="text-base text-slate-500"> MB</span></>}
          hint={`çalışma kümesi ${num(m?.workingSetMb, 0)} MB`} icon={<MemoryStick size={17} />} accent="amber" />
      </div>

      <Card title="Geri basınç deneyi — yapay işleme yükü" className="mb-4"
       
        actions={<div className="flex flex-wrap gap-1.5">
          {LOADS.map((us) => (
            <button key={us} onClick={() => applyLoad(us)} className={cx('btn-ghost btn-sm', load === us && 'border-teal-400/60 text-teal-200')}>
              {us === 0 ? 'Kapalı' : `${us} µs`}
            </button>
          ))}
        </div>}>
        <div className="mb-3 flex flex-wrap gap-x-6 gap-y-1 text-xs text-slate-400">
          <span>Bölüm (tüketici) sayısı: <b className="text-slate-200">{info.data?.partitions ?? '…'}</b></span>
          <span>Teorik tüketici kapasitesi: <b className="text-slate-200">{capacityPerSec ? `${num(capacityPerSec)} pkt/sn` : 'sınırsız (yük yok)'}</b></span>
          <span>Üretim: <b className="text-slate-200">{num(m?.producedPerSec)} pkt/sn</b></span>
          {capacityPerSec && m && capacityPerSec < m.producedPerSec && <span className="text-alert-400">Kapasite üretimin altında → kuyruk büyür, paket düşer</span>}
        </div>
        <PipelineDiagram m={m} partitionCapacity={info.data?.partitionCapacity} />
      </Card>

      <div className="grid gap-4 xl:grid-cols-2">
        <Card title="Akış hızı" subtitle="Paket / sn">
          <LiveChart data={data} unit="pkt/sn" series={[
            { key: 'producedPerSec', label: 'Üretilen', color: SERIES[0] },
            { key: 'processedPerSec', label: 'İşlenen', color: SERIES[2] },
            { key: 'persistedPerSec', label: 'Veritabanına yazılan', color: SERIES[3] },
          ]} />
        </Card>
        <Card title="Kuyruk uzunlukları">
          <LiveChart data={data} unit="adet" series={[
            { key: 'ingestQueue', label: 'Alım kanalı', color: SERIES[0] },
            { key: 'partitionQueue', label: 'Bölüm kanalları', color: SERIES[1] },
            { key: 'persistQueue', label: 'Kalıcı yazma', color: SERIES[3] },
            { key: 'networkInFlight', label: 'Ağda uçuşta', color: SERIES[6] },
          ]} />
        </Card>
        <Card title="Uçtan uca gecikme">
          <LiveChart data={data} unit="ms" digits={1} series={[
            { key: 'avgLatencyMs', label: 'Ortalama', color: SERIES[0] },
            { key: 'p95LatencyMs', label: 'p95', color: SERIES[1] },
            { key: 'p99LatencyMs', label: 'p99', color: SERIES[4] },
          ]} />
        </Card>
        <Card title="İşleme gecikmesi">
          <LiveChart data={data} unit="ms" digits={2} series={[
            { key: 'avgPipelineMs', label: 'Ortalama', color: SERIES[2] },
            { key: 'p95PipelineMs', label: 'p95', color: SERIES[1] },
          ]} />
        </Card>
        <Card title="Kayıp ve düşme" subtitle="Paket / sn">
          <LiveChart data={data} unit="pkt/sn" series={[
            { key: 'droppedPerSec', label: 'Kanal taşması', color: SERIES[7] },
            { key: 'networkLostPerSec', label: 'Ağ kaybı', color: SERIES[1] },
            { key: 'gapPerSec', label: 'Tespit edilen boşluk', color: SERIES[3] },
          ]} />
        </Card>
        <Card title="Süreç kaynakları">
          <LiveChart data={data} unit="%" digits={1} series={[{ key: 'cpuPercent', label: 'CPU', color: SERIES[0] }]} />
        </Card>
        <Card title="Yönetilen bellek" subtitle="MB">
          <LiveChart data={data} unit="MB" digits={1} series={[
            { key: 'heapMb', label: 'GC yığını', color: SERIES[2] },
            { key: 'workingSetMb', label: 'Çalışma kümesi', color: SERIES[6] },
          ]} />
        </Card>
        <Card title="Çalışma zamanı sayaçları">
          {m && (
            <dl className="grid grid-cols-2 gap-x-6 gap-y-2 text-sm sm:grid-cols-3">
              {[
                ['İş parçacığı havuzu', num(m.threadPoolThreads)],
                ['Bekleyen iş öğesi', num(m.pendingWorkItems)],
                ['Kilit çekişmesi / sn', num(m.lockContentions)],
                ['Ayırma hızı', `${num(m.allocatedMbPerSec, 2)} MB/sn`],
                ['GC Gen0 / Gen1 / Gen2', `${m.gen0Collections} / ${m.gen1Collections} / ${m.gen2Collections}`],
                ['Ort. işlem süresi', `${num(m.avgProcessingUs, 1)} µs`],
                ['p95 işlem süresi', `${num(m.p95ProcessingUs, 1)} µs`],
                ['Toplam işlenen', num(m.totalProcessed)],
                ['Kopya paket', num(m.totalDuplicates)],
                ['Geri basınç beklemesi', num(m.totalBackPressureWaits)],
                ['Yazılan satır', num(m.totalPersisted)],
                ['Açılan uyarı', num(m.totalAlertsRaised)],
              ].map(([k, v]) => (
                <div key={k}><dt className="text-[11px] text-slate-500">{k}</dt><dd className="font-mono tabular-nums text-slate-200">{v}</dd></div>
              ))}
            </dl>
          )}
        </Card>
      </div>
    </>
  );
}
