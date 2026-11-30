import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import * as signalR from '@microsoft/signalr';
import { api } from './api';
import { ingestFrame } from './ecg';
import type { Alert, AlertEvent, EcgFrame, Metrics, PatientLive } from './types';

type ConnState = 'connecting' | 'connected' | 'reconnecting' | 'disconnected';

/** Hasta başına istemci tarafında tutulan kısa trend (son ~5 dk, 500 ms çözünürlük). */
export interface TrendPoint { t: number; hr: number | null; spO2: number | null; rr: number | null; temp: number | null }

interface RealtimeCtx {
  state: ConnState;
  vitals: Record<number, PatientLive>;
  vitalsAt: number;
  metrics: Metrics | null;
  metricsHistory: Metrics[];
  activeAlerts: Alert[];
  alertFeed: AlertEvent[];
  rosterRevision: number;
  trend: (patientId: number) => TrendPoint[];
  watchPatient: (id: number) => () => void;
}

const Ctx = createContext<RealtimeCtx | null>(null);
const TREND_POINTS = 600;
const METRIC_POINTS = 300;

/**
 * Uygulama genelinde tek SignalR bağlantısı.
 * - "vitals" (500 ms) ve "metrics" (1 sn) React state'ine yazılır.
 * - "ecg"/"ecgDetail" (100 ms) React'e hiç dokunmaz; doğrudan EKG halka tamponlarına yazılır.
 * - "alert" olayları aktif uyarı listesini artımlı günceller.
 * Bağlantı koptuğunda otomatik yeniden bağlanır, izlenen hasta gruplarına yeniden katılır
 * ve kaçırılan durumu REST ile tamamlar.
 */
export function RealtimeProvider({ children }: { children: ReactNode }) {
  const [state, setState] = useState<ConnState>('connecting');
  const [vitals, setVitals] = useState<Record<number, PatientLive>>({});
  const [vitalsAt, setVitalsAt] = useState(0);
  const [metrics, setMetrics] = useState<Metrics | null>(null);
  const [metricsHistory, setMetricsHistory] = useState<Metrics[]>([]);
  const [activeAlerts, setActiveAlerts] = useState<Alert[]>([]);
  const [alertFeed, setAlertFeed] = useState<AlertEvent[]>([]);
  const [rosterRevision, setRosterRevision] = useState(0);
  const connRef = useRef<signalR.HubConnection | null>(null);
  const watched = useRef(new Map<number, number>());
  const trends = useRef(new Map<number, TrendPoint[]>());

  const resync = useCallback(async () => {
    try {
      const [alerts, hist] = await Promise.all([api.activeAlerts(), api.metricsHistory(METRIC_POINTS)]);
      setActiveAlerts(alerts);
      setMetricsHistory(hist);
      if (hist.length) setMetrics(hist[hist.length - 1]);
    } catch { /* bağlantı yok — sonraki denemede */ }
  }, []);

  useEffect(() => {
    const conn = new signalR.HubConnectionBuilder()
      .withUrl('/hubs/monitor')
      .withAutomaticReconnect([0, 1000, 2000, 4000, 8000, 10000])
      .configureLogging(signalR.LogLevel.Warning)
      .build();
    connRef.current = conn;

    conn.on('vitals', (list: PatientLive[]) => {
      const now = Date.now();
      const map: Record<number, PatientLive> = {};
      for (const v of list) {
        map[v.id] = v;
        let arr = trends.current.get(v.id);
        if (!arr) trends.current.set(v.id, (arr = []));
        arr.push({ t: now, hr: v.hr, spO2: v.spO2, rr: v.rr, temp: v.temp });
        if (arr.length > TREND_POINTS) arr.splice(0, arr.length - TREND_POINTS);
      }
      setVitals(map);
      setVitalsAt(now);
    });
    conn.on('ecg', (f: EcgFrame) => ingestFrame('overview', f));
    conn.on('ecgDetail', (f: EcgFrame) => ingestFrame('detail', f));
    conn.on('metrics', (m: Metrics) => {
      setMetrics(m);
      setMetricsHistory((prev) => {
        const next = prev.length >= METRIC_POINTS ? prev.slice(prev.length - METRIC_POINTS + 1) : prev.slice();
        next.push(m);
        return next;
      });
    });
    conn.on('alert', (e: AlertEvent) => {
      setActiveAlerts((prev) => {
        const rest = prev.filter((a) => a.id !== e.alert.id);
        return e.kind === 'Resolved' ? rest : [e.alert, ...rest];
      });
      if (e.kind !== 'Acknowledged') setAlertFeed((prev) => [e, ...prev].slice(0, 80));
    });
    conn.on('roster', () => setRosterRevision((r) => r + 1));

    conn.onreconnecting(() => setState('reconnecting'));
    conn.onreconnected(async () => {
      setState('connected');
      for (const id of watched.current.keys()) await conn.invoke('WatchPatient', id).catch(() => undefined);
      resync();
      setRosterRevision((r) => r + 1);
    });
    conn.onclose(() => setState('disconnected'));

    let stopped = false;
    const start = async () => {
      try {
        await conn.start();
        if (stopped) return;
        setState('connected');
        for (const id of watched.current.keys()) await conn.invoke('WatchPatient', id).catch(() => undefined);
        resync();
      } catch {
        if (stopped) return;
        setState('disconnected');
        window.setTimeout(start, 3000);
      }
    };
    // StrictMode geliştirmede efekti iki kez çalıştırır; başlatmayı ertelemek
    // "negotiation sırasında durduruldu" hatasını önler.
    const t = window.setTimeout(start, 0);
    return () => {
      stopped = true;
      window.clearTimeout(t);
      conn.stop();
    };
  }, [resync]);

  /** Referans sayımlı grup üyeliği: aynı hastayı iki bileşen izlerse tek katılım yapılır. */
  const watchPatient = useCallback((id: number) => {
    const count = watched.current.get(id) ?? 0;
    watched.current.set(id, count + 1);
    const conn = connRef.current;
    if (count === 0 && conn?.state === signalR.HubConnectionState.Connected) conn.invoke('WatchPatient', id).catch(() => undefined);
    return () => {
      const c = (watched.current.get(id) ?? 1) - 1;
      if (c <= 0) {
        watched.current.delete(id);
        const cn = connRef.current;
        if (cn?.state === signalR.HubConnectionState.Connected) cn.invoke('UnwatchPatient', id).catch(() => undefined);
      } else watched.current.set(id, c);
    };
  }, []);

  const trend = useCallback((id: number) => trends.current.get(id) ?? [], []);

  return (
    <Ctx.Provider value={{ state, vitals, vitalsAt, metrics, metricsHistory, activeAlerts, alertFeed, rosterRevision, trend, watchPatient }}>
      {children}
    </Ctx.Provider>
  );
}

export function useRealtime() {
  const c = useContext(Ctx);
  if (!c) throw new Error('RealtimeProvider eksik');
  return c;
}
