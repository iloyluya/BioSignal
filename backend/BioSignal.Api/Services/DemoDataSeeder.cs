using BioSignal.Api.Alerts;
using BioSignal.Api.Data;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.Persistence;
using BioSignal.Api.Pipeline;
using BioSignal.Api.Simulation;
using BioSignal.Api.State;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BioSignal.Api.Services;

/// <summary>
/// İlk çalıştırmada örnek veriyi oluşturur:
/// <list type="bullet">
/// <item>Farklı senaryolarda 8 sanal hasta ve her birine 5 sanal sensör,</item>
/// <item>Geçmiş Veri Görüntüleyici için son 6 saatin 10 sn çözünürlüklü ölçümleri (IsSeed = 1),</item>
/// <item>Bu geçmiş üzerinde <em>gerçek uyarı motoru</em> çalıştırılarak üretilen geçmiş uyarılar.</item>
/// </list>
/// Tüm kayıtlar "örnek/simüle" olarak işaretlenir.
/// </summary>
public sealed class DemoDataSeeder
{
    private readonly BioSignalDbContext _db;
    private readonly DatabaseLocation _location;
    private readonly AlertThresholdStore _thresholds;
    private readonly SimulationOptions _options;
    private readonly ILogger<DemoDataSeeder> _logger;

    public DemoDataSeeder(BioSignalDbContext db, DatabaseLocation location, AlertThresholdStore thresholds,
        IOptions<SimulationOptions> options, ILogger<DemoDataSeeder> logger)
    {
        _db = db;
        _location = location;
        _thresholds = thresholds;
        _options = options.Value;
        _logger = logger;
    }

    public async Task SeedAsync(CancellationToken ct)
    {
        if (await _db.Patients.AnyAsync(ct)) return;

        var now = (long)SystemClock.Instance.NowMs;
        var count = Math.Clamp(_options.InitialPatients, 0, _options.MaxPatients);
        var historyHours = _options.SeedHistory ? Math.Clamp(_options.SeedHistoryHours, 1, 23) : 0;
        var patients = new List<Patient>();
        for (var n = 1; n <= count; n++)
        {
            var p = PatientFactory.Create(n, null, null, null, null, PatientFactory.DemoScenario(n), SensorCatalog.All, isDemo: true,
                now - historyHours * 3_600_000L);
            patients.Add(p);
        }
        _db.Patients.AddRange(patients);
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("{Count} örnek sanal hasta oluşturuldu", patients.Count);

        if (historyHours > 0)
        {
            var (rows, alerts) = await Task.Run(() => GenerateHistory(patients, now, historyHours), ct);
            _db.Alerts.AddRange(alerts);
            await _db.SaveChangesAsync(ct);
            _logger.LogInformation("Geçmiş veri üretildi: {Rows} ölçüm, {Alerts} geçmiş uyarı ({Hours} saat)", rows, alerts.Count, historyHours);
        }
    }

    /// <summary>Hasta başına senaryo zaman çizelgesi — geçmişe çeşitlilik katan "olaylar".</summary>
    internal static PatientScenario ScenarioAt(int number, PatientScenario current, double hoursAgo) => number switch
    {
        1 when hoursAgo is > 2.6 and < 3.05 => PatientScenario.Hypoxemia,
        2 when hoursAgo > 2 => PatientScenario.Normal,
        4 when hoursAgo > 0.85 => PatientScenario.Normal,
        5 when hoursAgo > 5 => PatientScenario.Normal,
        7 when hoursAgo is > 3.5 and < 4.6 => PatientScenario.Fever,
        8 when hoursAgo is > 1.2 and < 1.45 => PatientScenario.Tachycardia,
        _ => current,
    };

    private (long Rows, List<AlertRecord> Alerts) GenerateHistory(List<Patient> patients, long nowMs, int hours)
    {
        var step = Math.Clamp(_options.SeedHistoryStepSeconds, 1, 60) * 1000L;
        var start = nowMs - hours * 3_600_000L;
        var types = HistoryRepository.VitalTypes;

        // Geçmiş uyarıları üretmek için gerçek uyarı motoru, elle ilerletilen saatle çalıştırılır.
        var clock = new ManualClock(start);
        var sink = new InMemoryAlertSink();
        var live = new LiveStateStore();
        var engine = new AlertEngine(_thresholds, sink, live, new PipelineMetrics(), clock);
        foreach (var p in patients) live.Register(PatientMapper.ToDescriptor(p), start);

        using var writer = new SqliteReadingWriter(_location.ConnectionString);
        var batch = new List<ReadingRow>(8192);
        long total = 0;
        var rng = new Random(2026);

        foreach (var p in patients)
        {
            var number = PatientFactory.NumberFromCode(p.Code);
            var model = new PhysiologyModel(ScenarioAt(number, p.Scenario, hours), number * 977, start);
            var sensorIds = p.Sensors.ToDictionary(s => s.Type, s => s.Id);
            long seq = 0;

            for (var t = start; t <= nowMs; t += step)
            {
                var hoursAgo = (nowMs - t) / 3_600_000.0;
                var scenario = ScenarioAt(number, p.Scenario, hoursAgo);
                if (scenario != model.Scenario) model.SetScenario(scenario);
                var v = model.Sample(t);
                seq++;
                foreach (var type in types)
                {
                    if (!sensorIds.TryGetValue(type, out var sid)) continue;
                    var value = type switch
                    {
                        SensorType.HeartRate => MathF.Round((float)(v.HeartRate + PhysiologyModel.Gaussian(rng))),
                        SensorType.SpO2 => MathF.Round((float)Math.Clamp(v.SpO2 + PhysiologyModel.Gaussian(rng) * 0.4, 50, 100)),
                        SensorType.Temperature => MathF.Round((float)v.Temperature, 1),
                        _ => MathF.Round((float)v.Respiration),
                    };
                    var received = t + 15 + rng.Next(0, 60);
                    batch.Add(new ReadingRow(p.Id, sid, type, value, seq, t, received, received + 1));
                    engine.EvaluateVital(p.Id, type, value, t);
                }

                if (batch.Count >= 8000)
                {
                    total += writer.Write(batch, isSeed: true);
                    batch.Clear();
                }
            }
        }
        total += writer.Write(batch, isSeed: true);

        // Olayları (Raised/Escalated/Resolved) kimliğe göre tek kayda indir; açık kalanları "şimdi" kapat.
        var records = new Dictionary<string, AlertRecord>();
        foreach (var e in sink.Events)
        {
            var a = e.Alert;
            if (!records.TryGetValue(a.Id, out var r))
            {
                r = new AlertRecord
                {
                    Id = a.Id, PatientId = a.PatientId, PatientName = a.PatientName, Bed = a.Bed, Type = a.Type,
                    Category = a.Category, Message = a.Message, Value = a.Value, Threshold = a.Threshold,
                    RaisedAtMs = (long)a.RaisedAtMs, IsSeed = true,
                };
                records[a.Id] = r;
            }
            r.Severity = a.Severity > r.Severity ? a.Severity : r.Severity;
            if (e.Kind == AlertEventKind.Escalated) r.Message = a.Message;
            if (a.ResolvedAtMs is not null) r.ResolvedAtMs = (long)a.ResolvedAtMs.Value;
        }
        foreach (var r in records.Values)
        {
            r.ResolvedAtMs ??= nowMs - 1000;
            r.AcknowledgedAtMs = r.RaisedAtMs + 45_000;
        }
        return (total, records.Values.ToList());
    }
}

public static class DatabaseInitializer
{
    /// <summary>Migration'ları uygular, WAL kipini açar ve gerekirse örnek veriyi oluşturur.</summary>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var location = scope.ServiceProvider.GetRequiredService<DatabaseLocation>();
        Directory.CreateDirectory(location.Directory);

        var db = scope.ServiceProvider.GetRequiredService<BioSignalDbContext>();
        await db.Database.MigrateAsync(ct);
        // WAL: okuyucular (geçmiş sorguları, CSV) yazıcıyı (toplu ölçüm kaydı) bloklamaz.
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);

        await scope.ServiceProvider.GetRequiredService<DemoDataSeeder>().SeedAsync(ct);
    }
}
