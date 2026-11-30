import { createContext, useCallback, useContext, useState, type ReactNode } from 'react';
import { Info, AlertTriangle, CheckCircle2, Loader2, OctagonAlert, WifiOff, X } from 'lucide-react';
import type { SensorState, Severity } from '../lib/types';
import { sensorStateLabel, severityLabel } from '../lib/format';

export function cx(...c: (string | false | null | undefined)[]) {
  return c.filter(Boolean).join(' ');
}

export function Card({ title, subtitle, actions, children, className, bodyClass }: {
  title?: ReactNode; subtitle?: ReactNode; actions?: ReactNode; children: ReactNode; className?: string; bodyClass?: string;
}) {
  return (
    <section className={cx('panel animate-fade-in', className)}>
      {(title || actions) && (
        <header className="flex flex-wrap items-center justify-between gap-3 border-b border-ink-700/70 px-4 py-3">
          <div className="min-w-0">
            {title && <h2 className="truncate text-sm font-semibold text-slate-100">{title}</h2>}
            {subtitle && <p className="mt-0.5 text-xs text-slate-500">{subtitle}</p>}
          </div>
          {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
        </header>
      )}
      <div className={cx('p-4', bodyClass)}>{children}</div>
    </section>
  );
}

export function PageHeader({ icon, title, subtitle, actions }: { icon?: ReactNode; title: string; subtitle?: ReactNode; actions?: ReactNode }) {
  return (
    <div className="mb-6 flex flex-wrap items-end justify-between gap-4">
      <div className="flex items-center gap-3">
        {icon && <div className="grid h-10 w-10 place-items-center rounded-lg border border-teal-500/30 bg-teal-500/10 text-teal-300">{icon}</div>}
        <div>
          <h1 className="text-xl font-semibold tracking-tight text-slate-100">{title}</h1>
          {subtitle && <p className="mt-0.5 text-sm text-slate-400">{subtitle}</p>}
        </div>
      </div>
      {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
    </div>
  );
}

type Accent = 'teal' | 'green' | 'red' | 'amber' | 'blue' | 'violet';
const accents: Record<Accent, string> = {
  teal: 'text-teal-300 bg-teal-500/10 border-teal-500/30',
  green: 'text-emerald-300 bg-emerald-500/10 border-emerald-500/30',
  red: 'text-alert-400 bg-alert-500/10 border-alert-500/30',
  amber: 'text-amber-300 bg-amber-500/10 border-amber-500/30',
  blue: 'text-sky-300 bg-sky-500/10 border-sky-500/30',
  violet: 'text-indigo-300 bg-indigo-500/10 border-indigo-500/30',
};

export function StatCard({ label, value, hint, icon, accent = 'teal' }: {
  label: string; value: ReactNode; hint?: ReactNode; icon: ReactNode; accent?: Accent;
}) {
  return (
    <div className="panel relative overflow-hidden p-4">
      <div className="flex items-start justify-between gap-2">
        <div className="min-w-0">
          <div className="label leading-snug">{label}</div>
          <div className="mt-2 text-2xl font-semibold tabular-nums tracking-tight text-slate-100">{value}</div>
          {hint && <div className="mt-1 text-xs leading-snug text-slate-500">{hint}</div>}
        </div>
        <div className={cx('grid h-9 w-9 shrink-0 place-items-center rounded-lg border', accents[accent])}>{icon}</div>
      </div>
    </div>
  );
}

type Tone = 'slate' | 'teal' | 'green' | 'red' | 'amber' | 'blue' | 'violet';
const tones: Record<Tone, string> = {
  slate: 'border-slate-600/50 bg-slate-500/10 text-slate-300',
  teal: 'border-teal-500/40 bg-teal-500/10 text-teal-300',
  green: 'border-emerald-500/40 bg-emerald-500/10 text-emerald-300',
  red: 'border-alert-500/40 bg-alert-500/10 text-alert-400',
  amber: 'border-amber-500/40 bg-amber-500/10 text-amber-300',
  blue: 'border-sky-500/40 bg-sky-500/10 text-sky-300',
  violet: 'border-indigo-500/40 bg-indigo-500/10 text-indigo-300',
};

export function Badge({ children, tone = 'slate', className, title }: { children: ReactNode; tone?: Tone; className?: string; title?: string }) {
  return (
    <span title={title} className={cx('inline-flex items-center gap-1 whitespace-nowrap rounded-md border px-1.5 py-0.5 text-[11px] font-medium', tones[tone], className)}>
      {children}
    </span>
  );
}

/** Önem derecesi: renk + ikon + metin (yalnızca renge güvenilmez). */
export function SeverityBadge({ severity }: { severity: Severity }) {
  if (severity === 'Critical') return <Badge tone="red"><OctagonAlert size={11} />{severityLabel.Critical}</Badge>;
  if (severity === 'Warning') return <Badge tone="amber"><AlertTriangle size={11} />{severityLabel.Warning}</Badge>;
  return <Badge tone="slate"><Info size={11} />{severityLabel.Info}</Badge>;
}

const stateTone: Record<SensorState, Tone> = { online: 'green', offline: 'red', disabled: 'slate', lagging: 'amber', waiting: 'blue' };
export function SensorStateBadge({ state }: { state: SensorState }) {
  return (
    <Badge tone={stateTone[state]}>
      {state === 'offline' ? <WifiOff size={11} /> : <span className={cx('h-1.5 w-1.5 rounded-full', state === 'online' ? 'bg-emerald-400' : state === 'lagging' ? 'bg-amber-400' : state === 'waiting' ? 'bg-sky-400' : 'bg-slate-500')} />}
      {sensorStateLabel[state]}
    </Badge>
  );
}

export function SimBadge({ className }: { className?: string }) {
  return <Badge tone="violet" className={className} title="Tüm veriler sanal sensörlerden üretilir">SİMÜLASYON</Badge>;
}

export function Spinner({ size = 16, className }: { size?: number; className?: string }) {
  return <Loader2 size={size} className={cx('animate-spin text-teal-400', className)} />;
}

export function Loading({ label = 'Yükleniyor…' }: { label?: string }) {
  return <div className="flex items-center justify-center gap-2 py-12 text-sm text-slate-400"><Spinner /> {label}</div>;
}

export function EmptyState({ icon, title, children }: { icon?: ReactNode; title: string; children?: ReactNode }) {
  return (
    <div className="flex flex-col items-center justify-center gap-2 px-6 py-10 text-center">
      {icon && <div className="mb-1 text-slate-600">{icon}</div>}
      <div className="text-sm font-medium text-slate-300">{title}</div>
      {children && <div className="max-w-md text-sm text-slate-500">{children}</div>}
    </div>
  );
}

export function ErrorBox({ error }: { error: Error | null }) {
  if (!error) return null;
  return (
    <div className="flex items-start gap-2 rounded-lg border border-alert-500/40 bg-alert-500/10 px-3 py-2.5 text-sm text-alert-400">
      <AlertTriangle size={16} className="mt-0.5 shrink-0" />
      <div>{error.message}</div>
    </div>
  );
}

export function Toggle({ checked, onChange, disabled, label }: { checked: boolean; onChange: (v: boolean) => void; disabled?: boolean; label: string }) {
  return (
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      aria-label={label}
      title={label}
      disabled={disabled}
      onClick={() => onChange(!checked)}
      className={cx('relative inline-flex h-5 w-9 shrink-0 items-center rounded-full border transition disabled:opacity-50',
        checked ? 'border-teal-400/60 bg-teal-400/30' : 'border-ink-500 bg-ink-800')}
    >
      <span className={cx('inline-block h-3.5 w-3.5 rounded-full transition', checked ? 'translate-x-[18px] bg-teal-300' : 'translate-x-[3px] bg-slate-500')} />
    </button>
  );
}

export function Slider({ label, value, min, max, step = 1, unit, onChange, hint }: {
  label: string; value: number; min: number; max: number; step?: number; unit: string; onChange: (v: number) => void; hint?: string;
}) {
  return (
    <label className="block">
      <div className="mb-1.5 flex items-baseline justify-between gap-2">
        <span className="text-sm text-slate-300">{label}</span>
        <span className="font-mono text-sm tabular-nums text-teal-300">{value.toLocaleString('tr-TR')} {unit}</span>
      </div>
      <input type="range" className="w-full" min={min} max={max} step={step} value={value} onChange={(e) => onChange(Number(e.target.value))} />
      {hint && <div className="mt-1 text-[11px] text-slate-500">{hint}</div>}
    </label>
  );
}

export function Segmented<T extends string | number>({ value, options, onChange, ariaLabel }: {
  value: T; options: { value: T; label: ReactNode }[]; onChange: (v: T) => void; ariaLabel: string;
}) {
  return (
    <div className="seg" role="group" aria-label={ariaLabel}>
      {options.map((o) => (
        <button key={String(o.value)} type="button" aria-pressed={o.value === value} onClick={() => onChange(o.value)}>{o.label}</button>
      ))}
    </div>
  );
}

// ------------------------------------------------------------------ bildirimler
interface Toast { id: number; tone: 'ok' | 'error' | 'info'; text: string }
const ToastCtx = createContext<(tone: Toast['tone'], text: string) => void>(() => undefined);

export function ToastProvider({ children }: { children: ReactNode }) {
  const [items, setItems] = useState<Toast[]>([]);
  const push = useCallback((tone: Toast['tone'], text: string) => {
    const id = Date.now() + Math.random();
    setItems((p) => [...p, { id, tone, text }].slice(-4));
    window.setTimeout(() => setItems((p) => p.filter((t) => t.id !== id)), 4200);
  }, []);
  return (
    <ToastCtx.Provider value={push}>
      {children}
      <div className="pointer-events-none fixed bottom-4 right-4 z-50 flex w-[340px] max-w-[calc(100vw-32px)] flex-col gap-2" aria-live="polite">
        {items.map((t) => (
          <div key={t.id} className={cx('pointer-events-auto flex items-start gap-2 rounded-lg border px-3 py-2.5 text-sm shadow-xl backdrop-blur animate-fade-in',
            t.tone === 'ok' ? 'border-teal-500/40 bg-ink-850/95 text-teal-200' : t.tone === 'error' ? 'border-alert-500/50 bg-ink-850/95 text-alert-400' : 'border-sky-500/40 bg-ink-850/95 text-sky-200')}>
            {t.tone === 'ok' ? <CheckCircle2 size={16} className="mt-0.5 shrink-0" /> : t.tone === 'error' ? <AlertTriangle size={16} className="mt-0.5 shrink-0" /> : <Info size={16} className="mt-0.5 shrink-0" />}
            <div className="flex-1">{t.text}</div>
            <button onClick={() => setItems((p) => p.filter((x) => x.id !== t.id))} className="text-slate-500 hover:text-slate-200" aria-label="Kapat"><X size={14} /></button>
          </div>
        ))}
      </div>
    </ToastCtx.Provider>
  );
}

export const useToast = () => useContext(ToastCtx);
