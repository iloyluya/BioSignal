import type { ReactNode } from 'react';
import {
  Area, Bar, BarChart, CartesianGrid, ComposedChart, Line, LineChart, ReferenceLine, ResponsiveContainer, Tooltip, XAxis, YAxis,
} from 'recharts';
import { hhmm, num, time } from '../lib/format';

/** Sabit sıralı kategorik palet (CSS değişkenleri, karanlık mod adımları). Renk sıraya değil, seriye bağlıdır. */
export const SERIES = ['var(--series-1)', 'var(--series-2)', 'var(--series-3)', 'var(--series-4)', 'var(--series-5)', 'var(--series-6)', 'var(--series-7)', 'var(--series-8)'];

export interface SeriesDef { key: string; label: string; color: string; dashed?: boolean }

const axisProps = {
  stroke: 'var(--chart-axis)',
  tick: { fill: 'var(--chart-axis)', fontSize: 11 },
  tickLine: false,
  axisLine: { stroke: 'var(--chart-grid)' },
} as const;

function TooltipBox({ title, rows }: { title: ReactNode; rows: { label: string; value: string; color: string }[] }) {
  return (
    <div className="rounded-lg border border-ink-600 bg-ink-900/95 px-3 py-2 text-xs shadow-xl">
      <div className="mb-1 font-mono text-slate-400">{title}</div>
      {rows.map((r) => (
        <div key={r.label} className="flex items-center justify-between gap-4">
          <span className="flex items-center gap-1.5 text-slate-300"><span className="h-2 w-2 rounded-full" style={{ background: r.color }} />{r.label}</span>
          <span className="font-mono tabular-nums text-slate-100">{r.value}</span>
        </div>
      ))}
    </div>
  );
}

export function Legend({ series }: { series: SeriesDef[] }) {
  if (series.length < 2) return null;
  return (
    <div className="mb-2 flex flex-wrap gap-x-4 gap-y-1 text-xs text-slate-400">
      {series.map((s) => (
        <span key={s.key} className="flex items-center gap-1.5">
          <span className="h-0.5 w-4 rounded" style={{ background: s.color, opacity: s.dashed ? 0.7 : 1 }} />{s.label}
        </span>
      ))}
    </div>
  );
}

/**
 * Canlı zaman serisi (tek eksen, aynı birim). Canlı veride animasyon kapalıdır —
 * her saniye yeniden animasyon dikkat dağıtır.
 */
export function LiveChart<T extends { timestampMs?: number; t?: number }>({
  data, series, unit, height = 180, digits = 0, yDomain, refLines, xKey = 'timestampMs',
}: {
  data: T[];
  series: SeriesDef[];
  unit: string;
  height?: number;
  digits?: number;
  yDomain?: [number | 'auto' | 'dataMin' | 'dataMax', number | 'auto' | 'dataMin' | 'dataMax'];
  refLines?: { y: number; label: string; color?: string }[];
  xKey?: string;
}) {
  return (
    <div>
      <Legend series={series} />
      <div style={{ height }}>
        <ResponsiveContainer width="100%" height="100%">
          <LineChart data={data} margin={{ top: 6, right: 12, bottom: 0, left: -8 }}>
            <CartesianGrid stroke="var(--chart-grid)" vertical={false} />
            <XAxis dataKey={xKey} {...axisProps} tickFormatter={(v) => time(v)} minTickGap={60} />
            <YAxis {...axisProps} width={52} domain={yDomain ?? [0, 'auto']} tickFormatter={(v) => num(v, digits)} />
            <Tooltip
              isAnimationActive={false}
              cursor={{ stroke: 'var(--chart-axis)', strokeDasharray: '3 3' }}
              content={({ active, payload, label }) =>
                active && payload?.length ? (
                  <TooltipBox
                    title={time(label as number)}
                    rows={series.map((s) => {
                      const p = payload.find((x) => x.dataKey === s.key);
                      return { label: s.label, color: s.color, value: p ? `${num(p.value as number, digits)} ${unit}` : '—' };
                    })}
                  />
                ) : null}
            />
            {refLines?.map((r) => (
              <ReferenceLine key={r.label} y={r.y} stroke={r.color ?? 'var(--status-warning)'} strokeDasharray="4 4"
                label={{ value: r.label, fill: r.color ?? 'var(--status-warning)', fontSize: 10, position: 'insideTopRight' }} />
            ))}
            {series.map((s) => (
              <Line key={s.key} type="monotone" dataKey={s.key} stroke={s.color} strokeWidth={2} dot={false}
                strokeDasharray={s.dashed ? '5 4' : undefined} isAnimationActive={false} connectNulls={false} />
            ))}
          </LineChart>
        </ResponsiveContainer>
      </div>
    </div>
  );
}

/** Geçmiş grafiği: ortalama çizgisi + min–max bandı (sunucu tarafında kovalanmış veri). */
export function BandChart({ data, color, unit, label, digits = 0, height = 200, refLines }: {
  data: { t: number; avg: number; min: number; max: number; n: number }[];
  color: string;
  unit: string;
  label: string;
  digits?: number;
  height?: number;
  refLines?: { y: number; label: string; color?: string }[];
}) {
  const spanMs = data.length > 1 ? data[data.length - 1].t - data[0].t : 0;
  return (
    <div style={{ height }}>
      <ResponsiveContainer width="100%" height="100%">
        <ComposedChart data={data} margin={{ top: 6, right: 12, bottom: 0, left: -8 }}>
          <CartesianGrid stroke="var(--chart-grid)" vertical={false} />
          <XAxis dataKey="t" type="number" scale="time" domain={['dataMin', 'dataMax']} {...axisProps}
            tickFormatter={(v) => (spanMs > 2 * 3_600_000 ? hhmm(v) : time(v))} minTickGap={50} />
          <YAxis {...axisProps} width={52} domain={['auto', 'auto']} tickFormatter={(v) => num(v, digits)} />
          <Tooltip
            isAnimationActive={false}
            cursor={{ stroke: 'var(--chart-axis)', strokeDasharray: '3 3' }}
            content={({ active, payload }) => {
              const p = active && payload?.length ? (payload[0].payload as { t: number; avg: number; min: number; max: number; n: number }) : null;
              return p ? (
                <TooltipBox title={time(p.t)} rows={[
                  { label: `${label} ort.`, value: `${num(p.avg, digits)} ${unit}`, color },
                  { label: 'aralık', value: `${num(p.min, digits)} – ${num(p.max, digits)}`, color: 'transparent' },
                  { label: 'ölçüm', value: String(p.n), color: 'transparent' },
                ]} />
              ) : null;
            }}
          />
          {refLines?.map((r) => (
            <ReferenceLine key={r.label} y={r.y} stroke={r.color ?? 'var(--status-warning)'} strokeDasharray="4 4"
              label={{ value: r.label, fill: r.color ?? 'var(--status-warning)', fontSize: 10, position: 'insideTopRight' }} />
          ))}
          <Area dataKey={(d: { min: number; max: number }) => [d.min, d.max]} stroke="none" fill={color} fillOpacity={0.15} isAnimationActive={false} />
          <Line dataKey="avg" stroke={color} strokeWidth={2} dot={false} isAnimationActive={false} />
        </ComposedChart>
      </ResponsiveContainer>
    </div>
  );
}

/** Küçük trend çizgisi (eksensiz) — yaşamsal değer kutularında. */
export function Sparkline({ data, dataKey, color, height = 36, domain }: {
  data: Record<string, unknown>[]; dataKey: string; color: string; height?: number; domain?: [number, number];
}) {
  return (
    <div style={{ height }}>
      <ResponsiveContainer width="100%" height="100%">
        <LineChart data={data} margin={{ top: 2, right: 0, bottom: 2, left: 0 }}>
          <YAxis hide domain={domain ?? ['dataMin - 2', 'dataMax + 2']} />
          <Line type="monotone" dataKey={dataKey} stroke={color} strokeWidth={1.6} dot={false} isAnimationActive={false} connectNulls={false} />
        </LineChart>
      </ResponsiveContainer>
    </div>
  );
}

export function HBarChart({ data, color = 'var(--series-1)', height = 220, unit = '' }: {
  data: { label: string; value: number }[]; color?: string; height?: number; unit?: string;
}) {
  return (
    <div style={{ height }}>
      <ResponsiveContainer width="100%" height="100%">
        <BarChart data={data} layout="vertical" margin={{ top: 0, right: 24, bottom: 0, left: 8 }} barCategoryGap={6}>
          <CartesianGrid stroke="var(--chart-grid)" horizontal={false} />
          <XAxis type="number" {...axisProps} allowDecimals={false} />
          <YAxis type="category" dataKey="label" {...axisProps} width={120} />
          <Tooltip
            cursor={{ fill: 'rgba(148,163,184,0.06)' }}
            content={({ active, payload }) =>
              active && payload?.length ? (
                <TooltipBox title={(payload[0].payload as { label: string }).label}
                  rows={[{ label: 'Adet', value: `${payload[0].value}${unit}`, color }]} />
              ) : null}
          />
          <Bar dataKey="value" fill={color} radius={[0, 4, 4, 0]} maxBarSize={16} isAnimationActive={false} />
        </BarChart>
      </ResponsiveContainer>
    </div>
  );
}
