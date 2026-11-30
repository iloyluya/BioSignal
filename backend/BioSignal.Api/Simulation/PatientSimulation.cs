using System.Collections.Concurrent;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.Network;

namespace BioSignal.Api.Simulation;

/// <summary>
/// Tek bir sanal hastanın çalışma zamanı: fizyoloji modeli ve o hastaya bağlı sensör döngüleri.
/// <para>
/// Kaynak yönetimi: hasta düzeyinde bir <see cref="CancellationTokenSource"/> ve her sensör için
/// buna bağlı (linked) ayrı bir kaynak tutulur. Böylece tek bir sensör ya da hastanın tamamı
/// diğerlerini etkilemeden durdurulabilir. <see cref="DisposeAsync"/> tüm döngülerin gerçekten
/// bittiğini bekler (fire-and-forget görev sızıntısı yok) ve CTS'leri serbest bırakır.
/// </para>
/// </summary>
public sealed class PatientSimulation : IAsyncDisposable
{
    private readonly IPacketTransport _transport;
    private readonly IClock _clock;
    private readonly PipelineMetrics _metrics;
    private readonly CancellationTokenSource _cts;
    private readonly ConcurrentDictionary<int, SensorRunner> _runners = new();
    private int _disposed;

    private sealed record SensorRunner(VirtualSensor Sensor, CancellationTokenSource Cts, Task Loop);

    public PatientSimulation(PatientDescriptor descriptor, IPacketTransport transport, IClock clock,
        PipelineMetrics metrics, CancellationToken stoppingToken)
    {
        Descriptor = descriptor;
        _transport = transport;
        _clock = clock;
        _metrics = metrics;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        Physiology = new PhysiologyModel(descriptor.Scenario, Seed(descriptor.Id, 0), clock.NowMs);
    }

    public PatientDescriptor Descriptor { get; private set; }
    public PhysiologyModel Physiology { get; }
    public int PatientId => Descriptor.Id;

    public IEnumerable<VirtualSensor> Sensors => _runners.Values.Select(r => r.Sensor);

    public void Start()
    {
        foreach (var s in Descriptor.Sensors) AddSensor(s);
    }

    public void SetScenario(PatientScenario scenario)
    {
        Physiology.SetScenario(scenario);
        Descriptor = Descriptor with { Scenario = scenario };
    }

    public VirtualSensor AddSensor(SensorDescriptor d)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        VirtualSensor sensor = d.Type == SensorType.Ecg
            ? new EcgSensor(d, PatientId, Physiology, Seed(PatientId, d.Id))
            : new VitalSignSensor(d, PatientId, Physiology);

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        // Task.Run: döngünün ilk senkron kısmı çağıranın iş parçacığını tutmasın.
        var loop = Task.Run(() => sensor.RunAsync(_transport, _clock, _metrics, cts.Token));
        if (!_runners.TryAdd(d.Id, new SensorRunner(sensor, cts, loop)))
        {
            cts.Cancel();
            cts.Dispose();
            throw new InvalidOperationException($"Sensör {d.Id} zaten çalışıyor.");
        }
        return sensor;
    }

    public async Task RemoveSensorAsync(int sensorId)
    {
        if (!_runners.TryRemove(sensorId, out var runner)) return;
        runner.Cts.Cancel();
        await AwaitQuietly(runner.Loop);
        runner.Cts.Dispose();
    }

    public bool SetSensorEnabled(int sensorId, bool enabled)
    {
        if (!_runners.TryGetValue(sensorId, out var r)) return false;
        r.Sensor.Enabled = enabled;
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        var runners = _runners.Values.ToArray();
        _runners.Clear();
        await AwaitQuietly(Task.WhenAll(runners.Select(r => r.Loop)));
        foreach (var r in runners) r.Cts.Dispose();
        _cts.Dispose();
    }

    private static async Task AwaitQuietly(Task t)
    {
        try { await t.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { }
    }

    // HashCode.Combine süreç başına rastgele tohumlanır; tekrarlanabilir sonuç için basit aritmetik.
    private static int Seed(int patientId, int sensorId) => unchecked(patientId * 7919 + sensorId * 104_729 + 0x5EED);
}
