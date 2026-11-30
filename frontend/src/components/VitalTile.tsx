import type { ReactNode } from 'react';
import { Sparkline } from './charts';
import { cx } from './ui';

/** Büyük yaşamsal değer kutusu + son 2 dakikanın trend çizgisi. */
export function VitalTile({ label, value, unit, color, trend, trendKey, alarm, sub, domain }: {
  label: string;
  value: string;
  unit: string;
  color: string;
  trend: Record<string, unknown>[];
  trendKey: string;
  alarm?: 'Warning' | 'Critical' | null;
  sub?: ReactNode;
  domain?: [number, number];
}) {
  return (
    <div className={cx('panel p-4', alarm === 'Critical' ? 'border-alert-500/70 animate-critical-pulse' : alarm === 'Warning' && 'border-amber-500/60')}>
      <div className="flex items-center justify-between">
        <span className="text-xs font-semibold uppercase tracking-wider" style={{ color }}>{label}</span>
        {alarm && (
          <span className={cx('rounded px-1.5 py-0.5 text-[10px] font-bold', alarm === 'Critical' ? 'bg-alert-500/20 text-alert-400' : 'bg-amber-500/15 text-amber-300')}>
            {alarm === 'Critical' ? 'KRİTİK' : 'UYARI'}
          </span>
        )}
      </div>
      <div className="mt-1 font-mono text-4xl font-semibold tabular-nums leading-tight" style={{ color }}>
        {value}<span className="ml-1 text-sm font-normal opacity-70">{unit}</span>
      </div>
      {sub && <div className="text-[11px] text-slate-500">{sub}</div>}
      <div className="mt-2">
        <Sparkline data={trend} dataKey={trendKey} color={color} domain={domain} />
      </div>
    </div>
  );
}
