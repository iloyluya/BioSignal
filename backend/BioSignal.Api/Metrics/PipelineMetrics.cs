namespace BioSignal.Api.Metrics;

/// <summary>
/// Boru hattının tüm sayaçları. Sayaçlar saniyede binlerce kez, birçok iş parçacığından
/// artırıldığı için kilit yerine <see cref="Interlocked"/> atomik işlemleri kullanılır.
/// </summary>
public sealed class PipelineMetrics
{
    private long _produced, _sent, _networkLost, _disconnectedDrops, _reorderInjected, _delivered;
    private long _ingestDropped, _processed, _gapPackets, _late, _duplicates, _tooOld, _orphaned;
    private long _processingErrors, _backPressureWaits, _persistDropped, _persisted, _persistBatches;
    private long _alertsRaised, _alertsResolved, _broadcastMessages;

    public LatencyReservoir EndToEnd { get; } = new();
    public LatencyReservoir Pipeline { get; } = new();
    public LatencyReservoir Processing { get; } = new();

    public void Produced() => Interlocked.Increment(ref _produced);
    public void Sent() => Interlocked.Increment(ref _sent);
    public void NetworkLost() => Interlocked.Increment(ref _networkLost);
    public void DisconnectedDrop() => Interlocked.Increment(ref _disconnectedDrops);
    public void ReorderInjected() => Interlocked.Increment(ref _reorderInjected);
    public void Delivered() => Interlocked.Increment(ref _delivered);
    public void IngestDropped() => Interlocked.Increment(ref _ingestDropped);
    public void Processed() => Interlocked.Increment(ref _processed);
    public void GapPackets(long n) => Interlocked.Add(ref _gapPackets, n);
    public void Late() => Interlocked.Increment(ref _late);
    public void Duplicate() => Interlocked.Increment(ref _duplicates);
    public void TooOld() => Interlocked.Increment(ref _tooOld);
    public void Orphaned() => Interlocked.Increment(ref _orphaned);
    public void ProcessingError() => Interlocked.Increment(ref _processingErrors);
    public void BackPressureWait() => Interlocked.Increment(ref _backPressureWaits);
    public void PersistDropped() => Interlocked.Increment(ref _persistDropped);
    public void Persisted(long rows) { Interlocked.Add(ref _persisted, rows); Interlocked.Increment(ref _persistBatches); }
    public void AlertRaised() => Interlocked.Increment(ref _alertsRaised);
    public void AlertResolved() => Interlocked.Increment(ref _alertsResolved);
    public void BroadcastMessages(int n) => Interlocked.Add(ref _broadcastMessages, n);

    public MetricsCounters Read() => new(
        Interlocked.Read(ref _produced),
        Interlocked.Read(ref _sent),
        Interlocked.Read(ref _networkLost),
        Interlocked.Read(ref _disconnectedDrops),
        Interlocked.Read(ref _reorderInjected),
        Interlocked.Read(ref _delivered),
        Interlocked.Read(ref _ingestDropped),
        Interlocked.Read(ref _processed),
        Interlocked.Read(ref _gapPackets),
        Interlocked.Read(ref _late),
        Interlocked.Read(ref _duplicates),
        Interlocked.Read(ref _tooOld),
        Interlocked.Read(ref _orphaned),
        Interlocked.Read(ref _processingErrors),
        Interlocked.Read(ref _backPressureWaits),
        Interlocked.Read(ref _persistDropped),
        Interlocked.Read(ref _persisted),
        Interlocked.Read(ref _persistBatches),
        Interlocked.Read(ref _alertsRaised),
        Interlocked.Read(ref _alertsResolved),
        Interlocked.Read(ref _broadcastMessages));
}

public readonly record struct MetricsCounters(
    long Produced,
    long Sent,
    long NetworkLost,
    long DisconnectedDrops,
    long ReorderInjected,
    long Delivered,
    long IngestDropped,
    long Processed,
    long GapPackets,
    long Late,
    long Duplicates,
    long TooOld,
    long Orphaned,
    long ProcessingErrors,
    long BackPressureWaits,
    long PersistDropped,
    long Persisted,
    long PersistBatches,
    long AlertsRaised,
    long AlertsResolved,
    long BroadcastMessages);

public readonly record struct LatencyStats(long Count, double Average, double P50, double P95, double P99, double Max);

/// <summary>
/// Kilitsiz gecikme örnekleyici. Yazarlar halka tampona atomik artan bir indeksle yazar;
/// tek okuyucu (örnekleyici servis) her saniye son aralıktaki örneklerden yüzdelik hesaplar.
/// <para>
/// Halka tampon taşarsa en eski örneklerin üzerine yazılır (sabit bellek). Yarışan bir yazma
/// tek bir örneği bozabilir; istatistik amaçlı bu kabul edilebilir bir ödünleşimdir.
/// </para>
/// </summary>
public sealed class LatencyReservoir
{
    private const int Size = 1 << 14;
    private const int Mask = Size - 1;
    private readonly float[] _buffer = new float[Size];
    private long _writes;
    private long _count;
    private long _sumMicros;
    private long _lastCollected;
    private readonly object _collectGate = new();

    public void Record(double ms)
    {
        if (ms < 0) ms = 0;
        var i = Interlocked.Increment(ref _writes) - 1;
        _buffer[i & Mask] = (float)ms;
        Interlocked.Increment(ref _count);
        Interlocked.Add(ref _sumMicros, (long)(ms * 1000));
    }

    /// <summary>Son çağrıdan bu yana kaydedilen örneklerin istatistiği.</summary>
    public LatencyStats Collect()
    {
        lock (_collectGate)
        {
            var count = Interlocked.Exchange(ref _count, 0);
            var sum = Interlocked.Exchange(ref _sumMicros, 0) / 1000.0;
            var writes = Interlocked.Read(ref _writes);
            var n = (int)Math.Min(writes - _lastCollected, Size);
            _lastCollected = writes;
            if (count == 0 || n <= 0) return new LatencyStats(0, 0, 0, 0, 0, 0);

            var copy = new float[n];
            var start = writes - n;
            for (var k = 0; k < n; k++) copy[k] = _buffer[(start + k) & Mask];
            Array.Sort(copy);
            return new LatencyStats(count, sum / count, Pct(copy, 0.50), Pct(copy, 0.95), Pct(copy, 0.99), copy[^1]);
        }
    }

    internal static double Pct(float[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        var idx = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(idx, 0, sorted.Length - 1)];
    }
}
