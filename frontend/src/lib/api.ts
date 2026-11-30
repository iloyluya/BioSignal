import type {
  Alert, HistoryResult, LinkRow, Metrics, NetworkConditions, NetworkView, PacketTrace, Patient, Scenario,
  SensorRuntime, SensorType, SystemInfo, Thresholds,
} from './types';

export class ApiError extends Error {
  constructor(message: string, public status: number) {
    super(message);
  }
}

async function request<T>(method: string, url: string, body?: unknown): Promise<T> {
  let res: Response;
  try {
    res = await fetch(url, {
      method,
      headers: body !== undefined ? { 'Content-Type': 'application/json' } : undefined,
      body: body !== undefined ? JSON.stringify(body) : undefined,
    });
  } catch {
    throw new ApiError('Sunucuya ulaşılamadı. Backend çalışıyor mu? (http://localhost:5090)', 0);
  }
  if (!res.ok) {
    let msg = `İstek başarısız (${res.status})`;
    try {
      const j = await res.json();
      msg = j.error ?? j.title ?? msg;
    } catch { /* gövde yok */ }
    throw new ApiError(msg, res.status);
  }
  if (res.status === 204) return undefined as T;
  return res.json() as Promise<T>;
}

const get = <T,>(u: string) => request<T>('GET', u);
const post = <T,>(u: string, b?: unknown) => request<T>('POST', u, b ?? {});
const put = <T,>(u: string, b: unknown) => request<T>('PUT', u, b);
const del = <T,>(u: string) => request<T>('DELETE', u);

const qs = (o: Record<string, string | number | boolean | undefined | null>) => {
  const p = new URLSearchParams();
  Object.entries(o).forEach(([k, v]) => v !== undefined && v !== null && v !== '' && p.set(k, String(v)));
  const s = p.toString();
  return s ? `?${s}` : '';
};

export const api = {
  systemInfo: () => get<SystemInfo>('/api/system/info'),

  patients: (live = true) => get<Patient[]>(`/api/patients${qs({ live })}`),
  patient: (id: number) => get<Patient>(`/api/patients/${id}`),
  createPatient: (b: { name?: string; bed?: string; ward?: string; age?: number; scenario: Scenario; sensors: SensorType[] }) =>
    post<Patient>('/api/patients', b),
  dischargePatient: (id: number) => del<void>(`/api/patients/${id}`),
  setScenario: (id: number, scenario: Scenario) => put<Patient>(`/api/patients/${id}/scenario`, { scenario }),
  setSensorEnabled: (id: number, sensorId: number, enabled: boolean) => put<Patient>(`/api/patients/${id}/sensors/${sensorId}`, { enabled }),
  addSensor: (id: number, type: SensorType) => post<Patient>(`/api/patients/${id}/sensors`, { type }),
  removeSensor: (id: number, sensorId: number) => del<Patient>(`/api/patients/${id}/sensors/${sensorId}`),
  rr: (id: number) => get<{ sampleIndex: number; ms: number }[]>(`/api/patients/${id}/rr`),
  fleet: (size: number) => post<{ before: number; after: number; added: number; removed: number }>('/api/fleet', { size }),

  sensors: () => get<SensorRuntime[]>('/api/sensors'),
  packets: (limit = 60) => get<PacketTrace[]>(`/api/sensors/packets${qs({ limit })}`),

  activeAlerts: () => get<Alert[]>('/api/alerts/active'),
  alertHistory: (f: { patientId?: number; type?: string; severity?: string; category?: string; page?: number; pageSize?: number; includeSeed?: boolean }) =>
    get<{ items: Alert[]; total: number; page: number; pageSize: number }>(`/api/alerts/history${qs(f)}`),
  alertStats: (fromMs?: number) => get<{ type: string; severity: string; count: number }[]>(`/api/alerts/stats${qs({ fromMs })}`),
  ackAlert: (id: string) => post<void>(`/api/alerts/${id}/ack`),
  thresholds: () => get<Thresholds>('/api/alerts/thresholds'),
  saveThresholds: (t: Thresholds) => put<Thresholds>('/api/alerts/thresholds', t),
  resetThresholds: () => post<Thresholds>('/api/alerts/thresholds/reset'),

  network: () => get<NetworkView>('/api/network'),
  setNetwork: (c: NetworkConditions) => put<NetworkView>('/api/network', c),
  applyPreset: (name: string) => post<NetworkView>(`/api/network/presets/${name}`),
  links: () => get<LinkRow[]>('/api/network/links'),
  setLink: (sensorId: number, disconnected: boolean) => put<void>(`/api/network/links/${sensorId}`, { disconnected }),
  setPatientLinks: (patientId: number, disconnected: boolean) => put<void>(`/api/network/patients/${patientId}`, { disconnected }),
  reconnectAll: () => post<void>('/api/network/reconnect-all'),

  history: (patientId: number, fromMs: number, toMs: number, types: SensorType[], maxPoints = 600) =>
    get<HistoryResult>(`/api/history${qs({ patientId, fromMs, toMs, types: types.join(','), maxPoints })}`),
  historyBounds: (patientId: number) => get<{ firstMs: number | null; lastMs: number | null; rows: number }>(`/api/history/bounds${qs({ patientId })}`),
  exportUrl: (patientId: number, fromMs: number, toMs: number, types: SensorType[]) =>
    `/api/history/export.csv${qs({ patientId, fromMs, toMs, types: types.join(',') })}`,

  metrics: () => get<Metrics>('/api/metrics/current'),
  metricsHistory: (seconds = 300) => get<Metrics[]>(`/api/metrics/history${qs({ seconds })}`),
  setProcessingLoad: (microseconds: number) => put<{ microseconds: number }>('/api/metrics/processing-load', { microseconds }),
};
