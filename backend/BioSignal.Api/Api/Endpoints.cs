using System.Runtime.InteropServices;
using BioSignal.Api.Alerts;
using BioSignal.Api.Data;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.Network;
using BioSignal.Api.Persistence;
using BioSignal.Api.Pipeline;
using BioSignal.Api.Services;
using BioSignal.Api.Simulation;
using BioSignal.Api.State;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BioSignal.Api.Api;

public static class Endpoints
{
    private static readonly double StartedAtMs = SystemClock.Instance.NowMs;

    public static void MapBioSignalApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // ------------------------------------------------------------------ sistem
        api.MapGet("/system/info", (IOptions<SimulationOptions> o, DatabaseLocation db, PacketDispatcher d, IngestChannel ingest) =>
        {
            var opt = o.Value;
            return new SystemInfoDto(
                typeof(Endpoints).Assembly.GetName().Version?.ToString(3) ?? "1.0.0",
                Environment.ProcessorCount,
                RuntimeInformation.FrameworkDescription,
                RuntimeInformation.OSDescription,
                ingest.Capacity, d.PartitionCount, d.PartitionCapacity, opt.PersistenceQueueCapacity,
                SensorCatalog.EcgSampleRateHz, opt.MaxPatients, StartedAtMs, db.FilePath,
                Enum.GetValues<PatientScenario>().Select(s =>
                {
                    var t = ScenarioCatalog.Targets(s);
                    return new ScenarioInfo(s, ScenarioCatalog.Label(s), t.HeartRate, t.SpO2, t.Temperature, t.Respiration);
                }).ToList(),
                SensorCatalog.All.Select(t => new SensorTypeInfo(t, SensorCatalog.Label(t), SensorCatalog.Unit(t),
                    SensorCatalog.DefaultIntervalMs(t), SensorCatalog.Model(t))).ToList());
        });

        // ------------------------------------------------------------------ hastalar
        var patients = api.MapGroup("/patients");
        patients.MapGet("/", (PatientService s, bool? live, CancellationToken ct) => s.ListAsync(live ?? true, ct));
        patients.MapGet("/{id:int}", (int id, PatientService s, CancellationToken ct) => s.GetAsync(id, ct));
        patients.MapPost("/", async (CreatePatientRequest req, PatientService s, CancellationToken ct) =>
        {
            var created = await s.CreateAsync(req, ct);
            return Results.Created($"/api/patients/{created.Id}", created);
        });
        patients.MapDelete("/{id:int}", async (int id, PatientService s, CancellationToken ct) =>
        {
            await s.DischargeAsync(id, ct);
            return Results.NoContent();
        });
        patients.MapPut("/{id:int}/scenario", (int id, ScenarioRequest req, PatientService s, CancellationToken ct) =>
            s.SetScenarioAsync(id, req.Scenario, ct));
        patients.MapPost("/{id:int}/sensors", (int id, AddSensorRequest req, PatientService s, CancellationToken ct) =>
            s.AddSensorAsync(id, req.Type, ct));
        patients.MapPut("/{id:int}/sensors/{sensorId:int}", (int id, int sensorId, SensorToggleRequest req, PatientService s, CancellationToken ct) =>
            s.SetSensorEnabledAsync(id, sensorId, req.Enabled, ct));
        patients.MapDelete("/{id:int}/sensors/{sensorId:int}", (int id, int sensorId, PatientService s, CancellationToken ct) =>
            s.RemoveSensorAsync(id, sensorId, ct));
        patients.MapGet("/{id:int}/rr", (int id, LiveStateStore live) =>
        {
            var p = live.Get(id) ?? throw new NotFoundException($"Aktif hasta bulunamadı: {id}");
            return p.RecentRr().Select(r => new { sampleIndex = r.SampleIndex, ms = Math.Round(r.Milliseconds, 1) });
        });

        api.MapPost("/fleet", (FleetRequest req, PatientService s, CancellationToken ct) => s.SetFleetSizeAsync(req.Size, ct));

        // ------------------------------------------------------------------ sensör motoru
        api.MapGet("/sensors", (SensorEngine engine, LiveViewBuilder view) => view.BuildSensorTable(engine.Simulations));
        api.MapGet("/sensors/packets", (PacketTap tap, int? limit) => tap.Latest(Math.Clamp(limit ?? 80, 1, 256)));

        // ------------------------------------------------------------------ uyarılar
        var alerts = api.MapGroup("/alerts");
        alerts.MapGet("/active", (AlertEngine engine) => engine.Active());
        alerts.MapGet("/history", async (BioSignalDbContext db, int? patientId, string? type, string? severity, string? category,
            long? fromMs, long? toMs, int? page, int? pageSize, bool? includeSeed, CancellationToken ct) =>
        {
            var q = db.Alerts.AsNoTracking().AsQueryable();
            if (patientId is not null) q = q.Where(a => a.PatientId == patientId);
            if (Enum.TryParse<AlertType>(type, true, out var t)) q = q.Where(a => a.Type == t);
            if (Enum.TryParse<AlertSeverity>(severity, true, out var sev)) q = q.Where(a => a.Severity == sev);
            if (category is "vital" or "technical") q = q.Where(a => a.Category == category);
            if (fromMs is not null) q = q.Where(a => a.RaisedAtMs >= fromMs);
            if (toMs is not null) q = q.Where(a => a.RaisedAtMs <= toMs);
            if (includeSeed == false) q = q.Where(a => !a.IsSeed);

            var size = Math.Clamp(pageSize ?? 50, 1, 200);
            var pg = Math.Max(1, page ?? 1);
            var total = await q.CountAsync(ct);
            var items = await q.OrderByDescending(a => a.RaisedAtMs).Skip((pg - 1) * size).Take(size).ToListAsync(ct);
            return new { items = items.Select(ToDto), total, page = pg, pageSize = size };
        });
        alerts.MapGet("/stats", async (BioSignalDbContext db, long? fromMs, CancellationToken ct) =>
        {
            var from = fromMs ?? (long)SystemClock.Instance.NowMs - 24 * 3_600_000L;
            var rows = await db.Alerts.AsNoTracking().Where(a => a.RaisedAtMs >= from)
                .GroupBy(a => new { a.Type, a.Severity })
                .Select(g => new { g.Key.Type, g.Key.Severity, Count = g.Count() })
                .ToListAsync(ct);
            return rows.Select(r => new { type = r.Type, severity = r.Severity, count = r.Count });
        });
        alerts.MapPost("/{id}/ack", async (string id, AlertEngine engine, BioSignalDbContext db, CancellationToken ct) =>
        {
            if (engine.Acknowledge(id)) return Results.NoContent();
            var rec = await db.Alerts.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Uyarı bulunamadı.");
            rec.AcknowledgedAtMs ??= (long)SystemClock.Instance.NowMs;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        alerts.MapGet("/thresholds", (AlertThresholdStore store) => store.Current);
        alerts.MapPut("/thresholds", (AlertThresholds next, AlertThresholdStore store, ILogger<AlertThresholdStore> log) =>
        {
            var errors = next.Validate().ToList();
            if (errors.Count > 0) throw new BadRequestException(string.Join(" ", errors));
            store.Update(next);
            log.LogInformation("Uyarı eşikleri güncellendi: {@Thresholds}", next);
            return next;
        });
        alerts.MapPost("/thresholds/reset", (AlertThresholdStore store, IOptions<AlertThresholds> defaults) =>
        {
            store.Update(defaults.Value);
            return defaults.Value;
        });

        // ------------------------------------------------------------------ ağ arıza simülatörü
        var net = api.MapGroup("/network");
        net.MapGet("/", (NetworkFaultSimulator sim) => NetworkView(sim));
        net.MapPut("/", (NetworkConditions c, NetworkFaultSimulator sim) =>
        {
            var errors = c.Validate().ToList();
            if (errors.Count > 0) throw new BadRequestException(string.Join(" ", errors));
            sim.SetConditions(c);
            return NetworkView(sim);
        });
        net.MapPost("/presets/{name}", (string name, NetworkFaultSimulator sim) =>
        {
            if (!NetworkFaultSimulator.Presets.TryGetValue(name, out var preset)) throw new NotFoundException($"Ön ayar bulunamadı: {name}");
            sim.SetConditions(preset, name);
            return NetworkView(sim);
        });
        net.MapGet("/links", (NetworkFaultSimulator sim, IClock clock, LiveStateStore live) =>
        {
            var now = clock.NowMs;
            return sim.Links.OrderBy(l => l.PatientId).ThenBy(l => l.SensorKey).Select(l => new
            {
                sensorId = l.SensorId,
                sensorKey = l.SensorKey,
                patientId = l.PatientId,
                patientName = live.Get(l.PatientId)?.Descriptor.Name,
                status = l.Status(now).ToString(),
                outageRemainingMs = Math.Max(0, l.OutageUntilMs - now),
                sent = l.SentCount,
                dropped = l.DroppedCount,
            });
        });
        net.MapPut("/links/{sensorId:int}", (int sensorId, LinkDisconnectRequest req, NetworkFaultSimulator sim) =>
            sim.SetManualDisconnect(sensorId, req.Disconnected) ? Results.NoContent() : throw new NotFoundException("Bağlantı bulunamadı."));
        net.MapPut("/patients/{patientId:int}", (int patientId, LinkDisconnectRequest req, NetworkFaultSimulator sim) =>
        {
            var links = sim.Links.Where(l => l.PatientId == patientId).ToList();
            if (links.Count == 0) throw new NotFoundException("Bu hastaya ait bağlantı yok.");
            foreach (var l in links) l.ManualDisconnect = req.Disconnected;
            return Results.NoContent();
        });
        net.MapPost("/reconnect-all", (NetworkFaultSimulator sim) =>
        {
            sim.ReconnectAll();
            return Results.NoContent();
        });

        // ------------------------------------------------------------------ geçmiş
        api.MapGet("/history", async (HistoryRepository repo, int patientId, long? fromMs, long? toMs, string? types, int? maxPoints, CancellationToken ct) =>
        {
            var (from, to) = Range(fromMs, toMs);
            return await repo.QueryAsync(patientId, from, to, ParseTypes(types), maxPoints ?? 600, ct);
        });
        api.MapGet("/history/bounds", (HistoryRepository repo, int patientId, CancellationToken ct) => repo.BoundsAsync(patientId, ct));
        api.MapGet("/history/export.csv", async (HttpContext http, HistoryRepository repo, BioSignalDbContext db, int patientId,
            long? fromMs, long? toMs, string? types, ILogger<HistoryRepository> log) =>
        {
            var (from, to) = Range(fromMs, toMs);
            var code = await db.Patients.Where(p => p.Id == patientId).Select(p => p.Code).FirstOrDefaultAsync(http.RequestAborted)
                       ?? throw new NotFoundException($"Hasta bulunamadı: {patientId}");
            http.Response.ContentType = "text/csv; charset=utf-8";
            http.Response.Headers.ContentDisposition =
                $"attachment; filename=\"biosignal-{code}-{TimeFormat.FromUnixMs(from):yyyyMMdd-HHmm}.csv\"";
            var rows = await repo.ExportCsvAsync(http.Response.Body, patientId, from, to, ParseTypes(types), http.RequestAborted);
            log.LogInformation("CSV dışa aktarma: hasta {Patient}, {Rows} satır", code, rows);
        });

        // ------------------------------------------------------------------ performans
        api.MapGet("/metrics/current", (MetricsSampler s) => s.Latest);
        api.MapGet("/metrics/history", (MetricsSampler s, int? seconds) => s.History(Math.Clamp(seconds ?? 300, 10, MetricsSampler.HistorySize)));
        api.MapGet("/metrics/processing-load", (ProcessingLoad load) => new { microseconds = load.Microseconds });
        api.MapPut("/metrics/processing-load", (ProcessingLoadRequest req, ProcessingLoad load) =>
        {
            if (req.Microseconds is < 0 or > 20_000) throw new BadRequestException("Yapay yük 0–20000 µs aralığında olmalı.");
            load.Microseconds = req.Microseconds;
            return new { microseconds = load.Microseconds };
        });
    }

    private static object NetworkView(NetworkFaultSimulator sim) => new
    {
        conditions = sim.Conditions,
        preset = sim.Preset,
        presets = NetworkFaultSimulator.Presets.Select(kv => new { name = kv.Key, conditions = kv.Value }),
        inFlight = sim.InFlight,
    };

    private static (long From, long To) Range(long? fromMs, long? toMs)
    {
        var to = toMs ?? (long)SystemClock.Instance.NowMs;
        var from = fromMs ?? to - 3_600_000L;
        if (from >= to) throw new BadRequestException("Başlangıç zamanı bitişten önce olmalı.");
        if (to - from > 7L * 24 * 3_600_000) throw new BadRequestException("Zaman aralığı en fazla 7 gün olabilir.");
        return (from, to);
    }

    private static List<SensorType> ParseTypes(string? types)
    {
        if (string.IsNullOrWhiteSpace(types)) return HistoryRepository.VitalTypes.ToList();
        var list = new List<SensorType>();
        foreach (var part in types.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Enum.TryParse<SensorType>(part, true, out var t) || t == SensorType.Ecg)
                throw new BadRequestException($"Geçersiz ölçüm türü: {part}");
            list.Add(t);
        }
        return list;
    }

    private static AlertDto ToDto(AlertRecord a) => new(a.Id, a.PatientId, a.PatientName, a.Bed, a.SensorId, a.SensorKey, a.Type,
        a.Severity, a.Category, a.Message, a.Value, a.Threshold, a.RaisedAtMs, a.ResolvedAtMs, a.AcknowledgedAtMs, a.IsSeed);
}
