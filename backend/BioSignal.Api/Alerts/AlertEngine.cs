using System.Collections.Concurrent;
using System.Globalization;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.State;

namespace BioSignal.Api.Alerts;

public enum AlertEventKind { Raised, Escalated, Resolved, Acknowledged }

public sealed record AlertDto(
    string Id,
    int PatientId,
    string PatientName,
    string Bed,
    int? SensorId,
    string? SensorKey,
    AlertType Type,
    AlertSeverity Severity,
    string Category,
    string Message,
    double Value,
    double Threshold,
    double RaisedAtMs,
    double? ResolvedAtMs,
    double? AcknowledgedAtMs,
    bool IsSeed);

public sealed record AlertEvent(AlertEventKind Kind, AlertDto Alert);

/// <summary>Uyarı olaylarının gideceği yer (web: veritabanı + SignalR; testler: bellek).</summary>
public interface IAlertSink
{
    void Publish(AlertEvent e);
}

public sealed class InMemoryAlertSink : IAlertSink
{
    private readonly ConcurrentQueue<AlertEvent> _events = new();
    public IReadOnlyCollection<AlertEvent> Events => _events;
    public void Publish(AlertEvent e) => _events.Enqueue(e);
}

public readonly record struct AlertKey(int PatientId, AlertType Type, int SensorId = 0);

/// <summary>
/// Kural tabanlı uyarı motoru — eğitim eşikleri, klinik karar değildir.
/// <para>Her (hasta, uyarı türü, sensör) anahtarı için küçük bir durum makinesi tutulur:</para>
/// <list type="number">
/// <item><b>Onay süresi:</b> Koşul <c>ConfirmSeconds</c> boyunca kesintisiz sürmeden uyarı açılmaz
/// (tek bir gürültülü ölçüm alarm üretmez).</item>
/// <item><b>Histerezis:</b> Açık bir uyarının kapanması için değer, eşiğin bir pay kadar ötesine geçmeli
/// ve bu durum <c>ResolveSeconds</c> boyunca sürmelidir (eşik çevresinde aç/kapa salınımı engellenir).</item>
/// <item><b>Yükseltme:</b> Uyarı → kritik eşiği aşılırsa aynı uyarı kritik seviyeye yükseltilir.</item>
/// </list>
/// Değerlendirme, işleme bölümlerinden (yaşamsal ölçümler) ve bekçi servisinden (kopma, gecikme,
/// kayıp) eşzamanlı çağrılır. Bu yüzden durum sözlüğü <see cref="ConcurrentDictionary{TKey,TValue}"/>
/// ile tutulur ve her durum kendi kilidiyle korunur.
/// </summary>
public sealed class AlertEngine
{
    private readonly ConcurrentDictionary<AlertKey, ConditionState> _states = new();
    private readonly Dictionary<int, (long Received, long Missing)> _lossWindow = new();
    private readonly AlertThresholdStore _thresholds;
    private readonly IAlertSink _sink;
    private readonly LiveStateStore _live;
    private readonly PipelineMetrics _metrics;
    private readonly IClock _clock;
    private double _lastLossCheckMs;

    private sealed class ConditionState
    {
        public readonly object Gate = new();
        public double? FirstTrueMs;
        public double? FirstFalseMs;
        public AlertDto? Active;
    }

    public readonly record struct Check(
        AlertKey Key,
        bool Triggered,
        bool Sustained,
        AlertSeverity Severity,
        double Value,
        double Threshold,
        string Message,
        double ConfirmMs,
        double ResolveMs,
        string? SensorKey = null);

    public AlertEngine(AlertThresholdStore thresholds, IAlertSink sink, LiveStateStore live, PipelineMetrics metrics, IClock clock)
    {
        _thresholds = thresholds;
        _sink = sink;
        _live = live;
        _metrics = metrics;
        _clock = clock;
    }

    public AlertThresholds Thresholds => _thresholds.Current;

    // ------------------------------------------------------------------ yaşamsal ölçümler

    public void EvaluateVital(int patientId, SensorType type, float value, double now)
    {
        var t = _thresholds.Current;
        var confirm = t.ConfirmSeconds * 1000;
        var resolve = t.ResolveSeconds * 1000;
        var v = (double)value;

        switch (type)
        {
            case SensorType.SpO2:
                Evaluate(new Check(new(patientId, AlertType.LowSpO2),
                    Triggered: v < t.SpO2Warning, Sustained: v < t.SpO2Warning + 1,
                    v < t.SpO2Critical ? AlertSeverity.Critical : AlertSeverity.Warning, v, t.SpO2Warning,
                    $"SpO₂ %{F(v)} — eğitim eşiği %{F(t.SpO2Warning)} altında", confirm, resolve), now);
                break;

            case SensorType.HeartRate:
                Evaluate(new Check(new(patientId, AlertType.Tachycardia),
                    v > t.HeartRateHighWarning, v > t.HeartRateHighWarning - 5,
                    v > t.HeartRateHighCritical ? AlertSeverity.Critical : AlertSeverity.Warning, v, t.HeartRateHighWarning,
                    $"Nabız {F(v)} bpm — üst eşik {F(t.HeartRateHighWarning)} bpm aşıldı", confirm, resolve), now);
                Evaluate(new Check(new(patientId, AlertType.Bradycardia),
                    v < t.HeartRateLowWarning, v < t.HeartRateLowWarning + 5,
                    v < t.HeartRateLowCritical ? AlertSeverity.Critical : AlertSeverity.Warning, v, t.HeartRateLowWarning,
                    $"Nabız {F(v)} bpm — alt eşik {F(t.HeartRateLowWarning)} bpm altında", confirm, resolve), now);
                break;

            case SensorType.Temperature:
                Evaluate(new Check(new(patientId, AlertType.Fever),
                    v > t.TemperatureHigh, v > t.TemperatureHigh - 0.2, AlertSeverity.Warning, v, t.TemperatureHigh,
                    $"Sıcaklık {F(v)} °C — üst eşik {F(t.TemperatureHigh)} °C aşıldı", confirm, resolve), now);
                Evaluate(new Check(new(patientId, AlertType.Hypothermia),
                    v < t.TemperatureLow, v < t.TemperatureLow + 0.2, AlertSeverity.Warning, v, t.TemperatureLow,
                    $"Sıcaklık {F(v)} °C — alt eşik {F(t.TemperatureLow)} °C altında", confirm, resolve), now);
                break;

            case SensorType.Respiration:
                Evaluate(new Check(new(patientId, AlertType.Tachypnea),
                    v > t.RespirationHigh, v > t.RespirationHigh - 2, AlertSeverity.Warning, v, t.RespirationHigh,
                    $"Solunum {F(v)}/dk — üst eşik {F(t.RespirationHigh)}/dk aşıldı", confirm, resolve), now);
                Evaluate(new Check(new(patientId, AlertType.Bradypnea),
                    v < t.RespirationLow, v < t.RespirationLow + 2, AlertSeverity.Warning, v, t.RespirationLow,
                    $"Solunum {F(v)}/dk — alt eşik {F(t.RespirationLow)}/dk altında", confirm, resolve), now);
                break;
        }
    }

    // ------------------------------------------------------------------ teknik uyarılar (bekçi)

    /// <summary>
    /// Bekçi servisinin periyodik çağrısı: sensör kopması, veri gecikmesi ve paket kaybı.
    /// Tek bir iş parçacığından çağrılır (<see cref="AlertWatchdog"/>).
    /// </summary>
    public void RunWatchdog(double now)
    {
        var t = _thresholds.Current;
        var checkLoss = now - _lastLossCheckMs >= 5000;
        if (checkLoss) _lastLossCheckMs = now;

        foreach (var patient in _live.Patients)
        {
            double maxLatency = 0;
            string? laggingSensor = null;
            long received = 0, missing = 0;

            foreach (var sensor in patient.Sensors.Values)
            {
                var s = sensor.Snapshot();
                var key = new AlertKey(patient.PatientId, AlertType.SensorDisconnected, s.SensorId);
                var timeout = Math.Max(t.SensorTimeoutMs, s.IntervalMs * 3.0);
                var lastSeen = Math.Max(s.LastReceivedMs, s.RegisteredAtMs);
                var silence = now - lastSeen;
                var disconnected = s.Enabled && silence > timeout;

                Evaluate(new Check(key, disconnected, disconnected, AlertSeverity.Critical, Math.Round(silence), timeout,
                    $"{SensorCatalog.Label(s.Type)} sensöründen {F(silence / 1000)} sn'dir veri yok ({s.SensorKey})",
                    ConfirmMs: 0, ResolveMs: 0, s.SensorKey), now);

                if (s.Enabled && !disconnected && s.Received > 0)
                {
                    if (s.EwmaLatencyMs > maxLatency)
                    {
                        maxLatency = s.EwmaLatencyMs;
                        laggingSensor = s.SensorKey;
                    }
                    received += s.Received;
                    missing += s.NetMissing;
                }
            }

            var latencyHigh = maxLatency > t.LatencyWarningMs;
            Evaluate(new Check(new(patient.PatientId, AlertType.DataLatency),
                latencyHigh, maxLatency > t.LatencyWarningMs * 0.8, AlertSeverity.Warning, Math.Round(maxLatency), t.LatencyWarningMs,
                $"Uçtan uca veri gecikmesi {F(maxLatency)} ms — eşik {F(t.LatencyWarningMs)} ms ({laggingSensor})",
                t.ConfirmSeconds * 1000, t.ResolveSeconds * 1000, laggingSensor), now);

            if (checkLoss)
            {
                _lossWindow.TryGetValue(patient.PatientId, out var prev);
                _lossWindow[patient.PatientId] = (received, missing);
                var dReceived = received - prev.Received;
                var dMissing = Math.Max(0, missing - prev.Missing);
                if (dReceived + dMissing > 0 && prev.Received > 0)
                {
                    var lossPct = 100.0 * dMissing / (dReceived + dMissing);
                    Evaluate(new Check(new(patient.PatientId, AlertType.PacketLoss),
                        lossPct > t.PacketLossWarningPercent, lossPct > t.PacketLossWarningPercent * 0.5,
                        AlertSeverity.Warning, Math.Round(lossPct, 1), t.PacketLossWarningPercent,
                        $"Son 5 sn'de tahmini paket kaybı %{F(lossPct)} — eşik %{F(t.PacketLossWarningPercent)}",
                        ConfirmMs: 0, ResolveMs: 5000), now);
                }
            }
        }
    }

    // ------------------------------------------------------------------ durum makinesi

    public void Evaluate(in Check c, double now)
    {
        var state = _states.GetOrAdd(c.Key, _ => new ConditionState());
        AlertEvent? evt = null;

        lock (state.Gate)
        {
            var condition = state.Active is null ? c.Triggered : c.Sustained;
            if (condition)
            {
                state.FirstFalseMs = null;
                if (state.Active is null)
                {
                    state.FirstTrueMs ??= now;
                    if (now - state.FirstTrueMs.Value >= c.ConfirmMs)
                    {
                        state.Active = Create(c, now);
                        evt = new AlertEvent(AlertEventKind.Raised, state.Active);
                    }
                }
                else
                {
                    var escalate = c.Severity > state.Active.Severity;
                    state.Active = state.Active with
                    {
                        Severity = escalate ? c.Severity : state.Active.Severity,
                        Value = c.Value,
                        Message = escalate ? c.Message : state.Active.Message,
                    };
                    if (escalate) evt = new AlertEvent(AlertEventKind.Escalated, state.Active);
                }
            }
            else
            {
                state.FirstTrueMs = null;
                if (state.Active is not null)
                {
                    state.FirstFalseMs ??= now;
                    if (now - state.FirstFalseMs.Value >= c.ResolveMs)
                    {
                        evt = new AlertEvent(AlertEventKind.Resolved, state.Active with { ResolvedAtMs = now, Value = c.Value });
                        state.Active = null;
                        state.FirstFalseMs = null;
                    }
                }
            }
        }

        if (evt is not null) Emit(evt);
    }

    private AlertDto Create(in Check c, double now)
    {
        var d = _live.Get(c.Key.PatientId)?.Descriptor;
        var technical = c.Key.Type is AlertType.SensorDisconnected or AlertType.DataLatency or AlertType.PacketLoss;
        return new AlertDto(
            Guid.NewGuid().ToString("N"),
            c.Key.PatientId,
            d?.Name ?? $"Hasta {c.Key.PatientId}",
            d?.Bed ?? "-",
            c.Key.SensorId == 0 ? null : c.Key.SensorId,
            c.SensorKey,
            c.Key.Type,
            c.Severity,
            technical ? "technical" : "vital",
            c.Message,
            c.Value,
            c.Threshold,
            now,
            null,
            null,
            false);
    }

    private void Emit(AlertEvent e)
    {
        if (e.Kind == AlertEventKind.Raised) _metrics.AlertRaised();
        if (e.Kind == AlertEventKind.Resolved) _metrics.AlertResolved();
        _sink.Publish(e);
    }

    // ------------------------------------------------------------------ yönetim

    public IReadOnlyList<AlertDto> Active()
    {
        var list = new List<AlertDto>();
        foreach (var s in _states.Values)
        {
            lock (s.Gate)
            {
                if (s.Active is not null) list.Add(s.Active);
            }
        }
        return list.OrderByDescending(a => a.Severity).ThenByDescending(a => a.RaisedAtMs).ToList();
    }

    public bool Acknowledge(string id)
    {
        foreach (var s in _states.Values)
        {
            AlertEvent? evt = null;
            lock (s.Gate)
            {
                if (s.Active?.Id == id)
                {
                    s.Active = s.Active with { AcknowledgedAtMs = _clock.NowMs };
                    evt = new AlertEvent(AlertEventKind.Acknowledged, s.Active);
                }
            }
            if (evt is not null)
            {
                Emit(evt);
                return true;
            }
        }
        return false;
    }

    /// <summary>Hasta kaldırıldığında tüm açık uyarılarını kapatır.</summary>
    public void ClearPatient(int patientId) => ClearWhere(k => k.PatientId == patientId);

    /// <summary>Sensör kapatıldığında/kaldırıldığında ona bağlı kopma uyarısını kapatır.</summary>
    public void ClearSensor(int patientId, int sensorId) =>
        ClearWhere(k => k.PatientId == patientId && k.SensorId == sensorId);

    private void ClearWhere(Func<AlertKey, bool> predicate)
    {
        var now = _clock.NowMs;
        foreach (var key in _states.Keys.Where(predicate).ToList())
        {
            if (!_states.TryRemove(key, out var s)) continue;
            AlertEvent? evt = null;
            lock (s.Gate)
            {
                if (s.Active is not null) evt = new AlertEvent(AlertEventKind.Resolved, s.Active with { ResolvedAtMs = now });
                s.Active = null;
            }
            if (evt is not null) Emit(evt);
        }
    }

    private static string F(double v) => v.ToString(Math.Abs(v) >= 100 ? "0" : "0.#", CultureInfo.InvariantCulture);
}

/// <summary>
/// Bekçi (watchdog) servisi: 500 ms'de bir sensörlerin sessizliğini, gecikmesini ve kayıp oranını denetler.
/// Paket gelmeyen bir sensör, işleme hattında hiçbir olay üretmez; kopmayı ancak zaman temelli
/// bir denetleyici fark edebilir.
/// </summary>
public sealed class AlertWatchdog : BackgroundService
{
    private readonly AlertEngine _engine;
    private readonly IClock _clock;
    private readonly ILogger<AlertWatchdog> _logger;

    public AlertWatchdog(AlertEngine engine, IClock clock, ILogger<AlertWatchdog> logger)
    {
        _engine = engine;
        _clock = clock;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { _engine.RunWatchdog(_clock.NowMs); }
                catch (Exception ex) { _logger.LogError(ex, "Bekçi denetimi başarısız"); }
            }
        }
        catch (OperationCanceledException) { }
    }
}
