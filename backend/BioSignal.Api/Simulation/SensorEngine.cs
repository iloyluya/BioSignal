using System.Collections.Concurrent;
using System.Threading.Channels;
using BioSignal.Api.Alerts;
using BioSignal.Api.Data;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.Network;
using BioSignal.Api.State;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BioSignal.Api.Simulation;

/// <summary>
/// Sanal Sensör Motoru (BackgroundService).
/// <para>
/// Başlangıçta veritabanındaki aktif hastaları yükler ve her hasta için bir <see cref="PatientSimulation"/>
/// (her sensör için ayrı üretim döngüsü) başlatır.
/// </para>
/// <para>
/// <b>Sıralı komut işleme (actor modeli):</b> Hasta ekleme/çıkarma, filo boyutu değiştirme gibi
/// "veritabanı + çalışma zamanı" değişiklikleri bir komut kanalına yazılır ve tek bir döngüde
/// sırayla yürütülür. Aynı anda gelen iki "50 hastaya çık" isteği yarışamaz; kilit gerekmez.
/// API isteği, komutun sonucunu bir <see cref="TaskCompletionSource{TResult}"/> üzerinden bekler.
/// </para>
/// </summary>
public sealed class SensorEngine : BackgroundService
{
    private readonly Channel<Func<CancellationToken, Task>> _commands =
        Channel.CreateUnbounded<Func<CancellationToken, Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<int, PatientSimulation> _sims = new();
    private readonly IServiceScopeFactory _scopes;
    private readonly IPacketTransport _transport;
    private readonly NetworkFaultSimulator _network;
    private readonly LiveStateStore _live;
    private readonly AlertEngine _alerts;
    private readonly PipelineMetrics _metrics;
    private readonly IClock _clock;
    private readonly SimulationOptions _options;
    private readonly ILogger<SensorEngine> _logger;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationToken _stopping;

    public SensorEngine(IServiceScopeFactory scopes, NetworkFaultSimulator network, LiveStateStore live, AlertEngine alerts,
        PipelineMetrics metrics, IClock clock, IOptions<SimulationOptions> options, ILogger<SensorEngine> logger)
    {
        _scopes = scopes;
        _network = network;
        _transport = network;
        _live = live;
        _alerts = alerts;
        _metrics = metrics;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Roster (hasta listesi) değiştiğinde tetiklenir — SignalR yayını için.</summary>
    public event Action? RosterChanged;

    public Task Ready => _ready.Task;

    public int PatientCount => _sims.Count;

    public IEnumerable<PatientSimulation> Simulations => _sims.Values;

    public PatientSimulation? Get(int patientId) => _sims.TryGetValue(patientId, out var s) ? s : null;

    /// <summary>İşi motorun komut döngüsünde, diğer tüm yönetim komutlarıyla sıralı olarak yürütür.</summary>
    public Task<T> RunExclusiveAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken requestAborted = default)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = _commands.Writer.TryWrite(async ct =>
        {
            try { tcs.TrySetResult(await work(ct)); }
            catch (OperationCanceledException oce) { tcs.TrySetCanceled(oce.CancellationToken); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        if (!accepted) tcs.TrySetException(new InvalidOperationException("Sensör motoru durduruluyor."));
        return tcs.Task.WaitAsync(requestAborted);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stopping = stoppingToken;
        await Task.Yield();
        try
        {
            if (_options.StartSensors) await LoadActivePatientsAsync(stoppingToken);
            _ready.TrySetResult();
            _logger.LogInformation("Sensör motoru hazır: {Patients} hasta, {Sensors} sensör döngüsü",
                _sims.Count, _sims.Values.Sum(s => s.Sensors.Count()));

            await foreach (var command in _commands.Reader.ReadAllAsync(stoppingToken))
            {
                try { await command(stoppingToken); }
                catch (Exception ex) { _logger.LogError(ex, "Motor komutu başarısız"); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            _ready.TrySetResult();
            _commands.Writer.TryComplete();
            // Kalan komutları iptal et ki bekleyen API istekleri asılı kalmasın.
            while (_commands.Reader.TryRead(out var pending))
            {
                try { await pending(new CancellationToken(true)); } catch { /* yok say */ }
            }
            await Task.WhenAll(_sims.Values.Select(s => s.DisposeAsync().AsTask()));
            _sims.Clear();
            _logger.LogInformation("Sensör motoru durdu; tüm sensör döngüleri kapatıldı.");
        }
    }

    private async Task LoadActivePatientsAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BioSignalDbContext>();
        var patients = await db.Patients.AsNoTracking()
            .Include(p => p.Sensors)
            .Where(p => p.IsActive)
            .OrderBy(p => p.Id)
            .ToListAsync(ct);
        foreach (var p in patients) StartPatient(PatientMapper.ToDescriptor(p));
    }

    // ---------------------------------------------------------------- yalnızca komut döngüsünden çağrılır

    internal void StartPatient(PatientDescriptor d)
    {
        if (_sims.ContainsKey(d.Id)) return;
        var now = _clock.NowMs;
        _live.Register(d, now);
        foreach (var s in d.Sensors) _network.RegisterLink(s.Id, s.Key, d.Id);
        var sim = new PatientSimulation(d, _transport, _clock, _metrics, _stopping);
        _sims[d.Id] = sim;
        sim.Start();
        RosterChanged?.Invoke();
    }

    internal async Task StopPatientAsync(int patientId)
    {
        if (!_sims.TryRemove(patientId, out var sim)) return;
        await sim.DisposeAsync();
        foreach (var s in sim.Descriptor.Sensors) _network.ForgetLink(s.Id);
        _live.Remove(patientId);
        _alerts.ClearPatient(patientId);
        RosterChanged?.Invoke();
    }

    internal void AddSensor(int patientId, SensorDescriptor d)
    {
        if (!_sims.TryGetValue(patientId, out var sim)) return;
        _live.RegisterSensor(patientId, d, _clock.NowMs);
        _network.RegisterLink(d.Id, d.Key, patientId);
        sim.AddSensor(d);
        RosterChanged?.Invoke();
    }

    internal async Task RemoveSensorAsync(int patientId, int sensorId)
    {
        if (_sims.TryGetValue(patientId, out var sim)) await sim.RemoveSensorAsync(sensorId);
        _live.RemoveSensor(patientId, sensorId);
        _network.ForgetLink(sensorId);
        _alerts.ClearSensor(patientId, sensorId);
        RosterChanged?.Invoke();
    }

    internal void SetSensorEnabled(int patientId, int sensorId, bool enabled)
    {
        _sims.GetValueOrDefault(patientId)?.SetSensorEnabled(sensorId, enabled);
        var live = _live.Get(patientId);
        if (live is not null && live.Sensors.TryGetValue(sensorId, out var s))
        {
            if (enabled) s.ReEnable(_clock.NowMs);
            else s.Enabled = false;
        }
        if (!enabled) _alerts.ClearSensor(patientId, sensorId);
        RosterChanged?.Invoke();
    }

    internal void SetScenario(int patientId, PatientScenario scenario)
    {
        if (!_sims.TryGetValue(patientId, out var sim)) return;
        sim.SetScenario(scenario);
        _live.Get(patientId)?.UpdateDescriptor(sim.Descriptor);
        RosterChanged?.Invoke();
    }
}

public static class PatientMapper
{
    public static PatientDescriptor ToDescriptor(Patient p) => new(
        p.Id, p.Code, p.Name, p.Bed, p.Ward, p.Age, p.Scenario,
        p.Sensors.Where(s => !s.IsRemoved)
            .OrderBy(s => s.Type)
            .Select(s => new SensorDescriptor(s.Id, s.SensorKey, s.Type, s.IntervalMs, s.Enabled))
            .ToList());
}
