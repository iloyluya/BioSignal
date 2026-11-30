using System.Diagnostics;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Network;
using BioSignal.Api.Pipeline;
using BioSignal.Api.State;

namespace BioSignal.Api.Metrics;

/// <summary>Performans monitörünün 1 saniyelik ölçüm noktası.</summary>
public sealed record PerformanceSnapshot
{
    public double TimestampMs { get; init; }
    public int ActivePatients { get; init; }
    public int ActiveSensors { get; init; }
    public int OnlineSensors { get; init; }

    // Akış hızları (saniyede)
    public double ProducedPerSec { get; init; }
    public double DeliveredPerSec { get; init; }
    public double ProcessedPerSec { get; init; }
    public double PersistedPerSec { get; init; }
    public double BroadcastPerSec { get; init; }

    // Kuyruklar
    public int IngestQueue { get; init; }
    public int IngestCapacity { get; init; }
    public int PartitionQueue { get; init; }
    public int[] PartitionDepths { get; init; } = Array.Empty<int>();
    public int PersistQueue { get; init; }
    public int NetworkInFlight { get; init; }
    public int QueueLength { get; init; }

    // Gecikmeler (ms)
    public double AvgLatencyMs { get; init; }
    public double P50LatencyMs { get; init; }
    public double P95LatencyMs { get; init; }
    public double P99LatencyMs { get; init; }
    public double MaxLatencyMs { get; init; }
    public double AvgPipelineMs { get; init; }
    public double P95PipelineMs { get; init; }
    public double AvgProcessingUs { get; init; }
    public double P95ProcessingUs { get; init; }

    // Kayıp / düşme (saniyede)
    public double DroppedPerSec { get; init; }
    public double NetworkLostPerSec { get; init; }
    public double DisconnectedPerSec { get; init; }
    public double OutOfOrderPerSec { get; init; }
    public double GapPerSec { get; init; }

    // Toplamlar
    public long TotalProduced { get; init; }
    public long TotalProcessed { get; init; }
    public long TotalDropped { get; init; }
    public long TotalNetworkLost { get; init; }
    public long TotalDisconnected { get; init; }
    public long TotalOutOfOrder { get; init; }
    public long TotalGaps { get; init; }
    public long TotalDuplicates { get; init; }
    public long TotalPersisted { get; init; }
    public long TotalPersistDropped { get; init; }
    public long TotalProcessingErrors { get; init; }
    public long TotalBackPressureWaits { get; init; }
    public long TotalAlertsRaised { get; init; }

    // Süreç kaynakları
    public double CpuPercent { get; init; }
    public double HeapMb { get; init; }
    public double WorkingSetMb { get; init; }
    public double AllocatedMbPerSec { get; init; }
    public int Gen0Collections { get; init; }
    public int Gen1Collections { get; init; }
    public int Gen2Collections { get; init; }
    public int ThreadPoolThreads { get; init; }
    public long PendingWorkItems { get; init; }
    public long LockContentions { get; init; }
    public int ProcessingLoadUs { get; init; }
}

public interface IMetricsPublisher
{
    Task PublishAsync(PerformanceSnapshot snapshot, CancellationToken ct);
}

public sealed class NullMetricsPublisher : IMetricsPublisher
{
    public Task PublishAsync(PerformanceSnapshot snapshot, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Saniyede bir tüm sayaçları okuyup farkını (delta) alarak hız, kuyruk ve gecikme metriklerini
/// hesaplar; son 10 dakikayı sabit boyutlu bir halka tamponda tutar ve yayınlar.
/// Süreç düzeyinde CPU, GC yığını, ayırma hızı, iş parçacığı havuzu ve kilit çekişmesi de ölçülür.
/// </summary>
public sealed class MetricsSampler : BackgroundService
{
    public const int HistorySize = 600;

    private readonly PipelineMetrics _metrics;
    private readonly IngestChannel _ingest;
    private readonly PacketDispatcher _dispatcher;
    private readonly IReadingSink _sink;
    private readonly NetworkFaultSimulator _network;
    private readonly LiveStateStore _live;
    private readonly ProcessingLoad _load;
    private readonly IMetricsPublisher _publisher;
    private readonly IClock _clock;
    private readonly ILogger<MetricsSampler> _logger;
    private readonly PerformanceSnapshot?[] _history = new PerformanceSnapshot?[HistorySize];
    private readonly object _historyGate = new();
    private long _historyCount;
    private volatile PerformanceSnapshot _latest = new();

    public MetricsSampler(PipelineMetrics metrics, IngestChannel ingest, PacketDispatcher dispatcher, IReadingSink sink,
        NetworkFaultSimulator network, LiveStateStore live, ProcessingLoad load, IMetricsPublisher publisher,
        IClock clock, ILogger<MetricsSampler> logger)
    {
        _metrics = metrics;
        _ingest = ingest;
        _dispatcher = dispatcher;
        _sink = sink;
        _network = network;
        _live = live;
        _load = load;
        _publisher = publisher;
        _clock = clock;
        _logger = logger;
    }

    public PerformanceSnapshot Latest => _latest;

    public IReadOnlyList<PerformanceSnapshot> History(int seconds)
    {
        lock (_historyGate)
        {
            var n = (int)Math.Min(Math.Min(seconds, HistorySize), _historyCount);
            var list = new List<PerformanceSnapshot>(n);
            for (var i = n; i >= 1; i--)
            {
                var s = _history[(_historyCount - i) % HistorySize];
                if (s is not null) list.Add(s);
            }
            return list;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var process = Process.GetCurrentProcess();
        var prev = _metrics.Read();
        var prevTime = _clock.NowMs;
        var prevCpu = process.TotalProcessorTime;
        var prevAlloc = GC.GetTotalAllocatedBytes();
        var prevContention = Monitor.LockContentionCount;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var now = _clock.NowMs;
                    var cur = _metrics.Read();
                    process.Refresh();
                    var cpu = process.TotalProcessorTime;
                    var alloc = GC.GetTotalAllocatedBytes();
                    var contention = Monitor.LockContentionCount;
                    var snapshot = Build(now, (now - prevTime) / 1000.0, prev, cur,
                        (cpu - prevCpu).TotalMilliseconds, alloc - prevAlloc, contention - prevContention, process.WorkingSet64);
                    prev = cur;
                    prevTime = now;
                    prevCpu = cpu;
                    prevAlloc = alloc;
                    prevContention = contention;

                    _latest = snapshot;
                    lock (_historyGate)
                    {
                        _history[_historyCount % HistorySize] = snapshot;
                        _historyCount++;
                    }
                    await _publisher.PublishAsync(snapshot, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Metrik örneklemesi başarısız");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private PerformanceSnapshot Build(double now, double seconds, MetricsCounters a, MetricsCounters b,
        double cpuMs, long allocBytes, long contention, long workingSet)
    {
        if (seconds <= 0) seconds = 1;
        double Rate(long x, long y) => Math.Round((y - x) / seconds, 1);

        var e2e = _metrics.EndToEnd.Collect();
        var pipe = _metrics.Pipeline.Collect();
        var proc = _metrics.Processing.Collect();
        var depths = _dispatcher.PartitionDepths();
        var ingest = _ingest.Count;
        var persist = _sink.QueueLength;
        var inFlight = _network.InFlight;

        int patients = 0, sensors = 0, online = 0;
        foreach (var p in _live.Patients)
        {
            patients++;
            foreach (var s in p.Sensors.Values)
            {
                if (!s.Enabled) continue;
                sensors++;
                var snap = s.Snapshot();
                if (snap.Received > 0 && now - snap.LastReceivedMs < Math.Max(3000, snap.IntervalMs * 3)) online++;
            }
        }

        return new PerformanceSnapshot
        {
            TimestampMs = now,
            ActivePatients = patients,
            ActiveSensors = sensors,
            OnlineSensors = online,
            ProducedPerSec = Rate(a.Produced, b.Produced),
            DeliveredPerSec = Rate(a.Delivered, b.Delivered),
            ProcessedPerSec = Rate(a.Processed, b.Processed),
            PersistedPerSec = Rate(a.Persisted, b.Persisted),
            BroadcastPerSec = Rate(a.BroadcastMessages, b.BroadcastMessages),
            IngestQueue = ingest,
            IngestCapacity = _ingest.Capacity,
            PartitionQueue = depths.Sum(),
            PartitionDepths = depths,
            PersistQueue = persist,
            NetworkInFlight = inFlight,
            QueueLength = ingest + depths.Sum(),
            AvgLatencyMs = Math.Round(e2e.Average, 2),
            P50LatencyMs = Math.Round(e2e.P50, 2),
            P95LatencyMs = Math.Round(e2e.P95, 2),
            P99LatencyMs = Math.Round(e2e.P99, 2),
            MaxLatencyMs = Math.Round(e2e.Max, 2),
            AvgPipelineMs = Math.Round(pipe.Average, 3),
            P95PipelineMs = Math.Round(pipe.P95, 3),
            AvgProcessingUs = Math.Round(proc.Average * 1000, 1),
            P95ProcessingUs = Math.Round(proc.P95 * 1000, 1),
            DroppedPerSec = Rate(a.IngestDropped, b.IngestDropped),
            NetworkLostPerSec = Rate(a.NetworkLost, b.NetworkLost),
            DisconnectedPerSec = Rate(a.DisconnectedDrops, b.DisconnectedDrops),
            OutOfOrderPerSec = Rate(a.Late, b.Late),
            GapPerSec = Rate(a.GapPackets, b.GapPackets),
            TotalProduced = b.Produced,
            TotalProcessed = b.Processed,
            TotalDropped = b.IngestDropped,
            TotalNetworkLost = b.NetworkLost,
            TotalDisconnected = b.DisconnectedDrops,
            TotalOutOfOrder = b.Late,
            TotalGaps = b.GapPackets,
            TotalDuplicates = b.Duplicates,
            TotalPersisted = b.Persisted,
            TotalPersistDropped = b.PersistDropped,
            TotalProcessingErrors = b.ProcessingErrors,
            TotalBackPressureWaits = b.BackPressureWaits,
            TotalAlertsRaised = b.AlertsRaised,
            CpuPercent = Math.Round(cpuMs / (seconds * 1000 * Environment.ProcessorCount) * 100, 1),
            HeapMb = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1),
            WorkingSetMb = Math.Round(workingSet / 1048576.0, 1),
            AllocatedMbPerSec = Math.Round(allocBytes / 1048576.0 / seconds, 2),
            Gen0Collections = GC.CollectionCount(0),
            Gen1Collections = GC.CollectionCount(1),
            Gen2Collections = GC.CollectionCount(2),
            ThreadPoolThreads = ThreadPool.ThreadCount,
            PendingWorkItems = ThreadPool.PendingWorkItemCount,
            LockContentions = contention,
            ProcessingLoadUs = _load.Microseconds,
        };
    }
}
