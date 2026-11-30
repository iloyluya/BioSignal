using BioSignal.Api.Api;
using BioSignal.Api.Data;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Simulation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BioSignal.Api.Services;

/// <summary>
/// Hasta/sensör yönetimi. Değişiklik yapan tüm işlemler <see cref="SensorEngine.RunExclusiveAsync{T}"/>
/// içinde yürütülür: veritabanı güncellemesi ve çalışma zamanı değişikliği tek bir sıralı adımdır.
/// </summary>
public sealed class PatientService
{
    private readonly BioSignalDbContext _db;
    private readonly SensorEngine _engine;
    private readonly LiveViewBuilder _view;
    private readonly IClock _clock;
    private readonly SimulationOptions _options;

    public PatientService(BioSignalDbContext db, SensorEngine engine, LiveViewBuilder view, IClock clock, IOptions<SimulationOptions> options)
    {
        _db = db;
        _engine = engine;
        _view = view;
        _clock = clock;
        _options = options.Value;
    }

    public async Task<List<PatientDto>> ListAsync(bool includeLive, CancellationToken ct)
    {
        var patients = await _db.Patients.AsNoTracking().Include(p => p.Sensors)
            .Where(p => p.IsActive).OrderBy(p => p.Id).ToListAsync(ct);
        var live = includeLive ? _view.BuildAll().ToDictionary(l => l.Id) : new Dictionary<int, PatientLiveDto>();
        return patients.Select(p => ToDto(p, live.GetValueOrDefault(p.Id))).ToList();
    }

    public async Task<PatientDto> GetAsync(int id, CancellationToken ct)
    {
        var p = await _db.Patients.AsNoTracking().Include(x => x.Sensors).FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new NotFoundException($"Hasta bulunamadı: {id}");
        return ToDto(p, p.IsActive ? _view.BuildOne(id) : null);
    }

    public Task<PatientDto> CreateAsync(CreatePatientRequest req, CancellationToken ct)
    {
        var sensors = (req.Sensors is { Count: > 0 } ? req.Sensors : SensorCatalog.All.ToList()).Distinct().ToList();
        if (req.Name is { Length: > 60 }) throw new BadRequestException("Ad en fazla 60 karakter olabilir.");
        if (req.Bed is { Length: > 12 }) throw new BadRequestException("Yatak etiketi en fazla 12 karakter olabilir.");
        if (req.Ward is { Length: > 40 }) throw new BadRequestException("Servis adı en fazla 40 karakter olabilir.");
        if (req.Age is < 0 or > 120) throw new BadRequestException("Yaş 0–120 aralığında olmalı.");
        if (!Enum.IsDefined(req.Scenario)) throw new BadRequestException("Geçersiz senaryo.");
        if (sensors.Any(s => !Enum.IsDefined(s))) throw new BadRequestException("Geçersiz sensör türü.");

        return _engine.RunExclusiveAsync(async engineCt =>
        {
            var active = await _db.Patients.CountAsync(p => p.IsActive, engineCt);
            if (active >= _options.MaxPatients)
                throw new BadRequestException($"En fazla {_options.MaxPatients} aktif sanal hasta izlenebilir.");

            var number = await NextNumberAsync(engineCt);
            var patient = PatientFactory.Create(number, req.Name, req.Bed, req.Ward, req.Age, req.Scenario, sensors,
                isDemo: false, (long)_clock.NowMs);
            _db.Patients.Add(patient);
            await _db.SaveChangesAsync(engineCt);
            _engine.StartPatient(PatientMapper.ToDescriptor(patient));
            return ToDto(patient, _view.BuildOne(patient.Id));
        }, ct);
    }

    public Task DischargeAsync(int id, CancellationToken ct) =>
        _engine.RunExclusiveAsync(async engineCt =>
        {
            var p = await _db.Patients.FirstOrDefaultAsync(x => x.Id == id && x.IsActive, engineCt)
                    ?? throw new NotFoundException($"Aktif hasta bulunamadı: {id}");
            p.IsActive = false;
            p.DischargedAtMs = (long)_clock.NowMs;
            await _db.SaveChangesAsync(engineCt);
            await _engine.StopPatientAsync(id);
            return true;
        }, ct);

    public Task<PatientDto> SetScenarioAsync(int id, PatientScenario scenario, CancellationToken ct)
    {
        if (!Enum.IsDefined(scenario)) throw new BadRequestException("Geçersiz senaryo.");
        return _engine.RunExclusiveAsync(async engineCt =>
        {
            var p = await LoadActiveAsync(id, engineCt);
            p.Scenario = scenario;
            await _db.SaveChangesAsync(engineCt);
            _engine.SetScenario(id, scenario);
            return ToDto(p, _view.BuildOne(id));
        }, ct);
    }

    public Task<PatientDto> SetSensorEnabledAsync(int patientId, int sensorId, bool enabled, CancellationToken ct) =>
        _engine.RunExclusiveAsync(async engineCt =>
        {
            var p = await LoadActiveAsync(patientId, engineCt);
            var s = p.Sensors.FirstOrDefault(x => x.Id == sensorId && !x.IsRemoved)
                    ?? throw new NotFoundException($"Sensör bulunamadı: {sensorId}");
            s.Enabled = enabled;
            await _db.SaveChangesAsync(engineCt);
            _engine.SetSensorEnabled(patientId, sensorId, enabled);
            return ToDto(p, _view.BuildOne(patientId));
        }, ct);

    public Task<PatientDto> AddSensorAsync(int patientId, SensorType type, CancellationToken ct)
    {
        if (!Enum.IsDefined(type)) throw new BadRequestException("Geçersiz sensör türü.");
        return _engine.RunExclusiveAsync(async engineCt =>
        {
            var p = await LoadActiveAsync(patientId, engineCt);
            if (p.Sensors.Any(s => s.Type == type && !s.IsRemoved))
                throw new BadRequestException($"Bu hastada zaten bir {SensorCatalog.Label(type)} sensörü var.");
            var generation = p.Sensors.Count(s => s.Type == type) + 1;
            var sensor = PatientFactory.NewSensor(p.Code, type, generation, (long)_clock.NowMs);
            p.Sensors.Add(sensor);
            await _db.SaveChangesAsync(engineCt);
            _engine.AddSensor(patientId, new SensorDescriptor(sensor.Id, sensor.SensorKey, sensor.Type, sensor.IntervalMs, sensor.Enabled));
            return ToDto(p, _view.BuildOne(patientId));
        }, ct);
    }

    public Task<PatientDto> RemoveSensorAsync(int patientId, int sensorId, CancellationToken ct) =>
        _engine.RunExclusiveAsync(async engineCt =>
        {
            var p = await LoadActiveAsync(patientId, engineCt);
            var s = p.Sensors.FirstOrDefault(x => x.Id == sensorId && !x.IsRemoved)
                    ?? throw new NotFoundException($"Sensör bulunamadı: {sensorId}");
            // Geçmiş ölçümler sensör kimliğine bağlı kaldığı için satır silinmez, işaretlenir.
            s.IsRemoved = true;
            s.Enabled = false;
            await _db.SaveChangesAsync(engineCt);
            await _engine.RemoveSensorAsync(patientId, sensorId);
            return ToDto(p, _view.BuildOne(patientId));
        }, ct);

    /// <summary>
    /// Filo modu: aktif hasta sayısını hedefe getirir. Eksikse otomatik sanal hastalar eklenir,
    /// fazlaysa en son eklenen hastalar taburcu edilir. Tek komut içinde yürüdüğü için atomiktir.
    /// </summary>
    public Task<FleetResult> SetFleetSizeAsync(int size, CancellationToken ct)
    {
        if (size < 1 || size > _options.MaxPatients)
            throw new BadRequestException($"Filo boyutu 1–{_options.MaxPatients} aralığında olmalı.");

        return _engine.RunExclusiveAsync(async engineCt =>
        {
            var active = await _db.Patients.Include(p => p.Sensors).Where(p => p.IsActive).OrderBy(p => p.Id).ToListAsync(engineCt);
            var before = active.Count;
            int added = 0, removed = 0;
            var now = (long)_clock.NowMs;

            if (before < size)
            {
                var number = await NextNumberAsync(engineCt);
                var created = new List<Patient>();
                for (var i = 0; i < size - before; i++, number++)
                {
                    var p = PatientFactory.Create(number, null, null, null, null, PatientFactory.FleetScenario(number),
                        SensorCatalog.All, isDemo: true, now);
                    created.Add(p);
                }
                _db.Patients.AddRange(created);
                await _db.SaveChangesAsync(engineCt);
                foreach (var p in created) _engine.StartPatient(PatientMapper.ToDescriptor(p));
                added = created.Count;
            }
            else if (before > size)
            {
                var toRemove = active.OrderByDescending(p => p.Id).Take(before - size).ToList();
                foreach (var p in toRemove)
                {
                    p.IsActive = false;
                    p.DischargedAtMs = now;
                }
                await _db.SaveChangesAsync(engineCt);
                await Task.WhenAll(toRemove.Select(p => _engine.StopPatientAsync(p.Id)));
                removed = toRemove.Count;
            }

            return new FleetResult(before, before + added - removed, added, removed);
        }, ct);
    }

    private async Task<Patient> LoadActiveAsync(int id, CancellationToken ct) =>
        await _db.Patients.Include(p => p.Sensors).FirstOrDefaultAsync(p => p.Id == id && p.IsActive, ct)
        ?? throw new NotFoundException($"Aktif hasta bulunamadı: {id}");

    private async Task<int> NextNumberAsync(CancellationToken ct)
    {
        var codes = await _db.Patients.Select(p => p.Code).ToListAsync(ct);
        return codes.Count == 0 ? 1 : codes.Max(PatientFactory.NumberFromCode) + 1;
    }

    public static PatientDto ToDto(Patient p, PatientLiveDto? live) => new(
        p.Id, p.Code, p.Name, p.Bed, p.Ward, p.Age, p.Scenario, ScenarioCatalog.Label(p.Scenario), p.IsDemo, p.CreatedAtMs,
        p.Sensors.Where(s => !s.IsRemoved).OrderBy(s => s.Type)
            .Select(s => new SensorDto(s.Id, s.SensorKey, s.Type, SensorCatalog.Label(s.Type), SensorCatalog.Unit(s.Type),
                s.IntervalMs, s.Enabled, s.Model))
            .ToList(),
        live);
}
