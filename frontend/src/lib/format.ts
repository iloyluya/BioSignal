import type { AlertType, Scenario, SensorState, SensorType, Severity } from './types';

const nf = new Intl.NumberFormat('tr-TR');
export const num = (v: number | null | undefined, digits = 0) =>
  v === null || v === undefined || Number.isNaN(v)
    ? '—'
    : new Intl.NumberFormat('tr-TR', { minimumFractionDigits: digits, maximumFractionDigits: digits }).format(v);
export const int = (v: number | null | undefined) => (v === null || v === undefined ? '—' : nf.format(Math.round(v)));

export const time = (ms: number | null | undefined) =>
  ms ? new Date(ms).toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit', second: '2-digit' }) : '—';
export const timeMs = (ms: number) => {
  const d = new Date(ms);
  return `${d.toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit', second: '2-digit' })}.${String(d.getMilliseconds()).padStart(3, '0')}`;
};
export const dateTime = (ms: number | null | undefined) =>
  ms ? new Date(ms).toLocaleString('tr-TR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' }) : '—';
export const hhmm = (ms: number) => new Date(ms).toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' });

export const ago = (ms: number | null | undefined, now = Date.now()) => {
  if (!ms) return '—';
  const s = Math.max(0, (now - ms) / 1000);
  if (s < 1) return 'şimdi';
  if (s < 60) return `${Math.floor(s)} sn önce`;
  if (s < 3600) return `${Math.floor(s / 60)} dk önce`;
  return `${Math.floor(s / 3600)} sa önce`;
};

export const duration = (ms: number) => {
  const s = Math.max(0, Math.round(ms / 1000));
  if (s < 60) return `${s} sn`;
  if (s < 3600) return `${Math.floor(s / 60)} dk ${s % 60} sn`;
  return `${Math.floor(s / 3600)} sa ${Math.floor((s % 3600) / 60)} dk`;
};

export const scenarioLabel: Record<Scenario, string> = {
  Normal: 'Normal ritim',
  Tachycardia: 'Taşikardi',
  Bradycardia: 'Bradikardi',
  Hypoxemia: 'Düşük oksijen',
  Fever: 'Ateş',
  Arrhythmia: 'Düzensiz ritim',
};

export const sensorLabel: Record<SensorType, string> = {
  Ecg: 'EKG', HeartRate: 'Nabız', SpO2: 'SpO₂', Temperature: 'Sıcaklık', Respiration: 'Solunum',
};

export const sensorUnit: Record<SensorType, string> = {
  Ecg: 'mV', HeartRate: 'bpm', SpO2: '%', Temperature: '°C', Respiration: '/dk',
};

export const sensorColor: Record<SensorType, string> = {
  Ecg: 'var(--vital-ecg)', HeartRate: 'var(--vital-hr)', SpO2: 'var(--vital-spo2)', Temperature: 'var(--vital-temp)', Respiration: 'var(--vital-rr)',
};

export const alertLabel: Record<AlertType, string> = {
  LowSpO2: 'Düşük oksijen',
  Tachycardia: 'Yüksek nabız',
  Bradycardia: 'Düşük nabız',
  Fever: 'Yüksek sıcaklık',
  Hypothermia: 'Düşük sıcaklık',
  Tachypnea: 'Hızlı solunum',
  Bradypnea: 'Yavaş solunum',
  SensorDisconnected: 'Sensör kopması',
  DataLatency: 'Veri gecikmesi',
  PacketLoss: 'Paket kaybı',
};

export const severityLabel: Record<Severity, string> = { Info: 'Bilgi', Warning: 'Uyarı', Critical: 'Kritik' };

export const sensorStateLabel: Record<SensorState, string> = {
  online: 'Çevrimiçi', offline: 'Kopuk', disabled: 'Kapalı', lagging: 'Gecikmeli', waiting: 'Bekleniyor',
};

export const linkLabel: Record<string, string> = { Connected: 'Bağlı', Outage: 'Kesinti', ManualDisconnect: 'Elle koparıldı' };
