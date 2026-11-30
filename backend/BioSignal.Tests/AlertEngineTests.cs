using BioSignal.Api.Alerts;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.State;

namespace BioSignal.Tests;

public class AlertEngineTests
{
    private readonly ManualClock _clock = new();
    private readonly InMemoryAlertSink _sink = new();
    private readonly LiveStateStore _live = new();
    private readonly AlertThresholdStore _thresholds = new(new AlertThresholds());
    private readonly AlertEngine _engine;
    private readonly PatientDescriptor _patient = TestPipeline.Patient(7);

    public AlertEngineTests()
    {
        _engine = new AlertEngine(_thresholds, _sink, _live, new PipelineMetrics(), _clock);
        _live.Register(_patient, _clock.NowMs);
    }

    /// <summary>Her saniye bir ölçüm gönderir.</summary>
    private void Feed(SensorType type, params float[] values)
    {
        foreach (var v in values)
        {
            _engine.EvaluateVital(_patient.Id, type, v, _clock.NowMs);
            _clock.Advance(1000);
        }
    }

    [Fact]
    public void SustainedLowSpO2_RaisesAlert_OnlyAfterConfirmWindow()
    {
        Feed(SensorType.SpO2, 90, 90, 90);
        Assert.Empty(_engine.Active());              // 0., 1., 2. sn — henüz 3 sn dolmadı
        Feed(SensorType.SpO2, 90);
        var alert = Assert.Single(_engine.Active());
        Assert.Equal(AlertType.LowSpO2, alert.Type);
        Assert.Equal(AlertSeverity.Warning, alert.Severity);
        Assert.Equal("Test 7", alert.PatientName);
        Assert.Contains(_sink.Events, e => e.Kind == AlertEventKind.Raised);
    }

    [Fact]
    public void TransientSpike_DoesNotRaiseAlert()
    {
        Feed(SensorType.HeartRate, 75, 140, 76, 141, 74, 77);
        Assert.Empty(_engine.Active());
        Assert.Empty(_sink.Events);
    }

    [Fact]
    public void Alert_EscalatesToCritical_WhenCriticalThresholdCrossed()
    {
        Feed(SensorType.SpO2, 90, 90, 90, 90);
        Feed(SensorType.SpO2, 86);
        var a = Assert.Single(_engine.Active());
        Assert.Equal(AlertSeverity.Critical, a.Severity);
        Assert.Contains(_sink.Events, e => e.Kind == AlertEventKind.Escalated);
    }

    [Fact]
    public void Hysteresis_PreventsFlapping_AroundThreshold()
    {
        Feed(SensorType.SpO2, 90, 90, 90, 90);
        Assert.Single(_engine.Active());
        // 92 eşiğin hemen üstü ama histerezis payı (1) içinde: uyarı açık kalmalı.
        Feed(SensorType.SpO2, 92.5f, 92.5f, 92.5f, 92.5f, 92.5f, 92.5f, 92.5f);
        Assert.Single(_engine.Active());
        // Gerçekten düzeldi: 5 sn sonra kapanır.
        Feed(SensorType.SpO2, 96, 96, 96, 96, 96);
        Assert.Single(_engine.Active());
        Feed(SensorType.SpO2, 96);
        Assert.Empty(_engine.Active());
        Assert.Contains(_sink.Events, e => e.Kind == AlertEventKind.Resolved && e.Alert.ResolvedAtMs is not null);
    }

    [Fact]
    public void Tachycardia_And_Bradycardia_AreIndependent()
    {
        Feed(SensorType.HeartRate, 160, 160, 160, 160);
        var a = Assert.Single(_engine.Active());
        Assert.Equal(AlertType.Tachycardia, a.Type);
        Assert.Equal(AlertSeverity.Critical, a.Severity);
    }

    [Fact]
    public void Watchdog_RaisesSensorDisconnected_WhenSensorGoesSilent_AndResolvesOnData()
    {
        var hr = _patient.Sensors.First(s => s.Type == SensorType.HeartRate);
        var state = _live.Get(_patient.Id)!.Sensors[hr.Id];
        state.Observe(1, _clock.NowMs, _clock.NowMs, 1, out _);

        _clock.Advance(2000);
        _engine.RunWatchdog(_clock.NowMs);
        Assert.DoesNotContain(_engine.Active(), a => a.Type == AlertType.SensorDisconnected && a.SensorId == hr.Id);

        _clock.Advance(2000);                       // 4 sn sessizlik > 3 sn zaman aşımı
        _engine.RunWatchdog(_clock.NowMs);
        var a = Assert.Single(_engine.Active(), x => x.Type == AlertType.SensorDisconnected && x.SensorId == hr.Id);
        Assert.Equal(AlertSeverity.Critical, a.Severity);
        Assert.Equal("technical", a.Category);

        state.Observe(2, _clock.NowMs, _clock.NowMs, 1, out _);
        _engine.RunWatchdog(_clock.NowMs);
        Assert.DoesNotContain(_engine.Active(), x => x.Type == AlertType.SensorDisconnected && x.SensorId == hr.Id);
    }

    [Fact]
    public void DisabledSensor_NeverRaisesDisconnectAlert()
    {
        var temp = _live.Get(_patient.Id)!.Sensors.Values.First(s => s.Type == SensorType.Temperature);
        temp.Enabled = false;
        _clock.Advance(60_000);
        _engine.RunWatchdog(_clock.NowMs);
        Assert.DoesNotContain(_engine.Active(), a => a.SensorId == temp.SensorId);
    }

    [Fact]
    public void Watchdog_RaisesDataLatency_WhenEwmaLatencyHigh()
    {
        foreach (var s in _live.Get(_patient.Id)!.Sensors.Values) s.Enabled = false;
        var spo2 = _live.Get(_patient.Id)!.Sensors.Values.First(s => s.Type == SensorType.SpO2);
        spo2.Enabled = true;
        for (var i = 1; i <= 6; i++)
        {
            spo2.Observe(i, _clock.NowMs - 1500, _clock.NowMs, 1500, out _);
            _engine.RunWatchdog(_clock.NowMs);
            _clock.Advance(1000);
        }
        Assert.Contains(_engine.Active(), a => a.Type == AlertType.DataLatency);
    }

    [Fact]
    public void ThresholdUpdate_TakesEffectImmediately()
    {
        _thresholds.Update(_thresholds.Current with { SpO2Warning = 97, SpO2Critical = 93 });
        Feed(SensorType.SpO2, 95, 95, 95, 95);
        Assert.Single(_engine.Active());
        Assert.Contains(new AlertThresholds { SpO2Critical = 95, SpO2Warning = 90 }.Validate(), e => e.Contains("SpO₂"));
    }

    [Fact]
    public void Acknowledge_And_ClearPatient()
    {
        Feed(SensorType.SpO2, 85, 85, 85, 85);
        var a = Assert.Single(_engine.Active());
        Assert.True(_engine.Acknowledge(a.Id));
        Assert.NotNull(Assert.Single(_engine.Active()).AcknowledgedAtMs);
        Assert.False(_engine.Acknowledge("yok"));

        _engine.ClearPatient(_patient.Id);
        Assert.Empty(_engine.Active());
        Assert.Equal(AlertEventKind.Resolved, _sink.Events.Last().Kind);
    }

    [Fact]
    public async Task ConcurrentEvaluation_ProducesExactlyOneAlertPerCondition()
    {
        // Aynı koşul birçok iş parçacığından aynı anda değerlendirilse de tek uyarı açılmalı.
        var engine = new AlertEngine(_thresholds, _sink, _live, new PipelineMetrics(), _clock);
        var t0 = _clock.NowMs;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(w => Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++) engine.EvaluateVital(_patient.Id, SensorType.SpO2, 80, t0 + i * 10);
        })));
        Assert.Single(engine.Active());
        Assert.Single(_sink.Events, e => e.Kind == AlertEventKind.Raised);
    }
}
