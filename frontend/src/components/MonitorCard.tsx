import { memo } from 'react';
import { Link } from 'react-router-dom';
import { AlertTriangle, OctagonAlert, WifiOff } from 'lucide-react';
import type { Patient, PatientLive, SensorType } from '../lib/types';
import { num, scenarioLabel, sensorLabel, sensorStateLabel } from '../lib/format';
import { EcgCanvas } from './EcgCanvas';
import { cx } from './ui';

function Vital({ label, value, unit, color, big, dim }: { label: string; value: string; unit: string; color: string; big?: boolean; dim?: boolean }) {
  return (
    <div className="min-w-0">
      <div className="text-[10px] font-semibold uppercase tracking-wider" style={{ color, opacity: 0.75 }}>{label}</div>
      <div className={cx('font-mono font-semibold tabular-nums leading-none', big ? 'text-3xl' : 'text-xl', dim && 'opacity-40')} style={{ color }}>
        {value}
        <span className="ml-0.5 text-[10px] font-normal opacity-70">{unit}</span>
      </div>
    </div>
  );
}

const statusRing: Record<string, string> = {
  critical: 'border-alert-500/70 animate-critical-pulse',
  warning: 'border-amber-500/60',
  offline: 'border-slate-500/60',
  ok: 'border-ink-600/80 hover:border-emerald-500/40',
};

/** Komuta merkezindeki hasta monitör kartı. */
export const MonitorCard = memo(function MonitorCard({ patient, live, compact }: { patient: Patient; live?: PatientLive; compact?: boolean }) {
  const status = live?.status ?? 'ok';
  const hasEcg = patient.sensors.some((s) => s.type === 'Ecg' && s.enabled);
  const sensors = live?.sensors ?? [];

  return (
    <Link
      to={`/patients/${patient.id}`}
      className={cx('group relative block overflow-hidden rounded-xl border bg-gradient-to-b from-ink-850 to-ink-900 transition', statusRing[status])}
      aria-label={`${patient.bed} ${patient.name} monitörü`}
    >
      <div className="flex items-center justify-between gap-2 border-b border-ink-700/60 px-3 py-1.5">
        <div className="flex min-w-0 items-center gap-2">
          <span className="font-mono text-xs font-semibold text-slate-200">{patient.bed}</span>
          <span className="truncate text-xs text-slate-400">{patient.name}</span>
        </div>
        <div className="flex shrink-0 items-center gap-1.5">
          {status === 'critical' && <span className="flex items-center gap-1 rounded bg-alert-500/20 px-1.5 py-0.5 text-[10px] font-bold text-alert-400"><OctagonAlert size={10} />KRİTİK</span>}
          {status === 'warning' && <span className="flex items-center gap-1 rounded bg-amber-500/15 px-1.5 py-0.5 text-[10px] font-semibold text-amber-300"><AlertTriangle size={10} />UYARI</span>}
          {status === 'offline' && <span className="flex items-center gap-1 rounded bg-slate-500/15 px-1.5 py-0.5 text-[10px] font-semibold text-slate-300"><WifiOff size={10} />KOPUK</span>}
          {!compact && <span className="hidden text-[10px] text-slate-500 sm:inline">{scenarioLabel[patient.scenario]}</span>}
        </div>
      </div>

      <div className="relative px-1 pt-1">
        {hasEcg ? (
          <EcgCanvas patientId={patient.id} seconds={compact ? 3 : 4} height={compact ? 40 : 58} />
        ) : (
          <div className="flex items-center justify-center text-[11px] text-slate-600" style={{ height: compact ? 40 : 58 }}>EKG sensörü yok</div>
        )}
        {live?.ecgHr != null && !compact && (
          <span className="absolute right-2 top-1 font-mono text-[10px] text-emerald-400/70">EKG {num(live.ecgHr)}</span>
        )}
      </div>

      <div className={cx('grid grid-cols-4 gap-2 px-3 pb-2', compact ? 'pt-0.5' : 'pt-1')}>
        <Vital label="Nabız" value={num(live?.hr)} unit="bpm" color="var(--vital-hr)" big={!compact} dim={live?.hr == null} />
        <Vital label="SpO₂" value={num(live?.spO2)} unit="%" color="var(--vital-spo2)" big={!compact} dim={live?.spO2 == null} />
        <Vital label="Solunum" value={num(live?.rr)} unit="/dk" color="var(--vital-rr)" dim={live?.rr == null} />
        <Vital label="Sıcaklık" value={num(live?.temp, 1)} unit="°C" color="var(--vital-temp)" dim={live?.temp == null} />
      </div>

      {!compact && (
        <div className="flex items-center gap-1 border-t border-ink-700/50 px-3 py-1.5">
          {sensors.map((s) => (
            <span
              key={s.id}
              title={`${sensorLabel[s.type as SensorType]} · ${sensorStateLabel[s.state]} · ${num(s.latencyMs, 0)} ms`}
              className={cx('h-1.5 flex-1 rounded-full',
                s.state === 'online' ? 'bg-emerald-400/70' : s.state === 'lagging' ? 'bg-amber-400/80' : s.state === 'offline' ? 'bg-alert-500' : s.state === 'waiting' ? 'bg-sky-400/50' : 'bg-slate-600')}
            />
          ))}
          <span className="ml-1 text-[10px] text-slate-500">{sensors.filter((s) => s.state === 'online').length}/{sensors.length}</span>
        </div>
      )}
    </Link>
  );
});
