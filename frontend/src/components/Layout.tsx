import { useState, type ReactNode } from 'react';
import { Link, NavLink } from 'react-router-dom';
import { BellRing, Cpu, Gauge, HeartPulse, History, LayoutGrid, Menu, Network, OctagonAlert, Users, X } from 'lucide-react';
import { useRealtime } from '../lib/realtime';
import { useNow } from '../lib/hooks';
import { num } from '../lib/format';
import { cx, SimBadge } from './ui';

const NAV = [
  { to: '/', short: 'Komuta Merkezi', icon: LayoutGrid },
  { to: '/ecg', short: 'Canlı EKG', icon: HeartPulse },
  { to: '/patients', short: 'Hasta Yönetimi', icon: Users },
  { to: '/sensors', short: 'Sensör Motoru', icon: Cpu },
  { to: '/alerts', short: 'Uyarılar', icon: BellRing },
  { to: '/network', short: 'Ağ Arızası', icon: Network },
  { to: '/history', short: 'Geçmiş Veri', icon: History },
  { to: '/performance', short: 'Performans', icon: Gauge },
];

export function Logo() {
  return (
    <div className="flex items-center gap-2.5">
      <svg viewBox="0 0 32 32" className="h-8 w-8" aria-hidden>
        <rect width="32" height="32" rx="8" fill="#f8dcea" stroke="#a54374" strokeOpacity=".35" />
        <path d="M3 17h6.5l2.5-6 4 13 3-9 1.6 2H29" fill="none" stroke="#a54374" strokeWidth="2.3" strokeLinecap="round" strokeLinejoin="round" />
      </svg>
      <div className="leading-tight">
        <div className="text-[15px] font-bold tracking-[0.12em] text-slate-100">BIOSIGNAL</div>
      </div>
    </div>
  );
}

function Connection() {
  const { state } = useRealtime();
  const map = {
    connected: ['bg-emerald-400', 'Canlı'],
    connecting: ['bg-amber-400', 'Bağlanıyor'],
    reconnecting: ['bg-amber-400', 'Yeniden bağlanıyor'],
    disconnected: ['bg-alert-500', 'Bağlantı yok'],
  } as const;
  const [color, label] = map[state];
  return (
    <div className="flex items-center gap-2 rounded-full border border-ink-600 bg-ink-900/80 px-3 py-1 text-xs text-slate-300" title="SignalR gerçek zamanlı kanal">
      <span className="relative flex h-2 w-2">
        {state === 'connected' && <span className="absolute inline-flex h-full w-full animate-ping rounded-full bg-emerald-400 opacity-60" />}
        <span className={cx('relative inline-flex h-2 w-2 rounded-full', color)} />
      </span>
      {label}
    </div>
  );
}

function AlertChip() {
  const { activeAlerts } = useRealtime();
  const critical = activeAlerts.filter((a) => a.severity === 'Critical').length;
  const warning = activeAlerts.length - critical;
  if (!activeAlerts.length) return null;
  return (
    <Link to="/alerts" className={cx('flex items-center gap-1.5 rounded-full border px-3 py-1 text-xs font-medium',
      critical ? 'border-alert-500/50 bg-alert-500/15 text-alert-400' : 'border-amber-500/40 bg-amber-500/10 text-amber-300')}>
      <OctagonAlert size={13} />
      {critical > 0 && <span>{critical} kritik</span>}
      {critical > 0 && warning > 0 && <span className="text-slate-500">·</span>}
      {warning > 0 && <span className={critical ? 'text-amber-300' : ''}>{warning} uyarı</span>}
    </Link>
  );
}

function Throughput() {
  const { metrics } = useRealtime();
  if (!metrics) return null;
  return (
    <div className="hidden items-center gap-3 rounded-full border border-ink-600 bg-ink-900/80 px-3 py-1 font-mono text-[11px] text-slate-400 md:flex" title="Saniyede işlenen paket ve ortalama uçtan uca gecikme">
      <span><span className="text-teal-300">{num(metrics.processedPerSec)}</span> pkt/sn</span>
      <span><span className="text-sky-300">{num(metrics.avgLatencyMs, 1)}</span> ms</span>
    </div>
  );
}

export function Layout({ children }: { children: ReactNode }) {
  const [open, setOpen] = useState(false);
  const now = useNow(1000);

  const nav = (
    <nav className="flex flex-col gap-0.5">
      {NAV.map(({ to, short, icon: Icon }) => (
        <NavLink
          key={to}
          to={to}
          end={to === '/'}
          onClick={() => setOpen(false)}
          className={({ isActive }) => cx('group relative flex items-center gap-3 rounded-lg px-3 py-2.5 text-sm transition',
            isActive ? 'bg-teal-400/15 text-teal-300' : 'text-slate-400 hover:bg-ink-800 hover:text-slate-100')}
        >
          {({ isActive }) => (
            <>
              {isActive && <span className="absolute left-0 top-2 h-[calc(100%-16px)] w-0.5 rounded-full bg-teal-400" />}
              <Icon size={17} className="shrink-0" />
              <div className="min-w-0">
                <div className="truncate font-medium">{short}</div>
              </div>
            </>
          )}
        </NavLink>
      ))}
    </nav>
  );

  return (
    <div className="flex min-h-full">
      <aside className="sticky top-0 hidden h-screen w-64 shrink-0 flex-col border-r border-ink-700/70 bg-ink-900/80 px-3 py-5 backdrop-blur lg:flex">
        <div className="px-2"><Logo /></div>
        <div className="mt-8 flex-1 overflow-y-auto">{nav}</div>
      </aside>

      {open && (
        <div className="fixed inset-0 z-40 bg-ink-950/80 backdrop-blur-sm lg:hidden" onClick={() => setOpen(false)}>
          <aside className="h-full w-72 border-r border-ink-700 bg-ink-900 px-3 py-5" onClick={(e) => e.stopPropagation()}>
            <div className="flex items-center justify-between px-2">
              <Logo />
              <button onClick={() => setOpen(false)} className="text-slate-400" aria-label="Menüyü kapat"><X size={18} /></button>
            </div>
            <div className="mt-8">{nav}</div>
          </aside>
        </div>
      )}

      <div className="flex min-w-0 flex-1 flex-col">
        <header className="sticky top-0 z-30 flex h-14 items-center justify-between gap-3 border-b border-ink-700/70 bg-ink-950/85 px-4 backdrop-blur lg:px-8">
          <div className="flex min-w-0 items-center gap-3">
            <button className="text-slate-400 lg:hidden" onClick={() => setOpen(true)} aria-label="Menüyü aç"><Menu size={20} /></button>
            <SimBadge />
            <span className="hidden font-mono text-sm tabular-nums text-slate-400 sm:inline">
              {new Date(now).toLocaleTimeString('tr-TR')}
            </span>
          </div>
          <div className="flex items-center gap-2">
            <Throughput />
            <AlertChip />
            <Connection />
          </div>
        </header>
        <main className="mx-auto w-full max-w-[1700px] flex-1 px-4 py-6 lg:px-8">{children}</main>
      </div>
    </div>
  );
}
