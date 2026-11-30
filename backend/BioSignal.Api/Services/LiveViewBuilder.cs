using BioSignal.Api.Alerts;
using BioSignal.Api.Api;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Network;
using BioSignal.Api.Simulation;
using BioSignal.Api.State;

namespace BioSignal.Api.Services;

/// <summary>Canlı durum + uyarılar + bağlantı durumundan istemciye gidecek özetleri üretir.</summary>
public sealed class LiveViewBuilder
{
    private readonly LiveStateStore _live;
    private readonly AlertEngine _alerts;
    private readonly NetworkFaultSimulator _network;
    private readonly AlertThresholdStore _thresholds;
    private readonly IClock _clock;

    public LiveViewBuilder(LiveStateStore live, AlertEngine alerts, NetworkFaultSimulator network,
        AlertThresholdStore thresholds, IClock clock)
    {
        _live = live;
        _alerts = alerts;
        _network = network;
        _thresholds = thresholds;
        _clock = clock;
    }

    public List<PatientLiveDto> BuildAll()
    {
        var now = _clock.NowMs;
        var byPatient = _alerts.Active().GroupBy(a => a.PatientId).ToDictionary(g => g.Key, g => g.ToList());
        var list = new List<PatientLiveDto>(_live.Count);
        foreach (var p in _live.Patients.OrderBy(p => p.PatientId))
            list.Add(Build(p, now, byPatient.GetValueOrDefault(p.PatientId)));
        return list;
    }

    public PatientLiveDto? BuildOne(int patientId)
    {
        var p = _live.Get(patientId);
        if (p is null) return null;
        var alerts = _alerts.Active().Where(a => a.PatientId == patientId).ToList();
        return Build(p, _clock.NowMs, alerts);
    }

    private PatientLiveDto Build(PatientLiveState p, double now, List<AlertDto>? alerts)
    {
        var t = _thresholds.Current;
        var v = p.Vitals();
        var sensors = new List<SensorStatusDto>(p.Sensors.Count);
        int enabled = 0, offline = 0;
        foreach (var s in p.Sensors.Values.OrderBy(s => s.Type))
        {
            var snap = s.Snapshot();
            var state = SensorState(snap, now, t);
            if (snap.Enabled)
            {
                enabled++;
                if (state == "offline") offline++;
            }
            sensors.Add(new SensorStatusDto(snap.SensorId, snap.SensorKey, snap.Type, state,
                Math.Round(snap.EwmaLatencyMs, 1), snap.Received > 0 ? snap.LastReceivedMs : null));
        }

        AlertSeverity? max = alerts is { Count: > 0 } ? alerts.Max(a => a.Severity) : null;
        var status = max == AlertSeverity.Critical ? "critical"
            : enabled > 0 && offline == enabled ? "offline"
            : max == AlertSeverity.Warning ? "warning"
            : "ok";

        // Bayat değerleri gösterme: son ölçüm sensör zaman aşımından eskiyse null.
        float? Fresh(VitalValue? x, SensorType type)
        {
            if (x is null) return null;
            var maxAge = Math.Max(t.SensorTimeoutMs, SensorCatalog.DefaultIntervalMs(type) * 3.0);
            return now - x.Value.AtMs <= maxAge ? x.Value.Value : null;
        }

        return new PatientLiveDto(
            p.PatientId,
            Fresh(v.HeartRate, SensorType.HeartRate),
            Fresh(v.SpO2, SensorType.SpO2),
            Fresh(v.Temperature, SensorType.Temperature),
            Fresh(v.Respiration, SensorType.Respiration),
            v.EcgHeartRate is null ? null : Math.Round(v.EcgHeartRate.Value),
            status,
            alerts?.Count ?? 0,
            max,
            sensors);
    }

    public string SensorState(SensorLiveSnapshot s, double now, AlertThresholds t)
    {
        if (!s.Enabled) return "disabled";
        var link = _network.GetLink(s.SensorId)?.Status(now);
        var timeout = Math.Max(t.SensorTimeoutMs, s.IntervalMs * 3.0);
        if (s.Received == 0) return link is LinkStatus.ManualDisconnect or LinkStatus.Outage || now - s.RegisteredAtMs > timeout ? "offline" : "waiting";
        if (now - s.LastReceivedMs > timeout) return "offline";
        if (s.EwmaLatencyMs > t.LatencyWarningMs) return "lagging";
        return "online";
    }

    public List<SensorRuntimeDto> BuildSensorTable(IEnumerable<PatientSimulation> sims)
    {
        var now = _clock.NowMs;
        var t = _thresholds.Current;
        var rows = new List<SensorRuntimeDto>();
        foreach (var sim in sims.OrderBy(s => s.PatientId))
        {
            var live = _live.Get(sim.PatientId);
            foreach (var sensor in sim.Sensors.OrderBy(s => s.Type))
            {
                var rt = sensor.Stats();
                SensorLiveSnapshot? ls = live is not null && live.Sensors.TryGetValue(sensor.SensorId, out var st) ? st.Snapshot() : null;
                var link = _network.GetLink(sensor.SensorId);
                rows.Add(new SensorRuntimeDto(
                    rt.SensorId, rt.SensorKey, rt.PatientId, sim.Descriptor.Name, sim.Descriptor.Bed, rt.Type, rt.IntervalMs,
                    rt.Type == SensorType.Ecg ? SensorCatalog.EcgSampleRateHz : Math.Round(1000.0 / rt.IntervalMs, 2),
                    rt.Enabled, rt.Running, rt.Sequence, rt.PacketsProduced, rt.LastProducedAtMs,
                    ls?.Received ?? 0, ls?.LastReceivedMs ?? 0, Math.Round(ls?.LastLatencyMs ?? 0, 1), Math.Round(ls?.EwmaLatencyMs ?? 0, 1),
                    ls?.NetMissing ?? 0, ls?.OutOfOrder ?? 0, ls?.Duplicates ?? 0,
                    (link?.Status(now) ?? LinkStatus.Connected).ToString(), link?.DroppedCount ?? 0,
                    ls is null ? "waiting" : SensorState(ls.Value, now, t)));
            }
        }
        return rows;
    }
}
