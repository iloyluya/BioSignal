export type SensorType = 'Ecg' | 'HeartRate' | 'SpO2' | 'Temperature' | 'Respiration';
export type Scenario = 'Normal' | 'Tachycardia' | 'Bradycardia' | 'Hypoxemia' | 'Fever' | 'Arrhythmia';
export type Severity = 'Info' | 'Warning' | 'Critical';
export type AlertType =
  | 'LowSpO2' | 'Tachycardia' | 'Bradycardia' | 'Fever' | 'Hypothermia' | 'Tachypnea' | 'Bradypnea'
  | 'SensorDisconnected' | 'DataLatency' | 'PacketLoss';
export type SensorState = 'online' | 'offline' | 'disabled' | 'lagging' | 'waiting';
export type PatientStatus = 'ok' | 'warning' | 'critical' | 'offline';

export interface SensorStatus { id: number; key: string; type: SensorType; state: SensorState; latencyMs: number; lastSeenMs: number | null }

export interface PatientLive {
  id: number;
  hr: number | null;
  spO2: number | null;
  temp: number | null;
  rr: number | null;
  ecgHr: number | null;
  status: PatientStatus;
  activeAlerts: number;
  maxSeverity: Severity | null;
  sensors: SensorStatus[];
}

export interface Sensor { id: number; key: string; type: SensorType; label: string; unit: string; intervalMs: number; enabled: boolean; model: string }

export interface Patient {
  id: number;
  code: string;
  name: string;
  bed: string;
  ward: string;
  age: number;
  scenario: Scenario;
  scenarioLabel: string;
  isDemo: boolean;
  createdAtMs: number;
  sensors: Sensor[];
  live: PatientLive | null;
}

export interface Alert {
  id: string;
  patientId: number;
  patientName: string;
  bed: string;
  sensorId: number | null;
  sensorKey: string | null;
  type: AlertType;
  severity: Severity;
  category: 'vital' | 'technical';
  message: string;
  value: number;
  threshold: number;
  raisedAtMs: number;
  resolvedAtMs: number | null;
  acknowledgedAtMs: number | null;
  isSeed: boolean;
}

export interface AlertEvent { kind: 'Raised' | 'Escalated' | 'Resolved' | 'Acknowledged'; alert: Alert }

export interface Thresholds {
  spO2Warning: number; spO2Critical: number;
  heartRateHighWarning: number; heartRateHighCritical: number;
  heartRateLowWarning: number; heartRateLowCritical: number;
  temperatureHigh: number; temperatureLow: number;
  respirationHigh: number; respirationLow: number;
  sensorTimeoutMs: number; latencyWarningMs: number; packetLossWarningPercent: number;
  confirmSeconds: number; resolveSeconds: number;
}

export interface Metrics {
  timestampMs: number;
  activePatients: number; activeSensors: number; onlineSensors: number;
  producedPerSec: number; deliveredPerSec: number; processedPerSec: number; persistedPerSec: number; broadcastPerSec: number;
  ingestQueue: number; ingestCapacity: number; partitionQueue: number; partitionDepths: number[]; persistQueue: number;
  networkInFlight: number; queueLength: number;
  avgLatencyMs: number; p50LatencyMs: number; p95LatencyMs: number; p99LatencyMs: number; maxLatencyMs: number;
  avgPipelineMs: number; p95PipelineMs: number; avgProcessingUs: number; p95ProcessingUs: number;
  droppedPerSec: number; networkLostPerSec: number; disconnectedPerSec: number; outOfOrderPerSec: number; gapPerSec: number;
  totalProduced: number; totalProcessed: number; totalDropped: number; totalNetworkLost: number; totalDisconnected: number;
  totalOutOfOrder: number; totalGaps: number; totalDuplicates: number; totalPersisted: number; totalPersistDropped: number;
  totalProcessingErrors: number; totalBackPressureWaits: number; totalAlertsRaised: number;
  cpuPercent: number; heapMb: number; workingSetMb: number; allocatedMbPerSec: number;
  gen0Collections: number; gen1Collections: number; gen2Collections: number;
  threadPoolThreads: number; pendingWorkItems: number; lockContentions: number; processingLoadUs: number;
}

export interface NetworkConditions {
  baseLatencyMs: number; jitterMs: number; packetLossPercent: number; reorderPercent: number;
  outagesPerMinute: number; outageDurationMs: number;
}

export interface NetworkView {
  conditions: NetworkConditions;
  preset: string;
  presets: { name: string; conditions: NetworkConditions }[];
  inFlight: number;
}

export interface LinkRow {
  sensorId: number; sensorKey: string; patientId: number; patientName: string | null;
  status: 'Connected' | 'Outage' | 'ManualDisconnect'; outageRemainingMs: number; sent: number; dropped: number;
}

export interface SensorRuntime {
  sensorId: number; sensorKey: string; patientId: number; patientName: string; bed: string; type: SensorType;
  intervalMs: number; rateHz: number; enabled: boolean; loopRunning: boolean; sequence: number; produced: number;
  lastProducedAtMs: number; received: number; lastReceivedAtMs: number; lastLatencyMs: number; ewmaLatencyMs: number;
  missing: number; outOfOrder: number; duplicates: number; link: string; linkDropped: number; state: SensorState;
}

export type SequenceResult = 'InOrder' | 'Gap' | 'Late' | 'Duplicate' | 'TooOld';

export interface PacketTrace {
  seq: number; sensorKey: string; patientId: number; type: SensorType; producedAtMs: number; receivedAtMs: number;
  processedAtMs: number; latencyMs: number; order: SequenceResult; gap: number; samples: number; value: number; partition: number;
}

export interface HistoryPoint { t: number; avg: number; min: number; max: number; n: number }
export interface HistorySeries { type: SensorType; label: string; unit: string; points: HistoryPoint[] }
export interface HistoryResult { patientId: number; fromMs: number; toMs: number; bucketMs: number; rawRows: number; series: HistorySeries[] }

export interface ScenarioInfo { id: Scenario; label: string; heartRate: number; spO2: number; temperature: number; respiration: number }
export interface SystemInfo {
  version: string; processorCount: number; runtime: string; os: string; ingestCapacity: number; partitions: number;
  partitionCapacity: number; persistQueueCapacity: number; ecgSampleRateHz: number; maxPatients: number; startedAtMs: number;
  databasePath: string; scenarios: ScenarioInfo[];
  sensorTypes: { id: SensorType; label: string; unit: string; intervalMs: number; model: string }[];
}

export interface EcgFrame { t: number; fs: number; s: { p: number; c: { i: number; v: number[] }[] }[] }
