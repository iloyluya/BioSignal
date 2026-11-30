using BioSignal.Api.Alerts;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.Network;
using BioSignal.Api.Pipeline;
using BioSignal.Api.State;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BioSignal.Tests;

/// <summary>Web/DB olmadan gerçek boru hattı bileşenlerini birbirine bağlar.</summary>
internal sealed class TestPipeline : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();

    public TestPipeline(int ingestCapacity = 4096, int partitions = 4, int partitionCapacity = 512, IClock? clock = null)
    {
        Clock = clock ?? SystemClock.Instance;
        Options = Microsoft.Extensions.Options.Options.Create(new SimulationOptions
        {
            IngestChannelCapacity = ingestCapacity,
            ProcessingPartitions = partitions,
            PartitionChannelCapacity = partitionCapacity,
        });
        Ingest = new IngestChannel(ingestCapacity, Metrics);
        Alerts = new AlertEngine(new AlertThresholdStore(new AlertThresholds()), AlertSink, Live, Metrics, Clock);
        Processor = new PacketProcessor(Live, Alerts, Sink, Metrics, Tap, Load, Clock);
        Dispatcher = new PacketDispatcher(Ingest, Processor, Metrics, Options, NullLogger<PacketDispatcher>.Instance);
        Network = new NetworkFaultSimulator(Ingest, Metrics, Clock, NullLogger<NetworkFaultSimulator>.Instance);
    }

    public IClock Clock { get; }
    public IOptions<SimulationOptions> Options { get; }
    public PipelineMetrics Metrics { get; } = new();
    public LiveStateStore Live { get; } = new();
    public InMemoryAlertSink AlertSink { get; } = new();
    public NullReadingSink Sink { get; } = new();
    public PacketTap Tap { get; } = new();
    public ProcessingLoad Load { get; } = new();
    public IngestChannel Ingest { get; }
    public AlertEngine Alerts { get; }
    public PacketProcessor Processor { get; }
    public PacketDispatcher Dispatcher { get; }
    public NetworkFaultSimulator Network { get; }

    public async Task StartAsync()
    {
        await Dispatcher.StartAsync(_cts.Token);
        await Network.StartAsync(_cts.Token);
    }

    public static PatientDescriptor Patient(int id, params SensorType[] types) => new(
        id, $"SH-{id:000}", $"Test {id}", $"B{id}", "Test", 50, PatientScenario.Normal,
        (types.Length == 0 ? SensorCatalog.All : types)
            .Select((t, i) => new SensorDescriptor(id * 100 + i, $"{SensorCatalog.Prefix(t)}-{id}", t, SensorCatalog.DefaultIntervalMs(t), true))
            .ToList());

    public static SensorPacket Vital(SensorDescriptor s, int patientId, long seq, float value, double producedAt) => new()
    {
        SensorId = s.Id, SensorKey = s.Key, PatientId = patientId, Type = s.Type, Sequence = seq,
        ProducedAtMs = producedAt, ReceivedAtMs = producedAt, Value = value,
    };

    public async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("Koşul zaman aşımına kadar sağlanmadı.");
            await Task.Delay(10);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        await Network.StopAsync(CancellationToken.None);
        await Dispatcher.StopAsync(CancellationToken.None);
        Network.Dispose();
        Dispatcher.Dispose();
        _cts.Dispose();
    }
}
